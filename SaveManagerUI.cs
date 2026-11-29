using PerfectRandom.Sulfur.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SulfurSaveManager;

internal sealed class SaveManagerUI
{
    private static readonly Color Background = new Color(0.055f, 0.055f, 0.065f, 1f);
    private static readonly Color Panel = new Color(0.085f, 0.085f, 0.10f, 1f);
    private static readonly Color PanelLight = new Color(0.14f, 0.14f, 0.16f, 1f);
    private static readonly Color Row = new Color(0.12f, 0.12f, 0.14f, 1f);
    private static readonly Color RowAlt = new Color(0.095f, 0.095f, 0.115f, 1f);
    private static readonly Color Text = new Color(0.92f, 0.92f, 0.90f, 1f);
    private static readonly Color Muted = new Color(0.62f, 0.62f, 0.62f, 1f);
    private static readonly Color Accent = new Color(0.96f, 0.79f, 0.28f, 1f);
    private static readonly Color Danger = new Color(0.80f, 0.28f, 0.28f, 1f);

    private readonly SaveManagerController controller;
    private readonly List<GameObject> rows = new List<GameObject>();
    private GameObject root;
    private TMP_InputField nameInput;
    private TextMeshProUGUI statusText;
    private TextMeshProUGUI infoText;
    private TextMeshProUGUI footerText;
    private RectTransform listContent;
    private SmoothScrollRect scroll;
    private TMP_FontAsset font;
    private TMP_InputField activeNameInput;
    private int escapeHandledFrame = -1;
    private int expandedSlot = -1;
    private bool built;

    internal SaveManagerUI(SaveManagerController controller)
    {
        this.controller = controller;
    }

    internal bool IsEditingName => activeNameInput != null && activeNameInput.isFocused;
    internal bool ShouldIgnoreEscape => IsEditingName || Time.frameCount == escapeHandledFrame;

    internal bool Open(bool focusCurrentSlot)
    {
        try
        {
            EnsureBuilt();
            if (root == null)
            {
                return false;
            }

            root.SetActive(true);
            root.transform.SetAsLastSibling();
            expandedSlot = focusCurrentSlot && SulfurSaveState.active != null
                ? SulfurSaveState.active.slotIndex
                : -1;

            if (nameInput != null && string.IsNullOrWhiteSpace(nameInput.text))
            {
                nameInput.text = DefaultSaveName;
            }

            Refresh();
            Canvas.ForceUpdateCanvases();
            if (scroll != null)
            {
                scroll.verticalNormalizedPosition = 1f;
            }
            SetStatus("Expand a slot to see its manual saves and automatic backups.", false);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError("Could not open the save manager UI: " + ex);
            Destroy();
            return false;
        }
    }

    internal void Close()
    {
        if (activeNameInput != null)
        {
            activeNameInput.DeactivateInputField();
            activeNameInput = null;
        }
        SetTextCursor(false);
        if (root != null)
        {
            root.SetActive(false);
        }
    }

    internal void Destroy()
    {
        if (activeNameInput != null)
        {
            activeNameInput.DeactivateInputField();
            activeNameInput = null;
        }
        SetTextCursor(false);
        if (root != null)
        {
            UnityEngine.Object.Destroy(root);
        }
        root = null;
        nameInput = null;
        activeNameInput = null;
        statusText = null;
        infoText = null;
        footerText = null;
        listContent = null;
        scroll = null;
        rows.Clear();
        expandedSlot = -1;
        built = false;
    }

