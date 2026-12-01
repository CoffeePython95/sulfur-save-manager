using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SulfurSaveManager;

internal enum SaveKind
{
    GameSlot,
    Manual,
    Auto
}

internal sealed class SaveEntry
{
    public SaveKind Kind;
    public int Slot;
    public string FilePath;
    public string MetaPath;
    public string Name;
    public DateTime Created;
    public long Size;
    public int GameTick;
    public float PlayTime;
    public SulfurSave.Difficulty Difficulty;
    public int Version;
    public bool HardcoreDead;
    public bool PromotedFromAuto;
    public string Tag;
    public bool Valid = true;
    public string Error;

    internal string KindLabel
    {
        get
        {
            switch (Kind)
            {
                case SaveKind.GameSlot: return "GAME SLOT";
                case SaveKind.Manual: return "MANUAL";
                default: return "AUTO";
            }
        }
    }
}

[Serializable]
internal sealed class SaveMeta
{
    public string name;
    public int slot;
    public string kind;
    public string created;
    public long size;
    public int gameTick;
    public float playTime;
    public int difficulty;
    public int version;
    public bool hardcoreDead;
    public bool promotedFromAuto;
    public string tag;
    public string hash;
}

internal static class SaveCatalog
{
    private const string MetaSuffix = ".json";
    private const string MetaDateFormat = "yyyy-MM-dd HH:mm:ss.fff";
    private const string LegacyMetaDateFormat = "yyyy-MM-dd HH:mm:ss";
    private const int IoRetryCount = 4;
    private const int IoRetryDelayMs = 120;
    private const float SlotFallbackMaxPlaytimeGap = 900f;

    internal const string StageStartTag = "stage-start";
    internal const string ChurchEntryTag = "church-entry";
    internal const string ChurchRollingTag = "church-rolling";
    internal const string ChurchCheckpointTag = "church-checkpoint";

    private static readonly HashSet<string> LocationNames = BuildLocationNames();

    internal static string RootDir => Path.Combine(Application.persistentDataPath, "SaveManager");
    internal static string ManualDir => Path.Combine(RootDir, "Manual");
    internal static string AutoDir => Path.Combine(RootDir, "Auto");
    internal static string TrashDir => Path.Combine(RootDir, "Trash");
    internal static string PendingDir => Path.Combine(RootDir, "Pending");

    internal static void EnsureFolders()
    {
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(ManualDir);
        Directory.CreateDirectory(AutoDir);
        Directory.CreateDirectory(TrashDir);
        Directory.CreateDirectory(PendingDir);
    }

    internal static int CurrentSlotOrLast()
    {
        int activeSlot = SulfurSaveState.active != null ? SulfurSaveState.active.slotIndex : 0;
        if (activeSlot > 0)
        {
            return activeSlot;
        }

        int last = PlayerPrefs.GetInt("SaveSlotManager_LastSlot", 1);
        return last > 0 ? last : 1;
    }

    internal static string CurrentLocationName()
    {
        if (IsInGameScene() && GameManager.Instance != null &&
            GameManager.Instance.currentEnvironment != null)
        {
            return LocationName(GameManager.Instance.currentEnvironment.id);
        }
        if (SulfurSaveState.active != null)
        {
            return LocationName(SulfurSaveState.active.RESUME_ENVIRONMENT);
        }

        int slot = CurrentSlotOrLast();
        string path = SulfurSaveState.GetSlotFilePath(slot);
        if (TryReadSave(path, out SulfurSaveState data, out _))
        {
            return LocationName(data.RESUME_ENVIRONMENT);
        }
        return null;
    }

    private static bool IsInGameScene()
    {
        return SceneManager.GetActiveScene().name == "GameScene";
    }

    internal static string CurrentGameLocationName()
    {
        if (SulfurSaveState.active != null)
        {
            return GameLocationName(SulfurSaveState.active);
        }

        int slot = CurrentSlotOrLast();
        string path = SulfurSaveState.GetSlotFilePath(slot);
        if (TryReadSave(path, out SulfurSaveState data, out _))
        {
            return GameLocationName(data);
        }
        return null;
    }

    internal static string CurrentManualLocationName()
    {
        if (IsInGameScene() && GameManager.Instance != null &&
            GameManager.Instance.currentEnvironment != null)
        {
            WorldEnvironmentIds environment = GameManager.Instance.currentEnvironment.id;
            int level = GameManager.Instance.currentLevelIndex;
            if (CanUseLiveResume(environment) && level >= 0)
            {
                return GameLocationName(environment, level, 0);
            }
        }
        return CurrentGameLocationName();
    }

