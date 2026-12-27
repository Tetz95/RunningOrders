using Model;
using Model.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using Track;
using UI.EngineControls;
using UnityEngine;
using RunningOrders.Model;
using static Model.Car;

namespace RunningOrders.Services
{
    // Shoving clear (user, 2026-12-02): a train has to run past a switch and turn back on its way to the waypoint, and
    // standing cars just beyond keep it from clearing the switch. The engineer keeps its distance ("Lookin' at another
    // train") and waits there for good (BEW 1000 behind NKP 45335 at Stenzel O3). A crew would shove the cars along a
    // little: the train couples to the cut, shoves it about half a car length, sets it out again with its hand brakes on
    // and carries on with the order. Only that once per cut: if the train is still held by it, the waypoint stops with an
    // error, and moving the cars further is the player's to plan.
    // Only when the planner itself says a car limits it ("Approaching <car>"), the train has stood for a while, the
    // planner's route still turns back ahead (the cars stand before a turn-back, not before the mark: that is closing
    // up, CoupleNearestOnApproach), the car is just off one end of the train, and its cut has no locomotive and isn't
    // one the waypoint couples to.
    internal class ShoveClear(ICarService carService, UncouplingService uncouplingService, AutoEngineerService autoEngineerService)
    {
        internal const string ErrorType = "Shoving clear";
        private const string Approaching = "Approaching ";
        private const float RetrySeconds = 3f;
        private const float StoppedSeconds = 5f;
        // The blocking car's near coupler within this of one end of the train, in a straight line.
        private const float NearTrainMeters = 30f;
        // About half a car length, whatever the car (user: "only shove for about half a car-length").
        private const float ShoveShare = 0.5f;
        private const float MinShoveMeters = 4f;
        private const float MaxShoveMeters = 10f;
        private const float CouplingTimeoutSeconds = 120f;
        // While coupling, no end of the train this far from the car: the engineer is going round some other way.
        private const float WanderMeters = 60f;
        // The shove ends when the engineer is done with it (no active waypoint) or the train has stood this long since it
        // was sent (held again by more cars beyond).
        private const float ShoveTimeoutSeconds = 30f;
        // Held short by the same car under the same order this long before a shove starts. The planner's status can
        // still name a car from before a new order went out (a train that had just set out a car was "held" by it).
        private const float HeldSeconds = 20f;
        // Coupling, the train standing this long without having coupled: the engineer has stalled against the car.
        private const float CouplingStalledSeconds = 15f;
        // ...and no sooner than this into the coupling (releasing the brakes and loading up take a while at the start).
        private const float CouplingStallCheckAfterSeconds = 30f;
        private const int PartingTicks = 10;

        private readonly Dictionary<string, float> _tried = [];
        private readonly Dictionary<string, float> _stageSince = [];
        private readonly Dictionary<string, (string key, float since)> _holdSeen = [];
        private readonly Dictionary<string, int> _partingTicks = [];

        // True while a shove is under way (or was just started): the queue tick leaves the waypoint alone then.
        internal bool Tick(LocoWaypointState entry, AutoEngineerOrdersHelper ordersHelper)
        {
            ManagedWaypoint wp = entry.UnresolvedWaypoint;
            if (wp == null || wp.Errors.Any())
            {
                return false;
            }
            WaypointProgress p = wp.Progress;
            try
            {
                switch (p.ShoveStage)
                {
                    case ShoveStage.Coupling:
                        TickCoupling(wp, ordersHelper);
                        return true;
                    case ShoveStage.Shoving:
                        TickShoving(wp, ordersHelper);
                        return true;
                    case ShoveStage.Uncoupling:
                        TickUncoupling(entry, wp, ordersHelper);
                        return true;
                    default:
                        return TryStart(wp, ordersHelper);
                }
            }
            catch (WaypointProcessingException e)
            {
                Clear(wp);
                // Stop the train where it is: the order is the shove's own (or the waypoint the train can't reach),
                // and Resume sends the waypoint again.
                autoEngineerService.CancelActiveOrders(wp.Locomotive);
                RestoreSpeed(wp, ordersHelper);
                ModLocator.ServiceProvider.GetService<WaypointResolver>().HandleProcessingError(ErrorType, e, wp);
                return true;
            }
        }

