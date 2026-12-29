using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RunningOrders.Services
{
    // Counting a train symbol up: 1 to 2, 09 to 10, P7 to P8, 21-W to 22-W. Its last group of digits is the number, and the
    // rest is its name, written with # for the number: PWHEL# for PWHEL1. Trains that go one way under one name and back
    // under another (PWHEL1, PELWH1) change the name too.
    internal static class SymbolCount
    {
        private static readonly Regex LastNumber = new("[0-9]+(?=[^0-9]*$)", RegexOptions.CultureInvariant);

        // The name of a symbol, or null if it has no number.
        internal static string NameOf(string symbol)
        {
            Match number = LastNumber.Match(symbol ?? "");
            return number.Success ? symbol.Substring(0, number.Index) + "#" + symbol.Substring(number.Index + number.Length) : null;
        }

        // The symbol with step added to its number, under the other name if one is given.
        internal static bool TryNext(string symbol, int step, string name, out string next)
        {
            next = null;
            Match number = LastNumber.Match(symbol ?? "");
            if (!number.Success || !int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int from))
            {
                return false;
            }
            long counted = (long)from + Math.Max(0, step);
            // Written with zeros in front (09), it keeps its width.
            string digits = counted.ToString(CultureInfo.InvariantCulture).PadLeft(number.Length, '0');
            next = (string.IsNullOrEmpty(name) ? NameOf(symbol) : name).Replace("#", digits);
            return true;
        }
    }
}
