using KeyValue.Runtime;
using System;
using System.Collections.Generic;

namespace RunningOrders.Model
{
    // A route a locomotive starts by itself at a time of day, once or every day. At that time the route's waypoints are
    // added to its queue, once for each run; nothing adds them again (that is a loop), so the locomotive is free afterwards
    // and a cleared queue stays empty. Times are game seconds since day 0.
    public class RouteSchedule : IStorableProperty
    {
        public const double DaySeconds = 86400;
        // A locomotive that isn't ready at the start time (its queue still has waypoints, say) starts as soon as it is, up
        // to this long after; then that day is skipped.
        public const double MaxLateSeconds = 2 * 3600;
        public const int MaxRuns = 10;

        public string Id { get; private set; } = Guid.NewGuid().ToString();
        public string LocoId { get; set; }
        public string RouteId { get; set; }
        public int StartMinutes { get; set; } = 6 * 60;
        public bool EveryDay { get; set; } = true;
        // The timetable symbol the train takes as it starts; null leaves it as it is.
        public string StartSymbol { get; set; }
        public int Runs { get; set; } = 1;
        public bool Enabled { get; set; }
        // The next start (set by Arm).
        public double NextStart { get; set; }
        // What came of the last start, for the window.
        public string LastResult { get; set; }

        public enum Timing { Off, NotYet, Due, TooLate }

        public Timing TimingAt(double now) =>
            !Enabled ? Timing.Off
            : now < NextStart ? Timing.NotYet
            : now <= NextStart + MaxLateSeconds ? Timing.Due
            : Timing.TooLate;

        // The fire is to be lit now for the next start: the time left is what the relight takes, plus five minutes.
        public bool TimeToLight(double now, double relightHours) => now + relightHours * 3600 + 300 >= NextStart;

        // Aims at the first start after now.
        public void Arm(double now) => NextStart = FirstAfter(StartMinutes, now);

        // The clock was set back: the start it was aimed at is more than a day away.
        public bool AimsTooFar(double now) => Enabled && NextStart - now > DaySeconds;

        // Today's start is dealt with (started or skipped): on to the next day's, or off if it was for one day only.
        public void Finish(double now, string result)
        {
            LastResult = result;
            if (EveryDay)
            {
                Arm(now);
            }
            else
            {
                Enabled = false;
            }
        }

        internal static double FirstAfter(int minutes, double now)
        {
            double start = Math.Floor(now / DaySeconds) * DaySeconds + minutes * 60;
            return start > now ? start : start + DaySeconds;
        }

        // "6:00", "18:30"; false for anything that isn't a time of day.
        internal static bool TryParseTime(string text, out int minutes)
        {
            minutes = 0;
            string[] parts = (text ?? "").Trim().Split(':');
            if (parts.Length != 2 || parts[0].Length is 0 or > 2 || parts[1].Length != 2
                || !int.TryParse(parts[0], System.Globalization.NumberStyles.None, null, out int h)
                || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out int m)
                || h > 23 || m > 59)
            {
                return false;
            }
            minutes = h * 60 + m;
            return true;
        }

        public string TimeText => $"{StartMinutes / 60}:{StartMinutes % 60:00}";

        public Value ToPropertyValue() => Value.Dictionary(new Dictionary<string, Value>
        {
            [Keys.Id] = Value.String(Id),
            [Keys.LocoId] = Value.String(LocoId),
            [Keys.RouteId] = Value.String(RouteId),
            [Keys.StartMinutes] = Value.Int(StartMinutes),
            [Keys.EveryDay] = Value.Bool(EveryDay),
            [Keys.StartSymbol] = Value.String(StartSymbol ?? ""),
            [Keys.Runs] = Value.Int(Runs),
            [Keys.Enabled] = Value.Bool(Enabled),
            [Keys.NextStart] = Value.Int((int)NextStart),     // (a whole minute; fits for 24,000 days)
            [Keys.LastResult] = Value.String(LastResult ?? ""),
        });

        public static RouteSchedule FromPropertyValue(Value value)
        {
            if (value.IsNull || value.Type != KeyValue.Runtime.ValueType.Dictionary) { return null; }

            IReadOnlyDictionary<string, Value> dict = value.DictionaryValue;
            string Text(string key) => dict.TryGetValue(key, out Value v) && v.Type == KeyValue.Runtime.ValueType.String && v.StringValue.Length > 0 ? v.StringValue : null;
            int Number(string key, int otherwise) => dict.TryGetValue(key, out Value v) && !v.IsNull ? v.IntValue : otherwise;
            bool Flag(string key) => dict.TryGetValue(key, out Value v) && !v.IsNull && v.BoolValue;

            if (Text(Keys.Id) == null || Text(Keys.LocoId) == null) { return null; }
            return new RouteSchedule
            {
                Id = Text(Keys.Id),
                LocoId = Text(Keys.LocoId),
                RouteId = Text(Keys.RouteId),
                StartMinutes = Math.Max(0, Math.Min(24 * 60 - 1, Number(Keys.StartMinutes, 6 * 60))),
                EveryDay = Flag(Keys.EveryDay),
                StartSymbol = Text(Keys.StartSymbol),
                Runs = Math.Max(1, Math.Min(MaxRuns, Number(Keys.Runs, 1))),
                Enabled = Flag(Keys.Enabled),
                NextStart = Number(Keys.NextStart, 0),
                LastResult = Text(Keys.LastResult),
            };
        }

        public RouteSchedule Copy() => FromPropertyValue(ToPropertyValue());

        private static class Keys
        {
            internal const string Id = "id";
            internal const string LocoId = "loco_id";
            internal const string RouteId = "route_id";
            internal const string StartMinutes = "start_minutes";
            internal const string EveryDay = "every_day";
            internal const string StartSymbol = "start_symbol";
            internal const string Runs = "runs";
            internal const string Enabled = "enabled";
            internal const string NextStart = "next_start";
            internal const string LastResult = "last_result";
        }
    }
}
