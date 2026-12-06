using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// Records selected telemetry metrics during gameplay or benchmarks independently of the overlay,
/// saves sessions to disk, and provides live or historical Min/Avg/Max/1% Low summaries and CSV/JSON exports.
/// </summary>
public sealed class SessionLoggerService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly ConfigService _config;
    private readonly object _lock = new();
    private SessionLogData? _activeSession;
    private readonly Dictionary<string, SessionMetricSummary> _activeMetrics = new();
    private DateTime _lastSampleUtc;

    public SessionLoggerService(ConfigService config)
    {
        _config = config;
    }

    public bool IsRecording { get; private set; }
    public DateTime? RecordingStartedUtc { get; private set; }
    public string ActiveTitle => _activeSession?.Title ?? string.Empty;

    public event Action? RecordingStateChanged;

    public void StartRecording(
        string? customTitle,
        IReadOnlyList<SensorItem> allSensors,
        IReadOnlyCollection<string> selectedSensorIds,
        int intervalMs)
    {
        lock (_lock)
        {
            if (IsRecording) return;

            var chosen = selectedSensorIds.Count > 0
                ? allSensors.Where(s => selectedSensorIds.Contains(s.Id)).ToList()
                : allSensors.Where(s => s.IsAvailable).ToList();

            var now = DateTime.UtcNow;
            string title = string.IsNullOrWhiteSpace(customTitle)
                ? $"Session {DateTime.Now:yyyy-MM-dd HH-mm-ss}"
                : customTitle.Trim();

            _activeSession = new SessionLogData
            {
                Id = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}",
                Title = title,
                StartedUtc = now,
                SampleIntervalMs = Math.Max(200, intervalMs),
                ProfileName = _config.ActiveProfile.Name
            };

            _activeMetrics.Clear();
            foreach (var s in chosen)
            {
                var summary = new SessionMetricSummary
                {
                    SensorId = s.Id,
                    Name = s.DisplayName,
                    Unit = s.Unit,
                    Min = double.MaxValue,
                    Max = double.MinValue
                };
                _activeMetrics[s.Id] = summary;
                _activeSession.Metrics.Add(summary);
            }

            _lastSampleUtc = DateTime.MinValue;
            RecordingStartedUtc = now;
            IsRecording = true;
        }

        RecordingStateChanged?.Invoke();
    }

    public SessionLogData? StopRecording()
    {
        SessionLogData? finished;
        lock (_lock)
        {
            if (!IsRecording || _activeSession is null) return null;
            IsRecording = false;
            _activeSession.EndedUtc = DateTime.UtcNow;
            FinalizeSummaries(_activeSession);
            SaveSession(_activeSession);
            finished = _activeSession;
            _activeSession = null;
            _activeMetrics.Clear();
        }

        RecordingStateChanged?.Invoke();
        return finished;
    }

    public void RecordTick(IReadOnlyDictionary<string, SensorItem> sensorLookup, DateTime utcNow)
    {
        lock (_lock)
        {
            if (!IsRecording || _activeSession is null) return;
            if ((utcNow - _lastSampleUtc).TotalMilliseconds < _activeSession.SampleIntervalMs) return;
            _lastSampleUtc = utcNow;

            foreach (var (id, metric) in _activeMetrics)
            {
                if (!sensorLookup.TryGetValue(id, out var sensor) || !sensor.IsAvailable) continue;
                double val = sensor.CurrentValue;
                metric.Samples.Add(new TimeSample(utcNow, val));
                if (val < metric.Min) metric.Min = val;
                if (val > metric.Max) metric.Max = val;
            }
        }
    }

    /// <summary>
    /// Returns a live snapshot of the ongoing session for real-time Preview without stopping recording.
    /// </summary>
    public SessionLogData? GetLiveSnapshot()
    {
        lock (_lock)
        {
            if (!IsRecording || _activeSession is null) return null;
            var copy = new SessionLogData
            {
                Id = _activeSession.Id,
                Title = _activeSession.Title + " (Live)",
                StartedUtc = _activeSession.StartedUtc,
                EndedUtc = DateTime.UtcNow,
                SampleIntervalMs = _activeSession.SampleIntervalMs,
                ProfileName = _activeSession.ProfileName
            };

            foreach (var m in _activeSession.Metrics)
            {
                copy.Metrics.Add(new SessionMetricSummary
                {
                    SensorId = m.SensorId,
                    Name = m.Name,
                    Unit = m.Unit,
                    Min = m.Min == double.MaxValue ? 0 : m.Min,
                    Max = m.Max == double.MinValue ? 0 : m.Max,
                    Samples = new List<TimeSample>(m.Samples)
                });
            }

            FinalizeSummaries(copy);
            return copy;
        }
    }

    public List<SessionLogData> LoadSavedSessions()
    {
        var list = new List<SessionLogData>();
        if (!Directory.Exists(_config.LogsDirectory)) return list;

        foreach (string file in Directory.EnumerateFiles(_config.LogsDirectory, "*.jsmlog.json").OrderByDescending(f => f))
        {
            try
            {
                string json = File.ReadAllText(file);
                var data = JsonSerializer.Deserialize<SessionLogData>(json, JsonOptions);
                if (data is not null) list.Add(data);
            }
            catch
            {
                // Skip invalid log file.
            }
        }
        return list;
    }

    public void SaveSession(SessionLogData session)
    {
        string path = Path.Combine(_config.LogsDirectory, $"{session.Id}.jsmlog.json");
        string json = JsonSerializer.Serialize(session, JsonOptions);
        File.WriteAllText(path, json);
    }

    public void ExportToCsv(SessionLogData session, string filePath)
    {
        var sb = new StringBuilder();
        var metricsWithSamples = session.Metrics.Where(m => m.Samples.Count > 0).ToList();
        if (metricsWithSamples.Count == 0)
        {
            File.WriteAllText(filePath, "Timestamp\n");
            return;
        }

        sb.Append("Timestamp");
        foreach (var m in metricsWithSamples)
        {
            string header = $"{m.Name} ({m.Unit})".Replace("\"", "'");
            sb.Append(",\"").Append(header).Append('"');
        }
        sb.AppendLine();

        int maxRows = metricsWithSamples.Max(m => m.Samples.Count);
        for (int r = 0; r < maxRows; r++)
        {
            DateTime ts = metricsWithSamples[0].Samples[Math.Min(r, metricsWithSamples[0].Samples.Count - 1)].TimestampUtc;
            sb.Append(ts.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            foreach (var m in metricsWithSamples)
            {
                sb.Append(',');
                if (r < m.Samples.Count)
                {
                    sb.Append(m.Samples[r].Value.ToString("0.###", CultureInfo.InvariantCulture));
                }
            }
            sb.AppendLine();
        }

        File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
    }

    public void ExportToJson(SessionLogData session, string filePath)
    {
        File.WriteAllText(filePath, JsonSerializer.Serialize(session, JsonOptions), Encoding.UTF8);
    }

    private static void FinalizeSummaries(SessionLogData session)
    {
        foreach (var m in session.Metrics)
        {
            if (m.Samples.Count == 0)
            {
                m.Min = 0;
                m.Avg = 0;
                m.Max = 0;
                continue;
            }

            double sum = 0;
            double min = double.MaxValue;
            double max = double.MinValue;
            foreach (var s in m.Samples)
            {
                sum += s.Value;
                if (s.Value < min) min = s.Value;
                if (s.Value > max) max = s.Value;
            }
            m.Min = min;
            m.Max = max;
            m.Avg = sum / m.Samples.Count;

            if (m.SensorId.Contains("FPS", StringComparison.OrdinalIgnoreCase) && m.Samples.Count >= 10)
            {
                var sorted = m.Samples.Select(s => s.Value).OrderBy(v => v).ToList();
                int take = Math.Max(1, sorted.Count / 100);
                m.OnePercentLow = sorted.Take(take).Average();
            }
        }
    }
}
