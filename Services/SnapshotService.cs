using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SessionGuard.Models;

namespace SessionGuard.Services;

public sealed class SnapshotService
{
    public SessionSnapshot Capture(AppSettings settings)
    {
        var blacklist = new HashSet<string>(settings.Blacklist, StringComparer.OrdinalIgnoreCase);
        var explorerFolders = GetOpenExplorerFolders();
        var screens = Screen.AllScreens;
        var shellWindow = NativeMethods.GetShellWindow();
        uint ownPid = (uint)Environment.ProcessId;

        var entries = new List<WindowEntry>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (hWnd == shellWindow || !NativeMethods.IsWindowVisible(hWnd))
                return true;

            if (NativeMethods.IsCloaked(hWnd))
                return true;

            long exStyle = NativeMethods.GetWindowLongPtrSafe(hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                return true;

            int titleLen = NativeMethods.GetWindowTextLength(hWnd);
            if (titleLen <= 0)
                return true;

            var sb = new StringBuilder(titleLen + 1);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title))
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == ownPid)
                return true;

            string processName;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
            }
            catch
            {
                return true;
            }

            if (blacklist.Contains(processName))
                return true;

            var placement = new NativeMethods.WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
            };
            if (!NativeMethods.GetWindowPlacement(hWnd, ref placement))
                return true;

            string windowState = placement.showCmd switch
            {
                NativeMethods.SW_SHOWMAXIMIZED => "Maximized",
                NativeMethods.SW_SHOWMINIMIZED => "Minimized",
                _ => "Normal"
            };

            var rc = placement.rcNormalPosition;
            int width = rc.Right - rc.Left;
            int height = rc.Bottom - rc.Top;
            if (width <= 50 || height <= 50)
                return true;

            string monitorLabel = GetMonitorLabel(hWnd, screens);

            if (string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                if (!explorerFolders.TryGetValue(hWnd, out string? folderPath) || string.IsNullOrWhiteSpace(folderPath))
                    return true;

                entries.Add(new WindowEntry
                {
                    Type = "explorer",
                    ProcessName = "explorer",
                    Title = title,
                    TargetPath = folderPath,
                    MonitorLabel = monitorLabel,
                    Placement = new WindowPlacementInfo
                    {
                        X = rc.Left,
                        Y = rc.Top,
                        Width = width,
                        Height = height,
                        WindowState = windowState
                    }
                });
                return true;
            }

            string? exePath = NativeMethods.GetProcessPath(pid);
            if (string.IsNullOrWhiteSpace(exePath))
                return true;

            entries.Add(new WindowEntry
            {
                Type = "app",
                ProcessName = processName,
                Title = title,
                TargetPath = exePath,
                MonitorLabel = monitorLabel,
                Placement = new WindowPlacementInfo
                {
                    X = rc.Left,
                    Y = rc.Top,
                    Width = width,
                    Height = height,
                    WindowState = windowState
                }
            });

            return true;
        }, IntPtr.Zero);

        return new SessionSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            MonitorCount = screens.Length,
            Windows = entries
        };
    }

    private static string GetMonitorLabel(IntPtr hWnd, Screen[] screens)
    {
        var screen = Screen.FromHandle(hWnd);
        int idx = Array.IndexOf(screens, screen);
        if (idx < 0) idx = 0;
        string primaryTag = screen.Primary ? "Ana · " : "";
        return $"Monitör {idx + 1} ({primaryTag}{screen.Bounds.Width}×{screen.Bounds.Height})";
    }

    private static Dictionary<IntPtr, string> GetOpenExplorerFolders()
    {
        var result = new Dictionary<IntPtr, string>();
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return result;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return result;

            try
            {
                dynamic? windows = shell.Windows();
                if (windows == null) return result;

                try
                {
                    int count = windows.Count;
                    for (int i = 0; i < count; i++)
                    {
                        dynamic? win = null;
                        try
                        {
                            win = windows.Item(i);
                            if (win == null) continue;
                            string? url = win.LocationURL as string;
                            if (string.IsNullOrWhiteSpace(url)) continue;

                            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.IsFile)
                            {
                                long hwndVal = (long)win.HWND;
                                result[(IntPtr)hwndVal] = uri.LocalPath;
                            }
                        }
                        catch { }
                        finally
                        {
                            ReleaseComObject((object?)win);
                        }
                    }
                }
                finally
                {
                    ReleaseComObject((object?)windows);
                }
            }
            finally
            {
                ReleaseComObject((object?)shell);
            }
        }
        catch { }

        return result;
    }

    private static void ReleaseComObject(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
            Marshal.FinalReleaseComObject(obj);
    }
}
