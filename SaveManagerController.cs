using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Audio;
using PerfectRandom.Sulfur.Core.DataStorage;
using PerfectRandom.Sulfur.Core.UI;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace SulfurSaveManager;

internal sealed class SaveManagerController : MonoBehaviour
{
    private const float PendingLoadTimeout = 30f;

    internal static SaveManagerController Instance { get; private set; }

    private sealed class PendingLoad
    {
        public int TargetSlot;
        public string SourcePath;
        public string Name;
    }

    private AutoBackupService auto;
    private SaveManagerUI ui;
    private bool open;
    private bool pausedByUs;
    private Key toggleKey = Key.F8;
    private bool toggleKeyParsed;
    private PendingLoad pending;
    private float pendingStartedAt;
    private float nextPendingRetry;
    private bool launching;
    private float launchStartedAt;
    private bool suppressStageStartBackup;
    private bool subscribed;
    private bool churchEntryPending;
    private float churchEntryPendingAt;
    private float nextChurchEntryAttempt;

    internal bool IsOpen => open;
    internal bool ShouldIgnoreEscape => ui != null && ui.ShouldIgnoreEscape;

    private void Awake()
    {
        Instance = this;
        SaveCatalog.EnsureFolders();
        SaveCatalog.CleanupStaged();
        auto = new AutoBackupService();
        ParseToggleKey();
    }

