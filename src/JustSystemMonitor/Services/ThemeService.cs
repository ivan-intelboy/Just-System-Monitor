using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// Manages gray+orange default theme, presets, and live color customization across WPF resources.
/// </summary>
public sealed class ThemeService
{
    public static readonly IReadOnlyDictionary<string, ThemeSettings> Presets = new Dictionary<string, ThemeSettings>
    {
        ["DefaultOrange"] = new ThemeSettings
        {
            PresetName = "DefaultOrange",
            WindowBackground = "#24262A",
            PanelBackground = "#2D3035",
            CardBackground = "#34383E",
            CardBorder = "#4A4F58",
            AccentColor = "#F27A1A",
            AccentSecondary = "#FF9B42",
            TextPrimary = "#F4F5F7",
            TextSecondary = "#B6BCC6",
            DangerColor = "#E5484D",
            SuccessColor = "#46A758"
        },
        ["AmdCrimson"] = new ThemeSettings
        {
            PresetName = "AmdCrimson",
            WindowBackground = "#1B1C1F",
            PanelBackground = "#24262A",
            CardBackground = "#2E3036",
            CardBorder = "#44474F",
            AccentColor = "#E03131",
            AccentSecondary = "#FF6B6B",
            TextPrimary = "#F8F9FA",
            TextSecondary = "#ADB5BD",
            DangerColor = "#FF4D4F",
            SuccessColor = "#40C057"
        },
        ["CyberCyan"] = new ThemeSettings
        {
            PresetName = "CyberCyan",
            WindowBackground = "#21252B",
            PanelBackground = "#282C34",
            CardBackground = "#323842",
            CardBorder = "#4B5263",
            AccentColor = "#00B4D8",
            AccentSecondary = "#48CAE4",
            TextPrimary = "#F1F5F9",
            TextSecondary = "#94A3B8",
            DangerColor = "#F43F5E",
            SuccessColor = "#10B981"
        },
        ["StealthMono"] = new ThemeSettings
        {
            PresetName = "StealthMono",
            WindowBackground = "#262626",
            PanelBackground = "#303030",
            CardBackground = "#3A3A3A",
            CardBorder = "#525252",
            AccentColor = "#E5E5E5",
            AccentSecondary = "#A3A3A3",
            TextPrimary = "#FAFAFA",
            TextSecondary = "#A3A3A3",
            DangerColor = "#EF4444",
            SuccessColor = "#22C55E"
        },
        ["MintSlate"] = new ThemeSettings
        {
            PresetName = "MintSlate",
            WindowBackground = "#232829",
            PanelBackground = "#2B3234",
            CardBackground = "#353E40",
            CardBorder = "#4D595C",
            AccentColor = "#2EC4B6",
            AccentSecondary = "#72EFDD",
            TextPrimary = "#F1F5F5",
            TextSecondary = "#A4B3B6",
            DangerColor = "#EF476F",
            SuccessColor = "#06D6A0"
        }
    };

    public ThemeSettings CurrentTheme { get; private set; } = new();

    public void ApplyTheme(ThemeSettings theme)
    {
        CurrentTheme = theme;
        var res = Application.Current.Resources;
        SetBrush(res, "WindowBgBrush", theme.WindowBackground, "#2B2D30");
        SetBrush(res, "PanelBgBrush", theme.PanelBackground, "#34373C");
        SetBrush(res, "CardBgBrush", theme.CardBackground, "#3E4147");
        SetBrush(res, "CardBorderBrush", theme.CardBorder, "#555962");
        SetBrush(res, "AccentBrush", theme.AccentColor, "#F27A1A");
        SetBrush(res, "AccentSecondaryBrush", theme.AccentSecondary, "#FF9B42");
        SetBrush(res, "TextPrimaryBrush", theme.TextPrimary, "#F4F5F7");
        SetBrush(res, "TextSecondaryBrush", theme.TextSecondary, "#B2B7BF");
        SetBrush(res, "DangerBrush", theme.DangerColor, "#E5484D");
        SetBrush(res, "SuccessBrush", theme.SuccessColor, "#46A758");
    }

    public static ThemeSettings ClonePreset(string presetName)
    {
        var source = Presets.TryGetValue(presetName, out var p) ? p : Presets["DefaultOrange"];
        return new ThemeSettings
        {
            PresetName = source.PresetName,
            WindowBackground = source.WindowBackground,
            PanelBackground = source.PanelBackground,
            CardBackground = source.CardBackground,
            CardBorder = source.CardBorder,
            AccentColor = source.AccentColor,
            AccentSecondary = source.AccentSecondary,
            TextPrimary = source.TextPrimary,
            TextSecondary = source.TextSecondary,
            DangerColor = source.DangerColor,
            SuccessColor = source.SuccessColor
        };
    }

    public static Color ParseColor(string hex, string fallbackHex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return (Color)ColorConverter.ConvertFromString(fallbackHex);
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex, string fallback)
    {
        var color = ParseColor(hex, fallback);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }
}
