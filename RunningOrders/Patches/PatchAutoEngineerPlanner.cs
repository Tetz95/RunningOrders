using Game.State;
using HarmonyLib;
using Model;
using Model.AI;
using System;
using System.Collections.Generic;
using Track;
using UnityEngine;
using RunningOrders.Services;
using RunningOrders.State;

namespace RunningOrders
{
    [HarmonyPatch(typeof(AutoEngineerPlanner))]
    internal class PatchAutoEngineerPlanner
    {

        private const float HighSpeedMphThreshold = 35f;
        private const float HighSpeedWaypointRadiusMeters = 25f;

        [HarmonyPostfix]
        [HarmonyPatch("CheckWaypointArrival")]
        private static void CheckWaypointArrivalPostfix(
            AutoEngineerPlanner __instance,
            ref WaypointArrival __result,
            BaseLocomotive ____locomotive,
            Graph ____graph,
            ref Location? ____routeTargetLocation
        )
        {
            // Only "not there yet" can become arrived; the placement and coupling mismatches stay the game's call.
            if (__result != WaypointArrival.NotYet)
                return;
            bool arrived = false;
            IsWaypointSatisfiedPostfix(__instance, ref arrived, ____locomotive, ____graph, ref ____routeTargetLocation);
            if (arrived)
                __result = WaypointArrival.Arrived;
        }

        // Per waypoint and the waypoint after it: whether the route to that one runs over this one (worked out once).
        private static readonly Dictionary<string, bool> _nextRouteRunsOver = new Dictionary<string, bool>();

        private static bool NextRouteRunsOver(BaseLocomotive locomotive, ManagedWaypoint managed)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(locomotive.id);
            int index = state.Waypoints.FindIndex(w => w.Id == managed.Id);
            if (index < 0 || index + 1 >= state.Waypoints.Count)
                return false;
            ManagedWaypoint next = state.Waypoints[index + 1];
            string key = managed.Id + "|" + next.Id + "|" + next.LocationString;
            if (_nextRouteRunsOver.TryGetValue(key, out bool known))
                return known;
            bool runsOver = ApproachRoute.RouteRunsOverWaypoint(managed, next.Location);
            if (_nextRouteRunsOver.Count > 200)
                _nextRouteRunsOver.Clear();
            _nextRouteRunsOver[key] = runsOver;
            ModLocator.Loader.LogDebug($"{locomotive.Ident}: non-stop waypoint {managed.Id}: next waypoint's route {(runsOver ? "runs over it; handing over early" : "doesn't run over it")}");
            return runsOver;
        }

        // Non-stop waypoints whose target the train has seen ahead of it on its last leg in, running: waypoint id -> where
        // the target was and which end of the train led.
        private static readonly Dictionary<string, (Vector3 target, bool leadA)> _targetAhead = new Dictionary<string, (Vector3, bool)>();

