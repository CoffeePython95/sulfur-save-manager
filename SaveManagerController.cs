using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.UI;
using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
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
    private bool subscribed;
    private GameObject loadingOverlay;
    private TextMeshProUGUI loadingOverlayText;
    private bool overlayActive;
    private float overlayShownAt;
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
        if (loadingOverlay != null)
        {
            UnityEngine.Object.Destroy(loadingOverlay);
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
        if (overlayActive && Time.realtimeSinceStartup - overlayShownAt > 20f)
        {
            HideLoadingOverlay();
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
        if (open || pending != null || overlayActive)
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
            HideLoadingOverlay();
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
            ShowLoadingOverlay("LOADING SAVE...");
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

        if (!TryLaunchSlot(slot))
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
            if (ui != null)
            {
                ui.SetStatus("Loading slot " + slot + "...", false);
            }
        }
    }

    internal bool RenameSave(SaveEntry entry, string newName, out string error)
    {
        return SaveCatalog.RenameEntry(entry, newName, out error);
    }

    internal void DemoteSave(SaveEntry entry)
    {
        SaveEntry demoted = SaveCatalog.DemoteToAuto(entry, out string error);
        if (demoted != null)
        {
            Notify("Save returned to automatic backups: " + demoted.Name);
            if (ui != null)
            {
                ui.SetStatus("Returned '" + demoted.Name + "' to automatic backups.", false);
                ui.Refresh();
            }
            return;
        }

        if (ui != null)
        {
            ui.SetStatus(error ?? "Could not make the save automatic again.", true);
            ui.Refresh();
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
        auto.SuppressForLoad(slot);
        menu.LaunchGameForSlot(slot, newSave: false, difficulty: null, cheatsEnabled: null);
        return true;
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
            HideLoadingOverlay();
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
                HideLoadingOverlay();
                Notify("Could not load save: " + error);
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
        menu.LaunchGameForSlot(load.TargetSlot, newSave: false, difficulty: null, cheatsEnabled: null);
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
            nextPendingRetry = Time.unscaledTime + 0.2f;
            Plugin.Log.LogInfo("Main menu loaded; save manager ready.");
        }
        else if (scene.name == "GameScene" && overlayActive)
        {
            StartCoroutine(HideLoadingOverlayAfter(0.75f));
        }
    }

    private IEnumerator HideLoadingOverlayAfter(float delay)
    {
        yield return new WaitForSecondsRealtime(delay);
        HideLoadingOverlay();
    }

    private void ShowLoadingOverlay(string message)
    {
        if (loadingOverlay == null)
        {
            BuildLoadingOverlay();
        }
        if (loadingOverlay == null)
        {
            return;
        }

        loadingOverlay.SetActive(true);
        loadingOverlay.transform.SetAsLastSibling();
        if (loadingOverlayText != null)
        {
            loadingOverlayText.text = message ?? "LOADING...";
        }
        overlayActive = true;
        overlayShownAt = Time.realtimeSinceStartup;
    }

    private void HideLoadingOverlay()
    {
        overlayActive = false;
        if (loadingOverlay != null)
        {
            loadingOverlay.SetActive(false);
        }
    }

    private void BuildLoadingOverlay()
    {
        loadingOverlay = new GameObject("SulfurSaveManagerLoadingOverlay", typeof(RectTransform),
            typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        UnityEngine.Object.DontDestroyOnLoad(loadingOverlay);

        Canvas canvas = loadingOverlay.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50000;

        CanvasScaler scaler = loadingOverlay.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        GameObject black = new GameObject("Black", typeof(RectTransform), typeof(Image));
        RectTransform blackRect = black.GetComponent<RectTransform>();
        blackRect.SetParent(loadingOverlay.transform, false);
        blackRect.anchorMin = Vector2.zero;
        blackRect.anchorMax = Vector2.one;
        blackRect.offsetMin = Vector2.zero;
        blackRect.offsetMax = Vector2.zero;
        Image blackImage = black.GetComponent<Image>();
        blackImage.color = Color.black;
        blackImage.raycastTarget = true;

        GameObject textObject = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
        RectTransform textRect = textObject.GetComponent<RectTransform>();
        textRect.SetParent(loadingOverlay.transform, false);
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(0f, 40f);
        textRect.offsetMax = new Vector2(0f, -260f);

        loadingOverlayText = textObject.GetComponent<TextMeshProUGUI>();
        TMP_FontAsset font = TMP_Settings.defaultFontAsset;
        if (font == null)
        {
            TMP_Text[] existing = UnityEngine.Object.FindObjectsByType<TMP_Text>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (TMP_Text text in existing)
            {
                if (text != null && text.font != null)
                {
                    font = text.font;
                    break;
                }
            }
        }
        if (font != null)
        {
            loadingOverlayText.font = font;
        }
        loadingOverlayText.fontSize = 30f;
        loadingOverlayText.color = new Color(0.96f, 0.79f, 0.28f, 1f);
        loadingOverlayText.alignment = TextAlignmentOptions.Center;
        loadingOverlayText.text = "LOADING SAVE...";

        loadingOverlay.SetActive(false);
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
