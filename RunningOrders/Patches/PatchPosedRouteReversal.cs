using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Model;
using Model.AI;
using Track;
using Track.Search;

namespace RunningOrders
{
    // A train's ends are called A and B by the direction of the integration set it is in. When it comes close to standing
    // cars the game puts both in one set, and may turn the train's cars around to the set's direction: end A is now end B.
    // The planner notices (FollowConsistReversal), but only for an order that names the arriving end; that one is turned
    // over and its route built again. An order with the side given and either end arriving (every coupling this mod sends,
    // PosedWaypoint.CoupleOrder) is left alone, with a route whose steps still name the leading end by the old letter: the
    // engineer takes the train's far end for the leading one, turns around a metre short of the car and brakes. Most
    // trains still rolled into the car fast enough to couple; one that was a little slower touched it below the half mile
    // an hour the game needs, and then stood there with no route ("Already positioned at waypoint": BEW 1000 at SAL 22362,
    // 2026-12-24). The letters in the route's steps are turned over with the train instead; the route itself is still right.
    [HarmonyPatch(typeof(AutoEngineerPlanner))]
    internal static class PatchPosedRouteReversal
    {
        private sealed class Built
        {
            internal List<RouteSearch.Step> Route;
            internal bool FrontIsA;
        }

        // For each planner, its route and which way round the locomotive was when the route's ends were named.
        private static readonly ConditionalWeakTable<AutoEngineerPlanner, Built> Routes = new();

        [HarmonyPostfix]
        [HarmonyPatch("RebuildRoute")]
        private static void RebuildRoutePostfix(AutoEngineerPlanner __instance, List<RouteSearch.Step> ____route, BaseLocomotive ____locomotive)
        {
            if (____locomotive != null)
            {
                Note(__instance, ____route, ____locomotive);
            }
        }

        private static void Note(AutoEngineerPlanner planner, List<RouteSearch.Step> route, BaseLocomotive locomotive)
        {
            Built built = Routes.GetOrCreateValue(planner);
            built.Route = route;
            built.FrontIsA = locomotive.FrontIsA;
        }

        // Runs at the start of every route tick, before the planner reads the steps.
        [HarmonyPostfix]
        [HarmonyPatch("FollowConsistReversal")]
        private static void FollowConsistReversalPostfix(AutoEngineerPlanner __instance, OrderWaypoint waypoint, bool __result,
            List<RouteSearch.Step> ____route, BaseLocomotive ____locomotive, IGraphView ____graphView)
        {
            // __result: the game turned the order over itself and builds the route again.
            if (__result || ____route == null || ____locomotive == null)
            {
                return;
            }
            try
            {
                if (!Routes.TryGetValue(__instance, out Built built) || !ReferenceEquals(built.Route, ____route))
                {
                    Note(__instance, ____route, ____locomotive);
                    return;
                }
                if (built.FrontIsA == ____locomotive.FrontIsA)
                {
                    return;
                }
                built.FrontIsA = ____locomotive.FrontIsA;
                if (!waypoint.IsPosed || waypoint.ArrivingEnd != WaypointEnd.Nearest)
                {
                    return;
                }
                for (int i = 0; i < ____route.Count; i++)
                {
                    RouteSearch.Step step = ____route[i];
                    ConsistEnd leading = step.LeadingEnd == ConsistEnd.A ? ConsistEnd.B : ConsistEnd.A;
                    ____route[i] = step.Node == null
                        ? new RouteSearch.Step(step.Location, step.Direction, leading, step.Distance, ____graphView, step.Flags)
                        : new RouteSearch.Step(step.Location, step.Node, step.Direction, leading, step.Distance, ____graphView, step.Flags);
                }
                ModLocator.Loader.LogDebug($"{____locomotive.Ident}: the game turned the train's ends over; its route follows");
            }
            catch (Exception e)
            {
                ModLifecycle.LogOnce("PatchPosedRouteReversal", "Turning a route over with its train failed:", e);
            }
        }
    }
}
