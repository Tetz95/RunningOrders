using HarmonyLib;
using Model;
using Model.AI;
using System;
using System.Collections.Generic;
using System.Reflection;
using Track;
using Track.Search;
using UnityEngine;
using RunningOrders.Model;

namespace RunningOrders.Services
{
    // What the auto engineer's route says about a train on its way to a waypoint: whether the train is on its last leg in
    // (and from where it comes), and whether the game's best route to another point runs over the waypoint's track.
    internal static class ApproachRoute
    {
        private static readonly MethodInfo PlannerRouteStart = AccessTools.Method(typeof(AutoEngineerPlanner), "RouteStartLocation", [typeof(float).MakeByRefType()]);

        private static readonly AccessTools.FieldRef<AutoEngineerPlanner, float> PlannerMaximumLength =
            ModLifecycle.Reflect("ApproachRoute.PlannerMaximumLength", () => AccessTools.FieldRefAccess<AutoEngineerPlanner, float>("_maximumLength"));

        private static readonly AccessTools.FieldRef<AutoEngineerPlanner, List<RouteSearch.Step>> PlannerRoute =
            ModLifecycle.Reflect("ApproachRoute.PlannerRoute", () => AccessTools.FieldRefAccess<AutoEngineerPlanner, List<RouteSearch.Step>>("_route"));

        private static readonly AccessTools.FieldRef<AutoEngineerPlanner, int> PlannerStartStep =
            ModLifecycle.Reflect("ApproachRoute.PlannerStartStep", () => AccessTools.FieldRefAccess<AutoEngineerPlanner, int>("_startStepIndex"));

