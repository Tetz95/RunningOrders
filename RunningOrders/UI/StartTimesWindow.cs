using Game;
using Game.Events;
using Model;
using RunningOrders.Model;
using RunningOrders.Services;
using RunningOrders.State;
using RunningOrders.State.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using UI.Builder;
using UI.Common;
using UnityEngine;

namespace RunningOrders.UI
{
    // The scheduled routes (RouteSchedule): which locomotive starts which route, when, and as which train. Opened from the
    // Routes window and from a locomotive's Operations panel.
    public class StartTimesWindow : MonoBehaviour
    {
        public static string WindowIdentifier => "RunningOrdersStartTimes";
        private static readonly Vector2Int Size = new(520, 480);

        public static StartTimesWindow Shared;

        private readonly UIScrollViewState _scroll = new();
        // The route a new start time gets (the one the window was opened from).
        private string _routeId;

        protected void Awake() => Shared = this;

        protected void OnDestroy() => Shared = null;

        public void Register()
        {
            WindowManager.Shared.RegisterCustomWindow(new CustomWindowDefinition
            {
                Title = "Start Times",
                Identifier = WindowIdentifier,
                Config = WindowConfig.Resizable(Size, Size, Window.Position.Center),
                BuilderAction = Populate,
            });
        }

        public void Show(string routeId)
        {
            _routeId = routeId;
            WindowManager.Shared.ShowWindow(WindowIdentifier);
            WindowManager.Shared.GetCustomWindow(WindowIdentifier).Rebuild();
        }

        // The start times in the order they're shown: by locomotive, then time of day.
        internal static List<RouteSchedule> Ordered(Func<RouteSchedule, bool> which = null) =>
            [.. ModStateManager.Shared.RouteSchedules.Values.Where(which ?? (_ => true))
                .OrderBy(LocoName, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.StartMinutes).ThenBy(s => s.Id)];

        internal static string LocoName(RouteSchedule schedule) =>
            TrainController.Shared.TryGetCarForId(schedule.LocoId, out Car car) ? car.Ident.ToString() : "(locomotive gone)";

        // "6:00 every day", for the lists in the other windows.
        internal static string Short(RouteSchedule schedule) =>
            schedule.TimeText + (!schedule.Enabled ? " (off)" : schedule.EveryDay ? " every day" : " once");

        private void Populate(UIPanelBuilder builder)
        {
            builder.RebuildOnEvent<SchedulesDidChange>();
            builder.RebuildOnEvent<SelectedCarChanged>();
            builder.RebuildOnEvent<RouteDidUpdate>();

            List<RouteDefinition> routes = RouteRegistry.Ordered();
            List<RouteSchedule> schedules = Ordered();

            builder.VScrollView(scroll =>
            {
                if (schedules.Count == 0)
                {
                    scroll.AddLabel("A locomotive can start a route by itself at a time of day, once or every day. Select the locomotive and add a start time below.");
                }
                foreach (RouteSchedule schedule in schedules)
                {
                    BuildSchedule(schedule, routes, scroll);
                    scroll.Spacer(8f);
                    scroll.AddHRule();
                    scroll.Spacer(8f);
                }
            }, _scroll);

            builder.Spacer(8f);
            builder.ButtonStrip(row =>
            {
                BaseLocomotive loco = TrainController.Shared.SelectedLocomotive;
                if (routes.Count == 0)
                {
                    row.AddLabel("Make a route in the Routes window first.");
                }
                else if (loco == null)
                {
                    row.AddLabel("Select a locomotive to add a start time for it.");
                }
                else
                {
                    row.AddButton($"Add start time for {loco.Ident}", () => ModStateManager.Shared.SaveRouteSchedule(new RouteSchedule
                    {
                        LocoId = loco.id,
                        RouteId = (RouteRegistry.GetById(_routeId) ?? routes[0]).Id,
                    }));
                }
            });
        }

