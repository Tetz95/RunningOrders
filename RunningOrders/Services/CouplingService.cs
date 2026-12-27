using Model;
using System;
using System.Collections.Generic;
using System.Linq;
using Track;
using Track.Search;
using UI.EngineControls;
using RunningOrders.Model;
using RunningOrders.Wrappers;
using static Model.Car;

namespace RunningOrders.Services
{
    internal class CouplingService(ICarService carService, AutoEngineerService autoEngineerService, TrainControllerWrapper trainControllerWrapper)
    {
        private static readonly float AverageCarLengthMeters = 12.2f;

        // Registered after this service (Loader), so looked up when first needed.
        private static PullAwayToCouple PullAway => ModLocator.ServiceProvider.GetService<PullAwayToCouple>();

        public bool FindNearbyCoupling(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper)
        {
            if (!TryFindNearbyCar(wp, null, out Car car, out LogicalEnd end, out Location location, out string failure))
            {
                throw new CouplingException(failure, wp);
            }
            SendNearbyCoupling(wp, ordersHelper, car, end, location);
            return true;
        }

        // The car a couple-to-nearest waypoint couples to, searched as on arrival. Straight line: along the track ahead of
        // the train's end nearest the waypoint, or, with searchAhead (the mark facing away from the train still on its way
        // in), ahead of the mark. Radius: the nearest free coupler around the mark. Gives the car, its end to couple and
        // the order's location; false with the reason when there is none.
        public bool TryFindNearbyCar(ManagedWaypoint wp, Location? searchAhead, out Car car, out LogicalEnd end, out Location location, out string failure)
        {
            return wp.OnlySeekNearbyOnTrackAhead
                ? TryFindNearbyCarInStraightLine(wp, searchAhead, out car, out end, out location, out failure)
                : TryFindNearbyCarInRadius(wp, out car, out end, out location, out failure);
        }

        private bool TryFindNearbyCarInStraightLine(ManagedWaypoint wp, Location? searchAhead, out Car car, out LogicalEnd end, out Location location, out string failure)
        {
            ModLocator.Loader.LogDebug($"Starting search for nearby coupling in straight line{(searchAhead.HasValue ? " ahead of the waypoint" : "")}");
            car = null;
            end = default;
            location = default;
            failure = null;

            Location searchFrom;
            Location nearTo;
            if (searchAhead.HasValue)
            {
                searchFrom = searchAhead.Value;
                nearTo = searchAhead.Value;
            }
            else
            {
                (Location closestTrainEndLocation, Location furthestTrainEndLocation) = carService.GetTrainEndLocations(wp.Locomotive, wp.Location, out _, out _, out _, out _, out _);
                // Facing out of the train at its end nearest the waypoint: the search runs ahead of the train.
                searchFrom = Graph.Shared.LocationFacingAwayFrom(closestTrainEndLocation, furthestTrainEndLocation);
                nearTo = closestTrainEndLocation;
            }

            float checkDistanceInterval = AverageCarLengthMeters / 2;
            float totalDistanceChecked = 0;
            float searchRadius = ModLocator.Settings.NearbyCouplingSearchDistanceInCarLengths * AverageCarLengthMeters;
            List<Car> consist = carService.EnumerateCoupled(wp.Locomotive);

            Car targetCar = null;
            while (totalDistanceChecked < searchRadius)
            {
                totalDistanceChecked += checkDistanceInterval;
                try
                {
                    ModLocator.Loader.LogDebug($"Checking for coupling ahead by moving {totalDistanceChecked}");
                    Location checkLocation = Graph.Shared.LocationByMoving(searchFrom, totalDistanceChecked, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true);
                    targetCar = trainControllerWrapper.CheckForCarAtLocation(checkLocation);
                    if (targetCar != null && !consist.Contains(targetCar))
                    {
                        break;
                    }
                    targetCar = null;
                }
                catch (Exception)
                {
                    break;
                }
            }

            if (targetCar == null)
            {
                failure = $"Found no nearby cars to couple for {wp.Locomotive.Ident} within straight line track search distance of {ModLocator.Settings.NearbyCouplingSearchDistanceInCarLengths} car lengths.";
                return false;
            }

            LogicalEnd nearestEnd = carService.ClosestLogicalEndTo(targetCar, nearTo);
            if (targetCar[nearestEnd].IsCoupled)
            {
                failure = $"Closest end of {targetCar.Ident} is not available for {wp.Locomotive.Ident} to couple.";
                return false;
            }
            car = targetCar;
            end = nearestEnd;
            location = GetCouplerLocation(targetCar, nearestEnd);
            return true;
        }

