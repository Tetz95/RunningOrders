using RunningOrders.Services;

namespace RunningOrders.Tests
{
    // RefuelOrder on plain test trains, written as words: "loco" (takes the load), "steam" (an engine that doesn't),
    // "tender" (a steam engine's own), "fuel" (a fuel car to fill), "aux" (a fuel car left alone: full, on a waybill, Feed
    // off or another load), "car" (anything else). The result is the positions filled, in order.
    public class RefuelOrderTest
    {
        private static string Filled(string train, int? onlyLoco = null)
        {
            List<(int at, string kind)> cars = [.. train.Split(' ').Select((kind, at) => (at, kind))];
            return string.Join(" ", RefuelOrder.Vehicles(cars,
                fills: c => c.kind == "loco" && (onlyLoco == null || onlyLoco == c.at),
                engine: c => c.kind == "loco",
                link: c => c.kind != "car",
                fuelCar: c => c.kind == "fuel").Select(c => c.at));
        }

        [Theory]
        [InlineData("loco loco fuel car car", "0 1 2")]          // the GTEL set: cab, turbine, tender
        [InlineData("fuel loco car", "0 1")]                     // either end, in train order
        [InlineData("loco fuel fuel loco", "0 1 2 3")]
        [InlineData("loco aux fuel car", "0 2")]                 // reached through a fuel car left alone
        [InlineData("loco tender fuel car", "0 2")]              // behind a steam engine's own tender
        [InlineData("loco car fuel", "0")]                       // hauled behind a car: just a car
        [InlineData("fuel car loco car fuel", "2")]
        [InlineData("steam fuel car loco", "3")]                 // feeds an engine that doesn't take this load
        [InlineData("loco car loco fuel", "0 2 3")]              // a helper with its own fuel car
        [InlineData("car car loco", "2")]
        [InlineData("loco", "0")]
        public void FillsEnginesAndTheirFuelCars(string train, string expected) => Assert.Equal(expected, Filled(train));

        [Fact]
        public void OneLocomotiveOnly_StillFillsTheFuelCars() => Assert.Equal("0 2", Filled("loco loco fuel car", onlyLoco: 0));

        [Fact]
        public void NothingToFill() => Assert.Equal("", Filled("car aux car"));
    }
}
