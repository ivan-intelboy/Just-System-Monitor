using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using JustSystemMonitor.Controls;
using JustSystemMonitor.Models;
using Microsoft.Win32;

namespace JustSystemMonitor.Views;

public partial class SessionLogWindow : Window
{
    private static readonly Color[] SeriesPalette =
    {
        Color.FromRgb(242, 122, 26),
        Color.FromRgb(91, 227, 125),
        Color.FromRgb(100, 181, 246),
        Color.FromRgb(244, 143, 177),
        Color.FromRgb(255, 213, 79),
        Color.FromRgb(179, 157, 219)
    };

    private readonly App _app;
    private readonly DispatcherTimer _liveTimer;
    private readonly Dictionary<string, CheckBox> _recordMetricChecks = new();
    private readonly HashSet<string> _chartEnabledMetricIds = new(StringComparer.OrdinalIgnoreCase);
    private List<SessionLogData> _savedSessions = new();
    private SessionLogData? _currentPreview;

    public SessionLogWindow(App app)
    {
        _app = app;
        InitializeComponent();

        MaxHeight = SystemParameters.MaximizedPrimaryScreenHeight;
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            WindowOuterBorder.Padding = max ? new Thickness(6) : new Thickness(0);
            MaxRestoreBtn.Content = max ? "❐" : "□";
        };

        bool ru = _app.Loc.Language == AppLanguage.Russian;
        Title = _app.Loc["SessionLoggerTitle"];
        ChromeTitle.Text = _app.Loc["SessionLoggerTitle"];
        RecHeader.Text = ru ? "Запись журнала" : "Session Recorder";
        MetricsSelectHeader.Text = _app.Loc["SessionSelectMetrics"];
        HistoryHeader.Text = _app.Loc["SessionHistory"];
        RefreshLiveBtn.Content = ru ? "Обновить Live" : "Refresh Live";
        ExportCsvBtn.Content = _app.Loc["ExportCsv"];
        ExportJsonBtn.Content = _app.Loc["ExportJson"];
        ExportPngBtn.Content = _app.Loc["ExportPng"];
        StatsHint.Text = ru
            ? "Отметьте показатели ниже для вывода на график (Min / Avg / Max / 1% Low):"
            : "Check metrics below to plot on chart (Min / Avg / Max / 1% Low):";

        PopulateRecordChecklist(string.Empty);
        ReloadSavedSessions();
        SyncRecordingButtons();

