using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudyPad;

/// <summary>白板：无限画布 + 悬浮笔面板 + 触觉。无顶部栏，返回只在悬浮栏。</summary>
public sealed class WhiteboardView : Grid
{
    private readonly InkSurface _surface;
    private readonly PenPalette _palette;
    private readonly HapticEngine _haptic;
    private readonly Canvas _overlay;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private bool _dirty;

    public WhiteboardView(HapticEngine haptic, Action onBack, Action onOpenSettings)
    {
        _haptic = haptic;
        _palette = new PenPalette(_haptic);
        Background = Ui.Brush(Theme.Bg);

        // 画布铺满整个界面（无顶部栏）
        _surface = new InkSurface(true);
        _surface.SetCanvasTheme(AppSettings.DarkCanvas);
        Children.Add(_surface);

        _overlay = new Canvas();
        Children.Add(_overlay);
        _overlay.Children.Add(_palette);
        Canvas.SetLeft(_palette, 22);
        Canvas.SetTop(_palette, 16);

        // 恢复上次内容
        var (strokes, ox, oy, zoom) = LibraryStore.LoadWhiteboard();
        _surface.SetView(ox, oy, zoom);
        _surface.SetStrokes(strokes);

        // 面板与触觉
        _palette.SettingsChanged += ApplyPalette;
        _palette.UndoClicked += () => _surface.Undo();
        _palette.RedoClicked += () => _surface.Redo();
        _palette.FullscreenClicked += () => _palette.SetFullscreen(App.ToggleFullScreen());
        _palette.BackRequested += () => { SaveNow(); onBack(); };
        _palette.SettingsRequested += onOpenSettings;
        _palette.ClearRequested += () => _surface.ClearAllWithUndo();
        ApplyPalette();

        _surface.PenContact += pt => _haptic.TryAttach(pt);
        _surface.StrokeStarted += t => _haptic.BeginStroke(InkSurface.HapticToolKey(t));
        _surface.StrokeEnded += () => _haptic.EndStroke();
        _surface.Changed += MarkDirty;
        _surface.ViewChanged += MarkDirty;

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
    }

    /// <summary>从设置界面返回后应用全局设置（底色、当前笔、默认粗细等）。</summary>
    public void ApplyGlobalSettings()
    {
        _palette.RefreshFromSettings();
        _surface.SetCanvasTheme(AppSettings.DarkCanvas);
        _surface.SetPattern(AppSettings.WhiteboardPattern);
        ApplyPalette();
    }

    /// <summary>亮/暗主题切换后换肤。</summary>
    public void ApplyTheme()
    {
        Background = Ui.Brush(Theme.Bg);
        _surface.SetCanvasTheme(AppSettings.DarkCanvas);
        _surface.SetPattern(AppSettings.WhiteboardPattern);
        _palette.ApplyTheme();
    }

    private void ApplyPalette()
    {
        _surface.SetTool(InkSurface.ParseTool(AppSettings.Tool), _palette.Color, _palette.StrokeWidth);
        _haptic.Enabled = AppSettings.HapticEnabled;
    }

    private void MarkDirty()
    {
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        if (!_dirty) return;
        _dirty = false;
        var (ox, oy, zoom) = _surface.GetView();
        LibraryStore.SaveWhiteboard(_surface.GetStrokes(), ox, oy, zoom);
    }
}
