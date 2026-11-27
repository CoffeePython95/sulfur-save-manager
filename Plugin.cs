using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace SulfurSaveManager;

[BepInPlugin(Guid, "Sulfur Save Manager", "1.0.0")]
[BepInProcess("Sulfur.exe")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "sulfur.save_manager";
    public const string Name = "Sulfur Save Manager";
    public const string Version = "1.0.0";

    internal static ManualLogSource Log { get; private set; }

    internal static ConfigEntry<bool> Enabled;
    internal static ConfigEntry<string> ToggleKey;
    internal static ConfigEntry<bool> Notify;
    internal static ConfigEntry<bool> AutoBackupEnabled;
    internal static ConfigEntry<int> AutoBackupMinInterval;
    internal static ConfigEntry<int> AutoBackupMax;
    internal static ConfigEntry<bool> PreserveOnQuit;

    private Harmony harmony;

    private void Awake()
    {
        Log = Logger;

        Enabled = Config.Bind("General", "Enabled", true, "Enable the save manager.");
        ToggleKey = Config.Bind("General", "ToggleKey", "F8", "Keyboard key that opens the save manager.");
        Notify = Config.Bind("General", "Notify", true, "Show a small in-game notification after manual saves and restores.");
        PreserveOnQuit = Config.Bind("QuitToMenu", "PreserveRun", true, "Quitting to the main menu from the pause menu keeps the run and saves the current inventory instead of applying death consequences.");

        AutoBackupEnabled = Config.Bind("AutoBackup", "Enabled", true, "Snapshot the active save when the game writes it.");
        AutoBackupMinInterval = Config.Bind("AutoBackup", "MinIntervalMinutes", 5,
            new ConfigDescription("Minimum minutes between normal snapshots and Church checkpoints for the same slot. 0 snapshots every game save and disables Church checkpoints.",
                new AcceptableValueRange<int>(0, 1440)));
        AutoBackupMax = Config.Bind("AutoBackup", "MaxAuto", 25, new ConfigDescription("How many automatic snapshots to keep in total. 0 keeps all.", new AcceptableValueRange<int>(0, 500)));

        if (!Enabled.Value)
        {
            Log.LogInfo("Disabled by config.");
            return;
        }

        harmony = new Harmony(Guid);
        harmony.PatchAll(typeof(Plugin).Assembly);
        gameObject.AddComponent<SaveManagerController>();

        Log.LogInfo("Sulfur Save Manager " + Version + " loaded.");
    }

    private void OnDestroy()
    {
        if (harmony != null)
        {
            harmony.UnpatchSelf();
            harmony = null;
        }
    }
}
