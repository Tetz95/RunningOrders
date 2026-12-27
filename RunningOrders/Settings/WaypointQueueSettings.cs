using Game;
using Game.HomeDirectory;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using UnityEngine.InputSystem;

namespace RunningOrders.Settings
{
    [Serializable]
    public class WaypointQueueSettings
    {
        public int Version = 3;

        [NonSerialized]
        private static readonly string ModPreferencesDirectory = Path.Combine(UserPaths.RailroaderDirectory, "ModSettings");
        // Its own file names (the original Waypoint Queue's would be shared with it, and each drops settings the other has).
        [NonSerialized]
        private static readonly string BindingsPath = Path.Combine(ModPreferencesDirectory, "tetz95-running-orders-inputbindings.json");
        [NonSerialized]
        private static readonly string SettingsPath = Path.Combine(ModPreferencesDirectory, "tetz95-running-orders-settings.json");
        // Waypoint Queue (Tetz fork), the name before Running Orders: read while the new files don't exist yet.
        [NonSerialized]
        private static readonly string OldBindingsPath = Path.Combine(ModPreferencesDirectory, "tetz95-waypoint-queue-inputbindings.json");
        [NonSerialized]
        private static readonly string OldSettingsPath = Path.Combine(ModPreferencesDirectory, "tetz95-waypoint-queue-settings.json");

        // The settings file, for the settings section in Preferences > Mods (SettingsUi).
        internal static string SettingsFilePath => SettingsPath;

        private static string ReadPath(string path, string oldPath) => File.Exists(path) || !File.Exists(oldPath) ? path : oldPath;

        [Serializable]
        internal struct InputBindingOverrideData
        {
            public string ActionName;
            public int BindingIndex;
            public string OverridePath;
        }

        [NonSerialized]
        public ModInputActions Input;

        // Saved as their text (3.3.0, for the settings in Preferences > Mods, which reads and writes choices as text); the
        // numbers older files have still read.
        public enum CoupleSearchModeDefaultOptions
        {
            [EnumMember(Value = "Nearest car")] Nearest = 1,
            [EnumMember(Value = "Specific car")] BySpecificCar = 2,
        }

        public enum UncoupleModeDefaultOptions
        {
            [EnumMember(Value = "By count")] ByCount = 1,
            [EnumMember(Value = "By destination area")] ByDestinationArea = 2,
            [EnumMember(Value = "By destination industry")] ByDestinationIndustry = 3,
            [EnumMember(Value = "By destination track")] ByDestinationTrack = 4,
            [EnumMember(Value = "By specific car")] BySpecificCar = 5,
            [EnumMember(Value = "All except locomotives")] AllExceptLocomotives = 6,
        }

        // The choices' texts, in order, as the settings section shows and saves them.
        internal static readonly string[] CouplingModeNames = ["Nearest car", "Specific car"];
        internal static readonly string[] UncouplingModeNames = ["By count", "By destination area", "By destination industry", "By destination track", "By specific car", "All except locomotives"];

        // Show time info in dropdown for timetable train symbol
        public bool ShowTimeInTrainSymbolDropdown = true;

        // Connect air by default when coupling
        public bool ConnectAirByDefault = true;

        // Release handbrakes by default when coupling
        public bool ReleaseHandbrakesByDefault = true;

        // Stop the game's Fast Forward each time a train finishes a queued waypoint (Tetz fork)
        public bool StopFastForwardAtWaypoints = true;

        // Fast Forward runs through timed waits and isn't stopped as a deadlock by waits that end by themselves
        // (PatchFastForwardEligibility, FastForwardDeadlockGuard)
        public bool FastForwardThroughWaits = true;

        // Nearby coupling search distance in car lengths
        // DrawType.Slider, Precision = 0, Min = 1, Max = 100
        // Distance to search for nearby coupling. Measured in car lengths of about 40 ft each
        public float NearbyCouplingSearchDistanceInCarLengths = 10;

        [JsonConverter(typeof(StringEnumConverter))]
        public CoupleSearchModeDefaultOptions DefaultCouplingSearchMode = CoupleSearchModeDefaultOptions.Nearest;

        // Bleed air cylinders by default when uncoupling
        public bool BleedAirByDefault = true;

        // Leave anglecock open by default after cutting cars (do not bottle air)
        public bool DoNotBottleAir = false;

        //Apply handbrakes by default when uncoupling
        public bool ApplyHandbrakesByDefault = true;

        // Max seconds to wait for train to fully stop before uncoupling
        // DrawType.Slider, Precision = 0, Min = 5, Max = 120
        // Trains will wait to uncouple until the consist is considered at fully rest or until this many seconds have passed, whichever happens sooner
        // If you are encountering trains unexpectedly re-coupling after being uncoupled, it is recommended to increase this timeout value
        public float WaitBeforeCuttingTimeout = 15f;

