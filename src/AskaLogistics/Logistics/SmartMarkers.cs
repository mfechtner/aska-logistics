using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AskaLogistics.Audit;
using HarmonyLib;
using SandSailorStudio.Inventory;
using SSSGame;
using UnityEngine;

namespace AskaLogistics.Logistics;

/// Phase 2: smarter gather-marker choice.
/// Vanilla: ResourceManager.FindResource(filter, agentPos, availableMarkers, …) sorts markers by distance to the agent
/// and searches them in that order. We pre-order them by
///   score = d(villager→marker) + StorageWeight·d(marker→storage) + CrowdPenalty·others there − StickBonus(last marker)
/// and try each with the game's own single-marker FindResource until one has a resource.
/// Note: straight-line distances, not NavMesh paths; upgrade if villagers pick markers behind cliffs/water.
internal static class SmartMarkers
{
    internal sealed class Pick
    {
        public float Time; public string Villager, Chosen, Vanilla; public float ChosenScore, VanillaScore; public bool Found;
    }

    internal static readonly List<Pick> Recent = new(); // ring, newest last
    internal static int Calls, Changed, Fallbacks, AroundStation;
    internal static readonly Dictionary<string, int> Misses = new(); // villager name → searches in a row that found nothing
    private static readonly Dictionary<string, float> LastMiss = new(); // villager name → time of last empty search
    /// Villagers with ≥ minMisses empty searches in a row, the last one recent (a villager who stopped searching drops out).
    internal static IEnumerable<KeyValuePair<string, int>> RecentMisses(int minMisses) =>
        Misses.Where(kv => kv.Value >= minMisses && Time.realtimeSinceStartup - LastMiss.GetValueOrDefault(kv.Key, -999f) < 180f);
    private const float CrowdWindowSeconds = 90f;
    // Invisible "dynamic marker": where each station last found something. In memory only, never saved.
    // Note: one spot per station, not per item; upgrade if a hut gathers items that grow far apart.
    private static readonly Dictionary<IntPtr, Vector3> Hotspots = new();
    private const float HotspotRadius = 30f;
    private static readonly Dictionary<IntPtr, (IntPtr marker, float time)> LastMarker = new(); // villager → marker it went to

