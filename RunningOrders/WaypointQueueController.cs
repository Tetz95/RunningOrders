using Game;
using Game.Events;
using Game.Messages;
using Game.State;
using HarmonyLib;
using Model;
using Model.AI;
using Network;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Track;
using Track.Search;
using UI.Common;
using UI.EngineControls;
using UI.Waypoints;
using UnityEngine;
using RunningOrders.Model;
using RunningOrders.Services;
using RunningOrders.State;
using RunningOrders.UI;

namespace RunningOrders
{
    [HarmonyPatch]
    public class WaypointQueueController : MonoBehaviour
    {
        private Coroutine _coroutine;

        private WaypointResolver _waypointResolver;
        private CoupleNearestOnApproach _coupleNearestOnApproach;
        private ShoveClear _shoveClear;
        private PullAwayToCouple _pullAway;
        private RefuelService _refuelService;
        private ICarService _carService;
        private AutoEngineerService _autoEngineerService;

        private static WaypointQueueController _shared;

        public static WaypointQueueController Shared
        {
            get
            {
                if (_shared == null)
                {
                    _shared = FindAnyObjectByType<WaypointQueueController>();
                }
                return _shared;
            }
        }

        public static float WaypointTickInterval = 0.5f;
        private readonly Dictionary<string, float> _timeSinceLastRerouteByLocoId = [];
        private readonly Queue<string> _rerouteRequestLocoIdQueue = [];
        private readonly HashSet<string> _rerouteRequestLocoIdsQueued = [];

        private void Awake()
        {
            _waypointResolver = ModLocator.ServiceProvider.GetService<WaypointResolver>();
            _coupleNearestOnApproach = ModLocator.ServiceProvider.GetService<CoupleNearestOnApproach>();
            _shoveClear = ModLocator.ServiceProvider.GetService<ShoveClear>();
            _pullAway = ModLocator.ServiceProvider.GetService<PullAwayToCouple>();
            _refuelService = ModLocator.ServiceProvider.GetService<RefuelService>();
            _carService = ModLocator.ServiceProvider.GetService<ICarService>();
            _autoEngineerService = ModLocator.ServiceProvider.GetService<AutoEngineerService>();
        }

        protected void OnEnable()
        {
            EventBus.Subscribe<MapWillUnloadEvent>(this, OnMapWillUnload);
        }

        protected void OnDisable()
        {
            EventBus.Unsubscribe(this);
        }

        private void OnMapWillUnload(MapWillUnloadEvent @event)
        {
            if (_coroutine != null)
            {
                ModLocator.Loader.LogDebug($"OnMapWillUnload stopping coroutine in WaypointQueueController OnMapWillUnload");
                StopCoroutine(_coroutine);
                _coroutine = null;
            }
        }

        private IEnumerator Ticker()
        {
            WaitForSeconds t = new(WaypointTickInterval);
            while (true)
            {
                yield return t;
                Tick();
            }
        }

        private void Tick()
        {
            // Each part by itself, and the queue again at the next tick: one error used to end the ticks, and with them
            // every train's queue, until something restarted them.
            Guarded("queues", DoQueueTickUpdate);
            Guarded("bleeding cars", HandleDelayedBleedAir);
            Guarded("reroutes", HandleRerouteRequestQueue);
            Guarded("fast forward", () => FastForwardDeadlockGuard.Tick(ModStateManager.Shared.LocoWaypointStates));
        }

        // What has been reported (a tick error comes back twice a second): logged and shown once each per session.
        private readonly HashSet<string> _tickErrorsSeen = [];

        private void Guarded(string part, Action action)
        {
            try
            {
                using (StateManager.TransactionScope())
                {
                    action();
                }
            }
            catch (Exception e)
            {
                ReportTickError(part, e);
            }
        }

        private void ReportTickError(string part, Exception e)
        {
            if (!_tickErrorsSeen.Add($"{part}: {e.GetType().Name} {e.Message}"))
            {
                return;
            }
            ModLocator.Loader.LogError($"Tick error ({part}): {e}");
            ErrorModalController.Shared?.ShowTickErrorModal(e.Message);
        }

        // One locomotive's queue failed: that queue is held with the error on its waypoint, the others go on.
        private void HoldAfterError(LocoWaypointState entry, Exception e)
        {
            try
            {
                LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(entry.LocomotiveId);
                ManagedWaypoint wp = state.UnresolvedWaypoint ?? state.Waypoints.FirstOrDefault();
                if (wp != null)
                {
                    if (wp.Errors.Count == 0)
                    {
                        _waypointResolver.HandleProcessingError(e, wp);
                    }
                    return;
                }
            }
            catch (Exception again)
            {
                ReportTickError($"holding the queue of {entry.LocomotiveId}", again);
            }
            ReportTickError($"queue of {entry.LocomotiveId}", e);
        }

