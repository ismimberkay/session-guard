using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SessionGuard.Models;
using SessionGuard.Services;
using Wpf.Ui.Controls;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SessionGuard.UI;

public partial class MainWindow : FluentWindow
{
    private static readonly Color[] BadgePalette =
    {
        Color.FromRgb(14, 123, 224),
        Color.FromRgb(47, 158, 68),
        Color.FromRgb(112, 72, 232),
        Color.FromRgb(232, 89, 12),
        Color.FromRgb(12, 166, 120),
        Color.FromRgb(214, 51, 108),
        Color.FromRgb(28, 126, 214),
        Color.FromRgb(92, 124, 250)
    };

    private readonly StorageService _storage;
    private readonly RestoreService _restoreService;
    private readonly AppSettings _settings;
    private readonly Action _onSnapshotNow;
    private readonly Action _onSettingsChanged;
    private readonly Action _onOpenFolder;
    private readonly Action _onExitRequested;

    private sealed class RowBinding
    {
        public CheckBox Check { get; }
        public WindowEntry Entry { get; }
        public Border Card { get; }
        public Border IconBadge { get; }
        public UIElement BadgeChild { get; }
        public StackPanel InfoStack { get; }
        public TextBlock TitleText { get; }
        public TextBlock PathText { get; }
        public Border CoordsPill { get; }
        public Border StatePill { get; }
        public TextBlock StatePillText { get; }
        public bool IsMatched { get; set; } = true;

        public RowBinding(
            CheckBox check,
            WindowEntry entry,
            Border card,
            Border iconBadge,
            UIElement badgeChild,
            StackPanel infoStack,
            TextBlock titleText,
            TextBlock pathText,
            Border coordsPill,
            Border statePill,
            TextBlock statePillText)
        {
            Check = check;
            Entry = entry;
            Card = card;
            IconBadge = iconBadge;
            BadgeChild = badgeChild;
            InfoStack = infoStack;
            TitleText = titleText;
            PathText = pathText;
            CoordsPill = coordsPill;
            StatePill = statePill;
            StatePillText = statePillText;
        }
    }

    private sealed class MonitorGroupBinding
    {
        public string MonitorLabel { get; }
        public Border HeaderBorder { get; }
        public TextBlock ChevronText { get; }
        public TextBlock CountText { get; }
        public StackPanel ItemsPanel { get; }
        public List<RowBinding> Rows { get; }

        public MonitorGroupBinding(
            string monitorLabel,
            Border headerBorder,
            TextBlock chevronText,
            TextBlock countText,
            StackPanel itemsPanel,
            List<RowBinding> rows)
        {
            MonitorLabel = monitorLabel;
            HeaderBorder = headerBorder;
            ChevronText = chevronText;
            CountText = countText;
            ItemsPanel = itemsPanel;
            Rows = rows;
        }
    }

    private readonly DispatcherTimer _noticeTimer;
    private readonly List<RowBinding> _rowBindings = new();
    private readonly List<MonitorGroupBinding> _groupBindings = new();
    private readonly HashSet<string> _collapsedMonitors = new(StringComparer.OrdinalIgnoreCase);

    private List<FileInfo> _snapshotFiles = new();
    private string? _selectedFileName;
    private bool _isLoadingUi;
    private bool _allowClose;
    private bool _isClosing;
    private bool _isRestoring;
    private bool _isCompactMode;
    private bool _isCheckingUpdates;
    private string? _latestReleaseUrl;

    private bool HasActiveFilter => !string.IsNullOrWhiteSpace(WindowSearchBox.Text);

    public MainWindow(
        StorageService storage,
        RestoreService restoreService,
        AppSettings settings,
        bool unexpectedShutdown,
        Action onSnapshotNow,
        Action onSettingsChanged,
        Action onOpenFolder,
        Action onExitRequested)
    {
        InitializeComponent();

        _storage = storage;
        _restoreService = restoreService;
        _settings = settings;
        _onSnapshotNow = onSnapshotNow;
        _onSettingsChanged = onSettingsChanged;
        _onOpenFolder = onOpenFolder;
        _onExitRequested = onExitRequested;

        ShutdownWarningBar.IsOpen = unexpectedShutdown;
        UpdateStatusText.Text = $"Mevcut sürüm: v{UpdateService.GetCurrentVersion()}";

        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _noticeTimer.Tick += (_, _) => DismissNotice();

        Closing += OnWindowClosing;
        Loaded += (_, _) =>
        {
            LoadSettingsIntoUi();
            ReloadSnapshots(selectNewest: true);
        };
    }

