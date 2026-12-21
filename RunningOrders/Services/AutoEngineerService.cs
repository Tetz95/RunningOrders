using Game.Messages;
using HarmonyLib;
using Model;
using Model.AI;
using System;
using System.Linq;
using System.Reflection;
using Track;
using UI.EngineControls;
using RunningOrders.Model;

namespace RunningOrders.Services
{
    internal class AutoEngineerService(ICarService carService)
    {
        public void SendToWaypoint(AutoEngineerOrdersHelper ordersHelper, Location location, string coupleToCarId = null, QueuedPose pose = null)
        {
            // 2026.1 waypoint orders carry the location as a string, and the pose the player picked, if any.
            Location mark = InsideSegment(location);
            string locationString = Graph.LocationToString(mark);
            OrderWaypoint? maybeWaypoint = pose != null && !pose.IsEmpty
                ? pose.ToOrder((BaseLocomotive)Traverse.Create(ordersHelper).Field<Car>("_locomotive").Value, mark, locationString, coupleToCarId)
                : new OrderWaypoint(locationString, coupleToCarId);
            ordersHelper.SetOrdersValue(null, null, null, null, maybeWaypoint);
        }

        // The order keeps its waypoint as text with the distance rounded to 1 mm, so a waypoint on the very end of a
        // segment could round past it (47.088 on a 47.08782 m segment): the game then failed to route there on every
        // try and the train never set off. A centimetre inside the segment survives the rounding.
        private const float SegmentEndMargin = 0.01f;

