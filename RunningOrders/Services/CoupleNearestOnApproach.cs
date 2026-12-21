using Model;
using System;
using System.Collections.Generic;
using Track;
using UI.EngineControls;
using UnityEngine;
using RunningOrders.Model;

namespace RunningOrders.Services
{
    // Couple to nearest, stopping at the waypoint or not (user 2026-11-27: stopping first served nothing): the car was
    // searched for only on arrival, and 2026.1's engineer brakes to a stand at the end of its route (the waypoint)
    // before the coupling order went out. Searched as
    // the train runs in on its last leg (no turn-back left), ahead of the mark facing away from the approach, the
    // coupling order replaces the waypoint and the train runs on to the car. Nothing found, or the best route to the car
    // not over the waypoint (a car the train would have to back up for): left to arrival (WaypointResolver), as before.
    // First, for stopping waypoints too: a mark on a car (or within 0.5 m of its coupler) couples to that car's cut at
    // once, since the train would stop short of the cars and never arrive (CouplingService.TryFindCarAtMark).
    internal class CoupleNearestOnApproach(CouplingService couplingService, ICarService carService)
    {
        private const float RetrySeconds = 3f;
        // A train stopped short couples to a car found ahead only if the car's coupler is this close to the mark, along the
        // track (a car on the next track over is near in a straight line, but not along the track).
        private const float HeldShortMeters = 20f;
        // Held short by the same car under the same order this long before closing up (as ShoveClear): the planner's status
        // can still name a car from before the order went out. krzychukoko, 2026-12-04: a train that had shoved a cut in and
        // been uncoupled from it was sent elsewhere; the old status still said "Approaching" the cut, and the waypoint was
        // moved onto its coupler, a meter from the train, with no route to it.
        private const float HeldSeconds = 20f;
        private readonly Dictionary<string, float> _tried = [];
        private readonly Dictionary<string, (string key, float since)> _holdSeen = [];

        // True when the coupling order went out (the waypoint is now a coupling to that car).
        // Held short of the mark by cars standing in the way (a stopping waypoint without coupling orders): the engineer
        // keeps its distance ("Lookin' at another train") and waits there, maybe still over a switch, and the train never
        // arrives (user, 2026-11-27). A crew would shove up to the cars: the train couples to the nearest of them, is parted
        // from it again at that joint (CloseUpStep), and the waypoint's orders run there. Only when the planner itself says
        // a car on its route limits it ("Approaching <car>"), the train has stopped, that car is on the route the engineer
        // planned for this order, ahead of the train and short of the mark, and all of that has held for HeldSeconds.
        private bool TryCloseUp(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            if (TryCloseUpNow(wp, ordersHelper, out bool held))
            {
                return true;
            }
            if (!held)
            {
                _holdSeen.Remove(wp.Id);
            }
            return false;
        }

        // held: the train is held short and the hold is being timed (keep its start).
        private bool TryCloseUpNow(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, out bool held)
        {
            held = false;
            if (!wp.StopAtWaypoint || wp.HasAnyCouplingOrders || !string.IsNullOrEmpty(wp.CoupleToCarId)
                || !string.IsNullOrEmpty(wp.Progress.ClosingUpToCarId))
            {
                return false;
            }
            if (_tried.TryGetValue(wp.Id, out float tried) && Time.time - tried < RetrySeconds)
            {
                held = _holdSeen.ContainsKey(wp.Id);
                return false;
            }
            if (_tried.Count > 200)
            {
                _tried.Clear();
                _holdSeen.Clear();
            }
            _tried[wp.Id] = Time.time;
            try
            {
                if (!WaypointResolver.IsTrainStopped(carService, wp))
                {
                    return false;
                }
                string status = new global::Model.AI.AutoEngineerPersistence(wp.Locomotive.KeyValueObject).PlannerStatus ?? "";
                if (!status.StartsWith(Approaching))
                {
                    return false;
                }
                if (!couplingService.TryFindNearbyCar(wp, null, out Car car, out Car.LogicalEnd end, out Location coupler, out _)
                    || status != Approaching + car.DisplayName)
                {
                    return false;
                }
                // Standing cars only: not another train (a cut with a locomotive) waiting ahead of this one.
                foreach (Car c in carService.EnumerateCoupled(car))
                {
                    if (c is BaseLocomotive)
                    {
                        return false;
                    }
                }
                Location from = wp.Locomotive.OpsLocation;
                if (!Track.Search.GraphRouteSearchExtension.TryFindDistance(Graph.Shared, from, coupler, out float toCar)
                    || !Track.Search.GraphRouteSearchExtension.TryFindDistance(Graph.Shared, from, wp.Location, out float toMark)
                    || toMark <= toCar
                    || !ApproachRoute.PlannedRouteRunsOver(wp, coupler))
                {
                    return false;
                }
                held = true;
                string holdKey = car.id + "|" + (ordersHelper.Orders.Waypoint?.LocationString ?? "");
                if (!_holdSeen.TryGetValue(wp.Id, out var seen) || seen.key != holdKey)
                {
                    _holdSeen[wp.Id] = (holdKey, Time.time);
                    return false;
                }
                if (Time.time - seen.since < HeldSeconds)
                {
                    return false;
                }
                _holdSeen.Remove(wp.Id);
                ModLocator.Loader.Log($"{wp.Locomotive.Ident} is held short of the waypoint by {car.Ident}; closing up to it");
                couplingService.SendCloseUp(wp, ordersHelper, car, end, coupler);
                _tried.Remove(wp.Id);
                return true;
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogDebug($"{wp.Locomotive.Ident}: closing up failed ({e.Message})");
                return false;
            }
        }