    internal void Refresh()
    {
        EnsureBuilt();
        if (root == null)
        {
            return;
        }

        if (activeNameInput != null)
        {
            activeNameInput.DeactivateInputField();
            activeNameInput = null;
        }
        SetTextCursor(false);
        if (scroll != null)
        {
            scroll.StopSmoothing();
        }

        SaveCatalog.EnsureFolders();
        foreach (GameObject row in rows)
        {
            if (row != null)
            {
                // Detach first so the layout group does not include rows that
                // are waiting for the end-of-frame Destroy.
                row.SetActive(false);
                row.transform.SetParent(null, false);
                UnityEngine.Object.Destroy(row);
            }
        }
        rows.Clear();

        List<SaveEntry> gameSlots = SaveCatalog.GetGameSlots();
        List<SaveEntry> manual = SaveCatalog.GetManual();
        List<SaveEntry> auto = SaveCatalog.GetAuto();
        Dictionary<int, List<SaveEntry>> manualBySlot = GroupBySlot(manual);
        Dictionary<int, List<SaveEntry>> autoBySlot = GroupBySlot(auto);

        var slotIds = new SortedSet<int>();
        foreach (SaveEntry entry in gameSlots)
        {
            slotIds.Add(entry.Slot);
        }
        foreach (int slot in manualBySlot.Keys)
        {
            slotIds.Add(slot);
        }
        foreach (int slot in autoBySlot.Keys)
        {
            slotIds.Add(slot);
        }

        if (expandedSlot > 0 && !slotIds.Contains(expandedSlot))
        {
            expandedSlot = -1;
        }

        if (slotIds.Count == 0)
        {
            AddEmptyRow("No saves yet. Start a run, or use Create Save.");
        }
        else
        {
            foreach (int slot in slotIds)
            {
                SaveEntry gameSlot = gameSlots.Find(delegate(SaveEntry s) { return s.Slot == slot; });
                List<SaveEntry> manuals = GetList(manualBySlot, slot);
                List<SaveEntry> autos = GetList(autoBySlot, slot);
                AddSlotHeaderRow(slot, gameSlot, manuals, autos);

                if (expandedSlot != slot)
                {
                    continue;
                }

                var entries = new List<SaveEntry>(manuals.Count + autos.Count);
                entries.AddRange(manuals);
                entries.AddRange(autos);
                entries.Sort(delegate(SaveEntry a, SaveEntry b) { return b.Created.CompareTo(a.Created); });

                if (entries.Count == 0)
                {
                    AddEmptySubRow(slot);
                }
                else
                {
                    foreach (SaveEntry entry in entries)
                    {
                        AddSaveRow(entry);
                    }
                }
            }
        }

        int interval = Plugin.AutoBackupMinInterval.Value;
        string cadence = interval > 0
            ? "at most every " + interval + " min"
            : "one per game save";
        string churchInfo = interval > 0
            ? "entry + rolling + " + interval + "-min checkpoint"
            : "entry + rolling";
        infoText.text = "Autosave: " + (Plugin.AutoBackupEnabled.Value ? "ON" : "OFF") +
                        "  -  " + cadence +
                        "  -  Church: " + churchInfo +
                        "  -  " + (Plugin.AutoBackupMax.Value == 0 ? "all" : Plugin.AutoBackupMax.Value.ToString()) +
                        " auto total  -  unlimited permanent  -  " + manual.Count + " permanent, " + auto.Count + " auto";
        footerText.text = "Save folder: " + SaveCatalog.RootDir;

        if (listContent != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(listContent);
        }
        Canvas.ForceUpdateCanvases();
    }

    internal void SetStatus(string text, bool error)
    {
        if (statusText == null)
        {
            return;
        }
        statusText.text = text ?? "";
        statusText.color = error ? Danger : Accent;
        if (error)
        {
            Plugin.Log.LogWarning(text);
        }
    }

    private string DefaultSaveName
    {
        get
        {
            string location = SaveCatalog.CurrentManualLocationName();
            return string.IsNullOrEmpty(location)
                ? "Manual " + DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                : location;
        }
    }

    private static Dictionary<int, List<SaveEntry>> GroupBySlot(List<SaveEntry> entries)
    {
        var result = new Dictionary<int, List<SaveEntry>>();
        foreach (SaveEntry entry in entries)
        {
            if (!result.TryGetValue(entry.Slot, out List<SaveEntry> list))
            {
                list = new List<SaveEntry>();
                result[entry.Slot] = list;
            }
            list.Add(entry);
        }
        return result;
    }

    private static List<SaveEntry> GetList(Dictionary<int, List<SaveEntry>> map, int slot)
    {
        return map.TryGetValue(slot, out List<SaveEntry> list) ? list : new List<SaveEntry>();
    }

