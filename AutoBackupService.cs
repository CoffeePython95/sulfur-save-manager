using PerfectRandom.Sulfur.Core;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SulfurSaveManager;

internal sealed class AutoBackupService
{
    private struct Stamp
    {
        public long Length;
        public DateTime WriteUtc;
    }

    private readonly Dictionary<int, Stamp> seen = new Dictionary<int, Stamp>();
    private float nextScan;

    internal void Update()
    {
        if (!Plugin.AutoBackupEnabled.Value)
        {
            return;
        }

        if (Time.unscaledTime < nextScan)
        {
            return;
        }

        int interval = Plugin.AutoBackupInterval != null ? Plugin.AutoBackupInterval.Value : 5;
        nextScan = Time.unscaledTime + Mathf.Max(1, interval);

        for (int slot = 1; slot <= SulfurSaveState.MAX_SLOTS; slot++)
        {
            ScanSlot(slot);
        }
    }

    internal void ForceScan()
    {
        nextScan = 0f;
    }

    internal bool BackupNow(int slot)
    {
        if (slot <= 0)
        {
            return false;
        }

        string path = SulfurSaveState.GetSlotFilePath(slot);
        if (!File.Exists(path))
        {
            return false;
        }

        if (TryBackup(slot, path))
        {
            Remember(slot, path);
            return true;
        }
        return false;
    }

    private void ScanSlot(int slot)
    {
        string path = SulfurSaveState.GetSlotFilePath(slot);
        Stamp stamp;
        if (!TryStamp(path, out stamp))
        {
            return;
        }

        if (!seen.TryGetValue(slot, out Stamp previous))
        {
            // The first observation creates a starting snapshot only when the
            // slot has no snapshot yet. The game's own RollingBackups are left alone.
            seen[slot] = stamp;
            if (!SaveCatalog.HasAutoForSlot(slot))
            {
                TryBackup(slot, path);
            }
            else
            {
                string hash = SaveCatalog.ComputeHash(path);
                if (!string.IsNullOrEmpty(hash) && SaveCatalog.LatestAutoHash(slot) != hash)
                {
                    TryBackup(slot, path);
                }
            }
            return;
        }

        if (previous.Length == stamp.Length && previous.WriteUtc == stamp.WriteUtc)
        {
            return;
        }

        if (TryBackup(slot, path))
        {
            seen[slot] = stamp;
        }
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
            Remember(slot, path);
            return false;
        }

        string error;
        SaveEntry entry = SaveCatalog.CreateAuto(path, slot, data, out error);
        if (entry == null)
        {
            Plugin.Log.LogWarning("Autosave failed for slot " + slot + ": " + error);
            return false;
        }

        Plugin.Log.LogDebug("Autosave snapshot created for slot " + slot + ": " + Path.GetFileName(entry.FilePath));
        return true;
    }

    private void Remember(int slot, string path)
    {
        if (TryStamp(path, out Stamp stamp))
        {
            seen[slot] = stamp;
        }
    }

    private static bool TryStamp(string path, out Stamp stamp)
    {
        stamp = default;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0)
            {
                return false;
            }
            stamp.Length = info.Length;
            stamp.WriteUtc = info.LastWriteTimeUtc;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