        // The planner's status when a car on its route limits how far it can go (AutoEngineerPlanner).
        private const string Approaching = "Approaching ";

        // Held short by the same car under the same order this long before a couple-to-nearest waypoint couples to it (a
        // status from before the order went out can linger a moment).
        private const float HeldCouplingSeconds = 5f;

        // Whether the engineer is held short of the mark by this car, as TryCloseUp checks it: the planner says the car
        // limits it, and the car's coupler is on the route the engineer planned for this order, ahead of the train and
        // short of the mark, for HeldCouplingSeconds.
        private bool HeldShortBy(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, Car car, Location coupler,
            float seconds = HeldCouplingSeconds)
        {
            string status = new global::Model.AI.AutoEngineerPersistence(wp.Locomotive.KeyValueObject).PlannerStatus ?? "";
            Location from = wp.Locomotive.OpsLocation;
            bool held = status == Approaching + car.DisplayName
                && Track.Search.GraphRouteSearchExtension.TryFindDistance(Graph.Shared, from, coupler, out float toCar)
                && Track.Search.GraphRouteSearchExtension.TryFindDistance(Graph.Shared, from, wp.Location, out float toMark)
                && toMark > toCar
                && ApproachRoute.PlannedRouteRunsOver(wp, coupler);
            if (!held)
            {
                _holdSeen.Remove(wp.Id);
                return false;
            }
            string holdKey = car.id + "|" + (ordersHelper.Orders.Waypoint?.LocationString ?? "");
            if (!_holdSeen.TryGetValue(wp.Id, out var seen) || seen.key != holdKey)
            {
                _holdSeen[wp.Id] = (holdKey, Time.time);
                return false;
            }
            if (Time.time - seen.since < seconds)
            {
                return false;
            }
            _holdSeen.Remove(wp.Id);
            return true;
        }

        // Waypoints whose mark is on the far end of a cut, while the train runs around the cars to it.
        private readonly HashSet<string> _runningAround = [];

        // The mark is on a cut (TryFindCarAtMark). Couples to the coupler nearest the mark when the train reaches it first.
        // When the mark is on the cut's far end, the waypoint (posed: the side the player picked) takes the train around the
        // cars, and the coupling goes out once the train runs in to that end with no turn back left, the route over the
        // coupler. Held short at the near end instead (the train can't get round), it couples there, as before.
        // onCut: the mark is on a cut (true also while the train runs around it: nothing else is tried meanwhile).
        private bool TryCoupleAtMark(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, out bool onCut)
        {
            onCut = couplingService.TryFindCarAtMark(wp, out Car marked, out Car.LogicalEnd markedEnd, out Location markedAt,
                out Car first, out Car.LogicalEnd firstEnd, out Location firstAt);
            if (!onCut)
            {
                _runningAround.Remove(wp.Id);
                return false;
            }
            string ident = wp.Locomotive.Ident.ToString();
            bool farEnd = marked != first || markedEnd != firstEnd;
            if (farEnd || _runningAround.Contains(wp.Id))
            {
                bool runningIn = !ApproachRoute.TurnsBackAhead(wp) && ApproachRoute.PlannedRouteRunsOver(wp, markedAt);
                if (!farEnd && runningIn)
                {
                    ModLocator.Loader.Log($"{ident} has run around {marked.Ident}'s cut; coupling to the end at the mark");
                }
                else if (!farEnd && HeldShortBy(wp, ordersHelper, marked, markedAt, HeldSeconds))
                {
                    ModLocator.Loader.Log($"{ident} is held short by {marked.Ident}, the end at the mark; coupling to it");
                }
                else if (farEnd && HeldShortBy(wp, ordersHelper, first, firstAt, HeldSeconds))
                {
                    ModLocator.Loader.Log($"{ident} is held short by {first.Ident} on the near side of the cut and can't get round to the mark; coupling to it");
                    marked = first;
                    markedEnd = firstEnd;
                    markedAt = firstAt;
                }
                else
                {
                    if (_runningAround.Add(wp.Id))
                    {
                        ModLocator.Loader.Log($"{ident}: the waypoint's mark is on the far end of {marked.Ident}'s cut; running around the cars to couple there");
                    }
                    return false;
                }
            }
            else
            {
                ModLocator.Loader.Log($"{ident}: the waypoint's mark is on {marked.Ident}'s cut (or within 0.5 m of it); coupling to {marked.Ident}");
            }
            _runningAround.Remove(wp.Id);
            couplingService.SendNearbyCoupling(wp, ordersHelper, marked, markedEnd, markedAt);
            return true;
        }

