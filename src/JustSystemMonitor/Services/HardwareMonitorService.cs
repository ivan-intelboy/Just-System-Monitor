using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using JustSystemMonitor.Models;
using LibreHardwareMonitor.Hardware;

namespace JustSystemMonitor.Services;

/// <summary>
/// Central low-overhead telemetry engine collecting CPU, GPU, RAM, Motherboard/SuperIO,
/// Fans + Temp<->RPM curves, Storage speeds/SMART, USB/Estimated PSU, Frame Sync, Input Lag, and Battery data.
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (IHardware sub in hardware.SubHardware) sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    private readonly ConfigService _config;
    private readonly DisplayAndSyncService _displaySync;
    private readonly InputAndBatteryService _inputBattery;
    private readonly SessionLoggerService _sessionLogger;

    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly ConcurrentDictionary<string, SensorItem> _sensors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<FanCurvePoint>> _fanCurves = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _snapshotLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _tickCounter;

    // Storage perf counters
    private PerformanceCounter? _diskReadCounter;
    private PerformanceCounter? _diskWriteCounter;
    private PerformanceCounter? _diskIopsCounter;
    private PerformanceCounter? _diskLatencyCounter;

    // Self resource tracking
    private readonly Process _selfProcess = Process.GetCurrentProcess();
    private TimeSpan _prevCpuTime = TimeSpan.Zero;
    private long _prevCpuStampTicks;

    // Cached static hardware info
    public string CpuSummary { get; private set; } = "Detecting CPU...";
    public string GpuSummary { get; private set; } = "Detecting GPU...";
    public string MotherboardSummary { get; private set; } = "Detecting Motherboard...";
    public string RamSummary { get; private set; } = "Detecting RAM...";
    public string BiosSummary { get; private set; } = string.Empty;

    public List<MonitorDisplayInfo> Monitors { get; private set; } = new();
    public FrameSyncSnapshot LatestFrameSync { get; private set; } = new();
    public InputLatencySnapshot LatestInputLatency { get; private set; } = new();
    public PsuPowerSnapshot LatestPsu { get; private set; } = new();
    public List<PeripheralBatteryInfo> LatestBatteries { get; private set; } = new();

    public event Action? TelemetryUpdated;

    public HardwareMonitorService(
        ConfigService config,
        DisplayAndSyncService displaySync,
        InputAndBatteryService inputBattery,
        SessionLoggerService sessionLogger)
    {
        _config = config;
        _displaySync = displaySync;
        _inputBattery = inputBattery;
        _sessionLogger = sessionLogger;

        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = true,
            IsStorageEnabled = true,
            IsNetworkEnabled = true,
            IsPsuEnabled = true,
            IsBatteryEnabled = true
        };
    }

    public IReadOnlyDictionary<string, SensorItem> Sensors => _sensors;

    public List<SensorItem> GetSensorsSnapshot()
    {
        lock (_snapshotLock)
        {
            return _sensors.Values.OrderBy(s => s.Category).ThenBy(s => s.Kind).ThenBy(s => s.DisplayName).ToList();
        }
    }

    public List<FanCurvePoint> GetFanCurve(string fanSensorId)
    {
        if (_fanCurves.TryGetValue(fanSensorId, out var list))
        {
            lock (list) return new List<FanCurvePoint>(list);
        }
        return new List<FanCurvePoint>();
    }

    public void ClearFanCurve(string fanSensorId)
    {
        if (_fanCurves.TryGetValue(fanSensorId, out var list))
        {
            lock (list) list.Clear();
        }
    }

    public void Start()
    {
        if (_loopTask is not null) return;

        try { _computer.Open(); } catch { }
        InitializeStandardSyntheticSensors();
        InitDiskCounters();
        Monitors = _displaySync.GetConnectedMonitors();
        Task.Run(LoadWmiHardwareSummary);

        // Initial immediate scan so UI is populated right away
        PollOnce(DateTime.UtcNow, pollSlowGroups: true);

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var profile = _config.ActiveProfile;
            int dashMs = Math.Clamp((int)(profile.DashboardGraphIntervalSec * 1000), 150, 5000);
            int intervalMs = profile.Overlay.Enabled
                ? Math.Min(dashMs, Math.Clamp(profile.Overlay.SensorPollIntervalMs, 150, 5000))
                : dashMs;
            try
            {
                await Task.Delay(intervalMs, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            _tickCounter++;
            bool pollSlow = (_tickCounter % 4) == 0;
            PollOnce(DateTime.UtcNow, pollSlow);
        }
    }

    private void PollOnce(DateTime utcNow, bool pollSlowGroups)
    {
        try
        {
            foreach (IHardware hw in _computer.Hardware)
            {
                if (!pollSlowGroups && hw.HardwareType is HardwareType.Storage or HardwareType.Network or HardwareType.Battery)
                {
                    continue;
                }
                hw.Accept(_visitor);
            }
        }
        catch
        {
            // Keep running even if an individual sensor driver fails briefly
        }

        lock (_snapshotLock)
        {
            HarvestLibreHardwareSensors(utcNow);
            EnsureFallbackMetrics(utcNow);
            UpdateDiskTelemetry(utcNow);
            UpdateDisplayAndInputTelemetry(utcNow);
            UpdatePsuTelemetry(utcNow);
            UpdateSelfResourceTelemetry(utcNow);
            if (pollSlowGroups)
            {
                LatestBatteries = _inputBattery.ReadPeripheralBatteries();
                UpdateBatterySensors(utcNow);
            }
            UpdateFanCurves();
        }

        _sessionLogger.RecordTick(_sensors, utcNow);
        TelemetryUpdated?.Invoke();
    }

    private void HarvestLibreHardwareSensors(DateTime utcNow)
    {
        foreach (IHardware hw in _computer.Hardware)
        {
            HarvestHardwareNode(hw, hw.HardwareType, hw.Name, utcNow);
        }
    }

    private void HarvestHardwareNode(IHardware hw, HardwareType rootType, string rootName, DateTime utcNow)
    {
        foreach (ISensor sensor in hw.Sensors)
        {
            if (!sensor.Value.HasValue) continue;
            float rawVal = sensor.Value.Value;
            if (float.IsNaN(rawVal) || float.IsInfinity(rawVal)) continue;

            var (cat, kind, unit, gMin, gMax) = MapSensorDescriptor(rootType, sensor.SensorType, sensor.Name, rawVal);
            string id = sensor.Identifier.ToString();
            string friendly = ResolveSensorName(id, sensor.Name, hw.Name);

            double val = rawVal;
            // Convert LibreHardwareMonitor GPU/CPU Memory MB -> GB for cleaner overview where needed
            if (sensor.SensorType == SensorType.SmallData && sensor.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) && val > 256)
            {
                // Keep raw MB as well? Let's keep GB for DataSize above 512MB for VRAM if needed, or keep MB as reported
            }

            var item = GetOrCreateSensor(id, rootName, friendly, cat, kind, unit, gMin, gMax);
            item.UpdateSample(val, utcNow, recordHistory: true);

            // Mirror key standardized aliases so default profiles & Beta1 formulas work seamlessly
            MirrorStandardAlias(rootType, sensor, val, utcNow);
        }

        foreach (IHardware sub in hw.SubHardware)
        {
            HarvestHardwareNode(sub, rootType, rootName, utcNow);
        }
    }

    private void MirrorStandardAlias(HardwareType rootType, ISensor s, double val, DateTime utcNow)
    {
        if (rootType == HardwareType.Cpu)
        {
            if (s.SensorType == SensorType.Temperature && (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Core Max", StringComparison.OrdinalIgnoreCase)))
                UpdateSynthetic("CPU_TEMP_PKG", val, utcNow);
            else if (s.SensorType == SensorType.Load && s.Name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("CPU_LOAD_TOTAL", val, utcNow);
            else if (s.SensorType == SensorType.Power && s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("CPU_POWER_PKG", val, utcNow);
            else if (s.SensorType == SensorType.Clock && s.Name.Contains("Core #1", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("CPU_CLOCK_MAIN", val, utcNow);
        }
        else if (rootType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel)
        {
            if (s.SensorType == SensorType.Temperature && s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("GPU_TEMP_CORE", val, utcNow);
            else if (s.SensorType == SensorType.Temperature && s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("GPU_TEMP_HOTSPOT", val, utcNow);
            else if (s.SensorType == SensorType.Load && s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("GPU_LOAD_CORE", val, utcNow);
            else if (s.SensorType == SensorType.Power && (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Board", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)))
                UpdateSynthetic("GPU_POWER", val, utcNow);
            else if (s.SensorType == SensorType.SmallData &&
                     (s.Name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase) ||
                      s.Name.Equals("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase)))
            {
                UpdateSynthetic("GPU_VRAM_USED", val > 64 ? val / 1024.0 : val, utcNow);
            }
        }
        else if (rootType == HardwareType.Memory)
        {
            if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("RAM_USED_GB", val, utcNow);
            else if (s.SensorType == SensorType.Load && s.Name.Equals("Memory", StringComparison.OrdinalIgnoreCase))
                UpdateSynthetic("RAM_LOAD_PCT", val, utcNow);
        }
    }

    private void UpdateDiskTelemetry(DateTime utcNow)
    {
        try
        {
            if (_diskReadCounter is not null && _diskWriteCounter is not null)
            {
                double readMb = _diskReadCounter.NextValue() / (1024.0 * 1024.0);
                double writeMb = _diskWriteCounter.NextValue() / (1024.0 * 1024.0);
                double iops = _diskIopsCounter?.NextValue() ?? 0;
                double latMs = (_diskLatencyCounter?.NextValue() ?? 0) * 1000.0;

                UpdateSynthetic("SSD_READ_MBS", readMb, utcNow);
                UpdateSynthetic("SSD_WRITE_MBS", writeMb, utcNow);
                UpdateSynthetic("SSD_IOPS", iops, utcNow);
                UpdateSynthetic("SSD_LATENCY_MS", latMs, utcNow);
            }
        }
        catch
        {
        }
    }

    private void UpdateDisplayAndInputTelemetry(DateTime utcNow)
    {
        double primaryHz = Monitors.FirstOrDefault(m => m.IsPrimary)?.RefreshRateHz ?? 60;
        LatestFrameSync = _displaySync.GetFrameSyncSnapshot(primaryHz);
        LatestInputLatency = _inputBattery.GetInputSnapshot(LatestFrameSync, _displaySync.LastFramePresentTicks);

        UpdateSynthetic("FPS_CUR", LatestFrameSync.CurrentFps, utcNow);
        UpdateSynthetic("FPS_1PCT_LOW", LatestFrameSync.OnePercentLowFps, utcNow);
        UpdateSynthetic("FRAMETIME_MS", LatestFrameSync.FrameTimeMs, utcNow);
        UpdateSynthetic("MONITOR_HZ", LatestFrameSync.MonitorRefreshHz, utcNow);
        UpdateSynthetic("MOUSE_POLL_HZ", LatestInputLatency.MousePollingHz, utcNow);
        UpdateSynthetic("INPUT_LAG_MS", LatestInputLatency.TotalPipelineEstimateMs, utcNow);
    }

    private void UpdatePsuTelemetry(DateTime utcNow)
    {
        // Check if any real USB PSU exists in LibreHardwareMonitor
        var usbPsuSensor = _sensors.Values.FirstOrDefault(s => s.Category == ComponentCategory.Psu && !s.Id.StartsWith("PSU_EST_"));
        if (usbPsuSensor is not null)
        {
            double outW = FindSensorValue(ComponentCategory.Psu, SensorKind.Power, "Output") ?? 0;
            double inW = FindSensorValue(ComponentCategory.Psu, SensorKind.Power, "Input") ?? outW;
            double eff = inW > 1 ? Math.Clamp(outW / inW * 100.0, 1, 99) : 90;
            double temp = FindSensorValue(ComponentCategory.Psu, SensorKind.Temperature, "") ?? 0;
            double fan = FindSensorValue(ComponentCategory.Psu, SensorKind.FanRpm, "") ?? 0;

            LatestPsu = new PsuPowerSnapshot
            {
                IsDirectUsbPsu = true,
                PsuLabel = usbPsuSensor.HardwareName,
                DcOutputWatts = Math.Round(outW, 1),
                WallInputWatts = Math.Round(inW, 1),
                EfficiencyPercent = Math.Round(eff, 1),
                HeatLossWatts = Math.Round(Math.Max(0, inW - outW), 1),
                LoadPercent = Math.Round(outW / Math.Max(1, _config.Settings.Psu.RatedWattage) * 100.0, 1),
                PsuTemperatureC = temp > 0 ? temp : null,
                PsuFanRpm = fan > 0 ? fan : null
            };
            return;
        }

        // Standard PSU: compute DC draw from real CPU + GPU power + platform baseline
        double cpuW = _sensors.TryGetValue("CPU_POWER_PKG", out var cp) ? cp.CurrentValue : 15;
        double gpuW = _sensors.TryGetValue("GPU_POWER", out var gp) ? gp.CurrentValue : 20;
        var psuCfg = _config.Settings.Psu;

        double dcW = Math.Max(10, cpuW + gpuW + psuCfg.BasePlatformOverheadWatts);
        double loadPct = Math.Clamp(dcW / Math.Max(100, psuCfg.RatedWattage) * 100.0, 1, 120);
        double effPct = Estimate80PlusEfficiency(psuCfg.Certification, loadPct);
        double wallW = dcW / (effPct / 100.0);
        double lossW = wallW - dcW;

        double? v12 = FindRailVoltage("12V", "+12V");
        double? v5 = FindRailVoltage("5V", "+5V");
        double? v33 = FindRailVoltage("3.3V", "+3.3V", "3V");

        LatestPsu = new PsuPowerSnapshot
        {
            IsDirectUsbPsu = false,
            PsuLabel = $"{psuCfg.RatedWattage}W ({psuCfg.Certification})",
            DcOutputWatts = Math.Round(dcW, 1),
            WallInputWatts = Math.Round(wallW, 1),
            EfficiencyPercent = Math.Round(effPct, 1),
            HeatLossWatts = Math.Round(lossW, 1),
            LoadPercent = Math.Round(loadPct, 1),
            Rail12V = v12,
            Rail5V = v5,
            Rail33V = v33
        };

        UpdateSynthetic("PSU_EST_DC_W", LatestPsu.DcOutputWatts, utcNow);
        UpdateSynthetic("PSU_EST_WALL_W", LatestPsu.WallInputWatts, utcNow);
        UpdateSynthetic("PSU_EST_EFF_PCT", LatestPsu.EfficiencyPercent, utcNow);
        UpdateSynthetic("PSU_EST_LOSS_W", LatestPsu.HeatLossWatts, utcNow);
    }

    private void UpdateSelfResourceTelemetry(DateTime utcNow)
    {
        try
        {
            _selfProcess.Refresh();
            long nowTicks = Stopwatch.GetTimestamp();
            TimeSpan curCpu = _selfProcess.TotalProcessorTime;
            if (_prevCpuStampTicks > 0 && nowTicks > _prevCpuStampTicks)
            {
                double elapsedMs = (nowTicks - _prevCpuStampTicks) * 1000.0 / Stopwatch.Frequency;
                double cpuDeltaMs = (curCpu - _prevCpuTime).TotalMilliseconds;
                double pct = Math.Clamp(cpuDeltaMs / (elapsedMs * Environment.ProcessorCount) * 100.0, 0, 100);
                UpdateSynthetic("APP_CPU_PCT", pct, utcNow);
            }
            _prevCpuTime = curCpu;
            _prevCpuStampTicks = nowTicks;

            double ramMb = _selfProcess.WorkingSet64 / (1024.0 * 1024.0);
            UpdateSynthetic("APP_RAM_MB", ramMb, utcNow);
        }
        catch
        {
        }
    }

    private void UpdateBatterySensors(DateTime utcNow)
    {
        for (int i = 0; i < LatestBatteries.Count; i++)
        {
            var b = LatestBatteries[i];
            var item = GetOrCreateSensor($"DEV_BAT_{i}", b.Transport, $"{b.Name} Battery", ComponentCategory.PeripheralsNet, SensorKind.Percent, "%", 0, 100);
            item.UpdateSample(b.BatteryPercent, utcNow, recordHistory: true);
        }
    }

    private void UpdateFanCurves()
    {
        double cpuTemp = _sensors.TryGetValue("CPU_TEMP_PKG", out var ct) ? ct.CurrentValue : 0;
        double gpuTemp = _sensors.TryGetValue("GPU_TEMP_CORE", out var gt) ? gt.CurrentValue : 0;

        foreach (var fan in _sensors.Values.Where(s => s.Kind == SensorKind.FanRpm && s.IsAvailable))
        {
            double temp = ResolveBoundTemperature(fan, cpuTemp, gpuTemp);
            if (temp <= 1) continue;

            var curve = _fanCurves.GetOrAdd(fan.Id, _ => new List<FanCurvePoint>(256));
            lock (curve)
            {
                // Avoid flooding identical points unless RPM changed noticeably or temperature shifted >= 0.8°C
                if (curve.Count == 0 ||
                    Math.Abs(curve[^1].TemperatureC - temp) >= 0.8 ||
                    Math.Abs(curve[^1].Rpm - fan.CurrentValue) >= 35)
                {
                    if (curve.Count >= 400) curve.RemoveAt(0);
                    curve.Add(new FanCurvePoint(Math.Round(temp, 1), Math.Round(fan.CurrentValue, 0)));
                }
            }
        }
    }

    public string GetTargetTempBinding(string fanSensorId)
    {
        var binding = _config.Settings.FanBindings.FirstOrDefault(b => b.FanSensorId == fanSensorId);
        return binding?.TargetTemperatureSensorId ?? "AUTO_CPU";
    }

    public void SetTargetTempBinding(string fanSensorId, string targetTempId)
    {
        var existing = _config.Settings.FanBindings.FirstOrDefault(b => b.FanSensorId == fanSensorId);
        if (existing is null)
        {
            _config.Settings.FanBindings.Add(new FanSourceBinding { FanSensorId = fanSensorId, TargetTemperatureSensorId = targetTempId });
        }
        else
        {
            existing.TargetTemperatureSensorId = targetTempId;
        }
        _config.SaveSettings();
        ClearFanCurve(fanSensorId);
    }

    private double ResolveBoundTemperature(SensorItem fan, double cpuTemp, double gpuTemp)
    {
        if (fan.Category == ComponentCategory.Gpu) return gpuTemp > 1 ? gpuTemp : cpuTemp;

        string targetId = GetTargetTempBinding(fan.Id);
        return targetId switch
        {
            "AUTO_CPU" => cpuTemp,
            "AUTO_GPU" => gpuTemp,
            "MAX_CPU_GPU" => Math.Max(cpuTemp, gpuTemp),
            _ => _sensors.TryGetValue(targetId, out var ts) ? ts.CurrentValue : cpuTemp
        };
    }

    private void EnsureFallbackMetrics(DateTime utcNow)
    {
        // Compute VRAM Used from Total - Free if dedicated used wasn't emitted directly
        if (_sensors.TryGetValue("GPU_VRAM_USED", out var vramS) && !vramS.IsAvailable)
        {
            var tot = _sensors.Values.FirstOrDefault(s => s.Category == ComponentCategory.Gpu && s.RawName.Contains("Dedicated Memory Total", StringComparison.OrdinalIgnoreCase));
            var free = _sensors.Values.FirstOrDefault(s => s.Category == ComponentCategory.Gpu && s.RawName.Contains("Dedicated Memory Free", StringComparison.OrdinalIgnoreCase));
            if (tot is not null && free is not null && tot.CurrentValue > 0)
            {
                double usedGb = Math.Max(0, (tot.CurrentValue - free.CurrentValue) / 1024.0);
                UpdateSynthetic("GPU_VRAM_USED", usedGb, utcNow);
            }
        }

        // Compute effective CPU clock from Windows Processor Performance counter if MSR clock is blocked
        if (_sensors.TryGetValue("CPU_CLOCK_MAIN", out var clkS) && !clkS.IsAvailable && _cpuBaseMhz > 0 && _cpuPerfCounter is not null)
        {
            try
            {
                double pct = _cpuPerfCounter.NextValue();
                if (pct > 5) UpdateSynthetic("CPU_CLOCK_MAIN", _cpuBaseMhz * (pct / 100.0), utcNow);
            }
            catch { }
        }
    }

    private PerformanceCounter? _cpuPerfCounter;
    private double _cpuBaseMhz;

    private void InitializeStandardSyntheticSensors()
    {
        GetOrCreateSensor("CPU_TEMP_PKG", "CPU", "CPU Package Temp", ComponentCategory.Cpu, SensorKind.Temperature, "°C", 20, 100, available: false);
        GetOrCreateSensor("CPU_LOAD_TOTAL", "CPU", "CPU Total Load", ComponentCategory.Cpu, SensorKind.Load, "%", 0, 100, available: false);
        GetOrCreateSensor("CPU_POWER_PKG", "CPU", "CPU Package Power", ComponentCategory.Cpu, SensorKind.Power, "W", 0, 150, available: false);
        GetOrCreateSensor("CPU_CLOCK_MAIN", "CPU", "CPU Core Clock", ComponentCategory.Cpu, SensorKind.Clock, "MHz", 400, 5200, available: false);

        GetOrCreateSensor("GPU_TEMP_CORE", "GPU", "GPU Core Temp", ComponentCategory.Gpu, SensorKind.Temperature, "°C", 20, 100, available: false);
        GetOrCreateSensor("GPU_TEMP_HOTSPOT", "GPU", "GPU Hot Spot Temp", ComponentCategory.Gpu, SensorKind.Temperature, "°C", 20, 110, available: false);
        GetOrCreateSensor("GPU_LOAD_CORE", "GPU", "GPU Core Load", ComponentCategory.Gpu, SensorKind.Load, "%", 0, 100, available: false);
        GetOrCreateSensor("GPU_POWER", "GPU", "GPU Power Draw", ComponentCategory.Gpu, SensorKind.Power, "W", 0, 220, available: false);
        GetOrCreateSensor("GPU_VRAM_USED", "GPU", "VRAM Used", ComponentCategory.Gpu, SensorKind.DataSize, "GB", 0, 8, available: false);

        GetOrCreateSensor("RAM_USED_GB", "RAM", "RAM Used", ComponentCategory.Ram, SensorKind.DataSize, "GB", 0, 16, available: false);
        GetOrCreateSensor("RAM_LOAD_PCT", "RAM", "RAM Load", ComponentCategory.Ram, SensorKind.Load, "%", 0, 100, available: false);

        GetOrCreateSensor("SSD_READ_MBS", "Storage", "Disk Read Speed", ComponentCategory.Storage, SensorKind.Throughput, "MB/s", 0, 3500);
        GetOrCreateSensor("SSD_WRITE_MBS", "Storage", "Disk Write Speed", ComponentCategory.Storage, SensorKind.Throughput, "MB/s", 0, 3500);
        GetOrCreateSensor("SSD_IOPS", "Storage", "Disk IOPS", ComponentCategory.Storage, SensorKind.Count, "IOPS", 0, 10000);
        GetOrCreateSensor("SSD_LATENCY_MS", "Storage", "Disk Latency", ComponentCategory.Storage, SensorKind.Latency, "ms", 0, 25);

        GetOrCreateSensor("FPS_CUR", "Display", "FPS", ComponentCategory.MonitorFps, SensorKind.FrequencyHz, "FPS", 0, 240);
        GetOrCreateSensor("FPS_1PCT_LOW", "Display", "1% Low FPS", ComponentCategory.MonitorFps, SensorKind.FrequencyHz, "FPS", 0, 240);
        GetOrCreateSensor("FRAMETIME_MS", "Display", "Frametime", ComponentCategory.MonitorFps, SensorKind.Latency, "ms", 0, 50);
        GetOrCreateSensor("MONITOR_HZ", "Display", "Monitor Refresh Rate", ComponentCategory.MonitorFps, SensorKind.FrequencyHz, "Hz", 30, 240);

        GetOrCreateSensor("MOUSE_POLL_HZ", "Peripherals", "Mouse Polling Rate", ComponentCategory.PeripheralsNet, SensorKind.FrequencyHz, "Hz", 0, 2000);
        GetOrCreateSensor("INPUT_LAG_MS", "Peripherals", "Input-to-Present Latency", ComponentCategory.PeripheralsNet, SensorKind.Latency, "ms", 0, 40);

        GetOrCreateSensor("PSU_EST_DC_W", "PSU", "PSU DC Load (Est.)", ComponentCategory.Psu, SensorKind.Power, "W", 0, 650);
        GetOrCreateSensor("PSU_EST_WALL_W", "PSU", "PSU Wall Draw (Est.)", ComponentCategory.Psu, SensorKind.Power, "W", 0, 750);
        GetOrCreateSensor("PSU_EST_EFF_PCT", "PSU", "PSU Efficiency (Est.)", ComponentCategory.Psu, SensorKind.Percent, "%", 70, 96);
        GetOrCreateSensor("PSU_EST_LOSS_W", "PSU", "PSU Heat Loss (Est.)", ComponentCategory.Psu, SensorKind.Power, "W", 0, 120);

        GetOrCreateSensor("APP_CPU_PCT", "JustSystemMonitor", "App CPU Overhead", ComponentCategory.PeripheralsNet, SensorKind.Load, "%", 0, 10);
        GetOrCreateSensor("APP_RAM_MB", "JustSystemMonitor", "App RAM Usage", ComponentCategory.PeripheralsNet, SensorKind.DataSize, "MB", 0, 512);
    }

    private void UpdateSynthetic(string id, double value, DateTime utcNow)
    {
        if (_sensors.TryGetValue(id, out var s))
        {
            s.IsAvailable = true;
            s.UpdateSample(value, utcNow, recordHistory: true);
        }
    }

    private SensorItem GetOrCreateSensor(string id, string hwName, string displayName, ComponentCategory cat, SensorKind kind, string unit, double gMin, double gMax, bool available = true)
    {
        return _sensors.GetOrAdd(id, _ => new SensorItem(id, hwName, displayName, cat, kind, unit, gMin, gMax) { IsAvailable = available });
    }

    private string ResolveSensorName(string id, string rawName, string hwName)
    {
        if (_config.Settings.CustomSensorNames.TryGetValue(id, out string? custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;

        // Friendly naming hints for SuperIO boards (including MAXSUN B660M IT8613)
        if (hwName.Contains("IT8613", StringComparison.OrdinalIgnoreCase) && rawName.StartsWith("Fan #", StringComparison.OrdinalIgnoreCase))
        {
            return rawName switch
            {
                "Fan #1" => "CPU / System Fan #1",
                "Fan #2" => "Case Fan #2",
                "Fan #3" => "Case Fan #3",
                _ => rawName
            };
        }

        return rawName;
    }

    public void RenameSensor(string sensorId, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        _config.Settings.CustomSensorNames[sensorId] = newName.Trim();
        _config.SaveSettings();
        if (_sensors.TryGetValue(sensorId, out var s))
        {
            s.DisplayName = newName.Trim();
        }
    }

    private static (ComponentCategory, SensorKind, string, double, double) MapSensorDescriptor(HardwareType hw, SensorType st, string name, float val)
    {
        ComponentCategory cat = hw switch
        {
            HardwareType.Cpu => ComponentCategory.Cpu,
            HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel => ComponentCategory.Gpu,
            HardwareType.Memory => ComponentCategory.Ram,
            HardwareType.Storage => ComponentCategory.Storage,
            HardwareType.Psu => ComponentCategory.Psu,
            HardwareType.Cooler => ComponentCategory.Cooling,
            HardwareType.Network or HardwareType.Battery => ComponentCategory.PeripheralsNet,
            HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController =>
                st is SensorType.Fan or SensorType.Control ? ComponentCategory.Cooling : ComponentCategory.Motherboard,
            _ => ComponentCategory.Motherboard
        };

        return st switch
        {
            SensorType.Temperature => (cat, SensorKind.Temperature, "°C", 20, 105),
            SensorType.Load => (cat, SensorKind.Load, "%", 0, 100),
            SensorType.Clock => (cat, SensorKind.Clock, "MHz", 0, Math.Max(3000, val * 1.2)),
            SensorType.Power => (cat, SensorKind.Power, "W", 0, Math.Max(150, val * 1.3)),
            SensorType.Voltage => (cat, SensorKind.Voltage, "V", 0, val > 6 ? 14 : 5),
            SensorType.Fan => (cat, SensorKind.FanRpm, "RPM", 0, 3500),
            SensorType.Control => (cat, SensorKind.FanPercent, "%", 0, 100),
            SensorType.Data => (cat, SensorKind.DataSize, "GB", 0, Math.Max(16, val * 1.5)),
            SensorType.SmallData => (cat, SensorKind.DataSize, "MB", 0, Math.Max(1024, val * 1.3)),
            SensorType.Throughput => (cat, SensorKind.Throughput, "B/s", 0, Math.Max(1_000_000, val * 1.3)),
            SensorType.Current => (cat, SensorKind.Current, "A", 0, 50),
            _ => (cat, SensorKind.Count, "", 0, Math.Max(100, val * 1.2))
        };
    }

    private double? FindSensorValue(ComponentCategory cat, SensorKind kind, string contains)
    {
        var match = _sensors.Values.FirstOrDefault(s =>
            s.Category == cat && s.Kind == kind &&
            (string.IsNullOrEmpty(contains) || s.DisplayName.Contains(contains, StringComparison.OrdinalIgnoreCase)));
        return match?.CurrentValue;
    }

    private double? FindRailVoltage(params string[] keywords)
    {
        foreach (var s in _sensors.Values.Where(x => x.Category == ComponentCategory.Motherboard && x.Kind == SensorKind.Voltage))
        {
            foreach (string kw in keywords)
            {
                if (s.RawName.Contains(kw, StringComparison.OrdinalIgnoreCase) || s.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return Math.Round(s.CurrentValue, 3);
            }
        }
        return null;
    }

    private static double Estimate80PlusEfficiency(PsuCertification cert, double loadPct)
    {
        // Standard 80+ efficiency bell curve peaked around ~50% load
        (double eff20, double eff50, double eff100) = cert switch
        {
            PsuCertification.Standard80Plus => (80, 82, 80),
            PsuCertification.Bronze => (82, 85, 82),
            PsuCertification.Silver => (85, 88, 85),
            PsuCertification.Gold => (87, 90, 87),
            PsuCertification.Platinum => (90, 92, 89),
            PsuCertification.Titanium => (92, 94, 90),
            _ => (82, 85, 82)
        };

        double x = Math.Clamp(loadPct, 5, 100);
        if (x < 20) return eff20 - (20 - x) * 0.45;
        if (x <= 50) return eff20 + (x - 20) / 30.0 * (eff50 - eff20);
        return eff50 - (x - 50) / 50.0 * (eff50 - eff100);
    }

    private void InitDiskCounters()
    {
        try
        {
            _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
            _diskIopsCounter = new PerformanceCounter("PhysicalDisk", "Disk Transfers/sec", "_Total");
            _diskLatencyCounter = new PerformanceCounter("PhysicalDisk", "Avg. Disk sec/Transfer", "_Total");
            _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
            _cpuPerfCounter.NextValue();
            _diskReadCounter.NextValue();
            _diskWriteCounter.NextValue();
        }
        catch
        {
            // Optional fallback if performance counters disabled
        }
    }

    private void LoadWmiHardwareSummary()
    {
        try
        {
            using (var s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
            {
                foreach (var obj in s.Get())
                {
                    CpuSummary = $"{obj["Name"]?.ToString()?.Trim()} ({obj["NumberOfCores"]}C/{obj["NumberOfLogicalProcessors"]}T)";
                    _cpuBaseMhz = Convert.ToDouble(obj["MaxClockSpeed"] ?? 0);
                    break;
                }
            }

            using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
            {
                foreach (var obj in s.Get())
                {
                    MotherboardSummary = $"{obj["Manufacturer"]} {obj["Product"]}".Trim();
                    break;
                }
            }

            using (var s = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
            {
                foreach (var obj in s.Get())
                {
                    BiosSummary = $"BIOS {obj["SMBIOSBIOSVersion"]}";
                    break;
                }
            }

            using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
            {
                var gpus = new List<string>();
                foreach (var obj in s.Get())
                {
                    string? name = obj["Name"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(name)) gpus.Add(name.Trim());
                }
                if (gpus.Count > 0) GpuSummary = string.Join(" / ", gpus);
            }

            using (var s = new ManagementObjectSearcher("SELECT Capacity, Speed, Manufacturer, PartNumber FROM Win32_PhysicalMemory"))
            {
                long totalBytes = 0;
                int modules = 0;
                uint speed = 0;
                foreach (var obj in s.Get())
                {
                    totalBytes += Convert.ToInt64(obj["Capacity"] ?? 0);
                    speed = Math.Max(speed, Convert.ToUInt32(obj["Speed"] ?? 0));
                    modules++;
                }
                double gb = totalBytes / (1024.0 * 1024.0 * 1024.0);
                RamSummary = $"{gb:0.#} GB ({modules}x) @ {speed} MT/s";
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _computer.Close(); } catch { }
        _diskReadCounter?.Dispose();
        _diskWriteCounter?.Dispose();
        _diskIopsCounter?.Dispose();
        _diskLatencyCounter?.Dispose();
        _cpuPerfCounter?.Dispose();
    }
}
