using Game.AccessControl;
using Game.State;
using KeyValue.Runtime;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using RunningOrders.Model;

namespace RunningOrders.State
{
    internal class WaypointModStorage : IPropertyAccessControlDelegate, IDisposable
    {
        private readonly KeyValueObject _keyValueObject;

        public readonly string ObjectId = "_tetzWaypointQueue";  // since the 2026-11-19 rewrite (clean start)

        public readonly string KeyVersion = "version";

        public readonly string KeyRouteAssignments = "routeAssignments";
        public readonly string KeyRouteSchedules = "routeSchedules";
        public readonly string KeyDelayedBleedAirCutEntries = "delayedBleedAirCars";

        public string Version
        {
            get
            {
                if (_keyValueObject != null && _keyValueObject.Keys.Contains(KeyVersion))
                {
                    return _keyValueObject[KeyVersion].StringValue;
                }
                return string.Empty;
            }
            set
            {
                _keyValueObject[KeyVersion] = value;
            }
        }

        public Dictionary<string, RouteAssignment> RouteAssignments
        {
            get
            {
                if (_keyValueObject != null && _keyValueObject.Keys.Contains(KeyRouteAssignments))
                {
                    return _keyValueObject[KeyRouteAssignments].DictionaryValue.ToDictionary(k => k.Key, v => RouteAssignment.FromPropertyValue(v.Value));
                }
                return [];
            }
            set
            {
                if (value == null)
                {
                    _keyValueObject[KeyRouteAssignments] = null;
                    return;
                }
                _keyValueObject[KeyRouteAssignments] = Value.Dictionary(value.ToDictionary(k => k.Key, v => v.Value.ToPropertyValue()));
            }
        }

        // The scheduled routes by their id; one that can't be read is left out.
        public Dictionary<string, RouteSchedule> RouteSchedules
        {
            get
            {
                Value value = _keyValueObject == null ? Value.Null() : _keyValueObject[KeyRouteSchedules];
                if (value.IsNull || value.Type != KeyValue.Runtime.ValueType.Dictionary)
                {
                    return [];
                }
                return value.DictionaryValue.Values.Select(RouteSchedule.FromPropertyValue).Where(s => s != null).ToDictionary(s => s.Id);
            }
        }

        public List<DelayedBleedAirCutEntry> DelayedBleedAirCutEntries
        {
            get
            {
                if (_keyValueObject != null && _keyValueObject.Keys.Contains(KeyDelayedBleedAirCutEntries))
                {
                    Value value = _keyValueObject[KeyDelayedBleedAirCutEntries];

                    if (value.IsNull || value.Type != KeyValue.Runtime.ValueType.Array)
                    {
                        return [];
                    }

                    return value.ArrayValue.Select(v => DelayedBleedAirCutEntry.FromPropertyValue(v)).ToList();
                }
                return [];
            }
            set
            {
                if (value == null)
                {
                    _keyValueObject[KeyDelayedBleedAirCutEntries] = null;
                    return;
                }
                _keyValueObject[KeyDelayedBleedAirCutEntries] = Value.Array(value.Select(e => e.ToPropertyValue()).ToList());
            }
        }

        public WaypointModStorage(KeyValueObject keyValueObject)
        {
            _keyValueObject = keyValueObject;
            StateManager.Shared.RegisterPropertyObject(ObjectId, keyValueObject, this);
        }

        public AuthorizationRequirementInfo AuthorizationRequirementForPropertyWrite(string key)
        {
            return key switch
            {
                _ => AuthorizationRequirement.MinimumLevelCrew
            };
        }

        public void Dispose()
        {
            if (!(_keyValueObject == null))
            {
                UnityEngine.Object.DestroyImmediate(_keyValueObject);
                StateManager.Shared.UnregisterPropertyObject(ObjectId);
            }
        }

        public IDisposable ObserveRouteAssignments(Action<Dictionary<string, RouteAssignment>> action, bool callInitial)
        {
            return _keyValueObject.Observe(KeyRouteAssignments, (Value value) =>
            {
                action(RouteAssignments);
            }, callInitial);
        }

        public IDisposable ObserveRouteSchedules(Action<Dictionary<string, RouteSchedule>> action, bool callInitial)
        {
            return _keyValueObject.Observe(KeyRouteSchedules, (Value value) =>
            {
                action(RouteSchedules);
            }, callInitial);
        }

        public void ResetData()
        {
            var dictionary = new Dictionary<string, Value>();
            _keyValueObject.ResetData(dictionary, SetValueOrigin.Local);
        }
    }
}
