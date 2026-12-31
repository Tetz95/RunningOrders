using Game;
using Model;
using Network;
using RunningOrders.Model;
using RunningOrders.State;
using System;
using System.Collections.Generic;
using System.Linq;
using UI.EngineControls;

namespace RunningOrders.Services
{
    // Starts the scheduled routes (RouteSchedule) when their time comes. Run by the queue tick, so on the host only.
    // A locomotive starts its route when it is in Waypoint mode with nothing left in its queue: one that is still working,
    // or that the player drives, is never taken over. It can start up to two hours late; then the day is skipped.
    // A last waypoint that holds with the fire down (FireUpStep) waits for just this, so it counts as nothing left; and with
    // the fire down, the engine is lit early enough to have steam at the start (Realistic Steam and Fuel Use, RfuFire).
    internal static class ScheduledRoutes
    {
        // What each schedule that is due waits for, so that it's told once and not on every tick.
        private static readonly Dictionary<string, string> Waiting = [];

        // The start (game seconds) each schedule's engine was lit for: once, so a fire the player puts out again stays out.
        private static readonly Dictionary<string, double> Lit = [];

        // When each schedule's fire was last looked at (game seconds): RFU works out its whole feed for every look.
        private static readonly Dictionary<string, double> FireLookedAt = [];
        private const double FireLookSeconds = 120;

        internal static void Clear()
        {
            Waiting.Clear();
            Lit.Clear();
            FireLookedAt.Clear();
        }

        // The start the locomotive's fire was lit for ("6:00"), null if it wasn't.
        internal static string LitFor(string locoId) => Lit.Count == 0 ? null
            : ModStateManager.Shared.RouteSchedules.Values.FirstOrDefault(s => s.LocoId == locoId && s.Enabled
                && Lit.TryGetValue(s.Id, out double start) && start == s.NextStart)?.TimeText;

        // Lights a banked or dead fire in time for the start. Whether the waypoint it stands at says Hot again before leaving
        // doesn't matter: without steam the train can't start on time.
        private static void LightFire(RouteSchedule schedule, double now)
        {
            if ((Lit.TryGetValue(schedule.Id, out double start) && start == schedule.NextStart)
                || (FireLookedAt.TryGetValue(schedule.Id, out double looked) && now >= looked && now - looked < FireLookSeconds))
            {
                return;
            }
            FireLookedAt[schedule.Id] = now;
            if (WhyNotNow(schedule, out BaseLocomotive loco, out _) != null || loco is not SteamLocomotive || !RfuFire.Available
                || RfuFire.FireOf(loco) is null or "hot" || RfuFire.RelightHours(loco) is not { } hours || !schedule.TimeToLight(now, hours))
            {
                return;
            }
            Lit[schedule.Id] = schedule.NextStart;
            if (RfuFire.Request(loco, RfuFire.Hot))
            {
                ModLocator.Loader.Log($"[Schedule] {Name(schedule)}: fire lit {When(now)} for the {schedule.TimeText} start ({hours * 60:0} min to raise steam)");
            }
        }

        // Nothing left in the queue but a last waypoint that keeps the fire down until the next one comes.
        private static bool OnlyHoldsFireDown(LocoWaypointState queue) =>
            !queue.Paused && queue.Waypoints.Count == 1 && queue.Waypoints[0].FireDownUntilNext && queue.Waypoints[0].Errors.Count == 0;

        internal static void Tick()
        {
            if (ModStateManager.Shared.RouteSchedules.Count == 0)
            {
                return;
            }
            double now = TimeWeather.Now.TotalSeconds;
            // Copied: a start changes the schedules.
            foreach (RouteSchedule schedule in ModStateManager.Shared.RouteSchedules.Values.OrderBy(s => s.NextStart).ToList())
            {
                Check(schedule, now);
            }
        }

        // The locomotive's queue has just run empty: a route that is due goes before a loop that would fill it again.
        internal static bool TryStartFor(string locoId)
        {
            double now = TimeWeather.Now.TotalSeconds;
            return ModStateManager.Shared.RouteSchedules.Values.Where(s => s.LocoId == locoId).OrderBy(s => s.NextStart).ToList()
                .Any(s => Check(s, now));
        }

        // True when the route was started.
        private static bool Check(RouteSchedule stored, double now)
        {
            RouteSchedule schedule = stored.Copy();
            try
            {
                if (schedule.AimsTooFar(now))
                {
                    schedule.Arm(now);
                    ModStateManager.Shared.SaveRouteSchedule(schedule);
                    return false;
                }
                switch (schedule.TimingAt(now))
                {
                    case RouteSchedule.Timing.Due:
                        string reason = WhyNotNow(schedule, out BaseLocomotive loco, out RouteDefinition route);
                        if (loco == null)
                        {
                            // Sold or gone: not a message every day.
                            schedule.EveryDay = false;
                            Skip(schedule, reason, now);
                            return false;
                        }
                        if (reason == null)
                        {
                            return Start(schedule, loco, route, now);
                        }
                        if (!Waiting.TryGetValue(schedule.Id, out string told) || told != reason)
                        {
                            Waiting[schedule.Id] = reason;
                            Tell(schedule, $"should have started at {schedule.TimeText}, but {reason}. It starts as soon as it can, until {Clock(schedule.NextStart + RouteSchedule.MaxLateSeconds)}.");
                        }
                        return false;

                    case RouteSchedule.Timing.TooLate:
                        // (No reason: the clock jumped past the start, over a night slept through, say.)
                        string why = (Waiting.TryGetValue(schedule.Id, out string waited) ? waited : null) ?? "the time had passed by more than two hours";
                        Skip(schedule, why, now);
                        return false;

                    case RouteSchedule.Timing.NotYet:
                        LightFire(schedule, now);
                        return false;

                    default:
                        return false;
                }
            }
            catch (Exception e)
            {
                // Not again on every tick: this start is given up, tomorrow's stays.
                ModLocator.Loader.LogError($"[Schedule] {Name(schedule)}: {e}");
                Skip(schedule, "something went wrong (see the log)", now);
                return false;
            }
        }

