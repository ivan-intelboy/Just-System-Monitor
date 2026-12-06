using System;
using System.Linq;
using System.Threading;
using System.Windows;
using JustSystemMonitor.Models;
using JustSystemMonitor.Services;
using JustSystemMonitor.Views;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace JustSystemMonitor;

/// <summary>
/// Application lifecycle coordinator connecting hardware telemetry, config, hotkeys, overlay, tray, and windows.
/// </summary>
public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;

    public ConfigService Config { get; } = new();
    public LocalizationService Loc { get; } = new();
    public ThemeService Theme { get; } = new();
    public HotkeyService Hotkeys { get; } = new();
    public DisplayAndSyncService DisplaySync { get; } = new();
    public InputAndBatteryService InputBattery { get; } = new();
    public RamBenchmarkService RamBench { get; } = new();
    public SessionLoggerService Logger { get; private set; } = null!;
    public HardwareMonitorService Monitor { get; private set; } = null!;

    public MainWindow? MainWin { get; private set; }
    public OverlayWindow? OverlayWin { get; private set; }
    private ProfileSwitcherWindow? _profileSwitcherWin;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "JustSystemMonitor_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("Just System Monitor is already running (check System Tray).", "Just System Monitor", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        Config.Load();
        Loc.Language = Config.Settings.Language;
        Theme.ApplyTheme(Config.ActiveProfile.Theme);

        Logger = new SessionLoggerService(Config);
        Monitor = new HardwareMonitorService(Config, DisplaySync, InputBattery, Logger);

        DisplaySync.Start();
        InputBattery.Start();
        Monitor.Start();

        Hotkeys.Initialize();
        Hotkeys.ApplyBindings(Config.Settings.Hotkeys);
        Hotkeys.HotkeyPressed += OnGlobalHotkey;

        Config.ProfileChanged += OnProfileChanged;

        InitTrayIcon();

        if (!Config.Settings.OnboardingCompleted)
        {
            var onboarding = new OnboardingWindow(this);
            bool? ok = onboarding.ShowDialog();
            if (ok != true && !Config.Settings.OnboardingCompleted)
            {
                // User closed onboarding explicitly before continuing -> exit cleanly
                Shutdown();
                return;
            }
        }

        OpenMainAndOverlay();
    }

    public void OpenMainAndOverlay()
    {
        if (OverlayWin is null)
        {
            OverlayWin = new OverlayWindow(this);
        }

        if (MainWin is null)
        {
            MainWin = new MainWindow(this);
        }

        MainWin.Show();
        MainWin.Activate();

        if (Config.ActiveProfile.Overlay.Enabled)
        {
            OverlayWin.Show();
        }
    }

    public void ToggleMainWindow()
    {
        if (MainWin is null)
        {
            OpenMainAndOverlay();
            return;
        }

        if (MainWin.IsVisible && MainWin.WindowState != WindowState.Minimized)
        {
            MainWin.Hide();
        }
        else
        {
            MainWin.Show();
            if (MainWin.WindowState == WindowState.Minimized) MainWin.WindowState = WindowState.Normal;
            MainWin.Activate();
        }
    }

    public void ToggleOverlay()
    {
        var ov = Config.ActiveProfile.Overlay;
        ov.Enabled = !ov.Enabled;
        Config.SaveActiveProfile();

        if (OverlayWin is null) OverlayWin = new OverlayWindow(this);
        if (ov.Enabled) OverlayWin.Show();
        else OverlayWin.Hide();

        MainWin?.SyncOverlayControlsFromProfile();
    }

    public void ToggleLogger()
    {
        if (Logger.IsRecording)
        {
            Logger.StopRecording();
        }
        else
        {
            var sensors = Monitor.GetSensorsSnapshot();
            var selected = Config.ActiveProfile.LoggerSelectedSensorIds;
            Logger.StartRecording(null, sensors, selected, Config.ActiveProfile.Overlay.SensorPollIntervalMs);
        }
    }

    public void CycleNextProfile()
    {
        if (Config.Profiles.Count <= 1) return;
        int idx = Config.Profiles.FindIndex(p => p.Id == Config.ActiveProfile.Id);
        int next = (idx + 1) % Config.Profiles.Count;
        Config.SetActiveProfile(Config.Profiles[next].Id);
    }

    public void ToggleProfileSwitcherMenu()
    {
        if (_profileSwitcherWin is not null && _profileSwitcherWin.IsVisible)
        {
            _profileSwitcherWin.Close();
            _profileSwitcherWin = null;
            return;
        }

        _profileSwitcherWin = new ProfileSwitcherWindow(this);
        _profileSwitcherWin.Closed += (_, _) => _profileSwitcherWin = null;
        _profileSwitcherWin.Show();
        _profileSwitcherWin.Activate();
    }

    private void OnGlobalHotkey(string actionId)
    {
        Dispatcher.Invoke(() =>
        {
            switch (actionId)
            {
                case "ToggleWindow":
                    ToggleMainWindow();
                    break;
                case "ToggleOverlay":
                    ToggleOverlay();
                    break;
                case "ToggleLogger":
                    ToggleLogger();
                    break;
                case "ProfileMenu":
                    ToggleProfileSwitcherMenu();
                    break;
                case "CycleProfile":
                    CycleNextProfile();
                    break;
            }
        });
    }

    private void OnProfileChanged()
    {
        Dispatcher.Invoke(() =>
        {
            Theme.ApplyTheme(Config.ActiveProfile.Theme);
            if (OverlayWin is not null)
            {
                if (Config.ActiveProfile.Overlay.Enabled) OverlayWin.Show();
                else OverlayWin.Hide();
                OverlayWin.ApplySettingsAndRefresh();
            }
            MainWin?.ReloadFromActiveProfile();
        });
    }

    private void InitTrayIcon()
    {
        Drawing.Icon? trayIco = null;
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res is not null)
            {
                trayIco = new Drawing.Icon(res.Stream);
            }
        }
        catch { }

        if (trayIco is null)
        {
            var bmp = new Drawing.Bitmap(16, 16);
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(Drawing.Color.FromArgb(43, 45, 48));
                using var b = new Drawing.SolidBrush(Drawing.Color.FromArgb(242, 122, 26));
                g.FillEllipse(b, 2, 2, 12, 12);
            }
            trayIco = Drawing.Icon.FromHandle(bmp.GetHicon());
        }

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = trayIco,
            Text = "Just System Monitor",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show / Hide", null, (_, _) => Dispatcher.Invoke(ToggleMainWindow));
        menu.Items.Add("Toggle Overlay", null, (_, _) => Dispatcher.Invoke(ToggleOverlay));
        menu.Items.Add("Start / Stop Log", null, (_, _) => Dispatcher.Invoke(ToggleLogger));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(() => Shutdown()));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ToggleMainWindow);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (Logger?.IsRecording == true) Logger.StopRecording();
        }
        catch { }

        _trayIcon?.Dispose();
        Hotkeys.Dispose();
        Monitor?.Dispose();
        DisplaySync.Dispose();
        InputBattery.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
