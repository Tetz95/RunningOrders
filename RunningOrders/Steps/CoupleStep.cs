using Model;
using System.Collections.Generic;
using UI.EngineControls;
using UnityEngine;
using RunningOrders.Model;
using RunningOrders.Services;

namespace RunningOrders.Steps
{
    // Coupling. A search (nearest car, or a car by its name) sends the coupling order to the car it finds and waits for
    // the train to get there; a search that finds nothing is an error. Once coupled, air and hand brakes as ordered.
    // A non-stop couple-to-nearest searches on the approach (CoupleNearestOnApproach); this search is for the cases it
    // leaves to arrival.
    internal class CoupleStep(CouplingService couplingService, ICarService carService) : IWaypointStep
    {
        private const float NotCoupledGraceSeconds = 5f;
        private readonly Dictionary<string, float> _notCoupledSince = [];

        public bool Run(ManagedWaypoint wp, AutoEngineerOrdersHelper ordersHelper, float tickSeconds)
        {
            if (wp.WillSeekNearestCoupling && !wp.CurrentlyCouplingNearby)
            {
                couplingService.FindNearbyCoupling(wp, ordersHelper);
                return false;
            }

            if (wp.WillSeekSpecificCarCoupling && !wp.CurrentlyCouplingSpecificCar)
            {
                couplingService.FindSpecificCouplingTarget(wp, ordersHelper);
                return false;
            }

            // May be done before the train has come to a stand.
            if (!wp.HasResolvedBrakeSystemOnCouple && wp.IsCoupling && !wp.CurrentlyRefueling && wp.TryResolveCoupleToCar(out Car target))
            {
                // The train stopped without the car (user, 2026-12-09: BEW 1000 eased off MR 21197 and the end of that
                // move was taken for the coupling; the drop-off then found nothing to cut and the waypoint completed).
                // Waits a few seconds for the coupling to register, then pauses with an error instead of carrying on.
                if (!carService.EnumerateCoupled(wp.Locomotive).Contains(target))
                {
                    if (!_notCoupledSince.TryGetValue(wp.Id, out float since))
                    {
                        _notCoupledSince[wp.Id] = Time.time;
                        return false;
                    }
                    if (Time.time - since < NotCoupledGraceSeconds)
                    {
                        return false;
                    }
                    _notCoupledSince.Remove(wp.Id);
                    throw new CouplingException($"{wp.Locomotive.Ident} stopped without coupling to {target.Ident}. Move the waypoint onto the car, or resume the waypoint to try again.", wp);
                }
                _notCoupledSince.Remove(wp.Id);
                ResolveBrakeSystemOnCouple(wp);
                wp.HasResolvedBrakeSystemOnCouple = true;
                WaypointQueueController.Shared.UpdateWaypoint(wp);
            }
            return true;
        }

        private void ResolveBrakeSystemOnCouple(ManagedWaypoint waypoint)
        {
            ModLocator.Loader.LogDebug($"Resolving coupling orders for loco {waypoint.Locomotive.Ident}");
            foreach (Car car in carService.EnumerateCoupled(waypoint.Locomotive))
            {
                if (waypoint.ConnectAirOnCouple)
                {
                    carService.ConnectAir(car);
                }

                if (waypoint.ReleaseHandbrakesOnCouple)
                {
                    car.SetHandbrake(false);
                }
            }
        }
    }
}
