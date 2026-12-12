using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AskaLogistics.Discovery;

/// Dumps game types whose name matches a keyword, with their methods, to type_scan.txt.
internal static class TypeScanner
{
    private static readonly string[] GameAssemblies = { "Assembly-CSharp", "SandSailorStudio" };

    /// Finds a type by full name without scanning every assembly (AccessTools.TypeByName spams TypeLoadExceptions).
    internal static Type Resolve(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType(fullName, false);
            if (t != null) return t;
        }
        return null;
    }

    internal static void Run()
    {
        try
        {
            var keys = Plugin.ScanKeywords.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var sb = new StringBuilder();
            var count = 0;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()
                         .Where(a => GameAssemblies.Any(n => a.GetName().Name.StartsWith(n))))
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

                foreach (var t in types.OrderBy(t => t.FullName))
                {
                    if (!keys.Any(k => t.Name.Contains(k, StringComparison.OrdinalIgnoreCase))) continue;
                    count++;
                    sb.AppendLine($"{t.FullName} : {t.BaseType?.FullName}   [{asm.GetName().Name}]");
                    foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")) continue;
                        var ps = string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"));
                        sb.AppendLine($"    {m.ReturnType.Name} {m.Name}({ps})");
                    }
                    foreach (var p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                        sb.AppendLine($"    prop {p.PropertyType.Name} {p.Name}");
                }
            }
            File.WriteAllText(Path.Combine(Plugin.OutDir, "type_scan.txt"), sb.ToString());
            Plugin.Log.LogInfo($"Type scan: {count} types → type_scan.txt");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Type scan failed: {e}");
        }
    }
}