        private static void BuildSchedule(RouteSchedule schedule, List<RouteDefinition> routes, UIPanelBuilder builder)
        {
            // Every change is made on a fresh copy of what's stored now, and aims the start at the next time from here.
            void Change(Action<RouteSchedule> change)
            {
                if (!ModStateManager.Shared.RouteSchedules.TryGetValue(schedule.Id, out RouteSchedule current))
                {
                    return;
                }
                RouteSchedule changed = current.Copy();
                change(changed);
                ModStateManager.Shared.SaveRouteSchedule(changed);
            }

            builder.FieldLabelWidth = 110f;
            builder.HStack(row =>
            {
                row.AddLabel($"<b>{LocoName(schedule)}</b>").FlexibleWidth();
                row.AddButtonCompact("Delete", () => ModStateManager.Shared.RemoveRouteSchedule(schedule.Id));
            });

            var onField = builder.AddField("On", builder.AddToggle(() => schedule.Enabled, on => Change(s =>
            {
                s.Enabled = on;
                s.Arm(TimeWeather.Now.TotalSeconds);
            })));
            WaypointWindow.AddLabelOnlyTooltip(onField, "On", "Switch it on when the settings below are right. It stays off until then, so it can't start halfway through.");

            int routeIndex = routes.FindIndex(r => r.Id == schedule.RouteId);
            List<string> routeNames = [.. routes.Select(r => r.Name)];
            if (routeIndex < 0)
            {
                routeNames.Insert(0, "(select route)");
            }
            builder.AddField("Route", builder.AddDropdown(routeNames, Math.Max(0, routeIndex), index =>
            {
                int picked = routeIndex < 0 ? index - 1 : index;
                if (picked >= 0)
                {
                    Change(s => s.RouteId = routes[picked].Id);
                }
            }));

            var timeField = builder.AddField("Start at", builder.HStack(row =>
            {
                row.AddInputField(schedule.TimeText, value =>
                {
                    if (!RouteSchedule.TryParseTime(value, out int minutes))
                    {
                        Toast.Present("Time must be in HH:MM 24-hour format.");
                        return;
                    }
                    Change(s =>
                    {
                        s.StartMinutes = minutes;
                        s.Arm(TimeWeather.Now.TotalSeconds);
                    });
                }, placeholder: "HH:MM", 5).Width(80f);
                row.AddDropdown(["Every day", "Once"], schedule.EveryDay ? 0 : 1, index => Change(s => s.EveryDay = index == 0)).Width(130f);
                row.Spacer();
            }));
            WaypointWindow.AddLabelOnlyTooltip(timeField, "Start at", "At this time the route is added to the locomotive's queue, once for each run. After that the locomotive is free: the route doesn't come back until the next start.\n\nThe locomotive has to be in Waypoint mode with an empty queue. If it isn't, it starts as soon as it is, up to 2 hours late. After that the day is skipped, and a message says why.\n\nA last waypoint that keeps a steam engine's fire banked or out doesn't hold the start back. The fire is lit early enough to have steam at the start time.");

            var (labels, values, selected) = WaypointWindow.BuildSymbolChoices(["Keep its symbol"], [null], schedule.StartSymbol);
            var symbolField = builder.AddField("Start as train", builder.AddDropdown(labels, selected, index => Change(s => s.StartSymbol = values[index])));
            WaypointWindow.AddLabelOnlyTooltip(symbolField, "Start as train", "The timetable symbol the locomotive's crew gets as the route starts. Waypoints set to \"Next number\" count up from it.\n\nThe last waypoint of the last run doesn't count up, since the next start sets the symbol again.");

            var runsField = builder.AddField("Runs", builder.AddDropdown([.. Enumerable.Range(1, RouteSchedule.MaxRuns).Select(n => n.ToString())],
                schedule.Runs - 1, index => Change(s => s.Runs = index + 1)).Width(80f));
            WaypointWindow.AddLabelOnlyTooltip(runsField, "Runs", "How many times the route is run at each start, one after another. With \"Next number\" waypoints, each run goes on with the next train numbers.");

            builder.AddField("Next start", builder.AddLabel(schedule.Enabled ? Capital(ScheduledRoutes.When(schedule.NextStart)) : "<i>off</i>"));
            if (schedule.LastResult != null)
            {
                builder.AddField("Last time", builder.AddLabel(Capital(schedule.LastResult)));
            }
        }

        private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