        private void DoQueueTickUpdate()
        {
            // Before the loops, which would fill an empty queue first.
            try
            {
                ScheduledRoutes.Tick();
            }
            catch (Exception e)
            {
                ReportTickError("scheduled routes", e);
            }

            try
            {
                HandleLoopingRoutes();
            }
            catch (Exception e)
            {
                ReportTickError("looping routes", e);
            }

            List<LocoWaypointState> listForRemoval = [];

            List<LocoWaypointState> statesToProcess = [.. ModStateManager.Shared.LocoWaypointStates.Values];

            foreach (LocoWaypointState entry in statesToProcess)
            {
                try
                {
                    List<ManagedWaypoint> waypointList = entry.Waypoints;

                    if (entry.Locomotive == null)
                    {
                        ModLocator.Loader.LogError($"Removing orphaned queue for missing locomotive id {entry.LocomotiveId}");
                        ModStateManager.Shared.RemoveLocoWaypointState(entry.LocomotiveId);
                        continue;
                    }

                    // Stopped by the player: nothing until it's resumed. Emptied meanwhile, there's nothing left to pause.
                    if (entry.Paused)
                    {
                        if (waypointList.Count == 0)
                        {
                            listForRemoval.Add(entry);
                        }
                        continue;
                    }

                    AutoEngineerOrdersHelper ordersHelper = _autoEngineerService.GetOrdersHelper(entry.Locomotive);

                    if (!_autoEngineerService.IsInWaypointMode(ordersHelper))
                    {
                        if (entry.UnresolvedWaypoint != null)
                        {
                            entry.UnresolvedWaypoint = null;
                            ModStateManager.Shared.SaveLocoWaypointState(entry.LocomotiveId, entry);
                        }
                        continue;
                    }

                    // Held with an error until the player resumes or deletes the waypoint.
                    if (entry.UnresolvedWaypoint != null && entry.UnresolvedWaypoint.Errors.Count > 0)
                    {
                        continue;
                    }

                    // Up against the car it couples to: easing off it first (the pull-away runs its own order, then the coupling).
                    if (entry.UnresolvedWaypoint != null && _pullAway.Tick(entry, ordersHelper))
                    {
                        continue;
                    }

                    // Held short of a turn-back by standing cars: shove them clear (a shove under way runs its own orders).
                    if (entry.UnresolvedWaypoint != null && _shoveClear.Tick(entry, ordersHelper))
                    {
                        continue;
                    }

                    if (_carService.ShouldPeriodicReroute(entry.Locomotive) && _autoEngineerService.HasActiveWaypoint(ordersHelper))
                    {
                        if (_timeSinceLastRerouteByLocoId.TryGetValue(entry.LocomotiveId, out float elapsed))
                        {
                            _timeSinceLastRerouteByLocoId[entry.LocomotiveId] = elapsed + WaypointTickInterval;
                        }
                        else
                        {
                            _timeSinceLastRerouteByLocoId[entry.LocomotiveId] = 0;
                        }

                        // Queue each loco once; it stays due every tick until its reroute runs.
                        if (_timeSinceLastRerouteByLocoId[entry.LocomotiveId] > 4f && _rerouteRequestLocoIdsQueued.Add(entry.LocomotiveId))
                        {
                            _rerouteRequestLocoIdQueue.Enqueue(entry.LocomotiveId);
                        }
                    }
                    else if (!_carService.ShouldPeriodicReroute(entry.Locomotive))
                    {
                        // Switched off right after a reroute, the 0 stayed and kept the player's own reroutes silent.
                        _timeSinceLastRerouteByLocoId.Remove(entry.LocomotiveId);
                    }

                    // Couple to nearest without stopping at the waypoint: the coupling order goes out while still approaching
                    if (entry.UnresolvedWaypoint != null && _autoEngineerService.HasActiveWaypoint(ordersHelper)
                        && _coupleNearestOnApproach.TryCouple(entry.UnresolvedWaypoint, ordersHelper))
                    {
                        continue;
                    }

                    if (ResendIfPlannedForOtherLength(entry, ordersHelper))
                    {
                        continue;
                    }

                    if (!IsReadyToResolve(entry, ordersHelper))
                    {
                        continue;
                    }

                    // Resolve waypoint order
                    /**
                     * Unresolved waypoint should be the latest waypoint that this coroutine sent to the loco.
                     * We can't simply always resolve the first waypoint because we wouldn't know whether the loco has 
                     * actually performed the AE move order yet.
                     */
                    if (entry.UnresolvedWaypoint != null)
                    {
                        if (!_waypointResolver.HandleUnresolvedWaypoint(entry.UnresolvedWaypoint, ordersHelper, WaypointTickInterval))
                        {
                            continue;
                        }
                        else
                        {
                            //ModLocator.Loader.Log($"Finish resolving waypoint {state.UnresolvedWaypoint.Id} {state.UnresolvedWaypoint.Location} for {state.UnresolvedWaypoint.Locomotive.Ident}");
                            PredictionCheck.Done(entry.UnresolvedWaypoint);
                            RemoveWaypoint(entry.UnresolvedWaypoint);
                            FastForwardStopper.AtWaypoint(entry.Locomotive);
                        }
                    }

                    _timeSinceLastRerouteByLocoId.Remove(entry.LocomotiveId);

                    // Send next waypoint
                    if (waypointList.Count > 0)
                    {
                        ModLocator.Loader.LogDebug("Sending next waypoint from QueueTickUpdate");
                        SendToFirstWaypoint(entry, ordersHelper);
                    }

                    // Mark if empty
                    if (waypointList.Count == 0)
                    {
                        if (ScheduledRoutes.TryStartFor(entry.LocomotiveId))
                        {
                            continue;
                        }
                        var (assignedRouteId, loop) = RouteAssignmentRegistry.Get(entry.Locomotive.id);
                        if (loop && !string.IsNullOrEmpty(assignedRouteId))
                        {
                            var assignedRoute = RouteRegistry.GetById(assignedRouteId);
                            if (assignedRoute != null)
                            {
                                ModLocator.Loader.Log($"Loco {entry.Locomotive.Ident}: queue empty & looping enabled → reassigning route '{assignedRoute.Name}' (apply mode).");
                                AddWaypointsFromRoute(entry.Locomotive, assignedRoute);

                                // After reassigning, continue to next loco without marking for removal
                                continue;
                            }
                        }
                        listForRemoval.Add(entry);
                    }
                }
                catch (Exception e)
                {
                    HoldAfterError(entry, e);
                }
            }

            // Update list of states
            foreach (var entry in listForRemoval)
            {
                ModStateManager.Shared.RemoveLocoWaypointState(entry.LocomotiveId);
            }
        }

