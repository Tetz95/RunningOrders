using Game.Messages;
using Model;
using Model.AI;
using RunningOrders.Model;

namespace RunningOrders.Services
{
    // A Running Orders train waiting for a duration or until a time of day: the game has no waypoint on it then, so its
    // Fast Forward doesn't count it (PatchFastForwardEligibility adds it) and would take it for deadlocked
    // (FastForwardDeadlockGuard keeps it active until the wait ends). Waits until no car is spotted have no end time and
    // aren't counted.
    internal static class FastForwardWaits
    {
        public static bool TryTimedWait(LocoWaypointState entry, out BaseLocomotive locomotive, out double endGameSeconds)
        {
            locomotive = null;
            endGameSeconds = 0;
            ManagedWaypoint wp = entry?.UnresolvedWaypoint;
            if (wp == null || wp.Progress.Step != WaypointStep.Wait || !wp.CurrentlyWaiting
                || wp.WaitMode == ManagedWaypoint.WaitType.CarsNotSpotted || wp.Errors.Count > 0)
            {
                return false;
            }
            // Not entry.Locomotive: that logs when the car is gone, and this runs every frame during Fast Forward.
            if (TrainController.Shared == null || !TrainController.Shared.TryGetCarForId(entry.LocomotiveId, out Car car)
                || car is not BaseLocomotive loco || loco.IsInBardo || IsMuTrailing(loco))
            {
                return false;
            }
            Orders orders = new AutoEngineerPersistence(loco.KeyValueObject).Orders;
            if (orders.Mode != AutoEngineerMode.Waypoint || orders.Waypoint.HasValue)
            {
                return false;
            }
            locomotive = loco;
            endGameSeconds = wp.WaitUntilGameTotalSeconds;
            return true;
        }

        // The game's own test (BaseLocomotive.IsMuEnabled is internal): a unit run from another's cab isn't counted.
        private static bool IsMuTrailing(BaseLocomotive loco) =>
            loco.KeyValueObject[PropertyChange.KeyForControl(PropertyChange.Control.Mu)].BoolValue;
    }
}
