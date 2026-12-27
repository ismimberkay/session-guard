namespace SessionGuard.Models;

public sealed class AppSettings
{
    public int IntervalMinutes { get; set; } = 10;
    public int MaxSnapshots { get; set; } = 12;
    public bool StartWithWindows { get; set; } = false;
    public bool CloseToExit { get; set; } = false;
    public List<string> Blacklist { get; set; } = new()
    {
        "Taskmgr",
        "ApplicationFrameHost",
        "LockApp",
        "SearchHost",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "TextInputHost",
        "steamwebhelper",
        "SessionGuard"
    };
}

public sealed class AppState
{
    public bool CleanExit { get; set; } = true;
    public string? LastSnapshotFile { get; set; }
    public DateTimeOffset LastUpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class SessionSnapshot
{
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.Now;
    public int MonitorCount { get; set; }
    public List<WindowEntry> Windows { get; set; } = new();
}

public sealed class WindowEntry
{
    public string Type { get; set; } = "app"; // "app" or "explorer"
    public string ProcessName { get; set; } = "";
    public string Title { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public string MonitorLabel { get; set; } = "Monitör 1";
    public WindowPlacementInfo Placement { get; set; } = new();
}

public sealed class WindowPlacementInfo
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string WindowState { get; set; } = "Normal"; // Normal, Maximized, Minimized
}
