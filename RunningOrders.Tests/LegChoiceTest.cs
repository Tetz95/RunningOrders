using RunningOrders.Services;
using Track;

namespace RunningOrders.Tests
{
    // Which way a train lies at its waypoint (LegChoice), on plain distances and car counts.
    public class LegChoiceTest
    {
        private const int CarCost = 5000;

        private static int Best(float?[] distances, int[] cars, params int[] picked) =>
            BestTurning(distances, [.. distances.Select(_ => 0)], cars, picked);

        private static int BestTurning(float?[] distances, int[] turnBacks, int[] cars, params int[] picked) =>
            LegChoice.Best(distances, turnBacks, cars, CarCost, [.. distances.Select((_, i) => picked.Contains(i))]);

        [Fact]
        public void Shortest() => Assert.Equal(1, Best([300f, 200f], [0, 0]));

        [Fact]
        public void NotThroughAParkedCar() => Assert.Equal(0, Best([300f, 200f], [0, 1]));

        [Fact]
        public void NotThroughAParkedCar_Picked() => Assert.Equal(0, Best([300f, 200f], [0, 1], 0));

        [Fact]
        public void FewestCarsWhenAllAreBlocked() => Assert.Equal(1, Best([200f, 300f], [3, 1]));

        // The train came in on the other leg: getting onto the picked one means running past the switch and back.
        [Fact]
        public void PickedGivenUpWhenClearlyLonger() => Assert.Equal(1, Best([280f, 200f], [0, 0], 0));

        [Fact]
        public void PickedKeptWhenAboutAsLong() => Assert.Equal(0, Best([220f, 200f], [0, 0], 0));

        // A short train, the mark about its length past the switch: past the switch and back onto the picked leg is 8 m more.
        [Fact]
        public void PickedGivenUpWhenItTurnsBack() => Assert.Equal(1, BestTurning([187f, 179f], [1, 0], [0, 0], 0));

        [Fact]
        public void PickedKeptWhenBothTurnBack() => Assert.Equal(0, BestTurning([187f, 179f], [1, 1], [0, 0], 0));

        [Fact]
        public void StraightInRatherThanALittleShorter() => Assert.Equal(1, BestTurning([170f, 200f], [1, 0], [0, 0]));

        [Fact]
        public void TurnsBackRatherThanThroughAParkedCar() => Assert.Equal(0, BestTurning([300f, 200f], [2, 0], [0, 1]));

        [Fact]
        public void PickedGivenUpWhenACarStandsOnIt() => Assert.Equal(1, Best([200f, 300f], [1, 0], 0));

        [Fact]
        public void PickedWithoutARoute() => Assert.Equal(1, Best([null, 200f], [0, 0], 0));

        [Fact]
        public void CheapestOfThePicked() => Assert.Equal(2, Best([200f, 215f, 210f], [0, 0, 0], 1, 2));

        [Fact]
        public void NoRouteAtAll() => Assert.Equal(-1, Best([null, null], [0, 0], 0));

        private static readonly JunctionTurn N1a = new("N1", "S1", "Sa"), N1b = new("N1", "S1", "Sb"), N2a = new("N2", "Sa", "Sc"), N3a = new("N3", "Sc", "Sd");

        [Fact]
        public void FollowsThePickedLegs()
        {
            Assert.True(LegChoice.Follows([N1a, N2a], [N1a, N2a]));
            Assert.True(LegChoice.Follows([N1a, N2a, N3a], [N1a, N2a]));   // a junction more under the train
            Assert.True(LegChoice.Follows([N1a], [N1a, N2a]));             // a junction fewer
            Assert.False(LegChoice.Follows([N1b], [N1a, N2a]));            // the other leg
            Assert.False(LegChoice.Follows([N3a], [N1a]));                 // nothing in common
            Assert.False(LegChoice.Follows([], [N1a]));
        }
    }
}
