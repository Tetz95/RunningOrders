using Game.Messages;
using Game.State;
using HarmonyLib;
using Model;
using Model.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Track;
using UnityEngine;
using RunningOrders.State;
using RunningOrders.Wrappers;
using static Model.Car;

namespace RunningOrders.Services
{
    internal class CarService(TrainControllerWrapper trainControllerWrapper) : ICarService
    {
        // The cars in order from the cut outward (UncouplingService): the first ones get the hand brakes.
        public void SetHandbrakesOnCut(List<Car> cars)
        {
            int vanillaBrakesToApply = trainControllerWrapper.CalculateNumHandbrakes(cars);

            int playerPercentBrakesToApply = Mathf.CeilToInt(cars.Count * ModLocator.Settings.HandbrakePercentOnUncouple);
            int playerGreaterMinimumBrakes = Mathf.Max(ModLocator.Settings.MinimumHandbrakesOnUncouple, playerPercentBrakesToApply);

            int numBreaksToApply = Mathf.Max(vanillaBrakesToApply, playerGreaterMinimumBrakes);

            ModLocator.Loader.Log($"Setting {numBreaksToApply} handbrakes on {cars.Count} cars: {CarUtils.CarListToString(cars)}");
            foreach (Car car in cars)
            {
                bool shouldApplyBrake = numBreaksToApply > 0;
                if (car.CarType.IsTender)
                {
                    shouldApplyBrake = false;
                }

                if (shouldApplyBrake)
                {
                    if (car is BaseLocomotive baseLocomotive && !baseLocomotive.KeyValueObject[PropertyChange.KeyForControl(PropertyChange.Control.CutOut)].BoolValue)
                    {
                        baseLocomotive.ControlHelper.LocomotiveBrake = 1f;
                    }
                    else if (!car.air.handbrakeApplied)
                    {
                        car.SetHandbrake(apply: true);
                    }

                    numBreaksToApply--;
                }
                else if (car.air.handbrakeApplied)
                {
                    car.SetHandbrake(apply: false);
                }
            }
        }

        public void BleedAirOnCut(List<Car> cars)
        {
            ModLocator.Loader.LogDebug($"Bleeding air on {cars.Count} cars: {CarUtils.CarListToString(cars)}");
            foreach (Car car in cars)
            {
                car.air.BleedBrakeCylinder();
            }
        }

        public void ConnectAir(Car car)
        {
            if (StateManager.IsHost && car.set != null)
            {
                if (car.TryGetAdjacentCar(LogicalEnd.A, out var adjacent))
                {
                    //ModLocator.Loader.LogDebug($"Connecting air from {car.Ident} to {adjacent.Ident}");
                    adjacent.ApplyEndGearChange(LogicalEnd.B, EndGearStateKey.IsAirConnected, boolValue: true);
                    adjacent.ApplyEndGearChange(LogicalEnd.B, EndGearStateKey.Anglecock, f: 1.0f);
                }
                else
                {
                    // Close anglecock if not adjacent to a car
                    ModLocator.Loader.LogDebug($"Closing air on {car.Ident} end {LogicalEnd.A} without adjacent car");
                    car.ApplyEndGearChange(LogicalEnd.A, EndGearStateKey.Anglecock, f: 0.0f);
                }

                if (car.TryGetAdjacentCar(LogicalEnd.B, out var adjacent2))
                {
                    //ModLocator.Loader.LogDebug($"Connecting air from {car.Ident} to {adjacent2.Ident}");
                    adjacent2.ApplyEndGearChange(LogicalEnd.A, EndGearStateKey.IsAirConnected, boolValue: true);
                    adjacent2.ApplyEndGearChange(LogicalEnd.A, EndGearStateKey.Anglecock, f: 1.0f);
                }
                else
                {
                    // Close anglecock if not adjacent to a car
                    ModLocator.Loader.LogDebug($"Closing air on {car.Ident} end {LogicalEnd.B} without adjacent car");
                    car.ApplyEndGearChange(LogicalEnd.B, EndGearStateKey.Anglecock, f: 0.0f);
                }
            }
        }

