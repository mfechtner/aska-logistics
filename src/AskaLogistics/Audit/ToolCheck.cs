using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SandSailorStudio.Inventory;
using SSSGame;

namespace AskaLogistics.Audit;

/// "Worse tool than you have": a worker holds a tool for their job while a higher tier of the same kind
/// lies in storage. Rule: the best tool *in storage now*, so the player can fix it at once.
/// The job's tools = items the game itself says the job needs (workstation.IsItemNeededByVillager).
/// Same kind = same ItemInfo.category.
/// Note: villager.GetInventory()'s type isn't known yet, so its GetItemCount is found by reflection.
/// Check what the game reports with the dev route /villager-items before trusting the result.
internal static class ToolCheck
{
    internal sealed class Row
    {
        public string Villager, Station, Item, Category; public int Tier, Held, Stock; public bool Needed;
    }

    internal sealed class Finding { public string Villager, Station, Held, Better; }

    private static MethodInfo _invCount; // GetItemCount(ItemInfo) on whatever GetInventory() returns
    private static Type _invType;

    /// Every tiered item a villager holds or their job needs, with stock in storage. Shared by the check and /villager-items.
    internal static List<Row> Scan(string onlyVillager = null)
    {
        var rows = new List<Row>();
        var tiered = new List<ItemInfo>();
        foreach (var info in UnityEngine.Resources.FindObjectsOfTypeAll<ItemInfo>())
            if (info != null && Tier(info) > 0) tiered.Add(info);
        if (tiered.Count == 0) return rows;

        var containers = StorageContainers();
        var stock = new Dictionary<int, int>();
        foreach (var info in tiered) stock[info.id] = containers.Sum(c => c.GetItemCount(info));

        foreach (var v in UnityEngine.Object.FindObjectsOfType<Villager>())
        {
            var name = v.GetName();
            if (onlyVillager != null && !string.Equals(name, onlyVillager, StringComparison.OrdinalIgnoreCase)) continue;
            var ws = v.GetWorkstation();
            if (ws == null) continue;
            var inv = v.GetInventory();
            foreach (var info in tiered)
            {
                var held = HeldCount(inv, info);
                var needed = ws.IsItemNeededByVillager(info, v);
                if (held <= 0 && !needed) continue;
                rows.Add(new Row
                {
                    Villager = name, Station = SupplyChainAudit.Nice(ws.name), Item = info.Name, Category = Category(info),
                    Tier = Tier(info), Held = held, Stock = stock.GetValueOrDefault(info.id), Needed = needed,
                });
            }
        }
        return rows;
    }

    /// Per villager and category: the best tier they hold for their job vs the best needed tier in storage.
    internal static List<Finding> Run()
    {
        var found = new List<Finding>();
        foreach (var g in Scan().GroupBy(r => r.Villager + "|" + r.Category))
        {
            var held = g.Where(r => r.Held > 0 && r.Needed).OrderByDescending(r => r.Tier).FirstOrDefault();
            if (held == null) continue; // holds no tool of this kind: the game's own complaint covers that
            var better = g.Where(r => r.Needed && r.Stock > 0 && r.Tier > held.Tier).OrderByDescending(r => r.Tier).FirstOrDefault();
            if (better != null) found.Add(new Finding { Villager = held.Villager, Station = held.Station, Held = held.Item, Better = better.Item });
        }
        return found;
    }

    /// Every ItemContainer behind a ResourceStorage task (warehouses, huts, plain storages), one entry each.
    private static List<ItemContainer> StorageContainers()
    {
        var byPtr = new Dictionary<IntPtr, ItemContainer>();
        foreach (var rs in UnityEngine.Object.FindObjectsOfType<ResourceStorage>())
            for (var i = 0; rs._taskDatas != null && i < rs._taskDatas.Count; i++)
            {
                var c = rs._taskDatas[i]?.TryCast<SSSGame.AI.ResourceStorageTaskData>()?.storageSupply?.interaction?.Container;
                if (c != null) byPtr[c.Pointer] = c;
            }
        return byPtr.Values.ToList();
    }

    private static int HeldCount(object inv, ItemInfo info)
    {
        if (inv == null) return 0;
        if (_invType != inv.GetType())
        {
            _invType = inv.GetType();
            _invCount = _invType.GetMethod("GetItemCount", new[] { typeof(ItemInfo) });
            if (_invCount == null) throw new MissingMethodException(_invType.FullName, "GetItemCount(ItemInfo)");
        }
        return Convert.ToInt32(_invCount.Invoke(inv, new object[] { info }));
    }

    // tier / category: int or enum in the game; Convert works for both
    internal static int Tier(ItemInfo i) => Convert.ToInt32(i.tier);
    private static string Category(ItemInfo i) => (object)i.category is UnityEngine.Object o ? o.name : Convert.ToString(i.category) ?? "?";
}