        private void HandleDelayedBleedAir()
        {
            var entries = ModStateManager.Shared.GetDelayedBleedAirCars();

            if (entries.Count == 0)
            {
                return;
            }

            List<DelayedBleedAirCutEntry> entriesToPersist = [];
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (TimeWeather.Now.TotalSeconds >= entry.DelayBleedUntilGameTotalSeconds)
                {
                    List<Car> nonnullCars = [.. entry.CarIds.Select(id => TrainController.Shared.CarForId(id)).Where(c => c != null)];
                    _carService.BleedAirOnCut(nonnullCars);
                }
                else
                {
                    entriesToPersist.Add(entry);
                }
            }
            ModStateManager.Shared.OverwriteDelayedBleedAirCars(entriesToPersist);
        }

        private void HandleRerouteRequestQueue()
        {
            if (_rerouteRequestLocoIdQueue.Count > 0)
            {
                string locoId = _rerouteRequestLocoIdQueue.Dequeue();
                _rerouteRequestLocoIdsQueued.Remove(locoId);
                _timeSinceLastRerouteByLocoId[locoId] = 0;
                RerouteCurrentWaypoint(locoId);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(AutoEngineerPlanner), "SendMessageToRouteRequester")]
        static bool SendMessageToRouteRequesterPrefix(AutoEngineerPlanner __instance, Network.Messages.AlertLevel alertLevel)
        {
            // A periodic reroute stays quiet about the route it set, but not about a waypoint it can't reach: otherwise
            // "Unable to find a path to waypoint" never reached the player (a turntable not lined to a stall, say).
            if (alertLevel == Network.Messages.AlertLevel.Error)
            {
                return true;
            }
            BaseLocomotive loco = Traverse.Create(__instance).Field("_locomotive").GetValue<BaseLocomotive>();
            if (Shared._timeSinceLastRerouteByLocoId.TryGetValue(loco.id, out float elapsed) && elapsed == 0)
            {
                return false;
            }
            return true;
        }

        private bool IsReadyToResolve(LocoWaypointState entry, AutoEngineerOrdersHelper ordersHelper)
        {
            try
            {
                bool readyToResolve = !_autoEngineerService.HasActiveWaypoint(ordersHelper) && _autoEngineerService.IsInWaypointMode(ordersHelper);
                return readyToResolve || NeedsForceResolve(entry);
            }
            catch (Exception e)
            {
                throw new QueueTickException($"Exception while checking if waypoint for {entry.Locomotive.Ident} is ready to resolve: {e.Message}", e);
            }
        }

        private bool NeedsForceResolve(LocoWaypointState entry)
        {
            if (entry.UnresolvedWaypoint == null)
            {
                return false;
            }

            bool atEndOfTrack = _autoEngineerService.AtEndOfTrack(entry.Locomotive as BaseLocomotive);
            bool isNearWaypoint = _autoEngineerService.IsNearWaypoint(entry.UnresolvedWaypoint, out float distanceToWaypoint);
            bool isTrainStopped = _waypointResolver.IsTrainStopped(entry.UnresolvedWaypoint);
            bool needsEndOfTrackResolve = atEndOfTrack && isNearWaypoint && isTrainStopped && EndOfTrackSettled(entry.UnresolvedWaypoint, distanceToWaypoint);
            if (!(atEndOfTrack && isNearWaypoint && isTrainStopped))
            {
                _endOfTrackSince.Remove(entry.UnresolvedWaypoint.Id);
            }

            bool needsResolveFromWaitingSkipped = entry.UnresolvedWaypoint?.WaitingWasSkipped ?? false;

            bool needsAlreadyCoupledResolve = IsUnresolvedWaypointAlreadyCoupled(entry.UnresolvedWaypoint);

            return needsEndOfTrackResolve || needsAlreadyCoupledResolve || needsResolveFromWaitingSkipped;
        }

        /**
         * A coupling waypoint whose car is already in the train before the waypoint starts. Once the waypoint has
         * actually coupled, HasResolvedBrakeSystemOnCouple is set, so a waypoint that is re-sent after coupling
         * (for example after leaving and re-entering waypoint mode) isn't caught.
         */
        // A posed order carries the train length its placement was planned for (OrderWaypoint.BodyLength). When the train
        // is a different length, the auto engineer can't follow the plan: it rebuilds "not on current route" every few
        // seconds, throwing the same switch back and forth, and never arrives. That happened when the next waypoint went
        // out in the same tick as a cut after coupling, before the cut had left the consist (BEW 1: planned for 130.7 m
        // with turns pinned over Nzjcazc7n, train 29 m), and the order stays like that in a save. Seen on two ticks in a
        // row (the consist settles a frame after a cut), the waypoint is sent again for the train as it is, once per
        // waypoint and length.
        private const float PlannedLengthTolerance = 1f;
        private readonly Dictionary<string, string> _lengthMismatchSeen = [];
        private readonly HashSet<string> _lengthResent = [];

