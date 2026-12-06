using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JustSystemMonitor.Models;
using JustSystemMonitor.Services;

namespace JustSystemMonitor.Views;

public partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly Dictionary<string, TextBox> _hotkeyBoxes = new();
    private string? _capturingActionId;
    private bool _loading;

    public SettingsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        LoadValues();
    }

    private void LoadValues()
    {
        _loading = true;
        bool ru = _app.Loc.Language == AppLanguage.Russian;

        Title = _app.Loc["SettingsTitle"];
        TitleText.Text = _app.Loc["SettingsTitle"];
        LangHeader.Text = _app.Loc["LanguageSection"];
        ThemeHeader.Text = _app.Loc["ThemeSection"];
        HotkeysHeader.Text = _app.Loc["HotkeysTitle"];
        PsuHeader.Text = _app.Loc["PsuSection"];
        SysHeader.Text = _app.Loc["BehaviorSection"];
        MinimizeTrayCheck.Content = ru
            ? "Сворачивать в системный трей при закрытии окна (горячие клавиши и журнал продолжат работать)"
            : "Minimize to System Tray on close (hotkeys & logger stay active)";
        ShowWelcomeBtn.Content = ru ? "Открыть экран приветствия" : "Preview Welcome Screen";
        ApplyColorsBtn.Content = ru ? "Применить свои цвета" : "Apply Custom Colors";
        SaveBtn.Content = ru ? "Сохранить" : "Save";
        CancelBtn.Content = ru ? "Закрыть" : "Close";

        LanguageCombo.SelectedIndex = _app.Loc.Language == AppLanguage.Russian ? 0 : 1;

        var theme = _app.Config.ActiveProfile.Theme;
        AccentHexBox.Text = theme.AccentColor;
        WindowHexBox.Text = theme.WindowBackground;
        CardHexBox.Text = theme.CardBackground;

        foreach (ComboBoxItem item in ThemePresetCombo.Items)
        {
            if ((string)item.Tag == theme.PresetName)
            {
                ThemePresetCombo.SelectedItem = item;
                break;
            }
        }

        PsuCertCombo.ItemsSource = Enum.GetValues<PsuCertification>();
        PsuCertCombo.SelectedItem = _app.Config.Settings.Psu.Certification;
        PsuWattBox.Text = _app.Config.Settings.Psu.RatedWattage.ToString();
        PsuOverheadBox.Text = _app.Config.Settings.Psu.BasePlatformOverheadWatts.ToString("0");
        MinimizeTrayCheck.IsChecked = _app.Config.Settings.MinimizeToTray;

        BuildHotkeyRows();
        _loading = false;
    }

    private void BuildHotkeyRows()
    {
        HotkeysPanel.Children.Clear();
        _hotkeyBoxes.Clear();

        var items = new (string Id, string LabelKey)[]
        {
            ("ToggleWindow", "HotkeyToggleWindow"),
            ("ToggleOverlay", "HotkeyToggleOverlay"),
            ("ToggleLogger", "HotkeyToggleLogger"),
            ("ProfileMenu", "HotkeyProfileMenu"),
            ("CycleProfile", "HotkeyCycleProfile")
        };

        foreach (var (id, key) in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var clearBtn = new Button
            {
                Content = _app.Loc["Clear"],
                Style = (Style)FindResource("MinimalButtonStyle"),
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(8, 4, 8, 4)
            };
            clearBtn.Click += (_, _) =>
            {
                _app.Config.SetHotkey(id, false, false, false, 0);
                _hotkeyBoxes[id].Text = "—";
            };
            DockPanel.SetDock(clearBtn, Dock.Right);

            var box = new TextBox
            {
                Width = 160,
                IsReadOnly = true,
                TextAlignment = TextAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentSecondaryBrush"),
                Text = _app.Config.GetHotkeyDisplay(id),
                Cursor = Cursors.Hand
            };
            box.GotFocus += (_, _) => { _capturingActionId = id; box.Text = _app.Loc["PressKeysPrompt"]; };
            box.LostFocus += (_, _) => { if (_capturingActionId == id) _capturingActionId = null; box.Text = _app.Config.GetHotkeyDisplay(id); };
            box.PreviewKeyDown += (s, e) =>
            {
                if (_capturingActionId is null) return;
                e.Handled = true;
                if (HotkeyService.TryExtractKeyCombo(e, out bool ctrl, out bool alt, out bool shift, out int vk))
                {
                    _app.Config.SetHotkey(_capturingActionId, ctrl, alt, shift, vk);
                    box.Text = _app.Config.GetHotkeyDisplay(_capturingActionId);
                    _capturingActionId = null;
                    Keyboard.ClearFocus();
                }
            };
            DockPanel.SetDock(box, Dock.Right);

            _hotkeyBoxes[id] = box;
            row.Children.Add(clearBtn);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = _app.Loc[key], VerticalAlignment = VerticalAlignment.Center });
            HotkeysPanel.Children.Add(row);
        }
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedItem is not ComboBoxItem item) return;
        var lang = (string)item.Tag == "English" ? AppLanguage.English : AppLanguage.Russian;
        _app.Loc.Language = lang;
        _app.Config.Settings.Language = lang;
        _app.Config.SaveSettings();
        LoadValues();
    }

    private void OnThemePresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemePresetCombo.SelectedItem is not ComboBoxItem item) return;
        string preset = (string)item.Tag;
        var cloned = ThemeService.ClonePreset(preset);
        _app.Config.ActiveProfile.Theme = cloned;
        _app.Theme.ApplyTheme(cloned);
        _app.Config.SaveActiveProfile();

        AccentHexBox.Text = cloned.AccentColor;
        WindowHexBox.Text = cloned.WindowBackground;
        CardHexBox.Text = cloned.CardBackground;
    }

    private void OnApplyCustomColorsClick(object sender, RoutedEventArgs e)
    {
        var t = _app.Config.ActiveProfile.Theme;
        t.PresetName = "Custom";
        t.AccentColor = AccentHexBox.Text.Trim();
        t.AccentSecondary = AccentHexBox.Text.Trim();
        t.WindowBackground = WindowHexBox.Text.Trim();
        t.CardBackground = CardHexBox.Text.Trim();
        _app.Theme.ApplyTheme(t);
        _app.Config.SaveActiveProfile();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(PsuWattBox.Text, out int watts) && watts >= 200)
            _app.Config.Settings.Psu.RatedWattage = watts;
        if (PsuCertCombo.SelectedItem is PsuCertification cert)
            _app.Config.Settings.Psu.Certification = cert;
        if (double.TryParse(PsuOverheadBox.Text, out double ovh) && ovh >= 0)
            _app.Config.Settings.Psu.BasePlatformOverheadWatts = ovh;

        _app.Config.Settings.MinimizeToTray = MinimizeTrayCheck.IsChecked == true;
        _app.Config.SaveSettings();
        _app.Config.SaveActiveProfile();
        _app.Hotkeys.ApplyBindings(_app.Config.Settings.Hotkeys);
        Close();
    }

    private void OnShowWelcomeClick(object sender, RoutedEventArgs e)
    {
        var onboarding = new OnboardingWindow(_app) { Owner = this };
        onboarding.ShowDialog();
        LoadValues();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
