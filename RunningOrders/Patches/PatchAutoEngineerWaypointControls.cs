using HarmonyLib;
using Model;
using RunningOrders.State;
using System;
using System.Reflection;
using UI.EngineControls;

namespace RunningOrders
{
    [HarmonyPatch(typeof(AutoEngineerWaypointControls))]
    internal class PatchAutoEngineerWaypointControls
    {
        private static readonly MethodInfo PanelLocomotive = AccessTools.PropertyGetter(typeof(AutoEngineerWaypointControls), "Locomotive");

        internal static BaseLocomotive LocomotiveOf(AutoEngineerWaypointControls panel) =>
            PanelLocomotive?.Invoke(panel, null) as BaseLocomotive ?? TrainController.Shared.SelectedLocomotive;

        // Before the game clears the order, so that the queue never sees a train without one and takes it as arrived.
        [HarmonyPrefix]
        [HarmonyPatch(nameof(AutoEngineerWaypointControls.DidClickStop))]
        static void DidClickStopPrefix(AutoEngineerWaypointControls __instance)
        {
            try
            {
                // The panel's own locomotive, which isn't always the selected one.
                if (LocomotiveOf(__instance) is { } locomotive && ModStateManager.Shared.HostRunsQueues)
                {
                    WaypointQueueController.Shared.PauseQueue(locomotive);
                }
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogError($"Pausing the queue on Stop failed: {e}");
            }
        }
    }
}
