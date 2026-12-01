using System.Collections.Generic;
using System.Linq;
using UI;
using UI.Builder;
using UI.Common;
using UI.InputRebind;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;

namespace RunningOrders.Settings
{
    // The key bindings in Preferences > Mods, below the settings section (SettingsUi): the game's own rebind rows, the
    // legacy-hotkey choice and a reset. Saved to the mod's bindings file at each change (WaypointQueueSettings.Save).
    internal static class KeybindingSettings
    {
        private static readonly UIState<bool> Expanded = new UIState<bool>(false);
        private static HashSet<InputAction> _conflicts = [];

        private static WaypointQueueSettings Settings => ModLocator.Settings;

        internal static void Build(UIPanelBuilder b)
        {
            if (Settings?.Input == null)
            {
                return;
            }
            b.AddExpandable("Running Orders key bindings", Expanded, Content, ExpandableStyle.SectionHeader);
        }

        private static void Content(UIPanelBuilder b)
        {
            InputAction[] actions = Settings.Input.GetRebindableActions();
            _conflicts = FindConflicts(actions);
            foreach (InputAction action in actions)
            {
                b.AddInputBindingControl(action, _conflicts.Contains(action), () => DidRebind(b));
            }

            b.AddField("Use legacy hotkey options", b.AddToggle(() => Settings.UseLegacyHotkeyOptions, (bool val) =>
            {
                Settings.UseLegacyHotkeyOptions = val;
                if (val)
                {
                    Settings.Input.EnableLegacyHotkeys();
                }
                else
                {
                    Settings.Input.EnableShortcutHotkeys();
                }
                Settings.Save();
                b.SetNeedsRebuild();
            }));

            b.AddButtonCompact("Reset key bindings", () =>
            {
                ModalAlertController.Present("Put Running Orders' key bindings back to their defaults?", "", [(true, "Reset"), (false, "Cancel")], yes =>
                {
                    if (yes)
                    {
                        Settings.ResetBindings();
                        b.SetNeedsRebuild();
                    }
                });
            });
        }

        private static void DidRebind(UIPanelBuilder b)
        {
            if (!FindConflicts(Settings.Input.GetRebindableActions()).SetEquals(_conflicts))
            {
                b.SetNeedsRebuild();
            }
            Settings.Save();
        }

        private static HashSet<InputAction> FindConflicts(IEnumerable<InputAction> actions)
        {
            HashSet<InputAction> found = [];
            GameInput shared = GameInput.Shared;
            if (shared == null)
            {
                return found;
            }
            foreach (IGrouping<string, InputAction> group in actions.Where(a => a.bindings.Count > 0).GroupBy(UniquingKey))
            {
                InputAction[] array = group.ToArray();
                for (int i = 0; i < array.Length; i++)
                {
                    for (int j = i + 1; j < array.Length; j++)
                    {
                        if (shared.CanConflictWith(array[i], array[j]))
                        {
                            found.Add(array[i]);
                            found.Add(array[j]);
                        }
                    }
                }
            }
            return found;

            static string UniquingKey(InputAction action)
            {
                ReadOnlyArray<InputBinding> bindings = action.bindings;
                List<string> list = [];
                for (int i = 0; i < bindings.Count; i = BindingChord.GroupEnd(bindings, i))
                {
                    list.Add(BindingChord.Signature(bindings, i));
                }
                return string.Join(" ", list);
            }
        }
    }
}
