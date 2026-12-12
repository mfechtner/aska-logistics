using System;
using System.Collections.Generic;
using SSSGame;
using UnityEngine;

namespace AskaLogistics.Audit;

/// Every SampleSeconds: each villager's active quest, position, metres walked.
internal static class ActivitySampler
{
    internal const int StuckSamples = 6;
    private const float StillMetres = 0.5f;

    internal sealed class Stats
    {
        public string Name, Station, Activity, Complaints = "";
        public Vector3 Pos;
        public float Walked;
        public int Samples, IdleSamples, StillStreak, IdleQuestStreak, ActivityStreak; // IdleQuestStreak: samples in a row in a *IdleQuest, moving or not
        public float IdlePercent => Samples == 0 ? 0 : 100f * IdleSamples / Samples;
        public bool Stuck => StillStreak >= StuckSamples;
    }

    internal static readonly Dictionary<int, Stats> ByVillager = new();
    internal static readonly Dictionary<string, string> ComplaintType = new(); // complaint text → game type (ItemComplaint, StructureComplaint…)
    internal static readonly List<Villager> Villagers = new(); // refreshed every sample; read live positions from it

    /// The game's own complaint texts (Complaint.GetDescription), e.g. "Need a shovel". Type name if there is no text.
    private static string ReadComplaints(Villager v)
    {
        try
        {
            var list = v.GetComponent<VillagerSocial>()?.complaints;
            if (list == null || list.Count == 0) return "";
            var names = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (c == null) continue;
                string text = null;
                try { text = System.Text.RegularExpressions.Regex.Replace(c.GetDescription() ?? "", "<.*?>", "").Trim(); } catch { }
                if (string.IsNullOrEmpty(text)) text = c.GetIl2CppType().Name.Replace("Complaint", "");
                if (!names.Contains(text)) names.Add(text);
                ComplaintType[text] = c.GetIl2CppType().Name;
            }
            return string.Join("; ", names);
        }
        catch { return ""; }
    }

    /// Multiplayer: only the host (state authority over villagers) runs the AI. On a client the mod only shows info.
    internal static bool IsHost = true;

    /// Idle = no quest or a station idle quest. Healers and guards wait by design, so their idle quests don't count.
    internal static bool IsIdle(string activity) =>
        activity == "Idle" || (activity.EndsWith("IdleQuest") && activity != "HealerIdleQuest" && activity != "IdleTowerQuest");

    internal static void Sample()
    {
        var seen = new HashSet<int>();
        Villagers.Clear();
        foreach (var v in UnityEngine.Object.FindObjectsOfType<Villager>())
        {
            if (Villagers.Count == 0) IsHost = v.HasStateAuthority;
            Villagers.Add(v);
            try
            {
                var id = v.GetInstanceID();
                seen.Add(id);
                if (!ByVillager.TryGetValue(id, out var s)) ByVillager[id] = s = new Stats { Pos = v.transform.position };

                var quest = v.GetQuestRunner()?.GetActiveQuest();
                var activity = quest == null ? "Idle" : quest.GetIl2CppType().Name;
                var pos = v.transform.position;
                var moved = Vector3.Distance(pos, s.Pos);

                s.Name = v.GetName();
                s.Station = v.GetWorkstation()?.name;
                s.Walked += moved;
                s.Samples++;
                if (IsIdle(activity)) s.IdleSamples++;
                s.StillStreak = moved < StillMetres && activity == s.Activity ? s.StillStreak + 1 : 0;
                s.IdleQuestStreak = IsIdle(activity) ? s.IdleQuestStreak + 1 : 0;
                s.ActivityStreak = activity == s.Activity ? s.ActivityStreak + 1 : 0;
                s.Activity = activity;
                s.Complaints = ReadComplaints(v);
                s.Pos = pos;
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"Sample failed for a villager: {e.Message}");
            }
        }
        // drop villagers that died / left
        foreach (var id in new List<int>(ByVillager.Keys))
            if (!seen.Contains(id)) ByVillager.Remove(id);
    }
}
