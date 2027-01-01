using Model;
using Model.AI;
using Model.AI.Waypoints;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Track;
using Track.Search;

namespace RunningOrders.Services
{
    // Which leg of each junction the train lies over at a posed waypoint: every way it can lie there at that end and side,
    // and the one the auto engineer gets to over the shortest route from where the train stands. A standing car on the
    // route, or where the train would lie, adds the price the game's own search puts on it (LegChoice): the route length
    // the game gives is that of its search without cars, so a leg with a car parked on it won when it was the shorter
    // (jackie, 2026-12-20: a coach on Whittier's caboose track). So does each turn-back.
    internal static class BodyLegs
    {
        // Ways to lie, at most (a ladder of switches under a long train); past that the game chooses.
        private const int Most = 8;

        public static bool TryOrder(BaseLocomotive locomotive, Location mark, WaypointEnd end, BodyToward side, float length, IReadOnlyList<JunctionTurn> recorded,
            string coupleToCarId, Car.End? carEnd, out OrderWaypoint order)
        {
            order = default;
            IGraphView graph = Graph.Shared.Current;
            var ways = new List<(PlacementResult placement, List<JunctionTurn> turns)>();
            if (!Enumerate(graph, mark, side, length, new List<JunctionTurn>(), ways) || ways.Count == 0)
            {
                return false;
            }
            if (ways.Count == 1)
            {
                order = OrderFor(ways[0]);
                return true;
            }
            var watch = Stopwatch.StartNew();
            List<Car> cars = locomotive.EnumerateCoupled().ToList();
            bool forward = new AutoEngineerPersistence(locomotive.KeyValueObject).Orders.Forward;
            var own = new HashSet<Car>(cars);
            var distances = new float?[ways.Count];
            var turnBacks = new int[ways.Count];
            var inTheWay = new int[ways.Count];
            var picked = new bool[ways.Count];
            for (int i = 0; i < ways.Count; i++)
            {
                picked[i] = recorded != null && LegChoice.Follows(ways[i].turns, recorded);
                if (!AutoEngineerPlanner.TryPlanRoute(locomotive, cars, length, forward, OrderFor(ways[i]), graph, out _, out List<RouteSearch.Step> route, out string message, out float distance, out _))
                {
                    if (message == null || !message.EndsWith("Already positioned at waypoint."))
                    {
                        continue;
                    }
                    distance = 0f;
                    route = null;
                }
                else
                {
                    // Not the length handed back: that is the search's without cars. This route may go around a parked car and
                    // back onto the leg from its far side, which is the long way that should lose.
                    distance = route.Sum(step => step.Distance);
                }
                distances[i] = distance;
                for (int s = 1; route != null && s < route.Count; s++)
                {
                    if (route[s].Direction != route[s - 1].Direction)
                    {
                        turnBacks[i]++;
                    }
                }
                inTheWay[i] = CarsInTheWay.Count(graph, route, ways[i].turns, WaypointPose.IntoBody(mark, side), length, own, coupleToCarId);
            }
            int best = LegChoice.Best(distances, turnBacks, inTheWay, HeuristicCosts.AutoEngineer.CarBlockingRoute, picked);
            if (best < 0)
            {
                return false;
            }
            order = OrderFor(ways[best]);
            string instead = picked.Contains(true) && !picked[best] ? $" instead of the picked [{string.Join(", ", recorded)}]" : "";
            string each = string.Join(", ", ways.Select((way, i) => distances[i] == null ? "no route" : $"{distances[i]:0} m{(turnBacks[i] > 0 ? $" turning back {turnBacks[i]}x" : "")}{(inTheWay[i] > 0 ? $" with {inTheWay[i]} car(s) in the way" : "")}"));
            ModLocator.Loader.Log($"{locomotive.Ident}: lies over [{string.Join(", ", ways[best].turns)}]{instead}, {distances[best]:0} m away{(inTheWay[best] > 0 ? $", {inTheWay[best]} car(s) in the way" : "")}; {ways.Count} ways ({each}), {watch.Elapsed.TotalMilliseconds:0.0} ms");
            return true;

            OrderWaypoint OrderFor((PlacementResult placement, List<JunctionTurn> turns) way) =>
                PosedWaypoint.FromPlacement(mark, end, side, way.placement, way.turns, coupleToCarId, carEnd);
        }

        // Walks the train's length from the mark, taking each junction's legs in turn. False where that can't be done (too
        // many, or a turntable), so the game places the train as it would.
        private static bool Enumerate(IGraphView graph, Location mark, BodyToward side, float length, List<JunctionTurn> turns,
            List<(PlacementResult placement, List<JunctionTurn> turns)> ways)
        {
            var spans = new List<WalkSegment>();
            var crossed = new List<JunctionTurn>();
            PlacementResult placement = TrackPlacement.Walk(graph, WaypointPose.IntoBody(mark, side), length, turns, spans, crossed);
            if (placement.IsComplete)
            {
                ways.Add((placement, crossed));
                return ways.Count <= Most;
            }
            if (placement.Outcome == PlacementOutcome.RanOutOfTrack)
            {
                return true; // too short a leg is no way to lie
            }
            if (placement.Outcome != PlacementOutcome.TurnUnrecorded || spans.Count == 0)
            {
                return false;
            }
            WalkSegment last = spans[spans.Count - 1];
            TrackNode node = last.EnteredVia != null ? last.Segment.GetOtherNode(last.EnteredVia) : mark.segment.NodeForEnd(WaypointPose.ToSegmentEnd(side));
            if (node == null || turns.Any(t => t.NodeId == node.id) || !graph.DecodeSwitchAt(node, out TrackSegment enter, out TrackSegment a, out TrackSegment b) || last.Segment != enter)
            {
                return false;
            }
            foreach (TrackSegment leg in new[] { a, b })
            {
                if (!Enumerate(graph, mark, side, length, new List<JunctionTurn>(turns) { new JunctionTurn(node.id, enter.id, leg.id) }, ways))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
