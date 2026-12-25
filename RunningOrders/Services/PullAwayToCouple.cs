using Model;
using System.Collections.Generic;
using System.Linq;
using Track;
using UI.EngineControls;
using UnityEngine;
using RunningOrders.Model;
using static Model.Car;

namespace RunningOrders.Services
{
    // Pulling away to couple (Voidheartd on Nexus, 2026-12-04): a train already up against the car it is to couple to
    // (a car just uncoupled from it, say) only pushes against it. The game couples two cars only when they meet at more
    // than about half a mile an hour (PGSIntegrationSet.HandleCouplingEvents), and from a standing start against the car
    // the engineer can't get there; nearer than about a metre it counts the train as arrived and doesn't move at all, the
    // waypoint left "Running to waypoint" for good. A crew would ease off a few feet and couple again: the train is sent a few metres
    // away from the car first, and the coupling order goes out once it has stopped there. Once per car and waypoint: if
    // the train is still against the car after that (nowhere to pull away to), the coupling order goes out as before.
    internal class PullAwayToCouple(ICarService carService, AutoEngineerService autoEngineerService)
    {
        // The train's end within this of the car's coupler, in a straight line, counts as up against it. The engineer
        // counts a waypoint within about a metre of the train as reached, so a train that close doesn't even move.
        private const float TouchingMeters = 2f;
        private const float PullAwayMeters = 4f;
        // A pull-away shorter than this (the far end against the end of track or other cars) isn't tried.
        private const float MinPullAwayMeters = 1.5f;
        // The pull-away ends when the engineer is done with it (no active waypoint) or this long after it was sent.
        private const float TimeoutSeconds = 40f;
        private const float StoppedSeconds = 2f;

        // Stopped against the car this long under a coupling order, without having coupled: it isn't going to.
        private const float StuckSeconds = 5f;

        private readonly Dictionary<string, float> _since = [];

        // Waypoint id -> since when the train has stood against the car it is to couple to.
        private readonly Dictionary<string, float> _stuckSince = [];

        // Instead of sending the order: true when the train is up against the car and was sent to pull away first. Once it
        // has, Tick sends the coupling order to coupleMark (a coupling the run found: nearest car, car by name), or with no
        // coupleMark sends the waypoint again (a waypoint on the car, posed or not).
        internal bool TryStart(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, Car car, LogicalEnd end, Location? coupleMark)
        {
            WaypointProgress p = wp.Progress;
            if (car == null || p.PulledAwayFromCarIds.Contains(car.id))
            {
                return false;
            }
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            if (train.Count == 0 || train.Contains(car))
            {
                return false;
            }
            Vector3 coupler = Graph.Shared.GetPosition(car.LocationFor(end));
            if (!TryTrainEnds(train, coupler, out Location near, out Location far) || Vector3.Distance(Graph.Shared.GetPosition(near), coupler) > TouchingMeters)
            {
                return false;
            }
            Location away = ApproachRoute.OrientedAwayFrom(far, coupler);
            Location mark = Graph.Shared.LocationByMoving(away, PullAwayMeters, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true);
            float room = Vector3.Distance(Graph.Shared.GetPosition(mark), Graph.Shared.GetPosition(far));
            p.PulledAwayFromCarIds.Add(car.id);
            if (room < MinPullAwayMeters)
            {
                ModLocator.Loader.Log($"{wp.Locomotive.Ident} is up against {car.Ident} with no room to pull away ({room:0.0} m); coupling from where it stands");
                return false;
            }

            p.PullAwayMark = Graph.LocationToString(mark);
            p.PullAwayCarId = car.id;
            p.PullAwayEnd = (int)end;
            p.PullAwayCoupleMark = coupleMark.HasValue ? Graph.LocationToString(coupleMark.Value) : null;
            _since[wp.Id] = Time.time;
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} is up against {car.Ident}; pulling away {room:0.0} m to couple to it");
            wp.StatusLabel = $"Easing off {car.Ident} to couple";
            autoEngineerService.SendToWaypoint(ordersHelper, mark);
            return true;
        }