        // The order sent again (a reload, a resume): the shove's own order for the stage it was in.
        internal void Resend(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            WaypointProgress p = wp.Progress;
            if (!TrainController.Shared.TryGetCarForId(p.ShovingCarId, out Car car))
            {
                ModLocator.Loader.Log($"{wp.Locomotive.Ident}: the car it was shoving clear is gone; carrying on");
                Clear(wp);
                return;
            }
            _stageSince[wp.Id] = Time.time;
            if (p.ShoveStage == ShoveStage.Coupling)
            {
                ModLocator.Loader.Log($"Sending next waypoint for {wp.Locomotive.Ident} to couple to {car.Ident} and shove it clear");
                autoEngineerService.SendToCoupleDirect(ordersHelper, car, (LogicalEnd)p.ShovingEnd);
            }
            else if (p.ShoveStage == ShoveStage.Shoving && !string.IsNullOrEmpty(p.ShoveMark))
            {
                ModLocator.Loader.Log($"Sending next waypoint for {wp.Locomotive.Ident} to shove {car.Ident} clear");
                autoEngineerService.SendToWaypoint(ordersHelper, Graph.Shared.ResolveLocationString(p.ShoveMark));
            }
        }

        private bool TryStart(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            if (wp.CurrentlyRefueling || wp.CurrentlyWaiting || wp.CurrentlyCouplingNearby
                || !string.IsNullOrEmpty(wp.Progress.ClosingUpToCarId) || !autoEngineerService.HasActiveWaypoint(ordersHelper))
            {
                return false;
            }
            if (_tried.TryGetValue(wp.Id, out float tried) && Time.time - tried < RetrySeconds)
            {
                return false;
            }
            if (_tried.Count > 200)
            {
                _tried.Clear();
                _holdSeen.Clear();
            }
            _tried[wp.Id] = Time.time;
            if (!FindHold(wp, out Car car, out LogicalEnd end))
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
            if (Time.time - seen.since < HeldSeconds)
            {
                return false;
            }
            _holdSeen.Remove(wp.Id);
            // Shoved once already and held by it again (for HeldSeconds): further moves are the player's.
            if (wp.Progress.ShovedCarIds.Contains(car.id))
            {
                throw new WaypointProcessingException($"{wp.Locomotive.Ident} shoved {car.Ident} half a car length but is still held short of where it has to turn back. Move {car.Ident} further (or change the order) and resume.", wp);
            }

            WaypointProgress p = wp.Progress;
            p.ShovingCarId = car.id;
            p.ShovingEnd = (int)end;
            p.ShoveMark = null;
            p.ShoveStage = ShoveStage.Coupling;
            p.SpeedBeforeShove = ordersHelper.Orders.MaxSpeedMph;
            _stageSince[wp.Id] = Time.time;
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} is held short of where it turns back by {car.Ident}; coupling to it to shove it clear");
            wp.StatusLabel = $"Shoving {car.Ident} clear";
            autoEngineerService.SendToCoupleDirect(ordersHelper, car, end);
            WaypointQueueController.Shared.UpdateWaypoint(wp);
            return true;
        }

        // The train stopped, the planner holding it short of a car standing just off one end of it, with a turn-back ahead,
        // and the car's cut without a locomotive and not the waypoint's own coupling.
        private bool FindHold(ManagedWaypoint wp, out Car car, out LogicalEnd end)
        {
            car = null;
            end = LogicalEnd.A;
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            if (train.Count == 0 || !train[0].IsStopped(StoppedSeconds) || !train[train.Count - 1].IsStopped(StoppedSeconds))
            {
                return false;
            }
            string status = autoEngineerService.GetPlannerStatus(wp.Locomotive as BaseLocomotive) ?? "";
            if (!status.StartsWith(Approaching) || !ApproachRoute.TurnsBackAhead(wp))
            {
                return false;
            }
            if (!TryFindBlockingCar(train, status.Substring(Approaching.Length), out car, out end))
            {
                return false;
            }
            List<Car> cut = carService.EnumerateCoupled(car);
            return !cut.Any(c => c is BaseLocomotive) && !cut.Any(c => c.id == wp.CoupleToCarId || c.id == wp.Progress.CouplingCarId);
        }