        public void UpdateCarsForAE(BaseLocomotive locomotive)
        {
            // The planner counts its cars again by itself every so often; this only makes it at once. So it's no reason to
            // stop halfway through a cut: no planner (a client), or a game update that changed the method.
            AutoEngineerPlanner planner = locomotive == null ? null : locomotive.AutoEngineerPlanner;
            if (UpdateCarsMethod == null || planner == null)
            {
                return;
            }
            try
            {
                UpdateCarsMethod.Invoke(planner, [null]);
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogError($"{locomotive.Ident}: telling the auto engineer about its cars failed: {e}");
            }
        }

        private static readonly MethodInfo UpdateCarsMethod = AccessTools.Method(typeof(AutoEngineerPlanner), "UpdateCars");

        public List<Car> EnumerateCoupled(Car car, LogicalEnd fromEnd)
        {
            if (car.set != null)
            {
                return [.. car.EnumerateCoupled(fromEnd)];
            }
            return [];
        }

        public List<Car> EnumerateAdjacentCarsTowardEnd(Car car, LogicalEnd directionToCount, bool inclusive = false)
        {
            List<Car> result = [];
            if (inclusive) result.Add(car);

            Car currentCar = car;
            while (currentCar.TryGetAdjacentCar(directionToCount, out Car nextCar))
            {
                result.Add(nextCar);
                currentCar = nextCar;
            }
            return result;
        }

        public (Location closest, Location furthest) GetTrainEndLocations(Car car, Location location, out float closestDistance, out Car closestCar, out Car furthestCar, out LogicalEnd closestEnd, out LogicalEnd furthestEnd)
        {
            Location closestLocation;
            Location furthestLocation;

            List<Car> consistFromEndA = [.. EnumerateCoupled(car, fromEnd: LogicalEnd.A)];

            if (consistFromEndA.Count == 1)
            {
                Car onlyCar = consistFromEndA[0];
                closestEnd = ClosestLogicalEndTo(onlyCar, location);
                furthestEnd = GetOppositeEnd(closestEnd);

                closestLocation = onlyCar.LocationFor(closestEnd);
                furthestLocation = onlyCar.LocationFor(furthestEnd);

                closestDistance = Graph.Shared.GetDistanceBetweenClose(closestLocation, location);
                closestCar = onlyCar;
                furthestCar = onlyCar;

                return (closestLocation, furthestLocation);
            }

            Car firstCar = consistFromEndA.First();
            Location firstLocation = firstCar.LocationFor(LogicalEnd.A);
            float firstDistance = Graph.Shared.GetDistanceBetweenClose(firstLocation, location);

            Car lastCar = consistFromEndA.Last();
            Location lastLocation = lastCar.LocationFor(LogicalEnd.B);
            float lastDistance = Graph.Shared.GetDistanceBetweenClose(lastLocation, location);

            if (firstDistance > lastDistance)
            {
                closestDistance = lastDistance;
                closestLocation = lastLocation;
                furthestLocation = firstLocation;
                closestCar = lastCar;
                furthestCar = firstCar;
                closestEnd = LogicalEnd.B;
                furthestEnd = LogicalEnd.A;
            }
            else
            {
                closestDistance = firstDistance;
                closestLocation = firstLocation;
                furthestLocation = lastLocation;
                closestCar = firstCar;
                furthestCar = lastCar;
                closestEnd = LogicalEnd.A;
                furthestEnd = LogicalEnd.B;
            }

            return (closestLocation, furthestLocation);
        }

        public LogicalEnd ClosestLogicalEndTo(Car car, Location location)
        {
            return car.ClosestLogicalEndTo(location, Graph.Shared);
        }

