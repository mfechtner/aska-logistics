using System;
using SSSGame.AI.FSM;
using UnityEngine;

namespace AskaLogistics.Logistics;

/// Turns on the game's own "search outside markers" for gatherers (FSM_GatherAndHarvest assets).
/// Runs on every audit tick: cheap, and catches assets loaded later. Changes are in memory only, never saved.
internal static class GatherTuning
{
    internal static void Apply()
    {
        var radius = Plugin.WorldSearchRadius.Value;
        if (radius <= 0 || !Guard.On("Wider search") || !AskaLogistics.Audit.ActivitySampler.IsHost) return; // Note: switching off needs a game restart to get vanilla values back
        try
        {
            foreach (var fsm in Resources.FindObjectsOfTypeAll<FSM_GatherAndHarvest>())
            {
                fsm.fallbackWorldSearch = true;
                fsm.fallbackWorldSearchRadius = Mathf.Max(fsm.fallbackWorldSearchRadius, radius);
            }
        }
        catch (Exception e) { Guard.Fail("Wider search", e); }
    }
}
