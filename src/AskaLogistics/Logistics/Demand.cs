using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AskaLogistics.Audit;
using SandSailorStudio.Inventory;
using SSSGame;
using SSSGame.AI;
using UnityEngine;

namespace AskaLogistics.Logistics;

/// Phase 3: real demand = recipe inputs (BlueprintInfo.parts) of active crafting tasks.
/// Auto mode: a gatherer task for a needed item is raised to High; the player's original priority is restored when
/// the need is met. Originals are kept in priority_overrides.txt so a save made while boosted gets repaired on next load.
internal static class Demand
{
    internal sealed class Need { public ItemInfo Info; public int Needed, Stock; public string Stations, MadeAt = ""; public bool Gathered; }
    internal sealed class Boost
    {
        public ItemInfo Info; public string Hut; public int Original;
        public override string ToString() => $"{Info.Name} @ {Hut} (was {PriorityName(Original)})";
    }
    internal static string PriorityName(int p) => p switch { 0 => "High", 1 => "Medium", 2 => "Low", _ => "None" };

    internal static List<Need> Needs = new();
    internal static List<Need> All = new(); // every recipe input of an active task, short or not (Trend samples these)
    internal static readonly List<Boost> Boosted = new();
    internal sealed class Pause { public ItemInfo Info; public float Share; public int Original; }
    internal static readonly List<Pause> Paused = new(); // warehouse items paused because they fill too much space
    internal static float WarehouseFill = -1; // 0..1, -1 = no warehouse
    private const int None = 3;
    private const int High = 0;
    private static readonly Dictionary<IntPtr, (ResourceStorageTaskData task, string key, int original)> Overrides = new(); // task → original priority
    private static bool _saveHookOk;
    private static float _pausedUntil; // no boosting while the game saves

    /// Save-safety: the game hooks call this before writing a save, so a save never holds a boosted priority
    /// and loads fine without the mod. Boosting resumes on the next tick after the pause.
    internal static void RestoreAllForSave()
    {
        try
        {
            BorrowBuilders.ReturnAllForSave();
            foreach (var o in Overrides.Values) o.task.SetPriority(o.original);
            if (Overrides.Count > 0) Plugin.Log.LogInfo($"Demand: restored {Overrides.Count} priorities before save");
            Overrides.Clear();
            Boosted.Clear();
            SaveFile();
            _pausedUntil = Time.realtimeSinceStartup + 60f;
        }
        catch (Exception e) { Plugin.Log.LogError($"Demand restore before save failed: {e}"); }
    }