        // Whether the train has run over the target: it saw the target ahead on its last leg in and has kept running the
        // same way since, and now the target is under or behind it. The game counts a posed waypoint only with the train's
        // end within a metre of the target, checked once a second: a train running through at speed missed it, and
        // since its stop had been taken out it ran on, the waypoint still unmet, the game looking for a way back to it.
        private static bool RanOverTarget(AutoEngineerPlanner planner, BaseLocomotive locomotive, Graph graph, ManagedWaypoint managed, Location target)
        {
            float speed = Mathf.Abs(locomotive.velocity);
            if (!(speed > 0.5f))
            {
                _targetAhead.Remove(managed.Id);
                return false;
            }
            bool leadA = locomotive.EndToLogical(locomotive.velocity >= 0f ? Car.End.F : Car.End.R) == Car.LogicalEnd.A;
            Car first = null;
            Car last = null;
            foreach (Car car in locomotive.EnumerateCoupled(Car.LogicalEnd.A))
            {
                first = car;
                break;
            }
            foreach (Car car in locomotive.EnumerateCoupled(Car.LogicalEnd.B))
            {
                last = car;
                break;
            }
            if (first == null || last == null)
                return false;
            Location endA = first.LocationFor(Car.LogicalEnd.A);
            Location endB = last.LocationFor(Car.LogicalEnd.B);
            Location lead = leadA ? endA : endB;
            Location trail = leadA ? endB : endA;
            if (!graph.CheckSameRoute(lead, trail, 10000f, out float length))
                return false;
            float limit = length + 50f + 3f * speed;
            bool leadFound = graph.CheckSameRoute(lead, target, limit, out float toLead);
            bool trailFound = graph.CheckSameRoute(trail, target, limit, out float toTrail);
            if (!leadFound && !trailFound)
                return false;
            Vector3 targetAt = graph.GetPosition(target);
            // Ahead: the trailing end is a train length further from it than the leading end.
            if (leadFound && (!trailFound || toTrail >= toLead + length - 1f))
            {
                if (ApproachRoute.OnLastLegTo(planner, target))
                {
                    if (!_targetAhead.ContainsKey(managed.Id))
                        ModLocator.Loader.LogDebug($"{locomotive.Ident}: non-stop waypoint {managed.Id} ahead on the last leg in ({toLead:F0} m)");
                    if (_targetAhead.Count > 200)
                        _targetAhead.Clear();
                    _targetAhead[managed.Id] = (targetAt, leadA);
                }
                return false;
            }
            if (!_targetAhead.TryGetValue(managed.Id, out var seen))
                return false;
            _targetAhead.Remove(managed.Id);
            if (seen.leadA != leadA || Vector3.Distance(seen.target, targetAt) > 3f)
                return false;
            ModLocator.Loader.LogDebug($"{locomotive.Ident}: ran over non-stop waypoint {managed.Id} at {locomotive.VelocityMphAbs:F0} mph");
            return true;
        }

        private static void IsWaypointSatisfiedPostfix(
            AutoEngineerPlanner planner,
            ref bool __result,
            BaseLocomotive ____locomotive,
            Graph ____graph,
            ref Location? ____routeTargetLocation
        )
        {
            try
            {

                if (__result)
                    return;

                if (____locomotive == null)
                    return;

                if (!WaypointQueueController.Shared.TryGetActiveWaypointFor(____locomotive, out ManagedWaypoint managed))
                    return;

                // A passing limit of 0 is a stop (the route profile keeps the train's stop there); without a limit the
                // figure isn't used.
                if (managed.StopAtWaypoint || managed.WillLimitPassingSpeed && managed.WaypointTargetSpeed <= 0)
                    return;

                if (!____routeTargetLocation.HasValue || ____graph == null)
                    return;

                Location targetLoc = ____routeTargetLocation.Value;

                // Handed over early (25 m out) at 35 mph and up, or below it when the next waypoint's route runs over
                // this one: 2026.1's engineer brakes for the end of its route, which is this waypoint, so a non-stop
                // waypoint was passed at a crawl (4 mph for a 10 mph target) unless the next waypoint goes out before
                // the braking starts. Its route running over this waypoint's track means the train still gets there,
                // whichever way it goes on. Otherwise (the last waypoint, or the next one back the other way) it counts
                // once the train has run over it.
                float speedMph = ____locomotive.VelocityMphAbs;
                if (speedMph < HighSpeedMphThreshold && !NextRouteRunsOver(____locomotive, managed))
                {
                    if (RanOverTarget(planner, ____locomotive, ____graph, managed, targetLoc))
                        __result = true;
                    return;
                }

                bool isWithinRadius;
                try
                {
                    Location locF = ____locomotive.LocationF;
                    Location locR = ____locomotive.LocationR;

                    // Measure along the track as the switches are lined, not in a straight line: a locomotive
                    // passing on a parallel track can be well within the radius without being anywhere near the waypoint
                    isWithinRadius = ____graph.CheckSameRoute(locF, targetLoc, HighSpeedWaypointRadiusMeters)
                        || ____graph.CheckSameRoute(locR, targetLoc, HighSpeedWaypointRadiusMeters);
                }
                catch (Exception ex)
                {
                    ModLocator.Loader.LogError($"High-speed waypoint distance calc failed: {ex}");
                    return;
                }

                if (isWithinRadius)
                {
                    __result = true;
                }
            }
            catch (Exception ex)
            {
                ModLocator.Loader.LogError($"IsWaypointSatisfiedPostfix failed: {ex}");
            }
        }

