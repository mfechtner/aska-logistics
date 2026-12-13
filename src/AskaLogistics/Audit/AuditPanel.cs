using System.Collections.Generic;
using System;
using System.Linq;
using AskaLogistics.Logistics;
using SandSailorStudio.Inventory;
using UnityEngine;

namespace AskaLogistics.Audit;

/// HUD pill (top right), F8 panel (cards, bars, tiles), F9 world overlay. Display only: the game owns the mouse.
/// Flat shapes via Texture2D.whiteTexture tinted with GUI.color; labels get a 1 px shadow.
internal static class AuditPanel
{
    internal static bool Visible;
    internal enum Pages { Problems, Chain }
    internal static Pages Page;

    // palette
    private static readonly Color Bg = new(0.05f, 0.06f, 0.08f, 0.97f), Card = new(0.15f, 0.16f, 0.20f, 1f), Track = new(0.22f, 0.23f, 0.27f, 1f);
    private static readonly Color Red = new(0.95f, 0.38f, 0.36f), Yellow = new(0.98f, 0.78f, 0.30f), Green = new(0.45f, 0.85f, 0.45f),
        Cyan = new(0.35f, 0.85f, 0.88f), Blue = new(0.50f, 0.72f, 1f), Grey = new(0.80f, 0.82f, 0.86f);

    private const float Pad = 24f;
    private static GUIStyle _h1, _title, _body, _small, _chip, _hud, _cell;

    // ── setup ─────────────────────────────────────────────
    // Nothing is cached across frames: textures/styles we create get freed by IL2CPP's GC (ObjectCollectedException).
    // Styles are rebuilt per OnGUI call (cheap), and all shapes use Texture2D.whiteTexture, which the engine owns.