        // Handbrake percentage
        // DrawType.Slider, Precision = 2, Min = 0, Max = 1
        // Handbrakes will be set on this percentage of uncoupled cars
        public float HandbrakePercentOnUncouple = 0.1f;

        // Handbrake minimum
        // At least this amount of handbrakes will always be set on uncoupled cars regardless of cut length
        public int MinimumHandbrakesOnUncouple = 2;

        [JsonConverter(typeof(StringEnumConverter))]
        public UncoupleModeDefaultOptions DefaultUncouplingMode = UncoupleModeDefaultOptions.ByCount;

        [JsonConverter(typeof(StringEnumConverter))]
        public UncoupleModeDefaultOptions DefaultPostCouplingCutUncouplingMode = UncoupleModeDefaultOptions.ByCount;

        public int PassingSpeedForKickingCars = 7;

        // Kick button unchecks bleeding air and applying handbrakes on uncouple
        public bool UncheckAirAndBrakesForKick = true;

        // Do not automatically set passing speed limit when not stopping at waypoint
        public bool DoNotLimitPassingSpeedDefault = true;

        // Prevent tenders being uncoupled from locomotive
        public bool PreventTenderUncoupling = true;

        public bool UseLegacyHotkeyOptions = false;

        // Turn back clear of CTC interlockings
        // Under CTC, a route that reverses beyond an interlocking's switch runs the whole train out of the plant before
        // reversing, so the dispatcher can line the switch for the reverse move. Otherwise the train turns back with its
        // rear in the plant and waits there.
        public bool ReverseClearOfInterlockings = true;

        public bool EnableVerboseLogging = false;

        public static WaypointQueueSettings Load()
        {
            WaypointQueueSettings settings = null;

            ModLocator.Loader.Log("Checking for WPQ settings");

            Directory.CreateDirectory(ModPreferencesDirectory);

            string settingsPath = ReadPath(SettingsPath, OldSettingsPath);
            if (File.Exists(settingsPath))
            {
                try
                {
                    string json = File.ReadAllText(settingsPath);
                    settings = JsonConvert.DeserializeObject<WaypointQueueSettings>(json);
                    ModLocator.Loader.Log("Successfully loaded WPQ settings");
                }
                catch (System.Exception e)
                {
                    ModLocator.Loader.LogError(e, "Failed to load settings file");
                }
                if (settings == null)
                {
                    KeepUnreadable(settingsPath);
                }
            }

            if (settings == null)
            {
                ModLocator.Loader.Log("Unable to find WPQ settings file, generating new settings");
                settings = new WaypointQueueSettings();
            }

            settings.InitializeInputs();

            return settings;
        }

        // The defaults are saved over a file that can't be read, so what was in it is kept beside it.
        private static void KeepUnreadable(string path)
        {
            try
            {
                File.Copy(path, path + ".bad", true);
                ModLocator.Loader.Log($"{path} couldn't be read, so the defaults are used; it's kept as {Path.GetFileName(path)}.bad");
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogError(e, $"Keeping a copy of {path} failed");
            }
        }

        public void InitializeInputs()
        {
            if (Input != null)
            {
                Input.Dispose();
            }

            var actions = InputActionAssetFactory.CreateAsset();
            Input = new ModInputActions(actions);

            try
            {
                LoadInputBindings();
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogError(e, "Failed to load input bindings");
                KeepUnreadable(ReadPath(BindingsPath, OldBindingsPath));
            }
            Input.Enable();
        }

        private void LoadInputBindings()
        {
            bool loaded = false;
            ModLocator.Loader.Log("Checking for WPQ input bindings file");
            string bindingsPath = ReadPath(BindingsPath, OldBindingsPath);
            if (File.Exists(bindingsPath))
            {
                string overridesJson = File.ReadAllText(bindingsPath);
                if (!string.IsNullOrWhiteSpace(overridesJson))
                {
                    var overrideData = JsonConvert.DeserializeObject<List<InputBindingOverrideData>>(overridesJson);
                    foreach (var entry in overrideData)
                    {
                        //ModLocator.Loader.Log($"Searching for action {entry.ActionName}");
                        var action = Input.map.FindAction(entry.ActionName, true);
                        if (action != null && action.bindings.Count > entry.BindingIndex)
                        {
                            //ModLocator.Loader.Log($"Found action {entry.ActionName}. Applying binding override path {entry.OverridePath} to {entry.BindingIndex}");
                            action.ApplyBindingOverride(entry.BindingIndex, entry.OverridePath);
                        }
                    }
                    //Input.actions.LoadBindingOverridesFromJson(overridesJson);
                    ModLocator.Loader.Log("Loaded WPQ input bindings from disk");
                    loaded = true;
                }
                else
                {
                    ModLocator.Loader.Log("Found empty WPQ input bindings file");
                }
            }

            if (UseLegacyHotkeyOptions)
            {
                ModLocator.Loader.Log("UseLegacyHotkeyOptions was enabled, attempting to validate bindings");
                ValidateLegacyHotkeyBindings();
            }
            else
            {
                ModLocator.Loader.Log("UseLegacyHotkeyOptions was disabled, attempting to validate bindings");
                ValidateShortcutHotkeyBindings();
            }

            if (!loaded)
            {
                ModLocator.Loader.Log("Cannot find any existing WPQ input bindings file on disk");
            }
        }