        public LogicalEnd GetOppositeEnd(LogicalEnd logicalEnd)
        {
            return logicalEnd == LogicalEnd.A ? LogicalEnd.B : LogicalEnd.A;
        }
        private bool TryGetOpenEndForCar(Car car, out LogicalEnd logicalEnd)
        {
            if (!car.TryGetAdjacentCar(LogicalEnd.A, out _))
            {
                logicalEnd = LogicalEnd.A;
                return true;
            }
            if (!car.TryGetAdjacentCar(LogicalEnd.B, out _))
            {
                logicalEnd = LogicalEnd.B;
                return true;
            }
            logicalEnd = LogicalEnd.A;
            return false;
        }

        public LogicalEnd GetEndRelativeToLocation(Car car, Location location, bool useFurthestEnd)
        {
            LogicalEnd closestEnd = car.ClosestLogicalEndTo(location, Graph.Shared);
            LogicalEnd furthestEnd = closestEnd == LogicalEnd.A ? LogicalEnd.B : LogicalEnd.A;
            return useFurthestEnd ? furthestEnd : closestEnd;
        }

        public (LogicalEnd closest, LogicalEnd furthest) GetEndsRelativeToLocation(Car car, Location location)
        {
            LogicalEnd closestEnd = car.ClosestLogicalEndTo(location, Graph.Shared);
            LogicalEnd furthestEnd = closestEnd == LogicalEnd.A ? LogicalEnd.B : LogicalEnd.A;
            return (closestEnd, furthestEnd);
        }

        public List<Car> FilterAnySplitLocoTenderPairs(List<Car> carsToCut)
        {
            if (carsToCut.Count == 0)
            {
                return carsToCut;
            }
            // Check first and last to make sure we aren't splitting a loco and tender
            List<Car> firstAndLastCars = [carsToCut.FirstOrDefault(), carsToCut.LastOrDefault()];
            foreach (Car car in firstAndLastCars)
            {
                if (car.CarType.IsLocomotiveSteam && PatchSteamLocomotive.TryGetTender(car, out Car tender) && !carsToCut.Any(c => c.id == tender.id))
                {
                    // locomotive in cut without tender
                    carsToCut.Remove(car);
                }
                else if (car.CarType.IsTender && car.TryGetAdjacentCar(car.EndToLogical(End.F), out Car parentLoco) && !carsToCut.Any(c => c.id == parentLoco.id))
                {
                    // tender in cut without locomotive
                    carsToCut.Remove(car);
                }
            }
            return carsToCut;
        }

        public bool IsCarLocomotiveType(Car car)
        {
            return car.CarType.IsLocomotive || car.CarType.IsTender;
        }

        private static readonly PropertyInfo IsMuEnabledProperty = AccessTools.Property(typeof(BaseLocomotive), "IsMuEnabled");
        private static readonly MethodInfo FindMuSourceLocomotiveMethod = AccessTools.Method(typeof(BaseLocomotive), "FindMuSourceLocomotive");

        /**
         * Ids of the locomotives working the lead's train, and their tenders: the lead itself and every locomotive
         * with MU enabled whose MU source is (through any chain of MU units) the lead. Any other locomotive in the
         * consist is being hauled dead, in tow.
         */
        public HashSet<string> GetWorkingLocomotiveIds(BaseLocomotive lead)
        {
            List<Car> consist = [.. lead.EnumerateCoupled()];
            HashSet<string> working = [lead.id];

            if (IsMuEnabledProperty == null || FindMuSourceLocomotiveMethod == null)
            {
                ModLocator.Loader.LogError("Can't read MU state from the game; treating every locomotive as working");
                return [.. consist.Where(IsCarLocomotiveType).Select(c => c.id)];
            }

            foreach (BaseLocomotive loco in consist.OfType<BaseLocomotive>())
            {
                if (IsWorkingLocomotive(loco, lead, []))
                {
                    working.Add(loco.id);
                }
            }

            foreach (Car car in consist)
            {
                if (car.CarType.IsLocomotiveSteam && working.Contains(car.id) && PatchSteamLocomotive.TryGetTender(car, out Car tender))
                {
                    working.Add(tender.id);
                }
                else if (car.CarType.IsTender && car.TryGetAdjacentCar(car.EndToLogical(End.F), out Car parentLoco) && working.Contains(parentLoco.id))
                {
                    working.Add(car.id);
                }
            }

            return working;
        }

