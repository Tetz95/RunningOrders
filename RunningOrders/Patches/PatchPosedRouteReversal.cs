using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Model;
using Model.AI;
using Model.AI.Waypoints;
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
    // A coupling with the arriving end named (placed on the car with the front or back picked) had the same end: the game
    // turns the order over and builds the route again from a metre short of the car, which gives "Already positioned at
    // waypoint" and no route, and the train brakes and only touches the car (BEW 1000 at MON 9255, 2026-12-31). Its route
    // is kept and turned over too; the order is still the game's to turn over.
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

        // Runs just before the game turns the order over, with the game's own test for it. The route is marked as built for
        // the turned order, so the order change doesn't build it again.
        [HarmonyPrefix]
        [HarmonyPatch("FollowConsistReversal")]
        private static void FollowConsistReversalPrefix(OrderWaypoint waypoint, List<RouteSearch.Step> ____route, BaseLocomotive ____locomotive,
            IGraphView ____graphView, (Car car, Car.End end) ____consistEndAWas, ref OrderWaypoint ____lastRouteWaypoint)
        {
            if (!waypoint.WantsCouple || waypoint.ArrivingEnd == WaypointEnd.Nearest || ____route == null || ____route.Count == 0
                || ____locomotive == null || ____consistEndAWas.car == null || !____lastRouteWaypoint.Equals(waypoint))
            {
                return;
            }
            try
            {
                Car last = ____locomotive.EnumerateCoupled(Car.LogicalEnd.B).First();
                if (____consistEndAWas.car != last || ____consistEndAWas.end != last.LogicalToEnd(Car.LogicalEnd.B))
                {
                    return;
                }
                TurnOver(____route, ____graphView);
                OrderWaypoint turned = waypoint;
                turned.ArrivingEnd = PosedWaypoint.Flipped(waypoint.ArrivingEnd);
                ____lastRouteWaypoint = turned;
                ModLocator.Loader.LogDebug($"{____locomotive.Ident}: the game turned the train's ends over on its way to couple; its route is kept");
            }
            catch (Exception e)
            {
                ModLifecycle.LogOnce("PatchPosedRouteReversal", "Turning a route over with its train failed:", e);
            }
        }

        private static void TurnOver(List<RouteSearch.Step> route, IGraphView graphView)
        {
            for (int i = 0; i < route.Count; i++)
            {
                RouteSearch.Step step = route[i];
                ConsistEnd leading = step.LeadingEnd == ConsistEnd.A ? ConsistEnd.B : ConsistEnd.A;
                route[i] = step.Node == null
                    ? new RouteSearch.Step(step.Location, step.Direction, leading, step.Distance, graphView, step.Flags)
                    : new RouteSearch.Step(step.Location, step.Node, step.Direction, leading, step.Distance, graphView, step.Flags);
            }
        }

        // Runs at the start of every route tick, before the planner reads the steps.
        [HarmonyPostfix]
        [HarmonyPatch("FollowConsistReversal")]
        private static void FollowConsistReversalPostfix(AutoEngineerPlanner __instance, OrderWaypoint waypoint, bool __result,
            List<RouteSearch.Step> ____route, BaseLocomotive ____locomotive, IGraphView ____graphView)
        {
            if (____route == null || ____locomotive == null)
            {
                return;
            }
            // The game turned the order over itself: its route is built again, or a coupling's was turned over in the prefix.
            if (__result)
            {
                Note(__instance, ____route, ____locomotive);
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
                TurnOver(____route, ____graphView);
                ModLocator.Loader.LogDebug($"{____locomotive.Ident}: the game turned the train's ends over; its route follows");
            }
            catch (Exception e)
            {
                ModLifecycle.LogOnce("PatchPosedRouteReversal", "Turning a route over with its train failed:", e);
            }
        }
    }
}
