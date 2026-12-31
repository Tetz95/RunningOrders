using RunningOrders.Model;
using static RunningOrders.Model.RouteSchedule;

namespace RunningOrders.Tests
{
    // When a scheduled route is due, too late, and next. (That it's saved whole is tested in the game: the game's storage
    // needs a newer runtime than the tests have.)
    public class RouteScheduleTest
    {
        private static double At(int day, int hour, int minute = 0) => day * DaySeconds + hour * 3600 + minute * 60;

        private static RouteSchedule Six(double now, bool everyDay = true)
        {
            var schedule = new RouteSchedule { LocoId = "L", RouteId = "R", StartMinutes = 360, EveryDay = everyDay, Enabled = true };
            schedule.Arm(now);
            return schedule;
        }

        [Fact]
        public void AimsAtTheNextTimeOfDay()
        {
            Assert.Equal(At(5, 6), Six(At(5, 5, 59)).NextStart);
            Assert.Equal(At(6, 6), Six(At(5, 6)).NextStart);        // switched on at the very minute: tomorrow
            Assert.Equal(At(6, 6), Six(At(5, 18)).NextStart);
            Assert.Equal(At(10001, 6), Six(At(10000, 6, 1)).NextStart);
        }

        [Fact]
        public void IsDueForTwoHours()
        {
            RouteSchedule schedule = Six(At(5, 5));
            Assert.Equal(Timing.NotYet, schedule.TimingAt(At(5, 5, 59)));
            Assert.Equal(Timing.Due, schedule.TimingAt(At(5, 6)));
            Assert.Equal(Timing.Due, schedule.TimingAt(At(5, 8)));
            Assert.Equal(Timing.TooLate, schedule.TimingAt(At(5, 8, 1)));
            schedule.Enabled = false;
            Assert.Equal(Timing.Off, schedule.TimingAt(At(5, 6)));
        }

        [Fact]
        public void EveryDay_GoesOnToTheNextDay()
        {
            RouteSchedule schedule = Six(At(5, 5));
            schedule.Finish(At(5, 7, 30), "started");               // an hour and a half late
            Assert.True(schedule.Enabled);
            Assert.Equal(At(6, 6), schedule.NextStart);
        }

        [Fact]
        public void LateStartPastMidnight_KeepsTheSameDaysStart()
        {
            RouteSchedule schedule = Six(At(5, 5));
            schedule.StartMinutes = 23 * 60 + 30;
            schedule.Arm(At(5, 5));
            Assert.Equal(Timing.Due, schedule.TimingAt(At(6, 0, 30)));
            schedule.Finish(At(6, 0, 30), "started");
            Assert.Equal(At(6, 23, 30), schedule.NextStart);
        }

        [Fact]
        public void Once_SwitchesOff()
        {
            RouteSchedule schedule = Six(At(5, 5), everyDay: false);
            schedule.Finish(At(5, 6), "started");
            Assert.Equal(Timing.Off, schedule.TimingAt(At(6, 6)));
        }

        [Fact]
        public void LightsTheFireInTime()
        {
            RouteSchedule schedule = Six(At(4, 20));
            Assert.False(schedule.TimeToLight(At(4, 23), 1.5));
            Assert.False(schedule.TimeToLight(At(5, 4, 24), 1.5));
            Assert.True(schedule.TimeToLight(At(5, 4, 25), 1.5));       // 90 minutes and the 5 to spare
            Assert.True(schedule.TimeToLight(At(5, 5, 59), 1.5));
            Assert.True(schedule.TimeToLight(At(4, 23), 8));            // the relight takes longer than is left
        }

        [Fact]
        public void ClockSetBack_IsNoticed()
        {
            RouteSchedule schedule = Six(At(5, 18));
            Assert.False(schedule.AimsTooFar(At(5, 18)));
            Assert.True(schedule.AimsTooFar(At(4, 18)));
        }

        [Theory]
        [InlineData("6:00", 360)]
        [InlineData("06:00", 360)]
        [InlineData(" 23:59 ", 1439)]
        [InlineData("0:00", 0)]
        [InlineData("24:00", -1)]
        [InlineData("6:60", -1)]
        [InlineData("6", -1)]
        [InlineData("6:0", -1)]
        [InlineData("-6:00", -1)]
        [InlineData("", -1)]
        [InlineData(null, -1)]
        public void ReadsATimeOfDay(string? text, int minutes)
        {
            Assert.Equal(minutes >= 0, TryParseTime(text!, out int read));
            if (minutes >= 0) Assert.Equal(minutes, read);
        }
    }
}
