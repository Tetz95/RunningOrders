using Game.Notices;
using Model;
using System;
using System.Collections.Generic;
using System.Linq;
using UI.Common;
using UI.EngineControls;
using RunningOrders.Services;

namespace RunningOrders.Steps
{
    // Refueling at a loader found near the mark (stopping waypoints without a coupling). Each locomotive and
    // fuel car to fill is lined up at the loader in turn; one that doesn't fill is repositioned a few times, then the player is
    // asked to line it up by hand.
    internal class RefuelStep(RefuelService refuelService, ICarService carService) : IWaypointStep
    {
        private const int RefuelTimeoutSeconds = 15;
        private const int MaxRefuelRetryAttempts = 3;
        private const string RefuelNoticeKey = "wpq-refuel";

        private readonly Dictionary<string, float> _timeSpentWaitingForRefuel = [];
        private readonly Dictionary<string, HashSet<string>> _idsWithTroubleRefuelingByWaypointLocoId = [];
        private readonly Dictionary<string, int> _refuelRetryAttemptsById = [];

        public bool Run(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, float tickSeconds)
        {
            if (!wp.StopAtWaypoint)
            {
                return true;
            }

            if (wp.RepositioningToRetryRefuel)
            {
                wp.RepositioningToRetryRefuel = false;
                WaypointQueueController.Shared.UpdateWaypoint(wp);
                refuelService.OrderToRefuel(wp, ordersHelper, out _);
                return false;
            }

            // Reposition to refuel
            if (wp.WillRefuel && !wp.CurrentlyRefueling && !wp.HasAnyCouplingOrders)
            {
                refuelService.OrderToRefuel(wp, ordersHelper, out var vehiclesForRefuel);
                vehiclesForRefuel.ForEach(v =>
                {
                    _timeSpentWaitingForRefuel.Remove(v.id);
                    _refuelRetryAttemptsById.Remove(v.id);
                });
                return false;
            }

            if (!wp.CurrentlyRefueling)
            {
                return true;
            }

            // Can't check refueling progress while the locomotive is still moving
            if (StepHelpers.LocomotiveMoving(wp))
            {
                return false;
            }

            Car currentVehicle = GetNextVehicleForRefuel(wp);
            if (currentVehicle == null)
            {
                // the last one to fill was uncoupled or sold
                refuelService.CleanupAfterRefuel(wp, ordersHelper);
                return true;
            }

            // At the reposition waypoint: begin refueling with animations
            if (!wp.RefuelLoaderAnimated)
            {
                refuelService.LogSlotAlignment(wp);
                refuelService.SetCarLoaderSequencerWantsLoading(wp, true);
                wp.RefuelLoaderAnimated = true;
                wp.StatusLabel = $"Refueling {RefuelService.GetLabelForLoadId(wp.RefuelLoadId)}";
                WaypointQueueController.Shared.UpdateWaypoint(wp);
                return false;
            }

            bool isFull = refuelService.IsFull(currentVehicle, wp.RefuelLoadId, out bool isIncreasing);
            bool loaderIsEmpty = refuelService.IsLoaderEmpty(wp.RefuelIndustryId, wp.RefuelLoadId);

            if (isIncreasing)
            {
                _timeSpentWaitingForRefuel[currentVehicle.id] = 0;
            }

            if (isFull || loaderIsEmpty)
            {
                _timeSpentWaitingForRefuel.Remove(currentVehicle.id);
                _refuelRetryAttemptsById.Remove(currentVehicle.id);

                if (wp.RefuelLocoIdsQueue.Count > 0)
                {
                    wp.RefuelLocoIdsQueue.RemoveAt(0);
                    if (loaderIsEmpty && wp.RefuelLocoIdsQueue.Count > 0)
                    {
                        // Nothing left for the rest of the train either: don't line up each of them for nothing.
                        ModLocator.Loader.Log($"Refuel: the {wp.RefuelLoadId} loader ran empty with {wp.RefuelLocoIdsQueue.Count} still to fill; going on");
                        wp.RefuelLocoIdsQueue.Clear();
                    }
                    wp.RefuelLoaderAnimated = false;
                    refuelService.SetCarLoaderSequencerWantsLoading(wp, false);
                    WaypointQueueController.Shared.UpdateWaypoint(wp);
                }

                // check if we need to continue refueling additional locomotives or fuel cars
                Car nextVehicle = GetNextVehicleForRefuel(wp);
                if (nextVehicle != null)
                {
                    refuelService.OrderToRefuelVehicle(nextVehicle, wp, ordersHelper);
                    return false;
                }
                refuelService.CleanupAfterRefuel(wp, ordersHelper);
                return true;
            }

            if (isIncreasing)
            {
                // Still refueling
                return false;
            }

            // Switched off from outside while the order still wants fuel: another mod clearing the AE's waypoint (Crew
            // Overhaul does on arrival) runs the cleanup for a removed order, but this order goes on. Back on; the wait
            // for the level to rise carries on, so a loader that won't load still ends in a retry.
            if (!refuelService.CarLoaderSequencerWantsLoading(wp))
            {
                ModLocator.Loader.Log($"Refuel: the {wp.RefuelLoadId} loader was switched off while {currentVehicle.Ident} stood at it; switching it back on");
                refuelService.SetCarLoaderSequencerWantsLoading(wp, true);
            }

            HandleIncrementingRefuelWaitingTime(currentVehicle, tickSeconds);
            if (_timeSpentWaitingForRefuel[currentVehicle.id] < RefuelTimeoutSeconds)
            {
                // wait longer before retrying refuel position
                return false;
            }

            if (ShouldRetryRefuel(currentVehicle.id))
            {
                HandleRetryRefuel(wp, currentVehicle, ordersHelper);
            }
            else
            {
                HandleUnableToRefuel(wp, currentVehicle);
            }
            return false;
        }