    private static HashSet<string> BuildLocationNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorldEnvironmentIds environment in Enum.GetValues(typeof(WorldEnvironmentIds)))
        {
            string name = LocationName(environment);
            if (!string.IsNullOrEmpty(name))
            {
                names.Add(name);
            }
        }
        return names;
    }

    internal static void MigrateLegacyNames(int slot)
    {
        MigrateLegacyNames(GetManual(), slot);
        MigrateLegacyNames(GetAuto(), slot);
    }

    private static void MigrateLegacyNames(List<SaveEntry> entries, int slot)
    {
        foreach (SaveEntry entry in entries)
        {
            if (entry.Slot != slot || !LooksLikeLocationName(entry.Name))
            {
                continue;
            }
            if (!TryReadSave(entry.FilePath, out SulfurSaveState data, out _))
            {
                continue;
            }

            string expected = GameLocationName(data);
            if (!string.IsNullOrEmpty(expected) &&
                !string.Equals(expected, entry.Name, StringComparison.Ordinal))
            {
                RenameEntry(entry, expected, out _);
            }
        }
    }

    private static bool LooksLikeLocationName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }
        if (LocationNames.Contains(name))
        {
            return true;
        }

        foreach (string location in LocationNames)
        {
            if (name.Length <= location.Length + 1 ||
                !name.StartsWith(location + " ", StringComparison.Ordinal))
            {
                continue;
            }

            string suffix = name.Substring(location.Length + 1);
            bool roman = true;
            foreach (char c in suffix)
            {
                if (c != 'I' && c != 'V' && c != 'X' && c != 'L' &&
                    c != 'C' && c != 'D' && c != 'M')
                {
                    roman = false;
                    break;
                }
            }
            if (roman)
            {
                return true;
            }
        }
        return false;
    }

    internal static string GameLocationName(SulfurSaveState data)
    {
        if (data == null)
        {
            return null;
        }

        int endlessStage = data.ENDLESS_RESUME != null ? data.ENDLESS_RESUME.currentStage : 0;
        return GameLocationName(data.RESUME_ENVIRONMENT, data.RESUME_LEVEL_INDEX, endlessStage);
    }

    internal static string GameLocationName(SaveEntry entry)
    {
        if (entry == null || !TryReadSave(entry.FilePath, out SulfurSaveState data, out _))
        {
            return null;
        }
        return GameLocationName(data);
    }

    private static string GameLocationName(WorldEnvironmentIds environment, int levelIndex,
        int endlessStage)
    {
        // Match the name the game's own save-slot card shows: resume
        // environment plus its roman-numeral level where applicable.
        if (environment == WorldEnvironmentIds.None)
        {
            environment = WorldEnvironmentIds.ChurchHub;
        }

        string name = LocationName(environment);
        if (string.IsNullOrEmpty(name))
        {
            name = environment.ToString();
        }

        string stage = "";
        if (environment == WorldEnvironmentIds.EndlessMode)
        {
            if (endlessStage > 0)
            {
                stage = endlessStage.ToRoman();
            }
        }
        else if (levelIndex >= 0 && levelIndex < 3999)
        {
            stage = (levelIndex + 1).ToRoman();
        }

        if (environment == WorldEnvironmentIds.Onboarding ||
            environment == WorldEnvironmentIds.ChurchHub ||
            environment == WorldEnvironmentIds.Act_03_EndChurch ||
            environment == WorldEnvironmentIds.Act_01_Hedgemaze ||
            environment == WorldEnvironmentIds.Act_01_HedgemazeFromChurch)
        {
            stage = "";
        }

        return name + (string.IsNullOrEmpty(stage) ? "" : " " + stage);
    }

    private static bool CanUseLiveResume(WorldEnvironmentIds environment)
    {
        return environment != WorldEnvironmentIds.None &&
               !IsChurchEnvironment(environment) &&
               environment != WorldEnvironmentIds.EndlessMode &&
               environment != WorldEnvironmentIds.ChallengeEnvironments &&
               environment != WorldEnvironmentIds.DebugChapter;
    }

    internal static string LocationName(WorldEnvironmentIds environment)
    {
        switch (environment)
        {
            // The game's own save selector treats a missing environment as Church.
            case WorldEnvironmentIds.None:
            case WorldEnvironmentIds.ChurchHub: return "Church";
            case WorldEnvironmentIds.Onboarding:
            case WorldEnvironmentIds.Onboarding_LoopAround: return "Onboarding";
            case WorldEnvironmentIds.Act_01_Caves: return "Caves";
            case WorldEnvironmentIds.Act_01_Shanty: return "Shanty";
            case WorldEnvironmentIds.Act_01_Sewers: return "Sewers";
            case WorldEnvironmentIds.Act_01_Hedgemaze:
            case WorldEnvironmentIds.Act_01_HedgemazeFromChurch: return "Hedgemaze";
            case WorldEnvironmentIds.Act_01_Dungeon: return "Dungeon";
            case WorldEnvironmentIds.Act_01_Castle: return "Castle";
            case WorldEnvironmentIds.Act_02_Forest: return "Forest";
            case WorldEnvironmentIds.Act_02_Bridge: return "Bridge";
            case WorldEnvironmentIds.Act_02_Fortress: return "Fortress";
            case WorldEnvironmentIds.Act_03_Canyon: return "Canyon";
            case WorldEnvironmentIds.Act_03_Desert: return "Desert";
            case WorldEnvironmentIds.Act_03_EndChurch: return "End Church";
            case WorldEnvironmentIds.EndlessMode: return "Endless";
            case WorldEnvironmentIds.ChallengeEnvironments: return "Challenge";
            case WorldEnvironmentIds.DLC_01_RobotHeaven_Lower: return "Robot Heaven Lower";
            case WorldEnvironmentIds.DLC_01_RobotHeaven_Middle: return "Robot Heaven Middle";
            case WorldEnvironmentIds.DLC_01_RobotHeaven_Upper: return "Robot Heaven Upper";
            case WorldEnvironmentIds.DLC_01_RobotHeaven_Tower: return "Robot Heaven Tower";
            default: return null;
        }
    }

    internal static bool RenameEntry(SaveEntry entry, string requestedName, out string error)
    {
        error = null;
        if (entry == null || entry.Kind == SaveKind.GameSlot)
        {
            error = "Only the save manager's permanent and automatic saves can be renamed.";
            return false;
        }
        if (!File.Exists(entry.FilePath))
        {
            error = "This save is no longer present.";
            return false;
        }

        string name = string.IsNullOrWhiteSpace(requestedName) ? null : requestedName.Trim();
        if (string.IsNullOrEmpty(name))
        {
            error = "The save name cannot be empty.";
            return false;
        }
        if (name.Length > 40)
        {
            name = name.Substring(0, 40);
        }

        string previousName = entry.Name;
        entry.Name = name;
        string hash = ComputeHash(entry.FilePath);
        if (string.IsNullOrEmpty(hash))
        {
            SaveMeta existing = LoadMeta(entry.FilePath);
            hash = existing != null ? existing.hash : null;
        }
        if (!SaveMeta(entry, hash))
        {
            entry.Name = previousName;
            error = "Could not write the save metadata.";
            return false;
        }

        Plugin.Log.LogInfo("Renamed save " + entry.FilePath + " to '" + entry.Name + "'.");
        return true;
    }

    private static bool NeedsLocationName(SaveKind kind, string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return true;
        }
        if (kind == SaveKind.Auto)
        {
            return name == "Auto Backup";
        }
        if (kind == SaveKind.Manual)
        {
            return name == "Manual Save" || name.StartsWith("Manual 20", StringComparison.Ordinal);
        }
        return false;
    }

    internal static List<SaveEntry> GetGameSlots()
    {
        var result = new List<SaveEntry>();
        for (int slot = 1; slot <= SulfurSaveState.MAX_SLOTS; slot++)
        {
            try
            {
                string path = SulfurSaveState.GetSlotFilePath(slot);
                if (!File.Exists(path))
                {
                    continue;
                }

                SaveEntry entry = BuildEntry(path, SaveKind.GameSlot, slot, null);
                entry.Name = "Slot " + slot;
                result.Add(entry);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not read game slot " + slot + ": " + ex.Message);
            }
        }
        result.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        return result;
    }

    internal static List<SaveEntry> GetManual()
    {
        return LoadFolder(ManualDir, SaveKind.Manual);
    }

    internal static List<SaveEntry> GetAuto()
    {
        return LoadFolder(AutoDir, SaveKind.Auto);
    }

    private static List<SaveEntry> LoadFolder(string folder, SaveKind kind)
    {
        var result = new List<SaveEntry>();
        string[] files;
        try
        {
            files = Directory.GetFiles(folder, "*.sss");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not list " + folder + ": " + ex.Message);
            return result;
        }

        foreach (string path in files)
        {
            try
            {
                result.Add(BuildEntry(path, kind, 0, null));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not read save entry " + path + ": " + ex.Message);
            }
        }

        result.Sort((a, b) => b.Created.CompareTo(a.Created));
        return result;
    }

    private static SaveEntry BuildEntry(string path, SaveKind kind, int knownSlot, SaveMeta loadedMeta)
    {
        SaveMeta meta = loadedMeta ?? LoadMeta(path);
        var entry = new SaveEntry
        {
            Kind = kind,
            FilePath = path,
            MetaPath = path + MetaSuffix,
            Name = null,
            Created = File.GetLastWriteTime(path),
            Size = new FileInfo(path).Length
        };

        if (meta != null)
        {
            entry.Slot = meta.slot > 0 ? meta.slot : knownSlot;
            entry.Name = meta.name;
            entry.Size = meta.size > 0 ? meta.size : entry.Size;
            entry.GameTick = meta.gameTick;
            entry.PlayTime = meta.playTime;
            entry.Difficulty = (SulfurSave.Difficulty)meta.difficulty;
            entry.Version = meta.version;
            entry.HardcoreDead = meta.hardcoreDead;
            entry.PromotedFromAuto = meta.promotedFromAuto;
            entry.Tag = meta.tag;
            if (TryParseCreated(meta.created, out DateTime created))
            {
                entry.Created = created;
            }
        }

        if (entry.Slot <= 0)
        {
            entry.Slot = knownSlot > 0 ? knownSlot : ParseSlotFromName(path);
        }

        if (string.IsNullOrEmpty(entry.Name))
        {
            entry.Name = KindDefaultName(kind, entry.Slot);
        }

        // Listings can rely on the sidecar. Validate the actual save before a load.
        SulfurSaveState data = null;
        bool saveMeta = false;
        if (meta == null)
        {
            if (TryReadSave(path, out data, out string reason))
            {
                ApplyData(entry, data);
                saveMeta = kind != SaveKind.GameSlot;
            }
            else
            {
                entry.Valid = false;
                entry.Error = reason;
            }
        }

        // Rename old default entries to the location-style names used by the
        // game, but leave names the user has chosen alone. This is a lazy
        // one-time migration: once the sidecar is updated the file is not
        // parsed for naming again.
        if (kind != SaveKind.GameSlot && entry.Valid && NeedsLocationName(kind, entry.Name))
        {
            if (data == null && !TryReadSave(path, out data, out _))
            {
                data = null;
            }
            if (data != null)
            {
                string location = LocationName(data.RESUME_ENVIRONMENT);
                if (!string.IsNullOrEmpty(location))
                {
                    entry.Name = location;
                    saveMeta = true;
                }
            }
        }

        if (saveMeta)
        {
            SaveMeta(entry, ComputeHash(path));
        }

        return entry;
    }

    private static string KindDefaultName(SaveKind kind, int slot)
    {
        switch (kind)
        {
            case SaveKind.GameSlot: return "Slot " + slot;
            case SaveKind.Manual: return "Manual Save";
            default: return "Auto Backup";
        }
    }

    internal static SaveEntry CreateManual(string requestedName, out string error)
    {
        error = null;
        int slot = CurrentSlotOrLast();

        try
        {
            if (GameManager.Instance != null && GameManager.Instance.PlayerObject != null)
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
            Plugin.Log.LogWarning("Could not flush the current game before making a manual save: " + ex.Message);
        }

        string source = SulfurSaveState.GetSlotFilePath(slot);
        if (!File.Exists(source))
        {
            error = "There is no save file in slot " + slot + " yet.";
            return null;
        }

        if (!TryReadSave(source, out SulfurSaveState data, out string reason))
        {
            error = "The current save is not readable: " + reason;
            return null;
        }

        string previousGameName = GameLocationName(data);
        bool rewriteResume = TryUseCurrentResume(data);
        string location = GameLocationName(data);
        if (string.IsNullOrEmpty(location))
        {
            location = CurrentLocationName();
        }

        string name = requestedName == null ? null : requestedName.Trim();
        bool defaultName = string.IsNullOrEmpty(name) ||
                           NeedsLocationName(SaveKind.Manual, name) ||
                           (rewriteResume && !string.IsNullOrEmpty(previousGameName) &&
                            string.Equals(name, previousGameName, StringComparison.OrdinalIgnoreCase));
        if (defaultName)
        {
            name = !string.IsNullOrEmpty(location)
                ? location
                : "Manual " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        }
        if (name.Length > 40)
        {
            name = name.Substring(0, 40);
        }

        try
        {
            SaveEntry entry = CopySnapshot(source, slot, SaveKind.Manual, name, data, out error,
                rewriteData: rewriteResume);
            if (entry != null)
            {
                Plugin.Log.LogInfo("Manual save created: " + entry.FilePath);
            }
            return entry;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Plugin.Log.LogWarning("Manual save failed: " + ex);
            return null;
        }
    }

    internal static SaveEntry CreateAuto(string sourcePath, int slot, SulfurSaveState data,
        out string error, string name = null, string tag = null)
    {
        error = null;
        try
        {
            if (string.IsNullOrEmpty(name))
            {
                name = GameLocationName(data);
            }
            if (string.IsNullOrEmpty(name))
            {
                name = "Auto Backup";
            }
            return CopySnapshot(sourcePath, slot, SaveKind.Auto, name, data, out error, tag: tag);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Plugin.Log.LogWarning("Automatic backup failed: " + ex);
            return null;
        }
    }

    internal static SaveEntry PromoteAuto(SaveEntry entry, out string error)
    {
        error = null;
        if (entry == null || entry.Kind != SaveKind.Auto)
        {
            error = "Only automatic backups can be made permanent.";
            return null;
        }
        if (!File.Exists(entry.FilePath))
        {
            error = "This automatic backup is no longer present. The list was refreshed.";
            return null;
        }
        if (!TryReadSave(entry.FilePath, out SulfurSaveState data, out string reason))
        {
            error = "This automatic backup is damaged: " + reason;
            return null;
        }

        try
        {
            string name = !string.IsNullOrEmpty(entry.Name) && entry.Name != "Auto Backup"
                ? entry.Name
                : "Kept " + entry.Created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            SaveEntry promoted = CopySnapshot(entry.FilePath, entry.Slot, SaveKind.Manual, name,
                data, out error, entry.Created, promotedFromAuto: true, tag: entry.Tag);
            if (promoted == null)
            {
                return null;
            }
            try
            {
                File.Delete(entry.FilePath);
                if (File.Exists(entry.MetaPath))
                {
                    File.Delete(entry.MetaPath);
                }
            }
            catch (Exception ex)
            {
                // The permanent copy is safe; leaving the auto file behind is harmless.
                Plugin.Log.LogWarning("Could not remove promoted autosave " + entry.FilePath + ": " + ex.Message);
            }

            Plugin.Log.LogInfo("Autosave promoted to permanent save: " + promoted.FilePath);
            return promoted;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Plugin.Log.LogWarning("Could not promote autosave " + entry.FilePath + ": " + ex);
            return null;
        }
    }

    internal static bool RestoreToAuto(SaveEntry entry, out bool discarded, out string error)
    {
        discarded = false;
        error = null;
        if (entry == null || entry.Kind != SaveKind.Manual)
        {
            error = "Only permanent saves can be returned to automatic backups.";
            return false;
        }
        if (!File.Exists(entry.FilePath))
        {
            error = "This save is no longer present.";
            return false;
        }
        if (!TryReadSave(entry.FilePath, out SulfurSaveState data, out string reason))
        {
            error = "This save is damaged: " + reason;
            return false;
        }

        int max = Plugin.AutoBackupMax != null ? Plugin.AutoBackupMax.Value : 25;
        List<SaveEntry> autos = GetAuto();
        if (max > 0 && autos.Count >= max)
        {
            SaveEntry oldest = autos[autos.Count - 1];
            if (entry.Created < oldest.Created)
            {
                if (MoveToTrash(entry, out string trashError))
                {
                    discarded = true;
                    return false;
                }
                error = trashError;
                return false;
            }
        }

        SaveEntry restored = CopySnapshot(entry.FilePath, entry.Slot, SaveKind.Auto,
            entry.Name, data, out error, entry.Created, trimAuto: false, tag: StageStartTag);
        if (restored == null)
        {
            return false;
        }

        TrimAutoBackups(restored.FilePath);

        try
        {
            File.Delete(entry.FilePath);
            if (File.Exists(entry.MetaPath))
            {
                File.Delete(entry.MetaPath);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not remove the permanent copy " + entry.FilePath + ": " + ex.Message);
        }

        Plugin.Log.LogInfo("Returned permanent save to automatic backups: " + restored.FilePath);
        return true;
    }

    internal static string StageSnapshot(SaveEntry entry, out string error)
    {
        error = null;
        if (entry == null || !File.Exists(entry.FilePath))
        {
            error = "The selected save is no longer present. The list was refreshed.";
            return null;
        }
        if (!TryReadSave(entry.FilePath, out _, out string reason))
        {
            error = "The selected save is damaged: " + reason;
            return null;
        }

        try
        {
            EnsureFolders();
            string staged = Path.Combine(PendingDir, Guid.NewGuid().ToString("N") + ".sss");
            CopyFile(entry.FilePath, staged);
            return staged;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Plugin.Log.LogWarning("Could not stage save " + entry.FilePath + ": " + ex);
            return null;
        }
    }

    internal static void DeleteStaged(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            string full = Path.GetFullPath(path);
            string pending = Path.GetFullPath(PendingDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            if (full.StartsWith(pending, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            {
                File.Delete(full);
            }
        }
        catch
        {
        }
    }

    internal static void CleanupStaged()
    {
        try
        {
            EnsureFolders();
            foreach (string file in Directory.GetFiles(PendingDir, "*.sss"))
            {
                File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not clean pending save files: " + ex.Message);
        }
    }

    private static bool TryUseCurrentResume(SulfurSaveState data)
    {
        if (data == null || !IsInGameScene() ||
            GameManager.Instance == null || GameManager.Instance.currentEnvironment == null)
        {
            return false;
        }

        WorldEnvironmentIds environment = GameManager.Instance.currentEnvironment.id;
        if (!CanUseLiveResume(environment))
        {
            return false;
        }

        int level = GameManager.Instance.currentLevelIndex;
        if (level < 0)
        {
            return false;
        }

        data.RESUME_ENVIRONMENT = environment;
        data.RESUME_LEVEL_INDEX = level;
        return true;
    }

    internal static void RepointActiveToLiveArea()
    {
        if (SulfurSaveState.active == null)
        {
            return;
        }

        if (!TryUseCurrentResume(SulfurSaveState.active))
        {
            return;
        }

        Plugin.Log.LogDebug("Repointed the active save to " +
                            GameLocationName(SulfurSaveState.active) + " before leaving.");
    }

    private static SaveEntry CopySnapshot(string sourcePath, int slot, SaveKind kind, string name,
        SulfurSaveState data, out string error, DateTime? created = null, bool trimAuto = true,
        bool promotedFromAuto = false, string tag = null, bool rewriteData = false)
    {
        error = null;
        EnsureFolders();
        DateTime stamp = created ?? DateTime.Now;
        string folder = kind == SaveKind.Manual ? ManualDir : AutoDir;
        string prefix = kind == SaveKind.Manual ? "manual" : "auto";
        string baseName = prefix + "_slot" + slot + "_" +
                          stamp.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        if (kind == SaveKind.Manual)
        {
            baseName += "_" + Sanitize(name);
        }

        string destination = Path.Combine(folder, baseName + ".sss");
        int suffix = 2;
        while (File.Exists(destination))
        {
            destination = Path.Combine(folder, baseName + "-" + suffix + ".sss");
            suffix++;
        }

        CopyAtomic(sourcePath, destination);
        if (rewriteData)
        {
            WriteCompressedSave(destination, data);
        }
        try
        {
            // File.Copy keeps the source timestamp. Give the snapshot its own
            // time so listings and fallbacks without metadata stay correct.
            File.SetLastWriteTimeUtc(destination, stamp.ToUniversalTime());
        }
        catch
        {
        }
        var entry = new SaveEntry
        {
            Kind = kind,
            Slot = slot,
            FilePath = destination,
            MetaPath = destination + MetaSuffix,
            Name = name,
            Created = stamp,
            Size = new FileInfo(destination).Length,
            PromotedFromAuto = promotedFromAuto,
            Tag = tag
        };
        ApplyData(entry, data);
        SaveMeta(entry, ComputeHash(destination));

        if (kind == SaveKind.Auto && trimAuto)
        {
            TrimAutoBackups();
        }

        return entry;
    }

    internal static void TrimAutoBackups(string keepPath = null)
    {
        int max = Plugin.AutoBackupMax != null ? Plugin.AutoBackupMax.Value : 25;
        if (max == 0)
        {
            return;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(AutoDir, "auto_slot*.sss");
        }
        catch
        {
            return;
        }

        if (files.Length <= max)
        {
            return;
        }

        Array.Sort(files, delegate(string a, string b)
        {
            return string.CompareOrdinal(AutoSortKey(a), AutoSortKey(b));
        });
        int remove = files.Length - max;
        int index = 0;
        while (remove > 0 && index < files.Length)
        {
            string file = files[index++];
            if (!string.IsNullOrEmpty(keepPath) && PathsEqual(file, keepPath))
            {
                continue;
            }

            try
            {
                File.Delete(file);
                string meta = file + MetaSuffix;
                if (File.Exists(meta))
                {
                    File.Delete(meta);
                }
                remove--;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not trim old autosave " + file + ": " + ex.Message);
            }
        }
    }

    private static string AutoSortKey(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        int separator = stem.LastIndexOf('_');
        if (separator >= 0 && separator + 1 < stem.Length)
        {
            return stem.Substring(separator + 1) + "|" + stem;
        }
        return stem;
    }

    internal static DateTime? LatestAutoRecordTimeUtc(int slot)
    {
        try
        {
            DateTime? latest = null;
            foreach (string path in Directory.GetFiles(AutoDir, "auto_slot" + slot + "_*.sss"))
            {
                string meta = path + MetaSuffix;
                DateTime stamp;
                try
                {
                    stamp = File.Exists(meta) ? File.GetLastWriteTimeUtc(meta) : File.GetLastWriteTimeUtc(path);
                }
                catch
                {
                    continue;
                }
                if (latest == null || stamp > latest.Value)
                {
                    latest = stamp;
                }
            }
            return latest;
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsChurchEnvironment(WorldEnvironmentIds environment)
    {
        return environment == WorldEnvironmentIds.ChurchHub;
    }

    internal static SaveEntry ResolveSlotLoad(SaveEntry gameSlot, List<SaveEntry> manuals,
        List<SaveEntry> autos)
    {
        if (gameSlot == null || gameSlot.Kind != SaveKind.GameSlot ||
            !IsChurchSaveEntry(gameSlot))
        {
            return gameSlot;
        }

        SaveEntry best = null;
        FindStageSaveCandidate(gameSlot, manuals, ref best);
        FindStageSaveCandidate(gameSlot, autos, ref best);
        if (best == null)
        {
            return gameSlot;
        }

        Plugin.Log.LogInfo("Slot " + gameSlot.Slot + " is at Church; loading the latest stage " +
                           "save from the same run, '" + best.Name + "', instead.");
        return best;
    }

    private static void FindStageSaveCandidate(SaveEntry gameSlot, List<SaveEntry> entries,
        ref SaveEntry best)
    {
        if (entries == null || gameSlot.GameTick <= 0)
        {
            return;
        }

        foreach (SaveEntry entry in entries)
        {
            if (entry == null || !entry.Valid || entry.GameTick != gameSlot.GameTick ||
                IsChurchSaveEntry(entry))
            {
                continue;
            }

            if (gameSlot.PlayTime > 0f && entry.PlayTime > 0f &&
                Math.Abs(gameSlot.PlayTime - entry.PlayTime) > SlotFallbackMaxPlaytimeGap)
            {
                continue;
            }

            if (best == null || entry.Created > best.Created)
            {
                best = entry;
            }
        }
    }

    private static bool IsChurchSaveEntry(SaveEntry entry)
    {
        if (entry == null || !entry.Valid ||
            !TryReadSave(entry.FilePath, out SulfurSaveState data, out _))
        {
            return false;
        }

        return data.RESUME_ENVIRONMENT == WorldEnvironmentIds.None ||
               data.RESUME_ENVIRONMENT == WorldEnvironmentIds.ChurchHub;
    }

    internal static bool IsChurchEnvironmentNow(SulfurSaveState data)
    {
        // RESUME_ENVIRONMENT is the respawn point, not necessarily the area
        // the player is in. While in a run the live environment is reliable.
        if (IsInGameScene() && GameManager.Instance != null &&
            GameManager.Instance.currentEnvironment != null)
        {
            return IsChurchEnvironment(GameManager.Instance.currentEnvironment.id);
        }
        return data != null && IsChurchEnvironment(data.RESUME_ENVIRONMENT);
    }

    internal static bool IsCurrentLocationChurch()
    {
        return IsChurchEnvironmentNow(SulfurSaveState.active);
    }

    internal static List<SaveEntry> GetAutoByTag(int slot, string tag)
    {
        var result = new List<SaveEntry>();
        if (string.IsNullOrEmpty(tag))
        {
            return result;
        }
        foreach (SaveEntry entry in GetAuto())
        {
            if (entry.Slot == slot && string.Equals(entry.Tag, tag, StringComparison.Ordinal))
            {
                result.Add(entry);
            }
        }
        return result;
    }

    internal static void DeleteTaggedAutos(int slot, string tag, string keepPath)
    {
        foreach (SaveEntry entry in GetAutoByTag(slot, tag))
        {
            if (!string.IsNullOrEmpty(keepPath) && PathsEqual(entry.FilePath, keepPath))
            {
                continue;
            }

            try
            {
                if (File.Exists(entry.FilePath))
                {
                    File.Delete(entry.FilePath);
                }
                if (File.Exists(entry.MetaPath))
                {
                    File.Delete(entry.MetaPath);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not replace automatic backup " +
                                      entry.FilePath + ": " + ex.Message);
            }
        }
    }

    internal static string LatestAutoHash(int slot)
    {
        SaveEntry latest = null;
        foreach (SaveEntry entry in GetAuto())
        {
            if (entry.Slot != slot)
            {
                continue;
            }
            if (latest == null || entry.Created > latest.Created)
            {
                latest = entry;
            }
        }

        if (latest == null)
        {
            return null;
        }

        SaveMeta meta = LoadMeta(latest.FilePath);
        if (meta != null && !string.IsNullOrEmpty(meta.hash))
        {
            return meta.hash;
        }
        return null;
    }

    internal static bool LoadIntoSlot(SaveEntry entry, int targetSlot, out string error)
    {
        error = null;
        if (entry == null || !File.Exists(entry.FilePath))
        {
            error = "The selected save is no longer present. The list was refreshed.";
            return false;
        }

        if (!TryReadSave(entry.FilePath, out _, out string reason))
        {
            error = "The selected save is damaged: " + reason;
            return false;
        }

        string target = SulfurSaveState.GetSlotFilePath(targetSlot);
        try
        {
            if (File.Exists(target) && !PathsEqual(target, entry.FilePath))
            {
                // Keep the replaced file outside the auto list. Loading must
                // not add a new save row.
                if (TryReadSave(target, out _, out _))
                {
                    string targetHash = ComputeHash(target);
                    string sourceHash = ComputeHash(entry.FilePath);
                    bool alreadyStored = !string.IsNullOrEmpty(targetHash) &&
                        (string.Equals(targetHash, sourceHash, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(targetHash, LatestAutoHash(targetSlot), StringComparison.OrdinalIgnoreCase));
                    if (alreadyStored)
                    {
                        Plugin.Log.LogDebug("Skipping duplicate archive of slot " + targetSlot +
                                            " before loading " + entry.Name + ".");
                    }
                    else
                    {
                        ArchiveReplacedSlot(target, targetSlot);
                    }
                }
            }

            CopyAtomic(entry.FilePath, target);
            Plugin.Log.LogInfo("Loaded " + entry.FilePath + " into slot " + targetSlot);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Plugin.Log.LogWarning("Could not load save into slot " + targetSlot + ": " + ex);
            return false;
        }
    }

    private static void ArchiveReplacedSlot(string source, int slot)
    {
        try
        {
            EnsureFolders();
            string name = "replaced_slot" + slot + "_" +
                          DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) +
                          ".sss";
            CopyFile(source, Path.Combine(TrashDir, name));
            Plugin.Log.LogInfo("Archived the replaced contents of slot " + slot + " in Trash.");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not archive slot " + slot + " before loading: " + ex.Message);
        }
    }

    internal static void CleanupDeletedSlots()
    {
        for (int slot = 1; slot <= SulfurSaveState.MAX_SLOTS; slot++)
        {
            if (!File.Exists(SulfurSaveState.GetSlotFilePath(slot)))
            {
                RemoveSlotData(slot);
            }
        }
    }

    internal static void CleanupLegacyAutos()
    {
        foreach (SaveEntry entry in GetAuto())
        {
            if (!string.Equals(entry.Tag, StageStartTag, StringComparison.Ordinal))
            {
                MoveToTrash(entry, out _);
            }
        }
    }

    internal static void RemoveSlotData(int slot)
    {
        if (slot <= 0)
        {
            return;
        }

        var entries = new List<SaveEntry>();
        foreach (SaveEntry entry in GetManual())
        {
            if (entry.Slot == slot)
            {
                entries.Add(entry);
            }
        }
        foreach (SaveEntry entry in GetAuto())
        {
            if (entry.Slot == slot)
            {
                entries.Add(entry);
            }
        }

        if (entries.Count == 0)
        {
            return;
        }

        string folder = Path.Combine(TrashDir, "deleted_slot" + slot + "_" +
                                               DateTime.Now.ToString("yyyyMMdd-HHmmss-fff",
                                                   CultureInfo.InvariantCulture));
        try
        {
            EnsureFolders();
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not create trash folder for deleted slot " + slot + ": " + ex.Message);
            return;
        }

        int moved = 0;
        foreach (SaveEntry entry in entries)
        {
            try
            {
                if (File.Exists(entry.FilePath))
                {
                    File.Move(entry.FilePath, Path.Combine(folder, Path.GetFileName(entry.FilePath)));
                    moved++;
                }
                if (File.Exists(entry.MetaPath))
                {
                    File.Move(entry.MetaPath, Path.Combine(folder, Path.GetFileName(entry.MetaPath)));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not move save manager data for deleted slot " +
                                      slot + ": " + ex.Message);
            }
        }

        Plugin.Log.LogInfo("Moved " + moved + " save manager file(s) for deleted slot " +
                           slot + " to Trash.");
    }

    internal static bool MoveToTrash(SaveEntry entry, out string error)
    {
        error = null;
        if (entry == null || entry.Kind == SaveKind.GameSlot)
        {
            error = "Game slot files must be deleted from the game's own save selector.";
            return false;
        }

        try
        {
            string folder = Path.Combine(TrashDir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(folder);
            string name = Path.GetFileName(entry.FilePath);
            File.Move(entry.FilePath, Path.Combine(folder, name));
            if (File.Exists(entry.MetaPath))
            {
                File.Move(entry.MetaPath, Path.Combine(folder, Path.GetFileName(entry.MetaPath)));
            }
            Plugin.Log.LogInfo("Moved save to trash: " + entry.FilePath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Plugin.Log.LogWarning("Could not delete save " + entry.FilePath + ": " + ex);
            return false;
        }
    }

    internal static bool TryReadSave(string path, out SulfurSaveState data, out string reason)
    {
        data = null;
        reason = null;
        try
        {
            if (!File.Exists(path))
            {
                reason = "file is missing";
                return false;
            }
            if (new FileInfo(path).Length == 0)
            {
                reason = "file is empty";
                return false;
            }

            data = SulfurSaveState.Decompress(File.ReadAllBytes(path));
            if (data == null || data.loadResult != LoadResults.OK)
            {
                reason = data == null ? "unknown data" : data.loadResult.ToString();
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    internal static string ComputeHash(string path)
    {
        try
        {
            using SHA256 sha = SHA256.Create();
            using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] hash = sha.ComputeHash(stream);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }

    internal static void ApplyData(SaveEntry entry, SulfurSaveState data)
    {
        if (entry == null || data == null)
        {
            return;
        }
        entry.Slot = data.slotIndex > 0 ? data.slotIndex : entry.Slot;
        entry.GameTick = data.GAME_TICK;
        entry.PlayTime = data.PLAYTIME;
        entry.Difficulty = data.DIFFICULTY;
        entry.Version = data.VERSION;
        entry.HardcoreDead = data.HARDCORE_DEAD;
        entry.Valid = true;
        entry.Error = null;
    }

    private static bool TryParseCreated(string value, out DateTime created)
    {
        return DateTime.TryParseExact(value, MetaDateFormat, CultureInfo.InvariantCulture,
                   DateTimeStyles.None, out created) ||
               DateTime.TryParseExact(value, LegacyMetaDateFormat, CultureInfo.InvariantCulture,
                   DateTimeStyles.None, out created);
    }

    internal static SaveMeta LoadMeta(string savePath)
    {
        try
        {
            string path = savePath + MetaSuffix;
            if (!File.Exists(path))
            {
                return null;
            }
            SaveMeta meta = JsonUtility.FromJson<SaveMeta>(File.ReadAllText(path, Encoding.UTF8));
            return meta;
        }
        catch
        {
            return null;
        }
    }

    internal static bool SaveMeta(SaveEntry entry, string hash)
    {
        string temp = entry.MetaPath + ".tmp";
        try
        {
            var meta = new SaveMeta
            {
                name = entry.Name,
                slot = entry.Slot,
                kind = entry.Kind.ToString(),
                created = entry.Created.ToString(MetaDateFormat, CultureInfo.InvariantCulture),
                size = entry.Size,
                gameTick = entry.GameTick,
                playTime = entry.PlayTime,
                difficulty = (int)entry.Difficulty,
                version = entry.Version,
                hardcoreDead = entry.HardcoreDead,
                promotedFromAuto = entry.PromotedFromAuto,
                tag = entry.Tag,
                hash = hash
            };
            File.WriteAllText(temp, JsonUtility.ToJson(meta, true), Encoding.UTF8);
            if (File.Exists(entry.MetaPath))
            {
                File.Replace(temp, entry.MetaPath, null);
            }
            else
            {
                File.Move(temp, entry.MetaPath);
            }
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not write save metadata " + entry.MetaPath + ": " + ex.Message);
            return false;
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    internal static void CopyFile(string source, string destination)
    {
        Exception last = null;
        for (int attempt = 0; attempt < IoRetryCount; attempt++)
        {
            try
            {
                File.Copy(source, destination, true);
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                System.Threading.Thread.Sleep(IoRetryDelayMs);
            }
        }
        throw last ?? new IOException("Could not copy " + source);
    }

    private static void WriteCompressedSave(string path, SulfurSaveState data)
    {
        byte[] bytes = SulfurSaveState.Compress(data);
        if (bytes == null || bytes.Length == 0)
        {
            throw new IOException("Could not encode save data.");
        }

        string temp = path + ".sm.tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    internal static void CopyAtomic(string source, string destination)
    {
        string temp = destination + ".sm.tmp";
        try
        {
            CopyFile(source, temp);
            if (File.Exists(destination))
            {
                File.Replace(temp, destination, null);
            }
            else
            {
                File.Move(temp, destination);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    internal static void OpenFolder()
    {
        try
        {
            EnsureFolders();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = RootDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not open save folder: " + ex.Message);
        }
    }

    private static int ParseSlotFromName(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        string[] parts = stem.Split('_');
        foreach (string part in parts)
        {
            if (part.StartsWith("slot", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(part.Substring(4), out int slot))
            {
                return slot;
            }
        }
        return 1;
    }

    private static bool PathsEqual(string a, string b)
    {
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string Sanitize(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "save";
        }

        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ')
            {
                sb.Append(c);
            }
        }

        string result = sb.ToString().Trim().Replace(' ', '_');
        return string.IsNullOrEmpty(result) ? "save" : result;
    }
}
