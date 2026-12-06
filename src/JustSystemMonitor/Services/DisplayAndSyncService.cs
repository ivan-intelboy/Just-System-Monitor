using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using JustSystemMonitor.Models;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace JustSystemMonitor.Services;

/// <summary>
/// Reads connected monitor refresh rates, HDR/bit-depth metadata, DWM timing,
/// and foreground game FPS/frametimes via non-invasive Windows ETW DXGI + DxgKrnl events (no DLL injection).
/// </summary>
public sealed class DisplayAndSyncService : IDisposable
{
    private const string EtwSessionName = "JustSystemMonitor_PresentETW";
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    // Kernel ETW timestamps (TimeStampRelativeMSec) must be used instead of consumer flush wall time
    private readonly record struct FrameRecord(double EventMs, double FrameTimeMs);

    private readonly object _frameLock = new();
    private readonly RingBuffer<FrameRecord> _frames = new(2400);
    private readonly RingBuffer<double> _presentLatencyMs = new(240);
    private readonly Dictionary<int, double> _pendingPresentStartMs = new();
    private readonly Dictionary<int, string> _pidNameCache = new();
    private readonly int _selfPid = Environment.ProcessId;

    private TraceEventSession? _etwSession;
    private Task? _etwTask;
    private int _trackedFgPid;
    private double _lastFrameEventMs;
    private double _lastDxgi42Ms;
    private double _lastDxgiAnyMs;
    private double _lastDxgKrnl215Ms;
    private double _lastDxgKrnl171Ms;
    private long _lastWallEventTicks;
    private long _lastPresentTicks;
    private string _activeProcessName = "Desktop / DWM";
    private bool _etwActive;

    private long _lastDwmMissed;

    public long LastFramePresentTicks => Interlocked.Read(ref _lastPresentTicks);