        // True while a pull-away is under way: the queue tick leaves the waypoint alone then. Once the train has stopped
        // clear of the car, the coupling order goes out.
        internal bool Tick(LocoWaypointState entry, AutoEngineerOrdersHelper ordersHelper)
        {
            ManagedWaypoint wp = entry.UnresolvedWaypoint;
            if (wp == null || wp.Errors.Any())
            {
                return false;
            }
            if (string.IsNullOrEmpty(wp.Progress.PullAwayMark))
            {
                return TryFreeStuck(wp, ordersHelper);
            }
            WaypointProgress p = wp.Progress;
            if (!TrainController.Shared.TryGetCarForId(p.PullAwayCarId, out Car car))
            {
                ModLocator.Loader.Log($"{wp.Locomotive.Ident}: the car it was easing off to couple to is gone; sending the waypoint again");
                Clear(wp);
                WaypointQueueController.Shared.UpdateWaypoint(wp);
                WaypointQueueController.Shared.SendToFirstWaypoint(entry);
                return true;
            }
            if (!_since.TryGetValue(wp.Id, out float since))
            {
                _since[wp.Id] = since = Time.time;
            }
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            bool stopped = train.Count > 0 && train[0].IsStopped(StoppedSeconds) && train[train.Count - 1].IsStopped(StoppedSeconds);
            bool done = !autoEngineerService.HasActiveWaypoint(ordersHelper) || Time.time - since > TimeoutSeconds;
            if (!stopped || !done || Time.time - since < StoppedSeconds)
            {
                return true;
            }

            LogicalEnd end = (LogicalEnd)p.PullAwayEnd;
            string coupleMarkText = p.PullAwayCoupleMark;
            Clear(wp);
            if (string.IsNullOrEmpty(coupleMarkText))
            {
                ModLocator.Loader.Log($"{wp.Locomotive.Ident} eased off {car.Ident}; sending the waypoint again");
                // Saved first: SendToFirstWaypoint reads the queue's own copy, which otherwise still says pulling away.
                WaypointQueueController.Shared.UpdateWaypoint(wp);
                WaypointQueueController.Shared.SendToFirstWaypoint(entry);
                return true;
            }
            Location coupleMark = Graph.Shared.ResolveLocationString(coupleMarkText);
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} eased off {car.Ident}; sending it to couple");
            wp.StatusLabel = $"Moving to couple {car.Ident}";
            autoEngineerService.SendToCouple(ordersHelper, coupleMark, car, end, wp.Pose);
            // The order marks the coupler where the car stands; keep the waypoint on it, or the "first waypoint adjusted"
            // check (ModStateManager) would see another mark and send the waypoint again.
            string sent = ordersHelper.Orders.Waypoint?.LocationString;
            if (sent != null && !AutoEngineerService.SameMark(sent, wp.LocationString))
            {
                wp.OverwriteLocation(Graph.Shared.ResolveLocationString(sent));
            }
            WaypointQueueController.Shared.UpdateWaypoint(wp);
            return true;
        }

        // The train ran up to the car and touched it too slowly to couple (user, 2026-12-24: BEW 1000 at SAL 22362): the
        // engineer counts it as there and does nothing more, so the waypoint never finished. It eases off and couples
        // again, once per car as from the start.
        private bool TryFreeStuck(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            global::Model.AI.Orders orders = ordersHelper.Orders;
            string carId = orders.Waypoint?.CoupleToCarId;
            if (string.IsNullOrEmpty(carId) || carId != wp.CoupleToCarId || orders.MaxSpeedMph == 0
                || wp.Progress.PulledAwayFromCarIds.Contains(carId)
                || !wp.Locomotive.IsStopped(StoppedSeconds)
                || !TrainController.Shared.TryGetCarForId(carId, out Car car))
            {
                _stuckSince.Remove(wp.Id);
                return false;
            }
            LogicalEnd end = orders.Waypoint?.CoupleToCarEnd is End carEnd
                ? car.EndToLogical(carEnd)
                : carService.ClosestLogicalEndTo(car, wp.Locomotive.OpsLocation);
            if (car[end].IsCoupled || !IsUpAgainst(wp, car, end))
            {
                _stuckSince.Remove(wp.Id);
                return false;
            }
            if (!_stuckSince.TryGetValue(wp.Id, out float since))
            {
                _stuckSince[wp.Id] = Time.time;
                return false;
            }
            if (Time.time - since < StuckSeconds)
            {
                return false;
            }
            _stuckSince.Remove(wp.Id);
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} stopped against {car.Ident} without coupling");
            if (!TryStart(wp, ordersHelper, car, end, wp.Location))
            {
                return false;
            }
            WaypointQueueController.Shared.UpdateWaypoint(wp);
            return true;
        }

        private bool IsUpAgainst(ManagedWaypoint wp, Car car, LogicalEnd end)
        {
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            if (train.Count == 0 || train.Contains(car))
            {
                return false;
            }
            Vector3 coupler = Graph.Shared.GetPosition(car.LocationFor(end));
            return TryTrainEnds(train, coupler, out Location near, out _)
                && Vector3.Distance(Graph.Shared.GetPosition(near), coupler) <= TouchingMeters;
        }

        // The order sent again (a reload, a resume) while pulling away: the pull-away's own order.
        internal bool Resend(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            if (string.IsNullOrEmpty(wp.Progress.PullAwayMark))
            {
                return false;
            }
            _since[wp.Id] = Time.time;
            ModLocator.Loader.Log($"Sending next waypoint for {wp.Locomotive.Ident} to ease off the car it couples to");
            autoEngineerService.SendToWaypoint(ordersHelper, Graph.Shared.ResolveLocationString(wp.Progress.PullAwayMark));
            return true;
        }

        // The train's end nearest the coupler and its other end, each as the location of that end's coupler.
        private static bool TryTrainEnds(List<Car> train, Vector3 coupler, out Location near, out Location far)
        {
            Car first = train[0];
            Car last = train[train.Count - 1];
            Location a = first.LocationFor(FreeEnd(first, train.Count > 1 ? train[1] : null));
            Location b = last.LocationFor(FreeEnd(last, train.Count > 1 ? train[train.Count - 2] : null, train.Count == 1));
            bool aNearer = Vector3.Distance(Graph.Shared.GetPosition(a), coupler) <= Vector3.Distance(Graph.Shared.GetPosition(b), coupler);
            near = aNearer ? a : b;
            far = aNearer ? b : a;
            return near.IsValid && far.IsValid;
        }

        // The end of a car at an end of the train that isn't coupled to its neighbour in the train (a lone car: end A,
        // or with other, end B).
        private static LogicalEnd FreeEnd(Car car, Car neighbour, bool other = false)
        {
            if (neighbour == null)
            {
                return other ? LogicalEnd.B : LogicalEnd.A;
            }
            return car.CoupledTo(LogicalEnd.A) == neighbour ? LogicalEnd.B : LogicalEnd.A;
        }

        private void Clear(ManagedWaypoint wp)
        {
            WaypointProgress p = wp.Progress;
            p.PullAwayMark = null;
            p.PullAwayCarId = null;
            p.PullAwayCoupleMark = null;
            _since.Remove(wp.Id);
        }
    }
}
