using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SessionGuard.Models;
using SessionGuard.Services;
using SessionGuard.UI;
using WinForms = System.Windows.Forms;

namespace SessionGuard;

public partial class App : System.Windows.Application
{
    private const string ShowWindowEventName = "SessionGuard_ShowWindow_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;
    private Task? _ipcTask;
    private readonly StorageService _storage = new();
    private readonly SnapshotService _snapshotService = new();
    private readonly RestoreService _restoreService = new();

    private AppSettings _settings = new();
    private AppState _state = new();
    private Icon? _trayIconBitmap;
    private WinForms.NotifyIcon? _trayIcon;
    private WinForms.ToolStripMenuItem? _lastSavedMenuItem;
    private WinForms.ToolStripMenuItem? _startupMenuItem;
    private DispatcherTimer? _timer;
    private MainWindow? _mainWindow;
    private bool _exitingCleanly;
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--snapshot-now", StringComparer.OrdinalIgnoreCase))
        {
            var settings = _storage.LoadSettings();
            var snapshot = _snapshotService.Capture(settings);
            string path = _storage.SaveSnapshot(snapshot, settings.MaxSnapshots);
            Console.WriteLine($"SNAPSHOT_SAVED:{path}|WINDOWS:{snapshot.Windows.Count}");
            Shutdown(0);
            return;
        }

