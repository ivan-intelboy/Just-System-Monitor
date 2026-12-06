using System;
using System.Collections.Generic;

namespace JustSystemMonitor.Models;

/// <summary>
/// Captured point on a Temperature <-> Fan Speed curve.
/// </summary>
public readonly record struct FanCurvePoint(double TemperatureC, double Rpm);

/// <summary>
/// Result of the built-in pointer-chasing RAM & CPU cache latency microbenchmark.
/// </summary>
public sealed class RamLatencyResult
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public double L1LatencyNs { get; set; }
    public double L2LatencyNs { get; set; }
    public double L3LatencyNs { get; set; }
    public double DramLatencyNs { get; set; }
    public double ReadBandwidthGBs { get; set; }
    public double WriteBandwidthGBs { get; set; }
    public string Note { get; set; } = string.Empty;
}

/// <summary>
/// Connected display adapter and refresh-rate metadata.
/// </summary>
public sealed class MonitorDisplayInfo
{
    public string DeviceName { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public double RefreshRateHz { get; set; }
    public double MaxSupportedHz { get; set; }
    public int BitsPerColor { get; set; } = 8;
    public bool HdrEnabled { get; set; }
    public bool IsPrimary { get; set; }
}

/// <summary>
/// Live frame timing and display-sync telemetry.
/// </summary>
public sealed class FrameSyncSnapshot
{
    public string ActiveProcessName { get; set; } = "Desktop / DWM";
    public double CurrentFps { get; set; }
    public double MinFps { get; set; }
    public double MaxFps { get; set; }
    public double OnePercentLowFps { get; set; }
    public double ZeroOnePercentLowFps { get; set; }
    public double FrameTimeMs { get; set; }
    public double PresentLatencyMs { get; set; }
    public int MissedOrDroppedFrames { get; set; }
    public double MonitorRefreshHz { get; set; }
    public string SyncStatus { get; set; } = "Idle";
    public bool UsingEtwPresent { get; set; }
}

/// <summary>
/// Raw input polling and estimated input-to-present latency metrics.
/// </summary>
public sealed class InputLatencySnapshot
{
    public double MousePollingHz { get; set; }
    public double PeakMousePollingHz { get; set; }
    public double PollingJitterMs { get; set; }
    public double InputToPresentMs { get; set; }
    public double TotalPipelineEstimateMs { get; set; }
    public long TotalMousePackets { get; set; }
}

/// <summary>
/// Battery charge info for Bluetooth / XInput peripherals.
/// </summary>
public sealed class PeripheralBatteryInfo
{
    public string Name { get; set; } = string.Empty;
    public string Transport { get; set; } = "Bluetooth";
    public int BatteryPercent { get; set; }
    public bool IsConnected { get; set; } = true;
}

/// <summary>
/// Live PSU power, efficiency, and loss snapshot (direct USB or estimated 80+).
/// </summary>
public sealed class PsuPowerSnapshot
{
    public bool IsDirectUsbPsu { get; set; }
    public string PsuLabel { get; set; } = string.Empty;
    public double DcOutputWatts { get; set; }
    public double WallInputWatts { get; set; }
    public double EfficiencyPercent { get; set; }
    public double HeatLossWatts { get; set; }
    public double LoadPercent { get; set; }
    public double? PsuTemperatureC { get; set; }
    public double? PsuFanRpm { get; set; }
    public double? Rail12V { get; set; }
    public double? Rail5V { get; set; }
    public double? Rail33V { get; set; }
}

/// <summary>
/// Summary statistics computed for a single metric inside a recorded session log.
/// </summary>
public sealed class SessionMetricSummary
{
    public string SensorId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public double Min { get; set; }
    public double Avg { get; set; }
    public double Max { get; set; }
    public double? OnePercentLow { get; set; }
    public List<TimeSample> Samples { get; set; } = new();
}

/// <summary>
/// Recorded monitoring session stored on disk and viewable in Session Preview.
/// </summary>
public sealed class SessionLogData
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EndedUtc { get; set; }
    public int SampleIntervalMs { get; set; } = 500;
    public string ProfileName { get; set; } = string.Empty;
    public List<SessionMetricSummary> Metrics { get; set; } = new();
}
