using System;
using System.Collections.Generic;
using System.ComponentModel;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// Instantaneous RU/EN localization provider with dynamic binding support.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    private AppLanguage _language = AppLanguage.Russian;

    private static readonly Dictionary<string, (string Ru, string En)> Strings = new()
    {
        ["AppTitle"] = ("Just System Monitor — Beta 1", "Just System Monitor — Beta 1"),
        ["WelcomeTitle"] = ("ДОБРО ПОЖАЛОВАТЬ!", "WELCOME!"),
        ["WelcomeSubtitle"] = ("Минималистичный мониторинг железа, логирование и настраиваемый оверлей", "Minimalist hardware monitoring, session logging & customizable overlay"),
        ["SwitchLanguageLink"] = ("Continue in English", "Продолжить на русском"),
        ["ConfigureHotkeysArrow"] = ("Настройте горячие клавиши  →", "Configure Hotkeys  →"),
        ["SkipForLater"] = ("Пропустить и настроить позже", "Skip and configure later"),
        ["HotkeysTitle"] = ("Настройка горячих клавиш", "Hotkey Setup"),
        ["HotkeysDesc"] = ("Кликните на поле и нажмите нужную комбинацию клавиш (как в AMD Adrenalin). Можно изменить позже в Настройках.", "Click a box and press your desired key combo (just like AMD Adrenalin). You can change this later in Settings."),
        ["HotkeyToggleWindow"] = ("Открыть / скрыть окно приложения", "Show / Hide App Window"),
        ["HotkeyToggleOverlay"] = ("Включить / выключить оверлей", "Toggle Overlay ON / OFF"),
        ["HotkeyToggleLogger"] = ("Начать / остановить журнал", "Start / Stop Session Log"),
        ["HotkeyCycleProfile"] = ("Следующий конфиг (профиль)", "Cycle Next Profile"),
        ["HotkeyProfileMenu"] = ("Меню выбора конфига / оверлея", "Open Quick Profile Switcher Menu"),
        ["ProfileSwitcherTitle"] = ("Выбор конфига и оверлея", "Switch Profile & Overlay"),
        ["ProfileSwitcherHint"] = ("Клик мышкой, 1–9 или ↑↓ + Enter  •  Esc — закрыть", "Click, press 1–9 or ↑↓ + Enter  •  Esc to close"),
        ["SaveAndStart"] = ("Сохранить и начать", "Save & Start"),
        ["Back"] = ("← Назад", "← Back"),
        ["PressKeysPrompt"] = ("Нажмите клавиши...", "Press keys..."),
        ["Clear"] = ("Очистить", "Clear"),

        // Top Bar
        ["ConfigButton"] = ("конфиг", "config"),
        ["JournalStart"] = ("Журнал", "Log"),
        ["JournalStop"] = ("Стоп", "Stop"),
        ["JournalPreview"] = ("Предпросмотр", "Preview"),
        ["AdvancedTab"] = ("Доп. показатели", "Advanced"),
        ["DashboardTab"] = ("Мониторинг", "Dashboard"),
        ["SettingsBtn"] = ("Настройки", "Settings"),
        ["LayoutEditBtn"] = ("Раскладка", "Layout"),
        ["LayoutEditDone"] = ("Готово ✓", "Done ✓"),
        ["OverlayQuickToggle"] = ("Оверлей", "Overlay"),
        ["FirstRunConfigTip"] = ("Базовый конфиг показывает все доступные датчики.\nНажмите «конфиг», чтобы настроить свой набор показателей, графики и вид!", "The default config shows all available sensors.\nClick «config» to customize your own metrics, graphs, and look!"),
        ["GotIt"] = ("Понятно", "Got it"),

        // Config menu
        ["NewProfile"] = ("+ Новый конфиг", "+ New Profile"),
        ["EditProfile"] = ("Настроить текущий конфиг", "Edit Active Profile"),
        ["DuplicateProfile"] = ("Дублировать конфиг", "Duplicate Profile"),
        ["DeleteProfile"] = ("Удалить конфиг", "Delete Profile"),
        ["ProfileNamePrompt"] = ("Название нового конфига:", "New profile name:"),

        // Dashboard & Cards
        ["ExpandMetrics"] = ("расшир.", "more"),
        ["CollapseMetrics"] = ("меньше", "less"),
        ["SearchSensors"] = ("Поиск датчика...", "Search sensor..."),
        ["OverlaySettingsTitle"] = ("Настройки оверлея", "Overlay Settings"),
        ["ShowOverlay"] = ("Показать оверлей", "Show Overlay"),
        ["OverlayMode"] = ("Вид оверлея", "Overlay Mode"),
        ["ModeMsi"] = ("MSI (Столбец)", "MSI (Vertical)"),
        ["ModeSteam"] = ("Steam (Полоса)", "Steam (Top Bar)"),
        ["PollIntervalMs"] = ("Опрос оверлея", "Overlay Poll"),
        ["GraphIntervalMs"] = ("График оверлея", "Overlay Graph"),
        ["TopGraphInterval"] = ("Графики:", "Graphs:"),
        ["GraphsOn"] = ("Графики: ВКЛ", "Graphs: ON"),
        ["GraphsOff"] = ("Графики: ВЫКЛ", "Graphs: OFF"),
        ["GraphSeconds"] = ("Длина графика (сек)", "Graph Window (sec)"),
        ["ZoomScale"] = ("Масштаб оверлея", "Overlay Zoom"),
        ["BgOpacity"] = ("Прозрачность фона", "Background Opacity"),
        ["FillBackground"] = ("Заливка фона", "Background Fill"),
        ["TextShadow"] = ("Тень текста", "Text Shadow"),
        ["OvShowGraphs"] = ("Графики в оверлее", "Overlay Graphs"),
        ["OvShowLabels"] = ("Подписи метрик", "Metric Labels"),
        ["OvStackVertical"] = ("Показатели в столбик", "Stack Group Metrics"),
        ["GraphShort"] = ("График", "Graph"),
        ["PositionPreset"] = ("Позиция", "Position"),
        ["DragOverlayHud"] = ("Двигать оверлей мышкой", "Drag Overlay HUD"),
        ["ColorPreset"] = ("Цветовая схема", "Color Palette"),
        ["ActiveOverlayMetrics"] = ("Показатели в оверлее", "Overlay Metrics"),
        ["RenderMode"] = ("Отображение", "Display"),
        ["GroupTag"] = ("Группа", "Group"),
        ["GroupColor"] = ("Цвет группы", "Group Color"),
        ["ValueColor"] = ("Цвет цифр", "Value Color"),
        ["GraphLimits"] = ("Мин / Макс графика", "Graph Min / Max"),
        ["WarningAt"] = ("Порог тревоги", "Warn Threshold"),

        // Categories
        ["Cat_Cpu"] = ("Процессор (CPU)", "Processor (CPU)"),
        ["Cat_Gpu"] = ("Видеокарта (GPU)", "Graphics (GPU)"),
        ["Cat_Ram"] = ("Оперативная память", "Memory (RAM)"),
        ["Cat_Motherboard"] = ("Материнская плата", "Motherboard"),
        ["Cat_Cooling"] = ("Охлаждение и вентиляторы", "Cooling & Fans"),
        ["Cat_Storage"] = ("Накопители (SSD / HDD)", "Storage (SSD / HDD)"),
        ["Cat_Psu"] = ("Блок питания (PSU)", "Power Supply (PSU)"),
        ["Cat_MonitorFps"] = ("Монитор и FPS", "Display & FPS"),
        ["Cat_PeripheralsNet"] = ("Периферия и Сеть", "Peripherals & Net"),

        // Context Menu & Layout
        ["CtxAddToOverlay"] = ("Добавить в оверлей / убрать", "Toggle in Overlay"),
        ["CtxPinPrimary"] = ("Сделать главным на карточке", "Pin as Card Main"),
        ["CtxPinGraph"] = ("Вывести на график карточки", "Pin to Card Graph"),
        ["CtxRenameSensor"] = ("Переименовать датчик", "Rename Sensor"),
        ["CtxHideSensor"] = ("Скрыть показатель (-)", "Hide Metric (-)"),
        ["CtxFavorite"] = ("В избранное", "Toggle Favorite"),
        ["LayoutModeBanner"] = ("Режим раскладки (как в играх): двигайте карточки кнопками ↑↓, меняйте размер, прозрачность и скрывайте лишние блоки (-).", "HUD Layout Mode: reorder cards with ↑↓, adjust scale & opacity, or collapse/hide sections (-)."),
        ["RestoreCollapsed"] = ("Показать скрытые блоки", "Restore Hidden Blocks"),

        // Session Logger
        ["SessionLoggerTitle"] = ("Журнал и предпросмотр сессий", "Session Logger & Preview"),
        ["SessionSelectMetrics"] = ("Показатели для записи в журнал", "Metrics to Record"),
        ["SessionHistory"] = ("Сохранённые сессии", "Recorded Sessions"),
        ["StartRecording"] = ("● Начать запись", "● Start Recording"),
        ["StopRecording"] = ("■ Остановить запись", "■ Stop Recording"),
        ["ExportCsv"] = ("Экспорт CSV", "Export CSV"),
        ["ExportJson"] = ("Экспорт JSON", "Export JSON"),
        ["ExportPng"] = ("Сохранить график PNG", "Save Chart PNG"),

        // Advanced Metrics
        ["AdvFans"] = ("Кривые вентиляторов (Темп ↔ Обороты)", "Fan Curves (Temp ↔ RPM)"),
        ["AdvRam"] = ("Тест задержки ОЗУ (нс)", "RAM Latency Test (ns)"),
        ["AdvSync"] = ("Герцовка монитора vs FPS", "Monitor Hz vs FPS Sync"),
        ["AdvInput"] = ("Инпут-лаг, мышь и заряд девайсов", "Input Lag, Mouse Hz & Battery"),
        ["AdvPsu"] = ("Блок питания: КПД и потери", "PSU Efficiency & Heat Loss"),
        ["RunRamTest"] = ("Запустить тест ОЗУ (~1 сек)", "Run RAM Latency Test (~1s)"),

        // Settings
        ["SettingsTitle"] = ("Настройки приложения", "Application Settings"),
        ["ThemeSection"] = ("Тема оформления (Серый + Оранжевый и др.)", "Theme & Colors"),
        ["LanguageSection"] = ("Язык интерфейса", "Interface Language"),
        ["PsuSection"] = ("Параметры блока питания (для расчёта КПД)", "PSU Settings (for Efficiency Estimation)"),
        ["BehaviorSection"] = ("Система и автозапуск", "System & Startup")
    };

    public AppLanguage Language
    {
        get => _language;
        set
        {
            if (_language != value)
            {
                _language = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
                LanguageChanged?.Invoke();
            }
        }
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (Strings.TryGetValue(key, out var pair))
        {
            return _language == AppLanguage.Russian ? pair.Ru : pair.En;
        }
        return key;
    }

    public string GetCategoryName(ComponentCategory category) => Get($"Cat_{category}");

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;
}