        // How far before the mark the search for the car holding the train starts (the train may have stopped just short of
        // the mark), and how closely it looks.
        private const float PastSearchBackMeters = 10f;
        private const float PastSearchStepMeters = 3f;

        private readonly Dictionary<string, (string carId, float since)> _noRoomSeen = [];

        // Picked to lie past the mark, the train runs on until all of it is past the mark, its own length beyond it. With
        // cars standing closer than that it stopped behind them and waited for good (3.3.8 to 3.3.10, found 2026-12-20;
        // before, the waypoint went out without its side and the train coupled). Held like that for HeldSeconds, it
        // couples to them. Only to the car the engineer says holds it, standing right ahead of the train on the side
        // picked, in a cut without a locomotive, and not when there is a car to couple on the mark's other side. Not
        // while the route still turns back ahead: cars before a turn-back are shoved clear (ShoveClear).
        private bool TryCoupleNoRoomPast(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            if (!TryFindCarPast(wp, out Car car, out Car.LogicalEnd end, out Location at))
            {
                _noRoomSeen.Remove(wp.Id);
                return false;
            }
            if (!_noRoomSeen.TryGetValue(wp.Id, out var seen) || seen.carId != car.id)
            {
                _noRoomSeen[wp.Id] = (car.id, Time.time);
                return false;
            }
            if (Time.time - seen.since < HeldSeconds)
            {
                return false;
            }
            _noRoomSeen.Remove(wp.Id);
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} has no room to pull past the waypoint: held by {car.Ident}; coupling to it");
            couplingService.SendNearbyCoupling(wp, ordersHelper, car, end, at);
            return true;
        }

        private bool TryFindCarPast(ManagedWaypoint wp, out Car car, out Car.LogicalEnd end, out Location at)
        {
            car = null;
            end = default;
            at = default;
            int side = wp.Pose?.BodyToward ?? 0;
            if (side == 0 || !WaypointResolver.IsTrainStopped(carService, wp) || ApproachRoute.TurnsBackAhead(wp))
            {
                return false;
            }
            string status = new global::Model.AI.AutoEngineerPersistence(wp.Locomotive.KeyValueObject).PlannerStatus ?? "";
            if (!status.StartsWith(Approaching))
            {
                return false;
            }
            Graph graph = Graph.Shared;
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            Location past = Track.Search.WaypointPose.IntoBody(wp.Location, (Track.Search.BodyToward)side);
            Location from = graph.LocationByMoving(past.Flipped(), PastSearchBackMeters, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true).Flipped();
            // From the mark over the train itself to the first car beyond it.
            float reach = PastSearchBackMeters + global::Model.AI.AutoEngineerPlanner.CalculateTotalLength(train) + HeldShortMeters;
            bool overTrain = false;
            for (float d = 0f; d <= reach && car == null; d += PastSearchStepMeters)
            {
                Car found = TrainController.Shared.CheckForCarAtPoint(graph.GetPosition(graph.LocationByMoving(from, d, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true)));
                if (found == null)
                {
                    continue;
                }
                if (train.Contains(found))
                {
                    overTrain = true;
                }
                else if (overTrain)
                {
                    car = found;
                }
                else
                {
                    return false; // a car between the mark and the train
                }
            }
            if (car == null || status != Approaching + car.DisplayName)
            {
                return false;
            }
            foreach (Car c in carService.EnumerateCoupled(car))
            {
                if (c is BaseLocomotive)
                {
                    return false;
                }
            }
            end = carService.ClosestLogicalEndTo(car, wp.Location);
            if (car[end].IsCoupled)
            {
                return false;
            }
            at = global::Model.AI.Waypoints.PosedWaypoint.CouplerMark(graph.Current, car, car.LogicalToEnd(end));
            return !couplingService.TryFindNearbyCar(wp, past.Flipped(), out Car other, out _, out _, out _) || other == car;
        }