    private void EnsureBuilt()
    {
        if (built && root != null)
        {
            return;
        }
        if (root != null)
        {
            // A previous build failed partway through.
            UnityEngine.Object.Destroy(root);
            root = null;
        }

        font = TMP_Settings.defaultFontAsset;
        if (font == null)
        {
            font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
        }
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
        Plugin.Log.LogDebug("Save manager UI font: " + (font != null ? font.name : "TMP default"));

        root = new GameObject("SulfurSaveManagerCanvas", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        root.SetActive(false);
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        RectTransform backdrop = Stretch(root.transform, "Backdrop");
        Image backdropImage = backdrop.gameObject.AddComponent<Image>();
        backdropImage.color = new Color(0f, 0f, 0f, 0.70f);
        backdropImage.raycastTarget = true;

        RectTransform panel = CreateRect(root.transform, "Panel", new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1200f, 800f));
        Image panelImage = panel.gameObject.AddComponent<Image>();
        panelImage.color = Panel;
        Outline outline = panel.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(Accent.r, Accent.g, Accent.b, 0.35f);
        outline.effectDistance = new Vector2(2f, -2f);

        TextMeshProUGUI title = CreateText(panel, "Title", "SULFUR SAVE MANAGER",
            32f, TextAlignmentOptions.Left, Text);
        SetRect(title.rectTransform, 32f, 16f, 760f, 46f);
        title.fontStyle = FontStyles.Bold;

        TextMeshProUGUI subtitle = CreateText(panel, "Subtitle",
            "Save slots with manual saves and automatic backups", 17f, TextAlignmentOptions.Left, Muted);
        SetRect(subtitle.rectTransform, 32f, 58f, 760f, 24f);

        Button close = MakeButton(panel, "Close", "X", 1144f, 16f, 42f, 42f, Close,
            new Color(0.20f, 0.20f, 0.22f, 1f), 20f);
        close.GetComponentInChildren<TextMeshProUGUI>().color = Text;

        nameInput = MakeInput(panel, 32f, 90f, 700f, 44f);
        nameInput.text = DefaultSaveName;
        nameInput.onSubmit.AddListener(delegate { CreateManualSave(); });

        MakeButton(panel, "CreateSave", "CREATE SAVE", 744f, 90f, 190f, 44f,
            CreateManualSave, Accent, 17f, Background);
        MakeButton(panel, "Folder", "OPEN FOLDER", 946f, 90f, 190f, 44f,
            SaveCatalog.OpenFolder, PanelLight, 16f);

        infoText = CreateText(panel, "Info", "", 16f, TextAlignmentOptions.Left, Muted);
        SetRect(infoText.rectTransform, 32f, 148f, 1136f, 24f);
        infoText.overflowMode = TextOverflowModes.Ellipsis;

        RectTransform listRoot = CreateRect(panel, "List", new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), new Vector2(0f, -178f), new Vector2(-64f, 520f));
        listRoot.offsetMin = new Vector2(32f, listRoot.offsetMin.y);
        listRoot.offsetMax = new Vector2(-32f, listRoot.offsetMax.y);
        Image listBackground = listRoot.gameObject.AddComponent<Image>();
        listBackground.color = new Color(0.045f, 0.045f, 0.055f, 1f);

        RectTransform viewport = Stretch(listRoot, "Viewport");
        viewport.offsetMin = new Vector2(1f, 1f);
        viewport.offsetMax = new Vector2(-14f, -1f);
        viewport.gameObject.AddComponent<RectMask2D>();

        listContent = CreateRect(viewport, "Content", new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
        listContent.offsetMin = new Vector2(0f, listContent.offsetMin.y);
        listContent.offsetMax = new Vector2(0f, listContent.offsetMax.y);
        VerticalLayoutGroup layout = listContent.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(8, 8, 8, 8);
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        ContentSizeFitter fitter = listContent.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll = listRoot.gameObject.AddComponent<SmoothScrollRect>();
        scroll.content = listContent;
        scroll.viewport = viewport;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Elastic;
        scroll.elasticity = 0.1f;
        scroll.inertia = true;
        scroll.decelerationRate = 0.135f;
        scroll.scrollSensitivity = 30f;

        RectTransform scrollbarRect = CreateRect(listRoot, "Scrollbar", new Vector2(1f, 0f),
            new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(-3f, 0f), new Vector2(10f, -8f));
        Image scrollbarBackground = scrollbarRect.gameObject.AddComponent<Image>();
        scrollbarBackground.color = new Color(0.06f, 0.06f, 0.07f, 1f);
        Scrollbar scrollbar = scrollbarRect.gameObject.AddComponent<Scrollbar>();
        RectTransform slidingArea = Stretch(scrollbarRect, "Sliding Area");
        slidingArea.offsetMin = new Vector2(2f, 2f);
        slidingArea.offsetMax = new Vector2(-2f, -2f);
        RectTransform handle = Stretch(slidingArea, "Handle");
        Image handleImage = handle.gameObject.AddComponent<Image>();
        handleImage.color = new Color(0.45f, 0.42f, 0.30f, 1f);
        scrollbar.handleRect = handle;
        scrollbar.targetGraphic = handleImage;
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        scroll.verticalScrollbar = scrollbar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

        statusText = CreateText(panel, "Status", "", 17f, TextAlignmentOptions.Left, Accent);
        SetRect(statusText.rectTransform, 32f, 704f, 1136f, 26f);

        footerText = CreateText(panel, "Footer", "", 14f, TextAlignmentOptions.Left, Muted);
        SetRect(footerText.rectTransform, 32f, 736f, 1136f, 22f);
        footerText.overflowMode = TextOverflowModes.Overflow;

        root.SetActive(false);
        built = true;
    }