        // Why the route can't start at this moment, null if it can.
        private static string WhyNotNow(RouteSchedule schedule, out BaseLocomotive loco, out RouteDefinition route)
        {
            loco = TrainController.Shared.TryGetCarForId(schedule.LocoId, out Car car) ? car as BaseLocomotive : null;
            route = RouteRegistry.GetById(schedule.RouteId);
            if (loco == null)
            {
                return "the locomotive is gone";
            }
            if (route == null)
            {
                return "it has no route";
            }
            if (route.Waypoints.Count == 0)
            {
                return "the route has no waypoints";
            }
            LocoWaypointState queue = ModStateManager.Shared.GetLocoWaypointState(loco.id);
            if (queue.Waypoints.Count > 0 && !OnlyHoldsFireDown(queue))
            {
                return queue.Paused ? "its queue is paused" : "its queue isn't finished";
            }
            AutoEngineerService engineer = ModLocator.ServiceProvider.GetService<AutoEngineerService>();
            AutoEngineerOrdersHelper orders = engineer.GetOrdersHelper(loco);
            if (!engineer.IsInWaypointMode(orders))
            {
                return "it isn't in Waypoint mode";
            }
            if (engineer.HasActiveWaypoint(orders))
            {
                return "it is on its way to a waypoint";
            }
            if (schedule.StartSymbol != null)
            {
                if (!TrainSymbol.TryGetCrew(loco, out _))
                {
                    return $"it has no crew to run as train {schedule.StartSymbol}";
                }
                if (!TrainSymbol.InTimetable(schedule.StartSymbol))
                {
                    return $"train {schedule.StartSymbol} isn't in the timetable";
                }
            }
            return null;
        }

        private static bool Start(RouteSchedule schedule, BaseLocomotive loco, RouteDefinition route, double now)
        {
            // Done with before the waypoints go in: whatever goes wrong with them, it doesn't start twice.
            Waiting.Remove(schedule.Id);
            schedule.Finish(now, $"started {When(now)}");
            ModStateManager.Shared.SaveRouteSchedule(schedule);

            if (schedule.StartSymbol != null)
            {
                TrainSymbol.Set(loco, loco.trainCrewId, schedule.StartSymbol);
            }
            // The next start gives the train its number again, so the last run doesn't count on to one it won't run.
            int added = WaypointQueueController.Shared.AddWaypointsFromRoute(loco, route, runs: schedule.Runs, startSymbol: schedule.StartSymbol);
            int wanted = route.Waypoints.Count * schedule.Runs;
            if (added == 0)
            {
                Skip(schedule, "none of the route's waypoints can be used (track or car gone)", now);
                return false;
            }
            Tell(schedule, "starts now"
                + (schedule.StartSymbol == null ? "" : $" as train {schedule.StartSymbol}")
                + (schedule.Runs == 1 ? "" : $", {schedule.Runs} runs")
                + (added < wanted ? $"; {wanted - added} waypoint(s) can't be used (track or car gone)" : "") + ".");
            return true;
        }

        private static void Skip(RouteSchedule schedule, string why, double now)
        {
            Waiting.Remove(schedule.Id);
            Tell(schedule, $"skipped its {schedule.TimeText} start, because {why}.");
            schedule.Finish(now, $"skipped {When(now)}: {why}");
            ModStateManager.Shared.SaveRouteSchedule(schedule);
        }

        private static string Name(RouteSchedule schedule)
        {
            string loco = TrainController.Shared.TryGetCarForId(schedule.LocoId, out Car car) ? car.Ident.ToString() : "A locomotive that is gone";
            return $"{loco}, route \"{RouteRegistry.GetById(schedule.RouteId)?.Name ?? "none"}\"";
        }

        // To every player, in the game's message list.
        private static void Tell(RouteSchedule schedule, string what)
        {
            ModLocator.Loader.Log($"[Schedule] {Name(schedule)}: {what}");
            Multiplayer.Broadcast($"{Name(schedule)}: {what}");
        }

        internal static string When(double seconds) => $"day {(int)Math.Floor(seconds / RouteSchedule.DaySeconds) + 1} at {Clock(seconds)}";

        private static string Clock(double seconds)
        {
            int minutes = (int)(seconds % RouteSchedule.DaySeconds / 60);
            return $"{minutes / 60}:{minutes % 60:00}";
        }
    }
}
