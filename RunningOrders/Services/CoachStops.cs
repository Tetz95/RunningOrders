using Game;
using Game.Messages;
using Game.State;
using Model;
using Model.Ops;
using Model.Ops.Timetable;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RunningOrders.Services
{
    // The stops of coaches with Auto Dest on, after a waypoint changed the train's timetable symbol. The game sets them
    // again only for a coach that has stood at a station for 10 seconds (PassengerStop.CheckForCars) or when the player
    // ticks the box. A symbol changed anywhere else, or just before leaving, left the coaches with the old train's stops
    // until the next station, and a late train could run past that one: the engineer stops after the departure time only
    // where a coach has the station checked.
    internal static class CoachStops
    {
        // Sets the stops of every coach in the locomotive's train that follows this crew's symbol and has Auto Dest on.
        // A coach that fails is logged and left as it was; the train goes on.
        internal static void Update(Car locomotive, string crewId, string symbol)
        {
            TimetableController controller = TimetableController.Shared;
            // No symbol, or one that's no longer in the timetable: the game leaves the stops alone too.
            if (locomotive == null || string.IsNullOrEmpty(symbol) || controller == null
                || !controller.TryGetTrainForSymbol(symbol, out Timetable.Train train))
            {
                return;
            }

            List<Car> coaches = [.. locomotive.EnumerateCoupled().Where(c => c.IsPassengerCar())];
            if (coaches.Count == 0)
            {
                return;
            }
            string here = StationCode(coaches);
            HashSet<string> codes = StationsFor(controller.Current, train, here, TimeWeather.Now);
            if (codes == null)
            {
                return;
            }
            HashSet<string> stops = [];
            foreach (string code in codes)
            {
                if (controller.TryGetPassengerStop(code, out PassengerStop stop))
                {
                    stops.Add(stop.identifier);
                }
            }

            int set = 0, already = 0, otherCrew = 0;
            foreach (Car coach in coaches)
            {
                try
                {
                    PassengerMarker? marker = coach.GetPassengerMarker();
                    if (marker is not { AutoDestinationsFromTimetable: true })
                    {
                        continue;
                    }
                    // A coach with a crew of its own follows that crew's symbol.
                    if (!coach.TryGetTimetableTrainCrewId(out string coachCrewId) || coachCrewId != crewId)
                    {
                        otherCrew++;
                        continue;
                    }
                    if (stops.SetEquals(marker.Value.Destinations))
                    {
                        already++;
                        continue;
                    }
                    StateManager.ApplyLocal(new SetPassengerDestinations(coach.id, [.. stops]));
                    set++;
                }
                catch (Exception e)
                {
                    ModLocator.Loader.LogError($"[Timetable] stops of {coach.DisplayName} for {symbol}: {e}");
                }
            }
            if (set + already + otherCrew > 0)
            {
                ModLocator.Loader.Log($"[Timetable] {locomotive.Ident}: Auto Dest stops for {symbol} at {here ?? "no station"}: "
                    + $"{string.Join(", ", codes)}; {set} coach(es) set, {already} already right"
                    + (otherCrew > 0 ? $", {otherCrew} on another crew left alone" : ""));
            }
        }

        // The station codes a coach of this train should have checked; null for a freight train (no passenger stops).
        private static HashSet<string> StationsFor(Timetable timetable, Timetable.Train train, string here, GameDateTime now)
        {
            if (!TryStart(train, here, out string start, out bool stillToServe))
            {
                return null;
            }
            HashSet<string> stations = PassengerStopTimetableLogic.GetDestinationsForTimetableTrain(timetable, train, start, now);
            if (stillToServe)
            {
                stations.Add(start);
            }
            return stations;
        }

        // Which station the game is asked for the stops from, and whether that one is a stop too. Standing at one of the
        // train's stations: from there on. Anywhere else the game would go by the clock and leave out stations whose
        // departure time has passed, which a train running late still has to serve, so the whole schedule is taken from
        // its first station; the game sorts out the ones behind the train at the next stop.
        internal static bool TryStart(Timetable.Train train, string here, out string start, out bool stillToServe)
        {
            start = null;
            stillToServe = false;
            if (train.TrainType != Timetable.TrainType.Passenger || train.Entries.Count == 0)
            {
                return false;
            }
            stillToServe = here == null || !train.Entries.Any(e => e.Station == here);
            start = stillToServe ? train.Entries[0].Station : here;
            return true;
        }

        // The station one of the coaches stands at (the game counts the whole cut as being there), null away from stations.
        // Unlike the game's own check it doesn't wait until the coach has stood for 10 seconds.
        private static string StationCode(List<Car> coaches)
        {
            HashSet<string> ids = [.. coaches.Select(c => c.id)];
            List<Car> onSpan = [];
            foreach (PassengerStop stop in PassengerStop.FindAll())
            {
                if (!stop.IsEnabledReachable || string.IsNullOrEmpty(stop.timetableCode))
                {
                    continue;
                }
                foreach (Track.TrackSpan span in stop.TrackSpans)
                {
                    onSpan.Clear();
                    TrainController.Shared.GetCarsOnSpan(span, onSpan);
                    if (onSpan.Any(c => ids.Contains(c.id)))
                    {
                        return stop.timetableCode;
                    }
                }
            }
            return null;
        }
    }
}
