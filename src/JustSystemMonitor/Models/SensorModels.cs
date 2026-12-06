using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace JustSystemMonitor.Models;

/// <summary>
/// High-level hardware component categories used across dashboard cards, filters, and overlay groups.
/// </summary>
public enum ComponentCategory
{
    Cpu,
    Gpu,
    Ram,
    Motherboard,
    Cooling,
    Storage,
    Psu,
    MonitorFps,
    PeripheralsNet
}

/// <summary>
/// Physical measurement kind of a sensor reading.
/// </summary>
public enum SensorKind
{
    Load,
    Temperature,
    Clock,
    Power,
    Voltage,
    FanRpm,
    FanPercent,
    DataSize,
    Throughput,
    Latency,
    FrequencyHz,
    Percent,
    Current,
    Count
}

/// <summary>
/// Thread-safe fixed-capacity ring buffer for low-allocation live graph histories.
/// </summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _buffer;
    private int _head;
    private int _count;

    public RingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new T[capacity];
    }

    public int Capacity => _buffer.Length;
    public int Count => _count;

    public void Add(T item)
    {
        _buffer[_head] = item;
        _head = (_head + 1) % _buffer.Length;
        if (_count < _buffer.Length) _count++;
    }

    public void Clear()
    {
        Array.Clear(_buffer, 0, _buffer.Length);
        _head = 0;
        _count = 0;
    }

    /// <summary>
    /// Copies items in chronological order (oldest to newest) into the target list.
    /// </summary>
    public void CopyTo(List<T> destination)
    {
        destination.Clear();
        if (_count == 0) return;
        int start = _count < _buffer.Length ? 0 : _head;
        for (int i = 0; i < _count; i++)
        {
            int idx = (start + i) % _buffer.Length;
            destination.Add(_buffer[idx]);
        }
    }

    public T[] ToArray()
    {
        var result = new T[_count];
        if (_count == 0) return result;
        int start = _count < _buffer.Length ? 0 : _head;
        for (int i = 0; i < _count; i++)
        {
            result[i] = _buffer[(start + i) % _buffer.Length];
        }
        return result;
    }
}

/// <summary>
/// Single timestamped sensor sample used for charts and session logging.
/// </summary>
public readonly record struct TimeSample(DateTime TimestampUtc, double Value);

/// <summary>
/// Live monitored metric exposed to the dashboard, detailed rows, overlay, and logger.
/// </summary>
public sealed class SensorItem : INotifyPropertyChanged
{
    private double _currentValue;
    private double _minValue = double.MaxValue;
    private double _maxValue = double.MinValue;
    private double _avgSum;
    private long _avgCount;
    private string _displayName;
    private bool _isAvailable = true;

    public SensorItem(
        string id,
        string hardwareName,
        string rawName,
        ComponentCategory category,
        SensorKind kind,
        string unit,
        double gaugeMin = 0,
        double gaugeMax = 100,
        int historyCapacity = 240)
    {
        Id = id;
        HardwareName = hardwareName;
        RawName = rawName;
        _displayName = rawName;
        Category = category;
        Kind = kind;
        Unit = unit;
        GaugeMin = gaugeMin;
        GaugeMax = gaugeMax;
        History = new RingBuffer<TimeSample>(historyCapacity);
    }

    public string Id { get; }
    public string HardwareName { get; }
    public string RawName { get; }
    public ComponentCategory Category { get; }
    public SensorKind Kind { get; }
    public string Unit { get; }
    public double GaugeMin { get; set; }
    public double GaugeMax { get; set; }
    public RingBuffer<TimeSample> History { get; }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (_displayName != value)
            {
                _displayName = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsAvailable
    {
        get => _isAvailable;
        set
        {
            if (_isAvailable != value)
            {
                _isAvailable = value;
                OnPropertyChanged();
            }
        }
    }

    public double CurrentValue => _currentValue;
    public double MinValue => _avgCount == 0 ? 0 : _minValue;
    public double MaxValue => _avgCount == 0 ? 0 : _maxValue;
    public double AvgValue => _avgCount == 0 ? 0 : _avgSum / _avgCount;

    public string FormattedValue => FormatValue(_currentValue);

    public double NormalizedProgress
    {
        get
        {
            double span = GaugeMax - GaugeMin;
            if (span <= 0.0001) return 0;
            return Math.Clamp((_currentValue - GaugeMin) / span, 0.0, 1.0);
        }
    }

    public void UpdateSample(double value, DateTime utcNow, bool recordHistory)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        _currentValue = value;
        if (value < _minValue) _minValue = value;
        if (value > _maxValue) _maxValue = value;
        _avgSum += value;
        _avgCount++;

        if (recordHistory)
        {
            History.Add(new TimeSample(utcNow, value));
        }

        OnPropertyChanged(nameof(CurrentValue));
        OnPropertyChanged(nameof(FormattedValue));
        OnPropertyChanged(nameof(MinValue));
        OnPropertyChanged(nameof(MaxValue));
        OnPropertyChanged(nameof(AvgValue));
        OnPropertyChanged(nameof(NormalizedProgress));
    }

    public void ResetStats()
    {
        _minValue = double.MaxValue;
        _maxValue = double.MinValue;
        _avgSum = 0;
        _avgCount = 0;
        OnPropertyChanged(nameof(MinValue));
        OnPropertyChanged(nameof(MaxValue));
        OnPropertyChanged(nameof(AvgValue));
    }

    public string FormatValue(double val)
    {
        return Kind switch
        {
            SensorKind.Temperature => $"{val:0.#}",
            SensorKind.Load or SensorKind.Percent or SensorKind.FanPercent => $"{val:0}",
            SensorKind.Clock => val >= 1000 && Unit == "MHz" ? $"{val:0}" : $"{val:0.##}",
            SensorKind.Power => $"{val:0.#}",
            SensorKind.Voltage => $"{val:0.000}",
            SensorKind.FanRpm => $"{val:0}",
            SensorKind.DataSize => $"{val:0.##}",
            SensorKind.Throughput => $"{val:0.#}",
            SensorKind.Latency => $"{val:0.##}",
            SensorKind.FrequencyHz => $"{val:0.#}",
            _ => $"{val:0.##}"
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