        // A couple-to-nearest waypoint whose mark is on a car, or within MarkLeewayMeters of one: that car's cut is the
        // one meant. The player marked a coupler, and the cars have since been shoved (coupling another car to their far
        // end pushes them along) or set out a little off the mark. Sent to the mark, the train would stop short of the
        // cars ("Lookin' at another train") and never arrive. Gives the free coupler of that cut nearest the mark (car, end,
        // location), and the one the train reaches first (first*): nearest along the track from the locomotive (the far one
        // is behind the cars). They differ when the player marked the cut's far end: the train has to run around the cars
        // first (user, 2026-12-14: BEW 1000 at NYC 257887 on Stky06642; the train coupled to the near end, 38 m from the mark).
        private const float MarkLeewayMeters = 0.5f;

        public bool TryFindCarAtMark(ManagedWaypoint wp, out Car car, out LogicalEnd end, out Location location,
            out Car firstCar, out LogicalEnd firstEnd, out Location firstLocation)
        {
            car = null;
            end = default;
            location = default;
            firstCar = null;
            firstEnd = default;
            firstLocation = default;
            Location mark = wp.Location;
            List<Car> consist = carService.EnumerateCoupled(wp.Locomotive);
            Car found = null;
            foreach (float offset in new[] { 0f, MarkLeewayMeters, -MarkLeewayMeters })
            {
                try
                {
                    Location at = offset == 0f ? mark : Graph.Shared.LocationByMoving(mark, offset, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true);
                    found = trainControllerWrapper.CheckForCarAtLocation(at);
                }
                catch (Exception)
                {
                    found = null;
                }
                if (found != null && !consist.Contains(found))
                {
                    break;
                }
                found = null;
            }
            if (found == null)
            {
                return false;
            }
            // The cut's free coupler the train reaches first: nearest along the track from the locomotive (the far one is
            // behind the cars); the one nearest the mark when no route is found. The coupler meant: the one nearest the mark.
            UnityEngine.Vector3 markPosition = Graph.Shared.GetPosition(mark);
            Location from = wp.Locomotive.OpsLocation;
            float best = float.MaxValue;
            float nearestMark = float.MaxValue;
            bool byRoute = false;
            foreach (Car c in carService.EnumerateCoupled(found))
            {
                foreach (LogicalEnd e in new[] { LogicalEnd.A, LogicalEnd.B })
                {
                    if (c[e].IsCoupled)
                    {
                        continue;
                    }
                    Location coupler = c.LocationFor(e);
                    float toMark = UnityEngine.Vector3.Distance(Graph.Shared.GetPosition(coupler), markPosition);
                    if (toMark < nearestMark)
                    {
                        nearestMark = toMark;
                        car = c;
                        end = e;
                    }
                    bool routed = GraphRouteSearchExtension.TryFindDistance(Graph.Shared, from, coupler, out float d);
                    if (!routed)
                    {
                        d = toMark;
                    }
                    if ((routed && !byRoute) || (routed == byRoute && d < best))
                    {
                        best = d;
                        byRoute = routed;
                        firstCar = c;
                        firstEnd = e;
                    }
                }
            }
            if (car == null || firstCar == null)
            {
                return false;
            }
            location = GetCouplerLocation(car, end);
            firstLocation = car == firstCar && end == firstEnd ? location : GetCouplerLocation(firstCar, firstEnd);
            return location.IsValid && firstLocation.IsValid;
        }