        // Whether two waypoint location strings name the same mark. The order carries the mark moved up to a centimetre
        // inside its segment (InsideSegment) while the queue keeps it as placed, so they are compared as track
        // positions, not as text.
        internal static bool SameMark(string a, string b)
        {
            if (a == b)
            {
                return true;
            }
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }
            try
            {
                Location la = Graph.Shared.ResolveLocationString(a).Clamped();
                Location lb = Graph.Shared.ResolveLocationString(b).Clamped();
                if (la.segment == null || la.segment != lb.segment)
                {
                    return false;
                }
                float da = la.end == TrackSegment.End.A ? la.distance : la.segment.GetLength() - la.distance;
                float db = lb.end == TrackSegment.End.A ? lb.distance : lb.segment.GetLength() - lb.distance;
                return Math.Abs(da - db) <= 2f * SegmentEndMargin + 0.001f;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static Location InsideSegment(Location location)
        {
            Location clamped = location.Clamped();
            if (clamped.segment == null)
            {
                return clamped;
            }
            float length = clamped.segment.GetLength();
            if (length <= 2f * SegmentEndMargin)
            {
                return clamped;
            }
            float distance = Math.Min(Math.Max(clamped.distance, SegmentEndMargin), length - SegmentEndMargin);
            return new Location(clamped.segment, distance, clamped.end);
        }

        // Sends the locomotive to couple to one end of a car, as the game's own coupling order (the train placed against
        // that coupler, and a coupling by the wrong ends caught on arrival). The game lays the train out behind the coupler
        // along the switches as they stand now; the legs are worked out here instead (BodyLegs: the ones picked for the
        // waypoint, the shortest, no car in the way), and only left to the game when that can't be done.
        public void SendToCouple(AutoEngineerOrdersHelper ordersHelper, Location couplerLocation, Car car, Car.LogicalEnd end, QueuedPose picked = null)
        {
            var locomotive = (BaseLocomotive)Traverse.Create(ordersHelper).Field<Car>("_locomotive").Value;
            Car.End carEnd = car.LogicalToEnd(end);
            Location mark = global::Model.AI.Waypoints.PosedWaypoint.CouplerMark(Graph.Shared.Current, car, carEnd);
            Track.Search.BodyToward side = Track.Search.WaypointPose.ToBodyToward(global::Model.AI.Waypoints.PosedWaypoint.CouplerBodySide(mark));
            float length = AutoEngineerPlanner.CalculateTotalLength(locomotive.EnumerateCoupled().ToList());
            if (!BodyLegs.TryOrder(locomotive, mark, WaypointEnd.Nearest, side, length, OrderWaypoint.DecodeTurns(picked?.Turns), car.id, carEnd, out OrderWaypoint waypoint))
            {
                waypoint = global::Model.AI.Waypoints.PosedWaypoint.CoupleOrder(locomotive, Graph.Shared.Current, car, carEnd, WaypointEnd.Nearest);
            }
            ordersHelper.SetOrdersValue(null, null, null, null, waypoint);
        }

        // A coupling order without the pose: the engineer takes the plain way to the car's coupler. The posed order lays
        // the train out behind the coupler along the switches as they stand, and when that runs down another leg than the
        // train is on, the engineer goes the long way round to arrive that way (a car just ahead of the train included).
        public void SendToCoupleDirect(AutoEngineerOrdersHelper ordersHelper, Car car, Car.LogicalEnd end)
        {
            Car.End carEnd = car.LogicalToEnd(end);
            Location mark = global::Model.AI.Waypoints.PosedWaypoint.CouplerMark(Graph.Shared.Current, car, carEnd);
            var waypoint = new OrderWaypoint(Graph.LocationToString(mark), car.id, WaypointEnd.Nearest, Track.Search.BodyToward.Unspecified, null, 0f, carEnd);
            ordersHelper.SetOrdersValue(null, null, null, null, waypoint);
        }

        public void SendToWaypoint(BaseLocomotive loco, Location location, string coupleToCarId = null)
        {
            var ordersHelper = GetOrdersHelper(loco);
            SendToWaypoint(ordersHelper, location, coupleToCarId);
        }

        // From the locomotive's own key-value object, as the game's own UI does (GameInput, NativeBaseLocomotive): the Auto
        // Engineer's planner, whose persistence this read before, exists only on the host, so on a client every order
        // read or write through it failed (picks, Resume, a reordered first waypoint). The planner builds its own the same
        // way, so on the host nothing changes.
        public AutoEngineerOrdersHelper GetOrdersHelper(BaseLocomotive locomotive) =>
            new(locomotive, new AutoEngineerPersistence(locomotive.KeyValueObject));

        public string GetPlannerStatus(BaseLocomotive locomotive) =>
            new AutoEngineerPersistence(locomotive.KeyValueObject).PlannerStatus;

        public void CancelActiveOrders(BaseLocomotive loco)
        {
            ModLocator.Loader.Log($"Canceling active orders for {loco.Ident}");
            AutoEngineerOrdersHelper ordersHelper = GetOrdersHelper(loco);

            if (ordersHelper.Mode == AutoEngineerMode.Waypoint)
            {
                ordersHelper.ClearWaypoint();
            }
        }

        public (Location location, string coupleToCarId) GetCurrentOrderWaypoint(BaseLocomotive loco)
        {
            var ordersHelper = GetOrdersHelper(loco);
            OrderWaypoint? waypoint = ordersHelper.Orders.Waypoint;
            if (waypoint.HasValue)
            {
                OrderWaypoint valueOrDefault = waypoint.GetValueOrDefault();
                Location resolvedLocation = Graph.Shared.ResolveLocationString(valueOrDefault.LocationString);
                return (resolvedLocation, valueOrDefault.CoupleToCarId);
            }

            return (Location.Invalid, "");
        }

        public bool HasActiveWaypoint(AutoEngineerOrdersHelper ordersHelper)
        {
            return ordersHelper.Orders.Waypoint.HasValue;
        }

        public bool IsInWaypointMode(AutoEngineerOrdersHelper ordersHelper)
        {
            return ordersHelper.Orders.Mode == Game.Messages.AutoEngineerMode.Waypoint;
        }

        public bool AtEndOfTrack(BaseLocomotive loco)
        {
            string plannerStatus = GetPlannerStatus(loco);
            return plannerStatus == "End of Track";
        }

        public bool IsNearWaypoint(ManagedWaypoint waypoint) => IsNearWaypoint(waypoint, out _);

        public bool IsNearWaypoint(ManagedWaypoint waypoint, out float closestDistance)
        {
            (Location closestTrainEnd, Location _) = carService.GetTrainEndLocations(waypoint.Locomotive, waypoint.Location, out closestDistance, out _, out _, out _, out _);
            // The straight-line distance alone would count a train on a parallel track as near
            return closestDistance < 10 && Graph.Shared.Current.CheckSameRoute(closestTrainEnd, waypoint.Location, 10f);
        }

        public int GetOrdersMaxSpeed(BaseLocomotive locomotive)
        {
            var ordersHelper = GetOrdersHelper(locomotive);
            return ordersHelper.Orders.MaxSpeedMph;
        }
    }
}
