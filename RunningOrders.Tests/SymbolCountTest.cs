using RunningOrders.Services;

namespace RunningOrders.Tests
{
    // "Next number": counting a train symbol up.
    public class SymbolCountTest
    {
        [Theory]
        [InlineData("1", 1, "2")]
        [InlineData("1", 2, "3")]
        [InlineData("9", 1, "10")]
        [InlineData("09", 1, "10")]
        [InlineData("01", 1, "02")]
        [InlineData("99", 1, "100")]
        [InlineData("P7", 1, "P8")]
        [InlineData("21-W", 1, "22-W")]
        [InlineData("L2-10", 1, "L2-11")]   // the last number counts
        [InlineData("1", 0, "2")]           // never standing still
        [InlineData("2147483647", 1, "2147483648")]
        public void CountsUp(string symbol, int step, string expected)
        {
            Assert.True(SymbolCount.TryNext(symbol, step, out string next));
            Assert.Equal(expected, next);
        }

        [Theory]
        [InlineData("PWHEL")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("99999999999999999999")]
        public void NothingToCount(string? symbol) => Assert.False(SymbolCount.TryNext(symbol!, 1, out _));
    }
}