        private bool ResendIfPlannedForOtherLength(LocoWaypointState entry, AutoEngineerOrdersHelper ordersHelper)
        {
            ManagedWaypoint wp = entry.UnresolvedWaypoint;
            OrderWaypoint? order = ordersHelper.Orders.Waypoint;
            if (wp == null || order == null || !order.Value.HasPlacement || wp.CurrentlyRefueling || wp.CurrentlyWaiting
                || !AutoEngineerService.SameMark(order.Value.LocationString, wp.LocationString)
                || (wp.IsCoupling && wp.TryResolveCoupleToCar(out Car target) && wp.Locomotive.EnumerateCoupled().Any(c => c.id == target.id)))
            {
                _lengthMismatchSeen.Remove(entry.LocomotiveId);
                return false;
            }
            float length = AutoEngineerPlanner.CalculateTotalLength(wp.Locomotive.EnumerateCoupled().ToList());
            if (Mathf.Abs(length - order.Value.BodyLength) <= PlannedLengthTolerance)
            {
                _lengthMismatchSeen.Remove(entry.LocomotiveId);
                return false;
            }
            string key = $"{wp.Id}:{length:0.0}";
            if (_lengthResent.Contains(key))
            {
                return false;
            }
            if (!_lengthMismatchSeen.TryGetValue(entry.LocomotiveId, out string seen) || seen != key)
            {
                _lengthMismatchSeen[entry.LocomotiveId] = key;
                return false;
            }
            _lengthMismatchSeen.Remove(entry.LocomotiveId);
            _lengthResent.Add(key);
            ModLocator.Loader.Log($"{wp.Locomotive.Ident}: the order to {wp.Location} was planned for a {order.Value.BodyLength:0.0} m train, the train is {length:0.0} m: sending it again");
            SendToFirstWaypoint(entry, ordersHelper);
            return true;
        }

        private bool IsCouplingTargetAlreadyInTrain(ManagedWaypoint wp, out Car car)
        {
            car = null;
            if (!wp.IsCoupling || wp.HasResolvedBrakeSystemOnCouple || !wp.TryResolveCoupleToCar(out car))
            {
                return false;
            }
            Car target = car;
            return wp.Locomotive.EnumerateCoupled().Any(c => c.id == target.id);
        }

        // A train standing at "End of Track" within 10 m of the waypoint counts as there only when its end is on the mark
        // (the auto engineer stops 1 m short of a track end: 1.5 m from the mark as measured) or it has stood like that for a while. Right after a coupling
        // the train is stopped and the planner already reads "End of Track" for the bumper ahead, so a cut to be pushed the
        // last half car length to the buffer was taken as arrived and set out where it stood.
        private const float EndOfTrackOnMarkMeters = 2f;    // measured 1.5 m from the mark when stopped there
        private const float EndOfTrackSettleSeconds = 30f;
        private readonly Dictionary<string, float> _endOfTrackSince = new Dictionary<string, float>();

        private bool EndOfTrackSettled(ManagedWaypoint wp, float distanceToWaypoint)
        {
            if (distanceToWaypoint <= EndOfTrackOnMarkMeters)
            {
                return true;
            }
            float now = UnityEngine.Time.time;
            if (!_endOfTrackSince.TryGetValue(wp.Id, out float since))
            {
                if (_endOfTrackSince.Count > 200)
                {
                    _endOfTrackSince.Clear();
                }
                _endOfTrackSince[wp.Id] = now;
                ModLocator.Loader.LogDebug($"{wp.Locomotive.Ident} stopped at end of track {distanceToWaypoint:0.0} m from the waypoint; waiting {EndOfTrackSettleSeconds:0} s before taking it as arrived");
                return false;
            }
            if (now - since < EndOfTrackSettleSeconds)
            {
                return false;
            }
            ModLocator.Loader.Log($"{wp.Locomotive.Ident} stood at end of track {distanceToWaypoint:0.0} m from the waypoint for {EndOfTrackSettleSeconds:0} s; taking it as arrived");
            return true;
        }

        private bool IsUnresolvedWaypointAlreadyCoupled(ManagedWaypoint wp)
        {
            if (wp.IsCoupling && wp.TryResolveCoupleToCar(out Car car))
            {
                List<Car> consist = [.. _carService.EnumerateCoupled(wp.Locomotive)];
                if (consist.Contains(car))
                {
                    return true;
                }
            }
            return false;
        }

        public void AddWaypoint(BaseLocomotive loco, Location location, string coupleToCarId, bool isReplacing, bool isInsertingNext, QueuedPose pose = null)
        {
            Location clampedLocation = location.Clamped();
            bool isCoupling = coupleToCarId != null && coupleToCarId.Length > 0;
            string couplingLogSegment = isCoupling ? $"coupling to ${coupleToCarId}" : "no coupling";
            string actionName = "add";
            if (isReplacing) actionName = "replace";
            if (isInsertingNext) actionName = "insert next";
            ModLocator.Loader.Log($"Trying to {actionName} waypoint for loco {loco.Ident} to {clampedLocation} with {couplingLogSegment}");

            LocoWaypointState entry = ModStateManager.Shared.GetLocoWaypointState(loco.id);
            ManagedWaypoint waypoint = new ManagedWaypoint(loco, clampedLocation, coupleToCarId) { Pose = pose };
            _refuelService.CheckNearbyFuelLoaders(waypoint);

            if (isReplacing && entry.Waypoints.Count > 0)
            {
                // A new order for right now: the train goes, stopped before or not.
                entry.Paused = false;
                waypoint.StatusLabel = "Running to waypoint";
                if (entry.Waypoints[0].Id == entry.UnresolvedWaypoint?.Id)
                {
                    _waypointResolver.CleanupBeforeRemovingWaypoint(entry.UnresolvedWaypoint);
                    entry.UnresolvedWaypoint = waypoint;
                }
                entry.Waypoints[0] = waypoint;
                ModStateManager.Shared.SaveLocoWaypointState(loco.id, entry);
                ModLocator.Loader.LogDebug("Sending next waypoint from replacing waypoint");
                SendToFirstWaypoint(entry, _autoEngineerService.GetOrdersHelper(loco));
                ModLocator.Loader.LogDebug($"Replaced waypoint for {waypoint.Locomotive.Ident} to {waypoint.Location}");
                RestartCoroutine();
                return;
            }
            else if (isInsertingNext && entry.Waypoints.Count > 0)
            {
                entry.Waypoints.Insert(1, waypoint);
            }
            else
            {
                entry.Waypoints.Add(waypoint);
            }

            ModLocator.Loader.LogDebug($"Saving loco queue state after adding waypoint for loco id: {loco.id}");
            ModStateManager.Shared.SaveLocoWaypointState(loco.id, entry);
            ModLocator.Loader.Log($"Added waypoint for {waypoint.Locomotive.Ident} to {waypoint.Location}");
            TellIfPaused(entry, loco);
            RestartCoroutine();
        }

