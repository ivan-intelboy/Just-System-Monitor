using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Interop;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// Measures live mouse polling rate (Hz), polling jitter, input-to-present latency via Raw Input,
/// and reads Bluetooth / XInput peripheral battery percentages natively from Windows.
/// </summary>
public sealed class InputAndBatteryService : IDisposable
{
    private const int WmInput = 0x00FF;
    private const uint RidevInputsink = 0x00000100;
    private const uint RimTypemouse = 0;
    private const uint RimTypekeyboard = 1;

    private readonly object _lock = new();
    private readonly RingBuffer<long> _mouseTickStamps = new(1024);
    private HwndSource? _hwndSource;
    private long _totalMousePackets;
    private long _lastInputTicks;
    private double _peakPollingHz;

    public void Start()
    {
        if (_hwndSource is not null) return;

        var parameters = new HwndSourceParameters("JustSystemMonitor_RawInputSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        var devices = new RAWINPUTDEVICE[]
        {
            new() { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RidevInputsink, hwndTarget = _hwndSource.Handle }, // Mouse
            new() { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RidevInputsink, hwndTarget = _hwndSource.Handle }  // Keyboard
        };
        RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmInput)
        {
            long now = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _lastInputTicks, now);

            uint size = 0;
            GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, IntPtr.Zero, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>());
            if (size >= (uint)Marshal.SizeOf<RAWINPUTHEADER>())
            {
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (GetRawInputData(lParam, 0x10000003, buffer, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>()) == size)
                    {
                        var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                        if (header.dwType == RimTypemouse)
                        {
                            Interlocked.Increment(ref _totalMousePackets);
                            lock (_lock)
                            {
                                _mouseTickStamps.Add(now);
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        return IntPtr.Zero;
    }

    public InputLatencySnapshot GetInputSnapshot(FrameSyncSnapshot frameSync, long lastFramePresentTicks)
    {
        long now = Stopwatch.GetTimestamp();
        long[] stamps;
        lock (_lock)
        {
            stamps = _mouseTickStamps.ToArray();
        }

        double windowTicks = Stopwatch.Frequency * 0.5; // last 500ms
        var deltasMs = new List<double>(256);
        long prev = 0;
        int recentCount = 0;

        for (int i = 0; i < stamps.Length; i++)
        {
            long t = stamps[i];
            if (now - t > windowTicks) continue;
            recentCount++;
            if (prev > 0)
            {
                double dtMs = (t - prev) * 1000.0 / Stopwatch.Frequency;
                if (dtMs is >= 0.08 and <= 40.0)
                {
                    deltasMs.Add(dtMs);
                }
            }
            prev = t;
        }

        double pollingHz = 0;
        double jitterMs = 0;
        if (deltasMs.Count >= 3)
        {
            // Median interval ignores gaps when user stops moving mouse briefly
            deltasMs.Sort();
            double medianDt = deltasMs[deltasMs.Count / 2];
            pollingHz = medianDt > 0.05 ? 1000.0 / medianDt : 0;
            pollingHz = Math.Clamp(pollingHz, 1, 8000);
            if (pollingHz > _peakPollingHz) _peakPollingHz = pollingHz;

            double mean = 0;
            foreach (double d in deltasMs) mean += d;
            mean /= deltasMs.Count;

            double varSum = 0;
            foreach (double d in deltasMs)
            {
                double diff = d - mean;
                varSum += diff * diff;
            }
            jitterMs = Math.Sqrt(varSum / deltasMs.Count);
        }

        double inputDelayMs = pollingHz > 1 ? 500.0 / pollingHz : 4.0;
        double presentPlusFrame = frameSync.FrameTimeMs * 0.5 + frameSync.PresentLatencyMs;

        long inputT = Interlocked.Read(ref _lastInputTicks);
        if (inputT > 0 && lastFramePresentTicks > inputT)
        {
            double measuredDelta = (lastFramePresentTicks - inputT) * 1000.0 / Stopwatch.Frequency;
            if (measuredDelta is >= 0.2 and <= 120.0)
            {
                presentPlusFrame = measuredDelta;
            }
        }

        return new InputLatencySnapshot
        {
            MousePollingHz = Math.Round(pollingHz, 0),
            PeakMousePollingHz = Math.Round(_peakPollingHz, 0),
            PollingJitterMs = Math.Round(jitterMs, 3),
            InputToPresentMs = Math.Round(presentPlusFrame, 2),
            TotalPipelineEstimateMs = Math.Round(inputDelayMs + presentPlusFrame, 2),
            TotalMousePackets = Interlocked.Read(ref _totalMousePackets)
        };
    }

    public List<PeripheralBatteryInfo> ReadPeripheralBatteries()
    {
        var list = new List<PeripheralBatteryInfo>();
        ReadXInputBatteries(list);
        ReadBluetoothPnpBatteries(list);
        return list;
    }

    private static void ReadXInputBatteries(List<PeripheralBatteryInfo> list)
    {
        for (uint i = 0; i < 4; i++)
        {
            try
            {
                if (XInputGetBatteryInformation(i, 0 /* BATTERY_DEVTYPE_GAMEPAD */, out var info) == 0)
                {
                    if (info.BatteryType is 0 or 0xFF) continue; // Disconnected or unknown
                    int pct = info.BatteryLevel switch
                    {
                        0 => 10, // EMPTY
                        1 => 35, // LOW
                        2 => 70, // MEDIUM
                        3 => 100, // FULL
                        _ => -1
                    };
                    if (pct >= 0)
                    {
                        list.Add(new PeripheralBatteryInfo
                        {
                            Name = $"Gamepad #{i + 1}",
                            Transport = info.BatteryType == 1 ? "Wired" : "XInput Wireless",
                            BatteryPercent = pct,
                            IsConnected = true
                        });
                    }
                }
            }
            catch
            {
                break;
            }
        }
    }

    private static void ReadBluetoothPnpBatteries(List<PeripheralBatteryInfo> list)
    {
        // DEVPKEY_Bluetooth_Battery = {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, pid 2
        var batteryKey = new DEVPROPKEY
        {
            fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
            pid = 2
        };
        var friendlyNameKey = new DEVPROPKEY
        {
            fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            pid = 14 // DEVPKEY_Device_FriendlyName
        };

        IntPtr devInfo = SetupDiGetClassDevs(IntPtr.Zero, "BTHENUM", IntPtr.Zero, 0x00000004 | 0x00000002 /* ALLCLASSES | PRESENT */);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1)) return;

        try
        {
            var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (uint idx = 0; SetupDiEnumDeviceInfo(devInfo, idx, ref devData); idx++)
            {
                byte[] batBuf = new byte[4];
                if (!SetupDiGetDeviceProperty(devInfo, ref devData, ref batteryKey, out uint propType, batBuf, (uint)batBuf.Length, out _, 0))
                    continue;

                int pct = batBuf[0];
                if (pct is < 0 or > 100) continue;

                string name = "Bluetooth Device";
                byte[] nameBuf = new byte[512];
                if (SetupDiGetDeviceProperty(devInfo, ref devData, ref friendlyNameKey, out _, nameBuf, (uint)nameBuf.Length, out uint reqSize, 0) && reqSize >= 2)
                {
                    name = Encoding.Unicode.GetString(nameBuf, 0, (int)reqSize).TrimEnd('\0');
                }

                if (list.Exists(x => x.Name == name)) continue;
                list.Add(new PeripheralBatteryInfo
                {
                    Name = name,
                    Transport = "Bluetooth",
                    BatteryPercent = pct,
                    IsConnected = true
                });
            }
        }
        catch
        {
            // Ignore PnP enumeration quirks
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }

    public void Dispose()
    {
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    #region Win32 Interop

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetBatteryInformation(uint dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInformation);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceProperty(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        [Out] byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    #endregion
}
