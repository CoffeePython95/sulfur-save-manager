using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Input;
using PerfectRandom.Sulfur.Core.UI;

namespace SulfurSaveManager;

[HarmonyPatch(typeof(PauseMenu), nameof(PauseMenu.OnEnable))]
internal static class PauseMenuButtonPatch
{
    private static void Postfix(PauseMenu __instance)
    {
        if (Plugin.Enabled.Value)
        {
            UiInjection.EnsurePauseButton(__instance);
        }
    }
}

[HarmonyPatch(typeof(PauseMenu), nameof(PauseMenu.ExitAction))]
internal static class PauseMenuExitPatch
{
    private static bool Prefix()
    {
        SaveManagerController controller = SaveManagerController.Instance;
        return controller == null || !controller.QuitToMenuPreservingSave();
    }
}

[HarmonyPatch(typeof(MenuManager), "Start")]
internal static class MainMenuButtonPatch
{
    private static void Postfix(MenuManager __instance)
    {
        if (Plugin.Enabled.Value)
        {
            UiInjection.EnsureMainMenuButton(__instance);
        }
    }
}

[HarmonyPatch(typeof(GameManager), nameof(GameManager.GoToChurchHub))]
internal static class ChurchEntryBackupPatch
{
    private static void Prefix(LoadingMode loadingMode)
    {
        if (loadingMode != LoadingMode.Menu &&
            Plugin.Enabled.Value &&
            SaveManagerController.Instance != null)
        {
            SaveManagerController.Instance.OnChurchEntry();
        }
    }
}

[HarmonyPatch(typeof(GameManager), nameof(GameManager.SetAwaitBeforeStartLevel))]
internal static class LevelStartBackupPatch
{
    private static void Postfix(bool state)
    {
        if (state && Plugin.Enabled.Value && SaveManagerController.Instance != null)
        {
            SaveManagerController.Instance.OnLevelStarted();
        }
    }
}

[HarmonyPatch(typeof(SulfurSaveState), nameof(SulfurSaveState.DeleteSlotData))]
internal static class DeleteSlotCleansModDataPatch
{
    private static void Postfix(int slot)
    {
        SaveCatalog.RemoveSlotData(slot);
        if (SaveManagerController.Instance != null)
        {
            SaveManagerController.Instance.OnSlotDeleted(slot);
        }
    }
}

[HarmonyPatch(typeof(MenuManager), nameof(MenuManager.LaunchGameForSlot))]
internal static class LaunchGameSuppressesAutosPatch
{
    private static void Prefix(int slotIndex, bool newSave)
    {
        if (!newSave && SaveManagerController.Instance != null)
        {
            SaveManagerController.Instance.SuppressLoad(slotIndex);
        }
    }
}

[HarmonyPatch(typeof(InputReader), "CancelMenu")]
internal static class EscapeClosePatch
{
    private static bool Prefix()
    {
        SaveManagerController controller = SaveManagerController.Instance;
        if (controller == null || !controller.IsOpen)
        {
            return true;
        }
        if (controller.ShouldIgnoreEscape)
        {
            // Let the focused TMP input handle Escape.
            return false;
        }

        controller.Close();
        return false;
    }
}

[HarmonyPatch(typeof(GameManager), nameof(GameManager.ResumeGame))]
internal static class ResumeClosesSaveManagerPatch
{
    private static void Postfix()
    {
        SaveManagerController controller = SaveManagerController.Instance;
        if (controller != null && controller.IsOpen)
        {
            controller.CloseWindowOnly();
        }
    }
}

[HarmonyPatch(typeof(CanvasManager), nameof(CanvasManager.HidePauseMenu))]
internal static class HidePauseMenuClosesSaveManagerPatch
{
    private static void Postfix()
    {
        SaveManagerController controller = SaveManagerController.Instance;
        if (controller != null && controller.IsOpen)
        {
            controller.CloseWindowOnly();
        }
    }
}

[HarmonyPatch(typeof(SulfurSaveState), nameof(SulfurSaveState.WriteActiveToDisk))]
internal static class SaveWrittenPatch
{
    private static void Postfix()
    {
        SaveManagerController controller = SaveManagerController.Instance;
        if (controller != null)
        {
            SulfurSaveState active = SulfurSaveState.active;
            controller.OnSaveWritten(active != null ? active.slotIndex : 0);
        }
    }
}

[HarmonyPatch(typeof(SulfurSaveState), nameof(SulfurSaveState.WriteToDisk))]
internal static class SaveSlotWrittenPatch
{
    private static void Postfix(int slot)
    {
        SaveManagerController controller = SaveManagerController.Instance;
        if (controller != null)
        {
            controller.OnSaveWritten(slot);
        }
    }
}