        public void InsertWaypoint(BaseLocomotive loco, Location location, string coupledToCarId, string beforeWaypointId, QueuedPose pose = null)
        {
            Location clampedLocation = location.Clamped();
            LocoWaypointState locoState = ModStateManager.Shared.GetLocoWaypointState(loco.id); ;
            // The pose picked with the insert goes with it, as for an added waypoint; without it an inserted waypoint went
            // out with no pose and the game chose the train's direction itself.
            ManagedWaypoint waypoint = new ManagedWaypoint(loco, clampedLocation, coupledToCarId) { Pose = pose };
            _refuelService.CheckNearbyFuelLoaders(waypoint);

            int beforeWaypointIndex = locoState.Waypoints?.FindIndex(w => w.Id == beforeWaypointId) ?? 0;
            if (beforeWaypointIndex < 0)
            {
                // The waypoint to insert before was resolved or removed meanwhile; put the new one first.
                ModLocator.Loader.LogDebug($"Waypoint {beforeWaypointId} to insert before no longer exists for {loco.Ident}; inserting at the front");
                beforeWaypointIndex = 0;
            }

            if (beforeWaypointIndex == 0)
            {
                waypoint.StatusLabel = "Running to waypoint";
            }

            string sentId = locoState.UnresolvedWaypoint?.Id;
            ModLocator.Loader.LogDebug($"Attempting to insert waypoint at {beforeWaypointIndex} for loco {waypoint.Locomotive.Ident} with existing waypoint list of {locoState.Waypoints.Count}");
            locoState.Waypoints.Insert(beforeWaypointIndex, waypoint);

            ModLocator.Loader.LogDebug($"Saving loco queue state after inserting waypoint for loco id: {loco.id}");
            ModStateManager.Shared.SaveLocoWaypointState(loco.id, locoState);
            ModLocator.Loader.Log($"Inserted waypoint for {waypoint.Locomotive.Ident} to {waypoint.Location} at index {beforeWaypointIndex}");
            TellIfPaused(locoState, loco);
            ResendIfFirstChanged(locoState, sentId);
            RestartCoroutine();
        }

        // The route's waypoints (all, or count of them from start; runs times over) copied to the end of the locomotive's
        // queue; returns how many were added. startSymbol: the train starts as this one, so a "Next number" that would start another
        // round (its own name again) is left out on the very last one.
        public int AddWaypointsFromRoute(BaseLocomotive loco, RouteDefinition route, int start = 0, int count = int.MaxValue, int runs = 1, string startSymbol = null)
        {
            if (loco == null || route == null) return 0;

            if (route.Waypoints == null || route.Waypoints.Count == 0) return 0;

            ModLocator.Loader.LogDebug($"Adding waypoints from {route.Name} to {loco.Ident} queue");

            var state = ModStateManager.Shared.GetLocoWaypointState(loco.id);

            int validWaypointsAdded = 0;
            List<ManagedWaypoint> toAdd = [.. route.Waypoints.Skip(start).Take(count)];
            foreach (var rw in Enumerable.Repeat(toAdd, runs).SelectMany(w => w))
            {
                if (rw.TryCopyForRoute(out ManagedWaypoint copy, loco: loco))
                {
                    state.Waypoints.Add(copy);
                    validWaypointsAdded++;
                }
                else
                {
                    ModLocator.Loader.LogDebug($"Failed to add waypoint {rw.Id} from route {route.Name} to {loco.Ident} queue");
                }
            }
            if (startSymbol != null && validWaypointsAdded > 0)
            {
                ManagedWaypoint last = state.Waypoints.Last();
                if (last.TimetableSymbol == TrainSymbol.NextNumber
                    && (string.IsNullOrEmpty(last.SymbolName) || last.SymbolName == SymbolCount.NameOf(startSymbol)))
                {
                    last.TimetableSymbol = null;
                }
            }
            ModLocator.Loader.LogDebug($"Saving loco queue state after adding waypoints from route id {route.Id} for loco id: {loco.id}");
            ModStateManager.Shared.SaveLocoWaypointState(loco.id, state);
            ModLocator.Loader.Log($"Added {validWaypointsAdded} waypoints for {loco.Ident} from route {route.Name}");
            RestartCoroutine();
            return validWaypointsAdded;
        }

        private void HandleLoopingRoutes()
        {
            try
            {
                TryHandleLoopingRoutes();
            }
            catch (Exception e)
            {
                throw new QueueTickException("Failed to handle looping routes", e);
            }
        }

        private void TryHandleLoopingRoutes()
        {
            // Copied, since assignments that no longer resolve are removed from the collection below.
            List<RouteAssignment> assignmentsToCheck = ModStateManager.Shared.RouteAssignments.Values.Where(ra => ra.Loop).ToList();

            foreach (var assignment in assignmentsToCheck)
            {
                LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(assignment.LocoId);
                if (state.Waypoints.Count == 0)
                {
                    if (TrainController.Shared.TryGetCarForId(assignment.LocoId, out Car loco) && loco is BaseLocomotive)
                    {
                        RouteDefinition route = RouteRegistry.GetById(assignment.RouteId);
                        if (route == null)
                        {
                            ModLocator.Loader.LogError($"Failed to find route matching id {assignment.RouteId}");
                            ModStateManager.Shared.RemoveRouteAssignment(assignment.LocoId);
                            continue;
                        }
                        AddWaypointsFromRoute((BaseLocomotive)loco, route);
                    }
                    else
                    {
                        ModLocator.Loader.LogError($"Failed to find loco matching id {assignment.LocoId}");
                        ModStateManager.Shared.RemoveRouteAssignment(assignment.LocoId);
                        continue;
                    }
                }
            }
        }