    public void ForceClose()
    {
        if (_isClosing) return;
        _allowClose = true;
        Close();
    }

    public void ShowAndFocus(int tabIndex = 0, bool? unexpectedShutdown = null)
    {
        if (unexpectedShutdown.HasValue)
            ShutdownWarningBar.IsOpen = unexpectedShutdown.Value;

        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;

        SwitchTab(tabIndex, animate: false);
        LoadSettingsIntoUi();
        ReloadSnapshots(selectNewest: false);
    }

    public void RefreshFromHost(string? noticeMessage = null, bool selectNewest = false, bool reloadSettings = false, bool isError = false)
    {
        Dispatcher.Invoke(() =>
        {
            if (reloadSettings)
                LoadSettingsIntoUi();

            bool preserveCurrentCards = _isRestoring || (!selectNewest && _rowBindings.Count > 0);
            ReloadSnapshots(selectNewest, preserveCurrentCards);

            if (!string.IsNullOrWhiteSpace(noticeMessage))
                ShowNotice(noticeMessage, isError ? InfoBarSeverity.Error : InfoBarSeverity.Success);
        });
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        if (_settings.CloseToExit)
        {
            _allowClose = true;
            _isClosing = true;
            Dispatcher.BeginInvoke(_onExitRequested);
            return;
        }

        e.Cancel = true;
        DismissNotice();
        Hide();
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        _noticeTimer.Stop();
        InlineNoticeBar.Severity = severity;
        InlineNoticeBar.Title = severity switch
        {
            InfoBarSeverity.Success => "Tamamlandı",
            InfoBarSeverity.Error => "Hata",
            _ => "Bilgi"
        };
        InlineNoticeBar.Message = message;
        InlineNoticeBar.IsOpen = true;
        _noticeTimer.Start();
    }

    private void DismissNotice()
    {
        _noticeTimer.Stop();
        InlineNoticeBar.IsOpen = false;
    }

    private void SwitchTab(int tabIndex, bool animate = true)
    {
        // Always dismiss active notification when switching tabs
        DismissNotice();

        NavSessionsBtn.Appearance = tabIndex == 0 ? ControlAppearance.Secondary : ControlAppearance.Transparent;
        NavSettingsBtn.Appearance = tabIndex == 1 ? ControlAppearance.Secondary : ControlAppearance.Transparent;
        NavJsonBtn.Appearance = tabIndex == 2 ? ControlAppearance.Secondary : ControlAppearance.Transparent;

        SessionsView.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        JsonView.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

        UIElement activeElement = tabIndex switch
        {
            1 => SettingsView,
            2 => JsonView,
            _ => SessionsView
        };

        if (animate)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };
            activeElement.BeginAnimation(OpacityProperty, fade);

