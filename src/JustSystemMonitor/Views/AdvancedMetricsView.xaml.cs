using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using JustSystemMonitor.Models;
using JustSystemMonitor.Services;

namespace JustSystemMonitor.Views;

public partial class AdvancedMetricsView : UserControl
{
    private readonly App _app;
    private readonly List<SensorItem> _fanSensors = new();
    private readonly List<(string Id, string Label)> _tempOptions = new();
    private bool _populatingCombos;

    // Reaction test state
    private int _reactionState; // 0 = idle, 1 = waiting, 2 = ready!
    private long _reactionGoTicks;
    private int _reactionToken;
    private readonly List<double> _reactionHistoryMs = new();

    public AdvancedMetricsView(App app)
    {
        _app = app;
        InitializeComponent();
        RefreshLocalizedHeaders();
        LoadRamHistory();
    }

    public void RefreshLocalizedHeaders()
    {
        bool ru = _app.Loc.Language == AppLanguage.Russian;
        BtnFans.Content = _app.Loc["AdvFans"];
        BtnRam.Content = _app.Loc["AdvRam"];
        BtnSync.Content = _app.Loc["AdvSync"];
        BtnInput.Content = _app.Loc["AdvInput"];
        BtnPsu.Content = _app.Loc["AdvPsu"];
        RunRamBenchBtn.Content = _app.Loc["RunRamTest"];
        ResetCurveBtn.Content = ru ? "Сбросить кривую" : "Reset Curve";
        RamHardwareText.Text = _app.Monitor.RamSummary;
    }

    public void RefreshTelemetry()
    {
        if (Visibility != Visibility.Visible) return;

        EnsureCombosPopulated();

        if (SectionFans.Visibility == Visibility.Visible) UpdateFanSection();
        if (SectionSync.Visibility == Visibility.Visible) UpdateSyncSection();
        if (SectionInput.Visibility == Visibility.Visible) UpdateInputSection();
        if (SectionPsu.Visibility == Visibility.Visible) UpdatePsuSection();
    }

    private void OnSelectSection(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;

        SectionFans.Visibility = tag == "Fans" ? Visibility.Visible : Visibility.Collapsed;
        SectionRam.Visibility = tag == "Ram" ? Visibility.Visible : Visibility.Collapsed;
        SectionSync.Visibility = tag == "Sync" ? Visibility.Visible : Visibility.Collapsed;
        SectionInput.Visibility = tag == "Input" ? Visibility.Visible : Visibility.Collapsed;
        SectionPsu.Visibility = tag == "Psu" ? Visibility.Visible : Visibility.Collapsed;

        var normal = (Style)FindResource("MinimalButtonStyle");
        var accent = (Style)FindResource("AccentButtonStyle");
        BtnFans.Style = tag == "Fans" ? accent : normal;
        BtnRam.Style = tag == "Ram" ? accent : normal;
        BtnSync.Style = tag == "Sync" ? accent : normal;
        BtnInput.Style = tag == "Input" ? accent : normal;
        BtnPsu.Style = tag == "Psu" ? accent : normal;

        RefreshTelemetry();
    }