    private static void Init()
    {
        GUIStyle S(int size, Color c, bool bold = false, bool wrap = false)
        {
            var s = new GUIStyle(GUI.skin.label) { fontSize = size, richText = true, wordWrap = wrap, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0) };
            s.normal.textColor = c;
            return s;
        }
        _h1 = S(24, Color.white, bold: true);
        _title = S(18, Color.white, bold: true, wrap: true);
        _body = S(16, new Color(0.93f, 0.94f, 0.96f), wrap: true);
        _small = S(15, Grey, wrap: true);
        _chip = S(14, Color.white, bold: true); _chip.alignment = TextAnchor.MiddleCenter;
        _hud = S(17, Color.white, bold: true); _hud.alignment = TextAnchor.MiddleLeft;
        _cell = S(14, Color.white); _cell.clipping = TextClipping.Clip;
    }

    // ── primitives ────────────────────────────────────────

    /// Flat rect in colour c.
    private static void Box(Rect r, Color c)
    {
        var old = GUI.color; GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
    }

    /// Status marker: a small square with a dark outline.
    private static void Dot(Rect r, Color c) { Box(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), new Color(0, 0, 0, c.a * 0.6f)); Box(r, c); }

    /// Label with a 1 px dark shadow: readable on any background.
    private static void L(Rect r, string text, GUIStyle style) => L(r, new GUIContent(text), style);
    private static void L(Rect r, GUIContent content, GUIStyle style)
    {
        var shadow = new GUIStyle(style);
        shadow.normal.textColor = new Color(0, 0, 0, 0.85f);
        GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), System.Text.RegularExpressions.Regex.Replace(content.text, "</?color[^>]*>", ""), shadow);
        GUI.Label(r, content, style);
    }

    private static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

    private static float Chip(float right, float y, string text, Color c)
    {
        var w = _chip.CalcSize(new GUIContent(text)).x + 16;
        var r = new Rect(right - w, y, w, 24);
        Box(r, c);
        L(r, text, _chip);
        return w;
    }


    // ── HUD ───────────────────────────────────────────────

    // Hotbar widget, looked up every 2 s (a game object, not ours, so caching the proxy is safe).
    private static SSSGame.UI.QuickBarWidget _bar;
    private static float _nextBarLookup;

    /// Screen rect of the hotbar in GUI coordinates (y down), or null when it isn't shown.
    private static Rect? HotbarRect()
    {
        if ((_bar == null || _bar.WasCollected) && Time.realtimeSinceStartup >= _nextBarLookup)
        {
            _nextBarLookup = Time.realtimeSinceStartup + 2f;
            _bar = UnityEngine.Object.FindObjectOfType<SSSGame.UI.QuickBarWidget>();
        }
        if (_bar == null || _bar.WasCollected || !_bar.isActiveAndEnabled) return null;
        var rt = _bar.GetComponent<RectTransform>();
        if (rt == null) return null;
        var c = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
        rt.GetWorldCorners(c);
        var canvas = _bar.GetComponentInParent<Canvas>();
        var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        Vector3 lo = c[0], hi = c[2]; // bottom-left, top-right
        if (cam != null) { lo = cam.WorldToScreenPoint(lo); hi = cam.WorldToScreenPoint(hi); }
        return new Rect(lo.x, Screen.height - hi.y, hi.x - lo.x, hi.y - lo.y);
    }

    /// Condensed status right of the hotbar: no background, shadowed text only.
    internal static void DrawHud()
    {
        if (!Plugin.ShowHud.Value || Visible) return;
        var bar = HotbarRect();
        if (bar == null) return; // menu / loading / hotbar hidden: show nothing
        Init();
        var p = SupplyChainAudit.Problems; var wn = SupplyChainAudit.Warnings;
        var finds = SmartMarkers.Finds;
        var near = finds.Count == 0 ? 0 : 100 * finds.Count(f => f.Source != SmartMarkers.FindSource.Marker) / finds.Count;
        var parts = new List<string>
        {
            p > 0 ? $"<color=#{Hex(Red)}>● {p} problem{(p == 1 ? "" : "s")}</color>" : wn > 0 ? $"<color=#{Hex(Yellow)}>● {wn} warn</color>" : $"<color=#{Hex(Green)}>● ok</color>",
        };
        if (!ActivitySampler.IsHost) parts.Add($"<color=#{Hex(Grey)}>view only</color>");
        if (Guard.Off.Count > 0) parts.Add($"<color=#{Hex(Yellow)}>⚠ {Guard.Off.Count} off</color>");
        if (Demand.Boosted.Count > 0) parts.Add($"↑{Demand.Boosted.Count} high");
        if (finds.Count > 0) parts.Add($"{near}% near hut");
        var text = string.Join($"<color=#{Hex(Grey)}> · </color>", parts) + $"<color=#{Hex(Grey)}>   {Plugin.PanelKey.Value}</color>";
        var size = _small.CalcSize(new GUIContent(text));
        var r = bar.Value;
        // right of the hotbar, vertically centred; if no room, left of it
        var x = r.xMax + 16;
        if (x + size.x > Screen.width - 8) x = r.xMin - 16 - size.x;
        L(new Rect(x, r.center.y - size.y / 2, size.x + 4, size.y), text, _small);
    }

    // ── panel ─────────────────────────────────────────────

    internal static void Draw()
    {
        if (!Visible) return;
        Init();
        // full screen, two columns: problems + smart fixes left, crafting needs right
        var x = 24f; var y = 24f; var W = Screen.width - 48f;
        Box(new Rect(x, y, W, Screen.height - 48f), Bg);
        x += Pad; y += Pad; var w = W - 2 * Pad;

        // header
        L(new Rect(x, y, w, 30), $"Logistics <size=15><color=#{Hex(Grey)}>v{Plugin.Version}</color></size>", _h1);
        var p = SupplyChainAudit.Problems; var wn = SupplyChainAudit.Warnings;
        var right = x + w;
        right -= Chip(right, y + 3, p > 0 ? $"{p} problems" : "no problems", p > 0 ? Red : Green) + 6;
        if (wn > 0) right -= Chip(right, y + 3, $"{wn} warnings", Yellow) + 6;
        Tabs(x + 260, y + 3);
        y += 34;
        if (Page == Pages.Chain)
        {
            Legend(x + w, y);
            y = Hint(x, y, w - 460, $"What your active crafting tasks need, from raw items (left) to products (right). {Plugin.PanelKey.Value}: next page · Esc closes.");
            DrawChain(x, y + 8, w, Screen.height - 48f - Pad - (y + 8));
            return;
        }
        y = Hint(x, y, w, "Watches your production chain, helps gatherers work closer to their hut, and raises the priority of " +
                          $"items your crafting needs. Checked {SupplyChainAudit.LastRun:HH:mm} · {Plugin.PanelKey.Value}: next page · Esc closes.");
        y += 8;

        var top = y; var colW = (w - 2 * Pad) / 3; var xs = x + colW + Pad; var x2 = xs + colW + Pad; w = colW; // 3 columns: problems | smart fixes | needs
        // problems: one compact row each
        var issues = SupplyChainAudit.Last.Where(i => i.Severity > 0).ToList();
        y = Section(x, y, w, issues.Count == 0 ? "Problems · none" : "Problems", issues.Count == 0 ? Green : Red);
        var groups = GroupIssues(issues);
        for (var gi = 0; gi < groups.Count; gi++)
        {
            if (y > Screen.height - 110) { y = Hint(x, y, w, $"+{groups.Count - gi} more in BepInEx/AskaLogistics/audit_*.md"); break; }
            y = IssueRow(x, y, w, groups[gi]);
        }

        // what the mod did on its own
        y = Section(xs, top, w, "Smart fixes", Green);
        if (!ActivitySampler.IsHost) y = Hint(xs, y, w, $"<color=#{Hex(Yellow)}>You are not the host:</color> the mod only shows information. The host's game runs the villagers – install it there to get the smart fixes.");
        foreach (var f in SmartFixes())
        {
            var off = !Guard.On(f.guard);
            var mark = off ? $"<color=#{Hex(Yellow)}>⚠</color>" : !f.enabled ? $"<color=#{Hex(Grey)}>–</color>" : f.acting ? $"<color=#{Hex(Green)}>✓</color>" : $"<color=#{Hex(Grey)}>○</color>";
            var status = off ? $"off ({Guard.Off[f.guard]}) – game runs normally for this part" : !f.enabled ? "disabled in config" : f.status;
            y = FixRow(xs, y, w, $"<b>{f.name}</b>  <color=#{Hex(Grey)}>{status}</color>", mark + "  ");
            if (f.name.StartsWith("Raise") && !off) foreach (var b in Demand.Boosted) y = BoostRow(xs + 24, y, w - 24, b);
        }
        var listed = SmartFixes().Select(f => f.guard).ToHashSet();
        foreach (var kv in Guard.Off.Where(kv => !listed.Contains(kv.Key)))
            y = FixRow(xs, y, w, $"<b>{kv.Key}</b>  <color=#{Hex(Grey)}>off ({kv.Value}) – game runs normally for this part</color>", $"<color=#{Hex(Yellow)}>⚠</color>  ");

        // right column: demand
        var ry = Section(x2, top, w, "Needed for crafting", Blue);
        if (Demand.Needs.Count == 0) Hint(x2, ry, w, "No active crafting task is short on anything.");
        foreach (var n in Demand.Needs)
        {
            if (ry > Screen.height - 80) { Hint(x2, ry, w, "… more in /demand"); break; }
            ry = NeedRow(x2, ry, w, n);
        }

    }

    /// "Problems | Chain" tabs: the current page is filled, the other outlined in grey.
    private static void Tabs(float x, float y)
    {
        foreach (var (page, label) in new[] { (Pages.Problems, "Problems"), (Pages.Chain, "Chain") })
        {
            var wTab = _chip.CalcSize(new GUIContent(label)).x + 20;
            var r = new Rect(x, y, wTab, 24);
            if (page == Page) Box(r, Blue * new Color(0.6f, 0.6f, 0.6f, 1f));
            else { Box(r, Track); Box(new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2), Bg); }
            L(r, label, _chip);
            x += wTab + 6;
        }
    }

    // ── chain page ────────────────────────────────────────

    private static Color NodeColor(Chain.Node n) =>
        n.Final ? Blue : !n.Supplied && n.In.Count == 0 ? Red : n.Short ? Yellow : Green;

    /// Columns by crafting step, one box per item, right-angled lines from each input to its product.
    /// A step with more items than fit vertically wraps into extra sub-columns while there is width left.
    private static void DrawChain(float x, float y, float w, float h)
    {
        var nodes = Chain.Nodes;
        if (nodes.Count == 0) { Hint(x, y, w, "No active crafting task. Open a workshop and set a task quantity above 0."); return; }

        const float gap = 56f, subGap = 10f, boxH = 50f, vgap = 10f, headH = 26f;
        var cols = Chain.Columns;
        var maxRows = Mathf.Max(1, Mathf.FloorToInt((h - headH - 24) / (boxH + vgap)));
        var byCol = Enumerable.Range(0, cols).Select(d => nodes.Where(n => n.Depth == d).OrderBy(n => n.Row).ToList()).ToArray();

        // sub-columns per step: as many as needed, then shrink the biggest steps until everything fits the width
        var subs = byCol.Select(c => Mathf.Max(1, Mathf.CeilToInt(c.Count / (float)maxRows))).ToArray();
        const float minW = 150f, maxW = 260f;
        float Width(float bw) => subs.Sum(n => n * bw + (n - 1) * subGap) + (cols - 1) * gap;
        while (Width(minW) > w && subs.Max() > 1) subs[Array.IndexOf(subs, subs.Max())]--;
        var boxW = Mathf.Clamp((w - (cols - 1) * gap - subs.Sum(n => (n - 1) * subGap)) / subs.Sum(), minW, maxW);

        var colX = new float[cols];
        for (var d = 0; d < cols; d++)
        {
            colX[d] = d == 0 ? x : colX[d - 1] + subs[d - 1] * (boxW + subGap) - subGap + gap;
            L(new Rect(colX[d], y, boxW, 22), d == 0 ? "<b>Raw</b>" : $"<b>Step {d}</b>", _small);
        }
        y += headH;

        // place boxes; rows past the screen are counted, not drawn
        var rects = new Dictionary<Chain.Node, Rect>();
        var lane = new Dictionary<Chain.Node, int>();
        var hidden = new int[cols];
        for (var d = 0; d < cols; d++)
            for (var i = 0; i < byCol[d].Count; i++)
            {
                var n = byCol[d][i];
                lane[n] = i;
                var sub = i / maxRows;
                if (sub >= subs[d]) { hidden[d]++; continue; }
                rects[n] = new Rect(colX[d] + sub * (boxW + subGap), y + i % maxRows * (boxH + vgap), boxW, boxH);
            }

        // lines first, so boxes sit on top. Each product gets its own vertical lane in the gap before its step;
        // lines from inputs that are fine are faint, lines from short inputs are coloured, so bottlenecks stand out.
        const int lanes = 10;
        foreach (var kv in rects)
        {
            var to = kv.Value;
            var midX = colX[kv.Key.Depth] - gap + 6 + lane[kv.Key] % lanes * (gap - 12) / (lanes - 1);
            foreach (var src in kv.Key.In)
            {
                if (!rects.TryGetValue(src, out var from)) continue;
                var c = NodeColor(src);
                var lineC = c == Green || c == Blue ? new Color(0.55f, 0.57f, 0.62f, 0.35f) : new Color(c.r, c.g, c.b, 0.9f);
                Elbow(new Vector2(from.xMax, from.center.y), new Vector2(to.x, to.center.y), Mathf.Max(midX, from.xMax + 2), lineC);
            }
        }

        foreach (var kv in rects) NodeBox(kv.Value, kv.Key);
        for (var d = 0; d < cols; d++)
            if (hidden[d] > 0) L(new Rect(colX[d], y + maxRows * (boxH + vgap), boxW, 20), $"+{hidden[d]} more", _small);
    }

    /// Colour key, right-aligned so it ends at `right`.
    private static void Legend(float right, float y)
    {
        foreach (var (c, t) in new[] { (Red, "nobody supplies it"), (Yellow, "low"), (Green, "enough"), (Blue, "product") }) // drawn right to left
        {
            var tw = _small.CalcSize(new GUIContent(t)).x;
            right -= tw + 4; L(new Rect(right, y, tw + 4, 20), t, _small);
            right -= 16; Dot(new Rect(right, y + 5, 10, 10), c); right -= 14;
        }
    }

    /// Right-angled line: across to midX, up or down, across to the target.
    private static void Elbow(Vector2 a, Vector2 b, float midX, Color c)
    {
        const float t = 2f;
        Box(new Rect(a.x, a.y - t / 2, midX - a.x, t), c);
        Box(new Rect(midX - t / 2, Mathf.Min(a.y, b.y) - t / 2, t, Mathf.Abs(b.y - a.y) + t), c);
        Box(new Rect(midX, b.y - t / 2, b.x - midX, t), c);
    }

    private static void NodeBox(Rect r, Chain.Node n)
    {
        var c = NodeColor(n);
        Box(r, Card);
        Box(new Rect(r.x, r.y, 4, r.height), c);
        L(new Rect(r.x + 10, r.y + 4, r.width - 14, 20), $"<b>{n.Info.Name}</b>", _cell);
        var stock = n.Final ? $"{n.Stock} in stock" : $"<color=#{Hex(c)}>{n.Stock}/{n.Needed}</color>";
        var who = n.MadeAt.Length > 0 ? n.MadeAt : n.GatheredAt.Length > 0 ? n.GatheredAt : n.In.Count == 0 ? "nobody supplies it" : "";
        L(new Rect(r.x + 10, r.y + 26, r.width - 14, 20), $"{stock} <color=#{Hex(Grey)}>· {who}</color>", _cell);
    }

    private static float Section(float x, float y, float w, string title, Color c)
    {
        Box(new Rect(x, y + 4, 5, 20), c);
        L(new Rect(x + 14, y + 2, w, 26), title, _title);
        return y + 30;
    }

    private static float Hint(float x, float y, float w, string text)
    {
        var c = new GUIContent(text);
        var h = _small.CalcHeight(c, w);
        L(new Rect(x, y, w, h), c, _small);
        return y + h + 8;
    }

    private sealed class IssueGroup { public int Severity; public string Text, Fix; public readonly List<string> Who = new(); }

    /// Same problem text → one row listing everyone affected. Most severe first, then most affected.
    private static List<IssueGroup> GroupIssues(List<SupplyChainAudit.Issue> issues)
    {
        var byKey = new Dictionary<string, IssueGroup>(); // plain loop: tuple/anonymous LINQ keys trip the interop NullableAttribute clash
        foreach (var i in issues)
        {
            var key = i.Severity + "|" + i.Text;
            if (!byKey.TryGetValue(key, out var g)) byKey[key] = g = new IssueGroup { Severity = i.Severity, Text = i.Text, Fix = i.Fix };
            if (i.Who != null && !g.Who.Contains(i.Who)) g.Who.Add(i.Who);
        }
        var list = byKey.Values.ToList();
        list.Sort((a, b) => a.Severity != b.Severity ? b.Severity.CompareTo(a.Severity) : b.Who.Count.CompareTo(a.Who.Count));
        return list;
    }

    private static float IssueRow(float x, float y, float w, IssueGroup g)
    {
        var c = g.Severity == 2 ? Red : Yellow;
        var count = g.Who.Count > 1 ? $" <color=#{Hex(Grey)}>×{g.Who.Count}</color>" : "";
        var who = g.Who.Count == 0 ? "" : $"\n<color=#{Hex(Grey)}>{string.Join(", ", g.Who)}</color>";
        var fix = g.Fix == null ? "" : $"\n<color=#{Hex(Blue)}>→ {g.Fix}</color>";
        var text = new GUIContent($"<b>{g.Text}</b>{count}{who}{fix}");
        var h = _body.CalcHeight(text, w - 20) + 8;
        Box(new Rect(x, y, w, h), Card);
        Box(new Rect(x, y, 4, h), c);
        L(new Rect(x + 12, y + 4, w - 20, h), text, _body);
        return y + h + 3;
    }

    /// Two lines: item, stock bar, who supplies it; then the stations that need it and the stock trend.
    private static float NeedRow(float x, float y, float w, Demand.Need n)
    {
        const float h = 52;
        Box(new Rect(x, y, w, h), Card);
        L(new Rect(x + 12, y + 4, w - 290, 24), $"<b>{n.Info.Name}</b>", _body);
        var frac = n.Needed == 0 ? 1f : Mathf.Clamp01((float)n.Stock / n.Needed);
        var bar = new Rect(x + w - 270, y + 11, 70, 8);
        Box(bar, Track);
        if (frac > 0) Box(new Rect(bar.x, bar.y, Mathf.Max(6, bar.width * frac), bar.height), frac < 0.34f ? Red : frac < 0.67f ? Yellow : Green);
        L(new Rect(bar.xMax + 6, y + 4, 70, 24), $"{n.Stock}/{n.Needed}", _body);
        if (Demand.Boosted.Any(b => b.Info.id == n.Info.id)) Chip(x + w - 6, y + 3, "↑ High", new Color(0.25f, 0.55f, 0.3f));
        else if (!n.Gathered && n.MadeAt.Length > 0) Chip(x + w - 6, y + 3, "made at " + n.MadeAt, new Color(0.2f, 0.35f, 0.6f));
        else if (!n.Gathered) Chip(x + w - 6, y + 3, "nobody supplies it", new Color(0.55f, 0.2f, 0.2f));
        var trend = TrendText(Trend.Get(n.Info.id));
        var tw = _small.CalcSize(new GUIContent(trend)).x;
        L(new Rect(x + 12, y + 29, w - tw - 36, 20), $"for {n.Stations}", _small);
        L(new Rect(x + w - tw - 10, y + 29, tw + 4, 20), trend, _small);
        return y + h + 3;
    }

    /// "↓ −6 / 10 min · runs out ~25 min" (red), "↑ +12 / 10 min" (green), "→ steady", "measuring…" (grey).
    private static string TrendText(Trend.Rate r)
    {
        var win = $"{Trend.WindowMinutes:0} min";
        if (r == null || !r.Ready) return "measuring…";
        var d = Mathf.RoundToInt(r.PerWindow);
        if (d == 0) return "→ steady";
        if (d > 0) return $"<color=#{Hex(Green)}>↑ +{d} / {win}</color>";
        var outIn = r.RunsOutMin < 0 ? "" : r.RunsOutMin < 1 ? " · runs out now" : $" · runs out ~{(r.RunsOutMin < 60 ? $"{r.RunsOutMin:0} min" : $"{r.RunsOutMin / 60:0.#} h")}";
        return $"<color=#{Hex(Red)}>↓ −{-d} / {win}{outIn}</color>";
    }

    /// One line per automatic action, so the player sees what the mod changed.
    /// Every smart feature, always listed: ✓ acting now, ○ nothing to do, ⚠ off.
    private static List<(string name, string guard, bool enabled, bool acting, string status)> SmartFixes()
    {
        var finds = SmartMarkers.Finds;
        int near = finds.Count(f => f.Source != SmartMarkers.FindSource.Marker);
        var widened = SmartMarkers.RecentMisses(1).Select(m => $"{m.Key} {Mathf.Min(Plugin.WorldSearchRadius.Value * (1 + m.Value), Plugin.MaxSearchRadius.Value):0} m").ToList();
        return new()
        {
            ("Gather near the hut", "Smart gathering", Plugin.SmartMarkersEnabled.Value && Plugin.IgnoreMarkers.Value, near > 0,
                near > 0 ? $"{near} of last {finds.Count} finds near the hut, avg haul {finds.Where(f => f.Source != SmartMarkers.FindSource.Marker).Average(f => f.Haul):0} m" : "no gathering yet"),
            ("Smarter marker choice", "Smart gathering", Plugin.SmartMarkersEnabled.Value, SmartMarkers.Changed > 0,
                SmartMarkers.Changed > 0 ? $"picked a closer marker {SmartMarkers.Changed}×" : "game's pick was already best"),
            ("Search wider when nothing is close", "Wider search", Plugin.WorldSearchRadius.Value > 0, widened.Count > 0,
                widened.Count > 0 ? string.Join(", ", widened) : "everyone finds things close by"),
            ("Raise priority for crafting needs", "Auto priority", Plugin.AutoPriority.Value, Demand.Boosted.Count > 0,
                Demand.Boosted.Count > 0 ? $"{Demand.Boosted.Count} gatherer task(s) raised to High" : "nothing short"),
            ("Warehouse balance", "Auto priority", Plugin.WarehouseMaxShare.Value > 0, Demand.Paused.Count > 0,
                Demand.WarehouseFill < 0 ? "no warehouse" : $"{Demand.WarehouseFill:P0} full · " + (Demand.Paused.Count == 0
                    ? $"no item over {Plugin.WarehouseMaxShare.Value:0} %"
                    : "paused " + string.Join(", ", Demand.Paused.Select(p => $"{p.Info.Name} ({p.Share:P0}, was {Demand.PriorityName(p.Original)})")))),
            ("Idle workers help builders", "Idle workers build", Plugin.BorrowIdle.Value, BorrowBuilders.Loans.Count > 0,
                BorrowBuilders.Loans.Count > 0 ? string.Join(", ", BorrowBuilders.Loans.Select(l => $"{l.V.GetName()} ({SupplyChainAudit.Nice(l.Home.name)})"))
                    : $"nobody idle for {Plugin.BorrowIdleMinutes.Value:0} min, or nothing to build"),
            ("Save safety", "Auto priority", true, false, "all changes are undone before the game saves"),
        };
    }

    private static float BoostRow(float x, float y, float w, Demand.Boost b)
    {
        const float h = 28;
        Box(new Rect(x, y, w, h), Card);
        L(new Rect(x + 12, y + 3, w - 180, 24), $"<b>{b.Info.Name}</b> <color=#{Hex(Grey)}>at {b.Hut}</color>", _body);
        var right = x + w - 6;
        right -= Chip(right, y + 2, "High", new Color(0.25f, 0.55f, 0.3f)) + 4;
        L(new Rect(right - 22, y + 3, 20, 24), "→", _body);
        Chip(right - 26, y + 2, Demand.PriorityName(b.Original), Track);
        return y + h + 3;
    }

    private static float FixRow(float x, float y, float w, string text, string mark = null)
    {
        var c = new GUIContent((mark ?? $"<color=#{Hex(Green)}>✓</color>  ") + text);
        var h = _body.CalcHeight(c, w - 12) + 6;
        L(new Rect(x + 4, y + 3, w - 12, h), c, _body);
        return y + h;
    }

}
