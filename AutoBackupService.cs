using PerfectRandom.Sulfur.Core;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SulfurSaveManager;

internal sealed class AutoBackupService
{
    private const float DebounceSeconds = 2f;

    private readonly Dictionary<int, float> pending = new Dictionary<int, float>();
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
            float wait = ThrottleWaitSeconds(slot);
            if (wait > 0f)
            {
                pending[slot] = Time.unscaledTime + wait;
                continue;
            }

            pending.Remove(slot);
            BackupNow(slot);
        }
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
        float now = Time.unscaledTime;
        float due = now + DebounceSeconds;
        float wait = ThrottleWaitSeconds(slot);
        if (wait > 0f)
        {
            due = Math.Max(due, now + wait);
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

        Plugin.Log.LogDebug("Autosave snapshot created for slot " + slot + ": " + Path.GetFileName(entry.FilePath));
        if (SaveManagerController.Instance != null)
        {
            SaveManagerController.Instance.OnAutoBackupCreated();
        }
        return true;
    }
}
