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
    private const string ChurchCheckpointTag = "church-checkpoint";

    private readonly Dictionary<int, float> pending = new Dictionary<int, float>();
    private readonly Dictionary<int, bool> pendingChurch = new Dictionary<int, bool>();
    private readonly Dictionary<int, bool> churchActive = new Dictionary<int, bool>();
    private readonly Dictionary<int, bool> churchNewVisit = new Dictionary<int, bool>();
    private readonly Dictionary<int, float> churchNextCheckpoint = new Dictionary<int, float>();
    private readonly Dictionary<int, string> lastLocation = new Dictionary<int, string>();
    private readonly Dictionary<int, string> forcedLocation = new Dictionary<int, string>();
    private readonly Dictionary<int, float> forcedLocationAt = new Dictionary<int, float>();
    private readonly Dictionary<int, bool> pendingForced = new Dictionary<int, bool>();
    private readonly Dictionary<int, float> suppressAutos = new Dictionary<int, float>();
    private bool initialized;

    internal void Initialize()
    {
        if (initialized || !Plugin.AutoBackupEnabled.Value)
        {
            initialized = true;
            return;
        }

        initialized = true;

        // Only the playthrough slot that was last active needs a startup
        // safety snapshot. Other slots get one on their next game write.
        SaveCatalog.CleanupDeletedSlots();
        int slot = SaveCatalog.CurrentSlotOrLast();
        SaveCatalog.MigrateLegacyNames(slot);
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
            bool forced = pendingForced.TryGetValue(slot, out bool force) && force;
            pendingChurch.Remove(slot);
            pendingForced.Remove(slot);

            if (!church && !forced)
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

    internal void ForgetSlot(int slot)
    {
        pending.Remove(slot);
        pendingChurch.Remove(slot);
        pendingForced.Remove(slot);
        churchActive.Remove(slot);
        churchNewVisit.Remove(slot);
        churchNextCheckpoint.Remove(slot);
        lastLocation.Remove(slot);
        forcedLocation.Remove(slot);
        forcedLocationAt.Remove(slot);
        suppressAutos.Remove(slot);
    }

    internal void SuppressForLoad(int slot, float seconds = 60f)
    {
        if (slot <= 0)
        {
            return;
        }

        pending.Remove(slot);
        pendingChurch.Remove(slot);
        pendingForced.Remove(slot);
        churchActive[slot] = false;
        churchNewVisit[slot] = false;
        churchNextCheckpoint.Remove(slot);
        lastLocation.Remove(slot);
        forcedLocation.Remove(slot);
        forcedLocationAt.Remove(slot);
        // A load passes through menu/onboarding scenes and writes the save
        // several times. The loaded save is already in the catalog, so none
        // of those writes should create a new auto.
        suppressAutos[slot] = Time.realtimeSinceStartup + Math.Max(1f, seconds);
    }

    private bool AutosSuppressed(int slot)
    {
        return suppressAutos.TryGetValue(slot, out float until) &&
               Time.realtimeSinceStartup < until;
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
        bool suppressed = AutosSuppressed(slot);
        bool church = SaveCatalog.IsCurrentLocationChurch();
        bool known = churchActive.TryGetValue(slot, out bool wasChurch);
        if (church && known && !wasChurch && !suppressed)
        {
            churchNewVisit[slot] = true;
        }
        if (!church)
        {
            churchNewVisit.Remove(slot);
            churchNextCheckpoint.Remove(slot);
        }
        churchActive[slot] = church;
        pendingChurch[slot] = church;

        string location = SaveCatalog.CurrentLocationName();
        bool leavingChurch = false;
        if (!string.IsNullOrEmpty(location))
        {
            if (lastLocation.TryGetValue(slot, out string previous) &&
                !string.Equals(previous, location, StringComparison.Ordinal))
            {
                leavingChurch = string.Equals(previous, "Church", StringComparison.Ordinal) &&
                                !string.Equals(location, "Church", StringComparison.Ordinal);
                if (leavingChurch && !suppressed)
                {
                    Plugin.Log.LogInfo("Leaving Church for " + location +
                                       " on slot " + slot + "; forcing a snapshot.");
                }
            }
            lastLocation[slot] = location;
        }
        if (leavingChurch && !suppressed)
        {
            forcedLocation[slot] = location;
            forcedLocationAt[slot] = Time.realtimeSinceStartup;
        }
        if (forcedLocation.ContainsKey(slot) &&
            Time.realtimeSinceStartup - forcedLocationAt[slot] > 120f)
        {
            forcedLocation.Remove(slot);
            forcedLocationAt.Remove(slot);
        }
        if (suppressed)
        {
            pending.Remove(slot);
            pendingChurch.Remove(slot);
            pendingForced.Remove(slot);
            return;
        }

        bool wasForced = pendingForced.TryGetValue(slot, out bool existingForce) && existingForce;
        bool mustForce = forcedLocation.ContainsKey(slot) || wasForced;
        pendingForced[slot] = mustForce;

        float now = Time.unscaledTime;
        float due = now + DebounceSeconds;
        if (!church && !mustForce)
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
        if (AutosSuppressed(slot))
        {
            return false;
        }

        if (!SaveCatalog.TryReadSave(path, out SulfurSaveState data, out string reason))
        {
            Plugin.Log.LogWarning("Autosave skipped slot " + slot + ": " + reason);
            return false;
        }

        string hash = SaveCatalog.ComputeHash(path);
        string dataLocation = SaveCatalog.CurrentLocationName();
        if (!string.IsNullOrEmpty(dataLocation) &&
            forcedLocation.TryGetValue(slot, out string requestedLocation) &&
            string.Equals(requestedLocation, dataLocation, StringComparison.Ordinal))
        {
            forcedLocation.Remove(slot);
            forcedLocationAt.Remove(slot);
        }

        if (SaveCatalog.IsChurchEnvironmentNow(data))
        {
            return TryBackupChurch(slot, path, data, hash);
        }

        churchActive[slot] = false;
        churchNewVisit.Remove(slot);
        churchNextCheckpoint.Remove(slot);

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
        var checkpoints = new List<SaveEntry>();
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
            else if (string.Equals(candidate.Tag, ChurchCheckpointTag, StringComparison.Ordinal))
            {
                checkpoints.Add(candidate);
            }
        }

        float checkpointInterval = CheckpointIntervalSeconds();

        bool newVisit = churchNewVisit.TryGetValue(slot, out bool flagged) && flagged;
        if (!newVisit && latest != null && !IsChurchTag(latest.Tag))
        {
            newVisit = true;
        }
        if (!newVisit && entries.Count == 0 && rollings.Count == 0 && checkpoints.Count == 0)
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

            // Drop the previous visit's snapshots after the new entry is safe.
            SaveCatalog.DeleteTaggedAutos(slot, ChurchEntryTag, entry.FilePath);
            SaveCatalog.DeleteTaggedAutos(slot, ChurchRollingTag, null);
            SaveCatalog.DeleteTaggedAutos(slot, ChurchCheckpointTag, null);
            churchNewVisit[slot] = false;
            churchActive[slot] = true;
            if (checkpointInterval > 0f)
            {
                churchNextCheckpoint[slot] = Time.unscaledTime + checkpointInterval;
            }
            else
            {
                churchNextCheckpoint.Remove(slot);
            }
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
        bool sameContent = !string.IsNullOrEmpty(hash) && latestMeta != null &&
                           string.Equals(latestMeta.hash, hash, StringComparison.OrdinalIgnoreCase);

        if (checkpointInterval > 0f && ChurchCheckpointDue(slot, entries, checkpoints))
        {
            churchNextCheckpoint[slot] = Time.unscaledTime + checkpointInterval;
            if (sameContent)
            {
                return false;
            }

            SaveEntry checkpoint = SaveCatalog.CreateAuto(path, slot, data, out string checkpointError,
                "Church checkpoint", ChurchCheckpointTag);
            if (checkpoint == null)
            {
                Plugin.Log.LogWarning("Church checkpoint failed for slot " + slot + ": " + checkpointError);
                return false;
            }
            OnSnapshotCreated(slot, checkpoint);
            return true;
        }

        if (sameContent)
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

    private static float CheckpointIntervalSeconds()
    {
        int minutes = Plugin.AutoBackupMinInterval != null ? Plugin.AutoBackupMinInterval.Value : 5;
        return minutes > 0 ? minutes * 60f : 0f;
    }

    private bool ChurchCheckpointDue(int slot, List<SaveEntry> entries, List<SaveEntry> checkpoints)
    {
        float interval = CheckpointIntervalSeconds();
        if (interval <= 0f)
        {
            return false;
        }

        float now = Time.unscaledTime;
        if (!churchNextCheckpoint.TryGetValue(slot, out float next))
        {
            DateTime baseTime = entries.Count > 0 ? entries[0].Created : DateTime.Now;
            if (checkpoints.Count > 0 && checkpoints[0].Created > baseTime)
            {
                baseTime = checkpoints[0].Created;
            }
            double elapsed = Math.Max(0.0, (DateTime.Now - baseTime).TotalSeconds);
            next = elapsed < interval
                ? now + (float)(interval - elapsed)
                : now;
            churchNextCheckpoint[slot] = next;
        }
        return now >= next;
    }

    private static bool IsChurchTag(string tag)
    {
        return string.Equals(tag, ChurchEntryTag, StringComparison.Ordinal) ||
               string.Equals(tag, ChurchRollingTag, StringComparison.Ordinal) ||
               string.Equals(tag, ChurchCheckpointTag, StringComparison.Ordinal);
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