        if (_app.Logger.IsRecording)
        {
            LoadLiveSnapshot();
        }
        else if (_savedSessions.Count > 0)
        {
            SessionsListBox.SelectedIndex = 0;
        }

        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _liveTimer.Tick += (_, _) =>
        {
            SyncRecordingButtons();
            if (_app.Logger.IsRecording && _currentPreview?.Title.EndsWith("(Live)") == true)
            {
                LoadLiveSnapshot();
            }
        };
        _liveTimer.Start();
    }

    private void PopulateRecordChecklist(string filter)
    {
        RecordMetricChecksPanel.Children.Clear();
        _recordMetricChecks.Clear();

        var selectedSet = new HashSet<string>(_app.Config.ActiveProfile.LoggerSelectedSensorIds, StringComparer.OrdinalIgnoreCase);
        bool defaultAll = selectedSet.Count == 0;

        foreach (var s in _app.Monitor.GetSensorsSnapshot())
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !s.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var cb = new CheckBox
            {
                Content = $"{s.DisplayName} ({s.Unit})",
                IsChecked = defaultAll ? s.Id is "FPS_CUR" or "FRAMETIME_MS" or "CPU_TEMP_PKG" or "CPU_LOAD_TOTAL" or "GPU_TEMP_CORE" or "GPU_LOAD_CORE" or "RAM_USED_GB" : selectedSet.Contains(s.Id),
                Margin = new Thickness(0, 2, 0, 2)
            };
            cb.Checked += (_, _) => SaveRecordSelection(s.Id, true);
            cb.Unchecked += (_, _) => SaveRecordSelection(s.Id, false);
            _recordMetricChecks[s.Id] = cb;
            RecordMetricChecksPanel.Children.Add(cb);
        }
    }

    private void SaveRecordSelection(string id, bool add)
    {
        var list = _app.Config.ActiveProfile.LoggerSelectedSensorIds;
        if (add && !list.Contains(id)) list.Add(id);
        else if (!add) list.Remove(id);
        _app.Config.SaveActiveProfile();
    }

    private void OnMetricSearchChanged(object sender, TextChangedEventArgs e)
    {
        PopulateRecordChecklist(MetricSearchBox.Text);
    }

    private void SyncRecordingButtons()
    {
        bool rec = _app.Logger.IsRecording;
        ToggleRecordBtn.Content = rec ? _app.Loc["StopRecording"] : _app.Loc["StartRecording"];
        if (rec && _app.Logger.RecordingStartedUtc.HasValue)
        {
            var elapsed = DateTime.UtcNow - _app.Logger.RecordingStartedUtc.Value;
            RecStatusText.Text = $"● REC {elapsed:hh\\:mm\\:ss} — {_app.Logger.ActiveTitle}";
            RecStatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        else
        {
            RecStatusText.Text = _app.Loc.Language == AppLanguage.Russian ? "Готов к записи" : "Ready";
            RecStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }
    }

    private void OnToggleRecordClick(object sender, RoutedEventArgs e)
    {
        if (_app.Logger.IsRecording)
        {
            var finished = _app.Logger.StopRecording();
            ReloadSavedSessions();
            if (finished is not null) DisplaySession(finished);
        }
        else
        {
            var checkedIds = _recordMetricChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            if (checkedIds.Count == 0) checkedIds = _app.Config.ActiveProfile.LoggerSelectedSensorIds;

            _app.Logger.StartRecording(
                SessionTitleBox.Text,
                _app.Monitor.GetSensorsSnapshot(),
                checkedIds,
                _app.Config.ActiveProfile.Overlay.SensorPollIntervalMs);
            LoadLiveSnapshot();
        }
        SyncRecordingButtons();
    }

    private void OnLoadLiveClick(object sender, RoutedEventArgs e) => LoadLiveSnapshot();

    private void LoadLiveSnapshot()
    {
        var live = _app.Logger.GetLiveSnapshot();
        if (live is not null) DisplaySession(live);
    }

    private void ReloadSavedSessions()
    {
        _savedSessions = _app.Logger.LoadSavedSessions();
        SessionsListBox.Items.Clear();
        foreach (var s in _savedSessions)
        {
            var dur = s.EndedUtc.HasValue ? s.EndedUtc.Value - s.StartedUtc : TimeSpan.Zero;
            SessionsListBox.Items.Add($"{s.Title}  ({dur:mm\\:ss})");
        }
    }

    private void OnSessionSelected(object sender, SelectionChangedEventArgs e)
    {
        int idx = SessionsListBox.SelectedIndex;
        if (idx >= 0 && idx < _savedSessions.Count)
        {
            DisplaySession(_savedSessions[idx]);
        }
    }

    private void DisplaySession(SessionLogData session)
    {
        _currentPreview = session;
        PreviewSessionTitle.Text = session.Title;
        var dur = (session.EndedUtc ?? DateTime.UtcNow) - session.StartedUtc;
        PreviewSessionMeta.Text = $"{session.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  •  {dur:hh\\:mm\\:ss}  •  {session.ProfileName}";

        if (_chartEnabledMetricIds.Count == 0)
        {
            foreach (var m in session.Metrics.Take(4))
            {
                _chartEnabledMetricIds.Add(m.SensorId);
            }
        }

        RebuildSummaryRows(session);
        RefreshChart(session);
    }

    private void RebuildSummaryRows(SessionLogData session)
    {
        SummaryRowsPanel.Children.Clear();

        for (int i = 0; i < session.Metrics.Count; i++)
        {
            var m = session.Metrics[i];
            Color color = SeriesPalette[i % SeriesPalette.Length];

            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

            var cb = new CheckBox
            {
                Content = $"{m.Name} ({m.Unit})",
                IsChecked = _chartEnabledMetricIds.Contains(m.SensorId),
                Foreground = new SolidColorBrush(color),
                FontWeight = FontWeights.SemiBold
            };
            cb.Checked += (_, _) => { _chartEnabledMetricIds.Add(m.SensorId); RefreshChart(session); };
            cb.Unchecked += (_, _) => { _chartEnabledMetricIds.Remove(m.SensorId); RefreshChart(session); };
            Grid.SetColumn(cb, 0);

            var minTxt = MakeStatText($"Min: {m.Min:0.##}");
            Grid.SetColumn(minTxt, 1);

            var avgTxt = MakeStatText($"Avg: {m.Avg:0.##}");
            Grid.SetColumn(avgTxt, 2);

            var maxTxt = MakeStatText($"Max: {m.Max:0.##}");
            Grid.SetColumn(maxTxt, 3);

            var lowTxt = MakeStatText(m.OnePercentLow.HasValue ? $"1% Low: {m.OnePercentLow:0.#}" : $"{m.Samples.Count} pts");
            Grid.SetColumn(lowTxt, 4);

            row.Children.Add(cb);
            row.Children.Add(minTxt);
            row.Children.Add(avgTxt);
            row.Children.Add(maxTxt);
            row.Children.Add(lowTxt);
            SummaryRowsPanel.Children.Add(row);
        }
    }

    private void RefreshChart(SessionLogData session)
    {
        var series = new List<MultiSeriesChartControl.SeriesData>();
        for (int i = 0; i < session.Metrics.Count; i++)
        {
            var m = session.Metrics[i];
            if (!_chartEnabledMetricIds.Contains(m.SensorId)) continue;
            series.Add(new MultiSeriesChartControl.SeriesData(
                m.Name,
                m.Unit,
                SeriesPalette[i % SeriesPalette.Length],
                m.Samples));
        }
        SessionChart.SetSeries(series);
    }

    private TextBlock MakeStatText(string text) => new()
    {
        Text = text,
        Foreground = (Brush)FindResource("TextPrimaryBrush"),
        VerticalAlignment = VerticalAlignment.Center,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 12.5
    };

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (_currentPreview is null) return;
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"{_currentPreview.Id}.csv" };
        if (dlg.ShowDialog() == true) _app.Logger.ExportToCsv(_currentPreview, dlg.FileName);
    }

    private void OnExportJsonClick(object sender, RoutedEventArgs e)
    {
        if (_currentPreview is null) return;
        var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = $"{_currentPreview.Id}.json" };
        if (dlg.ShowDialog() == true) _app.Logger.ExportToJson(_currentPreview, dlg.FileName);
    }

    private void OnExportPngClick(object sender, RoutedEventArgs e)
    {
        if (_currentPreview is null) return;
        var dlg = new SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = $"{_currentPreview.Id}_chart.png" };
        if (dlg.ShowDialog() == true) SparklineChartControl.ExportElementToPng(SessionChart, dlg.FileName);
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _liveTimer.Stop();
        base.OnClosed(e);
    }
}
