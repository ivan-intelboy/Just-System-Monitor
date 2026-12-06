using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using JustSystemMonitor.Controls;
using JustSystemMonitor.Models;
using JustSystemMonitor.Services;

namespace JustSystemMonitor.Views;

public partial class MainWindow : Window
{
    private sealed class CardUiBinding
    {
        public SensorItem? PrimarySensor { get; init; }
        public SensorItem? GraphSensor { get; init; }
        public TextBlock PrimaryValue { get; init; } = null!;
        public TextBlock PrimaryUnit { get; init; } = null!;
        public SparklineChartControl MainChart { get; init; } = null!;
        public List<RowUiBinding> ExpandedRows { get; } = new();
    }

    private sealed class RowUiBinding
    {
        public SensorItem Sensor { get; init; } = null!;
        public CircularGaugeControl Gauge { get; init; } = null!;
        public TextBlock ValueText { get; init; } = null!;
        public SparklineChartControl Chart { get; init; } = null!;
    }

    private static readonly string[] QuickSwatches =
    {
        "#F27A1A", "#FF9B42", "#F48FB1", "#64B5F6", "#81C784", "#B39DDB", "#FFD54F", "#FFFFFF", "#FF4D4D"
    };

    private readonly App _app;
    private readonly AdvancedMetricsView _advancedView;
    private readonly DispatcherTimer _uiRefreshTimer;
    private readonly Dictionary<ComponentCategory, bool> _expandedCards = new();
    private readonly List<CardUiBinding> _cardBindings = new();
    private readonly Stopwatch _animWatch = Stopwatch.StartNew();

    private long _lastAnimTickMs;
    private bool _is60FpsHooked;
    private bool _syncingOverlayPanel;
    private bool _syncingMetricProps;
    private bool _syncingTopBar;
    private SensorItem? _selectedOverlaySensor;
    private SessionLogWindow? _sessionLogWin;
    private SettingsWindow? _settingsWin;

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();