            if (activeElement.RenderTransform is TranslateTransform tt)
            {
                var slide = new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
                tt.BeginAnimation(TranslateTransform.YProperty, slide);
            }
        }
        else
        {
            activeElement.Opacity = 1.0;
        }
    }

    private void NavSessionsBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void NavSettingsBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(1);
    private void NavJsonBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(2);

    private void SnapshotNow_Click(object sender, RoutedEventArgs e) => _onSnapshotNow();
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _onOpenFolder();

    private void ReloadSnapshots(bool selectNewest, bool preserveCurrentCards = false)
    {
        _isLoadingUi = true;
        try
        {
            _snapshotFiles = _storage.ListSnapshotFiles();
            SnapshotCombo.Items.Clear();

            foreach (var file in _snapshotFiles)
            {
                string label = file.Name.Replace("snapshot-", "").Replace(".json", "").Replace('_', ' ');
                double kb = Math.Max(0.1, Math.Round(file.Length / 1024.0, 1));
                SnapshotCombo.Items.Add(new ComboBoxItem { Content = $"{label}  ({kb:F1} KB)", Tag = file.Name });
            }

            if (_snapshotFiles.Count == 0)
            {
                _selectedFileName = null;
                SidebarLastSavedText.Text = "Son kayıt: yok";
                UpdateSnapshotNavButtons();
                if (!preserveCurrentCards) RenderSnapshotContent(null, null);
                return;
            }

            if (selectNewest || string.IsNullOrEmpty(_selectedFileName) || !_snapshotFiles.Any(f => f.Name == _selectedFileName))
                _selectedFileName = _snapshotFiles[0].Name;

            int selIndex = _snapshotFiles.FindIndex(f => f.Name == _selectedFileName);
            SnapshotCombo.SelectedIndex = Math.Max(0, selIndex);
            UpdateSnapshotNavButtons();

            var newestSnap = _storage.LoadSnapshot(_snapshotFiles[0].FullName);
            if (newestSnap != null)
                SidebarLastSavedText.Text = $"Son kayıt: {newestSnap.CapturedAt:HH:mm} ({newestSnap.Windows.Count} pencere)";

            if (!preserveCurrentCards)
            {
                var selectedFile = _snapshotFiles[Math.Max(0, selIndex)];
                var snapshot = _storage.LoadSnapshot(selectedFile.FullName);
                RenderSnapshotContent(selectedFile, snapshot);
            }
        }
        finally
        {
            _isLoadingUi = false;
        }
    }

    private void SnapshotCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        UpdateSnapshotNavButtons();
        if (SnapshotCombo.SelectedItem is ComboBoxItem item && item.Tag is string fileName)
        {
            _selectedFileName = fileName;
            var file = _snapshotFiles.FirstOrDefault(f => f.Name == fileName);
            if (file != null)
            {
                RenderSnapshotContent(file, _storage.LoadSnapshot(file.FullName));
                SessionsScrollViewer.ScrollToTop();
            }
        }
    }

    private void PrevSnapshot_Click(object sender, RoutedEventArgs e)
    {
        // _snapshotFiles is ordered newest (0) to oldest (Count - 1)
        if (_isRestoring || _snapshotFiles.Count <= 1) return;
        int nextIndex = SnapshotCombo.SelectedIndex + 1;
        if (nextIndex < _snapshotFiles.Count)
            SnapshotCombo.SelectedIndex = nextIndex;
    }

    private void NextSnapshot_Click(object sender, RoutedEventArgs e)
    {
        // _snapshotFiles is ordered newest (0) to oldest (Count - 1)
        if (_isRestoring || _snapshotFiles.Count <= 1) return;
        int nextIndex = SnapshotCombo.SelectedIndex - 1;
        if (nextIndex >= 0)
            SnapshotCombo.SelectedIndex = nextIndex;
    }

    private void UpdateSnapshotNavButtons()
    {
        int idx = SnapshotCombo.SelectedIndex;
        int count = _snapshotFiles.Count;
        bool canNavigate = !_isRestoring && count > 1 && idx >= 0;
        PrevSnapshotBtn.IsEnabled = canNavigate && idx < count - 1;
        NextSnapshotBtn.IsEnabled = canNavigate && idx > 0;
    }

    private void RenderSnapshotContent(FileInfo? file, SessionSnapshot? snapshot)
    {
        MonitorsPanel.Children.Clear();
        _rowBindings.Clear();
        _groupBindings.Clear();

        if (file == null || snapshot == null || snapshot.Windows.Count == 0)
        {
            SessionsSubheading.Text = "Henüz kayıtlı oturum bulunamadı. Sol alttan 'Şimdi Yedekle' ile anlık kayıt alabilirsin.";
            SelectedCountText.Text = "0 / 0 öğe seçili";
            RestoreSelectedBtn.IsEnabled = false;
            ToggleCollapseAllBtn.IsEnabled = false;
            NoMatchesText.Visibility = Visibility.Collapsed;
            JsonFileLabel.Text = "Seçili kayıt yok";
            JsonTextBox.Text = "{}";
            return;
        }

        double kb = Math.Max(0.1, file.Length / 1024.0);
        SessionsSubheading.Text = $"{snapshot.CapturedAt:dd.MM.yyyy HH:mm:ss} · {snapshot.MonitorCount} Monitör · {snapshot.Windows.Count} Pencere ({kb:F1} KB)";
        JsonFileLabel.Text = file.FullName;
        JsonFileLabel.ToolTip = file.FullName;
        try
        {
            JsonTextBox.Text = File.Exists(file.FullName) ? File.ReadAllText(file.FullName) : "{}";
        }
        catch
        {
            JsonTextBox.Text = "{}";
        }

        var headerDefaultBg = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        var headerHoverBg = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));

        foreach (var group in snapshot.Windows.GroupBy(w => w.MonitorLabel))
        {
            string monitorLabel = group.Key;
            var headerBorder = new Border
            {
                Background = headerDefaultBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5, 8, 5),
                Margin = new Thickness(0, 8, 0, 4),
                Cursor = Cursors.Hand
            };
            headerBorder.MouseEnter += (_, _) => headerBorder.Background = headerHoverBg;
            headerBorder.MouseLeave += (_, _) => headerBorder.Background = headerDefaultBg;

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chevronText = new TextBlock
            {
                Text = "▾",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Width = 16
            };
            Grid.SetColumn(chevronText, 0);

            var titleText = new TextBlock
            {
                Text = monitorLabel.ToUpperInvariant(),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(175, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(titleText, 1);

            var countText = new TextBlock
            {
                Text = $"{group.Count()} pencere",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(countText, 2);

            headerGrid.Children.Add(chevronText);
            headerGrid.Children.Add(titleText);
            headerGrid.Children.Add(countText);
            headerBorder.Child = headerGrid;

            var itemsPanel = new StackPanel();
            var groupRows = new List<RowBinding>();

            foreach (var entry in group)
            {
                var row = BuildWindowCard(entry);
                ApplyCardDensity(row, _isCompactMode);
                groupRows.Add(row);
                itemsPanel.Children.Add(row.Card);
            }

            var groupBinding = new MonitorGroupBinding(
                monitorLabel,
                headerBorder,
                chevronText,
                countText,
                itemsPanel,
                groupRows);
            _groupBindings.Add(groupBinding);

            headerBorder.MouseLeftButtonUp += (_, _) => ToggleMonitorGroup(monitorLabel);

            MonitorsPanel.Children.Add(headerBorder);
            MonitorsPanel.Children.Add(itemsPanel);
        }

        ApplyFilter();
    }

    private RowBinding BuildWindowCard(WindowEntry entry)
    {
        var defaultBg = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        var hoverBg = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));

        var card = new Border
        {
            Background = defaultBg,
            BorderBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand
        };

        card.MouseEnter += (_, _) => card.Background = hoverBg;
        card.MouseLeave += (_, _) => card.Background = defaultBg;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cb = new CheckBox
        {
            IsChecked = true,
            MinHeight = 0,
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        cb.Checked += (_, _) => { card.Opacity = 1.0; UpdateSelectionCount(); };
        cb.Unchecked += (_, _) => { card.Opacity = 0.52; UpdateSelectionCount(); };
        Grid.SetColumn(cb, 0);

        var badgeBg = entry.Type == "explorer"
            ? Color.FromRgb(199, 141, 0)
            : BadgePalette[(entry.ProcessName.GetHashCode() & 0x7FFFFFFF) % BadgePalette.Length];

        UIElement badgeChild = entry.Type == "explorer"
            ? new SymbolIcon
            {
                Symbol = SymbolRegular.Folder24,
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 17,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
            : new TextBlock
            {
                Text = GetGlyph(entry),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

        var iconBadge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(badgeBg),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeChild
        };
        Grid.SetColumn(iconBadge, 1);

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var titleText = new TextBlock
        {
            Text = entry.Title,
            ToolTip = entry.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var pathText = new TextBlock
        {
            Text = entry.TargetPath,
            ToolTip = entry.TargetPath,
            FontSize = 11.5,
            FontFamily = new FontFamily("Cascadia Code, Consolas"),
            Foreground = new SolidColorBrush(Color.FromArgb(135, 255, 255, 255)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        infoStack.Children.Add(titleText);
        infoStack.Children.Add(pathText);
        Grid.SetColumn(infoStack, 2);

        var metaPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var coordsPill = CreatePill(
            $"{entry.Placement.X},{entry.Placement.Y} · {entry.Placement.Width}×{entry.Placement.Height}",
            Color.FromArgb(18, 255, 255, 255),
            Color.FromArgb(190, 255, 255, 255));
        metaPanel.Children.Add(coordsPill);

        string stateLabel = entry.Type == "explorer" ? "Explorer" : entry.Placement.WindowState;
        Color pillBg = entry.Type == "explorer"
            ? Color.FromArgb(35, 255, 196, 61)
            : (entry.Placement.WindowState == "Maximized" ? Color.FromArgb(35, 76, 194, 255) : Color.FromArgb(18, 255, 255, 255));
        Color pillFg = entry.Type == "explorer"
            ? Color.FromRgb(255, 211, 92)
            : (entry.Placement.WindowState == "Maximized" ? Color.FromRgb(96, 205, 255) : Color.FromArgb(190, 255, 255, 255));
        var statePill = CreatePill(stateLabel, pillBg, pillFg);
        var statePillText = (TextBlock)statePill.Child;
        metaPanel.Children.Add(statePill);
        Grid.SetColumn(metaPanel, 3);

        grid.Children.Add(cb);
        grid.Children.Add(iconBadge);
        grid.Children.Add(infoStack);
        grid.Children.Add(metaPanel);
        card.Child = grid;

        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject dep && IsInsideCheckBox(dep)) return;
            cb.IsChecked = !(cb.IsChecked ?? false);
        };

        var binding = new RowBinding(
            cb,
            entry,
            card,
            iconBadge,
            badgeChild,
            infoStack,
            titleText,
            pathText,
            coordsPill,
            statePill,
            statePillText);
        _rowBindings.Add(binding);

        return binding;
    }

    private static void ApplyCardDensity(RowBinding row, bool compact)
    {
        if (compact)
        {
            row.Card.Padding = new Thickness(10, 4, 10, 4);
            row.Card.Margin = new Thickness(0, 0, 0, 3);
            row.Card.CornerRadius = new CornerRadius(6);

            row.Check.Margin = new Thickness(0, 0, 8, 0);

            row.IconBadge.Width = 22;
            row.IconBadge.Height = 22;
            row.IconBadge.CornerRadius = new CornerRadius(5);
            row.IconBadge.Margin = new Thickness(0, 0, 8, 0);
            if (row.BadgeChild is SymbolIcon si) si.FontSize = 12;
            else if (row.BadgeChild is TextBlock tb) tb.FontSize = 9.5;

            row.InfoStack.Margin = new Thickness(0, 0, 8, 0);
            row.TitleText.FontSize = 12.5;
            row.TitleText.ToolTip = string.IsNullOrWhiteSpace(row.Entry.TargetPath)
                ? $"{row.Entry.Title}\n{row.Entry.ProcessName}"
                : $"{row.Entry.Title}\n{row.Entry.ProcessName} · {row.Entry.TargetPath}";
            row.PathText.Visibility = Visibility.Collapsed;
            row.CoordsPill.Visibility = Visibility.Collapsed;

            row.StatePill.Padding = new Thickness(6, 2, 6, 2);
            row.StatePillText.FontSize = 10.5;
        }
        else
        {
            row.Card.Padding = new Thickness(12, 10, 12, 10);
            row.Card.Margin = new Thickness(0, 0, 0, 6);
            row.Card.CornerRadius = new CornerRadius(8);

            row.Check.Margin = new Thickness(0, 0, 10, 0);

            row.IconBadge.Width = 34;
            row.IconBadge.Height = 34;
            row.IconBadge.CornerRadius = new CornerRadius(7);
            row.IconBadge.Margin = new Thickness(0, 0, 12, 0);
            if (row.BadgeChild is SymbolIcon si) si.FontSize = 17;
            else if (row.BadgeChild is TextBlock tb) tb.FontSize = 12;

            row.InfoStack.Margin = new Thickness(0, 0, 12, 0);
            row.TitleText.FontSize = 13.5;
            row.TitleText.ToolTip = row.Entry.Title;
            row.PathText.Visibility = Visibility.Visible;
            row.CoordsPill.Visibility = Visibility.Visible;

            row.StatePill.Padding = new Thickness(7, 3, 7, 3);
            row.StatePillText.FontSize = 11;
        }
    }

    private void WindowSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void ToggleMonitorGroup(string monitorLabel)
    {
        if (HasActiveFilter) return;

        if (!_collapsedMonitors.Add(monitorLabel))
            _collapsedMonitors.Remove(monitorLabel);

        ApplyFilter();
    }

    private void ToggleCollapseAll_Click(object sender, RoutedEventArgs e)
    {
        var visibleGroups = _groupBindings.Where(g => g.HeaderBorder.Visibility == Visibility.Visible).ToList();
        if (visibleGroups.Count == 0) return;

        bool allCollapsed = visibleGroups.All(g => _collapsedMonitors.Contains(g.MonitorLabel));
        foreach (var group in visibleGroups)
        {
            if (allCollapsed)
                _collapsedMonitors.Remove(group.MonitorLabel);
            else
                _collapsedMonitors.Add(group.MonitorLabel);
        }

        ApplyFilter();
    }

    private void CompactModeBtn_Click(object sender, RoutedEventArgs e)
    {
        _isCompactMode = !_isCompactMode;
        CompactModeBtn.Appearance = _isCompactMode ? ControlAppearance.Primary : ControlAppearance.Secondary;

        foreach (var row in _rowBindings)
            ApplyCardDensity(row, _isCompactMode);
    }

    private void SessionsScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableHeight <= 0) return;

        double step = 120.0 * (e.Delta / 120.0);
        double targetOffset = Math.Clamp(sv.VerticalOffset - step, 0, sv.ScrollableHeight);
        sv.ScrollToVerticalOffset(targetOffset);
        e.Handled = true;
    }

    private void ApplyFilter()
    {
        string query = (WindowSearchBox.Text ?? "").Trim();
        bool filtering = query.Length > 0;
        int totalMatched = 0;

        foreach (var group in _groupBindings)
        {
            int matchedInGroup = 0;
            foreach (var row in group.Rows)
            {
                bool matches = !filtering || MatchesFilter(row.Entry, query);
                row.IsMatched = matches;
                row.Card.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
                if (matches) matchedInGroup++;
            }

            totalMatched += matchedInGroup;

            bool showGroup = !filtering || matchedInGroup > 0;
            group.HeaderBorder.Visibility = showGroup ? Visibility.Visible : Visibility.Collapsed;
            group.HeaderBorder.Cursor = filtering ? Cursors.Arrow : Cursors.Hand;

            // Temporarily auto-expand groups with matches while searching without overwriting user collapse state
            bool isCollapsed = !filtering && _collapsedMonitors.Contains(group.MonitorLabel);
            group.ItemsPanel.Visibility = showGroup && !isCollapsed ? Visibility.Visible : Visibility.Collapsed;
            group.ChevronText.Text = isCollapsed ? "▸" : "▾";
            group.CountText.Text = filtering
                ? $"{matchedInGroup} / {group.Rows.Count} pencere"
                : $"{group.Rows.Count} pencere";
        }

        NoMatchesText.Visibility = _groupBindings.Count > 0 && filtering && totalMatched == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateCollapseAllButton();
        UpdateSelectionCount();
    }

    private static bool MatchesFilter(WindowEntry entry, string query)
    {
        return (entry.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || (entry.ProcessName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || (entry.TargetPath?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || (entry.MonitorLabel?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void UpdateCollapseAllButton()
    {
        var visibleGroups = _groupBindings.Where(g => g.HeaderBorder.Visibility == Visibility.Visible).ToList();
        ToggleCollapseAllBtn.IsEnabled = visibleGroups.Count > 0 && !HasActiveFilter;
        bool allCollapsed = !HasActiveFilter && visibleGroups.Count > 0 && visibleGroups.All(g => _collapsedMonitors.Contains(g.MonitorLabel));
        ToggleCollapseAllBtn.Content = allCollapsed ? "Tümünü Genişlet" : "Tümünü Daralt";
    }

    private static bool IsInsideCheckBox(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is CheckBox) return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private static Border CreatePill(string text, Color bg, Color fg)
    {
        return new Border
        {
            Background = new SolidColorBrush(bg),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(6, 0, 0, 0),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontFamily = new FontFamily("Cascadia Code, Consolas"),
                Foreground = new SolidColorBrush(fg)
            }
        };
    }

    private static string GetGlyph(WindowEntry entry)
    {
        if (entry.Type == "explorer") return "📁";
        string clean = new string(entry.ProcessName.Where(char.IsLetterOrDigit).ToArray());
        return clean.Length >= 2 ? clean[..2].ToUpperInvariant() : (clean.Length == 1 ? clean.ToUpperInvariant() : "AP");
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        bool filtering = HasActiveFilter;
        foreach (var row in _rowBindings)
        {
            if (!filtering || row.IsMatched)
                row.Check.IsChecked = true;
        }
        UpdateSelectionCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        bool filtering = HasActiveFilter;
        foreach (var row in _rowBindings)
        {
            if (!filtering || row.IsMatched)
                row.Check.IsChecked = false;
        }
        UpdateSelectionCount();
    }

    private void UpdateSelectionCount()
    {
        int selected = _rowBindings.Count(x => x.Check.IsChecked == true);
        if (HasActiveFilter)
        {
            int visible = _rowBindings.Count(x => x.IsMatched);
            SelectedCountText.Text = $"{selected} / {_rowBindings.Count} öğe seçili (filtre: {visible})";
        }
        else
        {
            SelectedCountText.Text = $"{selected} / {_rowBindings.Count} öğe seçili";
        }
        RestoreSelectedBtn.IsEnabled = selected > 0;
    }

    private async void RestoreSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isRestoring) return;
        var selected = _rowBindings.Where(x => x.Check.IsChecked == true).Select(x => x.Entry).ToList();
        if (selected.Count == 0) return;

        _isRestoring = true;
        RestoreSelectedBtn.IsEnabled = false;
        SnapshotCombo.IsEnabled = false;
        UpdateSnapshotNavButtons();
        RestoreStatusText.Text = $"{selected.Count} pencere geri yükleniyor...";

        try
        {
            var progress = new Progress<string>(msg => RestoreStatusText.Text = msg);
            var (succeeded, failed) = await _restoreService.RestoreAsync(selected, progress);

            string doneMsg = failed == 0
                ? $"{succeeded} pencere eski konumuna geri yüklendi."
                : $"{succeeded} pencere geri yüklendi, {failed} başarısız.";

            RestoreStatusText.Text = doneMsg;
            ShowNotice(doneMsg, failed == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
        }
        catch (Exception ex)
        {
            RestoreStatusText.Text = $"Geri yükleme hatası: {ex.Message}";
            ShowNotice($"Geri yükleme sırasında hata oluştu: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _isRestoring = false;
            SnapshotCombo.IsEnabled = true;
            UpdateSnapshotNavButtons();
            UpdateSelectionCount();
        }
    }

    private void LoadSettingsIntoUi()
    {
        _isLoadingUi = true;
        try
        {
            IntervalNumberBox.Value = _settings.IntervalMinutes;
            MaxSnapshotsNumberBox.Value = _settings.MaxSnapshots;
            StartupToggle.IsChecked = _settings.StartWithWindows;
            CloseToExitToggle.IsChecked = _settings.CloseToExit;
            RenderBlacklistChips();
        }
        finally
        {
            _isLoadingUi = false;
        }
    }

    private void RenderBlacklistChips()
    {
        BlacklistWrapPanel.Children.Clear();
        foreach (var proc in _settings.Blacklist.ToList())
        {
            var chip = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(10, 4, 6, 4),
                Margin = new Thickness(0, 0, 6, 6)
            };

            var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = proc,
                ToolTip = proc,
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontFamily = new FontFamily("Cascadia Code, Consolas"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            var removeBtn = new Wpf.Ui.Controls.Button
            {
                Content = "×",
                Appearance = ControlAppearance.Transparent,
                Padding = new Thickness(4, 0, 4, 1),
                FontSize = 13,
                Height = 20,
                ToolTip = "Kaldır"
            };
            removeBtn.Click += (_, _) =>
            {
                _settings.Blacklist.Remove(proc);
                SaveSettings();
                RenderBlacklistChips();
            };

            stack.Children.Add(removeBtn);
            chip.Child = stack;
            BlacklistWrapPanel.Children.Add(chip);
        }
    }

    private void SettingNumeric_ValueChanged(object sender, RoutedEventArgs args)
    {
        if (_isLoadingUi) return;

        bool changed = false;
        if (IntervalNumberBox.Value is double iv && !double.IsNaN(iv))
        {
            int clamped = Math.Clamp((int)Math.Round(iv), 1, 120);
            if (_settings.IntervalMinutes != clamped)
            {
                _settings.IntervalMinutes = clamped;
                changed = true;
            }
        }

        if (MaxSnapshotsNumberBox.Value is double mv && !double.IsNaN(mv))
        {
            int clamped = Math.Clamp((int)Math.Round(mv), 1, 100);
            if (_settings.MaxSnapshots != clamped)
            {
                _settings.MaxSnapshots = clamped;
                changed = true;
            }
        }

        if (changed) SaveSettings();
    }

    private void SettingToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        _settings.StartWithWindows = StartupToggle.IsChecked == true;
        _settings.CloseToExit = CloseToExitToggle.IsChecked == true;
        SaveSettings();
    }

    private void AddBlacklist_Click(object sender, RoutedEventArgs e) => AddBlacklistEntry();

    private void BlacklistInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddBlacklistEntry();
    }

    private void AddBlacklistEntry()
    {
        string val = (BlacklistInput.Text ?? "").Trim();
        if (val.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            val = val[..^4];
        if (string.IsNullOrWhiteSpace(val)) return;

        if (!_settings.Blacklist.Any(x => string.Equals(x, val, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.Blacklist.Add(val);
            BlacklistInput.Text = "";
            SaveSettings();
            RenderBlacklistChips();
            ShowNotice($"\"{val}\" kara listeye eklendi.", InfoBarSeverity.Success);
        }
    }

    private void SaveSettings()
    {
        _storage.SaveSettings(_settings);
        _onSettingsChanged();
    }

    private void CopyJson_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(JsonTextBox.Text ?? "{}");
            ShowNotice("JSON panoya kopyalandı.", InfoBarSeverity.Success);
        }
        catch { }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isCheckingUpdates) return;

        _isCheckingUpdates = true;
        _latestReleaseUrl = null;
        OpenReleaseBtn.Visibility = Visibility.Collapsed;
        CheckUpdatesBtn.IsEnabled = false;
        CheckUpdatesBtn.Content = "Kontrol ediliyor...";
        UpdateStatusText.Text = $"Mevcut sürüm: v{UpdateService.GetCurrentVersion()} · Kontrol ediliyor...";

        try
        {
            var result = await UpdateService.CheckForUpdatesAsync();
            UpdateStatusText.Text = $"Mevcut sürüm: v{result.CurrentVersion} · {result.Message}";

            string? safeUrl = UpdateService.SanitizeReleaseUrl(result.ReleaseUrl);
            if (result.Status == UpdateService.StatusUpdateAvailable && safeUrl != null)
            {
                _latestReleaseUrl = safeUrl;
                OpenReleaseBtn.Visibility = Visibility.Visible;
            }

            var severity = result.Status switch
            {
                UpdateService.StatusUpToDate => InfoBarSeverity.Success,
                UpdateService.StatusUpdateAvailable => InfoBarSeverity.Informational,
                UpdateService.StatusNoRelease => InfoBarSeverity.Informational,
                _ => InfoBarSeverity.Error
            };
            ShowNotice(result.Message, severity);
        }
        catch (Exception ex)
        {
            string msg = $"Güncelleme kontrolü başarısız: {ex.Message}";
            UpdateStatusText.Text = $"Mevcut sürüm: v{UpdateService.GetCurrentVersion()} · {msg}";
            ShowNotice(msg, InfoBarSeverity.Error);
        }
        finally
        {
            _isCheckingUpdates = false;
            CheckUpdatesBtn.IsEnabled = true;
            CheckUpdatesBtn.Content = "Güncelleme Kontrol Et";
        }
    }

    private void OpenRelease_Click(object sender, RoutedEventArgs e)
    {
        if (!UpdateService.OpenReleaseUrl(_latestReleaseUrl))
            ShowNotice("Sürüm bağlantısı açılamadı.", InfoBarSeverity.Error);
    }
}
