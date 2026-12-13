using System;
using System.Collections.Generic;
using System.Linq;
using AskaLogistics.Audit;
using SandSailorStudio.Inventory;
using SSSGame;
using SSSGame.AI;

namespace AskaLogistics.Logistics;

/// Supply chain graph: items as nodes, recipe input → product as edges.
/// Built from active crafting tasks (quantity > 0) only, so the graph shows what the settlement is making now.
/// Column (Depth) = longest chain of crafting steps from a raw item.
/// Note: same gaps as Demand: hunters' meat isn't linked, bloomery matched by name, workshop storage not counted.
internal static class Chain
{
    internal sealed class Node
    {
        public ItemInfo Info;
        public int Stock, Needed, Depth, Row, Group = -1; // Row counts across all bands
        public string MadeAt = "", GatheredAt = "";
        public readonly List<Node> In = new(), Out = new();
        public bool Final => Out.Count == 0;
        public bool Supplied => MadeAt.Length > 0 || GatheredAt.Length > 0;
        public bool Short => !Final && Stock < Needed;
    }

    internal static List<Node> Nodes = new();
    internal static int Columns, Rows, Groups;

    internal static void Build()
    {
        var byId = new Dictionary<int, Node>();
        Node Get(ItemInfo info)
        {
            if (!byId.TryGetValue(info.id, out var n)) byId[info.id] = n = new Node { Info = info };
            return n;
        }

        // ── recipes of active crafting tasks ──
        Workstation bloomery = null;
        foreach (var ws in UnityEngine.Object.FindObjectsOfType<Workstation>())
        {
            if (ws.TryCast<ResourceStorage>() != null) continue;
            if (ws.TryCast<Bloomstation>() != null) bloomery = ws;
            var tasks = ws.GetWorkstationTaskDatas();
            for (var i = 0; tasks != null && i < tasks.Count; i++)
            {
                var t = tasks[i];
                var bp = t?.itemInfoQuantity?.itemInfo?.TryCast<BlueprintInfo>();
                if (bp?.parts == null || bp.result == null || t.itemInfoQuantity.quantity <= 0) continue;
                var product = Get(bp.result);
                Add(ref product.MadeAt, SupplyChainAudit.Nice(ws.name));
                foreach (var part in bp.parts)
                {
                    if (part?.itemInfo == null) continue;
                    var input = Get(part.itemInfo);
                    input.Needed += part.quantity * Plugin.DemandBatches.Value;
                    if (!input.Out.Contains(product)) { input.Out.Add(product); product.In.Add(input); }
                }
            }
        }
        if (byId.Count == 0) { Nodes = new List<Node>(); Columns = 0; return; }

        // ── gatherers (only items already in the graph) + stock ──
        var containers = new Dictionary<IntPtr, ItemContainer>();
        foreach (var rs in UnityEngine.Object.FindObjectsOfType<ResourceStorage>())
        {
            var gatherer = SupplyChainAudit.IsGatherer(rs);
            for (var i = 0; rs._taskDatas != null && i < rs._taskDatas.Count; i++)
            {
                var t = rs._taskDatas[i]?.TryCast<ResourceStorageTaskData>();
                var c = t?.storageSupply?.interaction?.Container;
                if (c != null) containers[c.Pointer] = c;
                var info = t?.itemInfoQuantity?.itemInfo;
                if (!gatherer || info == null || t.itemInfoQuantity.quantity <= 0 || t.priority >= 3) continue;
                if (byId.TryGetValue(info.id, out var n)) Add(ref n.GatheredAt, SupplyChainAudit.Nice(rs.name));
            }
        }
        foreach (var n in byId.Values)
        {
            n.Stock = containers.Values.Sum(c => c.GetItemCount(n.Info));
            // Bloomery products have no recipe result (see Demand)
            if (n.MadeAt.Length == 0 && bloomery != null && n.Info.name.Contains("Bloom")) n.MadeAt = SupplyChainAudit.Nice(bloomery.name);
        }

        // ── depth = longest path from a raw item; capped passes guard against recipe loops ──
        var nodes = byId.Values.ToList();
        foreach (var n in nodes) if (n.MadeAt.Length > 0) n.Depth = 1; // crafted, even when its inputs can't be read (some cooking recipes, bloomery)
        for (var pass = 0; pass < nodes.Count; pass++)
        {
            var changed = false;
            foreach (var a in nodes)
                foreach (var b in a.Out)
                    if (b.Depth < a.Depth + 1 && a.Depth + 1 < nodes.Count) { b.Depth = a.Depth + 1; changed = true; }
            if (!changed) break;
        }

        // ── groups: connected items form one band across all columns, biggest band on top ──
        Columns = nodes.Max(n => n.Depth) + 1;
        var groups = new List<List<Node>>();
        foreach (var start in nodes.OrderBy(n => n.Info.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (start.Group >= 0) continue;
            var g = new List<Node>(); var todo = new Stack<Node>(); todo.Push(start); start.Group = 0;
            while (todo.Count > 0)
            {
                var n = todo.Pop(); g.Add(n);
                foreach (var m in n.In.Concat(n.Out)) if (m.Group < 0) { m.Group = 0; todo.Push(m); }
            }
            groups.Add(g);
        }
        groups = groups.OrderByDescending(g => g.Count).ToList();

        // ── order inside a band: barycenter sweeps (each item moves towards the rows of its neighbours → straighter lines) ──
        Rows = 0;
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var cols = Enumerable.Range(0, Columns).Select(d => groups[gi].Where(n => n.Depth == d)
                .OrderBy(n => n.Info.Name, StringComparer.OrdinalIgnoreCase).ToList()).ToArray();
            void Index() { foreach (var c in cols) for (var r = 0; r < c.Count; r++) c[r].Row = r; }
            Index();
            for (var sweep = 0; sweep < 6; sweep++)
            {
                for (var d = 1; d < Columns; d++) { cols[d] = cols[d].OrderBy(n => n.In.Count > 0 ? n.In.Average(i => i.Row) : n.Row).ToList(); Index(); }
                for (var d = Columns - 2; d >= 0; d--) { cols[d] = cols[d].OrderBy(n => n.Out.Count > 0 ? n.Out.Average(o => o.Row) : n.Row).ToList(); Index(); }
            }
            foreach (var n in groups[gi]) { n.Group = gi; n.Row += Rows; } // band offset
            Rows += cols.Max(c => c.Count);
        }
        Groups = groups.Count;
        Nodes = nodes;
    }

    private static void Add(ref string list, string name)
    {
        if (list.Split(", ").Contains(name)) return;
        list += (list.Length > 0 ? ", " : "") + name;
    }
}
