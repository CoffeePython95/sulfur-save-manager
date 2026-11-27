using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.UI;
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace SulfurSaveManager;

internal sealed class SaveManagerController : MonoBehaviour
{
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
    private float nextPendingRetry;
    private bool subscribed;

    internal bool IsOpen => open;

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
        Close();
    }

    internal void Open(bool focusCurrentSlot)
    {
        if (open)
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

        open = true;
        ui.Open(focusCurrentSlot);
        Plugin.Log.LogInfo("Save manager opened.");
    }

    internal void OpenFromMenu()
    {
        Open(focusCurrentSlot: false);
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
        if (SaveCatalog.MoveToTrash(entry, out string error))
        {
            if (ui != null)
            {
                ui.SetStatus("Moved '" + entry.Name + "' to the trash folder.", false);
                ui.Refresh();
            }
        }
        else if (ui != null)
        {
            ui.SetStatus(error ?? "Could not delete the save.", true);
        }
    }

    internal void LoadSave(SaveEntry entry)
    {
        if (entry == null || !entry.Valid)
        {
            return;
        }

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
            PrepareForLeavingGame();
            pending = new PendingLoad
            {
                TargetSlot = targetSlot,
                SourcePath = staged,
                Name = entry.Name
            };
            nextPendingRetry = Time.unscaledTime + 0.75f;
            CloseWindowOnly();
            if (GameManager.Instance != null)
            {
                GameManager.Instance.GoToMainMenu(preserveInventory: true);
            }
            return;
        }

        int slot = entry.Slot;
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

        if (!TryLaunchSlot(slot))
        {
            pending = new PendingLoad
            {
                TargetSlot = slot,
                SourcePath = null,
                Name = entry.Name
            };
            nextPendingRetry = Time.unscaledTime + 0.5f;
            CloseWindowOnly();
            if (ui != null)
            {
                ui.SetStatus("Loading slot " + slot + "...", false);
            }
        }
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

    private bool TryLaunchSlot(int slot)
    {
        MenuManager menu = UnityEngine.Object.FindAnyObjectByType<MenuManager>();
        if (menu == null)
        {
            return false;
        }

        CloseWindowOnly();
        menu.LaunchGameForSlot(slot, newSave: false, difficulty: null, cheatsEnabled: null);
        return true;
    }

    private void HandlePendingLoad()
    {
        if (pending == null || Time.unscaledTime < nextPendingRetry)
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
                Open(false);
                if (ui != null)
                {
                    ui.SetStatus(error ?? "Could not load the save.", true);
                }
                return;
            }
        }

        Plugin.Log.LogInfo("Starting queued load of slot " + load.TargetSlot + ".");
        menu.LaunchGameForSlot(load.TargetSlot, newSave: false, difficulty: null, cheatsEnabled: null);
    }

    internal bool QuitToMenuPreservingSave()
    {
        if (!Plugin.PreserveOnQuit.Value || GameManager.Instance == null)
        {
            return false;
        }

        PrepareForLeavingGame();
        if (CanvasManager.Instance != null)
        {
            CanvasManager.Instance.HidePauseMenu();
        }
        GameManager.Instance.GoToMainMenu(preserveInventory: true);
        return true;
    }

    private void PrepareForLeavingGame()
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
            else if (SulfurSaveState.active != null)
            {
                SulfurSaveState.WriteActiveToDisk();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not write the current game before leaving: " + ex.Message);
            try
            {
                if (SulfurSaveState.active != null)
                {
                    SulfurSaveState.WriteActiveToDisk();
                }
            }
            catch
            {
            }
        }

        int slot = SaveCatalog.CurrentSlotOrLast();
        auto.BackupNow(slot);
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
            nextPendingRetry = Time.unscaledTime + 0.5f;
            Plugin.Log.LogInfo("Main menu loaded; save manager ready (F8).");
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
