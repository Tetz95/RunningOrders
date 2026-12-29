using Game.Messages;
using Game.State;
using Model;
using Model.Ops.Timetable;
using Network;
using RunningOrders.Model;
using RunningOrders.State;
using System;

namespace RunningOrders.Services
{
    // The timetable symbol of a locomotive's crew, as waypoints and scheduled routes change it. Host only.
    internal static class TrainSymbol
    {
        // "Next number" in a waypoint's symbol choice. (Symbols in a timetable are capitals, digits and dashes.)
        internal const string NextNumber = "next-train-number";
        // "Same number, other name": the way back of a train that has a name for each direction.
        internal const string SameNumber = "same-train-number";

        internal static bool GoesByNumber(string choice) => choice == NextNumber || choice == SameNumber;

        internal static bool InTimetable(string symbol) =>
            TimetableController.Shared != null && !string.IsNullOrEmpty(symbol) && TimetableController.Shared.TryGetTrainForSymbol(symbol, out _);

        internal static bool TryGetCrew(Car locomotive, out TrainCrew crew)
        {
            crew = null;
            return locomotive != null && StateManager.Shared.PlayersManager.TrainCrewForId(locomotive.trainCrewId, out crew);
        }

        // The symbol (null: none) for the locomotive's crew, and the stops of its coaches with Auto Dest on.
        internal static void Set(Car locomotive, string crewId, string symbol)
        {
            StateManager.ApplyLocal(new RequestSetTrainCrewTimetableSymbol(crewId, symbol));
            ModLocator.Loader.Log($"[Timetable] {symbol ?? "None"} for {locomotive.Ident}");
            try
            {
                CoachStops.Update(locomotive, crewId, symbol);
            }
            catch (Exception e)
            {
                // The symbol is changed; the game sets the stops itself at the next station.
                ModLocator.Loader.LogError($"[Timetable] Auto Dest stops for {locomotive.Ident}: {e}");
            }
        }

        // The next train number, or the same number under another name, from the crew's symbol. When that can't be done the
        // queue holds with the error, as the train would run the next trip under the wrong symbol. With nothing after this
        // waypoint there is no trip to hold, and the train just keeps its symbol.
        internal static void ChangeByNumber(ManagedWaypoint waypoint)
        {
            bool same = waypoint.TimetableSymbol == SameNumber;
            Car locomotive = waypoint.Locomotive;
            string problem;
            if (!TryGetCrew(locomotive, out TrainCrew crew))
            {
                problem = $"{locomotive.Ident} has no crew, so it has no train number to go by. Give it a crew and a timetable symbol";
            }
            else if (string.IsNullOrEmpty(crew.TimetableSymbol))
            {
                problem = $"{locomotive.Ident} has no timetable symbol to take the number from. Give its crew one";
            }
            else if (same && string.IsNullOrEmpty(waypoint.SymbolName))
            {
                problem = $"{locomotive.Ident} should keep its number under another name, but no name is chosen. Choose one under \"Train name\" on this waypoint";
            }
            else if (!SymbolCount.TryNext(crew.TimetableSymbol, same ? 0 : Math.Max(1, waypoint.SymbolStep), waypoint.SymbolName, out string next))
            {
                problem = $"{locomotive.Ident}'s symbol {crew.TimetableSymbol} has no number in it. Give its crew one that has";
            }
            else if (!InTimetable(next))
            {
                problem = $"{locomotive.Ident} runs as {crew.TimetableSymbol} and should become {next}, which isn't in the timetable. Add {next} to the timetable";
            }
            else
            {
                Set(locomotive, crew.Id, next);
                return;
            }

            if (!MoreToRun(waypoint))
            {
                ModLocator.Loader.Log($"[Timetable] last waypoint, symbol kept: {problem}");
                return;
            }
            throw new TimetableSymbolException(problem + ", or change \"Then change symbol\" on this waypoint, then resume.", waypoint);
        }

        private static bool MoreToRun(ManagedWaypoint waypoint) =>
            ModStateManager.Shared.GetLocoWaypointState(waypoint.LocomotiveId).Waypoints.Count > 1
            || RouteAssignmentRegistry.Get(waypoint.LocomotiveId).loop;
    }
}
