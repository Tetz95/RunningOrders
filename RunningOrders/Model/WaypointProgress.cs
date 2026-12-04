using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Collections.Generic;

namespace RunningOrders.Model
{
    // What has happened to a waypoint since it was sent. Saved with the queue so a reload resumes where the train was;
    // a copy (routes) or a re-pick starts with a fresh one.
    public class WaypointProgress
    {
        // The step the waypoint has reached since the train got there (WaypointResolver).
        [JsonConverter(typeof(StringEnumConverter))]
        public WaypointStep Step { get; set; } = WaypointStep.Start;

        // The mark actually sent to the auto engineer when the run moved it (the found car's coupler, a refuel spot, the
        // coupler a coupling pick snapped to); null while it is the order's mark.
        public string Mark { get; set; }

        // The run decided the train must stop here (a coupling or refuel found on the way), whatever the order said.
        public bool MustStop { get; set; }

        // Coupling: the search has run, and the car it (or the run) settled on.
        public bool SearchDone { get; set; }
        public string CouplingCarId { get; set; }
        public bool CurrentlyCouplingNearby { get; set; }
        public bool CurrentlyCouplingSpecificCar { get; set; }
        public bool HasResolvedBrakeSystemOnCouple { get; set; }

        public bool CurrentlyWaitingBeforeCutting { get; set; }

        // Held short of the mark by cars standing in the way: the train was sent to couple to the nearest of them (closing
        // up, as a crew shoves up to cars already on the track), and is parted from it again at that joint before the
        // waypoint's own orders run. The car, the end of it the train couples to, and whether the joint was opened.
        public string ClosingUpToCarId { get; set; }
        public int ClosingUpEnd { get; set; }
        public bool ClosingUpUncoupled { get; set; }

        // Shoving clear (ShoveClear): cars standing beyond a switch the train has to clear before it turns back are shoved
        // about half a car length along. The car coupled to, its end toward the train, the stage, the mark the shove was
        // sent to, and the cars already shoved for this waypoint (once each).
        [JsonConverter(typeof(StringEnumConverter))]
        public ShoveStage ShoveStage { get; set; } = ShoveStage.None;
        public string ShovingCarId { get; set; }
        public int ShovingEnd { get; set; }
        public string ShoveMark { get; set; }
        public List<string> ShovedCarIds { get; set; } = [];
        // The engineer's max speed when the shove started: a stall sets it to 0 (the game's "Stalled"), put back after.
        public int SpeedBeforeShove { get; set; }

        // Pulling away to couple (PullAwayToCouple): the train stood up against the car it couples to and was sent a few
        // metres off first. The mark it was sent to, the car and its end, the coupling order's mark, and the cars already
        // pulled away from for this waypoint (once each).
        public string PullAwayMark { get; set; }
        public string PullAwayCarId { get; set; }
        public int PullAwayEnd { get; set; }
        public string PullAwayCoupleMark { get; set; }
        public List<string> PulledAwayFromCarIds { get; set; } = [];

        public bool CurrentlyRefueling { get; set; }
        public bool RefuelDone { get; set; }
        public List<string> RefuelLocoIdsQueue { get; set; } = [];
        public bool RepositioningToRetryRefuel { get; set; }
        public bool RefuelLoaderAnimated { get; set; }
        public float RefuelMaxCapacity { get; set; }
        public int MaxSpeedAfterRefueling { get; set; }

        public bool CurrentlyWaiting { get; set; }
        public bool WaitDone { get; set; }
        public bool WaitingWasSkipped { get; set; }
        public double WaitUntilGameTotalSeconds { get; set; }

        // Realistic Steam and Fuel Use: the fire was banked or let go out here; the relight was asked for (game seconds);
        // the player let the train go before RFU said it had steam.
        public bool FireDownSent { get; set; }
        public bool FireUpSent { get; set; }
        public double FireUpSentAt { get; set; }
        public bool SteamWaitSkipped { get; set; }
        // The order's max speed when the fire was banked or let go out (0 if unknown): the game's engineer sets it to
        // 0 when the engine can't move ("No fuel", which RFU shows as "Not enough steam"), and nothing sets it back.
        public int SpeedBeforeFire { get; set; }
        // The last waypoint holds with the fire down until another waypoint is queued.
        public bool HoldingForNext { get; set; }

        public string StatusLabel { get; set; } = "Inactive";
        public List<WaypointError> Errors { get; set; } = [];
    }

    public enum ShoveStage
    {
        None,
        Coupling,
        Shoving,
        Uncoupling,
    }
}
