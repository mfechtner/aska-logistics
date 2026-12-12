using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AskaLogistics.Logistics;

/// Supply side of demand vs supply: stock of every recipe input, sampled once a minute.
/// Rate = newest − oldest stock over the window (net: made/gathered minus used). Real time, not game days.
/// Note: net only. Splitting produced vs consumed needs patches on crafting and gathering.
internal static class Trend
{
    internal sealed class Rate
    {
        public bool Ready;          // enough history for a rate
        public float PerWindow;     // stock change per TrendMinutes
        public float RunsOutMin;    // minutes until 0 at the current drop rate; -1 = not dropping
    }

    internal const float SampleSeconds = 60f;
    private const float MinSpanSeconds = 180f; // less history than this: "measuring"
    private static readonly Dictionary<int, Queue<(float t, int stock)>> History = new();
    private static readonly Dictionary<int, Rate> Last = new();

    internal static float WindowMinutes => Mathf.Max(2f, Plugin.TrendMinutes.Value);

    internal static Rate Get(int itemId) => Last.GetValueOrDefault(itemId);

    /// World unloaded or another save loaded: old stock numbers mean nothing there.
    internal static void Clear() { History.Clear(); Last.Clear(); }

    internal static void Sample()
    {
        var now = Time.realtimeSinceStartup;
        var window = WindowMinutes * 60f;
        var containers = Demand.StockContainers();
        if (containers.Count == 0) return;
        var seen = new HashSet<int>();
        foreach (var n in Demand.All)
        {
            var id = n.Info.id;
            if (!seen.Add(id)) continue;
            var stock = containers.Values.Sum(c => c.GetItemCount(n.Info));
            if (!History.TryGetValue(id, out var q)) History[id] = q = new Queue<(float, int)>();
            q.Enqueue((now, stock));
            while (q.Count > 1 && now - q.Peek().t > window + SampleSeconds / 2) q.Dequeue();
            Last[id] = Compute(q, stock, window);
        }
        // items no longer needed: drop their history
        foreach (var id in History.Keys.Where(k => !seen.Contains(k)).ToList()) { History.Remove(id); Last.Remove(id); }
    }

    private static Rate Compute(Queue<(float t, int stock)> q, int stock, float window)
    {
        var first = q.Peek();
        var span = Time.realtimeSinceStartup - first.t;
        if (span < MinSpanSeconds) return new Rate { Ready = false, RunsOutMin = -1 };
        var perSecond = (stock - first.stock) / span;
        return new Rate
        {
            Ready = true,
            PerWindow = perSecond * window,
            RunsOutMin = perSecond < 0 && stock > 0 ? stock / -perSecond / 60f : -1,
        };
    }
}