        public void RemoveWaypoint(ManagedWaypoint waypoint)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId);
            int index = state.Waypoints.FindIndex(w => w.Id == waypoint.Id);

            if (index < 0)
            {
                ModLocator.Loader.LogError($"Failed to find waypoint to remove by id {waypoint.Id}");
                return;
            }

            ManagedWaypoint waypointToRemove = state.Waypoints[index];

            if (waypointToRemove.Id == state.UnresolvedWaypoint?.Id)
            {
                state.UnresolvedWaypoint = null;
            }

            state.Waypoints.RemoveAt(index);

            ModLocator.Loader.LogDebug($"Saving loco queue state after removing waypoint {waypoint.Id} for loco id: {waypoint.LocomotiveId}");
            ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
        }

        // A waypoint deleted by the player (the waypoint window, the error dialog): if it was the one sent to the train,
        // the train is sent on to the next waypoint, or stopped when the queue is now empty.
        public void DeleteWaypoint(ManagedWaypoint waypoint)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId);
            string sentId = state.UnresolvedWaypoint?.Id;
            RemoveWaypoint(waypoint);
            ResendIfFirstChanged(ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId), sentId);
            RestartCoroutine();
        }

        // The waypoint sent to the train (UnresolvedWaypoint) must stay the queue's first. When a player's edit changes
        // the first waypoint (deleting the sent one, inserting or moving one in front of it), the train still had the
        // old order: it ran to the deleted waypoint, and arriving there resolved the new first waypoint, which it never
        // went to. So the new first waypoint is sent, or the order cleared when the queue is empty. Nothing changes
        // when nothing had been sent (the tick sends the first waypoint) or the sent one is still first.
        private void ResendIfFirstChanged(LocoWaypointState state, string sentId)
        {
            ManagedWaypoint first = state.Waypoints.FirstOrDefault();
            if (sentId == null || first?.Id == sentId)
            {
                return;
            }
            AutoEngineerOrdersHelper ordersHelper = _autoEngineerService.GetOrdersHelper(state.Locomotive);
            if (first == null || !_autoEngineerService.IsInWaypointMode(ordersHelper))
            {
                state.UnresolvedWaypoint = null;
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                if (first == null)
                {
                    _autoEngineerService.CancelActiveOrders(state.Locomotive);
                }
                return;
            }
            ModLocator.Loader.Log($"{state.Locomotive.Ident}: first waypoint changed, sending the train to {first.Location}");
            SendToFirstWaypoint(state, ordersHelper);
        }

        // The engineer panel's Stop: the train stops where it is and its queue waits, the waypoint it was on included,
        // until it's resumed (user, 2026-12-26; Stop used to delete the waypoint and send the train on to the next one).
        // Letting go of the sent waypoint clears the train's order, on the host (ModStateManager.HostHandleQueueDidChange).
        // False when there's no queue: then the game's own Stop is all there is to do.
        public bool PauseQueue(BaseLocomotive loco)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(loco.id);
            if (state.Waypoints.Count == 0)
            {
                return false;
            }
            if (!state.Paused)
            {
                // The sent copy carries what has happened so far (a refuel, a shove): the queue keeps it for the resume.
                int index = state.UnresolvedWaypoint == null ? -1 : state.Waypoints.FindIndex(w => w.Id == state.UnresolvedWaypoint.Id);
                if (index >= 0)
                {
                    state.Waypoints[index] = state.UnresolvedWaypoint;
                }
                state.UnresolvedWaypoint = null;
                state.Paused = true;
                ModLocator.Loader.Log($"{loco.Ident} stopped by the player: its queue of {state.Waypoints.Count} waypoint(s) is paused");
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
            }
            Toast.Present($"{loco.Ident} is stopping and its waypoint queue is paused. Resume it in the waypoint window.");
            return true;
        }

        // On from where it was stopped: the tick sends the first waypoint again.
        public void ResumeQueue(BaseLocomotive loco)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(loco.id);
            if (!state.Paused)
            {
                return;
            }
            ModLocator.Loader.Log($"{loco.Ident}: the player resumed its queue of {state.Waypoints.Count} waypoint(s)");
            state.Paused = false;
            ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
            RestartCoroutine();
        }

        private static void TellIfPaused(LocoWaypointState state, BaseLocomotive loco)
        {
            if (state.Paused)
            {
                Toast.Present($"{loco.Ident}'s waypoint queue is paused: the waypoint was added, and waits until you resume the queue in the waypoint window.");
            }
        }

        // A change made in the waypoint window (or the picker it starts). The window's copy can be older than the queue's
        // (ManagedWaypoint.KeepProgressOf): an option change keeps the queue's progress, a new mark starts the waypoint over.
        public void UpdateWaypointFromWindow(ManagedWaypoint waypoint)
        {
            ManagedWaypoint live = ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId)?.Waypoints?.Find(w => w.Id == waypoint.Id);
            if (live != null && !ReferenceEquals(live, waypoint) && !waypoint.ProgressRestarted)
            {
                waypoint.KeepProgressOf(live);
            }
            waypoint.ProgressRestarted = false;
            UpdateWaypoint(waypoint);
        }

        public void UpdateWaypoint(ManagedWaypoint waypoint)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId);

            int index = state.Waypoints.FindIndex(w => w.Id == waypoint.Id);

            if (index < 0)
            {
                ModLocator.Loader.LogError($"Failed to find waypoint to update by id {waypoint.Id}");
                return;
            }

            state.Waypoints[index] = waypoint;

            // The unresolved waypoint is the one already sent to the train. Changing a waypoint that hasn't been sent
            // yet (its options set before the auto engineer was put in waypoint mode, say) marked it as sent: the next
            // tick found no waypoint order, took the train to have arrived, and resolved it where the train stood. Only the sent waypoint's own copy is refreshed.
            if (state.UnresolvedWaypoint != null && state.UnresolvedWaypoint.Id == waypoint.Id)
            {
                state.UnresolvedWaypoint = waypoint;
            }

            ModLocator.Loader.LogDebug($"Saving loco queue state after updating waypoint {waypoint.Id} for loco id: {waypoint.LocomotiveId}");
            ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
        }

        // Clears a waypoint's errors so the queue picks it up again: its remaining orders run again with the waypoint's
        // current settings (change them first if the error came from a setting).
        public void ResumeWaypoint(ManagedWaypoint waypoint)
        {
            ModLocator.Loader.Log($"Resuming the waypoint for {waypoint.Locomotive.Ident} after {waypoint.Errors.Count} error(s)");
            // The train stopped short of the waypoint (wrong track or coupling ends): send it there again.
            // A shove clear that failed cancelled the order (ShoveClear): send the waypoint again too.
            bool resend = waypoint.Errors.Any(e => e.ErrorType == PatchWaypointMismatch.ErrorType || e.ErrorType == ShoveClear.ErrorType);
            waypoint.Errors = [];
            waypoint.StatusLabel = "Running to waypoint";
            UpdateWaypoint(waypoint);
            ResumeQueue(waypoint.Locomotive);
            if (resend)
            {
                LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId);
                if (state.Waypoints.FirstOrDefault()?.Id == waypoint.Id)
                {
                    SendToFirstWaypoint(state);
                }
            }
        }

        public void ReorderWaypoint(ManagedWaypoint waypoint, int newIndex)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId);
            int oldIndex = state.Waypoints.FindIndex(w => w.Id == waypoint.Id);
            if (oldIndex < 0) return;

            state.Waypoints.RemoveAt(oldIndex);

            if (newIndex > oldIndex)
            {
                newIndex--; // the actual index could have shifted due to the removal
            }

            string sentId = state.UnresolvedWaypoint?.Id;
            state.Waypoints.Insert(newIndex, waypoint);

            ModLocator.Loader.LogDebug($"Saving loco queue state after reordering waypoint {waypoint.Id} for loco id: {waypoint.LocomotiveId}");
            ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
            ResendIfFirstChanged(state, sentId);
        }

        public void RerouteCurrentWaypoint(string locoId)
        {
            StateManager.ApplyLocal(new AutoEngineerWaypointRerouteRequest(locoId));
        }

        public void RefreshCurrentWaypoint(BaseLocomotive locomotive, AutoEngineerOrdersHelper ordersHelper)
        {
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(locomotive.id);
            if (state.Waypoints.Count > 0)
            {
                ModLocator.Loader.Log($"Resetting current waypoint as active");
                SendToFirstWaypoint(state, ordersHelper);
            }
        }

        public bool TryGetActiveWaypointFor(BaseLocomotive loco, out ManagedWaypoint waypoint)
        {
            waypoint = null;

            if (loco == null)
                return false;

            // Find the LocoWaypointState for this locomotive
            LocoWaypointState state = ModStateManager.Shared.GetLocoWaypointState(loco.id);

            // The "active" waypoint is the unresolved one if present, otherwise the first in the list
            var active = state.UnresolvedWaypoint ?? state.Waypoints.FirstOrDefault();
            if (active == null)
                return false;

            waypoint = active;
            return true;
        }

        internal void SendToFirstWaypoint(LocoWaypointState state)
        {
            SendToFirstWaypoint(state, _autoEngineerService.GetOrdersHelper(state.Locomotive));
        }

        private void SendToFirstWaypoint(LocoWaypointState state, AutoEngineerOrdersHelper ordersHelper)
        {
            state = ModStateManager.Shared.GetLocoWaypointState(state.LocomotiveId);
            if (state.Waypoints.Count == 0 || state.Paused) return;

            // Called by the player's changes as well as by the tick: an order that can't be made holds this queue with the
            // error, wherever it was sent from.
            try
            {
                SendFirst(state, ordersHelper);
            }
            catch (Exception e)
            {
                _autoEngineerService.CancelActiveOrders(state.Locomotive);   // (not on to where it was going before)
                HoldAfterError(state, e);
            }
        }

        private void SendFirst(LocoWaypointState state, AutoEngineerOrdersHelper ordersHelper)
        {

            ManagedWaypoint waypoint = state.Waypoints.First();
            waypoint.StatusLabel = "Running to waypoint";

            state.UnresolvedWaypoint = waypoint;

            if (IsCouplingTargetAlreadyInTrain(waypoint, out Car coupledCar))
            {
                // Otherwise the waypoint counts as coupled at once, and any post-coupling cut is
                // calculated from a car in the middle of the train
                _autoEngineerService.CancelActiveOrders(state.Locomotive);
                var error = new CouplingException($"{waypoint.Locomotive.Ident} can't couple to {coupledCar.Ident} because it's already in {waypoint.Locomotive.Ident}'s train, probably picked up by an earlier waypoint. Delete this waypoint and add one without coupling, or couple to a different car.", waypoint);
                _waypointResolver.HandleProcessingError("Coupling", error, waypoint);
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                return;
            }

            // A refuel waypoint whose loader the train already stands over (the second of two refuels, coal then water) is
            // lined up from where the train stands: sent to the waypoint first, the auto engineer ran the whole train out a
            // length and back to arrive on the mark before the slot was lined up.
            if (waypoint.WillRefuel && !waypoint.CurrentlyRefueling && !waypoint.HasAnyCouplingOrders
                && _refuelService.LoaderAlongsideTrain(waypoint))
            {
                ModLocator.Loader.Log($"{state.Locomotive?.Ident}: the {waypoint.RefuelLoadId} loader is already alongside the train; lining up from where it stands");
                _refuelService.OrderToRefuel(waypoint, ordersHelper, out _);
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                return;
            }

            // Easing off the car it couples to (a reload, or the order sent again): the pull-away's own order.
            if (_pullAway.Resend(waypoint, ordersHelper))
            {
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                return;
            }

            // Shoving cars clear of a turn-back (a reload, or the order sent again): the shove's own order for its stage.
            if (waypoint.Progress.ShoveStage != ShoveStage.None)
            {
                _shoveClear.Resend(waypoint, ordersHelper);
                // The car gone meanwhile: the shove is dropped, and the waypoint goes out as usual below.
                if (waypoint.Progress.ShoveStage != ShoveStage.None)
                {
                    ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                    return;
                }
            }

            // Closing up to cars in the way (a reload, or the order sent again): the coupling order to that car again.
            if (!string.IsNullOrEmpty(waypoint.Progress.ClosingUpToCarId) && !waypoint.Progress.ClosingUpUncoupled
                && TrainController.Shared.TryGetCarForId(waypoint.Progress.ClosingUpToCarId, out Car closeUpCar))
            {
                ModLocator.Loader.Log($"Sending next waypoint for {state.Locomotive?.Ident} to close up to {closeUpCar.Ident}");
                _autoEngineerService.SendToCouple(ordersHelper, waypoint.Location, closeUpCar, (Car.LogicalEnd)waypoint.Progress.ClosingUpEnd);
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                return;
            }

            // A waypoint on a car the train stands up against: ease off it first (PullAwayToCouple), then the waypoint goes
            // out again as below. Posed or not: either way the engineer only pushed against the car, or didn't move at all.
            if (!string.IsNullOrEmpty(waypoint.CoupleToCarId) && waypoint.TryResolveCoupleToCar(out Car againstCar)
                && _pullAway.TryStart(waypoint, ordersHelper, againstCar, _carService.ClosestLogicalEndTo(againstCar, waypoint.Location), null))
            {
                ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
                return;
            }

            // The pose picked for the waypoint (how the train stands) goes out with the order. For couple to nearest only its
            // side: the coupling order replaces the waypoint once the car is found, and the picked end on the mark could send
            // the engineer backing out and in again (user, 2026-11-27); the side says which side of the cars to come in
            // from, around them to their far end (user, 2026-12-11). The picker still draws the train with the whole pose.
            QueuedPose pose = waypoint.WillSeekNearestCoupling ? waypoint.Pose?.SideOnly() : waypoint.Pose;
            // A waypoint on a car goes out as the game's coupling order to the car's nearer end (the train placed against
            // that coupler), as the picker made it: 2026.1's planner doesn't route a plain waypoint that only names the car
            // (it kept rebuilding "not on current route" and never set off). A pose the player picked is sent as picked.
            if (!string.IsNullOrEmpty(waypoint.CoupleToCarId) && (pose == null || !pose.IsPosed) && waypoint.TryResolveCoupleToCar(out Car coupleToCar))
            {
                Car.LogicalEnd end = _carService.ClosestLogicalEndTo(coupleToCar, waypoint.Location);
                ModLocator.Loader.Log($"Sending next waypoint for {state.Locomotive?.Ident} to couple to {coupleToCar.Ident} (end {end})");
                _autoEngineerService.SendToCouple(ordersHelper, waypoint.Location, coupleToCar, end, waypoint.Pose);
                // The order marks the coupler where the car stands now; keep the waypoint on it, or the "first waypoint
                // adjusted" check (ModStateManager) would see a different mark and send it again on every update.
                string sent = ordersHelper.Orders.Waypoint?.LocationString;
                if (sent != null && !AutoEngineerService.SameMark(sent, waypoint.LocationString))
                {
                    waypoint.OverwriteLocation(Graph.Shared.ResolveLocationString(sent));
                }
            }
            else
            {
                string poseText = pose == null || pose.IsEmpty ? "no pose" : $"pose end {pose.ArrivingEndFor(state.Locomotive)}{(pose.FrontOnMark.HasValue ? (pose.FrontOnMark.Value ? " (front)" : " (back)") : "")} side {pose.BodyToward} length {pose.BodyLength:0} m, {(pose.Turns?.Length ?? 0) / 3} turn(s)";
                ModLocator.Loader.Log($"Sending next waypoint for {state.Locomotive?.Ident} to {waypoint.Location} ({poseText})");
                _autoEngineerService.SendToWaypoint(ordersHelper, waypoint.Location, waypoint.CoupleToCarId, pose);
            }

            ModStateManager.Shared.SaveLocoWaypointState(state.LocomotiveId, state);
        }

        internal void RestartCoroutine()
        {
            if (Multiplayer.IsHost)
            {
                if (_coroutine == null)
                {
                    ModLocator.Loader.LogDebug($"Starting waypoint coroutine");
                    _coroutine = StartCoroutine(Ticker());
                }
                else
                {
                    ModLocator.Loader.LogDebug($"Restarting waypoint coroutine");
                    StopCoroutine(_coroutine);
                    _coroutine = StartCoroutine(Ticker());
                }
            }
        }
    }

}
