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
        [InlineData("1", 0, "1")]
        [InlineData("2147483647", 1, "2147483648")]
        public void CountsUp(string symbol, int step, string expected)
        {
            Assert.True(SymbolCount.TryNext(symbol, step, null, out string next));
            Assert.Equal(expected, next);
        }

        // One name out, another back.
        [Theory]
        [InlineData("PWHEL1", 0, "PELWH#", "PELWH1")]
        [InlineData("PELWH1", 1, "PWHEL#", "PWHEL2")]
        [InlineData("PWHEL09", 1, "PELWH#", "PELWH10")]
        [InlineData("21-W", 1, "#-E", "22-E")]
        [InlineData("P7", 0, "#", "7")]
        [InlineData("PWHEL1", 1, "", "PWHEL2")]
        public void UnderAnotherName(string symbol, int step, string name, string expected)
        {
            Assert.True(SymbolCount.TryNext(symbol, step, name, out string next));
            Assert.Equal(expected, next);
        }

        [Theory]
        [InlineData("PWHEL1", "PWHEL#")]
        [InlineData("21-W", "#-W")]
        [InlineData("L2-10", "L2-#")]
        [InlineData("7", "#")]
        [InlineData("PWHEL", null)]
        [InlineData(null, null)]
        public void Names(string? symbol, string? name) => Assert.Equal(name, SymbolCount.NameOf(symbol!));

        [Theory]
        [InlineData("PWHEL")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("99999999999999999999")]
        public void NothingToCount(string? symbol) => Assert.False(SymbolCount.TryNext(symbol!, 1, null, out _));
    }
}