        // The car the planner names, standing just off one end of the train, and its end toward the train.
        private bool TryFindBlockingCar(List<Car> train, string name, out Car found, out LogicalEnd foundEnd)
        {
            found = null;
            foundEnd = LogicalEnd.A;
            Vector3[] ends = TrainEnds(train);
            HashSet<string> inTrain = [.. train.Select(c => c.id)];
            float best = NearTrainMeters;
            foreach (Car candidate in TrainController.Shared.Cars)
            {
                if (candidate.DisplayName != name || inTrain.Contains(candidate.id))
                {
                    continue;
                }
                foreach (LogicalEnd candidateEnd in new[] { LogicalEnd.A, LogicalEnd.B })
                {
                    if (candidate.CoupledTo(candidateEnd) != null)
                    {
                        continue;
                    }
                    Vector3 coupler = Graph.Shared.GetPosition(candidate.LocationFor(candidateEnd));
                    foreach (Vector3 trainEnd in ends)
                    {
                        float distance = Vector3.Distance(coupler, trainEnd);
                        if (distance < best)
                        {
                            best = distance;
                            found = candidate;
                            foundEnd = candidateEnd;
                        }
                    }
                }
            }
            return found != null;
        }

        private static Vector3[] TrainEnds(List<Car> train)
        {
            Car first = train[0];
            Car last = train[train.Count - 1];
            return
            [
                Graph.Shared.GetPosition(first.LocationFor(LogicalEnd.A)), Graph.Shared.GetPosition(first.LocationFor(LogicalEnd.B)),
                Graph.Shared.GetPosition(last.LocationFor(LogicalEnd.A)), Graph.Shared.GetPosition(last.LocationFor(LogicalEnd.B)),
            ];
        }