        internal bool TryCouple(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            if (wp.CurrentlyCouplingNearby || wp.WaitingWasSkipped)
            {
                return false;
            }
            if (!wp.WillSeekNearestCoupling)
            {
                return TryCloseUp(wp, ordersHelper);
            }
            if (_tried.TryGetValue(wp.Id, out float tried) && Time.time - tried < RetrySeconds)
            {
                return false;
            }
            if (_tried.Count > 200)
            {
                _tried.Clear();
            }
            _tried[wp.Id] = Time.time;
            try
            {
                // The mark is on a car (or just off its coupler): couple to it, stopping waypoint or not; on the cut's far end
                // once the train has run around the cars (TryCoupleAtMark).
                if (TryCoupleAtMark(wp, ordersHelper, out bool onCut))
                {
                    _tried.Remove(wp.Id);
                    return true;
                }
                if (onCut)
                {
                    return false;
                }
                // Held short of the mark by cars near it: the engineer keeps its distance from other cars ("Lookin' at
                // another train") and never arrives, so the search on arrival would never run. Searched from the train as on
                // arrival; only a car whose coupler is near the mark counts, and only while the engineer says that car
                // holds it (HeldShortBy). A train merely standing by the car isn't held: one just sent off (it had set the
                // car out there) hadn't moved yet and coupled to the car's near end at once, though its route led around
                // the car to the mark on the far side (user, 2026-12-11: BEW 1000 and SAL 108624 on Sl8e).
                if (WaypointResolver.IsTrainStopped(carService, wp)
                    && couplingService.TryFindNearbyCar(wp, null, out Car near, out Car.LogicalEnd nearEnd, out Location nearAt, out _)
                    && Track.Search.GraphRouteSearchExtension.TryFindDistance(Graph.Shared, wp.Location, nearAt, out float alongTrack)
                    && alongTrack <= HeldShortMeters
                    && HeldShortBy(wp, ordersHelper, near, nearAt))
                {
                    ModLocator.Loader.Log($"{wp.Locomotive.Ident} stopped short of the waypoint with {near.Ident} near the mark; coupling to it");
                    couplingService.SendNearbyCoupling(wp, ordersHelper, near, nearEnd, nearAt);
                    _tried.Remove(wp.Id);
                    return true;
                }
                if (TryCoupleNoRoomPast(wp, ordersHelper))
                {
                    _tried.Remove(wp.Id);
                    return true;
                }
                if (!ApproachRoute.TryGetLastLeg(wp, carService, out Vector3 approachFrom))
                {
                    return false;
                }
                Location ahead = ApproachRoute.OrientedAwayFrom(wp.Location, approachFrom);
                if (!couplingService.TryFindNearbyCar(wp, ahead, out Car car, out Car.LogicalEnd end, out Location location, out string failure))
                {
                    ModLocator.Loader.LogDebug($"{wp.Locomotive.Ident}: no car to couple found ahead of the waypoint yet ({failure}); searching again on arrival");
                    return false;
                }
                if (!ApproachRoute.RouteRunsOverWaypoint(wp, location))
                {
                    ModLocator.Loader.LogDebug($"{wp.Locomotive.Ident}: the best route to {car.Ident} doesn't run over the waypoint; coupling on arrival");
                    return false;
                }
                ModLocator.Loader.Log($"{wp.Locomotive.Ident} is on its last approach to the waypoint; coupling to the nearest car {car.Ident}{(wp.StopAtWaypoint ? "" : " without stopping")}");
                couplingService.SendNearbyCoupling(wp, ordersHelper, car, end, location);
                _tried.Remove(wp.Id);
                return true;
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogDebug($"{wp.Locomotive.Ident}: early search for the nearest car failed ({e.Message}); searching on arrival");
                return false;
            }
        }
    }
}