        // Keep maximized frameless window inside screen work area
        MaxHeight = SystemParameters.MaximizedPrimaryScreenHeight;
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            WindowOuterBorder.Padding = max ? new Thickness(6) : new Thickness(0);
            MaxRestoreBtn.Content = max ? "❐" : "□";
            UpdateAnimationMode();
        };
        Activated += (_, _) => UpdateAnimationMode();
        Deactivated += (_, _) => UpdateAnimationMode();
        IsVisibleChanged += (_, _) => UpdateAnimationMode();

        _advancedView = new AdvancedMetricsView(app);
        AdvancedHost.Content = _advancedView;

        OverlayPosCombo.ItemsSource = Enum.GetValues<OverlayPositionPreset>();
        MetricRenderTypeCombo.ItemsSource = Enum.GetValues<OverlayRenderType>();
        BuildColorSwatches();

        _app.Loc.LanguageChanged += () => Dispatcher.Invoke(ReloadFromActiveProfile);
        _app.Logger.RecordingStateChanged += () => Dispatcher.Invoke(SyncLoggerUi);

        FirstRunCallout.Visibility = _app.Config.Settings.FirstDashboardTipDismissed
            ? Visibility.Collapsed
            : Visibility.Visible;

        _uiRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
        _uiRefreshTimer.Tick += (_, _) => OnUiTick();

        ReloadFromActiveProfile();
        _uiRefreshTimer.Start();
    }

    public void ReloadFromActiveProfile()
    {
        var profile = _app.Config.ActiveProfile;
        if (profile.DashboardBlocks.Count == 0)
        {
            profile.DashboardBlocks = ConfigService.BuildDefaultDashboardBlocks();
        }
        if (profile.DashboardGraphIntervalSec <= 0.1)
        {
            profile.DashboardGraphIntervalSec = 0.5;
        }

        _uiRefreshTimer.Interval = TimeSpan.FromSeconds(profile.DashboardGraphIntervalSec);

        RefreshLocalizedStaticLabels();
        SyncTopBarControls();
        SyncLoggerUi();
        SyncOverlayControlsFromProfile();
        RebuildOverlayChecklist(OvSensorSearchBox.Text);
        RebuildDashboardCards();
        OnUiTick();
        UpdateAnimationMode();

        OverlaySidebarBorder.Visibility = profile.OverlaySidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ToggleOverlaySidebarBtn.Content = profile.OverlaySidebarCollapsed ? "◀ Оверлей" : "Оверлей ▸";
    }

    private void SyncTopBarControls()
    {
        _syncingTopBar = true;
        double sec = _app.Config.ActiveProfile.DashboardGraphIntervalSec;
        foreach (ComboBoxItem item in DashboardIntervalCombo.Items)
        {
            if (double.TryParse((string)item.Tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                Math.Abs(v - sec) < 0.05)
            {
                DashboardIntervalCombo.SelectedItem = item;
                break;
            }
        }
        if (DashboardIntervalCombo.SelectedIndex < 0) DashboardIntervalCombo.SelectedIndex = 1;
        _syncingTopBar = false;
    }

    private void RefreshLocalizedStaticLabels()
    {
        var l = _app.Loc;
        var profile = _app.Config.ActiveProfile;
        bool ru = _app.Loc.Language == AppLanguage.Russian;

        Title = l["AppTitle"];
        ChromeTitleText.Text = l["AppTitle"];
        ConfigMenuBtn.Content = $"{l["ConfigButton"]} ▾";
        JournalPreviewBtn.Content = $"{l["JournalPreview"]} ▾";
        TabDashboardBtn.Content = l["DashboardTab"];
        TabAdvancedBtn.Content = l["AdvancedTab"];
        SettingsBtn.Content = $"⚙ {l["SettingsBtn"]}";
        ToggleGraphsBtn.Content = profile.ShowDashboardGraphs ? l["GraphsOn"] : l["GraphsOff"];
        ToggleGraphsBtn.Foreground = profile.ShowDashboardGraphs
            ? (Brush)FindResource("AccentSecondaryBrush")
            : (Brush)FindResource("TextSecondaryBrush");
        DashboardIntervalCombo.IsEnabled = profile.ShowDashboardGraphs;
        ActiveProfileSubtitle.Text = (ru ? "Конфиг: " : "Profile: ") + profile.Name;
        FirstRunTipText.Text = l["FirstRunConfigTip"];
        FirstRunDismissBtn.Content = l["GotIt"];

        OverlaySidebarTitle.Text = l["OverlaySettingsTitle"];
        OverlayEnabledCheck.Content = l["ShowOverlay"];
        DragHudCheck.Content = l["DragOverlayHud"];
        LblOvMode.Text = l["OverlayMode"] + ":";
        LblOvPos.Text = l["PositionPreset"] + ":";
        LblOvPoll.Text = l["PollIntervalMs"] + ":";
        LblOvGraphRate.Text = l["GraphIntervalMs"] + ":";
        LblOvZoom.Text = l["ZoomScale"] + ":";
        LblOvOpacity.Text = l["BgOpacity"] + ":";
        OvFillBgCheck.Content = l["FillBackground"];
        OvShadowCheck.Content = l["TextShadow"];
        OvShowGraphsCheck.Content = l["OvShowGraphs"];
        OvShowLabelsCheck.Content = l["OvShowLabels"];
        OvStackVerticalCheck.Content = l["OvStackVertical"];
        LblOvMetricsList.Text = l["ActiveOverlayMetrics"];
        RestoreHiddenBlocksBtn.Content = "+ " + l["RestoreCollapsed"];
        DashboardSearchHint.Text = ru ? "Поиск датчика..." : "Search sensor...";
        OvSearchHint.Text = ru ? "Фильтр показателей..." : "Filter metrics...";
        _advancedView.RefreshLocalizedHeaders();
    }

    private void SyncLoggerUi()
    {
        bool rec = _app.Logger.IsRecording;
        if (rec && _app.Logger.RecordingStartedUtc.HasValue)
        {
            var elapsed = DateTime.UtcNow - _app.Logger.RecordingStartedUtc.Value;
            JournalRecordBtn.Content = $"■ {_app.Loc["JournalStop"]} ({elapsed:mm\\:ss})";
            JournalRecordBtn.Foreground = (Brush)FindResource("DangerBrush");
        }
        else
        {
            JournalRecordBtn.Content = $"● {_app.Loc["JournalStart"]}";
            JournalRecordBtn.Foreground = (Brush)FindResource("TextPrimaryBrush");
        }
    }

    public void SyncOverlayControlsFromProfile()
    {
        _syncingOverlayPanel = true;
        var ov = _app.Config.ActiveProfile.Overlay;
        OverlayEnabledCheck.IsChecked = ov.Enabled;
        QuickOverlayBtn.Content = $"{_app.Loc["OverlayQuickToggle"]}: {(ov.Enabled ? "ON" : "OFF")}";
        QuickOverlayBtn.Foreground = ov.Enabled
            ? (Brush)FindResource("AccentSecondaryBrush")
            : (Brush)FindResource("TextPrimaryBrush");

        OverlayModeCombo.SelectedIndex = ov.LayoutMode == OverlayLayoutMode.MsiVertical ? 0 : 1;
        OverlayPosCombo.SelectedItem = ov.PositionPreset;
        SelectRateCombo(OvPollRateCombo, ov.SensorPollIntervalMs);
        SelectRateCombo(OvGraphRateCombo, ov.GraphUpdateIntervalMs);
        OvZoomSlider.Value = ov.ZoomScale;
        OvOpacitySlider.Value = ov.BackgroundOpacity;
        OvFillBgCheck.IsChecked = ov.FillBackground;
        OvShadowCheck.IsChecked = ov.TextShadow;
        OvShowGraphsCheck.IsChecked = ov.ShowGraphs;
        OvShowLabelsCheck.IsChecked = ov.ShowMetricLabels;
        OvStackVerticalCheck.IsChecked = ov.StackGroupMetricsVertically;
        DragHudCheck.IsChecked = _app.OverlayWin?.DragMode == true;
        _syncingOverlayPanel = false;
    }

    private static void SelectRateCombo(ComboBox combo, int ms)
    {
        int bestIdx = 1;
        int bestDiff = int.MaxValue;
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem ci && int.TryParse((string)ci.Tag, out int v))
            {
                int diff = Math.Abs(v - ms);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestIdx = i;
                }
            }
        }
        combo.SelectedIndex = bestIdx;
    }

    private void OnUiTick()
    {
        if (_app.Monitor.Sensors.TryGetValue("APP_CPU_PCT", out var cpuS) &&
            _app.Monitor.Sensors.TryGetValue("APP_RAM_MB", out var ramS))
        {
            SelfStatsText.Text = $"App: {cpuS.CurrentValue:0.#}% CPU • {ramS.CurrentValue:0} MB";
        }

        if (_app.Logger.IsRecording) SyncLoggerUi();

        if (AdvancedHost.Visibility == Visibility.Visible)
        {
            _advancedView.RefreshTelemetry();
            return;
        }

        Color accent = ThemeService.ParseColor(_app.Theme.CurrentTheme.AccentColor, "#F27A1A");
        var profile = _app.Config.ActiveProfile;
        double smoothWinSec = GetSmoothWindowSeconds(profile.DashboardGraphIntervalSec);

        foreach (var card in _cardBindings)
        {
            if (card.PrimarySensor is not null)
            {
                card.PrimaryValue.Text = card.PrimarySensor.FormattedValue;
                card.PrimaryUnit.Text = card.PrimarySensor.Unit;
            }
            if (profile.ShowDashboardGraphs && card.GraphSensor is not null)
            {
                card.MainChart.UpdateFromRingBuffer(card.GraphSensor.History, card.GraphSensor.Unit, accent, smoothWindowSeconds: smoothWinSec);
            }
            foreach (var row in card.ExpandedRows)
            {
                row.Gauge.Progress = row.Sensor.NormalizedProgress;
                row.ValueText.Text = $"{row.Sensor.FormattedValue} {row.Sensor.Unit}".Trim();
                if (profile.ShowDashboardGraphs)
                {
                    row.Chart.UpdateFromRingBuffer(row.Sensor.History, row.Sensor.Unit, accent, smoothWindowSeconds: smoothWinSec);
                }
            }
        }
    }

    private static double GetSmoothWindowSeconds(double pollIntervalSec) =>
        Math.Max(12.0, pollIntervalSec * 45.0);

    private void UpdateAnimationMode()
    {
        bool shouldAnimate60Fps =
            IsVisible &&
            WindowState != WindowState.Minimized &&
            IsActive &&
            DashboardViewPanel.Visibility == Visibility.Visible &&
            _app.Config.ActiveProfile.ShowDashboardGraphs;

        if (shouldAnimate60Fps && !_is60FpsHooked)
        {
            CompositionTarget.Rendering += OnCompositionRendering;
            _is60FpsHooked = true;
        }
        else if (!shouldAnimate60Fps && _is60FpsHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _is60FpsHooked = false;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        long nowMs = _animWatch.ElapsedMilliseconds;
        if (nowMs - _lastAnimTickMs < 16) return; // Cap smoothly at ~60 FPS
        _lastAnimTickMs = nowMs;

        if (!_app.Config.ActiveProfile.ShowDashboardGraphs || DashboardViewPanel.Visibility != Visibility.Visible) return;

        double smoothWinSec = GetSmoothWindowSeconds(_app.Config.ActiveProfile.DashboardGraphIntervalSec);
        foreach (var card in _cardBindings)
        {
            if (card.GraphSensor is not null)
            {
                card.MainChart.RenderAnimationFrame(card.GraphSensor.History, smoothWinSec);
            }
            foreach (var row in card.ExpandedRows)
            {
                row.Chart.RenderAnimationFrame(row.Sensor.History, smoothWinSec);
            }
        }
    }

    private void RebuildDashboardCards()
    {
        LeftCardsColumn.Children.Clear();
        RightCardsColumn.Children.Clear();
        _cardBindings.Clear();

        var profile = _app.Config.ActiveProfile;
        var allSensors = _app.Monitor.GetSensorsSnapshot();
        var favSet = new HashSet<string>(profile.FavoriteSensorIds, StringComparer.OrdinalIgnoreCase);
        bool favOnly = FavoritesOnlyCheck.IsChecked == true;
        string search = DashboardSearchBox.Text.Trim();

        var blocks = profile.DashboardBlocks.OrderBy(b => b.Order).ToList();
        RestoreHiddenBlocksBtn.Visibility = blocks.Any(b => !b.Visible || b.Collapsed)
            ? Visibility.Visible
            : Visibility.Collapsed;

        int colIdx = 0;
        foreach (var block in blocks)
        {
            if (!block.Visible) continue;
            if (!Enum.TryParse<ComponentCategory>(block.BlockId, out var cat)) continue;

            var catSensors = allSensors.Where(s => s.Category == cat && s.IsAvailable).ToList();
            if (!profile.ShowAllAvailableMetrics && favSet.Count > 0)
            {
                var filtered = catSensors.Where(s => favSet.Contains(s.Id)).ToList();
                if (filtered.Count > 0) catSensors = filtered;
            }
            if (favOnly && favSet.Count > 0)
            {
                catSensors = catSensors.Where(s => favSet.Contains(s.Id)).ToList();
            }
            if (!string.IsNullOrEmpty(search))
            {
                catSensors = catSensors.Where(s => s.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (catSensors.Count == 0 && !string.IsNullOrEmpty(search)) continue;

            var cardEl = BuildComponentCard(cat, block, catSensors);
            if (colIdx % 2 == 0) LeftCardsColumn.Children.Add(cardEl);
            else RightCardsColumn.Children.Add(cardEl);
            colIdx++;
        }
    }

    private FrameworkElement BuildComponentCard(ComponentCategory cat, LayoutBlockConfig block, List<SensorItem> sensors)
    {
        var hiddenSet = new HashSet<string>(block.HiddenMetricIds, StringComparer.OrdinalIgnoreCase);
        bool isExpanded = _expandedCards.TryGetValue(cat, out bool exp) && exp;

        var primary = sensors.FirstOrDefault(s => s.Id == block.PrimarySensorId)
                      ?? PickDefaultPrimary(cat, sensors);
        var graphSensor = sensors.FirstOrDefault(s => s.Id == block.GraphSensorId)
                          ?? PickDefaultGraph(cat, sensors)
                          ?? primary;

        var outer = new Border
        {
            Background = (Brush)FindResource("CardBgBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 12)
        };

        var rootStack = new StackPanel();
        outer.Child = rootStack;

        // Sleek dark-slate header with 4px orange accent bar (much cleaner & higher contrast)
        var headerBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(35, 38, 44)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 69, 78)),
            BorderThickness = block.Collapsed ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            CornerRadius = block.Collapsed ? new CornerRadius(9) : new CornerRadius(9, 9, 0, 0),
            Padding = new Thickness(10, 7, 10, 7)
        };
        var headerDock = new DockPanel();
        headerBorder.Child = headerDock;

        var collapseBtn = new Button
        {
            Style = (Style)FindResource("MiniCollapseButtonStyle"),
            Content = block.Collapsed ? "+" : "-",
            ToolTip = _app.Loc.Language == AppLanguage.Russian ? "Свернуть / развернуть колонку" : "Collapse / Expand card"
        };
        collapseBtn.Click += (_, _) =>
        {
            block.Collapsed = !block.Collapsed;
            _app.Config.SaveActiveProfile();
            RebuildDashboardCards();
        };
        DockPanel.SetDock(collapseBtn, Dock.Right);
        headerDock.Children.Add(collapseBtn);

        string subtitle = GetHardwareSubtitle(cat);
        var titlePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titlePanel.Children.Add(new Border
        {
            Width = 4,
            Height = 15,
            CornerRadius = new CornerRadius(2),
            Background = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        titlePanel.Children.Add(new TextBlock
        {
            Text = _app.Loc.GetCategoryName(cat),
            FontWeight = FontWeights.Bold,
            FontSize = 13.5,
            Foreground = (Brush)FindResource("AccentSecondaryBrush")
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            titlePanel.Children.Add(new TextBlock
            {
                Text = $"  •  {subtitle}",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        headerDock.Children.Add(titlePanel);
        rootStack.Children.Add(headerBorder);

        if (block.Collapsed) return outer;

        bool showGraphs = _app.Config.ActiveProfile.ShowDashboardGraphs;
        var bodyGrid = new Grid { Margin = new Thickness(12, 10, 12, 10) };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = showGraphs ? new GridLength(140) : new GridLength(1, GridUnitType.Star) });
        if (showGraphs)
        {
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var leftCol = new StackPanel();
        var priLabel = new TextBlock
        {
            Text = primary?.DisplayName ?? "—",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        leftCol.Children.Add(priLabel);

        var valBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 32, 36)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 69, 78)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 4, 0, 7)
        };
        var valDock = new DockPanel();
        var priUnit = new TextBlock
        {
            Text = primary?.Unit ?? "",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(4, 0, 0, 3)
        };
        DockPanel.SetDock(priUnit, Dock.Right);
        var priVal = new TextBlock
        {
            Text = primary?.FormattedValue ?? "--",
            FontSize = 25,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush")
        };
        valDock.Children.Add(priUnit);
        valDock.Children.Add(priVal);
        valBox.Child = valDock;
        leftCol.Children.Add(valBox);

        var expandBtn = new Button
        {
            Style = (Style)FindResource("MinimalButtonStyle"),
            Content = isExpanded ? $"{_app.Loc["CollapseMetrics"]} ▴" : $"{_app.Loc["ExpandMetrics"]} ▾",
            Padding = new Thickness(9, 3, 9, 3),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        expandBtn.Click += (_, _) =>
        {
            _expandedCards[cat] = !isExpanded;
            RebuildDashboardCards();
        };
        leftCol.Children.Add(expandBtn);
        Grid.SetColumn(leftCol, 0);
        bodyGrid.Children.Add(leftCol);

        var graphBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(27, 29, 33)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(60, 65, 74)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6),
            Height = 96,
            Visibility = showGraphs ? Visibility.Visible : Visibility.Collapsed
        };
        var graphDock = new DockPanel();
        graphDock.Children.Add(new TextBlock
        {
            Text = graphSensor is not null ? $"{graphSensor.DisplayName} ({graphSensor.Unit})" : "",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(2, 0, 0, 2)
        }.AlsoDockTop());
        var mainChart = new SparklineChartControl { ShowAxes = true };
        graphDock.Children.Add(mainChart);
        graphBorder.Child = graphDock;
        if (showGraphs)
        {
            Grid.SetColumn(graphBorder, 2);
            bodyGrid.Children.Add(graphBorder);
        }
        rootStack.Children.Add(bodyGrid);

        var binding = new CardUiBinding
        {
            PrimarySensor = primary,
            GraphSensor = graphSensor,
            PrimaryValue = priVal,
            PrimaryUnit = priUnit,
            MainChart = mainChart
        };

        if (isExpanded)
        {
            var rowsContainer = new StackPanel { Margin = new Thickness(10, 0, 10, 10) };
            foreach (var s in sensors)
            {
                if (hiddenSet.Contains(s.Id)) continue;
                var rowUi = BuildAmdStyleMetricRow(block, s, out var rowBorder);
                binding.ExpandedRows.Add(rowUi);
                rowsContainer.Children.Add(rowBorder);
            }

            if (block.HiddenMetricIds.Count > 0)
            {
                var restoreLink = new Button
                {
                    Style = (Style)FindResource("MinimalButtonStyle"),
                    Content = $"+ Восстановить скрытые показатели ({block.HiddenMetricIds.Count})",
                    FontSize = 11,
                    Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                restoreLink.Click += (_, _) =>
                {
                    block.HiddenMetricIds.Clear();
                    _app.Config.SaveActiveProfile();
                    RebuildDashboardCards();
                };
                rowsContainer.Children.Add(restoreLink);
            }

            rootStack.Children.Add(rowsContainer);
        }

        _cardBindings.Add(binding);
        return outer;
    }

    private RowUiBinding BuildAmdStyleMetricRow(LayoutBlockConfig block, SensorItem s, out Border rowBorder)
    {
        Color accent = ThemeService.ParseColor(_app.Theme.CurrentTheme.AccentColor, "#F27A1A");
        var accentBrush = new SolidColorBrush(accent);
        accentBrush.Freeze();

        rowBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 32, 36)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(56, 61, 69)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 3, 0, 0),
            ContextMenu = BuildSensorContextMenu(block, s)
        };

        bool showGraphs = _app.Config.ActiveProfile.ShowDashboardGraphs;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = showGraphs ? new GridLength(200) : new GridLength(1, GridUnitType.Star) });
        if (showGraphs)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var left = new StackPanel();
        var topDock = new DockPanel();

        var hideBtn = new Button
        {
            Style = (Style)FindResource("MiniCollapseButtonStyle"),
            Content = "-",
            Width = 18,
            Height = 18,
            FontSize = 11,
            ToolTip = _app.Loc["CtxHideSensor"]
        };
        hideBtn.Click += (_, _) =>
        {
            if (!block.HiddenMetricIds.Contains(s.Id)) block.HiddenMetricIds.Add(s.Id);
            _app.Config.SaveActiveProfile();
            RebuildDashboardCards();
        };
        DockPanel.SetDock(hideBtn, Dock.Right);

        bool inOv = _app.Config.ActiveProfile.Overlay.Metrics.Any(m => m.SensorId == s.Id && m.Enabled);
        var ovBtn = new Button
        {
            Style = (Style)FindResource("MiniCollapseButtonStyle"),
            Content = inOv ? "✓" : "+",
            Width = 18,
            Height = 18,
            FontSize = 11,
            Margin = new Thickness(0, 0, 4, 0),
            Foreground = inOv ? accentBrush : (Brush)FindResource("TextSecondaryBrush"),
            ToolTip = _app.Loc["CtxAddToOverlay"]
        };
        ovBtn.Click += (_, _) => ToggleSensorInOverlay(s);
        DockPanel.SetDock(ovBtn, Dock.Right);

        topDock.Children.Add(hideBtn);
        topDock.Children.Add(ovBtn);
        topDock.Children.Add(new TextBlock
        {
            Text = s.DisplayName,
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        left.Children.Add(topDock);

        var gaugeValPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var gauge = new CircularGaugeControl
        {
            Width = 34,
            Height = 34,
            ArcBrush = accentBrush,
            Progress = s.NormalizedProgress,
            Margin = new Thickness(0, 0, 8, 0)
        };
        var valText = new TextBlock
        {
            Text = $"{s.FormattedValue} {s.Unit}".Trim(),
            FontSize = 16.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        gaugeValPanel.Children.Add(gauge);
        gaugeValPanel.Children.Add(valText);
        left.Children.Add(gaugeValPanel);

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var rowChart = new SparklineChartControl { Height = 50, ShowAxes = false, LineColor = accent };
        if (showGraphs)
        {
            Grid.SetColumn(rowChart, 2);
            grid.Children.Add(rowChart);
        }

        rowBorder.Child = grid;
        return new RowUiBinding { Sensor = s, Gauge = gauge, ValueText = valText, Chart = rowChart };
    }

    private ContextMenu BuildSensorContextMenu(LayoutBlockConfig block, SensorItem s)
    {
        var menu = new ContextMenu();

        var mOv = new MenuItem { Header = _app.Loc["CtxAddToOverlay"] };
        mOv.Click += (_, _) => ToggleSensorInOverlay(s);
        menu.Items.Add(mOv);

        var mPri = new MenuItem { Header = _app.Loc["CtxPinPrimary"] };
        mPri.Click += (_, _) => { block.PrimarySensorId = s.Id; _app.Config.SaveActiveProfile(); RebuildDashboardCards(); };
        menu.Items.Add(mPri);

        var mGraph = new MenuItem { Header = _app.Loc["CtxPinGraph"] };
        mGraph.Click += (_, _) => { block.GraphSensorId = s.Id; _app.Config.SaveActiveProfile(); RebuildDashboardCards(); };
        menu.Items.Add(mGraph);

        var mFav = new MenuItem { Header = _app.Loc["CtxFavorite"] };
        mFav.Click += (_, _) =>
        {
            var favs = _app.Config.ActiveProfile.FavoriteSensorIds;
            if (favs.Contains(s.Id)) favs.Remove(s.Id);
            else favs.Add(s.Id);
            _app.Config.SaveActiveProfile();
            RebuildDashboardCards();
        };
        menu.Items.Add(mFav);

        var mRename = new MenuItem { Header = _app.Loc["CtxRenameSensor"] };
        mRename.Click += (_, _) =>
        {
            string? name = PromptInput(_app.Loc["CtxRenameSensor"], s.DisplayName);
            if (!string.IsNullOrWhiteSpace(name))
            {
                _app.Monitor.RenameSensor(s.Id, name);
                RebuildDashboardCards();
                RebuildOverlayChecklist(OvSensorSearchBox.Text);
            }
        };
        menu.Items.Add(mRename);

        var mHide = new MenuItem { Header = _app.Loc["CtxHideSensor"] };
        mHide.Click += (_, _) => { if (!block.HiddenMetricIds.Contains(s.Id)) block.HiddenMetricIds.Add(s.Id); _app.Config.SaveActiveProfile(); RebuildDashboardCards(); };
        menu.Items.Add(mHide);

        return menu;
    }

    private void ToggleSensorInOverlay(SensorItem s)
    {
        var ov = _app.Config.ActiveProfile.Overlay;
        var existing = ov.Metrics.FirstOrDefault(m => m.SensorId == s.Id);
        if (existing is not null) existing.Enabled = !existing.Enabled;
        else
        {
            ov.Metrics.Add(new OverlayMetricConfig
            {
                SensorId = s.Id,
                Enabled = true,
                Order = ov.Metrics.Count,
                GroupLabel = DefaultGroupTag(s.Category),
                CustomLabel = s.DisplayName,
                GraphMin = s.GaugeMin,
                GraphMax = s.GaugeMax
            });
        }
        _app.Config.SaveActiveProfile();
        _app.OverlayWin?.ApplySettingsAndRefresh();
        RebuildOverlayChecklist(OvSensorSearchBox.Text);
        RebuildDashboardCards();
    }

    private void RebuildOverlayChecklist(string filter)
    {
        OvMetricsListBox.Items.Clear();
        var ov = _app.Config.ActiveProfile.Overlay;
        var lookup = ov.Metrics.ToDictionary(m => m.SensorId, StringComparer.OrdinalIgnoreCase);

        foreach (var s in _app.Monitor.GetSensorsSnapshot())
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !s.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !s.Category.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var cfg = lookup.TryGetValue(s.Id, out var existingCfg) ? existingCfg : null;
            bool isChecked = cfg is not null && cfg.Enabled;
            bool isGraph = cfg is not null && cfg.RenderType is OverlayRenderType.Graph or OverlayRenderType.TextAndGraph;

            var rowDock = new DockPanel { LastChildFill = true };

            var graphCb = new CheckBox
            {
                Content = _app.Loc["GraphShort"],
                IsChecked = isGraph,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                FontSize = 11,
                Margin = new Thickness(6, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            graphCb.Checked += (_, _) => SetOverlaySensorGraph(s, true);
            graphCb.Unchecked += (_, _) => SetOverlaySensorGraph(s, false);
            DockPanel.SetDock(graphCb, Dock.Right);

            var cb = new CheckBox
            {
                Content = $"[{DefaultGroupTag(s.Category)}] {s.DisplayName}",
                IsChecked = isChecked,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                Tag = s
            };
            cb.Checked += (_, _) => SetOverlaySensorEnabled(s, true);
            cb.Unchecked += (_, _) => SetOverlaySensorEnabled(s, false);

            rowDock.Children.Add(graphCb);
            rowDock.Children.Add(cb);

            var lbi = new ListBoxItem { Content = rowDock, Tag = s };
            OvMetricsListBox.Items.Add(lbi);
        }
    }

    private void SetOverlaySensorEnabled(SensorItem s, bool enabled)
    {
        var ov = _app.Config.ActiveProfile.Overlay;
        var existing = ov.Metrics.FirstOrDefault(m => m.SensorId == s.Id);
        if (existing is null)
        {
            existing = new OverlayMetricConfig
            {
                SensorId = s.Id,
                Enabled = enabled,
                Order = ov.Metrics.Count,
                GroupLabel = DefaultGroupTag(s.Category),
                CustomLabel = s.DisplayName,
                GraphMin = s.GaugeMin,
                GraphMax = s.GaugeMax
            };
            ov.Metrics.Add(existing);
        }
        else existing.Enabled = enabled;

        _app.Config.SaveActiveProfile();
        _app.OverlayWin?.ApplySettingsAndRefresh();
    }

    private void SetOverlaySensorGraph(SensorItem s, bool showGraph)
    {
        var ov = _app.Config.ActiveProfile.Overlay;
        var existing = ov.Metrics.FirstOrDefault(m => m.SensorId == s.Id);
        if (existing is null)
        {
            existing = new OverlayMetricConfig
            {
                SensorId = s.Id,
                Enabled = true,
                Order = ov.Metrics.Count,
                GroupLabel = DefaultGroupTag(s.Category),
                CustomLabel = s.DisplayName,
                GraphMin = s.GaugeMin,
                GraphMax = s.GaugeMax,
                RenderType = showGraph ? OverlayRenderType.TextAndGraph : OverlayRenderType.Text
            };
            ov.Metrics.Add(existing);
        }
        else
        {
            existing.RenderType = showGraph ? OverlayRenderType.TextAndGraph : OverlayRenderType.Text;
        }

        if (_selectedOverlaySensor?.Id == s.Id)
        {
            _syncingMetricProps = true;
            MetricRenderTypeCombo.SelectedItem = existing.RenderType;
            _syncingMetricProps = false;
        }

        _app.Config.SaveActiveProfile();
        _app.OverlayWin?.ApplySettingsAndRefresh();
    }

    private void OnOvMetricSelected(object sender, SelectionChangedEventArgs e)
    {
        if (OvMetricsListBox.SelectedItem is not ListBoxItem lbi || lbi.Tag is not SensorItem s) return;
        _selectedOverlaySensor = s;

        var ov = _app.Config.ActiveProfile.Overlay;
        var cfg = ov.Metrics.FirstOrDefault(m => m.SensorId == s.Id) ?? new OverlayMetricConfig
        {
            SensorId = s.Id,
            Enabled = false,
            Order = ov.Metrics.Count,
            GroupLabel = DefaultGroupTag(s.Category),
            CustomLabel = s.DisplayName,
            GraphMin = s.GaugeMin,
            GraphMax = s.GaugeMax
        };

        _syncingMetricProps = true;
        SelectedMetricHeader.Text = s.DisplayName;
        MetricRenderTypeCombo.SelectedItem = cfg.RenderType;
        MetricGroupBox.Text = cfg.GroupLabel;
        MetricLabelBox.Text = cfg.CustomLabel;
        MetricGroupColorBox.Text = cfg.GroupColorHex;
        MetricValueColorBox.Text = cfg.ValueColorHex;
        MetricMinBox.Text = cfg.GraphMin.ToString("0.#");
        MetricMaxBox.Text = cfg.GraphMax.ToString("0.#");
        MetricWarnBox.Text = cfg.WarningThreshold?.ToString("0.#") ?? "";
        _syncingMetricProps = false;
    }

    private void OnSelectedMetricPropChanged(object sender, SelectionChangedEventArgs e) => SaveSelectedOverlayMetricProps();
    private void OnSelectedMetricTextChanged(object sender, TextChangedEventArgs e) => SaveSelectedOverlayMetricProps();

    private void SaveSelectedOverlayMetricProps()
    {
        if (_syncingMetricProps || _selectedOverlaySensor is null) return;
        var ov = _app.Config.ActiveProfile.Overlay;
        var cfg = ov.Metrics.FirstOrDefault(m => m.SensorId == _selectedOverlaySensor.Id);
        if (cfg is null)
        {
            cfg = new OverlayMetricConfig { SensorId = _selectedOverlaySensor.Id, Enabled = false, Order = ov.Metrics.Count };
            ov.Metrics.Add(cfg);
        }

        if (MetricRenderTypeCombo.SelectedItem is OverlayRenderType rt) cfg.RenderType = rt;
        cfg.GroupLabel = MetricGroupBox.Text;
        cfg.CustomLabel = MetricLabelBox.Text;
        cfg.GroupColorHex = MetricGroupColorBox.Text;
        cfg.ValueColorHex = MetricValueColorBox.Text;
        if (double.TryParse(MetricMinBox.Text, out double gmin)) cfg.GraphMin = gmin;
        if (double.TryParse(MetricMaxBox.Text, out double gmax)) cfg.GraphMax = gmax;
        cfg.WarningThreshold = double.TryParse(MetricWarnBox.Text, out double warn) ? warn : null;

        _app.Config.SaveActiveProfile();
        _app.OverlayWin?.ApplySettingsAndRefresh();
    }

    private void BuildColorSwatches()
    {
        ColorSwatchesPanel.Children.Clear();
        foreach (string hex in QuickSwatches)
        {
            var b = new Button
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 5, 2),
                Background = new SolidColorBrush(ThemeService.ParseColor(hex, "#FFFFFF")),
                BorderBrush = new SolidColorBrush(Color.FromRgb(75, 80, 90)),
                BorderThickness = new Thickness(1),
                ToolTip = hex,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (_, _) => MetricGroupColorBox.Text = hex;
            ColorSwatchesPanel.Children.Add(b);
        }
    }

    // Window Caption Actions
    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    // Header Actions
    private void OnConfigMenuClick(object sender, RoutedEventArgs e)
    {
        DismissFirstRunTip();
        var menu = new ContextMenu();
        foreach (var p in _app.Config.Profiles)
        {
            var item = new MenuItem { Header = (p.Id == _app.Config.ActiveProfile.Id ? "● " : "   ") + p.Name };
            string pid = p.Id;
            item.Click += (_, _) => _app.Config.SetActiveProfile(pid);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        var editItem = new MenuItem { Header = _app.Loc["EditProfile"] };
        editItem.Click += (_, _) => new ProfileEditorWindow(_app, _app.Config.ActiveProfile) { Owner = this }.ShowDialog();
        menu.Items.Add(editItem);

        var newItem = new MenuItem { Header = _app.Loc["NewProfile"] };
        newItem.Click += (_, _) =>
        {
            string? name = PromptInput(_app.Loc["ProfileNamePrompt"], "My Profile");
            if (!string.IsNullOrWhiteSpace(name))
            {
                var created = _app.Config.CreateProfile(name.Trim());
                new ProfileEditorWindow(_app, created) { Owner = this }.ShowDialog();
            }
        };
        menu.Items.Add(newItem);

        var dupItem = new MenuItem { Header = _app.Loc["DuplicateProfile"] };
        dupItem.Click += (_, _) =>
        {
            string? name = PromptInput(_app.Loc["ProfileNamePrompt"], _app.Config.ActiveProfile.Name + " Copy");
            if (!string.IsNullOrWhiteSpace(name)) _app.Config.CreateProfile(name.Trim(), _app.Config.ActiveProfile);
        };
        menu.Items.Add(dupItem);

        menu.PlacementTarget = ConfigMenuBtn;
        menu.IsOpen = true;
    }

    private void OnDismissFirstRunTipClick(object sender, RoutedEventArgs e) => DismissFirstRunTip();

    private void DismissFirstRunTip()
    {
        if (!_app.Config.Settings.FirstDashboardTipDismissed)
        {
            _app.Config.Settings.FirstDashboardTipDismissed = true;
            _app.Config.SaveSettings();
        }
        FirstRunCallout.Visibility = Visibility.Collapsed;
    }

    private void OnToggleGraphsClick(object sender, RoutedEventArgs e)
    {
        var profile = _app.Config.ActiveProfile;
        profile.ShowDashboardGraphs = !profile.ShowDashboardGraphs;
        _app.Config.SaveActiveProfile();
        RefreshLocalizedStaticLabels();
        RebuildDashboardCards();
        OnUiTick();
        UpdateAnimationMode();
    }

    private void OnDashboardIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTopBar || DashboardIntervalCombo.SelectedItem is not ComboBoxItem ci) return;
        if (double.TryParse((string)ci.Tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
        {
            _app.Config.ActiveProfile.DashboardGraphIntervalSec = sec;
            _uiRefreshTimer.Interval = TimeSpan.FromSeconds(sec);
            _app.Config.SaveActiveProfile();
            OnUiTick();
        }
    }

    private void OnJournalQuickToggleClick(object sender, RoutedEventArgs e) => _app.ToggleLogger();

    private void OnOpenJournalPreviewClick(object sender, RoutedEventArgs e)
    {
        if (_sessionLogWin is not null)
        {
            if (!_sessionLogWin.IsVisible) _sessionLogWin.Show();
            if (_sessionLogWin.WindowState == WindowState.Minimized) _sessionLogWin.WindowState = WindowState.Normal;
            _sessionLogWin.Activate();
            return;
        }

        _sessionLogWin = new SessionLogWindow(_app) { Owner = this };
        _sessionLogWin.Closed += (_, _) => _sessionLogWin = null;
        _sessionLogWin.Show();
    }

    private void OnSwitchMainTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        bool adv = tag == "Advanced";

        DashboardViewPanel.Visibility = adv ? Visibility.Collapsed : Visibility.Visible;
        AdvancedHost.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;

        TabDashboardBtn.Style = adv ? (Style)FindResource("MinimalButtonStyle") : (Style)FindResource("AccentButtonStyle");
        TabAdvancedBtn.Style = adv ? (Style)FindResource("AccentButtonStyle") : (Style)FindResource("MinimalButtonStyle");
        UpdateAnimationMode();
        if (adv) _advancedView.RefreshTelemetry();
    }

    private void OnRestoreHiddenBlocksClick(object sender, RoutedEventArgs e)
    {
        foreach (var b in _app.Config.ActiveProfile.DashboardBlocks)
        {
            b.Visible = true;
            b.Collapsed = false;
            b.HiddenMetricIds.Clear();
        }
        _app.Config.SaveActiveProfile();
        RebuildDashboardCards();
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_settingsWin is not null)
        {
            _settingsWin.Activate();
            return;
        }
        _settingsWin = new SettingsWindow(_app) { Owner = this };
        _settingsWin.Closed += (_, _) => _settingsWin = null;
        _settingsWin.ShowDialog();
        ReloadFromActiveProfile();
    }

    private void OnQuickToggleOverlayClick(object sender, RoutedEventArgs e) => _app.ToggleOverlay();

    private void OnToggleOverlaySidebarClick(object sender, RoutedEventArgs e)
    {
        var profile = _app.Config.ActiveProfile;
        profile.OverlaySidebarCollapsed = !profile.OverlaySidebarCollapsed;
        _app.Config.SaveActiveProfile();
        OverlaySidebarBorder.Visibility = profile.OverlaySidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ToggleOverlaySidebarBtn.Content = profile.OverlaySidebarCollapsed ? "◀ Оверлей" : "Оверлей ▸";
    }

    private void OnOverlayGeneralChanged(object sender, RoutedEventArgs e) => ApplyOverlaySidebarChanges();
    private void OnOverlayGeneralChanged(object sender, SelectionChangedEventArgs e) => ApplyOverlaySidebarChanges();
    private void OnOverlayRateComboChanged(object sender, SelectionChangedEventArgs e) => ApplyOverlaySidebarChanges();
    private void OnOverlaySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyOverlaySidebarChanges();

    private void ApplyOverlaySidebarChanges()
    {
        if (_syncingOverlayPanel || !IsLoaded) return;
        var ov = _app.Config.ActiveProfile.Overlay;
        ov.Enabled = OverlayEnabledCheck.IsChecked == true;
        ov.LayoutMode = OverlayModeCombo.SelectedIndex == 1 ? OverlayLayoutMode.SteamHorizontal : OverlayLayoutMode.MsiVertical;
        if (OverlayPosCombo.SelectedItem is OverlayPositionPreset pos) ov.PositionPreset = pos;

        if (OvPollRateCombo.SelectedItem is ComboBoxItem pItem && int.TryParse((string)pItem.Tag, out int sp))
            ov.SensorPollIntervalMs = sp;
        if (OvGraphRateCombo.SelectedItem is ComboBoxItem gItem && int.TryParse((string)gItem.Tag, out int gp))
            ov.GraphUpdateIntervalMs = gp;

        ov.ZoomScale = OvZoomSlider.Value;
        ov.BackgroundOpacity = OvOpacitySlider.Value;
        ov.FillBackground = OvFillBgCheck.IsChecked == true;
        ov.TextShadow = OvShadowCheck.IsChecked == true;
        ov.ShowGraphs = OvShowGraphsCheck.IsChecked == true;
        ov.ShowMetricLabels = OvShowLabelsCheck.IsChecked == true;
        ov.StackGroupMetricsVertically = OvStackVerticalCheck.IsChecked == true;

        _app.Config.SaveActiveProfile();
        if (_app.OverlayWin is not null)
        {
            if (ov.Enabled) _app.OverlayWin.Show();
            else _app.OverlayWin.Hide();
            _app.OverlayWin.ApplySettingsAndRefresh();
        }
        QuickOverlayBtn.Content = $"{_app.Loc["OverlayQuickToggle"]}: {(ov.Enabled ? "ON" : "OFF")}";
    }

    private void OnDragHudChanged(object sender, RoutedEventArgs e)
    {
        if (_app.OverlayWin is null) return;
        _app.OverlayWin.DragMode = DragHudCheck.IsChecked == true;
        if (_app.OverlayWin.DragMode && !_app.OverlayWin.IsVisible) OverlayEnabledCheck.IsChecked = true;
    }

    private void OnOvSensorSearchChanged(object sender, TextChangedEventArgs e)
    {
        OvSearchHint.Visibility = string.IsNullOrEmpty(OvSensorSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildOverlayChecklist(OvSensorSearchBox.Text);
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e) => RebuildDashboardCards();

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        DashboardSearchHint.Visibility = string.IsNullOrEmpty(DashboardSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildDashboardCards();
    }

    private string GetHardwareSubtitle(ComponentCategory cat) => cat switch
    {
        ComponentCategory.Cpu => _app.Monitor.CpuSummary,
        ComponentCategory.Gpu => _app.Monitor.GpuSummary,
        ComponentCategory.Ram => _app.Monitor.RamSummary,
        ComponentCategory.Motherboard => $"{_app.Monitor.MotherboardSummary} {_app.Monitor.BiosSummary}".Trim(),
        ComponentCategory.Psu => _app.Monitor.LatestPsu.PsuLabel,
        _ => string.Empty
    };

    private static SensorItem? PickDefaultPrimary(ComponentCategory cat, List<SensorItem> sensors)
    {
        string? preferredId = cat switch
        {
            ComponentCategory.Cpu => "CPU_LOAD_TOTAL",
            ComponentCategory.Gpu => "GPU_TEMP_CORE",
            ComponentCategory.Ram => "RAM_USED_GB",
            ComponentCategory.Storage => "SSD_READ_MBS",
            ComponentCategory.Psu => "PSU_EST_WALL_W",
            ComponentCategory.MonitorFps => "FPS_CUR",
            ComponentCategory.PeripheralsNet => "MOUSE_POLL_HZ",
            _ => null
        };
        return (preferredId is not null ? sensors.FirstOrDefault(s => s.Id == preferredId) : null)
               ?? sensors.FirstOrDefault();
    }

    private static SensorItem? PickDefaultGraph(ComponentCategory cat, List<SensorItem> sensors)
    {
        string? preferredId = cat switch
        {
            ComponentCategory.Cpu => "CPU_TEMP_PKG",
            ComponentCategory.Gpu => "GPU_LOAD_CORE",
            ComponentCategory.Ram => "RAM_LOAD_PCT",
            ComponentCategory.Storage => "SSD_WRITE_MBS",
            ComponentCategory.Psu => "PSU_EST_DC_W",
            ComponentCategory.MonitorFps => "FRAMETIME_MS",
            ComponentCategory.PeripheralsNet => "INPUT_LAG_MS",
            _ => null
        };
        return (preferredId is not null ? sensors.FirstOrDefault(s => s.Id == preferredId) : null)
               ?? sensors.Skip(1).FirstOrDefault();
    }

    private static string DefaultGroupTag(ComponentCategory cat) => cat switch
    {
        ComponentCategory.Cpu => "CPU",
        ComponentCategory.Gpu => "GPU",
        ComponentCategory.Ram => "RAM",
        ComponentCategory.Motherboard => "MOBO",
        ComponentCategory.Cooling => "FAN",
        ComponentCategory.Storage => "SSD",
        ComponentCategory.Psu => "PSU",
        ComponentCategory.MonitorFps => "FPS",
        ComponentCategory.PeripheralsNet => "DEV",
        _ => "SYS"
    };

    private string? PromptInput(string caption, string defaultValue)
    {
        var w = new Window
        {
            Title = caption,
            Width = 380,
            Height = 145,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            WindowStyle = WindowStyle.ToolWindow,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("WindowBgBrush"),
            Foreground = (Brush)FindResource("TextPrimaryBrush")
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = caption, Margin = new Thickness(0, 0, 0, 6), Foreground = (Brush)FindResource("TextPrimaryBrush") });
        var tb = new TextBox { Text = defaultValue };
        sp.Children.Add(tb);
        var ok = new Button
        {
            Content = "OK",
            Style = (Style)FindResource("AccentButtonStyle"),
            Width = 80,
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true
        };
        ok.Click += (_, _) => { w.DialogResult = true; w.Close(); };
        sp.Children.Add(ok);
        w.Content = sp;
        return w.ShowDialog() == true ? tb.Text : null;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_app.Config.Settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            UpdateAnimationMode();
            return;
        }
        if (_is60FpsHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _is60FpsHooked = false;
        }
        _uiRefreshTimer.Stop();
        base.OnClosing(e);
    }
}

internal static class DockHelper
{
    public static T AlsoDockTop<T>(this T element) where T : UIElement
    {
        DockPanel.SetDock(element, Dock.Top);
        return element;
    }
}