    public void Start()
    {
        if (_etwTask is not null) return;

        _etwTask = Task.Run(() =>
        {
            try
            {
                try { TraceEventSession.GetActiveSession(EtwSessionName)?.Dispose(); } catch { }

                _etwSession = new TraceEventSession(EtwSessionName)
                {
                    BufferSizeMB = 16,
                    StopOnDispose = true
                };

                // DXGI: Present (42/43) and PresentMultiplaneOverlay (55/56)
                _etwSession.EnableProvider(DxgiProviderGuid, TraceEventLevel.Verbose, 0xFFFFFFFFFFFFFFFF);

                // DxgKrnl: Base (0x1) + Present (0x4) + PresentHistory (0x08000000) covers DX9/11/12, Vulkan, OpenGL
                _etwSession.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Verbose, 0x0000000008000005);

                _etwSession.Source.AllEvents += OnEtwEvent;
                _etwActive = true;
                _etwSession.Source.Process();
            }
            catch
            {
                _etwActive = false;
            }
        });
    }

    private void OnEtwEvent(TraceEvent data)
    {
        if (data.ProcessID == _selfPid || data.ProcessID <= 4) return;

        bool isDxgi = data.ProviderGuid == DxgiProviderGuid;
        bool isDxgKrnl = data.ProviderGuid == DxgKrnlProviderGuid;
        if (!isDxgi && !isDxgKrnl) return;

        int id = (int)data.ID;
        bool isDxgiStart = isDxgi && (id == 42 || id == 55);
        bool isDxgiStop = isDxgi && (id == 43 || id == 56);
        bool isDxgKrnlPresent = isDxgKrnl && (id == 215 || id == 171 || id == 338 || id == 167);

        if (!isDxgiStart && !isDxgiStop && !isDxgKrnlPresent) return;

        int fgPid = GetForegroundProcessId();
        if (fgPid > 0 && data.ProcessID != fgPid) return;

        double eventMs = data.TimeStampRelativeMSec;
        long wallTicks = Stopwatch.GetTimestamp();

        lock (_frameLock)
        {
            if (fgPid > 0 && fgPid != _trackedFgPid)
            {
                ResetTrackingLocked(fgPid);
            }

            if (isDxgiStop)
            {
                if (_pendingPresentStartMs.Remove(data.ThreadID, out double startMs))
                {
                    double presentMs = eventMs - startMs;
                    if (presentMs is >= 0.01 and <= 200.0)
                    {
                        _presentLatencyMs.Add(presentMs);
                    }
                }
                return;
            }

            if (isDxgiStart)
            {
                _pendingPresentStartMs[data.ThreadID] = eventMs;
                _lastDxgiAnyMs = eventMs;
                if (id == 42)
                {
                    _lastDxgi42Ms = eventMs;
                }
                else if (_lastDxgi42Ms > 0 && (eventMs - _lastDxgi42Ms) < 500.0)
                {
                    // Same process already emitting DXGI Present (42), avoid double counting MPO (55)
                    return;
                }
            }
            else if (isDxgKrnlPresent)
            {
                // Avoid double-counting frames already tracked by DXGI Present/MPO for this process
                if (_lastDxgiAnyMs > 0 && (eventMs - _lastDxgiAnyMs) < 500.0)
                {
                    return;
                }

                // Deduplicate DxgKrnl cascade: 215 > 171 > 338/167
                if (id == 215)
                {
                    _lastDxgKrnl215Ms = eventMs;
                }
                else if (id == 171)
                {
                    if (_lastDxgKrnl215Ms > 0 && (eventMs - _lastDxgKrnl215Ms) < 500.0) return;
                    _lastDxgKrnl171Ms = eventMs;
                }
                else
                {
                    if ((_lastDxgKrnl215Ms > 0 && (eventMs - _lastDxgKrnl215Ms) < 500.0) ||
                        (_lastDxgKrnl171Ms > 0 && (eventMs - _lastDxgKrnl171Ms) < 500.0))
                    {
                        return;
                    }
                }
            }

            double prevEventMs = _lastFrameEventMs;
            _lastFrameEventMs = eventMs;
            _lastWallEventTicks = wallTicks;
            Interlocked.Exchange(ref _lastPresentTicks, wallTicks);

            if (prevEventMs > 0)
            {
                double dtMs = eventMs - prevEventMs;
                if (dtMs is >= 0.25 and <= 1000.0)
                {
                    _frames.Add(new FrameRecord(eventMs, dtMs));
                }
            }

            if (!_pidNameCache.TryGetValue(data.ProcessID, out string? name))
            {
                try
                {
                    using var p = Process.GetProcessById(data.ProcessID);
                    name = p.ProcessName;
                }
                catch
                {
                    name = $"PID {data.ProcessID}";
                }
                if (_pidNameCache.Count > 64) _pidNameCache.Clear();
                _pidNameCache[data.ProcessID] = name;
            }
            _activeProcessName = name;
        }
    }

    private void ResetTrackingLocked(int newFgPid)
    {
        _trackedFgPid = newFgPid;
        _frames.Clear();
        _presentLatencyMs.Clear();
        _pendingPresentStartMs.Clear();
        _lastFrameEventMs = 0;
        _lastDxgi42Ms = 0;
        _lastDxgiAnyMs = 0;
        _lastDxgKrnl215Ms = 0;
        _lastDxgKrnl171Ms = 0;
        _lastWallEventTicks = 0;
    }

    public List<MonitorDisplayInfo> GetConnectedMonitors()
    {
        var result = new List<MonitorDisplayInfo>();
        try
        {
            var hdrLookup = QueryDisplayHdrAndExactRates();

            for (uint i = 0; i < 16; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & 0x1) == 0) continue;

                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (!EnumDisplaySettingsEx(dd.DeviceName, -1, ref dm, 0)) continue;

                double maxHz = dm.dmDisplayFrequency;
                for (int m = 0; m < 512; m++)
                {
                    var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                    if (!EnumDisplaySettingsEx(dd.DeviceName, m, ref mode, 0)) break;
                    if (mode.dmPelsWidth == dm.dmPelsWidth && mode.dmPelsHeight == dm.dmPelsHeight && mode.dmDisplayFrequency > maxHz)
                    {
                        maxHz = mode.dmDisplayFrequency;
                    }
                }

                string monitorName = dd.DeviceString;
                var monDd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (EnumDisplayDevices(dd.DeviceName, 0, ref monDd, 0) && !string.IsNullOrWhiteSpace(monDd.DeviceString))
                {
                    monitorName = monDd.DeviceString;
                }

                double exactHz = dm.dmDisplayFrequency;
                bool hdr = false;
                int bpc = 8;
                if (hdrLookup.TryGetValue(dd.DeviceName, out var extra))
                {
                    if (extra.ExactHz > 1) exactHz = extra.ExactHz;
                    if (!string.IsNullOrWhiteSpace(extra.FriendlyName)) monitorName = extra.FriendlyName;
                    hdr = extra.HdrEnabled;
                    if (extra.BitsPerColor > 0) bpc = extra.BitsPerColor;
                }

                result.Add(new MonitorDisplayInfo
                {
                    DeviceName = dd.DeviceName,
                    FriendlyName = monitorName,
                    Width = dm.dmPelsWidth,
                    Height = dm.dmPelsHeight,
                    RefreshRateHz = Math.Round(exactHz, 2),
                    MaxSupportedHz = Math.Round(maxHz, 2),
                    BitsPerColor = bpc,
                    HdrEnabled = hdr,
                    IsPrimary = (dd.StateFlags & 0x4) != 0
                });
            }
        }
        catch
        {
        }

        if (result.Count == 0)
        {
            result.Add(new MonitorDisplayInfo
            {
                DeviceName = "DISPLAY1",
                FriendlyName = "Primary Display",
                Width = (int)System.Windows.SystemParameters.PrimaryScreenWidth,
                Height = (int)System.Windows.SystemParameters.PrimaryScreenHeight,
                RefreshRateHz = 60,
                MaxSupportedHz = 60,
                IsPrimary = true
            });
        }

        return result;
    }

    public FrameSyncSnapshot GetFrameSyncSnapshot(double primaryRefreshHz)
    {
        long nowTicks = Stopwatch.GetTimestamp();
        int missedDelta = 0;

        try
        {
            var timing = new DWM_TIMING_INFO { cbSize = Marshal.SizeOf<DWM_TIMING_INFO>() };
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref timing) == 0)
            {
                if (timing.rateRefresh.uiDenominator > 0)
                {
                    double dwmHz = timing.rateRefresh.uiNumerator / (double)timing.rateRefresh.uiDenominator;
                    if (dwmHz > 1) primaryRefreshHz = dwmHz;
                }

                long curMissed = (long)timing.cFramesMissed;
                if (_lastDwmMissed > 0 && curMissed >= _lastDwmMissed)
                {
                    missedDelta = (int)(curMissed - _lastDwmMissed);
                }
                _lastDwmMissed = curMissed;
            }
        }
        catch
        {
        }

        int currentFgPid = GetForegroundProcessId();
        FrameRecord[] allRecords = Array.Empty<FrameRecord>();
        double[] presents = Array.Empty<double>();
        string proc = "Desktop / DWM";
        double latestEventMs = 0;
        bool hasRecent3D = false;

        lock (_frameLock)
        {
            if (currentFgPid > 0 && _trackedFgPid > 0 && currentFgPid != _trackedFgPid)
            {
                ResetTrackingLocked(currentFgPid);
            }
            else if (_etwActive && _lastWallEventTicks > 0 &&
                     ((nowTicks - _lastWallEventTicks) / (double)Stopwatch.Frequency) < 2.5)
            {
                allRecords = _frames.ToArray();
                presents = _presentLatencyMs.ToArray();
                proc = _activeProcessName;
                latestEventMs = _lastFrameEventMs;
                hasRecent3D = allRecords.Length >= 4;
            }
        }

        if (hasRecent3D)
        {
            double cutoff1Sec = latestEventMs - 1000.0;
            double cutoff10Sec = latestEventMs - 10000.0;

            var last1Sec = allRecords.Where(r => r.EventMs >= cutoff1Sec).Select(r => r.FrameTimeMs).ToArray();
            var last10Sec = allRecords.Where(r => r.EventMs >= cutoff10Sec).Select(r => r.FrameTimeMs).ToArray();

            bool isDesktopShell = proc.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                                  proc.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
                                  proc.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase);

            if (!isDesktopShell && last1Sec.Length >= 8)
            {
                double avgFrameMs = last1Sec.Average();
                double curFps = avgFrameMs > 0.05 ? 1000.0 / avgFrameMs : last1Sec.Length;

                double[] window = last10Sec.Length >= 8 ? last10Sec : last1Sec;
                var descTimes = window.OrderByDescending(t => t).ToArray();
                int c1 = Math.Max(1, descTimes.Length / 100);
                int c01 = Math.Max(1, descTimes.Length / 1000);
                double onePctMs = descTimes.Take(c1).Average();
                double zeroOnePctMs = descTimes.Take(c01).Average();
                double maxFps = descTimes[^1] > 0.05 ? 1000.0 / descTimes[^1] : curFps;
                double minFps = descTimes[0] > 0.05 ? 1000.0 / descTimes[0] : curFps;

                double presentAvg = presents.Length > 0 ? presents.Average() : avgFrameMs * 0.35;
                string syncStatus = EvaluateSyncStatus(curFps, primaryRefreshHz, descTimes[0], avgFrameMs, missedDelta);

                return new FrameSyncSnapshot
                {
                    ActiveProcessName = proc,
                    CurrentFps = Math.Round(curFps, 1),
                    MinFps = Math.Round(minFps, 1),
                    MaxFps = Math.Round(maxFps, 1),
                    OnePercentLowFps = Math.Round(1000.0 / onePctMs, 1),
                    ZeroOnePercentLowFps = Math.Round(1000.0 / zeroOnePctMs, 1),
                    FrameTimeMs = Math.Round(avgFrameMs, 2),
                    PresentLatencyMs = Math.Round(presentAvg, 2),
                    MissedOrDroppedFrames = missedDelta,
                    MonitorRefreshHz = Math.Round(primaryRefreshHz, 2),
                    SyncStatus = syncStatus,
                    UsingEtwPresent = true
                };
            }
        }

        double desktopFt = primaryRefreshHz > 0.1 ? 1000.0 / primaryRefreshHz : 16.67;
        return new FrameSyncSnapshot
        {
            ActiveProcessName = "Desktop / DWM",
            CurrentFps = Math.Round(primaryRefreshHz, 1),
            MinFps = Math.Round(primaryRefreshHz, 1),
            MaxFps = Math.Round(primaryRefreshHz, 1),
            OnePercentLowFps = Math.Round(primaryRefreshHz, 1),
            ZeroOnePercentLowFps = Math.Round(primaryRefreshHz, 1),
            FrameTimeMs = Math.Round(desktopFt, 2),
            PresentLatencyMs = Math.Round(desktopFt * 0.5, 2),
            MissedOrDroppedFrames = missedDelta,
            MonitorRefreshHz = Math.Round(primaryRefreshHz, 2),
            SyncStatus = missedDelta > 0 ? "DWM Frame Miss" : "Synced (Desktop)",
            UsingEtwPresent = false
        };
    }

    private static string EvaluateSyncStatus(double fps, double hz, double worstFrameMs, double avgFrameMs, int missed)
    {
        if (worstFrameMs > avgFrameMs * 2.4 && worstFrameMs > 25)
            return "Micro-stutter detected";
        if (Math.Abs(fps - hz) <= hz * 0.03)
            return "Locked to Hz (V-Sync / Cap)";
        if (fps > hz * 1.03)
            return "Above Monitor Hz (Uncapped)";
        if (fps >= 48 && fps <= hz)
            return missed == 0 ? "Inside VRR Range (Smooth)" : "VRR Range (DWM Misses)";
        return "Below VRR Floor (<48 FPS)";
    }

    private static int GetForegroundProcessId()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return (int)pid;
    }

    private static Dictionary<string, (double ExactHz, string FriendlyName, bool HdrEnabled, int BitsPerColor)> QueryDisplayHdrAndExactRates()
    {
        var map = new Dictionary<string, (double, string, bool, int)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(2, out uint pathCount, out uint modeCount) != 0)
                return map;

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(2, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                return map;

            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                double hz = 0;
                if (path.targetInfo.refreshRate.Denominator > 0)
                {
                    hz = path.targetInfo.refreshRate.Numerator / (double)path.targetInfo.refreshRate.Denominator;
                }

                string gdiName = string.Empty;
                var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 1,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = path.sourceInfo.adapterId,
                        id = path.sourceInfo.id
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref srcName) == 0)
                {
                    gdiName = srcName.viewGdiDeviceName;
                }

                string friendly = string.Empty;
                var tgtName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 2,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref tgtName) == 0)
                {
                    friendly = tgtName.monitorFriendlyDeviceName;
                }

                bool hdr = false;
                int bpc = 8;
                var advColor = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 9,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref advColor) == 0)
                {
                    hdr = (advColor.value & 0x2) != 0;
                    if (advColor.bitsPerColorChannel > 0) bpc = advColor.bitsPerColorChannel;
                }

                if (!string.IsNullOrWhiteSpace(gdiName))
                {
                    map[gdiName] = (hz, friendly, hdr, bpc);
                }
            }
        }
        catch
        {
        }
        return map;
    }

    public void Dispose()
    {
        try
        {
            _etwSession?.Dispose();
        }
        catch
        {
        }
    }

    #region Win32 Interop

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DWM_TIMING_INFO pTimingInfo);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray, ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct UNSIGNED_RATIO
    {
        public uint uiNumerator;
        public uint uiDenominator;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DWM_TIMING_INFO
    {
        public int cbSize;
        public UNSIGNED_RATIO rateRefresh;
        public ulong qpcRefreshPeriod;
        public UNSIGNED_RATIO rateCompose;
        public ulong qpcVBlank;
        public ulong cRefresh;
        public uint cDXRefresh;
        public ulong qpcCompose;
        public ulong cFrame;
        public uint cDXPresent;
        public ulong cRefreshFrame;
        public ulong cFrameSubmitted;
        public uint cDXPresentSubmitted;
        public ulong cFrameConfirmed;
        public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed;
        public uint cDXRefreshConfirmed;
        public ulong cFramesLate;
        public uint cFramesOutstanding;
        public ulong cFrameDisplayed;
        public ulong qpcFrameDisplayed;
        public ulong cRefreshFrameDisplayed;
        public ulong cFrameComplete;
        public ulong qpcFrameComplete;
        public ulong cFramePending;
        public ulong qpcFramePending;
        public ulong cFramesDisplayed;
        public ulong cFramesComplete;
        public ulong cFramesPending;
        public ulong cFramesAvailable;
        public ulong cFramesDropped;
        public ulong cFramesMissed;
        public ulong cRefreshNextDisplayed;
        public ulong cRefreshNextPresented;
        public ulong cRefreshesDisplayed;
        public ulong cRefreshesPresented;
        public ulong cRefreshStarted;
        public ulong cPixelsReceived;
        public ulong cPixelsDrawn;
        public ulong cBuffersEmpty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public int bitsPerColorChannel;
    }

    #endregion
}
