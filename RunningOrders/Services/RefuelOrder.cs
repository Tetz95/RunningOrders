using System;
using System.Collections.Generic;

namespace RunningOrders.Services
{
    // Which vehicles of a train a refuel fills, in train order (the pure part of RefuelService, tested outside the game).
    // Fuel cars (fuel tenders and aux fuel cars) count only where they stand with an engine that takes the load: coupled
    // to it directly or through other engines, tenders and fuel cars. One hauled elsewhere in the train is just a car.
    internal static class RefuelOrder
    {
        // train: every vehicle, in order from the end nearest the loader. fills: an engine this refuel fills. engine: any
        // engine that takes the load. link: an engine, tender or fuel car of any kind. fuelCar: a fuel car to fill.
        internal static List<T> Vehicles<T>(IReadOnlyList<T> train, Func<T, bool> fills, Func<T, bool> engine, Func<T, bool> link, Func<T, bool> fuelCar)
        {
            List<T> result = [];
            int start = 0;
            while (start < train.Count)
            {
                if (!link(train[start]))
                {
                    start++;
                    continue;
                }
                int end = start;
                bool hasEngine = false;
                while (end < train.Count && link(train[end]))
                {
                    hasEngine |= engine(train[end]);
                    end++;
                }
                for (int i = start; i < end; i++)
                {
                    if (fills(train[i]) || (hasEngine && fuelCar(train[i])))
                    {
                        result.Add(train[i]);
                    }
                }
                start = end;
            }
            return result;
        }
    }
}