        // The game's own route search (as the auto engineer will run it) from where the train is now to a point beyond the
        // waypoint: does it run over the waypoint's track segment? When in doubt, no.
        internal static bool RouteRunsOverWaypoint(ManagedWaypoint wp, Location target)
        {
            try
            {
                AutoEngineerPlanner planner = (wp.Locomotive as BaseLocomotive)?.AutoEngineerPlanner;
                TrackSegment segment = wp.Location.segment;
                if (planner == null || segment == null || PlannerRouteStart == null || PlannerMaximumLength == null)
                {
                    return false;
                }
                if (target.segment == segment)
                {
                    return true;
                }
                object[] args = { 0f };
                Location start = (Location)PlannerRouteStart.Invoke(planner, args);
                var steps = new List<RouteSearch.Step>();
                if (!RouteSearch.FindRoute(Graph.Shared.Current, start, target, HeuristicCosts.AutoEngineer, steps, out _,
                        checkForCars: false, PlannerMaximumLength(planner), (float)args[0]))
                {
                    return false;
                }
                for (int i = 0; i < steps.Count; i++)
                {
                    if (steps[i].Location.segment == segment)
                    {
                        return true;
                    }
                    if (i > 0 && steps[i].Node != null && steps[i - 1].Node != null
                        && (steps[i].Node == segment.a && steps[i - 1].Node == segment.b || steps[i].Node == segment.b && steps[i - 1].Node == segment.a))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // False while the auto engineer's route to the waypoint still turns back. Otherwise the point the train comes
        // from on its last approach (the route's last step before the waypoint, or the train's end nearest the
        // waypoint), which sets which way is beyond the waypoint.
        internal static bool TryGetLastLeg(ManagedWaypoint wp, ICarService carService, out Vector3 approachFrom)
        {
            approachFrom = default;
            AutoEngineerPlanner planner = (wp.Locomotive as BaseLocomotive)?.AutoEngineerPlanner;
            List<RouteSearch.Step> route = planner == null ? null : PlannerRoute(planner);
            if (route == null || route.Count == 0)
            {
                return false;
            }
            // The route to this waypoint, not the one before it: the game finds a new route a moment after the waypoint
            // is sent, and until then still holds the old one.
            Vector3 waypointAt = Graph.Shared.GetPosition(wp.Location);
            if (Vector3.Distance(route[route.Count - 1].Position, waypointAt) > 2f)
            {
                return false;
            }
            int start = Math.Max(0, PlannerStartStep(planner));
            for (int i = start + 1; i < route.Count; i++)
            {
                if (route[i].Direction != route[i - 1].Direction)
                {
                    return false;
                }
            }
            for (int i = route.Count - 2; i >= start; i--)
            {
                Vector3 position = route[i].Position;
                if (Vector3.Distance(position, waypointAt) > 2f)
                {
                    approachFrom = position;
                    return true;
                }
            }
            (Location closest, _) = carService.GetTrainEndLocations(wp.Locomotive, wp.Location, out _, out _, out _, out _, out _);
            approachFrom = Graph.Shared.GetPosition(closest);
            return Vector3.Distance(approachFrom, waypointAt) > 2f;
        }

        // Whether the auto engineer's route ends at the target (its route target location) and runs there without turning
        // back. When in doubt, no.
        internal static bool OnLastLegTo(AutoEngineerPlanner planner, Location target)
        {
            try
            {
                List<RouteSearch.Step> route = planner == null || PlannerRoute == null || PlannerStartStep == null ? null : PlannerRoute(planner);
                if (route == null || route.Count < 2)
                {
                    return false;
                }
                if (Vector3.Distance(route[route.Count - 1].Position, Graph.Shared.GetPosition(target)) > 3f)
                {
                    return false;
                }
                int start = Math.Max(0, PlannerStartStep(planner));
                for (int i = start + 1; i < route.Count; i++)
                {
                    if (route[i].Direction != route[i - 1].Direction)
                    {
                        return false;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Whether the auto engineer's route still turns back ahead of the train (it has a switch to clear first). When in
        // doubt, no.
        internal static bool TurnsBackAhead(ManagedWaypoint wp)
        {
            try
            {
                AutoEngineerPlanner planner = (wp.Locomotive as BaseLocomotive)?.AutoEngineerPlanner;
                List<RouteSearch.Step> route = planner == null || PlannerRoute == null || PlannerStartStep == null ? null : PlannerRoute(planner);
                if (route == null || route.Count < 2)
                {
                    return false;
                }
                int start = Math.Max(0, PlannerStartStep(planner));
                for (int i = start + 1; i < route.Count; i++)
                {
                    if (route[i].Direction != route[i - 1].Direction)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Whether the auto engineer has planned its route to this waypoint (the route ends at the mark) and that route runs
        // over the point, ahead of the train's leading end. Right after an order goes out the planner still holds the
        // route (and status) of the order before it, which may name a car standing off the other end of the train. When
        // in doubt, no.
        internal static bool PlannedRouteRunsOver(ManagedWaypoint wp, Location point)
        {
            try
            {
                AutoEngineerPlanner planner = (wp.Locomotive as BaseLocomotive)?.AutoEngineerPlanner;
                List<RouteSearch.Step> route = planner == null || PlannerRoute == null || PlannerStartStep == null ? null : PlannerRoute(planner);
                TrackSegment segment = point.segment;
                if (route == null || route.Count < 2 || segment == null)
                {
                    return false;
                }
                Graph graph = Graph.Shared;
                if (Vector3.Distance(route[route.Count - 1].Position, graph.GetPosition(wp.Location)) > 2f)
                {
                    return false;
                }
                int start = Math.Max(0, PlannerStartStep(planner));
                if (start >= route.Count - 1)
                {
                    return false;
                }
                bool onRoute = false;
                for (int i = start; i < route.Count && !onRoute; i++)
                {
                    onRoute = route[i].Location.segment == segment
                        || i > start && route[i].Node != null && route[i - 1].Node != null
                        && (route[i].Node == segment.a && route[i - 1].Node == segment.b || route[i].Node == segment.b && route[i - 1].Node == segment.a);
                }
                if (!onRoute)
                {
                    return false;
                }
                // Ahead of the start, the way the route sets off (a coupler just behind the start allowed for).
                Vector3 from = route[start].Position;
                Vector3 pointAt = graph.GetPosition(point);
                for (int i = start + 1; i < route.Count; i++)
                {
                    Vector3 way = route[i].Position - from;
                    if (way.magnitude > 1f)
                    {
                        return Vector3.Dot(pointAt - from, way.normalized) > -AheadToleranceMeters;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private const float AheadToleranceMeters = 2f;

        // The location facing away from a point (where the train comes from), so moving from it runs beyond.
        internal static Location OrientedAwayFrom(Location location, Vector3 point)
        {
            Graph graph = Graph.Shared;
            Vector3 ahead = graph.GetPosition(graph.LocationByMoving(location, 5f, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true));
            Vector3 behind = graph.GetPosition(graph.LocationByMoving(location.Flipped(), 5f, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true));
            return Vector3.Distance(ahead, point) >= Vector3.Distance(behind, point) ? location : location.Flipped();
        }
    }
}
