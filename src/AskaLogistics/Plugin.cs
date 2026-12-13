using System.Collections.Generic;
using System;
using System.IO;
using AskaLogistics.Audit;
using AskaLogistics.Discovery;
using AskaLogistics.Logistics;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace AskaLogistics;

[BepInPlugin(Guid, "AskaLogistics", Version)]
public sealed class Plugin : BasePlugin
{
    public const string Guid = "askalogistics";
    public const string Version = "0.3.4";

    internal static new ManualLogSource Log;
    internal static string OutDir;
    internal static Harmony Harmony;

    internal static ConfigEntry<string> ScanKeywords;
    internal static ConfigEntry<string> TraceMethods;
    internal static ConfigEntry<float> SampleSeconds;
    internal static ConfigEntry<float> AuditSeconds, BorrowIdleMinutes, WarehouseMaxShare;
    internal static ConfigEntry<bool> BorrowIdle;
    internal static ConfigEntry<string> MildComplaints, PadCombo;
    internal static ConfigEntry<float> IdleWarnPercent;
    internal static ConfigEntry<KeyCode> PanelKey;
    internal static ConfigEntry<string> StuckIgnore;
#if DEV
    internal static ConfigEntry<int> DebugPort;
#endif
    internal static ConfigEntry<bool> ShowHud;
    internal static ConfigEntry<bool> SmartMarkersEnabled;
    internal static ConfigEntry<float> StorageWeight, CrowdPenalty, StickBonus, WorldSearchRadius, MaxSearchRadius;
    internal static ConfigEntry<bool> AutoPriority, IgnoreMarkers;
    internal static ConfigEntry<int> DemandBatches;
    internal static ConfigEntry<float> TrendMinutes;

    public override void Load()
    {
        Log = base.Log;
        OutDir = Path.Combine(Paths.BepInExRootPath, "AskaLogistics");
        Directory.CreateDirectory(OutDir);

        ScanKeywords = Config.Bind("Discovery", "ScanKeywords",
            "Marker,Gather,Harvest,Resource,Forag,Woodcut,Lumber,Mine,Hunt,Quest,Target,Reserv,Villager,Workstation",
            "Comma-separated. Types whose name contains one of these go into type_scan.txt.");
        TraceMethods = Config.Bind("Discovery", "TraceMethods", "",
            "Methods to log calls of: Full.Type.Name:Method;Other.Type:Method. Output: trace.log.");
        SampleSeconds = Config.Bind("Audit", "SampleSeconds", 5f, "How often villager activity is sampled.");
        AuditSeconds = Config.Bind("Audit", "AuditSeconds", 120f, "How often the audit runs and writes audit_<time>.md.");
        IdleWarnPercent = Config.Bind("Audit", "IdleWarnPercent", 50f, "Warn when a villager is idle more than this % of samples.");
        StuckIgnore = Config.Bind("Audit", "StuckIgnoreQuests", "SleepAtHomeQuest,CraftingQuest,ComplainQuest",
            "Comma-separated quest types where standing still is normal (never reported as stuck).");
#if DEV
        DebugPort = Config.Bind("Dev", "DebugHttpPort", 8765, "Dev HTTP server on 127.0.0.1 (localhost only). 0 = off.");
#endif
        ShowHud = Config.Bind("UI", "ShowHud", true, "Small status line next to the hotbar.");
        SmartMarkersEnabled = Config.Bind("SmartMarkers", "Enabled", true,
            "Gatherers pick markers by walk + walk-to-storage + crowding, instead of nearest-to-villager. false = vanilla.");
        StorageWeight = Config.Bind("SmartMarkers", "StorageWeight", 1f, "Weight of marker→workstation distance (0 = ignore storage walk).");
        CrowdPenalty = Config.Bind("SmartMarkers", "CrowdPenaltyMetres", 25f, "Extra metres per other villager already working that marker.");
        StickBonus = Config.Bind("SmartMarkers", "StickBonusMetres", 15f, "Bonus metres for the marker this villager used last (stick until empty).");
        WorldSearchRadius = Config.Bind("Gathering", "WorldSearchRadius", 100f,
            "Gatherers search this many metres around themselves when their markers are empty or missing " +
            "(game's own fallbackWorldSearch, off for gatherers in vanilla). 0 = vanilla.");
        MaxSearchRadius = Config.Bind("Gathering", "MaxSearchRadius", 300f,
            "Each search in a row that finds nothing widens the radius by WorldSearchRadius, up to this. Resets on a find.");
        WarehouseMaxShare = Config.Bind("Warehouse", "MaxSharePercent", 30f, "When the warehouse is 70 %+ full, an item using more than this % of its space is paused (task priority None) until it drops. 0 = off.");
        PadCombo = Config.Bind("UI", "ControllerCombo", "JoystickButton4+JoystickButton6", "Controller buttons that open/close the panel: hold all but the last, press the last. Xbox: 4 = LB, 5 = RB, 6 = View/Back, 7 = Menu/Start. B (button 1) also closes.");
        MildComplaints = Config.Bind("Audit", "IgnoreComplaints", "nap time,starting to get hungry,a little thirsty,I am a Builder", "Complaints containing any of these (comma-separated) are not shown.");
        BorrowIdle = Config.Bind("Builders", "BorrowIdleWorkers", true, "Workers idle at their station help the builders while there is construction work. Back home when done and before every save.");
        BorrowIdleMinutes = Config.Bind("Builders", "IdleMinutes", 2f, "How long a worker must be idle before helping.");
        IgnoreMarkers = Config.Bind("Gathering", "IgnoreMarkers", true,
            "Gatherers look around their own station first (radius WorldSearchRadius), closest to the hut first. " +
            "Markers are only used when nothing is found there. false = markers first (smart order).");
        AutoPriority = Config.Bind("Demand", "AutoPriority", true,
            "Raise a gatherer task to High while a crafting station needs that item; your own priority comes back after. false = show only.");
        DemandBatches = Config.Bind("Demand", "CraftsAhead", 1, "Demand = recipe inputs for this many crafts of every active task.");
        TrendMinutes = Config.Bind("Demand", "TrendMinutes", 10f, "Stock trend window: change of each needed item over this many real-time minutes (min 2).");
        PanelKey = Config.Bind("UI", "PanelKey", KeyCode.F8, "Opens the panel, then switches Problems → Chain → closed. Esc closes.");

        try
        {
            Harmony = new Harmony(Guid);
            TypeScanner.Run();
            MethodTracer.Apply();
#if DEV
            DebugServer.Start(DebugPort.Value);
#endif
            SmartMarkers.Apply();
            Demand.PatchSave();

            ClassInjector.RegisterTypeInIl2Cpp<Host>();
            var go = new GameObject("AskaLogistics.Host");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<Host>();
            Log.LogInfo($"AskaLogistics {Version} loaded. Output: {OutDir}");
        }
        catch (Exception e)
        {
            Log.LogError($"Failed to start: {e}");
        }
    }
}

