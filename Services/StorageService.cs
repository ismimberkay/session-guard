using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Win32;
using SessionGuard.Models;

namespace SessionGuard.Services;

public sealed class StorageService
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "SessionGuard";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string BaseDir { get; }
    public string SnapshotsDir { get; }
    public string SettingsPath { get; }
    public string StatePath { get; }

    public StorageService()
    {
        BaseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SessionGuard");
        SnapshotsDir = Path.Combine(BaseDir, "snapshots");
        SettingsPath = Path.Combine(BaseDir, "settings.json");
        StatePath = Path.Combine(BaseDir, "state.json");

        Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(SnapshotsDir);
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                {
                    bool startupEnabled = IsStartupEnabled();
                    settings.StartWithWindows = startupEnabled;
                    if (startupEnabled && !IsStartupPathCurrent())
                        SetStartupEnabled(true);
                    return settings;
                }
            }
        }
        catch { }

        var defaults = new AppSettings { StartWithWindows = IsStartupEnabled() };
        SaveSettings(defaults);
        return defaults;
    }

    public void SaveSettings(AppSettings settings)
    {
        settings.IntervalMinutes = Math.Clamp(settings.IntervalMinutes, 1, 120);
        settings.MaxSnapshots = Math.Clamp(settings.MaxSnapshots, 1, 100);
        WriteAtomicJson(SettingsPath, settings);
        if (settings.StartWithWindows)
        {
            if (!IsStartupPathCurrent())
                SetStartupEnabled(true);
        }
        else if (IsStartupEnabled())
        {
            SetStartupEnabled(false);
        }
    }

    public AppState LoadState()
    {
        try
        {
            if (File.Exists(StatePath))
            {
                var json = File.ReadAllText(StatePath);
                var state = JsonSerializer.Deserialize<AppState>(json, JsonOptions);
                if (state != null) return state;
            }
        }
        catch { }

        return new AppState { CleanExit = true };
    }

    public void SaveState(AppState state)
    {
        state.LastUpdatedAt = DateTimeOffset.Now;
        WriteAtomicJson(StatePath, state);
    }

    public string SaveSnapshot(SessionSnapshot snapshot, int maxSnapshots)
    {
        string baseName = $"snapshot-{snapshot.CapturedAt:yyyy-MM-dd_HH-mm-ss}";
        string fullPath = Path.Combine(SnapshotsDir, $"{baseName}.json");
        int suffix = 1;
        while (File.Exists(fullPath))
        {
            fullPath = Path.Combine(SnapshotsDir, $"{baseName}_{suffix:D2}.json");
            suffix++;
        }
        WriteAtomicJson(fullPath, snapshot);
        PruneSnapshots(maxSnapshots);
        return fullPath;
    }

    public List<FileInfo> ListSnapshotFiles()
    {
        if (!Directory.Exists(SnapshotsDir)) return new List<FileInfo>();
        return new DirectoryInfo(SnapshotsDir)
            .GetFiles("snapshot-*.json")
            .OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public SessionSnapshot? LoadSnapshot(string fullPath)
    {
        try
        {
            if (!File.Exists(fullPath)) return null;
            var json = File.ReadAllText(fullPath);
            return JsonSerializer.Deserialize<SessionSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void PruneSnapshots(int maxSnapshots)
    {
        var files = ListSnapshotFiles();
        for (int i = maxSnapshots; i < files.Count; i++)
        {
            try { files[i].Delete(); } catch { }
        }
    }

    private static void WriteAtomicJson<T>(string targetPath, T data)
    {
        string tmpPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(data, JsonOptions);
        try
        {
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    private static string GetExpectedStartupCommand()
    {
        string exePath = Environment.ProcessPath ?? System.Windows.Forms.Application.ExecutablePath;
        return $"\"{exePath}\" --minimized";
    }

    public static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            return key?.GetValue(RunValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsStartupPathCurrent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            return key?.GetValue(RunValueName) is string s &&
                   string.Equals(s.Trim(), GetExpectedStartupCommand(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void SetStartupEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key == null) return;
            if (enabled)
            {
                key.SetValue(RunValueName, GetExpectedStartupCommand());
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }
}
