using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SandSailorStudio.Inventory;
using SSSGame;
using SSSGame.AI;

namespace AskaLogistics.Audit;

/// Runs all checks → issue list (+ audit_&lt;time&gt;.md).
internal static class SupplyChainAudit
{
    internal sealed class Issue // severity: 2 = problem, 1 = warning, 0 = info
    {
        public readonly int Severity; public readonly string Kind, Text, Fix, Who; // Who: affected villager/hut/item; same Text → one row in the panel
        public Issue(int severity, string kind, string text, string fix = null, string who = null) { Severity = severity; Kind = kind; Text = text; Fix = fix; Who = who; }
    }

    internal static List<Issue> Last = new();
    internal static DateTime LastRun;
    internal static int Problems, Warnings;

    private static readonly HashSet<string> OnDemandStations = new() { "Buildstation", "HealingStation", "DefensiveStation" };
    private const int PriorityNone = 3; // warehouse tasks: High=0, Med=1, Low=2, None=3

    internal static void Run(bool writeFile)
    {
        var issues = new List<Issue>();
        try
        {
            // ── workers per station ──
            var workers = new Dictionary<IntPtr, int>();
            foreach (var v in UnityEngine.Object.FindObjectsOfType<Villager>())
            {
                var ws = v.GetWorkstation();
                if (ws == null) { issues.Add(new(1, "No job", "No workplace", "Click the villager → Assign → pick a workplace.", v.GetName())); continue; }
                workers[ws.Pointer] = workers.GetValueOrDefault(ws.Pointer) + 1;
            }

            // ── production stations: crafting stations + gatherers (gatherers are ResourceStorages with a marker type) ──
            // Crafting task priority is list position, so only quantity > 0 counts. Gatherer tasks use High..None.
            // Note: hunters (HunterFiltersTaskData, no item) produce nothing here, so meat shows as "Nobody makes it".
            foreach (var ws in UnityEngine.Object.FindObjectsOfType<Workstation>())
            {
                var rs = ws.TryCast<ResourceStorage>();
                var gatherer = rs != null && IsGatherer(rs);
                if (rs != null && !gatherer) continue; // warehouse / storage
                var tasks = ws.GetWorkstationTaskDatas();
                if (tasks == null || tasks.Count == 0) continue;

                var active = 0;
                for (var i = 0; i < tasks.Count; i++)
                {
                    var t = tasks[i];
                    var info = t?.itemInfoQuantity?.itemInfo;
                    if (info == null || t.itemInfoQuantity.quantity <= 0 || (gatherer && t.priority >= PriorityNone)) continue;
                    active++;
                }
                var n = workers.GetValueOrDefault(ws.Pointer);
                if (ws.startingWorkerCapacity == 0) continue; // automatic station (e.g. MetalPartsCollector), never has workers
                var onDemand = OnDemandStations.Contains(ws.GetIl2CppType().Name); // builders, healers, guards: idle is normal
                if (active > 0 && n == 0) issues.Add(new(2, "No workers", "Tasks waiting, nobody assigned", "Open the building → Workers → add a villager (take one from an idle station below).", $"{Nice(ws.name)} ({active})"));
                if (active == 0 && n > 0 && !onDemand) issues.Add(new(1, "Idle station", "Workers but no task",
                    "Open the building → set a task quantity above 0. Nothing to make? Move the workers to a busy station.", $"{Nice(ws.name)} ({n})"));
            }

            // ── gatherer quotas (info only: gatherers are below quota most of the time) ──
            // Warehouse slots are storage limits, not demand, so they are not checked.
            // Note: real demand (recipe inputs of active crafting tasks) comes in Phase 3.
            foreach (var rs in UnityEngine.Object.FindObjectsOfType<ResourceStorage>())
            {
                if (!IsGatherer(rs) || rs._taskDatas == null) continue;
                var low = new List<string>(); var full = new List<string>();
                for (var i = 0; i < rs._taskDatas.Count; i++)
                {
                    var t = rs._taskDatas[i]?.TryCast<ResourceStorageTaskData>();
                    var info = t?.itemInfoQuantity?.itemInfo;
                    var container = t?.storageSupply?.interaction?.Container;
                    if (info == null || container == null || t.priority >= PriorityNone || t.itemInfoQuantity.quantity <= 0) continue;
                    var stock = container.GetItemCount(info);
                    if (stock < t.itemInfoQuantity.quantity) low.Add($"{info.Name} {stock}/{t.itemInfoQuantity.quantity}");
                    else full.Add(info.Name);
                }
                // a full item: its gatherer stops collecting it until someone carries it away
                if (full.Count > 0) issues.Add(new(1, "Hut full", "Hut full – gatherer stops collecting",
                    "Add a worker to a warehouse (they empty huts), or open the hut and raise the quota.", $"{Nice(rs.name)}: {string.Join(", ", full)}"));
                if (low.Count > 0) issues.Add(new(0, "Gathering", $"{Nice(rs.name)}: {string.Join(", ", low)}"));
            }

            // ── demand nobody gathers (crafted inputs like Iron Bar show here too: check the station that makes them) ──
            foreach (var n in AskaLogistics.Logistics.Demand.Needs.Where(n => !n.Gathered && n.MadeAt.Length == 0))
                issues.Add(new(1, "Nobody supplies it", "Needed for crafting, nobody supplies it",
                    "Gathered item: open a gatherer hut → add a quota for it. Crafted item: add a task at the station that makes it.", $"{n.Info.Name} {n.Stock}/{n.Needed}"));

            // ── gatherers that search and find nothing (from SmartMarkers) ──
            foreach (var g in AskaLogistics.Logistics.SmartMarkers.RecentMisses(3)
                         .GroupBy(kv => Nice(ActivitySampler.ByVillager.Values.FirstOrDefault(v => v.Name == kv.Key)?.Station)))
                issues.Add(new(2, "Nothing to find", $"Nothing found within {Plugin.MaxSearchRadius.Value:0} m",
                    "Open the hut → set the quota of these items to 0, or place a marker (or a new hut) where they grow.", $"{string.Join(", ", g.Select(kv => kv.Key))} ({g.Key})"));

            // ── worse tool than the best one in storage (rule A: fixable now) ──
            if (Plugin.ToolCheckEnabled.Value && Guard.On("Tool check"))
                try
                {
                    foreach (var f in ToolCheck.Run())
                        issues.Add(new(1, "Worse tool", "Worse tool than you have",
                            "The better tool is in storage: let them pick it up, or move it to their workplace's storage.",
                            $"{f.Villager} ({f.Station}): {f.Held} – {f.Better} in storage"));
                }
                catch (Exception e) { Guard.Fail("Tool check", e); }

            // ── complaints: the game's own text, grouped so 3 crafters with the same complaint are one row ──
            var mild = Plugin.MildComplaints.Value.Split(',').Select(m => m.Trim()).Where(m => m.Length > 0).ToArray();
            foreach (var s in ActivitySampler.ByVillager.Values)
            {
                if (!s.Activity.Contains("Complain")) continue;
                foreach (var text in (s.Complaints.Length > 0 ? s.Complaints : "reason not readable").Split("; "))
                    if (!mild.Any(m => text.Contains(m))) issues.Add(new(1, "Complaint", text, ComplaintFix(text), s.Name));
            }

            // ── villager behaviour (from sampler) ──
            foreach (var s in ActivitySampler.ByVillager.Values)
            {
                if (s.Samples >= 10 && s.IdlePercent > Plugin.IdleWarnPercent.Value)
                    issues.Add(new(1, "Idle villager", $"Idle more than {Plugin.IdleWarnPercent.Value:0}% of the time",
                        "Open their workplace: a task with quantity 0, or missing input items? Fix that, or move them to a busy station.", $"{s.Name} ({Nice(s.Station)})"));
                if (s.Activity == "PrepareForWorkQuest" && s.ActivityStreak * Plugin.SampleSeconds.Value >= 180)
                    issues.Add(new(2, "Can't start work", "Stuck preparing for work (3+ min)",
                        "Usually missing tools or equipment for the job, or no free storage to drop things. Check the station's tool needs.", $"{s.Name} ({Nice(s.Station)})"));
                if (s.Stuck && !s.Activity.Contains("Complain") && !Plugin.StuckIgnore.Value.Split(',').Contains(s.Activity))
                    issues.Add(new(2, "Stuck", $"Not moving in {s.Activity.Replace("Quest", "")}",
                        "Walk to them: a building or fence in their way, or a storage they can't reach? Quick fix: reassign them to another workplace and back.", $"{s.Name} ({Nice(s.Station)})"));
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Audit failed: {e}");
            issues.Add(new(2, "Audit error", e.Message));
        }

        Last = issues.OrderByDescending(i => i.Severity).ThenBy(i => i.Kind).ToList();
        LastRun = DateTime.Now;
        Problems = Last.Count(i => i.Severity == 2);
        Warnings = Last.Count(i => i.Severity == 1);
        if (writeFile) Write();
    }

    /// A concrete "what to do" for a game complaint: by keyword first, then by the game's complaint type.
    internal static string ComplaintFix(string text)
    {
        var t = text.ToLowerInvariant();
        if (t.Contains("unsafe") || t.Contains("protection")) return "Build a guard tower or wall near their workplace and give it a guard.";
        if (t.Contains("cold") || t.Contains("warm")) return "Put a fire (fire pit / brazier) near their home and workplace, or give them warmer clothes.";
        if (t.Contains("hungry") || t.Contains("food")) return "Food must be in a storage they reach: check the cooking house has a worker and ingredients.";
        if (t.Contains("thirsty") || t.Contains("water") || t.Contains("drink")) return "Build a well near homes, and keep drinks stocked.";
        if (t.Contains("sleep") || t.Contains("bed") || t.Contains("home") || t.Contains("house")) return "Build more houses or beds.";
        if (t.Contains("sick") || t.Contains("hurt") || t.Contains("injur")) return "Staff the healing house and keep it supplied.";
        ActivitySampler.ComplaintType.TryGetValue(text, out var type);
        return type switch
        {
            "ItemComplaint" or "ItemCategoryComplaint" or "ItemManifestComplaint" or "ComplexCategoryComplaint" =>
                "Craft the item they name (tools at the Workshop) and put it in a storage near their workplace.",
            "LoadoutsComplaint" => "Craft the equipment they ask for and put it in their workplace's storage.",
            "StructureComplaint" => "Build the structure they ask for near their workplace or home.",
            "FailedObjectiveComplaint" => "A basic need isn't met (food, water, sleep, warmth): check those buildings have workers and stock.",
            _ => null,
        };
    }

    /// "WoodCutter_L2(Clone)" → "WoodCutter L2"
    internal static string Nice(string name) => name == null ? "no job" : name.Replace("(Clone)", "").Replace('_', ' ').Trim();

    /// Gatherer stations need a harvest marker (FORAGING, WOOD, STONE, HUNTING…). Warehouses use SETTLEMENT, plain storages 0.
    internal static bool IsGatherer(ResourceStorage rs)
    {
        var t = rs.requiredMarkerType.ToString();
        return t != "0" && t != "SETTLEMENT";
    }

    private static void Write()
    {
        try
        {
            var sb = new StringBuilder($"# Audit {LastRun:yyyy-MM-dd HH:mm:ss}\n\n");
            foreach (var g in Last.GroupBy(i => i.Kind))
            {
                sb.AppendLine($"## {g.Key} ({g.Count()})");
                foreach (var i in g) sb.AppendLine($"- {i.Text}" + (i.Who != null ? $": {i.Who}" : "") + (i.Fix != null ? $"  \n  → {i.Fix}" : ""));
                sb.AppendLine();
            }
            sb.AppendLine("## Villagers");
            sb.AppendLine("| Name | Station | Activity | Idle % | Walked m |\n|---|---|---|---|---|");
            foreach (var s in ActivitySampler.ByVillager.Values.OrderBy(s => s.Station))
                sb.AppendLine($"| {s.Name} | {s.Station} | {s.Activity} | {s.IdlePercent:0} | {s.Walked:0} |");
            File.WriteAllText(Path.Combine(Plugin.OutDir, $"audit_{LastRun:yyyyMMdd_HHmmss}.md"), sb.ToString());
        }
        catch (Exception e) { Plugin.Log.LogError($"Audit write failed: {e.Message}"); }
    }
}
