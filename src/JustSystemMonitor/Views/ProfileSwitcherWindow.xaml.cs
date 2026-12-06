using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Views;

public partial class ProfileSwitcherWindow : Window
{
    private readonly App _app;
    private readonly List<MonitorProfile> _profiles = new();
    private readonly List<Border> _rowBorders = new();
    private int _selectedIndex;

    public ProfileSwitcherWindow(App app)
    {
        _app = app;
        InitializeComponent();

        TitleText.Text = _app.Loc["ProfileSwitcherTitle"];
        HintText.Text = _app.Loc["ProfileSwitcherHint"];

        Deactivated += (_, _) =>
        {
            if (IsVisible) Close();
        };

        BuildProfileRows();
    }

    private void BuildProfileRows()
    {
        ProfilesListPanel.Children.Clear();
        _profiles.Clear();
        _rowBorders.Clear();

        _profiles.AddRange(_app.Config.Profiles);
        _selectedIndex = Math.Max(0, _profiles.FindIndex(p => p.Id == _app.Config.ActiveProfile.Id));

        for (int i = 0; i < _profiles.Count; i++)
        {
            var p = _profiles[i];
            int index = i;
            bool isActive = p.Id == _app.Config.ActiveProfile.Id;

            string ovMode = !p.Overlay.Enabled
                ? "OSD: OFF"
                : p.Overlay.LayoutMode == OverlayLayoutMode.MsiVertical ? "OSD: MSI" : "OSD: Steam";
            int metricCount = p.Overlay.Metrics.Count(m => m.Enabled);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(1.2),
                Cursor = Cursors.Hand
            };

            var dock = new DockPanel();
            var keyBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(30, 32, 37)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(74, 79, 88)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("AccentSecondaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            dock.Children.Add(keyBadge);

            var badgeRight = new TextBlock
            {
                Text = $"{ovMode} ({metricCount})",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(badgeRight, Dock.Right);
            dock.Children.Add(badgeRight);

            var nameText = new TextBlock
            {
                Text = (isActive ? "● " : "") + p.Name,
                FontSize = 13.5,
                FontWeight = isActive ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            dock.Children.Add(nameText);

            rowBorder.Child = dock;
            rowBorder.MouseEnter += (_, _) => { _selectedIndex = index; UpdateSelectionHighlight(); };
            rowBorder.MouseLeftButtonDown += (_, _) => SelectAndClose(index);

            _rowBorders.Add(rowBorder);
            ProfilesListPanel.Children.Add(rowBorder);
        }

        UpdateSelectionHighlight();
    }

    private void UpdateSelectionHighlight()
    {
        for (int i = 0; i < _rowBorders.Count; i++)
        {
            bool sel = i == _selectedIndex;
            _rowBorders[i].Background = sel
                ? new SolidColorBrush(Color.FromRgb(56, 46, 36))
                : new SolidColorBrush(Color.FromRgb(43, 46, 52));
            _rowBorders[i].BorderBrush = sel
                ? (Brush)FindResource("AccentBrush")
                : new SolidColorBrush(Color.FromRgb(64, 69, 78));
        }
    }

    private void SelectAndClose(int index)
    {
        if (index >= 0 && index < _profiles.Count)
        {
            _app.Config.SetActiveProfile(_profiles[index].Id);
        }
        Close();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up)
        {
            if (_profiles.Count > 0)
            {
                _selectedIndex = (_selectedIndex - 1 + _profiles.Count) % _profiles.Count;
                UpdateSelectionHighlight();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Down)
        {
            if (_profiles.Count > 0)
            {
                _selectedIndex = (_selectedIndex + 1) % _profiles.Count;
                UpdateSelectionHighlight();
            }
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Enter or Key.Space)
        {
            SelectAndClose(_selectedIndex);
            e.Handled = true;
            return;
        }

        int num = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            _ => -1
        };
        if (num >= 0 && num < _profiles.Count)
        {
            SelectAndClose(num);
            e.Handled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
