using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AskaLogistics.Audit;
using SSSGame;
using SSSGame.AI;
using UnityEngine;

namespace AskaLogistics.Logistics;

/// Workers idle at their own station for IdleMinutes help the builders while there is construction work.
/// Uses the game's own Villager.AssignToWorkstation (same as moving a worker in the menu).
/// Save-safe: everyone goes home before the game saves; borrowed.txt repairs a crash while borrowed.
internal static class BorrowBuilders
{
    internal sealed class Loan { public Villager V; public Workstation Home; public string Key; public float Since; }
    internal static readonly List<Loan> Loans = new();
    private const float MaxLoanSeconds = 600f; // Note: fixed loan time, then home; they get re-borrowed if still idle
    private static readonly string[] NeverBorrow = { "Buildstation", "HealingStation", "DefensiveStation" };
    private static string FilePath => Path.Combine(Plugin.OutDir, "borrowed.txt");
    private static bool _repaired;

    internal static void Update()
    {
        if (!Plugin.BorrowIdle.Value || !Guard.On("Idle workers build") || !ActivitySampler.IsHost) return;
        if (!_repaired) { RepairFromFile(); _repaired = true; }
        var builders = UnityEngine.Object.FindObjectsOfType<Buildstation>();
        var site = builders.FirstOrDefault(b => b.buildProjects != null && b.buildProjects.Count > 0);
        var now = Time.realtimeSinceStartup;

        // send home: no construction left, or loan time over
        foreach (var l in Loans.ToList())
            if (site == null || now - l.Since > MaxLoanSeconds) Return(l);

        if (site != null)
        {
            var idleSamples = Plugin.BorrowIdleMinutes.Value * 60f / Plugin.SampleSeconds.Value;
            foreach (var v in ActivitySampler.Villagers)
            {
                if (v == null || Loans.Any(l => l.V.Pointer == v.Pointer)) continue;
                if (site.GetAssignedVillagers().Count >= site.GetAgentsCapacity()) break; // builder hut full
                if (!ActivitySampler.ByVillager.TryGetValue(v.GetInstanceID(), out var s)) continue;
                var home = v.GetWorkstation();
                if (home == null || s.IdleQuestStreak < idleSamples) continue; // idle workers wander, so count time idle, not standing still
                if (NeverBorrow.Contains(home.GetIl2CppType().Name)) continue;
                var loan = new Loan { V = v, Home = home, Key = Key(home), Since = now };
                if (!v.AssignToWorkstation(new IWorkstation(site.Pointer))) continue;
                Loans.Add(loan);
                Plugin.Log.LogInfo($"Borrow: {v.GetName()} ({SupplyChainAudit.Nice(home.name)}) helps the builders");
            }
        }
        SaveFile();
    }

    private static void Return(Loan l)
    {
        Loans.Remove(l);
        try
        {
            if (l.V != null && l.Home != null) l.V.AssignToWorkstation(new IWorkstation(l.Home.Pointer));
            Plugin.Log.LogInfo($"Borrow: {l.V?.GetName()} back to {SupplyChainAudit.Nice(l.Home?.name)}");
        }
        catch (Exception e) { Guard.Fail("Idle workers build", e); }
    }

    /// Save hook: everyone home, so a save never holds a borrowed worker.
    internal static void ReturnAllForSave()
    {
        if (Loans.Count == 0) return;
        Plugin.Log.LogInfo($"Borrow: {Loans.Count} worker(s) back home before save");
        foreach (var l in Loans.ToList()) Return(l);
        SaveFile();
    }

    private static string Key(Workstation ws)
    {
        var p = ws.transform.position;
        return $"{ws.name}@{p.x:0},{p.z:0}";
    }

    private static void SaveFile()
    {
        if (Loans.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
        File.WriteAllLines(FilePath, Loans.Select(l => $"{l.V.GetName()}|{l.Key}"));
    }

    /// After a crash while borrowed: send those workers back to the station they came from.
    private static void RepairFromFile()
    {
        if (!File.Exists(FilePath)) return;
        var stations = UnityEngine.Object.FindObjectsOfType<Workstation>();
        var n = 0;
        foreach (var line in File.ReadAllLines(FilePath))
        {
            var parts = line.Split('|');
            if (parts.Length != 2) continue;
            var v = ActivitySampler.Villagers.FirstOrDefault(x => x != null && x.GetName() == parts[0]);
            var home = stations.FirstOrDefault(s => Key(s) == parts[1]);
            if (v != null && home != null && v.AssignToWorkstation(new IWorkstation(home.Pointer))) n++;
        }
        File.Delete(FilePath);
        if (n > 0) Plugin.Log.LogInfo($"Borrow: sent {n} worker(s) home after last session");
    }
}
