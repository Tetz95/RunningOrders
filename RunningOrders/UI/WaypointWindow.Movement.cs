using Game;
using Game.Events;
using HarmonyLib;
using Model;
using Model.Ops;
using Model.Ops.Timetable;
using Network;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using TMPro;
using UI;
using UI.Builder;
using UI.Common;
using UI.CompanyWindow;
using UI.Windows;
using UnityEngine;
using UnityEngine.UI;
using RunningOrders.Model;
using RunningOrders.Services;
using RunningOrders.State;
using RunningOrders.State.Events;

namespace RunningOrders.UI
{
    // Getting there: destination, stop or pass (and passing speed), how the train stands, speed afterwards, timetable symbol.
    public partial class WaypointWindow
    {
        private UIPanelBuilder BuildDestinationField(ManagedWaypoint waypoint, UIPanelBuilder builder)
        {
            builder.AddField($"Destination", builder.HStack(delegate (UIPanelBuilder field)
            {
                field.AddLabel(waypoint.AreaName?.Length > 0 ? waypoint.AreaName : "Unknown").Width(160f);
            }));
            return builder;
        }

        private UIPanelBuilder BuildTrainSymbolField(ManagedWaypoint waypoint, UIPanelBuilder builder, Action<ManagedWaypoint> onWaypointChange)
        {
            var (labels, values, selectedIndex) = BuildTimetableSymbolChoices(waypoint.TimetableSymbol);

            var trainSymbolField = builder.AddField($"Then change symbol",
            builder.AddDropdown(labels, selectedIndex, (int idx) =>
            {
                waypoint.TimetableSymbol = values[idx];
                onWaypointChange(waypoint);
            }));

            AddLabelOnlyTooltip(trainSymbolField, "Then change symbol", "Change to this timetable train symbol once this waypoint is reached.\n\nNext number counts the train's own symbol up, 1 to 2, say, so one route can be run again under the next numbers.\n\nSame number, other name is for trains with a name for each direction: PWHEL1 out, PELWH1 back.\n\nIf the new symbol isn't in the timetable, the train holds here and says so.");

            if (TrainSymbol.GoesByNumber(waypoint.TimetableSymbol))
            {
                bool same = waypoint.TimetableSymbol == TrainSymbol.SameNumber;
                var (names, nameValues, selectedName) = BuildSymbolNameChoices(same ? "Choose a name" : "Keep its name", waypoint.SymbolName);
                var nameField = builder.AddField("Train name", builder.AddDropdown(names, selectedName, (int idx) =>
                {
                    waypoint.SymbolName = nameValues[idx];
                    onWaypointChange(waypoint);
                }));
                AddLabelOnlyTooltip(nameField, "Train name", "The name the number goes under, from the timetable's trains; # stands for the number.\n\nFor a round trip as PWHEL1 and PELWH1, choose Same number, other name with PELWH# at the far end, and Next number with PWHEL# back home. The next round is PWHEL2 and PELWH2.");
            }

            if (waypoint.TimetableSymbol == TrainSymbol.NextNumber)
            {
                int step = Math.Max(1, waypoint.SymbolStep);
                List<int> steps = [.. Enumerable.Range(1, Math.Max(10, step))];
                var stepField = builder.AddField("Count up by", builder.AddDropdown([.. steps.Select(n => n.ToString())], step - 1, (int idx) =>
                {
                    waypoint.SymbolStep = steps[idx];
                    onWaypointChange(waypoint);
                }).Width(80f));
                AddLabelOnlyTooltip(stepField, "Count up by", "How much is added to the number: 1 takes train 1 to 2, 2 takes it to 3.");
            }
            return builder;
        }

        private UIPanelBuilder BuildStopAtWaypointField(ManagedWaypoint waypoint, UIPanelBuilder builder, Action<ManagedWaypoint> onWaypointChange, bool isRouteWindow)
        {
            var stopAtWaypointField = builder.AddField($"Stop at waypoint", builder.AddToggle(() => waypoint.StopAtWaypoint || waypoint.IsCoupling, delegate (bool value)
            {
                waypoint.StopAtWaypoint = value;
                if (!waypoint.StopAtWaypoint && !isRouteWindow)
                {
                    int maxSpeed = 35;
                    if (Multiplayer.IsHost)
                    {
                        AutoEngineerService autoEngineerService = ModLocator.ServiceProvider.GetService<AutoEngineerService>();
                        maxSpeed = autoEngineerService.GetOrdersMaxSpeed(waypoint.Locomotive);
                    }
                    waypoint.WaypointTargetSpeed = maxSpeed;
                }
                onWaypointChange(waypoint);
            }, interactable: !waypoint.IsCoupling));

            AddLabelOnlyTooltip(stopAtWaypointField, "Stop at waypoint", "Controls whether the train will come to a complete stop at the waypoint.\n\nIf you are not stopping, you cannot perform refueling orders.");
            return builder;
        }

