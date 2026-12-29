namespace RunningOrders.Model
{
    // The train can't take the symbol the waypoint gives it ("Next number"): the queue holds until the player deals with it.
    internal class TimetableSymbolException : WaypointProcessingException
    {
        internal const string ErrorType = "Timetable symbol";

        public TimetableSymbolException(string message, ManagedWaypoint waypoint) : base(message, waypoint) { }
    }
}