        private bool TryFindNearbyCarInRadius(ManagedWaypoint wp, out Car car, out LogicalEnd end, out Location location, out string failure)
        {
            ModLocator.Loader.LogDebug($"Starting search for nearby coupling in radius");
            car = null;
            end = default;
            location = default;
            failure = null;
            float searchRadius = ModLocator.Settings.NearbyCouplingSearchDistanceInCarLengths * AverageCarLengthMeters;
            List<string> alreadyCoupledIds = [.. carService.EnumerateCoupled(wp.Locomotive).Select(c => c.id)];
            List<string> nearbyCarIds = [.. trainControllerWrapper
                .GetNearbyCarIds(wp.Location, searchRadius)
                .Where(cid => !alreadyCoupledIds.Contains(cid))];

            Car bestMatchCar = null;
            Location bestMatchLocation = default;
            LogicalEnd bestMatchEnd = default;
            float bestMatchDistance = 100000;

            foreach (var carId in nearbyCarIds)
            {
                if (trainControllerWrapper.TryGetCarForId(carId, out Car candidate))
                {
                    if (candidate.EndGearA.IsCoupled && candidate.EndGearB.IsCoupled)
                    {
                        continue;
                    }

                    LogicalEnd nearestEnd = carService.ClosestLogicalEndTo(candidate, wp.Location);
                    if (!GraphRouteSearchExtension.TryFindDistance(Graph.Shared, wp.Location, candidate.LocationFor(nearestEnd), out float totalDistance))
                    {
                        // No way there (a car on a track that isn't connected): the distance comes back as 0, which made it the nearest.
                        ModLocator.Loader.LogDebug($"No route from the waypoint to {candidate.Ident}; not a car to couple to");
                        continue;
                    }
                    if (totalDistance < bestMatchDistance)
                    {
                        bestMatchCar = candidate;
                        bestMatchEnd = nearestEnd;
                        bestMatchLocation = candidate.LocationFor(nearestEnd);
                        bestMatchDistance = totalDistance;
                    }
                }
            }
            if (bestMatchCar == null)
            {
                failure = $"Found no nearby cars to couple for {wp.Locomotive.Ident} within search radius of {ModLocator.Settings.NearbyCouplingSearchDistanceInCarLengths} car lengths.";
                return false;
            }

            Location orientedTargetLocation = Graph.Shared.LocationOrientedToward(bestMatchLocation, wp.Location);
            car = bestMatchCar;
            end = bestMatchEnd;
            location = Graph.Shared.LocationByMoving(orientedTargetLocation, 0.5f, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true);
            return true;
        }

        // Turns the waypoint into a coupling to the car found and sends the coupling order. The order goes out before the
        // waypoint is stored: sent while the train still runs to the waypoint, the stored change would otherwise count as
        // the player moving the first waypoint (ModStateManager) and the waypoint was sent once more.
        public void SendNearbyCoupling(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, Car car, LogicalEnd end, Location location)
        {
            wp.StatusLabel = $"Moving to couple {car.Ident}";
            wp.CouplingSearchFinished(car);
            wp.CurrentlyCouplingNearby = true;
            wp.OverwriteLocation(location);
            ModLocator.Loader.Log($"Sending nearby coupling waypoint for {wp.Locomotive.Ident} to {location} with coupling to {car.Ident}");
            // Up against the car already: ease off it first, or the engineer only pushes against it.
            if (!PullAway.TryStart(wp, ordersHelper, car, end, location))
            {
                autoEngineerService.SendToCouple(ordersHelper, location, car, end, wp.Pose);
            }
            WaypointQueueController.Shared.UpdateWaypoint(wp);
        }