    private void OnCollapseSection(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string name && FindName(name) is UIElement el)
        {
            bool next = el.Visibility != Visibility.Visible;
            el.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
            b.Content = next ? "-" : "+";
        }
    }

    private void EnsureCombosPopulated()
    {
        var all = _app.Monitor.GetSensorsSnapshot();
        var fans = all.Where(s => s.Kind == SensorKind.FanRpm && s.IsAvailable).ToList();
        if (fans.Count == _fanSensors.Count && _tempOptions.Count > 0) return;

        _populatingCombos = true;
        _fanSensors.Clear();
        _fanSensors.AddRange(fans);

        FanCombo.Items.Clear();
        foreach (var f in _fanSensors) FanCombo.Items.Add($"{f.DisplayName} ({f.HardwareName})");
        if (FanCombo.Items.Count > 0 && FanCombo.SelectedIndex < 0) FanCombo.SelectedIndex = 0;

        _tempOptions.Clear();
        _tempOptions.Add(("AUTO_CPU", "CPU Package (Auto)"));
        _tempOptions.Add(("AUTO_GPU", "GPU Core (Auto)"));
        _tempOptions.Add(("MAX_CPU_GPU", "Max(CPU, GPU)"));
        foreach (var t in all.Where(s => s.Kind == SensorKind.Temperature && !s.Id.StartsWith("CPU_TEMP_PKG") && !s.Id.StartsWith("GPU_TEMP_CORE")))
        {
            _tempOptions.Add((t.Id, $"{t.DisplayName} ({t.HardwareName})"));
        }

        TempSourceCombo.Items.Clear();
        foreach (var opt in _tempOptions) TempSourceCombo.Items.Add(opt.Label);
        SyncSelectedTempSourceCombo();
        _populatingCombos = false;
    }

    private void SyncSelectedTempSourceCombo()
    {
        if (FanCombo.SelectedIndex < 0 || FanCombo.SelectedIndex >= _fanSensors.Count) return;
        var fan = _fanSensors[FanCombo.SelectedIndex];
        string bound = fan.Category == ComponentCategory.Gpu ? "AUTO_GPU" : _app.Monitor.GetTargetTempBinding(fan.Id);
        int idx = _tempOptions.FindIndex(x => x.Id == bound);
        TempSourceCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void OnFanSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingCombos) return;
        _populatingCombos = true;
        SyncSelectedTempSourceCombo();
        _populatingCombos = false;
        UpdateFanSection();
    }

    private void OnTempSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingCombos || FanCombo.SelectedIndex < 0 || TempSourceCombo.SelectedIndex < 0) return;
        var fan = _fanSensors[FanCombo.SelectedIndex];
        string targetId = _tempOptions[TempSourceCombo.SelectedIndex].Id;
        _app.Monitor.SetTargetTempBinding(fan.Id, targetId);
        UpdateFanSection();
    }

    private void OnResetCurveClick(object sender, RoutedEventArgs e)
    {
        if (FanCombo.SelectedIndex < 0 || FanCombo.SelectedIndex >= _fanSensors.Count) return;
        _app.Monitor.ClearFanCurve(_fanSensors[FanCombo.SelectedIndex].Id);
        UpdateFanSection();
    }

    private void UpdateFanSection()
    {
        if (FanCombo.SelectedIndex < 0 || FanCombo.SelectedIndex >= _fanSensors.Count)
        {
            FanStatusLine.Text = _app.Loc.Language == AppLanguage.Russian
                ? "Вентиляторы не обнаружены (проверьте права администратора / разъёмы)"
                : "No fan RPM sensors detected";
            return;
        }

        var fan = _fanSensors[FanCombo.SelectedIndex];
        var curve = _app.Monitor.GetFanCurve(fan.Id);
        double temp = ResolveDisplayTemp(fan);
        bool dynamic = curve.Count >= 3 && (curve.Max(p => p.Rpm) - curve.Min(p => p.Rpm)) > 80;
        string typeText = dynamic
            ? (_app.Loc.Language == AppLanguage.Russian ? "Активное управление (PWM/DC)" : "Active Dynamic Curve")
            : (_app.Loc.Language == AppLanguage.Russian ? "Статичный / ждёт разброс температур" : "Fixed / Waiting Temp Variance");

        FanStatusLine.Text = $"{fan.DisplayName}: {fan.CurrentValue:0} RPM  |  Temp: {temp:0.#} °C  |  {typeText}";

        Color accent = ThemeService.ParseColor(_app.Theme.CurrentTheme.AccentColor, "#F27A1A");
        FanCurveChart.UpdateCurve(curve, temp > 1 ? new FanCurvePoint(temp, fan.CurrentValue) : null, accent);
        FanTimeChart.UpdateFromRingBuffer(fan.History, "RPM", accent);
    }

    private double ResolveDisplayTemp(SensorItem fan)
    {
        if (TempSourceCombo.SelectedIndex < 0 || TempSourceCombo.SelectedIndex >= _tempOptions.Count) return 0;
        string id = _tempOptions[TempSourceCombo.SelectedIndex].Id;
        double cpu = _app.Monitor.Sensors.TryGetValue("CPU_TEMP_PKG", out var cs) ? cs.CurrentValue : 0;
        double gpu = _app.Monitor.Sensors.TryGetValue("GPU_TEMP_CORE", out var gs) ? gs.CurrentValue : 0;
        return id switch
        {
            "AUTO_CPU" => cpu,
            "AUTO_GPU" => gpu,
            "MAX_CPU_GPU" => Math.Max(cpu, gpu),
            _ => _app.Monitor.Sensors.TryGetValue(id, out var s) ? s.CurrentValue : cpu
        };
    }

    private async void OnRunRamBenchClick(object sender, RoutedEventArgs e)
    {
        RunRamBenchBtn.IsEnabled = false;
        RunRamBenchBtn.Content = _app.Loc.Language == AppLanguage.Russian ? "Тестирование..." : "Benchmarking...";
        try
        {
            var res = await _app.RamBench.RunBenchmarkAsync();
            ValL1.Text = $"{res.L1LatencyNs:0.0} ns";
            ValL2.Text = $"{res.L2LatencyNs:0.0} ns";
            ValL3.Text = $"{res.L3LatencyNs:0.0} ns";
            ValDram.Text = $"{res.DramLatencyNs:0.0} ns";
            ValReadGb.Text = $"{res.ReadBandwidthGBs:0.0} GB/s";
            ValWriteGb.Text = $"{res.WriteBandwidthGBs:0.0} GB/s";

            _app.Config.Settings.RamBenchmarkHistory.Insert(0, res);
            if (_app.Config.Settings.RamBenchmarkHistory.Count > 25)
                _app.Config.Settings.RamBenchmarkHistory.RemoveAt(25);
            _app.Config.SaveSettings();
            LoadRamHistory();
        }
        finally
        {
            RunRamBenchBtn.IsEnabled = true;
            RunRamBenchBtn.Content = _app.Loc["RunRamTest"];
        }
    }

    private void LoadRamHistory()
    {
        RamHistoryList.Items.Clear();
        foreach (var h in _app.Config.Settings.RamBenchmarkHistory)
        {
            RamHistoryList.Items.Add(
                $"{h.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  |  DRAM: {h.DramLatencyNs:0.0} ns  |  L1: {h.L1LatencyNs:0.0}  L2: {h.L2LatencyNs:0.0}  L3: {h.L3LatencyNs:0.0} ns  |  R: {h.ReadBandwidthGBs:0.0} W: {h.WriteBandwidthGBs:0.0} GB/s");
        }
        if (_app.Config.Settings.RamBenchmarkHistory.FirstOrDefault() is { } last)
        {
            ValL1.Text = $"{last.L1LatencyNs:0.0} ns";
            ValL2.Text = $"{last.L2LatencyNs:0.0} ns";
            ValL3.Text = $"{last.L3LatencyNs:0.0} ns";
            ValDram.Text = $"{last.DramLatencyNs:0.0} ns";
            ValReadGb.Text = $"{last.ReadBandwidthGBs:0.0} GB/s";
            ValWriteGb.Text = $"{last.WriteBandwidthGBs:0.0} GB/s";
        }
    }

    private void UpdateSyncSection()
    {
        MonitorsListPanel.Children.Clear();
        foreach (var m in _app.Monitor.Monitors)
        {
            string hdr = m.HdrEnabled ? "HDR ON" : "SDR";
            string pri = m.IsPrimary ? "[Primary] " : "";
            MonitorsListPanel.Children.Add(new TextBlock
            {
                Text = $"{pri}{m.FriendlyName} — {m.Width}x{m.Height} @ {m.RefreshRateHz:0.##} Hz (Max {m.MaxSupportedHz:0.##} Hz) • {m.BitsPerColor}-bit • {hdr}",
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                Margin = new Thickness(0, 1, 0, 2)
            });
        }

        var sync = _app.Monitor.LatestFrameSync;
        SyncFpsVal.Text = $"{sync.CurrentFps:0.#} FPS";
        SyncProcVal.Text = sync.ActiveProcessName + (sync.UsingEtwPresent ? " (DXGI ETW)" : " (DWM)");
        SyncLowVal.Text = $"{sync.OnePercentLowFps:0.#} / {sync.ZeroOnePercentLowFps:0.#}";
        SyncFtVal.Text = $"{sync.FrameTimeMs:0.##} / {sync.PresentLatencyMs:0.##} ms";
        SyncHzVal.Text = $"{sync.MonitorRefreshHz:0.##} Hz";
        SyncStateVal.Text = $"{sync.SyncStatus} (Miss: {sync.MissedOrDroppedFrames})";

        if (_app.Monitor.Sensors.TryGetValue("FPS_CUR", out var fpsSensor))
        {
            Color accent = ThemeService.ParseColor(_app.Theme.CurrentTheme.AccentColor, "#F27A1A");
            FpsSyncChart.UpdateFromRingBuffer(fpsSensor.History, "FPS", accent, 0, Math.Max(sync.MonitorRefreshHz * 1.25, 160), sync.MonitorRefreshHz);
        }
    }

    private void UpdateInputSection()
    {
        var inp = _app.Monitor.LatestInputLatency;
        MouseHzVal.Text = inp.MousePollingHz > 0 ? $"{inp.MousePollingHz:0} Hz" : "Move mouse";
        MousePeakVal.Text = $"Peak: {inp.PeakMousePollingHz:0} Hz ({inp.TotalMousePackets} pkts)";
        MouseJitterVal.Text = $"{inp.PollingJitterMs:0.###} ms";
        InputPresentVal.Text = $"{inp.InputToPresentMs:0.##} ms";
        InputTotalVal.Text = $"{inp.TotalPipelineEstimateMs:0.##} ms";

        BatteriesPanel.Children.Clear();
        if (_app.Monitor.LatestBatteries.Count == 0)
        {
            BatteriesPanel.Children.Add(new TextBlock
            {
                Text = _app.Loc.Language == AppLanguage.Russian
                    ? "Bluetooth / XInput устройства с батареей не найдены (прим.: 2.4 ГГц мыши без Bluetooth часто скрывают заряд в закрытых драйверах)."
                    : "No Bluetooth / XInput battery devices found (note: proprietary 2.4GHz dongles often hide battery in vendor-private protocols).",
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var b in _app.Monitor.LatestBatteries)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(new TextBlock { Text = $"{b.Name} ({b.Transport})", Width = 280, VerticalAlignment = VerticalAlignment.Center });
            var pb = new ProgressBar { Minimum = 0, Maximum = 100, Value = b.BatteryPercent, Width = 180, Height = 14, Margin = new Thickness(8, 0, 10, 0) };
            row.Children.Add(pb);
            row.Children.Add(new TextBlock { Text = $"{b.BatteryPercent}%", FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("AccentSecondaryBrush") });
            BatteriesPanel.Children.Add(row);
        }
    }

    private void UpdatePsuSection()
    {
        var psu = _app.Monitor.LatestPsu;
        PsuModeBadge.Text = psu.IsDirectUsbPsu
            ? $"USB Direct: {psu.PsuLabel}"
            : (_app.Loc.Language == AppLanguage.Russian ? $"Расчёт: {psu.PsuLabel}" : $"Estimated: {psu.PsuLabel}");
        PsuDcVal.Text = $"{psu.DcOutputWatts:0.#} W";
        PsuWallVal.Text = $"{psu.WallInputWatts:0.#} W";
        PsuEffVal.Text = $"{psu.EfficiencyPercent:0.#} %";
        PsuLossVal.Text = $"{psu.HeatLossWatts:0.#} W";
        PsuLoadVal.Text = $"{psu.LoadPercent:0.#} %";

        string r12 = psu.Rail12V.HasValue ? $"{psu.Rail12V:0.000}V" : "--";
        string r5 = psu.Rail5V.HasValue ? $"{psu.Rail5V:0.000}V" : "--";
        string r33 = psu.Rail33V.HasValue ? $"{psu.Rail33V:0.000}V" : "--";
        PsuRailsText.Text = $"Motherboard Rails  |  +12V: {r12}   •   +5V: {r5}   •   +3.3V: {r33}";
    }

    private async void OnReactionPadClick(object sender, RoutedEventArgs e)
    {
        if (_reactionState == 0)
        {
            _reactionState = 1;
            int myToken = ++_reactionToken;
            ReactionPadBtn.Background = new SolidColorBrush(Color.FromRgb(92, 34, 34));
            ReactionPadBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(165, 65, 65));
            ReactionPadBtn.Foreground = Brushes.White;
            ReactionPadBtn.Content = _app.Loc.Language == AppLanguage.Russian ? "Ждите оранжевый..." : "Wait for orange...";
            int delayMs = new Random().Next(1100, 2800);
            await Task.Delay(delayMs);
            if (_reactionState != 1 || _reactionToken != myToken) return;

            ReactionPadBtn.Background = new SolidColorBrush(Color.FromRgb(255, 122, 0));
            ReactionPadBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 200, 110));
            ReactionPadBtn.Foreground = new SolidColorBrush(Color.FromRgb(18, 19, 22));
            ReactionPadBtn.Content = _app.Loc.Language == AppLanguage.Russian ? "ЖМИ СЕЙЧАС!" : "CLICK NOW!";

            // Start timer right after WPF renders the orange flash
            await Dispatcher.InvokeAsync(() =>
            {
                if (_reactionState != 1 || _reactionToken != myToken) return;
                _reactionState = 2;
                _reactionGoTicks = Stopwatch.GetTimestamp();
            }, DispatcherPriority.Loaded);
        }
        else if (_reactionState == 1)
        {
            _reactionState = 0;
            _reactionToken++;
            ReactionPadBtn.Background = new SolidColorBrush(Color.FromRgb(37, 39, 43));
            ReactionPadBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(74, 79, 88));
            ReactionPadBtn.Foreground = Brushes.White;
            ReactionPadBtn.Content = _app.Loc.Language == AppLanguage.Russian ? "Слишком рано! Повторить" : "Too early! Retry";
        }
        else if (_reactionState == 2)
        {
            double ms = (Stopwatch.GetTimestamp() - _reactionGoTicks) * 1000.0 / Stopwatch.Frequency;
            _reactionState = 0;
            _reactionHistoryMs.Add(ms);
            if (_reactionHistoryMs.Count > 10) _reactionHistoryMs.RemoveAt(0);
            double best = _reactionHistoryMs.Min();
            double avg = _reactionHistoryMs.Average();

            ReactionPadBtn.Background = new SolidColorBrush(Color.FromRgb(37, 39, 43));
            ReactionPadBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(74, 79, 88));
            ReactionPadBtn.Foreground = Brushes.White;
            ReactionPadBtn.Content = $"{ms:0} ms — " + (_app.Loc.Language == AppLanguage.Russian ? "Ещё раз" : "Test Again");
            ReactionResultText.Text = _app.Loc.Language == AppLanguage.Russian
                ? $"Последний: {ms:0.1} мс  •  Лучший: {best:0.1} мс  •  Средний: {avg:0.1} мс  (кадр: {_app.Monitor.LatestInputLatency.InputToPresentMs:0.##} мс)"
                : $"Last: {ms:0.1} ms  •  Best: {best:0.1} ms  •  Avg: {avg:0.1} ms  (Input-to-Present: {_app.Monitor.LatestInputLatency.InputToPresentMs:0.##} ms)";
        }
    }
}
