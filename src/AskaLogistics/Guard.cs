using System;
using System.Collections.Generic;

namespace AskaLogistics;

/// Graceful degradation: each feature runs behind a name. After 3 errors (e.g. a game update renamed something)
/// that feature switches off for the session, the game runs vanilla for that part and the panel shows a warning.
internal static class Guard
{
    internal static readonly Dictionary<string, string> Off = new(); // feature → reason, shown in panel/HUD
    private static readonly Dictionary<string, int> Fails = new();
    private const int MaxFails = 3;

    internal static bool On(string feature) => !Off.ContainsKey(feature);

    internal static void Fail(string feature, Exception e)
    {
        var n = Fails[feature] = Fails.GetValueOrDefault(feature) + 1;
        if (n == 1) Plugin.Log.LogError($"{feature} failed: {e}");
        if (n >= MaxFails && On(feature)) Disable(feature, e.GetType().Name);
    }

    /// For things the mod can't find at start (patch target, method) – off right away.
    internal static void Disable(string feature, string reason)
    {
        Off[feature] = reason;
        Plugin.Log.LogWarning($"{feature} switched off ({reason}). The game runs normally for this part – maybe a game update; check for a mod update.");
    }

    internal static void Run(string feature, Action action)
    {
        if (!On(feature)) return;
        try { action(); }
        catch (Exception e) { Fail(feature, e); }
    }
}