        // Closing up (CoupleNearestOnApproach.TryCloseUp): the train couples to the nearest of the cars holding it short of
        // the mark; CloseUpStep parts it from them again before the waypoint's orders run. The order goes out before the
        // waypoint is stored, as for the nearest-car coupling.
        public void SendCloseUp(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, Car car, LogicalEnd end, Location location)
        {
            wp.StatusLabel = $"Closing up to {car.Ident}";
            wp.Progress.ClosingUpToCarId = car.id;
            wp.Progress.ClosingUpEnd = (int)end;
            wp.Progress.ClosingUpUncoupled = false;
            autoEngineerService.SendToCouple(ordersHelper, location, car, end);
            // Keep the waypoint on the coupler the order marks, or the "first waypoint adjusted" check (ModStateManager)
            // would see another mark and send it again.
            string sent = ordersHelper.Orders.Waypoint?.LocationString;
            wp.OverwriteLocation(sent != null ? Graph.Shared.ResolveLocationString(sent) : location);
            WaypointQueueController.Shared.UpdateWaypoint(wp);
        }

        public bool FindSpecificCouplingTarget(ManagedWaypoint waypoint, AutoEngineerOrdersHelper ordersHelper)
        {
            Car targetCar = waypoint.CouplingSearchResultCar;
            if (targetCar == null)
            {
                throw new CouplingException($"Cannot find valid car matching \"{waypoint.CouplingSearchText}\" for {waypoint.Locomotive.Ident} to couple", waypoint);
            }

            LogicalEnd nearestEnd = carService.ClosestLogicalEndTo(targetCar, waypoint.Locomotive.OpsLocation);

            Location bestLocation;
            LogicalEnd coupleEnd = nearestEnd;

            if (!targetCar[nearestEnd].IsCoupled)
            {
                ModLocator.Loader.Log($"Closest end of {targetCar.Ident} is available to couple");
                bestLocation = GetCouplerLocation(targetCar, nearestEnd);
            }
            else if (!targetCar[carService.GetOppositeEnd(nearestEnd)].IsCoupled)
            {
                ModLocator.Loader.Log($"Furthest end of {targetCar.Ident} is available to couple");
                coupleEnd = carService.GetOppositeEnd(nearestEnd);
                bestLocation = GetCouplerLocation(targetCar, coupleEnd);
            }
            else
            {
                ModLocator.Loader.LogError($"Both ends of {targetCar.Ident} are unavailable to couple");
                throw new CouplingException($"Both ends of {targetCar.Ident} are unavailable for {waypoint.Locomotive.Ident} to couple", waypoint);
            }

            if (bestLocation.IsValid)
            {
                waypoint.StatusLabel = $"Moving to couple {targetCar.Ident}";
                waypoint.CouplingSearchFinished(targetCar);
                waypoint.CurrentlyCouplingSpecificCar = true;
                waypoint.OverwriteLocation(bestLocation);
                WaypointQueueController.Shared.UpdateWaypoint(waypoint);
                ModLocator.Loader.Log($"Sending target coupling waypoint for {waypoint.Locomotive.Ident} to {bestLocation} with coupling to {targetCar.Ident}");
                if (PullAway.TryStart(waypoint, ordersHelper, targetCar, coupleEnd, bestLocation))
                {
                    WaypointQueueController.Shared.UpdateWaypoint(waypoint);
                }
                else
                {
                    autoEngineerService.SendToCouple(ordersHelper, bestLocation, targetCar, coupleEnd, waypoint.Pose);
                }
                return true;
            }

            throw new CouplingException($"Location {bestLocation} is not valid for {waypoint.Locomotive.Ident} to couple to {targetCar.Ident}.", waypoint);
        }

        private Location GetCouplerLocation(Car car, LogicalEnd logicalEnd)
        {
            End carEnd = car.LogicalToEnd(logicalEnd);
            if (carEnd == End.F)
            {
                return Graph.Shared.Current.LocationByMoving(car.LocationF, 0.5f, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true);
            }
            else
            {
                return Graph.Shared.Current.LocationByMoving(car.LocationR, -0.5f, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true).Flipped();
            }
        }
    }
}
