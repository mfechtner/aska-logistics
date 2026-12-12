#if DEV // dev builds only (dotnet build -p:Dev=true); release has no server
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AskaLogistics.Audit;
using HarmonyLib;
using Il2CppInterop.Runtime;

namespace AskaLogistics.Discovery;

/// Dev-only HTTP server on 127.0.0.1 (not LAN). Reach it via: ssh host 'curl -s localhost:8765/...'
/// Requests run on the Unity main thread (Pump, called from Host.Update).
/// Note: hand-rolled GET-only HTTP over TcpListener; HttpListener depends on http.sys, which is unreliable under Wine.
internal static class DebugServer
{
    private static readonly ConcurrentQueue<(string path, TaskCompletionSource<string> done)> Pending = new();

    internal static void Start(int port)
    {
        if (port <= 0) return;
        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch (Exception e) { Plugin.Log.LogWarning($"Debug server not started: {e.Message}"); return; }
        new Thread(() => { while (true) { try { Serve(listener.AcceptTcpClient()); } catch { } } }) { IsBackground = true }.Start();
        Plugin.Log.LogInfo($"Debug server on http://127.0.0.1:{port}/");
    }

    private static void Serve(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            var requestLine = new StreamReader(stream).ReadLine() ?? "";
            var path = WebUtility.UrlDecode(requestLine.Split(' ').ElementAtOrDefault(1) ?? "/");
            var tcs = new TaskCompletionSource<string>();
            Pending.Enqueue((path, tcs));
            var body = tcs.Task.Wait(TimeSpan.FromSeconds(20)) ? tcs.Task.Result : "timeout (game paused or loading?)\n";
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.0 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bytes.Length}\r\n\r\n");
            stream.Write(head);
            stream.Write(bytes);
        }
    }

    private static string TrendLine(int id)
    {
        var r = AskaLogistics.Logistics.Trend.Get(id);
        return r == null || !r.Ready ? "measuring" : $"{r.PerWindow:+0;-0;0}/{AskaLogistics.Logistics.Trend.WindowMinutes:0}min runsOut={(r.RunsOutMin < 0 ? "-" : $"{r.RunsOutMin:0}min")}";
    }

    internal static void Pump()
    {
        while (Pending.TryDequeue(out var req))
        {
            string result;
            try { result = Handle(req.path); }
            catch (Exception e) { result = e.ToString(); }
            req.done.TrySetResult(result + "\n");
        }
    }

    private static string Handle(string path)
    {
        var q = path.IndexOf('?');
        var route = q < 0 ? path : path[..q];
        var arg = q < 0 ? "" : path[(q + 1)..].Split('=', 2).ElementAtOrDefault(1) ?? "";

        switch (route)
        {
            case "/audit":
                SupplyChainAudit.Run(writeFile: false);
                return string.Join("\n", SupplyChainAudit.Last.Select(i => $"[{i.Severity}] {i.Kind}: {i.Text}"));
            case "/villagers":
                return string.Join("\n", ActivitySampler.ByVillager.Values.Select(s =>
                    $"{s.Name} | {s.Station} | {s.Activity} | idle {s.IdlePercent:0}% | walked {s.Walked:0}m | still {s.StillStreak} | {s.Complaints}"));
            case "/methods": // /methods?name=FindHarvestMarker → every game method with that name
                return FindMethods(arg);
            case "/markers": // recent smart-marker picks vs. what vanilla would pick
                return $"calls={AskaLogistics.Logistics.SmartMarkers.Calls} changed={AskaLogistics.Logistics.SmartMarkers.Changed} fallbacks={AskaLogistics.Logistics.SmartMarkers.Fallbacks} aroundStation={AskaLogistics.Logistics.SmartMarkers.AroundStation}\n" +
                       string.Join("\n", AskaLogistics.Logistics.SmartMarkers.Recent.Select(p =>
                           $"{p.Time:0} {p.Villager}: chose {p.Chosen} ({p.ChosenScore:0}) vanilla {p.Vanilla} ({p.VanillaScore:0}) found={p.Found}"));
            case "/demand": // recompute demand + auto priority now
                AskaLogistics.Logistics.Demand.Update();
                return string.Join("\n", AskaLogistics.Logistics.Demand.Needs.Select(n =>
                           $"{n.Info.Name} {n.Stock}/{n.Needed} gathered={n.Gathered} madeAt={n.MadeAt} for {n.Stations} trend={TrendLine(n.Info.id)}")) +
                       "\nboosted: " + string.Join(", ", AskaLogistics.Logistics.Demand.Boosted);
            case "/trend": // stock trend of every recipe input, short or not
                AskaLogistics.Logistics.Trend.Sample();
                return string.Join("\n", AskaLogistics.Logistics.Demand.All.Select(n => $"{n.Info.Name} stock={n.Stock} needed={n.Needed} {TrendLine(n.Info.id)}"));
            case "/villager-items": // /villager-items[?name=Bjorn] → inventory type + every tiered item held or needed by the job
                return DumpVillagerItems(arg);
            case "/stations": // every workstation, its workers and tasks
                return DumpStations();
            case "/objects": // /objects?type=SSSGame.Villager[,limit]  (scene objects)
                return DumpObjects(arg, assets: false);
            case "/assets": // /assets?type=SSSGame.AI.FSM.FSM_GatherAndHarvest[,limit]  (incl. ScriptableObjects)
                return DumpObjects(arg, assets: true);
            case "/set": // /set?x=Full.Type,field,value  → sets field on every loaded instance (live, not saved)
                return SetField(arg);
            case "/trace": // /trace?m=Full.Type:Method
                return MethodTracer.Patch(arg);
            case "/tracelog":
                using (var r = new StreamReader(new FileStream(MethodTracer.LogPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite)))
                    return string.Join("\n", r.ReadToEnd().Split('\n').TakeLast(200));
            default:
                return "routes: /audit /demand /villager-items?name=X /trend /villagers /markers /stations /methods?name=X /objects?type=Full.Name[,limit] /assets?type=… /set?x=Type,field,value /trace?m=Full.Type:Method /tracelog";
        }
    }

    private static string FindMethods(string name)
    {
        var sb = new StringBuilder();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetName().Name != "Assembly-CSharp" && asm.GetName().Name != "SandSailorStudio") continue;
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
            foreach (var t in types)
            {
                if (t == null) continue;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        sb.AppendLine($"{t.FullName}:{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))}) -> {m.ReturnType.Name}");
            }
        }
        return sb.ToString();
    }

    private static string DumpVillagerItems(string name)
    {
        var sb = new StringBuilder();
        var v = UnityEngine.Object.FindObjectsOfType<SSSGame.Villager>().FirstOrDefault(x => name.Length == 0 || x.GetName().Equals(name, StringComparison.OrdinalIgnoreCase));
        var inv = v?.GetInventory();
        sb.AppendLine($"GetInventory() of {v?.GetName()}: {(inv == null ? "null" : inv.GetType().FullName)}");
        if (inv != null)
            foreach (var p in inv.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public).OrderBy(p => p.Name))
            {
                if (p.GetIndexParameters().Length > 0 || p.DeclaringType?.Namespace?.StartsWith("UnityEngine") == true) continue;
                string val;
                try { val = Describe(p.GetValue(inv)); } catch (Exception e) { val = "<" + (e.InnerException ?? e).GetType().Name + ">"; }
                sb.AppendLine($"   {p.Name} = {val}");
            }
        sb.AppendLine("villager | station | item | category | tier | held | needed by job | in storage");
        foreach (var r in AskaLogistics.Audit.ToolCheck.Scan(name.Length == 0 ? null : name))
            sb.AppendLine($"{r.Villager} | {r.Station} | {r.Item} | {r.Category} | {r.Tier} | {r.Held} | {r.Needed} | {r.Stock}");
        sb.AppendLine("findings: " + string.Join("; ", AskaLogistics.Audit.ToolCheck.Run().Select(f => $"{f.Villager}: {f.Held} -> {f.Better}")));
        return sb.ToString();
    }

    private static string DumpStations()
    {
        var sb = new StringBuilder();
        foreach (var ws in UnityEngine.Object.FindObjectsOfType<SSSGame.Workstation>())
        {
            var tasks = ws.GetWorkstationTaskDatas();
            sb.AppendLine($"── {ws.name} [{ws.GetIl2CppType().Name}] tasks={tasks?.Count}");
            for (var i = 0; tasks != null && i < tasks.Count; i++)
            {
                var t = tasks[i];
                var info = t?.itemInfoQuantity?.itemInfo;
                var bp = info?.TryCast<SandSailorStudio.Inventory.BlueprintInfo>();
                sb.AppendLine($"   [{t?.GetIl2CppType().Name}] {info?.Name} ({info?.GetIl2CppType().Name}{(bp != null ? " -> " + bp.result?.Name : "")}) qty={t?.itemInfoQuantity?.quantity} prio={t?.priority}");
            }
        }
        return sb.ToString();
    }

    /// Lists live UnityEngine.Objects of a type and the values of their public properties (interop exposes il2cpp fields as properties).
    internal static string SetField(string arg)
    {
        var parts = arg.Split(',');
        if (parts.Length != 3) return "usage: /set?x=Full.Type,field,value";
        var type = TypeScanner.Resolve(parts[0]);
        var prop = type?.GetProperty(parts[1], BindingFlags.Instance | BindingFlags.Public);
        if (prop == null) return $"not found: {parts[0]}.{parts[1]}";
        var value = Convert.ChangeType(parts[2], prop.PropertyType, System.Globalization.CultureInfo.InvariantCulture);
        var objs = UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
        foreach (var o in objs) prop.SetValue(Activator.CreateInstance(type, o.Pointer), value);
        return $"set {type.Name}.{prop.Name} = {value} on {objs.Length} instance(s)";
    }

    private static string DumpObjects(string arg, bool assets)
    {
        var parts = arg.Split(',');
        var limit = parts.Length > 1 && int.TryParse(parts[1], out var l) ? l : 3;
        var type = TypeScanner.Resolve(parts[0]);
        if (type == null) return $"type not found: {parts[0]}";

        var objs = assets ? UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppType.From(type)) : UnityEngine.Object.FindObjectsOfType(Il2CppType.From(type));
        var sb = new StringBuilder($"{objs.Length} x {type.FullName}\n");
        foreach (var o in objs.Take(limit))
        {
            var obj = Activator.CreateInstance(type, o.Pointer);
            sb.AppendLine($"── {o.name}");
            foreach (var p in type.GetProperties(BindingFlags.Instance | BindingFlags.Public).OrderBy(p => p.Name))
            {
                if (p.GetIndexParameters().Length > 0 || p.DeclaringType?.Namespace?.StartsWith("UnityEngine") == true) continue;
                string v;
                try { v = Describe(p.GetValue(obj)); } catch (Exception e) { v = "<" + (e.InnerException ?? e).GetType().Name + ">"; }
                sb.AppendLine($"   {p.Name} = {v}");
            }
        }
        return sb.ToString();
    }

    private static string Describe(object o) => o switch
    {
        null => "null",
        UnityEngine.Object u => $"{u.GetIl2CppType().Name}:{u.name}",
        Il2CppSystem.Object io => $"{io.GetIl2CppType().FullName}: {io.ToString()}",
        _ => o.ToString(),
    };
}

#endif
