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
        public readonly int Severity; public readonly string Kind, Text, Fix;
        public Issue(int severity, string kind, string text, string fix = null) { Severity = severity; Kind = kind; Text = text; Fix = fix; }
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
                if (ws == null) { issues.Add(new(1, "No job", v.GetName(), "Assign them to a workstation.")); continue; }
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
                if (active > 0 && n == 0) issues.Add(new(2, "No workers", $"{Nice(ws.name)}: {active} task(s) waiting, nobody assigned", "Assign villagers to it."));
                if (active == 0 && n > 0 && !onDemand) issues.Add(new(1, "Idle station", $"{Nice(ws.name)}: {n} worker(s), no task to do",
                    "Set a task quantity above 0, or move the workers elsewhere."));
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
                if (full.Count > 0) issues.Add(new(1, "Hut full", $"{Nice(rs.name)}: {string.Join(", ", full)} at quota",
                    "Add a warehouse worker, or raise the quota if you want more."));
                if (low.Count > 0) issues.Add(new(0, "Gathering", $"{Nice(rs.name)}: {string.Join(", ", low)}"));
            }

            // ── demand nobody gathers (crafted inputs like Iron Bar show here too: check the station that makes them) ──
            foreach (var n in AskaLogistics.Logistics.Demand.Needs.Where(n => !n.Gathered && n.MadeAt.Length == 0))
                issues.Add(new(1, "Nobody supplies it", $"{n.Info.Name} {n.Stock}/{n.Needed} for {n.Stations}",
                    "Add a quota at a gatherer, or a task at the station that makes it."));

            // ── gatherers that search and find nothing (from SmartMarkers) ──
            foreach (var g in AskaLogistics.Logistics.SmartMarkers.RecentMisses(3)
                         .GroupBy(kv => Nice(ActivitySampler.ByVillager.Values.FirstOrDefault(v => v.Name == kv.Key)?.Station)))
                issues.Add(new(2, "Nothing to find", $"{g.Key}: {string.Join(", ", g.Select(kv => kv.Key))} searched up to {Plugin.MaxSearchRadius.Value:0} m around the hut and its markers and found nothing",
                    "Lower the quota of items that don't grow nearby (or that are full), or move the hut/markers closer to them."));

            // ── complaints: the game's own text, grouped so 3 crafters with the same complaint are one row ──
            var mild = Plugin.MildComplaints.Value.Split(',').Select(m => m.Trim()).Where(m => m.Length > 0).ToArray();
            var byComplaint = new Dictionary<string, List<string>>(); // plain loops: tuple LINQ trips the interop NullableAttribute clash
            foreach (var s in ActivitySampler.ByVillager.Values)
            {
                if (!s.Activity.Contains("Complain")) continue;
                foreach (var text in (s.Complaints.Length > 0 ? s.Complaints : "reason not readable").Split("; "))
                {
                    if (mild.Any(m => text.Contains(m))) continue;
                    if (!byComplaint.TryGetValue(text, out var who)) byComplaint[text] = who = new List<string>();
                    who.Add(s.Name);
                }
            }
            foreach (var kv in byComplaint)
                issues.Add(new(1, "Complaint", $"{kv.Key} ({string.Join(", ", kv.Value)})", null));

            // ── villager behaviour (from sampler) ──
            foreach (var s in ActivitySampler.ByVillager.Values)
            {
                if (s.Samples >= 10 && s.IdlePercent > Plugin.IdleWarnPercent.Value)
                    issues.Add(new(1, "Idle villager", $"{s.Name} ({Nice(s.Station)}): idle {s.IdlePercent:0}% of the time",
                        "Check the station has tasks, tools and input items."));
                if (s.Stuck && !s.Activity.Contains("Complain") && !Plugin.StuckIgnore.Value.Split(',').Contains(s.Activity))
                    issues.Add(new(2, "Stuck", $"{s.Name} ({Nice(s.Station)}): '{s.Activity}', not moving for {s.StillStreak * Plugin.SampleSeconds.Value:0} s",
                        "Go look: blocked path, unreachable storage or full inventory."));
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
                foreach (var i in g) sb.AppendLine($"- {i.Text}" + (i.Fix != null ? $"  \n  → {i.Fix}" : ""));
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
