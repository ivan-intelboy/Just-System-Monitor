using System;
using System.Collections.Generic;

namespace JustSystemMonitor.Models;

public enum AppLanguage
{
    Russian,
    English
}

public enum OverlayLayoutMode
{
    MsiVertical,
    SteamHorizontal
}

public enum OverlayRenderType
{
    Text,
    Graph,
    TextAndGraph
}

public enum OverlayPositionPreset
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomRight,
    Custom
}

public enum PsuCertification
{
    Standard80Plus,
    Bronze,
    Silver,
    Gold,
    Platinum,
    Titanium
}

/// <summary>
/// Global hotkey binding representation (modifier flags + Win32 virtual key).
/// </summary>
public sealed class HotkeyBinding
{
    public string ActionId { get; set; } = string.Empty;
    public bool Alt { get; set; }
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public int VirtualKey { get; set; }

    public bool IsEmpty => VirtualKey == 0;

    public string DisplayString
    {
        get
        {
            if (IsEmpty) return "—";
            var parts = new List<string>(4);
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            parts.Add(KeyCodeToName(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    public static string KeyCodeToName(int vk)
    {
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        return vk switch
        {
            0x20 => "Space",
            0x09 => "Tab",
            0xC0 => "~",
            0x2D => "Insert",
            0x2E => "Delete",
            0x24 => "Home",
            0x23 => "End",
            _ => $"VK_{vk:X2}"
        };
    }
}

/// <summary>
/// Customizable color theme configuration.
/// </summary>
public sealed class ThemeSettings
{
    public string PresetName { get; set; } = "DefaultOrange";
    public string WindowBackground { get; set; } = "#2B2D30";
    public string PanelBackground { get; set; } = "#35383D";
    public string CardBackground { get; set; } = "#3D4046";
    public string CardBorder { get; set; } = "#52565E";
    public string AccentColor { get; set; } = "#F27A1A";
    public string AccentSecondary { get; set; } = "#FF9B42";
    public string TextPrimary { get; set; } = "#F4F5F7";
    public string TextSecondary { get; set; } = "#B0B5BD";
    public string DangerColor { get; set; } = "#E5484D";
    public string SuccessColor { get; set; } = "#46A758";
}

/// <summary>
/// Per-metric overlay entry styled like MSI Afterburner OSD properties.
/// </summary>
public sealed class OverlayMetricConfig
{
    public string SensorId { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public int Order { get; set; }
    public string GroupLabel { get; set; } = "SYS";
    public string CustomLabel { get; set; } = string.Empty;
    public string GroupColorHex { get; set; } = "#FF9B42";
    public string ValueColorHex { get; set; } = "#F4F5F7";
    public OverlayRenderType RenderType { get; set; } = OverlayRenderType.Text;
    public double GraphMin { get; set; } = 0;
    public double GraphMax { get; set; } = 100;
    public double? WarningThreshold { get; set; }
    public string WarningColorHex { get; set; } = "#FF4D4D";
}

/// <summary>
/// Complete overlay appearance and behavior configuration stored inside each profile.
/// </summary>
public sealed class OverlaySettings
{
    public bool Enabled { get; set; } = false;
    public OverlayLayoutMode LayoutMode { get; set; } = OverlayLayoutMode.MsiVertical;
    public OverlayPositionPreset PositionPreset { get; set; } = OverlayPositionPreset.TopLeft;
    public double CustomLeft { get; set; } = 24;
    public double CustomTop { get; set; } = 24;
    public int SensorPollIntervalMs { get; set; } = 500;
    public int GraphUpdateIntervalMs { get; set; } = 500;
    public int GraphHistorySeconds { get; set; } = 45;
    public double ZoomScale { get; set; } = 1.0;
    public double BackgroundOpacity { get; set; } = 0.78;
    public string BackgroundColorHex { get; set; } = "#121316";
    public bool FillBackground { get; set; } = true;
    public bool TextShadow { get; set; } = true;
    public bool ShowGraphs { get; set; } = true;
    public bool ShowMetricLabels { get; set; } = false;
    public bool StackGroupMetricsVertically { get; set; } = false;
    public string ColorPreset { get; set; } = "JustOrange";
    public int MsiColumns { get; set; } = 1;
    public List<OverlayMetricConfig> Metrics { get; set; } = new();
}

/// <summary>
/// Mobile-game-style HUD/dashboard block customization (order, scale, opacity, visibility).
/// </summary>
public sealed class LayoutBlockConfig
{
    public string BlockId { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;
    public bool Collapsed { get; set; } = false;
    public int Order { get; set; }
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    public string? PrimarySensorId { get; set; }
    public string? GraphSensorId { get; set; }
    public List<string> HiddenMetricIds { get; set; } = new();
    public List<string> ExpandedMetricIds { get; set; } = new();
}

/// <summary>
/// User-defined monitoring + visual + overlay profile ("Конфиг").
/// </summary>
public sealed class MonitorProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Полный (Базовый)";
    public bool IsDefaultBase { get; set; }
    public bool ShowAllAvailableMetrics { get; set; } = true;
    public bool ShowDashboardGraphs { get; set; } = true;
    public double DashboardGraphIntervalSec { get; set; } = 0.5;
    public double ToolbarScale { get; set; } = 1.0;
    public double ToolbarOpacity { get; set; } = 1.0;
    public bool OverlaySidebarCollapsed { get; set; } = false;
    public double OverlaySidebarWidth { get; set; } = 360;
    public ThemeSettings Theme { get; set; } = new();
    public OverlaySettings Overlay { get; set; } = new();
    public List<LayoutBlockConfig> DashboardBlocks { get; set; } = new();
    public List<string> FavoriteSensorIds { get; set; } = new();
    public List<string> LoggerSelectedSensorIds { get; set; } = new();
}

/// <summary>
/// Fan curve sensor assignment binding a fan RPM channel to a temperature source.
/// </summary>
public sealed class FanSourceBinding
{
    public string FanSensorId { get; set; } = string.Empty;
    public string TargetTemperatureSensorId { get; set; } = "AUTO_CPU";
}

/// <summary>
/// PSU estimator settings for standard non-USB power supplies.
/// </summary>
public sealed class PsuUserSettings
{
    public int RatedWattage { get; set; } = 600;
    public PsuCertification Certification { get; set; } = PsuCertification.Bronze;
    public double BasePlatformOverheadWatts { get; set; } = 45;
}

/// <summary>
/// Root persisted application settings stored in Data\config.json.
/// </summary>
public sealed class AppSettings
{
    public bool OnboardingCompleted { get; set; } = false;
    public bool FirstDashboardTipDismissed { get; set; } = false;
    public AppLanguage Language { get; set; } = AppLanguage.Russian;
    public string ActiveProfileId { get; set; } = "default-full";
    public bool MinimizeToTray { get; set; } = true;
    public bool RunAtStartup { get; set; } = false;
    public int GlobalSensorPollMs { get; set; } = 500;

    public List<HotkeyBinding> Hotkeys { get; set; } = new();
    public Dictionary<string, string> CustomSensorNames { get; set; } = new();
    public List<FanSourceBinding> FanBindings { get; set; } = new();
    public PsuUserSettings Psu { get; set; } = new();
    public List<RamLatencyResult> RamBenchmarkHistory { get; set; } = new();
}