    private void AddEmptyRow(string message)
    {
        RectTransform row = CreateRect(listContent, "Empty", new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
        LayoutElement element = row.gameObject.AddComponent<LayoutElement>();
        element.minHeight = 56f;
        element.preferredHeight = 56f;
        TextMeshProUGUI text = CreateText(row, "Text", message, 18f, TextAlignmentOptions.Center, Muted);
        Fill(text.rectTransform);
        rows.Add(row.gameObject);
    }

    private void AddSlotHeaderRow(int slot, SaveEntry gameSlot, List<SaveEntry> manuals, List<SaveEntry> autos)
    {
        RectTransform row = CreateRect(listContent, "Slot_" + slot, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
        LayoutElement element = row.gameObject.AddComponent<LayoutElement>();
        element.minHeight = 78f;
        element.preferredHeight = 78f;
        element.flexibleWidth = 1f;

        Image background = row.gameObject.AddComponent<Image>();
        background.color = slot % 2 == 0 ? PanelLight : new Color(0.12f, 0.12f, 0.14f, 1f);
        background.raycastTarget = true;

        Button rowButton = row.gameObject.AddComponent<Button>();
        rowButton.targetGraphic = background;
        rowButton.onClick.AddListener(delegate
        {
            expandedSlot = expandedSlot == slot ? -1 : slot;
            Refresh();
        });

        bool expanded = expandedSlot == slot;
        TextMeshProUGUI arrow = CreateText(row, "Arrow", expanded ? "-" : "+", 24f,
            TextAlignmentOptions.Center, Accent);
        SetRect(arrow.rectTransform, 12f, 24f, 24f, 28f);

        TextMeshProUGUI title = CreateText(row, "Title", "Slot " + slot, 23f,
            TextAlignmentOptions.Left, Text);
        SetRect(title.rectTransform, 44f, 10f, 430f, 30f);
        title.fontStyle = FontStyles.Bold;

        string summary = BuildSlotSummary(gameSlot, manuals, autos);
        TextMeshProUGUI info = CreateText(row, "Info", summary, 15f, TextAlignmentOptions.Left, Muted);
        SetRect(info.rectTransform, 44f, 42f, 700f, 22f);
        info.overflowMode = TextOverflowModes.Ellipsis;

        if (gameSlot != null)
        {
            Button load = MakeButton(row, "LoadSlot", gameSlot.Valid ? "LOAD" : "INVALID",
                -56f, 16f, 140f, 46f, delegate { controller.LoadSave(gameSlot); },
                gameSlot.Valid ? new Color(0.20f, 0.36f, 0.24f, 1f) : new Color(0.22f, 0.22f, 0.22f, 1f),
                18f, gameSlot.Valid ? Text : Muted);
            AnchorRight(load.GetComponent<RectTransform>(), -56f, 0f, 140f, 46f);
            Outline loadBorder = load.gameObject.AddComponent<Outline>();
            loadBorder.effectColor = new Color(0.78f, 0.78f, 0.78f, 0.55f);
            loadBorder.effectDistance = new Vector2(2f, -2f);
            load.interactable = gameSlot.Valid;
        }

        rows.Add(row.gameObject);
    }

    private string BuildSlotSummary(SaveEntry gameSlot, List<SaveEntry> manuals, List<SaveEntry> autos)
    {
        string backupInfo = manuals.Count + " permanent, " + autos.Count + " auto";
        if (gameSlot == null)
        {
            return "No current game save  -  " + backupInfo;
        }

        if (!gameSlot.Valid)
        {
            return "Game save is damaged  -  " + (gameSlot.Error ?? "unknown error") + "  -  " + backupInfo;
        }

        return "Game save  -  " + gameSlot.Created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
               "  -  " + gameSlot.Difficulty + "  -  " + FormatPlaytime(gameSlot.PlayTime) +
               "  -  " + backupInfo;
    }

    private void AddEmptySubRow(int slot)
    {
        RectTransform row = CreateRect(listContent, "EmptySlot_" + slot, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
        LayoutElement element = row.gameObject.AddComponent<LayoutElement>();
        element.minHeight = 46f;
        element.preferredHeight = 46f;
        TextMeshProUGUI text = CreateText(row, "Text", "No manual or automatic saves for this slot yet.",
            16f, TextAlignmentOptions.Left, Muted);
        SetRect(text.rectTransform, 52f, 12f, 900f, 22f);
        rows.Add(row.gameObject);
    }

    private void AddSaveRow(SaveEntry entry)
    {
        int index = rows.Count;
        RectTransform row = CreateRect(listContent, "Save_" + index, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
        LayoutElement element = row.gameObject.AddComponent<LayoutElement>();
        element.minHeight = 66f;
        element.preferredHeight = 66f;
        element.flexibleWidth = 1f;

        RectTransform backgroundRect = CreateRect(row, "Background", Vector2.zero, Vector2.one,
            new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
        backgroundRect.offsetMin = new Vector2(44f, 0f);
        backgroundRect.offsetMax = new Vector2(-44f, 0f);
        Image background = backgroundRect.gameObject.AddComponent<Image>();
        background.color = index % 2 == 0 ? Row : RowAlt;
        background.raycastTarget = false;

        // Left keep control: a white block for automatic saves and a thin gold
        // pressed-in strip for permanent saves.
        bool isAuto = entry.Kind == SaveKind.Auto;
        if (isAuto)
        {
            Button keep = MakeButton(row, "KeepMark", "", 14f, 11f, 30f, 44f,
                delegate { controller.PromoteSave(entry); },
                new Color(0.88f, 0.88f, 0.88f, 1f), 15f, Background);
            ApplyIndicatorRounding(keep.GetComponent<Image>(), true);
            ShowIconOnHover(keep, AddCheckIcon(keep, 22f, Background));

            // Pressed-in, non-interactive state of the red X control.
            RectTransform pressedRemove = CreateRect(row, "RemoveMark", new Vector2(1f, 0f), new Vector2(1f, 1f),
                new Vector2(1f, 0.5f), new Vector2(-38f, 0f), new Vector2(6f, -22f));
            Image pressedRemoveImage = pressedRemove.gameObject.AddComponent<Image>();
            pressedRemoveImage.color = new Color(0.58f, 0.32f, 0.32f, 1f);
            pressedRemoveImage.raycastTarget = false;
            ApplyIndicatorRounding(pressedRemoveImage, false);
        }
        else
        {
            // Pressed-in, non-interactive state of the keep control.
            RectTransform pressedKeep = CreateRect(row, "KeepMark", new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(0f, 0.5f), new Vector2(38f, 0f), new Vector2(6f, -22f));
            Image pressedKeepImage = pressedKeep.gameObject.AddComponent<Image>();
            pressedKeepImage.color = Accent;
            pressedKeepImage.raycastTarget = false;
            ApplyIndicatorRounding(pressedKeepImage, true);

            Button remove = MakeButton(row, "RemoveMark", "X", -18f, 11f, 26f, 44f,
                delegate
                {
                    if (entry.PromotedFromAuto)
                    {
                        controller.DemoteSave(entry);
                    }
                    else
                    {
                        controller.DeleteSave(entry);
                    }
                },
                new Color(0.62f, 0.12f, 0.12f, 1f), 18f, Text);
            AnchorRight(remove.GetComponent<RectTransform>(), -18f, 0f, 26f, 44f);
            ApplyIndicatorRounding(remove.GetComponent<Image>(), false);
            TextMeshProUGUI xLabel = remove.GetComponentInChildren<TextMeshProUGUI>();
            xLabel.fontStyle = FontStyles.Bold;
            ShowIconOnHover(remove, xLabel.gameObject);
        }

        MakeInlineNameInput(row, entry);

        string flags = entry.HardcoreDead ? "  -  HARDCORE DEAD" : "";
        string info = entry.KindLabel + "  -  Slot " + entry.Slot + "  -  " +
                      entry.Created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                      "  -  " + entry.Difficulty + "  -  " + FormatPlaytime(entry.PlayTime) + flags;
        if (!entry.Valid)
        {
            info = "INVALID SAVE  -  " + (entry.Error ?? "unknown error");
        }

        TextMeshProUGUI infoLabel = CreateText(row, "Info", info, 14f, TextAlignmentOptions.Left,
            entry.Valid ? Muted : Danger);
        SetRect(infoLabel.rectTransform, 52f, 34f, 600f, 22f);
        infoLabel.overflowMode = TextOverflowModes.Ellipsis;

        float loadX = -56f;
        Button load = MakeButton(row, "Load", entry.Valid ? "LOAD" : "INVALID",
            loadX, 10f, 140f, 46f, delegate { controller.LoadSave(entry); },
            entry.Valid ? new Color(0.20f, 0.36f, 0.24f, 1f) : new Color(0.22f, 0.22f, 0.22f, 1f), 18f,
            entry.Valid ? Text : Muted);
        AnchorRight(load.GetComponent<RectTransform>(), loadX, 0f, 140f, 46f);
        Outline loadBorder = load.gameObject.AddComponent<Outline>();
        loadBorder.effectColor = new Color(0.78f, 0.78f, 0.78f, 0.55f);
        loadBorder.effectDistance = new Vector2(2f, -2f);
        load.interactable = entry.Valid;

        rows.Add(row.gameObject);
    }

    private void MakeInlineNameInput(RectTransform row, SaveEntry entry)
    {
        RectTransform rect = CreateRect(row, "NameInput", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(52f, -4f), new Vector2(520f, 30f));
        Image background = rect.gameObject.AddComponent<Image>();
        background.color = Color.clear;
        background.raycastTarget = true;

        TMP_InputField input = rect.gameObject.AddComponent<TMP_InputField>();
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.characterLimit = 40;
        input.restoreOriginalTextOnEscape = true;
        input.caretWidth = 2;

        RectTransform area = CreateRect(rect, "TextArea", Vector2.zero, Vector2.one,
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-4f, -2f));
        area.gameObject.AddComponent<RectMask2D>();

        RectTransform textRect = Stretch(area, "Text");
        TextMeshProUGUI text = textRect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = 19f;
        text.color = entry.Valid ? Text : Danger;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false;

        input.textViewport = area;
        input.textComponent = text;
        input.text = entry.Name;
        input.pointSize = 19f;

        Color normalTextColor = entry.Valid ? Text : Danger;
        string committedName = entry.Name;
        bool handling = false;

        Action commit = delegate
        {
            if (handling)
            {
                return;
            }
            handling = true;
            try
            {
                string value = input.text == null ? null : input.text.Trim();
                if (string.IsNullOrEmpty(value) || value == committedName)
                {
                    input.text = committedName;
                    return;
                }

                if (controller.RenameSave(entry, value, out string error))
                {
                    committedName = entry.Name;
                    input.text = entry.Name;
                    SetStatus("Renamed save to '" + entry.Name + "'.", false);
                }
                else
                {
                    input.text = committedName;
                    SetStatus(error ?? "Could not rename the save.", true);
                }
            }
            finally
            {
                handling = false;
            }
        };

        Action<bool> setHover = delegate(bool hover)
        {
            background.color = hover ? Color.white : Color.clear;
            text.color = hover ? Background : normalTextColor;
            input.caretColor = hover ? Background : normalTextColor;
            SetTextCursor(hover);
        };

        input.onEndEdit.AddListener(delegate(string _)
        {
            if (input.wasCanceled)
            {
                // TMP restores the old text and drops focus, but keeps the
                // object selected. Keep the window open for this frame even
                // if the controller observes Escape after TMP has handled it.
                escapeHandledFrame = Time.frameCount;
                if (activeNameInput == input)
                {
                    activeNameInput = null;
                }
            }
            commit();
            setHover(input.isFocused);
        });
        input.onSubmit.AddListener(delegate(string _) { commit(); });
        input.onSelect.AddListener(delegate(string _)
        {
            activeNameInput = input;
            setHover(true);
        });
        input.onDeselect.AddListener(delegate(string _)
        {
            if (activeNameInput == input)
            {
                activeNameInput = null;
            }
            commit();
            setHover(false);
        });

        EventTrigger hoverTrigger = rect.gameObject.AddComponent<EventTrigger>();
        EventTrigger.Entry enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
        enter.callback.AddListener(delegate { setHover(true); });
        hoverTrigger.triggers.Add(enter);
        EventTrigger.Entry exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
        exit.callback.AddListener(delegate
        {
            if (!input.isFocused)
            {
                setHover(false);
            }
        });
        hoverTrigger.triggers.Add(exit);
    }

    private void CreateManualSave()
    {
        string name = nameInput != null ? nameInput.text : null;
        SaveEntry entry = controller.CreateManualSave(name, out string error);
        if (entry == null)
        {
            SetStatus(error ?? "Could not create the save.", true);
            return;
        }

        SetStatus("Saved: " + entry.Name + " (" + entry.Created.ToString("HH:mm:ss") + ")", false);
        if (nameInput != null)
        {
            nameInput.text = DefaultSaveName;
        }
        expandedSlot = entry.Slot;
        Refresh();
    }

    private TMP_InputField MakeInput(RectTransform parent, float x, float y, float w, float h)
    {
        RectTransform rect = CreateRect(parent, "NameInput", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(x, -y), new Vector2(w, h));
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = new Color(0.16f, 0.16f, 0.18f, 1f);
        TMP_InputField input = rect.gameObject.AddComponent<TMP_InputField>();
        input.targetGraphic = image;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.characterLimit = 40;
        input.restoreOriginalTextOnEscape = true;
        input.caretWidth = 2;

        RectTransform area = CreateRect(rect, "TextArea", new Vector2(0f, 0f), new Vector2(1f, 1f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-24f, -12f));
        area.gameObject.AddComponent<RectMask2D>();

        RectTransform textRect = Stretch(area, "Text");
        TextMeshProUGUI text = textRect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = 19f;
        text.color = Text;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false;

        RectTransform placeholderRect = Stretch(area, "Placeholder");
        TextMeshProUGUI placeholder = placeholderRect.gameObject.AddComponent<TextMeshProUGUI>();
        placeholder.font = font;
        placeholder.fontSize = 19f;
        placeholder.color = new Color(0.55f, 0.55f, 0.55f, 0.8f);
        placeholder.alignment = TextAlignmentOptions.MidlineLeft;
        placeholder.text = "Save name...";
        placeholder.raycastTarget = false;

        input.textViewport = area;
        input.textComponent = text;
        input.placeholder = placeholder;
        input.pointSize = 19f;
        return input;
    }

    private Button MakeButton(Transform parent, string name, string label, float x, float y,
        float w, float h, Action onClick, Color background, float fontSize = 17f, Color? textColor = null)
    {
        RectTransform rect = CreateRect(parent, name, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(x, -y), new Vector2(w, h));
        return MakeButtonOnRect(rect, label, onClick, background, fontSize, textColor);
    }

    private Button MakeButtonOnRect(RectTransform rect, string label, Action onClick, Color background,
        float fontSize, Color? textColor)
    {
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = background;
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
        colors.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
        colors.disabledColor = new Color(0.55f, 0.55f, 0.55f, 0.7f);
        colors.colorMultiplier = 1f;
        button.colors = colors;
        if (onClick != null)
        {
            button.onClick.AddListener(delegate { onClick(); });
        }

        TextMeshProUGUI text = CreateText(rect, "Text", label, fontSize, TextAlignmentOptions.Center,
            textColor ?? Text);
        Fill(text.rectTransform);
        text.raycastTarget = false;
        return button;
    }

    private TextMeshProUGUI CreateText(Transform parent, string name, string value, float size,
        TextAlignmentOptions alignment, Color color)
    {
        RectTransform rect = CreateRect(parent, name, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), Vector2.zero, new Vector2(100f, 30f));
        TextMeshProUGUI text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = size;
        text.color = color;
        text.alignment = alignment;
        text.text = value ?? "";
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        return text;
    }

    private static void Fill(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static void SetRect(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(w, h);
    }

    private static void AnchorRight(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = new Vector2(1f, 0.5f);
        rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(w, h);
    }

    private static RectTransform CreateRect(Transform parent, string name, Vector2 anchorMin,
        Vector2 anchorMax, Vector2 pivot, Vector2 anchoredPosition, Vector2 sizeDelta)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = sizeDelta;
        return rect;
    }

    private static RectTransform Stretch(Transform parent, string name)
    {
        RectTransform rect = CreateRect(parent, name, Vector2.zero, Vector2.one,
            new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return rect;
    }

    private static Sprite checkSprite;
    private static Sprite leftIndicatorSprite;
    private static Sprite rightIndicatorSprite;

    private static void ApplyIndicatorRounding(Image image, bool left)
    {
        if (image == null)
        {
            return;
        }

        if (leftIndicatorSprite == null)
        {
            leftIndicatorSprite = CreateRoundedSideSprite(true);
        }
        if (rightIndicatorSprite == null)
        {
            rightIndicatorSprite = CreateRoundedSideSprite(false);
        }

        image.sprite = left ? leftIndicatorSprite : rightIndicatorSprite;
        image.type = Image.Type.Simple;
    }

    private static Sprite CreateRoundedSideSprite(bool left)
    {
        const int size = 32;
        const float radius = 6f;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color[size * size];
        Color fill = Color.white;
        Color clear = new Color(1f, 1f, 1f, 0f);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float localX = left ? x : size - 1 - x;
                bool inside = true;
                if (localX < radius)
                {
                    if (y < radius)
                    {
                        float dx = localX - radius;
                        float dy = y - radius;
                        inside = dx * dx + dy * dy <= radius * radius;
                    }
                    else if (y >= size - radius)
                    {
                        float dx = localX - radius;
                        float dy = y - (size - radius - 1);
                        inside = dx * dx + dy * dy <= radius * radius;
                    }
                }
                pixels[y * size + x] = inside ? fill : clear;
            }
        }

        texture.SetPixels(pixels);
        texture.Apply();
        return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    private static GameObject AddCheckIcon(Button button, float size, Color color)
    {
        if (button == null)
        {
            return null;
        }

        if (checkSprite == null)
        {
            checkSprite = CreateCheckSprite();
        }

        GameObject icon = new GameObject("Check", typeof(RectTransform), typeof(Image));
        RectTransform rect = icon.GetComponent<RectTransform>();
        rect.SetParent(button.transform, false);
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(size, size);
        Image image = icon.GetComponent<Image>();
        image.sprite = checkSprite;
        image.color = color;
        image.preserveAspect = true;
        image.raycastTarget = false;
        icon.SetActive(false);
        return icon;
    }

    private static void ShowIconOnHover(Button button, GameObject icon)
    {
        if (button == null || icon == null)
        {
            return;
        }

        icon.SetActive(false);
        HoverIconBehaviour hover = button.gameObject.AddComponent<HoverIconBehaviour>();
        hover.Icon = icon;
    }

    private static Sprite CreateCheckSprite()
    {
        const int size = 24;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color[size * size];
        Color clear = new Color(0f, 0f, 0f, 0f);
        Color white = new Color(1f, 1f, 1f, 1f);
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = clear;
        }

        DrawThickLine(pixels, size, 4, 11, 9, 6, 2f, white);
        DrawThickLine(pixels, size, 9, 6, 20, 18, 2f, white);

        texture.SetPixels(pixels);
        texture.Apply();
        return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    private static void DrawThickLine(Color[] pixels, int size, int x0, int y0, int x1, int y1,
        float thickness, Color color)
    {
        int steps = Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0)) * 2;
        for (int step = 0; step <= steps; step++)
        {
            float t = steps == 0 ? 0f : (float)step / steps;
            int cx = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t));
            int cy = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
            int radius = Mathf.CeilToInt(thickness);
            for (int oy = -radius; oy <= radius; oy++)
            {
                for (int ox = -radius; ox <= radius; ox++)
                {
                    if (ox * ox + oy * oy > thickness * thickness)
                    {
                        continue;
                    }
                    int px = cx + ox;
                    int py = cy + oy;
                    if (px >= 0 && px < size && py >= 0 && py < size)
                    {
                        pixels[py * size + px] = color;
                    }
                }
            }
        }
    }

    private static Texture2D textCursorTexture;

    private static void SetTextCursor(bool show)
    {
        try
        {
            if (!show)
            {
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
                return;
            }

            if (textCursorTexture == null)
            {
                textCursorTexture = CreateTextCursorTexture();
            }
            Cursor.SetCursor(textCursorTexture,
                new Vector2(textCursorTexture.width * 0.5f, textCursorTexture.height * 0.5f),
                CursorMode.Auto);
        }
        catch
        {
        }
    }

    private static Texture2D CreateTextCursorTexture()
    {
        const int size = 32;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        Color clear = new Color(0f, 0f, 0f, 0f);
        Color black = new Color(0f, 0f, 0f, 1f);
        Color white = new Color(1f, 1f, 1f, 1f);
        var pixels = new Color[size * size];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = clear;
        }

        // Black outline.
        for (int y = 5; y <= 26; y++)
        {
            for (int x = 14; x <= 17; x++) pixels[y * size + x] = black;
        }
        for (int y = 5; y <= 7; y++)
        {
            for (int x = 9; x <= 22; x++) pixels[y * size + x] = black;
        }
        for (int y = 24; y <= 26; y++)
        {
            for (int x = 9; x <= 22; x++) pixels[y * size + x] = black;
        }

        // White core.
        for (int y = 6; y <= 25; y++)
        {
            for (int x = 15; x <= 16; x++) pixels[y * size + x] = white;
        }
        for (int y = 6; y <= 7; y++)
        {
            for (int x = 10; x <= 21; x++) pixels[y * size + x] = white;
        }
        for (int y = 24; y <= 25; y++)
        {
            for (int x = 10; x <= 21; x++) pixels[y * size + x] = white;
        }

        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }

    private static string FormatPlaytime(double seconds)
    {
        if (seconds < 0)
        {
            seconds = 0;
        }
        TimeSpan t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
            : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
    }
}