    private void Start()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
        subscribed = true;
        auto.Initialize();
    }

    private void OnDestroy()
    {
        if (subscribed)
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            subscribed = false;
        }
        if (ui != null)
        {
            ui.Destroy();
            ui = null;
        }
        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void Update()
    {
        if (!Plugin.Enabled.Value)
        {
            return;
        }

        auto.Update();
        ParseToggleKey();
        HandleHotkey();
        HandleEscape();
        HandlePendingLoad();
        HandleChurchEntryBackup();
        if (launching && Time.realtimeSinceStartup - launchStartedAt > PendingLoadTimeout)
        {
            launching = false;
        }
    }

    private void ParseToggleKey()
    {
        if (toggleKeyParsed)
        {
            return;
        }
        toggleKeyParsed = true;
        if (Enum.TryParse(Plugin.ToggleKey.Value, true, out Key parsed))
        {
            toggleKey = parsed;
        }
        else
        {
            Plugin.Log.LogWarning("Unknown toggle key '" + Plugin.ToggleKey.Value + "', using F8.");
        }
    }

    private void HandleHotkey()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || keyboard[toggleKey] == null || !keyboard[toggleKey].wasPressedThisFrame)
        {
            return;
        }

        if (open)
        {
            Close();
        }
        else
        {
            Open(IsInGame());
        }
    }

    private void HandleEscape()
    {
        if (!open || Keyboard.current == null || !Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            return;
        }
        if (ShouldIgnoreEscape)
        {
            return;
        }
        Close();
    }

    internal void Open(bool focusCurrentSlot)
    {
        if (open || pending != null || launching)
        {
            return;
        }

        if (SceneManager.GetActiveScene().name != "MainMenu" && !IsInGame())
        {
            return;
        }

        if (GameManager.Instance != null && GameManager.Instance.gameState == GameState.Loading)
        {
            return;
        }

        if (ui == null)
        {
            ui = new SaveManagerUI(this);
        }

        if (IsInGame())
        {
            if (GameManager.Instance.gameState == GameState.Running)
            {
                GameManager.Instance.PauseGame(showMenu: false);
                pausedByUs = true;
                CanvasManager.Instance.ToggleUIInputForAll(true);
            }
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        bool opened = ui.Open(focusCurrentSlot);
        if (!opened)
        {
            open = false;
            if (pausedByUs)
            {
                pausedByUs = false;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ResumeGame();
                }
            }
            return;
        }

        open = true;
        Plugin.Log.LogInfo("Save manager opened.");
    }

    internal void OpenFromMenu()
    {
        Open(focusCurrentSlot: false);
    }

    internal void SuppressLoad(int slot)
    {
        if (auto != null)
        {
            auto.SuppressForLoad(slot, 120f);
        }
    }

    internal void OnChurchEntry()
    {
        churchEntryPending = true;
        churchEntryPendingAt = Time.realtimeSinceStartup;
        nextChurchEntryAttempt = Time.realtimeSinceStartup + 2f;
    }

    private void HandleChurchEntryBackup()
    {
        if (!churchEntryPending)
        {
            return;
        }

        float now = Time.realtimeSinceStartup;
        if (now - churchEntryPendingAt > 20f)
        {
            churchEntryPending = false;
            return;
        }

        if (now < nextChurchEntryAttempt ||
            !IsInGame() ||
            !SaveCatalog.IsCurrentLocationChurch() ||
            GameManager.Instance == null ||
            GameManager.Instance.gameState == GameState.Loading)
        {
            return;
        }

        nextChurchEntryAttempt = now + 1f;
        try
        {
            if (SulfurSaveState.active != null &&
                (SulfurSaveState.active.RESUME_ENVIRONMENT == WorldEnvironmentIds.None ||
                 SaveCatalog.IsChurchEnvironment(SulfurSaveState.active.RESUME_ENVIRONMENT)))
            {
                SulfurSaveState.WriteActiveToDisk();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogDebug("Could not write the Church entry save: " + ex.Message);
        }

        int slot = SaveCatalog.CurrentSlotOrLast();
        if (auto != null && auto.BackupChurchEntryForced(slot))
        {
            churchEntryPending = false;
            Plugin.Log.LogInfo("Backed up the normal Church entry for slot " + slot + ".");
        }
    }

    internal void OnLevelStarted()
    {
        if (auto == null || !Plugin.Enabled.Value)
        {
            return;
        }

        if (suppressStageStartBackup)
        {
            suppressStageStartBackup = false;
            Plugin.Log.LogInfo("Stage-start backup skipped after loading a save.");
            return;
        }

        int slot = SaveCatalog.CurrentSlotOrLast();
        if (SaveCatalog.IsCurrentLocationChurch())
        {
            if (churchEntryPending && auto.BackupChurchEntryForced(slot))
            {
                churchEntryPending = false;
                Plugin.Log.LogInfo("Backed up the normal Church entry for slot " + slot + ".");
            }
            return;
        }

        bool created = auto.BackupNowForced(slot, SaveCatalog.StageStartTag);
        Plugin.Log.LogInfo(created
            ? "Backed up the stage-start save for slot " + slot + "."
            : "Stage-start backup skipped; the save is already stored.");
    }

    internal void OnSlotDeleted(int slot)
    {
        if (auto != null)
        {
            auto.ForgetSlot(slot);
        }

        if (pending != null && pending.TargetSlot == slot)
        {
            string staged = pending.SourcePath;
            pending = null;
            SaveCatalog.DeleteStaged(staged);
        }

        if (ui != null)
        {
            ui.Refresh();
        }
        Plugin.Log.LogInfo("Removed save manager data for deleted slot " + slot + ".");
    }

    internal void OpenFromPause()
    {
        Open(focusCurrentSlot: true);
    }

    internal void Close()
    {
        if (!open)
        {
            return;
        }

        open = false;
        if (ui != null)
        {
            ui.Close();
        }

        if (pausedByUs)
        {
            pausedByUs = false;
            if (GameManager.Instance != null)
            {
                GameManager.Instance.ResumeGame();
            }
        }
    }

    internal void CloseWindowOnly()
    {
        open = false;
        if (ui != null)
        {
            ui.Close();
        }
    }

    internal SaveEntry CreateManualSave(string name, out string error)
    {
        error = null;
        SaveEntry entry = SaveCatalog.CreateManual(name, out error);
        if (entry != null)
        {
            Notify("Save created: " + entry.Name);
            if (ui != null)
            {
                ui.SetStatus("Saved '" + entry.Name + "'.", false);
            }
        }
        return entry;
    }

    internal void DeleteSave(SaveEntry entry)
    {
        bool restored = SaveCatalog.RestoreToAuto(entry, out bool discarded, out string error);
        if (ui != null)
        {
            if (restored)
            {
                ui.SetStatus("Returned '" + entry.Name + "' to automatic backups.", false);
            }
            else if (discarded)
            {
                ui.SetStatus("Discarded '" + entry.Name +
                             "'; it is older than the automatic backups.", false);
            }
            else
            {
                ui.SetStatus(error ?? "Could not return the save to automatic backups.", true);
            }
            ui.Refresh();
        }

        if (restored)
        {
            Notify("Save returned to automatic backups: " + entry.Name);
        }
    }

    internal void LoadSave(SaveEntry entry)
    {
        if (entry == null || !entry.Valid || launching)
        {
            return;
        }

        // The act of loading must not add autos, including writes made while
        // leaving the current run.
        auto.SuppressForLoad(SaveCatalog.CurrentSlotOrLast(), 300f);

        // Copy the selected snapshot out of the auto/manual folders before
        // doing anything else. Leaving the run writes a fresh save, which can
        // trim the oldest auto backup if it is the one being loaded.
        string staged = null;
        if (entry.Kind != SaveKind.GameSlot)
        {
            staged = SaveCatalog.StageSnapshot(entry, out string stageError);
            if (staged == null)
            {
                if (ui != null)
                {
                    ui.SetStatus(stageError ?? "Could not read the selected save.", true);
                    ui.Refresh();
                }
                return;
            }
        }

        if (IsInGame())
        {
            int targetSlot = entry.Kind == SaveKind.GameSlot
                ? entry.Slot
                : SaveCatalog.CurrentSlotOrLast();
            auto.SuppressForLoad(targetSlot, 300f);
            PrepareForLeavingGame(backup: false);
            pending = new PendingLoad
            {
                TargetSlot = targetSlot,
                SourcePath = staged,
                Name = entry.Name
            };
            pendingStartedAt = Time.realtimeSinceStartup;
            nextPendingRetry = Time.unscaledTime + 0.75f;
            CloseWindowOnly();
            if (GameManager.Instance != null)
            {
                GameManager.Instance.GoToMainMenu(preserveInventory: true);
            }
            return;
        }

        int slot = entry.Slot;
        auto.SuppressForLoad(slot, 300f);
        if (staged != null)
        {
            var stagedEntry = new SaveEntry
            {
                Kind = entry.Kind,
                Slot = slot,
                FilePath = staged,
                Name = entry.Name,
                Valid = true
            };
            bool loaded = SaveCatalog.LoadIntoSlot(stagedEntry, slot, out string error);
            SaveCatalog.DeleteStaged(staged);
            if (!loaded)
            {
                if (ui != null)
                {
                    ui.SetStatus(error ?? "Could not load the save.", true);
                    ui.Refresh();
                }
                return;
            }
        }

        MenuManager menu = UnityEngine.Object.FindAnyObjectByType<MenuManager>();
        if (menu == null)
        {
            pending = new PendingLoad
            {
                TargetSlot = slot,
                SourcePath = null,
                Name = entry.Name
            };
            pendingStartedAt = Time.realtimeSinceStartup;
            nextPendingRetry = Time.unscaledTime + 0.5f;
            CloseWindowOnly();
            return;
        }

        CloseWindowOnly();
        StartCoroutine(LaunchSlotRoutine(slot, entry.Name, menu, alreadyFaded: false));
    }

    internal bool RenameSave(SaveEntry entry, string newName, out string error)
    {
        return SaveCatalog.RenameEntry(entry, newName, out error);
    }

    internal void PromoteSave(SaveEntry entry)
    {
        SaveEntry promoted = SaveCatalog.PromoteAuto(entry, out string error);
        if (promoted != null)
        {
            Notify("Autosave kept as permanent save: " + promoted.Name);
            if (ui != null)
            {
                ui.SetStatus("Kept autosave as '" + promoted.Name + "'.", false);
                ui.Refresh();
            }
            return;
        }

        if (ui != null)
        {
            ui.SetStatus(error ?? "Could not keep the autosave.", true);
            ui.Refresh();
        }
    }

    private void HandlePendingLoad()
    {
        if (pending == null)
        {
            return;
        }

        if (Time.realtimeSinceStartup - pendingStartedAt > PendingLoadTimeout)
        {
            PendingLoad abandoned = pending;
            pending = null;
            SaveCatalog.DeleteStaged(abandoned.SourcePath);
            Plugin.Log.LogWarning("Queued load of slot " + abandoned.TargetSlot + " timed out.");
            Notify("The save load timed out. Please try again.");
            if (IsInGame() && pausedByUs)
            {
                pausedByUs = false;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ResumeGame();
                }
            }
            if (SceneManager.GetActiveScene().name == "MainMenu")
            {
                Open(false);
                if (ui != null)
                {
                    ui.SetStatus("The save load timed out. Please try again.", true);
                }
            }
            return;
        }

        if (Time.unscaledTime < nextPendingRetry)
        {
            return;
        }

        if (SceneManager.GetActiveScene().name != "MainMenu")
        {
            nextPendingRetry = Time.unscaledTime + 0.5f;
            return;
        }

        MenuManager menu = UnityEngine.Object.FindAnyObjectByType<MenuManager>();
        if (menu == null)
        {
            nextPendingRetry = Time.unscaledTime + 0.5f;
            return;
        }

        PendingLoad load = pending;
        pending = null;

        if (!string.IsNullOrEmpty(load.SourcePath))
        {
            bool loaded = SaveCatalog.LoadIntoSlot(new SaveEntry
            {
                Kind = SaveKind.Manual,
                Slot = load.TargetSlot,
                FilePath = load.SourcePath,
                Name = load.Name,
                Valid = true
            }, load.TargetSlot, out string error);
            SaveCatalog.DeleteStaged(load.SourcePath);

            if (!loaded)
            {
                Plugin.Log.LogWarning("Queued load failed: " + error);
                Notify("Could not load save: " + error);
                menu.FadeToBlack(state: false);
                Open(false);
                if (ui != null)
                {
                    ui.SetStatus(error ?? "Could not load the save.", true);
                }
                return;
            }
        }

        auto.SuppressForLoad(load.TargetSlot);
        Plugin.Log.LogInfo("Starting queued load of slot " + load.TargetSlot + ".");
        StartCoroutine(LaunchSlotRoutine(load.TargetSlot, load.Name, menu, alreadyFaded: true));
    }

    private IEnumerator LaunchSlotRoutine(int slot, string name, MenuManager menu, bool alreadyFaded)
    {
        launching = true;
        launchStartedAt = Time.realtimeSinceStartup;
        auto.SuppressForLoad(slot, 300f);
        PlayerProgress.illegalTransitionSave = true;

        if (menu != null)
        {
            // The save manager has already closed; keep the menu black while
            // the save is loaded and replace its spinner with the game's own
            // stage loading screen.
            menu.FadeToBlack(state: true);
            menu.StopAllCoroutines();
            try
            {
                LoadingSymbol symbol = StaticInstance<LoadingSymbol>.Instance;
                if (symbol != null)
                {
                    symbol.Hide();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogDebug("Could not hide the menu loading symbol: " + ex.Message);
            }
            try
            {
                AudioSettingsManager audio = StaticInstance<AudioSettingsManager>.Instance;
                if (audio != null)
                {
                    audio.ActivateLoadingAudioMixerSnapshot();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogDebug("Could not switch to the loading audio snapshot: " + ex.Message);
            }
        }

        if (!alreadyFaded)
        {
            yield return new WaitForSecondsRealtime(0.5f);
        }

        IEnumerator<SulfurSaveState> loader = SulfurSaveState.ReadFromDisk(slot, backup: false);
        while (loader.MoveNext())
        {
            yield return null;
        }

        SulfurSaveState loaded = loader.Current;
        if (loaded == null || loaded.loadResult != LoadResults.OK)
        {
            string error = loaded == null ? "unknown data" : loaded.loadResult.ToString();
            Plugin.Log.LogWarning("Could not launch slot " + slot + ": " + error);
            Notify("Could not load save: " + error);
            launching = false;
            if (menu != null)
            {
                menu.FadeToBlack(state: false);
            }
            Open(false);
            if (ui != null)
            {
                ui.SetStatus(error, true);
            }
            yield break;
        }

        // Mirror MenuManager.LaunchGameForSlotRoutine up to the scene load,
        // but go straight to GameScene so the native stage loading screen is
        // shown instead of the main-menu loading symbol.
        SulfurSaveState.active = loaded;
        SulfurSaveState.active.VERSION = SulfurSaveState.CURRENT_VERSION;
        SulfurSaveState.EnsureActiveFileExistence();
        SulfurSaveState.WriteActiveToDisk();
        PlayerPrefs.SetInt("SaveSlotManager_LastSlot", slot);
        suppressStageStartBackup = true;
        Plugin.Log.LogInfo("Opening '" + name + "' in slot " + slot +
                           " through the native loading screen.");
        Addressables.LoadSceneAsync("Scenes/GameScene.unity");
    }

    internal bool QuitToMenuPreservingSave()
    {
        if (!Plugin.PreserveOnQuit.Value || GameManager.Instance == null)
        {
            return false;
        }

        auto.SuppressForLoad(SaveCatalog.CurrentSlotOrLast(), 120f);
        PrepareForLeavingGame(backup: false);
        if (CanvasManager.Instance != null)
        {
            CanvasManager.Instance.HidePauseMenu();
        }
        GameManager.Instance.GoToMainMenu(preserveInventory: true);
        return true;
    }

    private void PrepareForLeavingGame(bool backup = true)
    {
        if (GameManager.Instance == null)
        {
            return;
        }

        try
        {
            if (GameManager.Instance.PlayerObject != null)
            {
                GameManager.Instance.SaveInventoryData();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not write the current game before leaving: " + ex.Message);
        }

        try
        {
            SaveCatalog.RepointActiveToLiveArea();
            if (SulfurSaveState.active != null)
            {
                SulfurSaveState.WriteActiveToDisk();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not update the current save location before leaving: " + ex.Message);
        }

        if (backup)
        {
            int slot = SaveCatalog.CurrentSlotOrLast();
            auto.BackupNow(slot);
        }
    }

    internal void OnSaveWritten(int slot)
    {
        if (auto != null)
        {
            auto.RequestBackup(slot);
        }
    }

    internal void OnAutoBackupCreated()
    {
        if (ui != null && open)
        {
            ui.Refresh();
        }
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (ui != null)
        {
            ui.Destroy();
            ui = null;
        }
        open = false;
        pausedByUs = false;

        if (scene.name == "MainMenu")
        {
            suppressStageStartBackup = false;
            nextPendingRetry = Time.unscaledTime + 0.2f;
            Plugin.Log.LogInfo("Main menu loaded; save manager ready.");
        }
        else if (scene.name == "GameScene")
        {
            launching = false;
        }
    }

    private static bool IsInGame()
    {
        return GameManager.Instance != null &&
               SceneManager.GetActiveScene().name == "GameScene";
    }

    internal static void Notify(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        Plugin.Log.LogInfo(message);
        if (!Plugin.Notify.Value)
        {
            return;
        }

        try
        {
            if (UIManager.Instance != null)
            {
                UIManager.Instance.ShowSmallAlert(message);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogDebug("In-game notification failed: " + ex.Message);
        }
    }
}
