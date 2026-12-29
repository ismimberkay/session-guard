using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SessionGuard.Models;

namespace SessionGuard.Services;

public sealed class RestoreService
{
    public async Task<(int succeeded, int failed)> RestoreAsync(
        IEnumerable<WindowEntry> entries,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var list = entries.ToList();
        int succeeded = 0;
        int failed = 0;

        foreach (var entry in list)
        {
            if (ct.IsCancellationRequested) break;

            progress?.Report($"Başlatılıyor: {entry.Title}");
            bool ok = await RestoreSingleAsync(entry, ct);
            if (ok) succeeded++;
            else failed++;
        }

        return (succeeded, failed);
    }

    private static async Task<bool> RestoreSingleAsync(WindowEntry entry, CancellationToken ct)
    {
        try
        {
            var existingHandles = GetVisibleHandlesForProcess(entry.ProcessName);

            ProcessStartInfo psi;
            if (string.Equals(entry.Type, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(entry.TargetPath)) return false;
                psi = new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    UseShellExecute = false
                };
                psi.ArgumentList.Add(entry.TargetPath);
            }
            else
            {
                if (!File.Exists(entry.TargetPath) && !entry.TargetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    return false;

                psi = new ProcessStartInfo
                {
                    FileName = entry.TargetPath,
                    UseShellExecute = true
                };
            }

            using var _ = Process.Start(psi);

            IntPtr newHwnd = await WaitForNewWindowAsync(entry.ProcessName, existingHandles, TimeSpan.FromSeconds(6), ct);
            if (newHwnd != IntPtr.Zero)
            {
                ApplyPlacement(newHwnd, entry.Placement);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<IntPtr> WaitForNewWindowAsync(
        string processName,
        HashSet<IntPtr> existingHandles,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            await Task.Delay(250, ct);
            var current = GetVisibleHandlesForProcess(processName);
            foreach (var hWnd in current)
            {
                if (!existingHandles.Contains(hWnd))
                    return hWnd;
            }
        }

        return IntPtr.Zero;
    }

    private static HashSet<IntPtr> GetVisibleHandlesForProcess(string processName)
    {
        var handles = new HashSet<IntPtr>();
        var pids = new HashSet<uint>();
        try
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                pids.Add((uint)p.Id);
                p.Dispose();
            }
        }
        catch { }

        if (pids.Count == 0) return handles;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsCloaked(hWnd))
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pids.Contains(pid) && NativeMethods.GetWindowTextLength(hWnd) > 0)
            {
                handles.Add(hWnd);
            }
            return true;
        }, IntPtr.Zero);

        return handles;
    }

    private static void ApplyPlacement(IntPtr hWnd, WindowPlacementInfo info)
    {
        int showCmd = info.WindowState switch
        {
            "Maximized" => NativeMethods.SW_SHOWMAXIMIZED,
            "Minimized" => NativeMethods.SW_SHOWMINIMIZED,
            _ => NativeMethods.SW_SHOWNORMAL
        };

        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>(),
            flags = 0,
            showCmd = showCmd,
            rcNormalPosition = new NativeMethods.RECT
            {
                Left = info.X,
                Top = info.Y,
                Right = info.X + info.Width,
                Bottom = info.Y + info.Height
            }
        };

        NativeMethods.SetWindowPlacement(hWnd, ref placement);
    }
}
