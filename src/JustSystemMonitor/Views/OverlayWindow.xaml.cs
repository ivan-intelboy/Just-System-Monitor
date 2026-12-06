using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using JustSystemMonitor.Controls;
using JustSystemMonitor.Models;
using JustSystemMonitor.Services;

namespace JustSystemMonitor.Views;

/// <summary>
/// Non-invasive transparent Win32 click-through overlay supporting grouped MSI vertical and Steam horizontal modes.
/// </summary>
public partial class OverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private readonly App _app;
    private readonly Dictionary<string, TextBlock> _valueTexts = new();
    private readonly Dictionary<string, SparklineChartControl> _charts = new();
    private bool _dragMode;
    private DateTime _lastGraphUpdateUtc = DateTime.MinValue;
    private string _builtLayoutSignature = string.Empty;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public OverlayWindow(App app)
    {
        _app = app;
        InitializeComponent();

        SourceInitialized += (_, _) => ApplyClickThroughWindowStyle();
        SizeChanged += (_, _) => PositionOverlay();
        _app.Monitor.TelemetryUpdated += OnTelemetryUpdated;
        ApplySettingsAndRefresh();
    }

    public bool DragMode
    {
        get => _dragMode;
        set
        {
            _dragMode = value;
            DragHintBadge.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            RootBorder.BorderBrush = value ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
            RootBorder.BorderThickness = value ? new Thickness(1.5) : new Thickness(0);
            RootBorder.Cursor = value ? Cursors.SizeAll : Cursors.Arrow;
            ApplyClickThroughWindowStyle();
        }
    }

    public void ApplySettingsAndRefresh()
    {
        var ov = _app.Config.ActiveProfile.Overlay;
        ZoomTransform.ScaleX = ov.ZoomScale;
        ZoomTransform.ScaleY = ov.ZoomScale;

        if (ov.FillBackground)
        {
            Color bg = ThemeService.ParseColor(ov.BackgroundColorHex, "#121316");
            byte alpha = (byte)Math.Clamp((int)(ov.BackgroundOpacity * 255), 0, 255);
            RootBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B));
        }
        else
        {
            RootBorder.Background = Brushes.Transparent;
        }

        RebuildVisualItems(ov);
        UpdateLiveValues(forceGraph: true);
        PositionOverlay();
    }

    private void ApplyClickThroughWindowStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int ex = GetWindowLong(hwnd, GwlExStyle);
        ex |= WsExToolWindow | WsExNoActivate;
        if (_dragMode) ex &= ~WsExTransparent;
        else ex |= WsExTransparent;

        SetWindowLong(hwnd, GwlExStyle, ex);
    }

    private void RebuildVisualItems(OverlaySettings ov)
    {
        var activeMetrics = ov.Metrics.Where(m => m.Enabled).OrderBy(m => m.Order).ToList();
        string sig = $"{ov.LayoutMode}|{ov.TextShadow}|{ov.ShowGraphs}|{ov.ShowMetricLabels}|{ov.StackGroupMetricsVertically}|{ov.MsiColumns}|" +
                     string.Join(";", activeMetrics.Select(m => $"{m.SensorId}:{m.RenderType}:{m.GroupLabel}:{m.CustomLabel}:{m.GroupColorHex}:{m.ValueColorHex}"));

        if (sig == _builtLayoutSignature) return;
        _builtLayoutSignature = sig;

        _valueTexts.Clear();
        _charts.Clear();
        MsiVerticalPanel.Children.Clear();
        SteamHorizontalPanel.Children.Clear();

        DropShadowEffect? shadow = ov.TextShadow
            ? new DropShadowEffect { Color = Colors.Black, BlurRadius = 3, ShadowDepth = 1.2, Opacity = 0.9 }
            : null;

        // Group metrics by GroupLabel preserving first-seen order so each group name appears ONCE
        var groups = new List<(string GroupName, List<OverlayMetricConfig> Items)>();
        var groupMap = new Dictionary<string, List<OverlayMetricConfig>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in activeMetrics)
        {
            string grp = string.IsNullOrWhiteSpace(m.GroupLabel) ? "SYS" : m.GroupLabel.Trim();
            if (!groupMap.TryGetValue(grp, out var list))
            {
                list = new List<OverlayMetricConfig>();
                groupMap[grp] = list;
                groups.Add((grp, list));
            }
            list.Add(m);
        }

        if (ov.LayoutMode == OverlayLayoutMode.MsiVertical)
        {
            MsiVerticalPanel.Visibility = Visibility.Visible;
            SteamHorizontalPanel.Visibility = Visibility.Collapsed;

            foreach (var (grpName, items) in groups)
            {
                var first = items[0];
                var grpLabelText = new TextBlock
                {
                    Text = grpName,
                    Foreground = new SolidColorBrush(ThemeService.ParseColor(first.GroupColorHex, "#FF9B42")),
                    FontFamily = new FontFamily("Consolas"),
                    FontWeight = FontWeights.Bold,
                    FontSize = 13.5,
                    MinWidth = 46,
                    Margin = new Thickness(0, 0, 6, 0),
                    Effect = shadow,
                    VerticalAlignment = ov.StackGroupMetricsVertically ? VerticalAlignment.Top : VerticalAlignment.Center
                };

                if (ov.StackGroupMetricsVertically)
                {
                    var groupGrid = new Grid { Margin = new Thickness(0, 2, 0, 3) };
                    groupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                    groupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    Grid.SetColumn(grpLabelText, 0);
                    groupGrid.Children.Add(grpLabelText);

                    var subRows = new StackPanel { Orientation = Orientation.Vertical };
                    foreach (var m in items)
                    {
                        var subRow = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Margin = new Thickness(0, 0, 0, 2),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        AddMsiMetricElements(subRow, m, grpName, ov, shadow, inlineGraph: true);
                        subRows.Children.Add(subRow);
                    }

                    Grid.SetColumn(subRows, 1);
                    groupGrid.Children.Add(subRows);
                    MsiVerticalPanel.Children.Add(groupGrid);
                }
                else
                {
                    var row = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Margin = new Thickness(0, 2, 0, 2),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    row.Children.Add(grpLabelText);

                    foreach (var m in items)
                    {
                        AddMsiMetricElements(row, m, grpName, ov, shadow, inlineGraph: false);
                    }

                    if (ov.ShowGraphs)
                    {
                        foreach (var m in items.Where(x => x.RenderType is OverlayRenderType.Graph or OverlayRenderType.TextAndGraph))
                        {
                            row.Children.Add(CreateInlineChart(m));
                        }
                    }

                    MsiVerticalPanel.Children.Add(row);
                }
            }
        }
        else
        {
            MsiVerticalPanel.Visibility = Visibility.Collapsed;
            SteamHorizontalPanel.Visibility = Visibility.Visible;

            for (int g = 0; g < groups.Count; g++)
            {
                var (grpName, items) = groups[g];
                var first = items[0];
                if (g > 0)
                {
                    SteamHorizontalPanel.Children.Add(new Border
                    {
                        Width = 1,
                        Height = 14,
                        Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                        Margin = new Thickness(8, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                var chip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                chip.Children.Add(new TextBlock
                {
                    Text = grpName,
                    Foreground = new SolidColorBrush(ThemeService.ParseColor(first.GroupColorHex, "#FF9B42")),
                    FontWeight = FontWeights.Bold,
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 6, 0),
                    Effect = shadow,
                    VerticalAlignment = VerticalAlignment.Center
                });

                foreach (var m in items)
                {
                    if (m.RenderType is OverlayRenderType.Text or OverlayRenderType.TextAndGraph || !ov.ShowGraphs)
                    {
                        var valTxt = new TextBlock
                        {
                            Text = "--",
                            Foreground = new SolidColorBrush(ThemeService.ParseColor(m.ValueColorHex, "#FFFFFF")),
                            FontSize = 12,
                            FontWeight = FontWeights.SemiBold,
                            Margin = new Thickness(0, 0, 7, 0),
                            Effect = shadow,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        _valueTexts[m.SensorId] = valTxt;
                        chip.Children.Add(valTxt);
                    }

                    if (ov.ShowGraphs && m.RenderType is OverlayRenderType.Graph or OverlayRenderType.TextAndGraph)
                    {
                        var chart = new SparklineChartControl
                        {
                            Width = 54,
                            Height = 16,
                            ShowAxes = false,
                            Margin = new Thickness(2, 0, 6, 0),
                            LineColor = ThemeService.ParseColor(m.GroupColorHex, "#5BE37D")
                        };
                        _charts[m.SensorId] = chart;
                        chip.Children.Add(chart);
                    }
                }

                SteamHorizontalPanel.Children.Add(chip);
            }
        }
    }

    private void AddMsiMetricElements(
        StackPanel container,
        OverlayMetricConfig m,
        string grpName,
        OverlaySettings ov,
        DropShadowEffect? shadow,
        bool inlineGraph)
    {
        if (ov.ShowMetricLabels &&
            !string.IsNullOrWhiteSpace(m.CustomLabel) &&
            !m.CustomLabel.Equals(grpName, StringComparison.OrdinalIgnoreCase))
        {
            container.Children.Add(new TextBlock
            {
                Text = m.CustomLabel,
                Foreground = new SolidColorBrush(Color.FromRgb(185, 190, 198)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 5, 0),
                Effect = shadow,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (m.RenderType is OverlayRenderType.Text or OverlayRenderType.TextAndGraph || !ov.ShowGraphs)
        {
            var valTxt = new TextBlock
            {
                Text = "--",
                Foreground = new SolidColorBrush(ThemeService.ParseColor(m.ValueColorHex, "#FFFFFF")),
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Margin = new Thickness(0, 0, 12, 0),
                Effect = shadow,
                VerticalAlignment = VerticalAlignment.Center
            };
            _valueTexts[m.SensorId] = valTxt;
            container.Children.Add(valTxt);
        }

        if (inlineGraph && ov.ShowGraphs && m.RenderType is OverlayRenderType.Graph or OverlayRenderType.TextAndGraph)
        {
            container.Children.Add(CreateInlineChart(m));
        }
    }

    private SparklineChartControl CreateInlineChart(OverlayMetricConfig m)
    {
        var chart = new SparklineChartControl
        {
            Width = 82,
            Height = 18,
            ShowAxes = false,
            Margin = new Thickness(2, 0, 6, 0),
            LineColor = ThemeService.ParseColor(m.GroupColorHex, "#FF9B42")
        };
        _charts[m.SensorId] = chart;
        return chart;
    }

    private void OnTelemetryUpdated()
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(() => UpdateLiveValues(forceGraph: false));
    }

    private void UpdateLiveValues(bool forceGraph)
    {
        var ov = _app.Config.ActiveProfile.Overlay;
        var sensors = _app.Monitor.Sensors;
        DateTime now = DateTime.UtcNow;
        bool updateGraphs = ov.ShowGraphs &&
                            (forceGraph || (now - _lastGraphUpdateUtc).TotalMilliseconds >= Math.Max(150, ov.GraphUpdateIntervalMs));
        if (updateGraphs) _lastGraphUpdateUtc = now;

        foreach (var m in ov.Metrics.Where(x => x.Enabled))
        {
            if (!sensors.TryGetValue(m.SensorId, out var s)) continue;

            if (_valueTexts.TryGetValue(m.SensorId, out var tb))
            {
                string grp = string.IsNullOrWhiteSpace(m.GroupLabel) ? "SYS" : m.GroupLabel.Trim();
                if (ov.LayoutMode == OverlayLayoutMode.SteamHorizontal && m.SensorId == "FPS_CUR")
                {
                    var sync = _app.Monitor.LatestFrameSync;
                    tb.Text = $"{s.FormattedValue} ↓{sync.MinFps:0} ↑{sync.MaxFps:0}";
                }
                else if (s.Unit.Equals(grp, StringComparison.OrdinalIgnoreCase))
                {
                    tb.Text = s.FormattedValue;
                }
                else
                {
                    tb.Text = $"{s.FormattedValue} {s.Unit}".Trim();
                }

                if (m.WarningThreshold.HasValue && s.CurrentValue >= m.WarningThreshold.Value)
                {
                    tb.Foreground = new SolidColorBrush(ThemeService.ParseColor(m.WarningColorHex, "#FF4D4D"));
                }
                else
                {
                    tb.Foreground = new SolidColorBrush(ThemeService.ParseColor(m.ValueColorHex, "#FFFFFF"));
                }
            }

            if (updateGraphs && _charts.TryGetValue(m.SensorId, out var chart))
            {
                Color c = ThemeService.ParseColor(m.GroupColorHex, "#FF9B42");
                chart.UpdateFromRingBuffer(s.History, s.Unit, c, m.GraphMin, m.GraphMax);
            }
        }
    }

    private void PositionOverlay()
    {
        var ov = _app.Config.ActiveProfile.Overlay;
        double sw = SystemParameters.PrimaryScreenWidth;
        double sh = SystemParameters.PrimaryScreenHeight;
        double w = ActualWidth > 0 ? ActualWidth : 200;
        double h = ActualHeight > 0 ? ActualHeight : 80;
        const double margin = 14;

        switch (ov.PositionPreset)
        {
            case OverlayPositionPreset.TopLeft:
                Left = margin;
                Top = margin;
                break;
            case OverlayPositionPreset.TopCenter:
                Left = (sw - w) * 0.5;
                Top = margin;
                break;
            case OverlayPositionPreset.TopRight:
                Left = sw - w - margin;
                Top = margin;
                break;
            case OverlayPositionPreset.BottomLeft:
                Left = margin;
                Top = sh - h - margin - 40;
                break;
            case OverlayPositionPreset.BottomRight:
                Left = sw - w - margin;
                Top = sh - h - margin - 40;
                break;
            case OverlayPositionPreset.Custom:
                Left = ov.CustomLeft;
                Top = ov.CustomTop;
                break;
        }
    }

    private void OnRootMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_dragMode || e.LeftButton != MouseButtonState.Pressed) return;
        DragMove();
        var ov = _app.Config.ActiveProfile.Overlay;
        ov.PositionPreset = OverlayPositionPreset.Custom;
        ov.CustomLeft = Left;
        ov.CustomTop = Top;
        _app.Config.SaveActiveProfile();
    }

    protected override void OnClosed(EventArgs e)
    {
        _app.Monitor.TelemetryUpdated -= OnTelemetryUpdated;
        base.OnClosed(e);
    }
}
