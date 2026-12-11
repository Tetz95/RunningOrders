using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UI.Builder;
using RunningOrdersSettingsSection;

namespace RunningOrders.Settings
{
    // The mod's settings in Preferences > Mods (3.3.0), through Ashenmare's shared settings section (SettingsSection.cs,
    // MIT, Revision 11, copied unchanged but for its namespace; its groups fold the list), with the key bindings in a section of their own below it
    // (KeybindingSettings). Until 3.2.4 they were in a window opened from the Company window's Settings tab. The file is
    // the one the mod always had (ModSettings/tetz95-running-orders-settings.json); the mod reads it at load and takes a
    // save at once (every setting is read when it's used).
    internal static class SettingsUi
    {
        private static object section;   // a SettingsSection: typed object so a game update that breaks it stays here

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Start(Harmony harmony)
        {
            Stop();
            Action<string> log = m => ModLocator.Loader.Log(m);
            section = new SettingsSection("Running Orders", WaypointQueueSettings.SettingsFilePath, Fields(), Apply, log);
            PreferencesModsTab.Add(harmony, b =>
            {
                (section as SettingsSection)?.Build(b, true);
                KeybindingSettings.Build(b);
            }, log);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Stop()
        {
            PreferencesModsTab.Remove();
            section = null;
        }

        // A save: the file's values into the settings the mod runs on (the key bindings aren't in it).
        private static void Apply(JObject saved)
        {
            JsonConvert.PopulateObject(saved.ToString(), ModLocator.Settings);
        }

        private static SettingField[] Fields() =>
        [
            SettingField.Group("Movement"),
            SettingField.Bool(nameof(WaypointQueueSettings.StopFastForwardAtWaypoints), "Stop Fast Forward at each waypoint", true, true,
                "The game's Fast Forward stops each time a train finishes a queued waypoint."),
            SettingField.Bool(nameof(WaypointQueueSettings.FastForwardThroughWaits), "Fast Forward through waits", true, true,
                "Fast Forward runs through a train's timed wait and stops just before it leaves. It doesn't stop for \"Deadlock Detected\" while a train charges its brakes or works at a waypoint."),
            SettingField.Bool(nameof(WaypointQueueSettings.ShowTimeInTrainSymbolDropdown), "Show departure times in the train symbol list", true, true,
                "The timetable's departure times beside each train symbol in a waypoint's list."),
            SettingField.Bool(nameof(WaypointQueueSettings.DoNotLimitPassingSpeedDefault), "Don't limit the speed at passing waypoints", true, true,
                "On: a new waypoint the train doesn't stop at leaves the speed as it is. Off: it gets a passing speed limit."),
            SettingField.Bool(nameof(WaypointQueueSettings.ReverseClearOfInterlockings), "Turn back clear of CTC interlockings", true, true,
                "Under CTC, a train that reverses beyond an interlocking's switch runs out of the plant before reversing, so the dispatcher can line the switch for the reverse move. Off: it turns back with its rear in the plant and waits there."),
            SettingField.Int(nameof(WaypointQueueSettings.PassingSpeedForKickingCars), "Passing speed for kicking cars (mph)", 7, 0, 100, 1, true,
                "How fast the train passes the waypoint when it kicks cars."),

            SettingField.Group("Coupling"),
            SettingField.Bool(nameof(WaypointQueueSettings.ConnectAirByDefault), "Connect air when coupling", true, true,
                "What a new coupling waypoint does with the air hoses."),
            SettingField.Bool(nameof(WaypointQueueSettings.ReleaseHandbrakesByDefault), "Release hand brakes when coupling", true, true,
                "What a new coupling waypoint does with the coupled cars' hand brakes."),
            SettingField.Choice(nameof(WaypointQueueSettings.DefaultCouplingSearchMode), "Default coupling mode", WaypointQueueSettings.CouplingModeNames, 0, true,
                "Which car a new coupling waypoint looks for when you hold the couple key while picking it."),
            SettingField.Float(nameof(WaypointQueueSettings.NearbyCouplingSearchDistanceInCarLengths), "Nearby coupling search distance (car lengths)", 10, 1, 100, 1, 0, true,
                "How far a waypoint looks for the nearest car, in car lengths of about 40 ft."),

            SettingField.Group("Uncoupling"),
            SettingField.Choice(nameof(WaypointQueueSettings.DefaultUncouplingMode), "Default uncoupling mode", WaypointQueueSettings.UncouplingModeNames, 0, true,
                "How a new cut picks its cars."),
            SettingField.Choice(nameof(WaypointQueueSettings.DefaultPostCouplingCutUncouplingMode), "Default mode for the cut after coupling", WaypointQueueSettings.UncouplingModeNames, 0, true,
                "How the cut after a coupling (a pick-up or set-out) picks its cars."),
            SettingField.Bool(nameof(WaypointQueueSettings.PreventTenderUncoupling), "Never cut a tender from its engine", true, true,
                "A cut that would part a steam engine from its tender leaves them together."),
            SettingField.Float(nameof(WaypointQueueSettings.WaitBeforeCuttingTimeout), "Most seconds to wait for the train to stand before a cut", 15, 5, 120, 1, 0, true,
                "A train waits to cut until it stands still, or until this many seconds have passed. If cut cars couple up again, raise it."),
            SettingField.Bool(nameof(WaypointQueueSettings.ApplyHandbrakesByDefault), "Apply hand brakes on cut cars", true, true,
                "What a new cut does with hand brakes. They go on from the cut outward."),
            SettingField.Float(nameof(WaypointQueueSettings.HandbrakePercentOnUncouple), "Share of cut cars given hand brakes (0 to 1)", 0.1, 0, 1, 0.05, 2, true,
                "0.1 sets hand brakes on a tenth of the cut's cars (at least the minimum below)."),
            SettingField.Int(nameof(WaypointQueueSettings.MinimumHandbrakesOnUncouple), "Fewest hand brakes on a cut", 2, 0, 20, 1, true,
                "At least this many hand brakes go on, however short the cut."),
            SettingField.Bool(nameof(WaypointQueueSettings.BleedAirByDefault), "Bleed the cut cars' brakes", true, true,
                "What a new cut does with the cut cars' brake cylinders."),
            SettingField.Bool(nameof(WaypointQueueSettings.DoNotBottleAir), "Don't bottle the air on a cut", false, true,
                "On: a new cut vents its air at the cut, as a crew does it (the engine's side closed, the cut's side open; the far end left closed). Off: both angle cocks at the cut are closed and the cut keeps its air."),
            SettingField.Bool(nameof(WaypointQueueSettings.UncheckAirAndBrakesForKick), "Kicking cars turns off bleeding and hand brakes", true, true,
                "Choosing to kick the cars unticks the waypoint's bleed and hand brake boxes."),

            SettingField.Group("Diagnostics"),
            SettingField.Bool(nameof(WaypointQueueSettings.EnableVerboseLogging), "Verbose logging", false, true,
                "More detail in the game's log (Player.log), for reporting a problem."),
        ];
    }
}