        private void TickCoupling(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            WaypointProgress p = wp.Progress;
            if (!TrainController.Shared.TryGetCarForId(p.ShovingCarId, out Car car))
            {
                Clear(wp);
                WaypointQueueController.Shared.UpdateWaypoint(wp);
                return;
            }
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            if (!train.Contains(car))
            {
                if (_stageSince.TryGetValue(wp.Id, out float since) && Time.time - since > CouplingTimeoutSeconds)
                {
                    throw new WaypointProcessingException($"{wp.Locomotive.Ident} couldn't couple to {car.Ident} to shove it clear of where it has to turn back. Move {car.Ident} (or change the order) and resume.", wp);
                }
                if (_stageSince.TryGetValue(wp.Id, out float started) && Time.time - started > CouplingStallCheckAfterSeconds
                    && train[0].IsStopped(CouplingStalledSeconds) && train[train.Count - 1].IsStopped(CouplingStalledSeconds))
                {
                    throw new WaypointProcessingException($"{wp.Locomotive.Ident} stalled against {car.Ident} without coupling to it, so it couldn't shove it clear of where it has to turn back. Move {car.Ident} (or change the order) and resume.", wp);
                }
                Vector3 coupler = Graph.Shared.GetPosition(car.LocationFor((LogicalEnd)p.ShovingEnd));
                if (TrainEnds(train).All(e => Vector3.Distance(e, coupler) > WanderMeters))
                {
                    throw new WaypointProcessingException($"{wp.Locomotive.Ident} can't reach {car.Ident} directly to shove it clear of where it has to turn back. Move {car.Ident} (or change the order) and resume.", wp);
                }
                if (!_stageSince.ContainsKey(wp.Id))
                {
                    _stageSince[wp.Id] = Time.time;
                }
                return;
            }

            // Coupled: the cut's far end, and the mark about half a car length beyond it.
            LogicalEnd end = (LogicalEnd)p.ShovingEnd;
            Car partner = car.CoupledTo(end);
            int at = train.IndexOf(car);
            int partnerAt = partner == null ? -1 : train.IndexOf(partner);
            Car far = partnerAt >= 0 && partnerAt < at ? train[train.Count - 1] : train[0];
            LogicalEnd farEnd = far.CoupledTo(LogicalEnd.A) == null ? LogicalEnd.A : LogicalEnd.B;
            Location away = ApproachRoute.OrientedAwayFrom(far.LocationFor(farEnd), Graph.Shared.GetPosition(car.LocationFor(end)));
            float shove = Mathf.Clamp(car.carLength * ShoveShare, MinShoveMeters, MaxShoveMeters);
            Location mark = Graph.Shared.LocationByMoving(away, shove, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true);

            List<Car> cut = Cut(car, end);
            foreach (Car c in cut)
            {
                c.SetHandbrake(false);
            }
            p.ShoveMark = Graph.LocationToString(mark);
            p.ShoveStage = ShoveStage.Shoving;
            _stageSince[wp.Id] = Time.time;
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} coupled to {car.Ident}; shoving {cut.Count} car(s) {shove:0.0} m along");
            autoEngineerService.SendToWaypoint(ordersHelper, mark);
            WaypointQueueController.Shared.UpdateWaypoint(wp);
        }

        private void TickShoving(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            List<Car> train = carService.EnumerateCoupled(wp.Locomotive);
            // (Empty for a moment while the game rebuilds the train.)
            bool stopped = train.Count > 0 && train[0].IsStopped(3f) && train[train.Count - 1].IsStopped(3f);
            if (!_stageSince.TryGetValue(wp.Id, out float since))
            {
                _stageSince[wp.Id] = since = Time.time;
            }
            bool done = !autoEngineerService.HasActiveWaypoint(ordersHelper) || Time.time - since > ShoveTimeoutSeconds;
            if (!stopped || !done || Time.time - since < 3f)
            {
                return;
            }
            wp.Progress.ShoveStage = ShoveStage.Uncoupling;
            _partingTicks[wp.Id] = 0;
            WaypointQueueController.Shared.UpdateWaypoint(wp);
        }

        private void TickUncoupling(LocoWaypointState entry, ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            WaypointProgress p = wp.Progress;
            if (!TrainController.Shared.TryGetCarForId(p.ShovingCarId, out Car car))
            {
                Clear(wp);
                WaypointQueueController.Shared.UpdateWaypoint(wp);
                return;
            }
            LogicalEnd end = (LogicalEnd)p.ShovingEnd;
            bool inTrain = carService.EnumerateCoupled(wp.Locomotive).Contains(car);
            if (inTrain)
            {
                _partingTicks.TryGetValue(wp.Id, out int ticks);
                if (ticks == 0)
                {
                    uncouplingService.UncoupleAt(car, end);
                }
                else if (ticks > PartingTicks)
                {
                    Clear(wp);
                    throw new WaypointProcessingException($"{wp.Locomotive.Ident} shoved {car.Ident} but couldn't part from it again; uncouple it by hand and resume.", wp);
                }
                _partingTicks[wp.Id] = ticks + 1;
                return;
            }

            carService.SetHandbrakesOnCut(Cut(car, end));
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} shoved {car.Ident} clear and parted from it; carrying on to the waypoint");
            p.ShovedCarIds.Add(car.id);
            RestoreSpeed(wp, ordersHelper);
            Clear(wp);
            // Saved first: SendToFirstWaypoint reads the queue's own copy, which otherwise still says Uncoupling.
            WaypointQueueController.Shared.UpdateWaypoint(wp);
            WaypointQueueController.Shared.SendToFirstWaypoint(entry);
        }

        // The cut from the car outward (away from the train), the order the hand brakes go on in.
        private List<Car> Cut(Car car, LogicalEnd towardTrain)
        {
            var cut = new List<Car> { car };
            HashSet<string> seen = [car.id];
            Car current = car;
            LogicalEnd outward = towardTrain == LogicalEnd.A ? LogicalEnd.B : LogicalEnd.A;
            while (current.CoupledTo(outward) is Car next && seen.Add(next.id) && !(next is BaseLocomotive))
            {
                cut.Add(next);
                // The next car's far end: the end not coupled to the one we came from.
                outward = next.CoupledTo(LogicalEnd.A) == current ? LogicalEnd.B : LogicalEnd.A;
                current = next;
            }
            return cut;
        }

        // The game's engineer sets its max speed to 0 when it stalls (pushing against cars that won't move) and keeps it
        // there, so the waypoint sent next would never move: the speed from before the shove goes back.
        private static void RestoreSpeed(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            int mph = wp.Progress.SpeedBeforeShove;
            wp.Progress.SpeedBeforeShove = 0;
            if (mph <= 0 || ordersHelper.Orders.MaxSpeedMph > 0)
            {
                return;
            }
            ordersHelper.SetOrdersValue(null, null, maxSpeedMph: mph, null, null);
            ModLocator.Loader.Log($"{wp.Locomotive.Ident}: the engineer's max speed was 0 after a stall; set back to {mph} mph");
        }

        private void Clear(ManagedWaypoint wp)
        {
            WaypointProgress p = wp.Progress;
            p.ShoveStage = ShoveStage.None;
            p.ShovingCarId = null;
            p.ShoveMark = null;
            _stageSince.Remove(wp.Id);
            _partingTicks.Remove(wp.Id);
        }
    }
}
