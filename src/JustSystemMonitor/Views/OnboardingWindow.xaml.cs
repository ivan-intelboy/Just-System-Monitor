using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JustSystemMonitor.Models;
using JustSystemMonitor.Services;

namespace JustSystemMonitor.Views;

public partial class OnboardingWindow : Window
{
    private readonly App _app;
    private readonly Dictionary<string, TextBox> _hotkeyBoxes = new();
    private string? _capturingActionId;

    public OnboardingWindow(App app)
    {
        _app = app;
        InitializeComponent();
        RefreshLocalizedText();
        BuildHotkeyRows();
    }

    private void RefreshLocalizedText()
    {
        var l = _app.Loc;
        Title = l["AppTitle"];
        ChromeTitleText.Text = l["AppTitle"];
        WelcomeHeadingText.Text = l["WelcomeTitle"];
        WelcomeSubtitleText.Text = l["WelcomeSubtitle"];
        SwitchLangText.Text = "🌐  " + l["SwitchLanguageLink"];
        GoHotkeysText.Text = l["ConfigureHotkeysArrow"];
        SkipAllText.Text = l["SkipForLater"];
        HotkeysTitleText.Text = l["HotkeysTitle"];
        HotkeysDescText.Text = l["HotkeysDesc"];
        BackBtn.Content = l["Back"];
        SkipStep2Btn.Content = l["SkipForLater"];
        SaveFinishBtn.Content = l["SaveAndStart"];
        BuildHotkeyRows();
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void BuildHotkeyRows()
    {
        HotkeysRowsPanel.Children.Clear();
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
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };

            var label = new TextBlock
            {
                Text = _app.Loc[key],
                Foreground = Brushes.White,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            };

            var clearBtn = new Button
            {
                Content = _app.Loc["Clear"],
                Style = (Style)FindResource("MinimalButtonStyle"),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(8, 0, 0, 0)
            };
            clearBtn.Click += (_, _) =>
            {
                _app.Config.SetHotkey(id, false, false, false, 0);
                if (_hotkeyBoxes.TryGetValue(id, out var tb)) tb.Text = "—";
            };
            DockPanel.SetDock(clearBtn, Dock.Right);

            var box = new TextBox
            {
                Width = 180,
                IsReadOnly = true,
                TextAlignment = TextAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentSecondaryBrush"),
                Text = _app.Config.GetHotkeyDisplay(id),
                Cursor = Cursors.Hand
            };
            box.GotFocus += (_, _) =>
            {
                _capturingActionId = id;
                box.Text = _app.Loc["PressKeysPrompt"];
            };
            box.LostFocus += (_, _) =>
            {
                if (_capturingActionId == id) _capturingActionId = null;
                box.Text = _app.Config.GetHotkeyDisplay(id);
            };
            box.PreviewKeyDown += OnHotkeyPreviewKeyDown;
            DockPanel.SetDock(box, Dock.Right);

            _hotkeyBoxes[id] = box;
            row.Children.Add(clearBtn);
            row.Children.Add(box);
            row.Children.Add(label);
            HotkeysRowsPanel.Children.Add(row);
        }
    }

    private void OnHotkeyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturingActionId is null) return;
        e.Handled = true;
        if (HotkeyService.TryExtractKeyCombo(e, out bool ctrl, out bool alt, out bool shift, out int vk))
        {
            _app.Config.SetHotkey(_capturingActionId, ctrl, alt, shift, vk);
            if (_hotkeyBoxes.TryGetValue(_capturingActionId, out var box))
            {
                box.Text = _app.Config.GetHotkeyDisplay(_capturingActionId);
            }
            _capturingActionId = null;
            Keyboard.ClearFocus();
        }
    }

    private void OnSwitchLanguageClick(object sender, RoutedEventArgs e)
    {
        var next = _app.Loc.Language == AppLanguage.Russian ? AppLanguage.English : AppLanguage.Russian;
        _app.Loc.Language = next;
        _app.Config.Settings.Language = next;
        _app.Config.SaveSettings();
        RefreshLocalizedText();
    }

    private void OnGoToHotkeysClick(object sender, RoutedEventArgs e)
    {
        WelcomeStepPanel.Visibility = Visibility.Collapsed;
        HotkeysStepPanel.Visibility = Visibility.Visible;
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        HotkeysStepPanel.Visibility = Visibility.Collapsed;
        WelcomeStepPanel.Visibility = Visibility.Visible;
    }

    private void OnSkipOnboardingClick(object sender, RoutedEventArgs e)
    {
        CompleteAndClose();
    }

    private void OnSaveAndStartClick(object sender, RoutedEventArgs e)
    {
        _app.Hotkeys.ApplyBindings(_app.Config.Settings.Hotkeys);
        CompleteAndClose();
    }

    private void CompleteAndClose()
    {
        _app.Config.Settings.OnboardingCompleted = true;
        _app.Config.SaveSettings();
        DialogResult = true;
        Close();
    }
}
