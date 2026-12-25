using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI;

namespace StudyPad;

/// <summary>主窗口：主页（两个圆角方形按钮）→ 白板 / 笔记 / 设置（各自单独界面）；主题变化时全局换肤并同步窗口标题栏。</summary>
public sealed class MainWindow : Window
{
    public const int TabAppearance = 0;
    public const int TabPens = 1;
    public const int TabWhiteboard = 2;
    public const int TabDoc = 3;

    private readonly Grid _root = new();
    private readonly HapticEngine _haptic = new();
    private WhiteboardView? _wb;
    private NotesView? _notes;
    private SettingsView? _settings;
    private UIElement? _settingsReturn;
    private UIElement? _currentView;
    private int _settingsTab;
    private bool _settingsOpen;

    public MainWindow()
    {
        Title = "学习板 · StudyPad";
        try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1420, 880)); } catch { }
        try
        {
            string ico = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (System.IO.File.Exists(ico)) AppWindow.SetIcon(ico);
        }
        catch { }
        _root.RequestedTheme = Theme.Dark ? ElementTheme.Dark : ElementTheme.Light;
        _root.Background = Ui.Brush(Theme.Bg);
        _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), false);
        // Ctrl+O：打开 PDF（弹出文件选择器并导入直接打开；主页/白板/笔记里都能用，设置页除外）
        var openAcc = new KeyboardAccelerator { Key = VirtualKey.O, Modifiers = VirtualKeyModifiers.Control };
        openAcc.Invoked += async (_, args) =>
        {
            args.Handled = true;
            await OpenPdfViaShortcutAsync();
        };
        _root.KeyboardAccelerators.Add(openAcc);
        Content = _root;

        ApplyAccentOverrides();
        ApplyTitleBarTheme();
        ShowHome();

        Closed += (_, _) =>
        {
            try { _wb?.SaveNow(); } catch { }
            try { _notes?.SaveAndBakeOnExit(); } catch { }
        };
    }

    private void ShowHome()
    {
        Switch(new HomeView(OpenWhiteboard, OpenNotes));
    }

    private void OpenWhiteboard()
    {
        _wb ??= new WhiteboardView(_haptic, ShowHome, () => OpenSettingsFromWhiteboard(-1));
        Switch(_wb);
    }

    private void OpenNotes()
    {
        _notes ??= new NotesView(_haptic, ShowHome, () => OpenSettingsFromNotes(-1));
        Switch(_notes);
    }

    private void OpenSettingsFromWhiteboard(int tab = TabPens)
    {
        _wb?.ApplyGlobalSettings();
        _settingsReturn = _wb;
        if (tab >= 0) _settingsTab = tab;
        ShowSettings();
    }

    private void OpenSettingsFromNotes(int tab = TabPens)
    {
        _notes?.ApplyGlobalSettings();
        _settingsReturn = _notes;
        if (tab >= 0) _settingsTab = tab;
        ShowSettings();
    }

    private void ShowSettings()
    {
        _settings = new SettingsView(_haptic, _settingsTab, t => _settingsTab = t, OnThemeChangedInSettings, CloseSettings);
        _settingsOpen = true;
        Switch(_settings);
    }

    private void CloseSettings()
    {
        _settingsOpen = false;
        if (_settingsReturn == _wb) { _wb?.ApplyGlobalSettings(); Switch(_wb!); }
        else if (_settingsReturn == _notes) { _notes?.ApplyGlobalSettings(); Switch(_notes!); }
        else ShowHome();
    }

    /// <summary>设置界面按 Esc 返回上一级。</summary>
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || !_settingsOpen) return;
        e.Handled = true;
        CloseSettings();
    }

    private void OnThemeChangedInSettings()
    {
        ApplyThemeGlobally();
        ShowSettings(); // 保持当前标签重建设置页
    }

    /// <summary>亮/暗主题切换：窗口标题栏、主背景、白板、笔记、笔面板一起换。</summary>
    private void ApplyThemeGlobally()
    {
        _root.RequestedTheme = Theme.Dark ? ElementTheme.Dark : ElementTheme.Light;
        _root.Background = Ui.Brush(Theme.Bg);
        ApplyAccentOverrides();
        ApplyTitleBarTheme();
        _wb?.ApplyTheme();
        _notes?.ApplyTheme();
    }

    /// <summary>把系统强调色（按钮、滑块、开关等）统一覆盖为深紫。</summary>
    private void ApplyAccentOverrides()
    {
        Color purple = ColorHelper.FromHex("#6D28D9");
        Color purpleDeep = ColorHelper.FromHex("#5B21B6");
        Color purpleLight = ColorHelper.FromHex("#7C3AED");
        Color purpleSoft = ColorHelper.FromHex("#8B5CF6");
        Color white = ColorHelper.FromHex("#FFFFFF");

        _root.Resources["SystemAccentColor"] = purple;
        _root.Resources["SystemAccentColorLight1"] = purpleLight;
        _root.Resources["SystemAccentColorLight2"] = purpleSoft;
        _root.Resources["SystemAccentColorLight3"] = ColorHelper.FromHex("#A78BFA");
        _root.Resources["SystemAccentColorDark1"] = purpleDeep;
        _root.Resources["SystemAccentColorDark2"] = ColorHelper.FromHex("#4C1D95");
        _root.Resources["SystemAccentColorDark3"] = ColorHelper.FromHex("#3B0F7A");

        _root.Resources["AccentFillColorDefaultBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(purple);
        _root.Resources["AccentFillColorSecondaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(purpleLight);
        _root.Resources["AccentFillColorTertiaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(purpleSoft);
        _root.Resources["AccentTextFillColorPrimaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Theme.Dark ? purpleSoft : purpleDeep);
        _root.Resources["AccentTextFillColorSecondaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(purpleLight);
        _root.Resources["AccentTextFillColorTertiaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(purpleSoft);
        _root.Resources["TextOnAccentFillColorPrimaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(white);
        _root.Resources["TextOnAccentFillColorSecondaryBrush"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(white);
    }

    private void ApplyTitleBarTheme()
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported()) return;
            var tb = AppWindow.TitleBar;
            Color chrome = ColorHelper.FromHex(Theme.Chrome);
            Color text = ColorHelper.FromHex(Theme.Text);
            Color muted = ColorHelper.FromHex(Theme.TextMuted);
            Color hover = ColorHelper.FromHex(Theme.Hover);
            Color pressed = ColorHelper.FromHex(Theme.Pressed);

            tb.BackgroundColor = chrome;
            tb.ForegroundColor = text;
            tb.InactiveBackgroundColor = chrome;
            tb.InactiveForegroundColor = muted;
            tb.ButtonBackgroundColor = chrome;
            tb.ButtonForegroundColor = text;
            tb.ButtonHoverBackgroundColor = hover;
            tb.ButtonHoverForegroundColor = text;
            tb.ButtonPressedBackgroundColor = pressed;
            tb.ButtonPressedForegroundColor = text;
            tb.ButtonInactiveBackgroundColor = chrome;
            tb.ButtonInactiveForegroundColor = muted;
        }
        catch { }
    }

    /// <summary>Ctrl+O：切到笔记（如不在笔记）并弹出 PDF 选择器直接打开。</summary>
    private async Task OpenPdfViaShortcutAsync()
    {
        if (_settingsOpen) return;
        if (_currentView != _notes) OpenNotes();
        if (_notes != null) await _notes.ImportPdfAsync();
    }

    private void Switch(UIElement view)
    {
        _currentView = view;
        _root.Children.Clear();
        _root.Children.Add(view);
    }

    /// <summary>自检：依次进入白板、笔记、设置再返回主页，写 selftest.log 后退出。</summary>
    public async void RunSelfTest()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            sb.AppendLine("home ok");
            OpenWhiteboard();
            await Task.Delay(700);
            sb.AppendLine("whiteboard ok");
            ShowHome();
            await Task.Delay(200);
            OpenNotes();
            await Task.Delay(700);
            sb.AppendLine("notes ok");
            _notes?.TriggerSelfCheck();
            await Task.Delay(13000);
            sb.AppendLine("notes selfcheck: " + (_notes?.SelfCheckInfo ?? "n/a"));
            OpenSettingsFromNotes(TabPens);
            await Task.Delay(600);
            sb.AppendLine("settings ok");
            bool fs1 = App.ToggleFullScreen();
            await Task.Delay(250);
            bool fs2 = App.ToggleFullScreen();
            await Task.Delay(250);
            sb.AppendLine("fullscreen=" + fs1 + "/" + fs2);
            CloseSettings();
            await Task.Delay(300);
            ShowHome();
            await Task.Delay(200);
            sb.AppendLine("done");
        }
        catch (Exception ex)
        {
            sb.AppendLine("FAIL " + ex);
        }
        try { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "selftest.log"), sb.ToString()); } catch { }
        Application.Current.Exit();
    }
}
