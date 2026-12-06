using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Views;

public partial class ProfileEditorWindow : Window
{
    private readonly App _app;
    private readonly MonitorProfile _profile;
    private readonly Dictionary<string, CheckBox> _cardChecks = new();
    private readonly Dictionary<string, CheckBox> _sensorChecks = new();

    public ProfileEditorWindow(App app, MonitorProfile profile)
    {
        _app = app;
        _profile = profile;
        InitializeComponent();

        bool ru = _app.Loc.Language == AppLanguage.Russian;
        Title = ru ? "Редактор конфига" : "Profile Editor";
        HeaderTitle.Text = ru ? $"Настройка конфига: {profile.Name}" : $"Edit Profile: {profile.Name}";
        NameLabel.Text = ru ? "Название:" : "Name:";
        ShowAllSensorsCheck.Content = ru ? "Показывать все доступные датчики (полный режим)" : "Show all available sensors (Full mode)";
        CardsHeader.Text = ru ? "Разделы на главном экране" : "Dashboard Component Cards";
        FavoritesHeader.Text = ru ? "Выбранные датчики (для режима без полного списка и избранного)" : "Selected Metrics (for Custom Mode & Favorites)";
        DeleteBtn.Content = ru ? "Удалить конфиг" : "Delete Profile";
        DeleteBtn.IsEnabled = !profile.IsDefaultBase && _app.Config.Profiles.Count > 1;

        ProfileNameBox.Text = profile.Name;
        ShowAllSensorsCheck.IsChecked = profile.ShowAllAvailableMetrics;

        PopulateCardCheckboxes();
        PopulateSensorCheckboxes(string.Empty);
    }

    private void PopulateCardCheckboxes()
    {
        CardsCheckPanel.Children.Clear();
        _cardChecks.Clear();

        if (_profile.DashboardBlocks.Count == 0)
        {
            _profile.DashboardBlocks = Services.ConfigService.BuildDefaultDashboardBlocks();
        }

        foreach (var block in _profile.DashboardBlocks.OrderBy(b => b.Order))
        {
            string label = Enum.TryParse<ComponentCategory>(block.BlockId, out var cat)
                ? _app.Loc.GetCategoryName(cat)
                : block.BlockId;
            var cb = new CheckBox
            {
                Content = label,
                IsChecked = block.Visible,
                Margin = new Thickness(0, 4, 0, 4)
            };
            _cardChecks[block.BlockId] = cb;
            CardsCheckPanel.Children.Add(cb);
        }
    }

    private void PopulateSensorCheckboxes(string filter)
    {
        SensorsCheckPanel.Children.Clear();
        _sensorChecks.Clear();

        var sensors = _app.Monitor.GetSensorsSnapshot();
        var favSet = new HashSet<string>(_profile.FavoriteSensorIds, StringComparer.OrdinalIgnoreCase);

        foreach (var s in sensors)
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !s.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !s.Category.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var cb = new CheckBox
            {
                Content = $"[{s.Category}] {s.DisplayName} ({s.FormattedValue} {s.Unit})",
                IsChecked = favSet.Contains(s.Id),
                Margin = new Thickness(0, 3, 0, 3)
            };
            _sensorChecks[s.Id] = cb;
            SensorsCheckPanel.Children.Add(cb);
        }
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        PopulateSensorCheckboxes(SensorFilterBox.Text);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_app.Config.DeleteProfile(_profile.Id))
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ProfileNameBox.Text))
        {
            _profile.Name = ProfileNameBox.Text.Trim();
        }
        _profile.ShowAllAvailableMetrics = ShowAllSensorsCheck.IsChecked == true;

        foreach (var block in _profile.DashboardBlocks)
        {
            if (_cardChecks.TryGetValue(block.BlockId, out var cb))
            {
                block.Visible = cb.IsChecked == true;
            }
        }

        var selectedFavs = new HashSet<string>(_profile.FavoriteSensorIds, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, cb) in _sensorChecks)
        {
            if (cb.IsChecked == true) selectedFavs.Add(id);
            else selectedFavs.Remove(id);
        }
        _profile.FavoriteSensorIds = selectedFavs.ToList();

        _app.Config.SaveProfile(_profile);
        _app.Config.SetActiveProfile(_profile.Id);
        DialogResult = true;
        Close();
    }
}