        private UIPanelBuilder BuildThenChangeSpeedField(ManagedWaypoint waypoint, UIPanelBuilder builder, Action<ManagedWaypoint> onWaypointChange, bool isRouteWindow)
        {
            builder.AddField("Then change speed", builder.AddToggle(() => waypoint.WillChangeMaxSpeed, value =>
            {
                waypoint.WillChangeMaxSpeed = value;
                if (value)
                {
                    int ordersMph = 0;
                    if (!isRouteWindow && Multiplayer.IsHost)
                    {
                        AutoEngineerService autoEngineerService = ModLocator.ServiceProvider.GetService<AutoEngineerService>();
                        ordersMph = autoEngineerService.GetOrdersMaxSpeed(waypoint.Locomotive);
                    }
                    waypoint.MaxSpeedForChange = SpeedChange.StartingSpeed(waypoint.MaxSpeedForChange, ordersMph, WaypointSpeedLimit);
                }
                onWaypointChange(waypoint);
            }));
            return builder;
        }

        private static int WaypointSpeedLimit => global::Model.AI.AutoEngineerOrdersExtensions.MaxSpeedMph(Game.Messages.AutoEngineerMode.Waypoint);

        private UIPanelBuilder BuildChangeMaxSpeedField(ManagedWaypoint waypoint, UIPanelBuilder builder, Action<ManagedWaypoint> onWaypointChange)
        {
            var changeMaxSpeedField = builder.AddField($"Max speed", builder.HStack((UIPanelBuilder field) =>
            {
                field.AddLabel(waypoint.MaxSpeedForChange > 0 ? $"{waypoint.MaxSpeedForChange} mph" : "No change")
                        .TextWrap(TextOverflowModes.Overflow, TextWrappingModes.NoWrap)
                        .Width(100f);
                field.AddButtonCompact("-", delegate
                {
                    int result = Mathf.Max(waypoint.MaxSpeedForChange - GetOffsetAmount(), SpeedChange.LowestMph);
                    waypoint.MaxSpeedForChange = result;
                    onWaypointChange(waypoint);
                }).Disable(waypoint.MaxSpeedForChange <= SpeedChange.LowestMph).Width(24f);
                field.AddButtonCompact("+", delegate
                {
                    waypoint.MaxSpeedForChange = Mathf.Min(waypoint.MaxSpeedForChange + GetOffsetAmount(), WaypointSpeedLimit);
                    onWaypointChange(waypoint);
                }).Disable(waypoint.MaxSpeedForChange >= WaypointSpeedLimit).Width(24f);
            }));

            AddLabelOnlyTooltip(changeMaxSpeedField, "Change max speed", "Assigns a new max speed for the locomotive after reaching this waypoint.");
            return builder;
        }

        private UIPanelBuilder BuildPassingSpeedLimitField(ManagedWaypoint waypoint, UIPanelBuilder builder, Action<ManagedWaypoint> onWaypointChange)
        {
            var passingSpeedField = builder.AddField($"Passing speed limit", builder.HStack((UIPanelBuilder field) =>
            {
                if (waypoint.WillLimitPassingSpeed)
                {
                    field.AddLabel($"{waypoint.WaypointTargetSpeed} mph")
                        .TextWrap(TextOverflowModes.Overflow, TextWrappingModes.NoWrap)
                        .Width(100f);
                    field.AddButtonCompact("-", delegate
                    {
                        int result = Mathf.Max(waypoint.WaypointTargetSpeed - GetOffsetAmount(), 0);
                        waypoint.WaypointTargetSpeed = result;
                        onWaypointChange(waypoint);
                    }).Disable(waypoint.WaypointTargetSpeed <= 0).Width(24f);
                    field.AddButtonCompact("+", delegate
                    {
                        waypoint.WaypointTargetSpeed += GetOffsetAmount();
                        onWaypointChange(waypoint);
                    }).Width(24f);
                    field.AddButtonCompact("Kick", delegate
                    {
                        waypoint.ConfigureForKicking();
                        onWaypointChange(waypoint);
                    });
                }
                else
                {
                    field.AddLabel($"No passing speed limit");
                }
                field.Spacer();

                string setOrUnsetLimit = waypoint.WillLimitPassingSpeed ? "Unset" : "Set";
                field.AddButtonCompact(setOrUnsetLimit, delegate
                {
                    waypoint.WillLimitPassingSpeed = !waypoint.WillLimitPassingSpeed;
                    onWaypointChange(waypoint);
                });
                field.Spacer(8f);
            }));

            AddLabelOnlyTooltip(passingSpeedField, "Passing speed limit", "When passing this waypoint, the engineer will aim to be traveling at or below this speed.\n\nIf there is a track speed restriction, the engineer will not exceed that speed restriction to ensure safety.");
            return builder;
        }

