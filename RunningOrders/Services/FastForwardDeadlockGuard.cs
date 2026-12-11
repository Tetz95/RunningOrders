using System.Collections.Generic;
using Game;
using Game.Messages;
using HarmonyLib;
using Model;
using Model.AI;
using RunningOrders.Model;
using UI;

namespace RunningOrders.Services
{
    // The game's Fast Forward stops with "Deadlock Detected" once every train it watches (waypoint orders with a waypoint
    // and a speed) has stood for 30 game seconds without car activity (BaseLocomotive.IsDeadlocked). It never asks why
    // they stand, and at Fast Forward's time scale 30 game seconds pass in a moment. Two waits that end by themselves are
    // kept from counting by noting activity on the watched trains (Car.NoteActivity feeds only that check, and the crew
    // wages of MoW work cars, which locomotives aren't):
    // - a watched train charging its brake line before it starts, as after a pick-up;
    // - a Running Orders train working through a waypoint's short steps (closing up, coupling, refuelling, the cut): it
    //   has no waypoint of its own then, so Fast Forward doesn't watch it, but a train held by it does wait for it.
    // - a Running Orders train in a timed wait, which PatchFastForwardEligibility adds to the watched trains: until the
    //   wait ends (Fast Forward stops just before then, as before an arrival).
    // Waits until no car is spotted and the fire steps can run for hours and still count. The first two reasons count
    // for at most MaxGameSeconds (a brake line that never charges, a step that never ends), so a real deadlock still
    // stops Fast Forward.
    internal static class FastForwardDeadlockGuard
    {
        private const double MaxGameSeconds = 600;

        // A reason that hasn't been seen for this long has ended; seen again, it starts over.
        private const double GapGameSeconds = 5;

        // A timed wait counts this long past its end, while the queue tick ends it.
        private const double WaitEndSlackGameSeconds = 60;

        private static readonly AccessTools.FieldRef<FastForwardSession, List<BaseLocomotive>> WatchedRef =
            ModLifecycle.Reflect("FastForwardDeadlockGuard.WatchedRef",
                () => AccessTools.FieldRefAccess<FastForwardSession, List<BaseLocomotive>>("_waypointLocomotives"));

        private struct Seen
        {
            public string Key;
            public double Since;
            public double Last;
        }

        // Per locomotive id: the reason it was last kept active for, since when and when last seen.
        private static readonly Dictionary<string, Seen> SeenById = new Dictionary<string, Seen>();

        private const string BrakesKey = "brakes";

        // Called on each queue tick (game time), after the queues are updated.
        public static void Tick(IReadOnlyDictionary<string, LocoWaypointState> states)
        {
            FastForwardSession session = WatchedRef == null || !ModLocator.Settings.FastForwardThroughWaits
                ? null : FastForwardStopper.RunningSession();
            if (session == null)
            {
                SeenById.Clear();
                return;
            }
            List<BaseLocomotive> watched = WatchedRef(session);
            if (watched == null || watched.Count == 0)
            {
                return;
            }

            double now = TimeWeather.Now.TotalSeconds;

            bool working = false;
            foreach (LocoWaypointState entry in states.Values)
            {
                ManagedWaypoint wp = entry.UnresolvedWaypoint;
                if (wp == null || !IsShortStep(wp.Progress.Step) || wp.Errors.Count > 0)
                {
                    continue;
                }
                BaseLocomotive loco = entry.Locomotive;
                if (loco == null)
                {
                    continue;
                }
                Orders orders = new AutoEngineerPersistence(loco.KeyValueObject).Orders;
                if (orders.Mode == AutoEngineerMode.Waypoint && !orders.Waypoint.HasValue
                    && Within(loco.id, wp.Id + ":" + wp.Progress.Step, now))
                {
                    working = true;
                }
            }

            for (int i = 0; i < watched.Count; i++)
            {
                BaseLocomotive loco = watched[i];
                if (loco == null)
                {
                    continue;
                }
                if (working || InTimedWait(states, loco, now) || (ChargingBrakes(loco) && Within(loco.id, BrakesKey, now)))
                {
                    loco.NoteActivity();
                }
            }
        }

        // The steps a waypoint passes through in seconds or minutes once the train is there.
        private static bool IsShortStep(WaypointStep step)
        {
            switch (step)
            {
                case WaypointStep.Start:
                case WaypointStep.CloseUp:
                case WaypointStep.Couple:
                case WaypointStep.Refuel:
                case WaypointStep.Halt:
                case WaypointStep.WorkCars:
                case WaypointStep.Cut:
                case WaypointStep.Speed:
                    return true;
                default:
                    return false;
            }
        }

        private static bool InTimedWait(IReadOnlyDictionary<string, LocoWaypointState> states, BaseLocomotive loco, double now) =>
            states.TryGetValue(loco.id, out LocoWaypointState entry)
            && FastForwardWaits.TryTimedWait(entry, out _, out double end)
            && now < end + WaitEndSlackGameSeconds;

        private static bool ChargingBrakes(BaseLocomotive loco)
        {
            AutoEngineerPlanner planner = loco.AutoEngineerPlanner;
            AutoEngineer engineer = planner == null ? null : planner.GetComponent<AutoEngineer>();
            return engineer != null && engineer.WaitingForBrakes;
        }

        // True while this locomotive has been held for this reason for less than MaxGameSeconds.
        private static bool Within(string locoId, string key, double now)
        {
            if (!SeenById.TryGetValue(locoId, out Seen seen) || seen.Key != key || now - seen.Last > GapGameSeconds)
            {
                seen = new Seen { Key = key, Since = now };
            }
            seen.Last = now;
            SeenById[locoId] = seen;
            return now - seen.Since < MaxGameSeconds;
        }
    }
}