public sealed class Host : MonoBehaviour
{
    public Host(IntPtr ptr) : base(ptr) { }

    private float _nextSample, _nextChain, _nextTrend, _nextAudit = 15f, _nextGuiError, _nextBorrow, _worldReadyAt = float.MaxValue;
    private (CursorLockMode, bool) _cursorAtOpen;

    public void Update()
    {
        try
        {
            // panel key cycles: closed → Problems → Chain → closed
            if (Input.GetKeyDown(Plugin.PanelKey.Value) || PadComboPressed())
            {
                if (!AuditPanel.Visible)
                {
                    AuditPanel.Visible = true; AuditPanel.Page = AuditPanel.Pages.Problems;
                    _cursorAtOpen = (Cursor.lockState, Cursor.visible);
                    Guard.Run("Audit", () => SupplyChainAudit.Run(writeFile: false));
                }
                else if (AuditPanel.Page == AuditPanel.Pages.Problems) { AuditPanel.Page = AuditPanel.Pages.Chain; _nextChain = 0; }
                else AuditPanel.Visible = false;
            }
            // chain graph: rebuilt every 5 s while shown (not in OnGUI, which runs several times per frame)
            if (AuditPanel.Visible && AuditPanel.Page == AuditPanel.Pages.Chain && Time.realtimeSinceStartup >= _nextChain && Time.realtimeSinceStartup >= _worldReadyAt)
            {
                _nextChain = Time.realtimeSinceStartup + 5f;
                Guard.Run("Chain graph", Chain.Build);
            }
            // close on Esc, or when the game opens a menu/overlay (it changes the cursor)
            if (AuditPanel.Visible && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.JoystickButton1) || (Cursor.lockState, Cursor.visible) != _cursorAtOpen))
                AuditPanel.Visible = false;
#if DEV
            DebugServer.Pump();
#endif
            var now = Time.realtimeSinceStartup;
            if (now >= _nextSample)
            {
                _nextSample = now + Plugin.SampleSeconds.Value;
                Guard.Run("Villager tracking", ActivitySampler.Sample);
            }
            // World-ready gate: touching tasks while a save is still loading crashed the game.
            // Run audit/demand/tuning only once villagers have existed for 30 s.
            if (ActivitySampler.Villagers.Count == 0) { if (_worldReadyAt != float.MaxValue) Trend.Clear(); _worldReadyAt = float.MaxValue; }
            else if (_worldReadyAt == float.MaxValue) _worldReadyAt = now + 30f;
            if (now >= _nextTrend && now >= _worldReadyAt) { _nextTrend = now + Trend.SampleSeconds; Guard.Run("Stock trend", Trend.Sample); }
            if (now >= _nextBorrow && now >= _worldReadyAt) { _nextBorrow = now + 30f; Guard.Run("Idle workers build", BorrowBuilders.Update); }
            if (now >= _nextAudit && now >= _worldReadyAt)
            {
                _nextAudit = now + Plugin.AuditSeconds.Value;
                GatherTuning.Apply();
                Demand.Update();
                Guard.Run("Audit", () => SupplyChainAudit.Run(writeFile: true));
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Update failed: {e.Message}");
            _nextSample = Time.realtimeSinceStartup + 30f; // Note: crude backoff so errors don't spam every frame
        }
    }

    /// Controller combo from config, e.g. "JoystickButton4+JoystickButton6": all but the last held, the last just pressed.
    /// Note: legacy Input joystick buttons; switch to the Input System's Gamepad if a controller isn't seen.
    private static bool PadComboPressed()
    {
        var keys = new List<KeyCode>();
        foreach (var part in Plugin.PadCombo.Value.Split('+'))
            if (Enum.TryParse<KeyCode>(part.Trim(), out var k)) keys.Add(k);
        if (keys.Count == 0 || !Input.GetKeyDown(keys[^1])) return false;
        for (var i = 0; i < keys.Count - 1; i++) if (!Input.GetKey(keys[i])) return false;
        return true;
    }

    public void OnGUI()
    {
        try { AuditPanel.DrawHud(); AuditPanel.Draw(); }
        catch (Exception e)
        {
            if (Time.realtimeSinceStartup < _nextGuiError) return; // OnGUI runs several times per frame: rate-limit
            _nextGuiError = Time.realtimeSinceStartup + 10f;
            Plugin.Log.LogError($"UI failed: {e}");
        }
    }
}