        // 0.6.3: the AE keeps its switches to restore (saved with the game) while it stays in waypoint mode, and puts
        // them back once stopped with no waypoint. Leaving waypoint mode (ReleaseSwitches) restores them only when
        // the train is stopped, otherwise it forgets them: those go to the restorer.
        [HarmonyPrefix]
        [HarmonyPatch("ReleaseSwitches")]
        private static void ReleaseSwitchesPrefix(
                Dictionary<string, bool> ____switchesToRestore,
                out Dictionary<string, bool> __state
            )
        {
            __state = ____switchesToRestore != null && ____switchesToRestore.Count > 0
                ? new Dictionary<string, bool>(____switchesToRestore)
                : null;
        }

        [HarmonyPostfix]
        [HarmonyPatch("ReleaseSwitches")]
        private static void ReleaseSwitchesPostfix(
            AutoEngineerPlanner __instance,
            BaseLocomotive ____locomotive,
            Graph ____graph,
            Dictionary<string, bool> __state
        )
        {
            if (!StateManager.IsHost) return;

            try
            {
                KeepUnrestored(__instance, ____locomotive, ____graph, __state, "when it left waypoint mode");
            }
            catch (Exception ex)
            {
                ModLocator.Loader.LogError($"ReleaseSwitches postfix failed: {ex}");
            }
        }

        // The AE records where a switch was when it first throws it, as the position to put it back to. A switch an
        // earlier route left thrown, still waiting in the restorer, isn't where it belongs, so recording it there made
        // the new route put it back the wrong way. The restorer saw the switch "back" and dropped it, and from then on
        // the thrown position was the one restored (a switch left reversed for good). A route that throws a switch the
        // restorer is holding takes it over with the restorer's position.
        [HarmonyPrefix]
        [HarmonyPatch("TrySetSwitch")]
        private static void TrySetSwitchPrefix(TrackNode node, Dictionary<string, bool> ____switchesToRestore, out bool __state)
        {
            __state = node != null && ____switchesToRestore != null && !____switchesToRestore.ContainsKey(node.id);
        }

        [HarmonyPostfix]
        [HarmonyPatch("TrySetSwitch")]
        private static void TrySetSwitchPostfix(TrackNode node, Dictionary<string, bool> ____switchesToRestore, BaseLocomotive ____locomotive, bool __state)
        {
            if (!StateManager.IsHost) return;

            var restorer = ModLocator.Loader.PendingSwitchRestorer;
            try
            {
                if (__state && ____switchesToRestore.ContainsKey(node.id) && restorer.TryTake(node.id, out bool originalThrown))
                {
                    ____switchesToRestore[node.id] = originalThrown;
                    ModLocator.Loader.LogDebug($"Loco {____locomotive?.Ident}: route takes over switch {node.id} from the restorer; it goes back to {(originalThrown ? "reverse" : "normal")}");
                }
            }
            catch (Exception ex)
            {
                ModLocator.Loader.LogError($"TrySetSwitch postfix failed: {ex}");
            }
        }

        // The switches in the list still away from where the AE found them go to the restorer.
        private static void KeepUnrestored(AutoEngineerPlanner planner, BaseLocomotive locomotive, Graph graph, Dictionary<string, bool> switches, string why)
        {
            if (switches == null || locomotive == null || graph == null || !StateManager.IsHost)
                return;

            var restorer = ModLocator.Loader.PendingSwitchRestorer;

            foreach (KeyValuePair<string, bool> entry in switches)
            {
                TrackNode node = graph.GetNode(entry.Key);
                if (node == null || node.isThrown == entry.Value)
                    continue;
                // 0.6.3 restores only switches the AE itself threw last; someone else's since are left alone
                if (!AuditManager.Shared.TryGetLastSwitchRequester(entry.Key, out string requester) || requester != "AE " + locomotive.DisplayName)
                    continue;

                restorer.Add(new PendingSwitchRestorer.PendingSwitch
                {
                    NodeId = entry.Key,
                    OriginalThrown = entry.Value,
                    LeftThrown = node.isThrown,
                    LocomotiveId = locomotive.id,
                    LocomotiveIdent = locomotive.Ident.ToString(),
                    Position = node.Position,
                    AddedAt = Time.unscaledTime
                });
                ModLocator.Loader.LogDebug($"Loco {locomotive.Ident} couldn't reset switch {entry.Key} {why}; will reset it once the train is clear");
            }
        }
    }

}