    internal static void Apply()
    {
        if (!Plugin.SmartMarkersEnabled.Value) { Plugin.Log.LogInfo("Smart markers: off (config)"); return; }
        var target = AccessTools.GetDeclaredMethods(typeof(ResourceManager)).FirstOrDefault(m =>
            m.Name == "FindResource" && m.GetParameters().Length > 2 && m.GetParameters()[2].Name == "availableMarkers");
        if (target == null) { Guard.Disable("Smart gathering", "FindResource(markers) not found"); return; }
        Plugin.Harmony.Patch(target, prefix: new HarmonyMethod(typeof(SmartMarkers).GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic)));
        Plugin.Log.LogInfo("Smart markers: on");
    }

    // Parameter names must match the game's: itemFilter, agentPos, availableMarkers, searchDepth, result, searchDepthCap, maxTier, worldInstanceFilter, activationContext.
    private static bool Prefix(ResourceManager __instance, ref WorldItemInstance __result,
        IItemFilter itemFilter, Vector3 agentPos, Il2CppSystem.Collections.Generic.List<HarvestMarker> availableMarkers,
        int searchDepth, ref ResourceManager.FindResourceResult result, int searchDepthCap, int maxTier,
        IWorldItemInstanceFilter worldInstanceFilter, InstanceActivationContext activationContext)
    {
        try
        {
            if (!Guard.On("Smart gathering") || !ActivitySampler.IsHost || availableMarkers == null || availableMarkers.Count == 0) return true;
            Calls++;
            var villager = NearestVillager(agentPos);
            var vKey = villager?.Pointer ?? IntPtr.Zero;
            var storage = villager?.GetWorkstation();
            var storagePos = storage != null ? storage.transform.position : agentPos;
            var now = Time.realtimeSinceStartup;

            // Marker-free mode: search around the station (nearest to the hut = shortest haul), markers only as fallback.
            // Order: memory spot (last find of this station) → around the hut, radius growing with misses → markers.
            if (Plugin.IgnoreMarkers.Value && storage != null && IsSurfaceGatherer(storage))
            {
                var misses = villager != null ? Misses.GetValueOrDefault(villager.GetName()) : 0;
                var radius = Mathf.Min(Plugin.WorldSearchRadius.Value * (1 + misses), Plugin.MaxSearchRadius.Value);
                WorldItemInstance near = null;
                var rr = result;
                var source = FindSource.MemorySpot;
                if (Hotspots.TryGetValue(storage.Pointer, out var spot))
                    near = __instance.FindResource(itemFilter, spot, HotspotRadius, searchDepth, out rr, maxTier, worldInstanceFilter, searchDepthCap, activationContext);
                if (near == null)
                {
                    source = FindSource.NearHut;
                    near = __instance.FindResource(itemFilter, storagePos, radius, searchDepth, out rr, maxTier, worldInstanceFilter, searchDepthCap, activationContext);
                }
                if (near != null)
                {
                    Hotspots[storage.Pointer] = near.GetPosition();
                    AddFind(villager, near.GetPosition(), storagePos, source);
                    __result = near; result = rr; AroundStation++;
                    if (villager != null) Misses[villager.GetName()] = 0;
                    return false;
                }
            }

            var scored = new List<(HarvestMarker m, float score, float sq)>(availableMarkers.Count);
            for (var i = 0; i < availableMarkers.Count; i++)
            {
                var m = availableMarkers[i];
                if (m == null) continue;
                var p = m.transform.position;
                var crowd = 0;
                foreach (var kv in LastMarker)
                    if (kv.Key != vKey && kv.Value.marker == m.Pointer && now - kv.Value.time < CrowdWindowSeconds) crowd++;
                var stick = LastMarker.TryGetValue(vKey, out var last) && last.marker == m.Pointer ? Plugin.StickBonus.Value : 0f;
                var score = Vector3.Distance(agentPos, p) + Plugin.StorageWeight.Value * Vector3.Distance(p, storagePos)
                            + Plugin.CrowdPenalty.Value * crowd - stick;
                scored.Add((m, score, (p - agentPos).sqrMagnitude));
            }
            if (scored.Count == 0) return true;
            var vanilla = scored.OrderBy(s => s.sq).First();
            scored.Sort((a, b) => a.score.CompareTo(b.score));

            WorldItemInstance found = null;
            HarvestMarker chosen = null;
            var r = result;
            foreach (var s in scored)
            {
                found = __instance.FindResource(itemFilter, agentPos, s.m, searchDepth, out r, searchDepthCap, maxTier, worldInstanceFilter, activationContext);
                if (found != null) { chosen = s.m; break; }
            }

            __result = found;
            result = r;

            if (villager != null)
            {
                Misses[villager.GetName()] = chosen != null ? 0 : Misses.GetValueOrDefault(villager.GetName()) + 1;
                if (chosen == null) LastMiss[villager.GetName()] = now;
            }
            if (chosen != null)
            {
                if (vKey != IntPtr.Zero) LastMarker[vKey] = (chosen.Pointer, now);
                if (chosen.Pointer != vanilla.m.Pointer) Changed++;
                AddFind(villager, found.GetPosition(), storagePos, FindSource.Marker);
            }
            Record(villager, chosen ?? scored[0].m, vanilla.m, chosen != null ? scored.First(s => s.m == chosen).score : scored[0].score, vanilla.score, chosen != null);
            return false;
        }
        catch (Exception e)
        {
            Fallbacks++;
            Guard.Fail("Smart gathering", e);
            return true;
        }
    }

    /// Wood / stone / forage huts only. Hunters keep their hunting grounds, miners their cave (marker type 0).
    private static bool IsSurfaceGatherer(Workstation ws)
    {
        var rs = ws.TryCast<ResourceStorage>();
        if (rs == null || !SupplyChainAudit.IsGatherer(rs)) return false;
        return !rs.requiredMarkerType.ToString().Contains("HUNTING");
    }

    internal enum FindSource { NearHut, MemorySpot, Marker }
    internal sealed class Find { public float Time; public string Villager; public Vector3 Pos; public float Haul; public FindSource Source; }
    internal static readonly List<Find> Finds = new(); // last 50, for overlay + panel stats

    private static void AddFind(Villager v, Vector3 pos, Vector3 hut, FindSource source)
    {
        Finds.Add(new Find { Time = Time.realtimeSinceStartup, Villager = v != null ? v.GetName() : "?", Pos = pos, Haul = Vector3.Distance(pos, hut), Source = source });
        if (Finds.Count > 50) Finds.RemoveAt(0);
    }

    private static Villager NearestVillager(Vector3 pos)
    {
        Villager best = null; var bestSq = 4f; // within 2 m of agentPos
        foreach (var v in ActivitySampler.Villagers)
        {
            if (v == null) continue;
            var sq = (v.transform.position - pos).sqrMagnitude;
            if (sq < bestSq) { bestSq = sq; best = v; }
        }
        return best;
    }

    private static void Record(Villager v, HarvestMarker chosen, HarvestMarker vanilla, float cs, float vs, bool found)
    {
        Recent.Add(new Pick
        {
            Time = Time.realtimeSinceStartup, Villager = v != null ? v.GetName() : "?", Chosen = Describe(chosen),
            Vanilla = Describe(vanilla), ChosenScore = cs, VanillaScore = vs, Found = found,
        });
        if (Recent.Count > 100) Recent.RemoveAt(0);
    }

    private static string Describe(HarvestMarker m)
    {
        var p = m.transform.position;
        return $"{m.AreaType}@({p.x:0},{p.z:0})";
    }
}
