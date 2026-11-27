using PerfectRandom.Sulfur.Core;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SulfurSaveManager;

internal sealed class AutoBackupService
{
    private const float DebounceSeconds = 2f;
    private const string ChurchEntryTag = "church-entry";
    private const string ChurchRollingTag = "church-rolling";

    private readonly Dictionary<int, float> pending = new Dictionary<int, float>();
    private readonly Dictionary<int, bool> pendingChurch = new Dictionary<int, bool>();
    private readonly Dictionary<int, bool> churchActive = new Dictionary<int, bool>();
    private readonly Dictionary<int, bool> churchNewVisit = new Dictionary<int, bool>();
    private bool initialized;

    internal void Initialize()
    {
        if (initialized || !Plugin.AutoBackupEnabled.Value)
        {
            initialized = true;
            return;
        }

        initialized = true;
        for (int slot = 1; slot <= SulfurSaveState.MAX_SLOTS; slot++)
        {
            string path = SulfurSaveState.GetSlotFilePath(slot);
            if (!File.Exists(path))
            {
                continue;
            }

            if (!SaveCatalog.HasAutoForSlot(slot))
            {
                BackupNow(slot);
                continue;
            }

            string hash = SaveCatalog.ComputeHash(path);
            if (!string.IsNullOrEmpty(hash) && SaveCatalog.LatestAutoHash(slot) != hash)
            {
                BackupNow(slot);
            }
        }

        SaveCatalog.TrimAutoBackups();
    }

    internal void Update()
    {
        if (!Plugin.AutoBackupEnabled.Value || pending.Count == 0)
        {
            return;
        }

        List<int> ready = null;
        foreach (KeyValuePair<int, float> item in pending)
        {
            if (Time.unscaledTime >= item.Value)
            {
                if (ready == null)
                {
                    ready = new List<int>();
                }
                ready.Add(item.Key);
            }
        }

        if (ready == null)
        {
            return;
        }

        foreach (int slot in ready)
        {
            bool church = pendingChurch.TryGetValue(slot, out bool flag) && flag;
            pendingChurch.Remove(slot);

            if (!church)
            {
                float wait = ThrottleWaitSeconds(slot);
                if (wait > 0f)
                {
                    pending[slot] = Time.unscaledTime + wait;
                    continue;
                }
            }

            pending.Remove(slot);
            BackupNow(slot);
        }
    }

    internal void ResetChurchVisit(int slot)
    {
        if (slot <= 0)
        {
            return;
        }

        pending.Remove(slot);
        pendingChurch.Remove(slot);
        churchActive[slot] = false;
        churchNewVisit[slot] = true;
    }

    internal void RequestBackup(int slot)
    {
        if (!Plugin.AutoBackupEnabled.Value || slot <= 0)
        {
            return;
        }

        // The game has just written the file. Wait for the burst of writes
        // around a transition to finish, then take one snapshot. The earliest
        // valid time wins so a continuous stream of writes cannot starve it.
        bool church = SaveCatalog.IsCurrentLocationChurch();
        bool known = churchActive.TryGetValue(slot, out bool wasChurch);
        if (church && known && !wasChurch)
        {
            churchNewVisit[slot] = true;
        }
        if (!church)
        {
            churchNewVisit.Remove(slot);
        }
        churchActive[slot] = church;
        pendingChurch[slot] = church;

        float now = Time.unscaledTime;
        float due = now + DebounceSeconds;
        if (!church)
        {
            float wait = ThrottleWaitSeconds(slot);
            if (wait > 0f)
            {
                due = Math.Max(due, now + wait);
            }
        }
        if (!pending.TryGetValue(slot, out float existing) || existing > due)
        {
            pending[slot] = due;
        }
    }

    private static float ThrottleWaitSeconds(int slot)
    {
        int minutes = Plugin.AutoBackupMinInterval != null ? Plugin.AutoBackupMinInterval.Value : 5;
        if (minutes <= 0)
        {
            return 0f;
        }

        DateTime? last = SaveCatalog.LatestAutoRecordTimeUtc(slot);
        if (last == null)
        {
            return 0f;
        }

        double elapsed = (DateTime.UtcNow - last.Value).TotalSeconds;
        double wait = minutes * 60.0 - Math.Max(0.0, elapsed);
        return wait > 0.0 ? (float)wait : 0f;
    }

    internal bool BackupNow(int slot)
    {
        if (!Plugin.AutoBackupEnabled.Value || slot <= 0)
        {
            return false;
        }

        string path = SulfurSaveState.GetSlotFilePath(slot);
        if (!File.Exists(path))
        {
            return false;
        }

        return TryBackup(slot, path);
    }

