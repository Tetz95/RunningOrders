using RunningOrders.Services;

namespace RunningOrders.Tests
{
    // "Then change speed": what it starts out with, and what it orders.
    public class SpeedChangeTest
    {
        [Theory]
        [InlineData(0, 25, 45, 25)]   // the locomotive's own speed
        [InlineData(0, 0, 45, 35)]    // a route, or an engineer told to stop: never 0
        [InlineData(0, 0, 20, 20)]
        [InlineData(0, 60, 45, 45)]
        [InlineData(10, 25, 45, 10)]  // off and on again: the player's own speed stays
        [InlineData(0, 25, 0, 25)]
        public void StartsWith(int alreadySet, int ordersMph, int limitMph, int expected)
        {
            Assert.Equal(expected, SpeedChange.StartingSpeed(alreadySet, ordersMph, limitMph));
        }

        [Theory]
        [InlineData(15, 45, 15)]
        [InlineData(60, 45, 45)]
        [InlineData(0, 45, null)]     // saved by 3.5.2 or older: the train isn't stopped
        [InlineData(-5, 45, null)]
        public void Orders(int setMph, int limitMph, int? expected)
        {
            Assert.Equal(expected, SpeedChange.SpeedToOrder(setMph, limitMph));
        }
    }
}