        private bool IsWorkingLocomotive(BaseLocomotive loco, BaseLocomotive lead, HashSet<string> visited)
        {
            if (loco == lead) return true;
            if (!visited.Add(loco.id)) return false;

            try
            {
                if (!(bool)IsMuEnabledProperty.GetValue(loco)) return false;
                BaseLocomotive source = FindMuSourceLocomotiveMethod.Invoke(loco, null) as BaseLocomotive;
                return source != null && source != loco && IsWorkingLocomotive(source, lead, visited);
            }
            catch (System.Exception e)
            {
                ModLocator.Loader.LogError($"Couldn't read MU state for {loco.Ident}: {e.Message}");
                return false;
            }
        }

        public bool ShouldPeriodicReroute(BaseLocomotive locomotive)
        {
            if (locomotive.KeyValueObject.Keys.Contains(ModStateManager.PeriodicRerouteKeyOnLoco))
            {
                return locomotive.KeyValueObject[ModStateManager.PeriodicRerouteKeyOnLoco].BoolValue;
            }
            return false;
        }

        public void TogglePeriodicRerouteForLoco(BaseLocomotive locomotive)
        {
            bool valueToSet = true;

            if (locomotive.KeyValueObject.Keys.Contains(ModStateManager.PeriodicRerouteKeyOnLoco))
            {
                bool prev = locomotive.KeyValueObject[ModStateManager.PeriodicRerouteKeyOnLoco].BoolValue;
                valueToSet = !prev;
            }

            StateManager.ApplyLocal(new PropertyChange(locomotive.id, ModStateManager.PeriodicRerouteKeyOnLoco, new BoolPropertyValue(valueToSet)));
        }

        // A cut whose air isn't bottled vents where a crew vents it: the engine side of the joint is closed (UncoupleCar),
        // the cut's own angle cock there is opened, and so are those between its cars, so its brake pipe empties at the
        // cut and its brakes set once the hoses pull apart (3.2.4: they're left connected). Its far end is left as it is (normally closed), so no one has to walk the cut to close
        // it before it's picked up again. Until 3.2.3 every angle cock of the cut was opened, the far end too (Ellie).
        public void VentAtCut(List<Car> cut, IEnumerable<(Car car, LogicalEnd end)> joints)
        {
            HashSet<Car> inCut = [.. cut];
            foreach (Car car in cut)
            {
                foreach (LogicalEnd end in new[] { LogicalEnd.A, LogicalEnd.B })
                {
                    if (car.CoupledTo(end) is Car other && inCut.Contains(other))
                    {
                        car.ApplyEndGearChange(end, EndGearStateKey.Anglecock, f: 1f);
                    }
                }
            }
            foreach ((Car car, LogicalEnd end) in joints)
            {
                if (inCut.Contains(car))
                {
                    car.ApplyEndGearChange(end, EndGearStateKey.Anglecock, f: 1f);
                }
            }
        }

        public void SetAnglecocks(List<Car> cars, bool open)
        {
            float value = open ? 1f : 0f;
            foreach (Car car in cars)
            {
                car.ApplyEndGearChange(LogicalEnd.A, EndGearStateKey.Anglecock, f: value);
                car.ApplyEndGearChange(LogicalEnd.B, EndGearStateKey.Anglecock, f: value);
            }
        }

        public BaseLocomotive GetLocoById(string locoId)
        {
            TrainController.Shared.TryGetCarForId(locoId, out Car carLoco);
            if (carLoco is BaseLocomotive loco)
            {
                return loco;
            }
            ModLocator.Loader.LogError($"Failed to GetLocoById {locoId}");
            return null;
        }

        // Any car by id, null if it has left the game.
        public Car GetCarById(string carId)
        {
            return TrainController.Shared.TryGetCarForId(carId, out Car car) ? car : null;
        }

        public static float CalculateTotalLength(List<Car> cars)
        {
            return AutoEngineerPlanner.CalculateTotalLength(cars);
        }
    }
}
