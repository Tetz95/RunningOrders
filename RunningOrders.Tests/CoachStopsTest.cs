using Model.Ops.Timetable;
using RunningOrders.Services;

namespace RunningOrders.Tests
{
    // From which station a coach's stops are taken when a waypoint changes the symbol. What the game makes of it (the
    // stations after that one, transfers) can't run here: its code needs a newer runtime than the tests have.
    public class CoachStopsTest
    {
        private static Timetable.Train Train(string stations, Timetable.TrainType type) =>
            new("1", Timetable.Direction.West, Timetable.TrainClass.First, type,
                [.. stations.Split(' ').Where(s => s.Length > 0).Select((s, i) =>
                    new Timetable.Entry(s, TimetableTime.Absolute(360 + i * 60), new List<string>()))]);

        [Theory]
        [InlineData("A", "A", false)]   // at its first station
        [InlineData("C", "C", false)]   // taking over part way
        [InlineData("D", "D", false)]   // at its last station: nothing after it
        [InlineData(null, "A", true)]   // away from stations: the whole schedule, the first station included
        [InlineData("X", "A", true)]    // at a station this train doesn't serve
        public void StartsFromWhereTheTrainIs(string? here, string start, bool stillToServe)
        {
            Assert.True(CoachStops.TryStart(Train("A B C D", Timetable.TrainType.Passenger), here!, out string from, out bool serve));
            Assert.Equal((start, stillToServe), (from, serve));
        }

        [Fact]
        public void FreightTrain_HasNoStops() => Assert.False(CoachStops.TryStart(Train("A B", Timetable.TrainType.Freight), null!, out _, out _));

        [Fact]
        public void TrainWithoutStations_HasNoStops() => Assert.False(CoachStops.TryStart(Train("", Timetable.TrainType.Passenger), null!, out _, out _));
    }
}