        // Before the waypoint is removed (resolved, deleted, replaced, or the order cleared): takes down the "needs help"
        // notices, or puts the loader equipment away.
        public bool Cleanup(ManagedWaypoint wp)
        {
            if (_idsWithTroubleRefuelingByWaypointLocoId.ContainsKey(wp.Locomotive.id))
            {
                foreach (string vehicleId in _idsWithTroubleRefuelingByWaypointLocoId[wp.Locomotive.id])
                {
                    if (TrainController.Shared.TryGetCarForId(vehicleId, out Car vehicle))
                    {
                        vehicle.PostNotice(RefuelNoticeKey, String.Empty);
                    }
                }
                _idsWithTroubleRefuelingByWaypointLocoId.Remove(wp.Locomotive.id);
                // return early since we don't want to put away the loader equipment yet
                return true;
            }

            if (wp.RefuelLoaderAnimated)
            {
                try
                {
                    refuelService.SetCarLoaderSequencerWantsLoading(wp, false);
                }
                catch (Exception e)
                {
                    ModLocator.Loader.LogError($"{wp.Locomotive.Ident} failed to put away the {wp.RefuelLoadId} loader equipment: {e}");
                    Console.Log($"{wp.Locomotive.Ident} failed to put away the {wp.RefuelLoadId} loader equipment.");
                }
            }
            return true;
        }

        private void HandleIncrementingRefuelWaitingTime(Car currentVehicle, float tickSeconds)
        {
            _timeSpentWaitingForRefuel.TryGetValue(currentVehicle.id, out float elapsed);
            _timeSpentWaitingForRefuel[currentVehicle.id] = elapsed + tickSeconds;
        }

        private bool ShouldRetryRefuel(string vehicleId)
        {
            return !(_refuelRetryAttemptsById.TryGetValue(vehicleId, out int attempts) && attempts > MaxRefuelRetryAttempts);
        }

        private void HandleRetryRefuel(ManagedWaypoint wp, Car currentVehicle, AutoEngineerOrdersHelper ordersHelper)
        {
            _refuelRetryAttemptsById.TryGetValue(currentVehicle.id, out int attempts);
            _refuelRetryAttemptsById[currentVehicle.id] = attempts + 1;
            _timeSpentWaitingForRefuel.Remove(currentVehicle.id);

            int maxSpeed = wp.MaxSpeedAfterRefueling;
            if (maxSpeed == 0) maxSpeed = 35;
            ordersHelper.SetOrdersValue(null, null, maxSpeedMph: maxSpeed, null, null);

            wp.RefuelLoaderAnimated = false;
            wp.RepositioningToRetryRefuel = true;
            refuelService.SetCarLoaderSequencerWantsLoading(wp, false);

            refuelService.RepositionToRetryRefueling(wp, currentVehicle, ordersHelper);
            WaypointQueueController.Shared.UpdateWaypoint(wp);
        }

        private void HandleUnableToRefuel(ManagedWaypoint wp, Car currentVehicle)
        {
            if (!_idsWithTroubleRefuelingByWaypointLocoId.TryGetValue(wp.Locomotive.id, out var set))
            {
                set = [];
                _idsWithTroubleRefuelingByWaypointLocoId.Add(wp.Locomotive.id, set);
            }
            if (set.Add(currentVehicle.id))
            {
                string message = $"""
                                The Auto Engineer could not accurately position {currentVehicle.Ident} for refueling.

                                Please switch {wp.Locomotive.Ident} to Manual, position {currentVehicle.Ident} for refueling, and then return {wp.Locomotive.Ident} to AE Waypoint mode to continue the queue.
                                """;
                Console.Log(message);
                currentVehicle.PostNotice(RefuelNoticeKey, "Needs help refueling!");
                ModalAlertController.PresentOkay("Refueling Issue", message);
            }
        }

        // The locomotive or fuel car being filled, or null when none is left. One uncoupled or sold meanwhile is passed over.
        private Car GetNextVehicleForRefuel(ManagedWaypoint waypoint)
        {
            while (waypoint.RefuelLocoIdsQueue.Count > 0)
            {
                Car vehicle = carService.GetCarById(waypoint.RefuelLocoIdsQueue[0]);
                if (vehicle != null && (vehicle.id == waypoint.Locomotive.id || carService.EnumerateCoupled(waypoint.Locomotive).Contains(vehicle)))
                {
                    return vehicle;
                }
                ModLocator.Loader.Log($"Refuel: {vehicle?.Ident.ToString() ?? "a vehicle to fill"} is no longer in {waypoint.Locomotive.Ident}'s train; passed over");
                waypoint.RefuelLocoIdsQueue.RemoveAt(0);
            }
            return null;
        }
    }
}