internal sealed class SmoothScrollRect : ScrollRect
{
    private const float SmoothTime = 0.08f;

    private float target = -1f;
    private float smoothVelocity;
    private bool dragging;

    internal void StopSmoothing()
    {
        target = -1f;
        smoothVelocity = 0f;
    }

    public override void OnScroll(PointerEventData eventData)
    {
        if (!vertical || content == null || viewport == null)
        {
            return;
        }

        float scrollable = content.rect.height - viewport.rect.height;
        if (scrollable <= 0f)
        {
            return;
        }

        float delta = eventData.scrollDelta.y * scrollSensitivity;
        if (Mathf.Abs(delta) < 0.01f)
        {
            return;
        }

        StopMovement();
        float current = target >= 0f ? target : verticalNormalizedPosition;
        target = Mathf.Clamp01(current + delta / scrollable);
    }

    public override void OnBeginDrag(PointerEventData eventData)
    {
        dragging = true;
        StopSmoothing();
        base.OnBeginDrag(eventData);
    }

    public override void OnEndDrag(PointerEventData eventData)
    {
        dragging = false;
        base.OnEndDrag(eventData);
    }

    protected override void LateUpdate()
    {
        base.LateUpdate();
        if (target < 0f || dragging)
        {
            return;
        }

        float next = Mathf.SmoothDamp(verticalNormalizedPosition, target, ref smoothVelocity,
            SmoothTime, Mathf.Infinity, Time.unscaledDeltaTime);
        verticalNormalizedPosition = next;
        if (Mathf.Abs(next - target) <= 0.0005f)
        {
            verticalNormalizedPosition = target;
            StopSmoothing();
        }
    }
}

internal sealed class HoverIconBehaviour : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal GameObject Icon;

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (Icon != null)
        {
            Icon.SetActive(true);
        }
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (Icon != null)
        {
            Icon.SetActive(false);
        }
    }
}