    private bool TryBackup(int slot, string path)
    {
        if (!SaveCatalog.TryReadSave(path, out SulfurSaveState data, out string reason))
        {
            Plugin.Log.LogWarning("Autosave skipped slot " + slot + ": " + reason);
            return false;
        }

        string hash = SaveCatalog.ComputeHash(path);
        if (SaveCatalog.IsChurchEnvironment(data.RESUME_ENVIRONMENT))
        {
            return TryBackupChurch(slot, path, data, hash);
        }

        churchActive[slot] = false;
        churchNewVisit.Remove(slot);

        if (!string.IsNullOrEmpty(hash) && SaveCatalog.LatestAutoHash(slot) == hash)
        {
            return false;
        }

        SaveEntry entry = SaveCatalog.CreateAuto(path, slot, data, out string error);
        if (entry == null)
        {
            Plugin.Log.LogWarning("Autosave failed for slot " + slot + ": " + error);
            return false;
        }

        OnSnapshotCreated(slot, entry);
        return true;
    }

    private bool TryBackupChurch(int slot, string path, SulfurSaveState data, string hash)
    {
        // The hub writes the save constantly. Keep one snapshot for the entry
        // to Church and one rolling snapshot for the current state instead of
        // adding a new file for every write.
        var entries = new List<SaveEntry>();
        var rollings = new List<SaveEntry>();
        SaveEntry latest = null;
        foreach (SaveEntry candidate in SaveCatalog.GetAuto())
        {
            if (candidate.Slot != slot)
            {
                continue;
            }
            if (latest == null)
            {
                latest = candidate;
            }
            if (string.Equals(candidate.Tag, ChurchEntryTag, StringComparison.Ordinal))
            {
                entries.Add(candidate);
            }
            else if (string.Equals(candidate.Tag, ChurchRollingTag, StringComparison.Ordinal))
            {
                rollings.Add(candidate);
            }
        }

        bool newVisit = churchNewVisit.TryGetValue(slot, out bool flagged) && flagged;
        if (!newVisit && latest != null && !IsChurchTag(latest.Tag))
        {
            newVisit = true;
        }
        if (!newVisit && entries.Count == 0 && rollings.Count == 0)
        {
            newVisit = true;
        }

        if (newVisit)
        {
            SaveEntry entry = SaveCatalog.CreateAuto(path, slot, data, out string entryError,
                "Church entry", ChurchEntryTag);
            if (entry == null)
            {
                Plugin.Log.LogWarning("Church entry autosave failed for slot " + slot + ": " + entryError);
                return false;
            }

            // Drop the previous visit's pair after the new entry is safely on disk.
            SaveCatalog.DeleteTaggedAutos(slot, ChurchEntryTag, entry.FilePath);
            SaveCatalog.DeleteTaggedAutos(slot, ChurchRollingTag, null);
            churchNewVisit[slot] = false;
            churchActive[slot] = true;
            OnSnapshotCreated(slot, entry);
            return true;
        }

        churchNewVisit[slot] = false;
        churchActive[slot] = true;

        if (entries.Count == 0)
        {
            SaveEntry entry = SaveCatalog.CreateAuto(path, slot, data, out string entryError,
                "Church entry", ChurchEntryTag);
            if (entry == null)
            {
                Plugin.Log.LogWarning("Church entry autosave failed for slot " + slot + ": " + entryError);
                return false;
            }
            SaveCatalog.DeleteTaggedAutos(slot, ChurchEntryTag, entry.FilePath);
            OnSnapshotCreated(slot, entry);
            return true;
        }

        // Keep only the newest entry if an older duplicate is around.
        SaveCatalog.DeleteTaggedAutos(slot, ChurchEntryTag, entries[0].FilePath);

        SaveMeta latestMeta = latest != null ? SaveCatalog.LoadMeta(latest.FilePath) : null;
        if (!string.IsNullOrEmpty(hash) && latestMeta != null &&
            string.Equals(latestMeta.hash, hash, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        SaveEntry rolling = SaveCatalog.CreateAuto(path, slot, data, out string rollingError,
            "Church", ChurchRollingTag);
        if (rolling == null)
        {
            Plugin.Log.LogWarning("Church autosave failed for slot " + slot + ": " + rollingError);
            return false;
        }

        SaveCatalog.DeleteTaggedAutos(slot, ChurchRollingTag, rolling.FilePath);
        OnSnapshotCreated(slot, rolling);
        return true;
    }

    private static bool IsChurchTag(string tag)
    {
        return string.Equals(tag, ChurchEntryTag, StringComparison.Ordinal) ||
               string.Equals(tag, ChurchRollingTag, StringComparison.Ordinal);
    }

    private static void OnSnapshotCreated(int slot, SaveEntry entry)
    {
        Plugin.Log.LogDebug("Autosave snapshot created for slot " + slot + ": " +
                            Path.GetFileName(entry.FilePath));
        if (SaveManagerController.Instance != null)
        {
            SaveManagerController.Instance.OnAutoBackupCreated();
        }
    }
}