        _singleInstanceMutex = new Mutex(true, "SessionGuard_SingleInstance_Mutex", out bool isNewInstance);
        if (!isNewInstance)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var existingEvent))
                {
                    using (existingEvent)
                        existingEvent.Set();
                }
            }
            catch { }
            Shutdown(0);
            return;
        }

        StartSecondInstanceListener();

        bool startMinimized = e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);

        _settings = _storage.LoadSettings();
        _state = _storage.LoadState();
        bool unexpectedShutdown = !_state.CleanExit && _storage.ListSnapshotFiles().Count > 0;

        _state.CleanExit = false;
        _storage.SaveState(_state);

        SetupTrayIcon();

        _mainWindow = new MainWindow(
            _storage,
            _restoreService,
            _settings,
            unexpectedShutdown,
            onSnapshotNow: () => TakeSnapshot(showBalloon: false, notifyWindow: true),
            onSettingsChanged: ApplySettingsToTray,
            onOpenFolder: OpenSnapshotsFolder,
            onExitRequested: CleanExitAndShutdown);

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes))
        };
        _timer.Tick += (_, _) => TakeSnapshot(showBalloon: false, notifyWindow: false);
        _timer.Start();

        SystemEvents.SessionEnding += OnSessionEnding;

        if (!unexpectedShutdown && _storage.ListSnapshotFiles().Count == 0)
        {
            TakeSnapshot(showBalloon: false, notifyWindow: false);
        }
        else
        {
            UpdateLastSavedTrayText();
        }

        if (unexpectedShutdown || !startMinimized)
        {
            _mainWindow.ShowAndFocus(0, unexpectedShutdown);
        }
    }

    private void SetupTrayIcon()
    {
        _trayIconBitmap = LoadEmbeddedIcon();

        _lastSavedMenuItem = new WinForms.ToolStripMenuItem("Son kayıt: —") { Enabled = false };
        _startupMenuItem = new WinForms.ToolStripMenuItem("Windows ile Başlat")
        {
            Checked = _settings.StartWithWindows,
            CheckOnClick = true
        };
        _startupMenuItem.Click += (_, _) =>
        {
            _settings.StartWithWindows = _startupMenuItem.Checked;
            _storage.SaveSettings(_settings);
            _mainWindow?.RefreshFromHost(reloadSettings: true);
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_lastSavedMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("SessionGuard'ı Aç", null, (_, _) => _mainWindow?.ShowAndFocus(0));
        menu.Items.Add("Şimdi Yedekle", null, (_, _) => TakeSnapshot(showBalloon: true, notifyWindow: true));
        menu.Items.Add("Kayıt Klasörünü Aç", null, (_, _) => OpenSnapshotsFolder());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Ayarlar & Kara Liste", null, (_, _) => _mainWindow?.ShowAndFocus(1));
        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => CleanExitAndShutdown());

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIconBitmap,
            Text = "SessionGuard — Oturum Koruyucu",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => _mainWindow?.ShowAndFocus(0);
    }

    private void ApplySettingsToTray()
    {
        if (_timer != null)
            _timer.Interval = TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes));

        if (_startupMenuItem != null)
            _startupMenuItem.Checked = _settings.StartWithWindows;
    }

    private void UpdateLastSavedTrayText()
    {
        if (_lastSavedMenuItem == null) return;
        var latest = _storage.ListSnapshotFiles().FirstOrDefault();
        if (latest == null) return;
        var snap = _storage.LoadSnapshot(latest.FullName);
        if (snap != null)
            _lastSavedMenuItem.Text = $"Son kayıt: {snap.CapturedAt:HH:mm} ({snap.Windows.Count} pencere)";
    }

    private void TakeSnapshot(bool showBalloon, bool notifyWindow)
    {
        try
        {
            var snapshot = _snapshotService.Capture(_settings);
            if (snapshot.Windows.Count == 0)
            {
                if (notifyWindow)
                    _mainWindow?.RefreshFromHost("Kaydedilecek açık pencere bulunamadı.");
                return;
            }

            string path = _storage.SaveSnapshot(snapshot, _settings.MaxSnapshots);
            _state.LastSnapshotFile = Path.GetFileName(path);
            _storage.SaveState(_state);

            if (_lastSavedMenuItem != null)
                _lastSavedMenuItem.Text = $"Son kayıt: {snapshot.CapturedAt:HH:mm} ({snapshot.Windows.Count} pencere)";

            if (notifyWindow)
                _mainWindow?.RefreshFromHost($"{snapshot.Windows.Count} pencere başarıyla yedeklendi.", selectNewest: true);
            else
                _mainWindow?.RefreshFromHost(selectNewest: false);

            if (showBalloon && _trayIcon != null)
                _trayIcon.ShowBalloonTip(2000, "SessionGuard", $"{snapshot.Windows.Count} pencere yedeklendi.", WinForms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            if (notifyWindow)
                _mainWindow?.RefreshFromHost($"Yedekleme başarısız: {ex.Message}", isError: true);
        }
    }

    private void StartSecondInstanceListener()
    {
        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            _ipcCts = new CancellationTokenSource();
            var token = _ipcCts.Token;
            var handles = new WaitHandle[] { _showWindowEvent, token.WaitHandle };

            _ipcTask = Task.Run(() =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        int signaled = WaitHandle.WaitAny(handles);
                        if (signaled == 0)
                        {
                            Dispatcher.Invoke(() => _mainWindow?.ShowAndFocus(0));
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                catch (ObjectDisposedException) { }
                catch (OperationCanceledException) { }
            }, token);
        }
        catch { }
    }

    private void OpenSnapshotsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_storage.SnapshotsDir}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        MarkCleanExit();
    }

    private void CleanExitAndShutdown()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        MarkCleanExit();
        _timer?.Stop();
        SystemEvents.SessionEnding -= OnSessionEnding;

        _ipcCts?.Cancel();
        try { _ipcTask?.Wait(500); } catch { }
        _ipcTask = null;
        _ipcCts?.Dispose();
        _ipcCts = null;
        _showWindowEvent?.Dispose();
        _showWindowEvent = null;

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _trayIconBitmap?.Dispose();
        _trayIconBitmap = null;
        _mainWindow?.ForceClose();

        if (_singleInstanceMutex != null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        Shutdown(0);
    }

    private void MarkCleanExit()
    {
        if (_exitingCleanly) return;
        _exitingCleanly = true;
        try
        {
            _state.CleanExit = true;
            _storage.SaveState(_state);
        }
        catch { }
    }

    private static Icon LoadEmbeddedIcon()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("SessionGuard.app.ico");
        return stream != null ? new Icon(stream) : SystemIcons.Application;
    }
}
