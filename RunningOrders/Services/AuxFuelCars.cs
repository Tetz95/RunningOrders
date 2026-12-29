using Model;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace RunningOrders.Services
{
    // Aux Fuel Cars and Remote MU (by ashenmare), when installed: which cars are fuel cars (its own water and diesel cars
    // and extra tender, and other packs' cars declared for it, like a fuel tender). Read from its read-only feed
    // (AuxFuelCars.Api.Read, by reflection, schema version 1); no reference to its dll. Without it there are none.
    internal static class AuxFuelCars
    {
        private const int KnownVersion = 1;
        private static Func<object> _read;
        private static float _lookedAt = -100f;
        private static bool _failed;

        // Installed, with a feed this mod can read (the refuel option is shown).
        internal static bool Available => Reader() != null;

        // Every fuel car on the railroad by car id, with its feed entry (empty without the mod).
        internal static Snapshot Read()
        {
            Func<object> read = Reader();
            if (read != null)
            {
                try
                {
                    if (read() is Dictionary<string, object> feed && !feed.ContainsKey("error"))
                    {
                        return new Snapshot(feed);
                    }
                }
                catch (Exception e)
                {
                    LogOnce($"[Aux Fuel Cars] reading its feed: {e.Message}");
                }
            }
            return new Snapshot(null);
        }

        internal sealed class Snapshot(Dictionary<string, object> feed)
        {
            private readonly IDictionary _cars = Get(feed, "auxCars") as IDictionary;
            private readonly IDictionary _declared = Get(feed, "openCars") as IDictionary;

            internal bool IsFuelCar(Car car) => car != null && _cars != null && _cars.Contains(car.id);

            // The car gives this load to engines, and its Feed box is on.
            internal bool Feeds(Car car, string loadId)
            {
                if (!IsFuelCar(car) || _cars[car.id] is not Dictionary<string, object> entry || Get(entry, "feedOn") is not true)
                {
                    return false;
                }
                // A declared car lists every slot it has; the loads it may give are in its declaration (null: all of them).
                if (Get(entry, "kind") as string == "declared")
                {
                    return _declared != null && _declared.Contains(car.DefinitionInfo.Identifier)
                        && _declared[car.DefinitionInfo.Identifier] is Dictionary<string, object> declaration
                        && (Get(declaration, "loads") is not IEnumerable loads || loads.Cast<object>().Any(l => l as string == loadId));
                }
                return true;
            }

            private static object Get(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out object v) ? v : null;
        }

        private static Func<object> Reader()
        {
            // Looked for again every 10 s until found (its assembly may load after this one).
            if (_read != null || Time.realtimeSinceStartup - _lookedAt < 10f)
            {
                return _read;
            }
            _lookedAt = Time.realtimeSinceStartup;
            try
            {
                Type api = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => a.GetName().Name == "AuxFuelCars")
                    .Select(a => a.GetType("AuxFuelCars.Api", false))
                    .FirstOrDefault(t => t != null);
                if (api == null)
                {
                    return null;
                }
                if (api.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() is not KnownVersion)
                {
                    LogOnce("[Aux Fuel Cars] its feed has a version this mod doesn't know; fuel cars aren't refueled");
                    return null;
                }
                MethodInfo method = api.GetMethod("Read", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (method != null && method.ReturnType == typeof(object))
                {
                    _read = (Func<object>)Delegate.CreateDelegate(typeof(Func<object>), method);
                    ModLocator.Loader.Log("[Aux Fuel Cars] found: refueling fuel cars on");
                }
            }
            catch (Exception e)
            {
                LogOnce($"[Aux Fuel Cars] looking for its feed: {e.Message}");
            }
            return _read;
        }

        private static void LogOnce(string message)
        {
            if (!_failed)
            {
                _failed = true;
                ModLocator.Loader.LogError(message);
            }
        }
    }
}
