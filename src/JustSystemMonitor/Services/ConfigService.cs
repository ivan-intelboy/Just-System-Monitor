using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// Persists application configuration, user profiles, sensor aliases, and session logs to disk.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string DataDirectory { get; }
    public string ProfilesDirectory { get; }
    public string LogsDirectory { get; }
    public string ConfigFilePath { get; }

    public AppSettings Settings { get; private set; } = new();
    public List<MonitorProfile> Profiles { get; } = new();
    public MonitorProfile ActiveProfile { get; private set; } = new();

    public event Action? ProfileChanged;

    public ConfigService()
    {
        string baseData = Path.Combine(AppContext.BaseDirectory, "Data");
        if (!IsDirectoryWritable(baseData))
        {
            baseData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JustSystemMonitor",
                "Data");
        }

        DataDirectory = baseData;
        ProfilesDirectory = Path.Combine(DataDirectory, "Profiles");
        LogsDirectory = Path.Combine(DataDirectory, "Logs");
        ConfigFilePath = Path.Combine(DataDirectory, "config.json");

        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }

    public void Load()
    {
        if (File.Exists(ConfigFilePath))
        {
            try
            {
                string json = File.ReadAllText(ConfigFilePath);
                Settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch
            {
                Settings = new AppSettings();
            }
        }

        EnsureDefaultHotkeys();
        LoadProfiles();
        SaveSettings();
    }

    public void SaveSettings()
    {
        WriteJsonAtomic(ConfigFilePath, Settings);
    }

    public void SaveProfile(MonitorProfile profile)
    {
        string path = Path.Combine(ProfilesDirectory, $"{SanitizeFileName(profile.Id)}.json");
        WriteJsonAtomic(path, profile);
    }

    public void SaveActiveProfile()
    {
        SaveProfile(ActiveProfile);
    }

    public void SetActiveProfile(string profileId)
    {
        var found = Profiles.FirstOrDefault(p => p.Id == profileId) ?? Profiles.First();
        ActiveProfile = found;
        Settings.ActiveProfileId = found.Id;
        SaveSettings();
        ProfileChanged?.Invoke();
    }

    public MonitorProfile CreateProfile(string name, MonitorProfile? cloneFrom = null)
    {
        MonitorProfile profile;
        if (cloneFrom is not null)
        {
            string serialized = JsonSerializer.Serialize(cloneFrom, JsonOptions);
            profile = JsonSerializer.Deserialize<MonitorProfile>(serialized, JsonOptions) ?? new MonitorProfile();
            profile.Id = Guid.NewGuid().ToString("N")[..10];
            profile.Name = name;
            profile.IsDefaultBase = false;
        }
        else
        {
            profile = BuildBaseFullProfile();
            profile.Id = Guid.NewGuid().ToString("N")[..10];
            profile.Name = name;
            profile.IsDefaultBase = false;
        }

        Profiles.Add(profile);
        SaveProfile(profile);
        SetActiveProfile(profile.Id);
        return profile;
    }

    public bool DeleteProfile(string profileId)
    {
        var target = Profiles.FirstOrDefault(p => p.Id == profileId);
        if (target is null || target.IsDefaultBase || Profiles.Count <= 1) return false;

        Profiles.Remove(target);
        string path = Path.Combine(ProfilesDirectory, $"{SanitizeFileName(target.Id)}.json");
        if (File.Exists(path)) File.Delete(path);

        if (ActiveProfile.Id == target.Id)
        {
            SetActiveProfile(Profiles[0].Id);
        }
        return true;
    }

    public string GetHotkeyDisplay(string actionId)
    {
        var binding = Settings.Hotkeys.FirstOrDefault(h => h.ActionId == actionId);
        return binding?.DisplayString ?? "—";
    }

    public void SetHotkey(string actionId, bool ctrl, bool alt, bool shift, int virtualKey)
    {
        var existing = Settings.Hotkeys.FirstOrDefault(h => h.ActionId == actionId);
        if (existing is null)
        {
            existing = new HotkeyBinding { ActionId = actionId };
            Settings.Hotkeys.Add(existing);
        }

        existing.Ctrl = ctrl;
        existing.Alt = alt;
        existing.Shift = shift;
        existing.VirtualKey = virtualKey;
        SaveSettings();
    }

    private void LoadProfiles()
    {
        Profiles.Clear();
        foreach (string file in Directory.EnumerateFiles(ProfilesDirectory, "*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                var profile = JsonSerializer.Deserialize<MonitorProfile>(json, JsonOptions);
                if (profile is not null && !string.IsNullOrWhiteSpace(profile.Id))
                {
                    Profiles.Add(profile);
                }
            }
            catch
            {
                // Ignore corrupted individual profile file.
            }
        }

        if (Profiles.Count == 0)
        {
            var baseProfile = BuildBaseFullProfile();
            var minimalProfile = BuildGamingMinimalProfile();
            Profiles.Add(baseProfile);
            Profiles.Add(minimalProfile);
            SaveProfile(baseProfile);
            SaveProfile(minimalProfile);
        }

        ActiveProfile = Profiles.FirstOrDefault(p => p.Id == Settings.ActiveProfileId) ?? Profiles[0];
        Settings.ActiveProfileId = ActiveProfile.Id;
    }

    private void EnsureDefaultHotkeys()
    {
        void AddIfMissing(string id, bool ctrl, bool alt, bool shift, int vk)
        {
            if (Settings.Hotkeys.All(h => h.ActionId != id))
            {
                Settings.Hotkeys.Add(new HotkeyBinding
                {
                    ActionId = id,
                    Ctrl = ctrl,
                    Alt = alt,
                    Shift = shift,
                    VirtualKey = vk
                });
            }
        }

        AddIfMissing("ToggleWindow", ctrl: false, alt: true, shift: true, vk: 0x4D);   // Alt+Shift+M
        AddIfMissing("ToggleOverlay", ctrl: false, alt: true, shift: false, vk: 0x4F);  // Alt+O
        AddIfMissing("ToggleLogger", ctrl: false, alt: false, shift: false, vk: 0x79);  // F10
        AddIfMissing("CycleProfile", ctrl: false, alt: false, shift: false, vk: 0x7A);  // F11
        AddIfMissing("ProfileMenu", ctrl: false, alt: false, shift: false, vk: 0x7B);   // F12
    }

    public static MonitorProfile BuildBaseFullProfile()
    {
        var profile = new MonitorProfile
        {
            Id = "default-full",
            Name = "Полный (Базовый)",
            IsDefaultBase = true,
            ShowAllAvailableMetrics = true,
            Overlay = new OverlaySettings
            {
                Enabled = false,
                LayoutMode = OverlayLayoutMode.MsiVertical,
                PositionPreset = OverlayPositionPreset.TopLeft,
                SensorPollIntervalMs = 500,
                GraphUpdateIntervalMs = 500,
                GraphHistorySeconds = 45,
                ZoomScale = 1.0,
                BackgroundOpacity = 0.78,
                FillBackground = true,
                TextShadow = true,
                Metrics = new List<OverlayMetricConfig>
                {
                    new() { SensorId = "FPS_CUR", Enabled = true, Order = 0, GroupLabel = "FPS", CustomLabel = "FPS", GroupColorHex = "#F48FB1", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.TextAndGraph, GraphMin = 0, GraphMax = 240 },
                    new() { SensorId = "FRAMETIME_MS", Enabled = true, Order = 1, GroupLabel = "MS", CustomLabel = "Frametime", GroupColorHex = "#FF9B42", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.Text, GraphMin = 0, GraphMax = 50 },
                    new() { SensorId = "CPU_TEMP_PKG", Enabled = true, Order = 2, GroupLabel = "CPU", CustomLabel = "Temp", GroupColorHex = "#64B5F6", ValueColorHex = "#FF9B42", RenderType = OverlayRenderType.Text },
                    new() { SensorId = "CPU_LOAD_TOTAL", Enabled = true, Order = 3, GroupLabel = "CPU", CustomLabel = "Load", GroupColorHex = "#64B5F6", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.TextAndGraph, GraphMin = 0, GraphMax = 100 },
                    new() { SensorId = "CPU_POWER_PKG", Enabled = true, Order = 4, GroupLabel = "CPU", CustomLabel = "Power", GroupColorHex = "#64B5F6", ValueColorHex = "#FFCC80", RenderType = OverlayRenderType.Text },
                    new() { SensorId = "GPU_TEMP_CORE", Enabled = true, Order = 5, GroupLabel = "GPU", CustomLabel = "Temp", GroupColorHex = "#81C784", ValueColorHex = "#FF9B42", RenderType = OverlayRenderType.Text },
                    new() { SensorId = "GPU_LOAD_CORE", Enabled = true, Order = 6, GroupLabel = "GPU", CustomLabel = "Load", GroupColorHex = "#81C784", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.Text },
                    new() { SensorId = "GPU_VRAM_USED", Enabled = true, Order = 7, GroupLabel = "MEM", CustomLabel = "VRAM", GroupColorHex = "#A5D6A7", ValueColorHex = "#FF9B42", RenderType = OverlayRenderType.Text },
                    new() { SensorId = "RAM_USED_GB", Enabled = true, Order = 8, GroupLabel = "RAM", CustomLabel = "Used", GroupColorHex = "#B39DDB", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.Text }
                }
            },
            DashboardBlocks = BuildDefaultDashboardBlocks()
        };
        return profile;
    }

    public static MonitorProfile BuildGamingMinimalProfile()
    {
        var blocks = new List<LayoutBlockConfig>
        {
            new() { BlockId = ComponentCategory.MonitorFps.ToString(), Visible = true, Order = 0 },
            new() { BlockId = ComponentCategory.Cpu.ToString(), Visible = true, Order = 1 },
            new() { BlockId = ComponentCategory.Gpu.ToString(), Visible = true, Order = 2 },
            new() { BlockId = ComponentCategory.Ram.ToString(), Visible = false, Order = 3 },
            new() { BlockId = ComponentCategory.Cooling.ToString(), Visible = false, Order = 4 },
            new() { BlockId = ComponentCategory.Motherboard.ToString(), Visible = false, Order = 5 },
            new() { BlockId = ComponentCategory.Storage.ToString(), Visible = false, Order = 6 },
            new() { BlockId = ComponentCategory.Psu.ToString(), Visible = false, Order = 7 },
            new() { BlockId = ComponentCategory.PeripheralsNet.ToString(), Visible = false, Order = 8 }
        };

        return new MonitorProfile
        {
            Id = "gaming-minimal",
            Name = "Игровой (FPS + Темп.)",
            IsDefaultBase = false,
            ShowAllAvailableMetrics = false,
            Overlay = new OverlaySettings
            {
                Enabled = false,
                LayoutMode = OverlayLayoutMode.SteamHorizontal,
                PositionPreset = OverlayPositionPreset.TopCenter,
                SensorPollIntervalMs = 250,
                GraphUpdateIntervalMs = 250,
                GraphHistorySeconds = 30,
                ZoomScale = 1.0,
                BackgroundOpacity = 0.82,
                FillBackground = true,
                TextShadow = true,
                Metrics = new List<OverlayMetricConfig>
                {
                    new() { SensorId = "FPS_CUR", Enabled = true, Order = 0, GroupLabel = "FPS", CustomLabel = "FPS", GroupColorHex = "#F48FB1", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.TextAndGraph, GraphMin = 0, GraphMax = 240 },
                    new() { SensorId = "CPU_TEMP_PKG", Enabled = true, Order = 1, GroupLabel = "CPU", CustomLabel = "Temp", GroupColorHex = "#FFCC80", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.Text },
                    new() { SensorId = "GPU_TEMP_CORE", Enabled = true, Order = 2, GroupLabel = "GPU", CustomLabel = "Temp", GroupColorHex = "#81C784", ValueColorHex = "#FFFFFF", RenderType = OverlayRenderType.Text }
                }
            },
            DashboardBlocks = blocks
        };
    }

    public static List<LayoutBlockConfig> BuildDefaultDashboardBlocks()
    {
        var categories = Enum.GetValues<ComponentCategory>();
        var list = new List<LayoutBlockConfig>(categories.Length);
        for (int i = 0; i < categories.Length; i++)
        {
            list.Add(new LayoutBlockConfig
            {
                BlockId = categories[i].ToString(),
                Visible = true,
                Collapsed = false,
                Order = i,
                Scale = 1.0,
                Opacity = 1.0
            });
        }
        return list;
    }

    private static void WriteJsonAtomic<T>(string targetPath, T obj)
    {
        string temp = targetPath + ".tmp";
        string json = JsonSerializer.Serialize(obj, JsonOptions);
        File.WriteAllText(temp, json);
        File.Move(temp, targetPath, overwrite: true);
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name;
    }
}