    internal static void PatchSave()
    {
        var sm = AskaLogistics.Discovery.TypeScanner.Resolve("SandSailorStudio.Storage.StorageManager");
        var prefix = new HarmonyLib.HarmonyMethod(typeof(Demand).GetMethod(nameof(RestoreAllForSave), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
        var n = 0;
        foreach (var m in HarmonyLib.AccessTools.GetDeclaredMethods(sm ?? typeof(object)))
            if (m.Name is "SaveCurrentSession" or "_SaveCurrentSession" or "WriteCurrentSession") { Plugin.Harmony.Patch(m, prefix: prefix); n++; }
        if (n == 0)
        {
            Guard.Disable("Auto priority", "save hook not found");
            return;
        }
        _saveHookOk = true;
        Plugin.Log.LogInfo($"Demand: save hook on {n} method(s)");
    }
    private static bool _restoredFromFile;
    private static string FilePath => Path.Combine(Plugin.OutDir, "priority_overrides.txt");

    internal static void Update()
    {
        if (!Guard.On("Auto priority")) return;
        try
        {
            var gathererTasks = new List<(ResourceStorage rs, ResourceStorageTaskData t)>();
            var warehouseTasks = new List<(ResourceStorage rs, ResourceStorageTaskData t)>();
            var containers = StockContainers();
            foreach (var rs in UnityEngine.Object.FindObjectsOfType<ResourceStorage>())
            {
                var gatherer = SupplyChainAudit.IsGatherer(rs);
                for (var i = 0; rs._taskDatas != null && i < rs._taskDatas.Count; i++)
                {
                    var t = rs._taskDatas[i]?.TryCast<ResourceStorageTaskData>();
                    if (t?.itemInfoQuantity?.itemInfo == null) continue;
                    if (gatherer) gathererTasks.Add((rs, t));
                    else if (rs.requiredMarkerType.ToString().Contains("SETTLEMENT")) warehouseTasks.Add((rs, t));
                }
            }
            if (gathererTasks.Count == 0) return; // main menu / loading: don't touch the overrides file
            if (!_restoredFromFile && ActivitySampler.IsHost) { RestoreFromFile(gathererTasks.Concat(warehouseTasks).ToList()); _restoredFromFile = true; }

            // ── demand: inputs of active crafting tasks, DemandBatches crafts ahead ──
            // Note: ignores stock of the product itself and stock inside workshops; upgrade when it over-asks.
            var needs = new Dictionary<int, Need>();
            var makers = new Dictionary<int, string>(); Workstation bloomery = null; // product id → stations with an active task for it
            foreach (var ws in UnityEngine.Object.FindObjectsOfType<Workstation>())
            {
                if (ws.TryCast<ResourceStorage>() != null) continue;
                // Bloomery: no crafting task or recipe result for its products (kiln → bloom block → anvil → hot iron bloom).
                // Note: matched by asset name containing "Bloom"; replace when the anvil's product is found in game data.
                if (ws.TryCast<Bloomstation>() != null) bloomery = ws;
                var tasks = ws.GetWorkstationTaskDatas();
                for (var i = 0; tasks != null && i < tasks.Count; i++)
                {
                    var t = tasks[i];
                    var bp = t?.itemInfoQuantity?.itemInfo?.TryCast<BlueprintInfo>();
                    if (bp?.parts == null || t.itemInfoQuantity.quantity <= 0) continue;
                    if (bp.result != null) AddMaker(makers, bp.result.id, ws);
                    foreach (var part in bp.parts)
                    {
                        if (part?.itemInfo == null) continue;
                        if (!needs.TryGetValue(part.itemInfo.id, out var n)) needs[part.itemInfo.id] = n = new Need { Info = part.itemInfo, Stations = "" };
                        n.Needed += part.quantity * Plugin.DemandBatches.Value;
                        var name = SupplyChainAudit.Nice(ws.name);
                        if (!n.Stations.Contains(name)) n.Stations += (n.Stations.Length > 0 ? ", " : "") + name;
                    }
                }
            }
            foreach (var n in needs.Values)
            {
                n.Stock = containers.Values.Sum(c => c.GetItemCount(n.Info));
                n.Gathered = gathererTasks.Any(g => g.t.itemInfoQuantity.itemInfo.id == n.Info.id);
                n.MadeAt = makers.GetValueOrDefault(n.Info.id, "");
                if (n.MadeAt.Length == 0 && bloomery != null && n.Info.name.Contains("Bloom")) n.MadeAt = SupplyChainAudit.Nice(bloomery.name);
            }
            All = needs.Values.ToList();
            Needs = needs.Values.Where(n => n.Stock < n.Needed).OrderBy(n => (float)n.Stock / n.Needed).ToList();

            // ── auto priority ──
            Boosted.Clear();
            var short_ = new HashSet<int>(Needs.Select(n => n.Info.id));
            foreach (var (rs, t) in gathererTasks)
            {
                var id = t.itemInfoQuantity.itemInfo.id;
                var boosted = Overrides.TryGetValue(t.Pointer, out var o);
                if (Plugin.AutoPriority.Value && _saveHookOk && ActivitySampler.IsHost && Time.realtimeSinceStartup >= _pausedUntil && short_.Contains(id) && t.priority != High && t.itemInfoQuantity.quantity > 0)
                {
                    if (!boosted) Overrides[t.Pointer] = (t, Key(rs, t), t.priority);
                    t.SetPriority(High);
                    boosted = true;
                }
                else if (boosted && (!short_.Contains(id) || !Plugin.AutoPriority.Value))
                {
                    t.SetPriority(o.original);
                    Overrides.Remove(t.Pointer);
                    boosted = false;
                }
                if (boosted) Boosted.Add(new Boost { Info = t.itemInfoQuantity.itemInfo, Hut = SupplyChainAudit.Nice(rs.name), Original = Overrides[t.Pointer].original });
            }
            BalanceWarehouse(warehouseTasks);
            SaveFile();
        }
        catch (Exception e) { Guard.Fail("Auto priority", e); }
    }

    /// Warehouse balance: when the warehouse is filling up, an item taking more than MaxSharePercent of its slots
    /// gets its warehouse task set to None, so haulers stop bringing it. Restored when it drops below 80 % of the limit.
    private static void BalanceWarehouse(List<(ResourceStorage rs, ResourceStorageTaskData t)> tasks)
    {
        Paused.Clear(); WarehouseFill = -1;
        if (tasks.Count == 0) return;
        var containers = new Dictionary<IntPtr, ItemContainer>();
        foreach (var (_, t) in tasks) { var c = t.storageSupply?.interaction?.Container; if (c != null) containers[c.Pointer] = c; }
        float total = containers.Values.Sum(c => c.capacity), used = containers.Values.Sum(c => c.GetAllUsedSlotsCount());
        if (total <= 0) return;
        WarehouseFill = used / total;
        var max = Plugin.WarehouseMaxShare.Value / 100f;
        var active = max > 0 && _saveHookOk && ActivitySampler.IsHost && Time.realtimeSinceStartup >= _pausedUntil;
        foreach (var (rs, t) in tasks)
        {
            var info = t.itemInfoQuantity.itemInfo;
            var share = containers.Values.Sum(c => c.GetUsedSlotsCount(info)) / total;
            var paused = Overrides.TryGetValue(t.Pointer, out var o);
            if (!paused && active && WarehouseFill >= 0.7f && share > max && t.priority != None)
            {
                Overrides[t.Pointer] = (t, Key(rs, t), t.priority);
                t.SetPriority(None);
                paused = true;
                Plugin.Log.LogInfo($"Warehouse: paused hauling {info.Name} ({share:P0} of space)");
            }
            else if (paused && (!active || share < max * 0.8f))
            {
                t.SetPriority(o.original);
                Overrides.Remove(t.Pointer);
                paused = false;
            }
            if (paused) Paused.Add(new Pause { Info = info, Share = share, Original = Overrides[t.Pointer].original });
        }
    }

    /// Every ItemContainer behind a ResourceStorage task (warehouses, huts, plain storages), one entry each.
    /// Note: workshop storage is not included (unknown API).
    internal static Dictionary<IntPtr, ItemContainer> StockContainers()
    {
        var containers = new Dictionary<IntPtr, ItemContainer>();
        foreach (var rs in UnityEngine.Object.FindObjectsOfType<ResourceStorage>())
            for (var i = 0; rs._taskDatas != null && i < rs._taskDatas.Count; i++)
            {
                var c = rs._taskDatas[i]?.TryCast<ResourceStorageTaskData>()?.storageSupply?.interaction?.Container;
                if (c != null) containers[c.Pointer] = c;
            }
        return containers;
    }

    private static void AddMaker(Dictionary<int, string> makers, int id, Workstation ws)
    {
        var st = SupplyChainAudit.Nice(ws.name);
        var cur = makers.GetValueOrDefault(id, "");
        if (!cur.Contains(st)) makers[id] = cur + (cur.Length > 0 ? ", " : "") + st;
    }

    private static string Key(ResourceStorage rs, ResourceStorageTaskData t)
    {
        var p = rs.transform.position;
        return $"{rs.name}@{p.x:0},{p.z:0}|{t.itemInfoQuantity.itemInfo.id}";
    }

    private static void SaveFile()
    {
        try
        {
            if (Overrides.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
            File.WriteAllLines(FilePath, Overrides.Values.Select(o => $"{o.key}|{o.original}"));
        }
        catch (Exception e) { Plugin.Log.LogWarning($"priority_overrides.txt not written: {e.Message}"); }
    }

    /// A save made while boosted stores High. Put the player's original priorities back first.
    private static void RestoreFromFile(List<(ResourceStorage rs, ResourceStorageTaskData t)> gathererTasks)
    {
        if (!File.Exists(FilePath)) return;
        var restored = 0;
        foreach (var line in File.ReadAllLines(FilePath))
        {
            var cut = line.LastIndexOf('|');
            if (cut < 0 || !int.TryParse(line[(cut + 1)..], out var original)) continue;
            var key = line[..cut];
            foreach (var (rs, t) in gathererTasks)
                if (Key(rs, t) == key) { t.SetPriority(original); restored++; }
        }
        File.Delete(FilePath);
        Plugin.Log.LogInfo($"Demand: restored {restored} original priorities from last session");
    }
}
