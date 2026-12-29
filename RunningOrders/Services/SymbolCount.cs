using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RunningOrders.Services
{
    // Counting a train symbol up: 1 to 2, 09 to 10, P7 to P8, 21-W to 22-W. Its last group of digits is the number.
    internal static class SymbolCount
    {
        private static readonly Regex LastNumber = new("[0-9]+(?=[^0-9]*$)", RegexOptions.CultureInvariant);

        internal static bool TryNext(string symbol, int step, out string next)
        {
            next = null;
            Match number = LastNumber.Match(symbol ?? "");
            if (!number.Success || !int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int from))
            {
                return false;
            }
            long counted = (long)from + Math.Max(1, step);
            // Written with zeros in front (09), it keeps its width.
            string digits = counted.ToString(CultureInfo.InvariantCulture).PadLeft(number.Length, '0');
            next = symbol.Substring(0, number.Index) + digits + symbol.Substring(number.Index + number.Length);
            return true;
        }
    }
}