        private void ValidateLegacyHotkeyBindings()
        {
            if (!HasBindingPath(Input.appendWaypointMode) || !HasBindingPath(Input.replaceWaypointMode) || !HasBindingPath(Input.insertNextWaypointMode))
            {
                ModLocator.Loader.Log("UseLegacyHotkeyOptions was enabled, but one or more legacy actions are unbounded. Enabling default legacy hotkeys");
                Input.EnableLegacyHotkeys();
            }
            else
            {
                ModLocator.Loader.Log("Validated legacy hotkey bindings");
            }
        }

        private void ValidateShortcutHotkeyBindings()
        {
            if (!HasBindingPath(Input.coupleToNearestShortcut) || !HasBindingPath(Input.uncoupleShortcut) || !HasBindingPath(Input.kickingShortcut))
            {
                ModLocator.Loader.Log("UseLegacyHotkeyOptions was disabled, but one or more shortcut actions are unbounded. Enabling default shortcut hotkeys");
                Input.EnableShortcutHotkeys();
            }
            else
            {
                ModLocator.Loader.Log("Validated shortcut hotkey bindings");
            }
        }

        private bool HasBindingPath(InputAction action)
        {
            if (action == null) return false;
            foreach (var binding in action.bindings)
            {
                if (!string.IsNullOrEmpty(binding.effectivePath) && binding.effectivePath != "disabled")
                {
                    ModLocator.Loader.Log($"Binding path found for action {action.name} - {binding.effectivePath}");
                    return true;
                }
            }
            ModLocator.Loader.Log($"No binding path found for action {action.name}");
            return false;
        }

        private void SaveInputBindings()
        {
            if (Input != null && Input.actions != null)
            {
                ModLocator.Loader.Log("Saving WPQ input bindings to disk");
                var dataList = new List<InputBindingOverrideData>();
                foreach (var action in Input.map.actions)
                {
                    //ModLocator.Loader.Log($"Checking action {action.name} for save with {action.bindings.Count} bindings");
                    for (int i = 0; i < action.bindings.Count; i++)
                    {
                        var path = action.bindings[i].overridePath;
                        if (!string.IsNullOrEmpty(path))
                        {
                            //ModLocator.Loader.Log($"Adding binding data for action {action.name} with binding index {i} and override path {path}");
                            dataList.Add(new InputBindingOverrideData
                            {
                                ActionName = action.name,
                                BindingIndex = i,
                                OverridePath = path
                            });
                        }
                    }
                }
                ModLocator.Loader.Log($"Saving {dataList.Count} bindings to json");
                string overridesJson = JsonConvert.SerializeObject(dataList, Formatting.Indented);
                File.WriteAllText(BindingsPath, overridesJson);
            }
        }

        public void Save()
        {
            ModLocator.Loader.Log("Saving WPQ settings to disk");
            string json = JsonConvert.SerializeObject(this, Formatting.Indented);
            File.WriteAllText(SettingsPath, json);

            SaveInputBindings();
        }

        // The key bindings back to their defaults (the settings section's Reset covers the rest).
        internal void ResetBindings()
        {
            Input.actions.RemoveAllBindingOverrides();
            if (UseLegacyHotkeyOptions) Input.EnableLegacyHotkeys(); else Input.EnableShortcutHotkeys();
            Save();
        }

        public void ResetToDefaults()
        {
            Input.Dispose();
            var newSettings = CleanSettingsReset();
            newSettings.Save();
            ModLocator.Settings = newSettings;
        }

        private static WaypointQueueSettings CleanSettingsReset()
        {
            if (File.Exists(SettingsPath))
                File.Delete(SettingsPath);
            if (File.Exists(BindingsPath))
                File.Delete(BindingsPath);

            var newSettings = new WaypointQueueSettings();
            newSettings.InitializeInputs();
            return newSettings;
        }
    }
}