        // How the train will stand at the waypoint, as chosen in the game's picker (Space while picking).
        private void BuildPoseField(ManagedWaypoint waypoint, UIPanelBuilder builder, bool isRouteWindow)
        {
            BaseLocomotive locomotive = isRouteWindow ? TrainController.Shared.SelectedLocomotive : waypoint.Locomotive;
            string description = waypoint.Pose?.Describe(locomotive, waypoint.Location);
            if (description == null)
            {
                return;
            }
            var poseField = builder.AddField("Train stands", builder.AddLabel(description));
            AddLabelOnlyTooltip(poseField, "Train stands", "How the train will stand at the waypoint, chosen with Space while picking it. If cars are picked up or set out before this waypoint, the same position is planned for the train as it is then.\n\nTo change it, adjust the waypoint and pick again; to let the train stand however it arrives, choose Clear train position.");
        }

        private static string DropdownLabelForTimetableTrain(Timetable.Train train)
        {
            MethodInfo dropdownMI = AccessTools.Method(typeof(CrewsPanelBuilder), "DropdownLabelForTimetableTrain", [typeof(Timetable.Train)]);
            string value = (string)dropdownMI.Invoke(_crewsPanelBuilder, [train]);
            return value;
        }

        private static (List<string> labels, List<string> values, int selected) BuildTimetableSymbolChoices(string current)
        {
            return BuildSymbolChoices(["No change", "Remove train symbol", "Next number", "Same number, other name"],
                [null, WaypointResolver.RemoveTrainSymbolString, TrainSymbol.NextNumber, TrainSymbol.SameNumber], current);
        }

        // The names of the timetable's numbered trains (PWHEL# for PWHEL1, PWHEL2 ...) after this first choice.
        private static (List<string> labels, List<string> values, int selected) BuildSymbolNameChoices(string first, string current)
        {
            List<string> names = [.. (TimetableController.Shared?.Current?.Trains?.Values.Select(t => SymbolCount.NameOf(t.Name)) ?? [])
                .Where(n => n != null).Distinct().OrderBy(n => n, StringComparer.Ordinal)];
            List<string> labels = [first, .. names.Select(n => n == "#" ? "# (number only)" : n)];
            List<string> values = [null, .. names];
            if (!string.IsNullOrEmpty(current) && !names.Contains(current))
            {
                labels.Add($"{current} (not in the timetable)");
                values.Add(current);
            }
            return (labels, values, string.IsNullOrEmpty(current) ? 0 : values.IndexOf(current));
        }

        // The timetable's trains after these first choices, and which one is the current value (the first if none is).
        internal static (List<string> labels, List<string> values, int selected) BuildSymbolChoices(List<string> labels, List<string> values, string current)
        {
            try
            {
                var timetable = TimetableController.Shared?.Current; // active timetable
                if (timetable?.Trains != null && timetable.Trains.Count > 0)
                {
                    // Sort by SortName; store actual symbol in values = Train.Name
                    var sortedTrains = timetable.Trains
                        .Values
                        .Where(t => !string.IsNullOrEmpty(t.Name))
                        .OrderBy(t => t.SortName)
                        .ToList();

                    foreach (var t in sortedTrains)
                    {
                        labels.Add(ModLocator.Settings.ShowTimeInTrainSymbolDropdown ? DropdownLabelForTimetableTrain(t) : t.DisplayStringLong);
                        values.Add(t.Name);   // value = symbol
                    }

                    //ModLocator.Loader.LogDebug($"[TimetableSymbolDropdown] Loaded {sortedTrains.Count} symbols from TimetableController.Current.");
                }
                else
                {
                    ModLocator.Loader.LogDebug("[TimetableSymbolDropdown] TimetableController.Current is null or has no trains.");
                }
            }
            catch (Exception ex)
            {
                ModLocator.Loader.LogError($"[TimetableSymbolDropdown] Error building choices: {ex}");
            }

            // One that has gone from the timetable still shows, rather than reading as the first choice.
            if (!string.IsNullOrEmpty(current) && !values.Contains(current))
            {
                labels.Add($"{current} (not in the timetable)");
                values.Add(current);
            }

            int selected = 0;
            if (!string.IsNullOrEmpty(current))
            {
                int idx = values.IndexOf(current);
                if (idx >= 0) selected = idx;
            }
            return (labels, values, selected);
        }
    }
}
