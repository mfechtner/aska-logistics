using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace AskaLogistics.Discovery;

/// Postfix-logs calls to methods listed in config TraceMethods → trace.log. Rate-limited per method.
internal static class MethodTracer
{
    private const int MaxPerMethodPerMinute = 30;
    private static StreamWriter _out;
    private static readonly Dictionary<string, (float windowStart, int n)> Counts = new();

    internal static string LogPath => Path.Combine(Plugin.OutDir, "trace.log");

    internal static void Apply()
    {
        foreach (var entry in Plugin.TraceMethods.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Plugin.Log.LogInfo(Patch(entry));
    }

    /// Patches every overload of "Full.Type.Name:Method". Returns a status line. Also used by DebugServer /trace.
    internal static string Patch(string entry)
    {
        try
        {
            _out ??= new StreamWriter(new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
            var postfix = new HarmonyMethod(typeof(MethodTracer).GetMethod(nameof(Postfix), BindingFlags.Static | BindingFlags.NonPublic));
            var parts = entry.Split(':');
            var type = TypeScanner.Resolve(parts[0]);
            if (type == null) return $"Trace: type not found: {parts[0]}";
            var methods = AccessTools.GetDeclaredMethods(type).Where(m => m.Name == parts[1]).ToList();
            if (methods.Count == 0) return $"Trace: method not found: {entry}";
            foreach (var m in methods) Plugin.Harmony.Patch(m, postfix: postfix);
            return $"Trace: patched {methods.Count} overload(s) of {type.FullName}.{parts[1]}";
        }
        catch (Exception e)
        {
            return $"Trace: failed to patch {entry}: {e.Message}";
        }
    }

    private static void Postfix(MethodBase __originalMethod, object __instance, object[] __args, object __result)
    {
        try
        {
            var key = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
            var now = UnityEngine.Time.realtimeSinceStartup;
            Counts.TryGetValue(key, out var c);
            if (now - c.windowStart > 60f) c = (now, 0);
            Counts[key] = (c.windowStart, ++c.n);
            if (c.n > MaxPerMethodPerMinute) return;

            var args = string.Join(", ", (__args ?? Array.Empty<object>()).Select(Describe));
            _out.WriteLine($"{now:0.0} {key} this={Describe(__instance)} args=[{args}] ret={Describe(__result)}");
        }
        catch { /* tracing must never break the game */ }
    }

    private static string Describe(object o)
    {
        try
        {
            return o switch
            {
                null => "null",
                UnityEngine.Object u => $"{u.GetIl2CppType().Name}:{u.name}",
                Il2CppSystem.Object io => io.GetIl2CppType().Name,
                _ => o.ToString(),
            };
        }
        catch { return o?.GetType().Name ?? "?"; }
    }
}
