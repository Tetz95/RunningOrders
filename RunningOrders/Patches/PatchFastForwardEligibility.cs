using System;
using System.Collections.Generic;
using System.Reflection;
using Game;
using Game.FastForward;
using Game.State;
using HarmonyLib;
using Model;
using RunningOrders.Services;
using RunningOrders.State;

namespace RunningOrders.Patches
{
    // The game's Fast Forward needs at least one train with a waypoint, and runs until the first of them is about to
    // arrive. A Running Orders train waiting for a duration or until a time has no waypoint, so Fast Forward wouldn't
    // start (or stopped) while it waited. Counting it as a waypoint train, with the time left in its wait as its time to
    // arrival, lets Fast Forward run through the wait, slow down near its end and stop a few seconds before the train
    // sets off, as it does before an arrival.
    [HarmonyPatch(typeof(FastForwardEligibility), nameof(FastForwardEligibility.Evaluate))]
    internal static class PatchFastForwardEligibility
    {
        private static readonly ConstructorInfo Ctor = ModLifecycle.Reflect("PatchFastForwardEligibility.Ctor",
            () => AccessTools.Constructor(typeof(FastForwardEligibility),
                new[] { typeof(int), typeof(IReadOnlyList<BaseLocomotive>), typeof(float?) }));

        static void Postfix(List<BaseLocomotive> waypointLocomotives, ref FastForwardEligibility __result)
        {
            try
            {
                ModStateManager states = ModStateManager.Shared;
                if (Ctor == null || states == null || !ModLocator.Settings.FastForwardThroughWaits || !StateManager.IsHost
                    || states.LocoWaypointStates.Count == 0)
                {
                    return;
                }
                double now = TimeWeather.Now.TotalSeconds;
                int added = 0;
                float? soonest = __result.MinSecondsToArrival;
                foreach (LocoWaypointState entry in states.LocoWaypointStates.Values)
                {
                    if (!FastForwardWaits.TryTimedWait(entry, out BaseLocomotive loco, out double end))
                    {
                        continue;
                    }
                    added++;
                    waypointLocomotives?.Add(loco);
                    float left = (float)Math.Max(0, end - now);
                    if (!soonest.HasValue || left < soonest.Value)
                    {
                        soonest = left;
                    }
                }
                if (added > 0)
                {
                    __result = (FastForwardEligibility)Ctor.Invoke(
                        new object[] { __result.WaypointEngines + added, __result.BlockingLocomotives, soonest });
                }
            }
            catch (Exception e)
            {
                ModLifecycle.LogOnce("PatchFastForwardEligibility", "Counting waiting trains for Fast Forward failed:", e);
            }
        }
    }
}
