using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace StudyPad;

/// <summary>
/// 悬浮笔面板（可拖动）：
///  ⋮⋮ 拖动 · 返回 · 各支笔(色点切换) · 橡皮(二级：清屏) · 颜色(调色盘二级) · 粗细(图标，二级无级调节框) · ↶ ↷ · 全屏 · 设置(最右)
///  所有可点项带笔悬浮(Hover)/点按(Click)触觉 + 悬停/按下视觉；白板与笔记通用。
/// </summary>
public sealed class PenPalette : UserControl
{
    public uint Color { get; private set; } = 0xFFF2F2F4;
    public double StrokeWidth { get; private set; } = 3.5;
    public bool IsFullscreen { get; private set; }

    public event Action? SettingsChanged;
    public event Action? UndoClicked;
    public event Action? RedoClicked;
    public event Action? FullscreenClicked;
    public event Action? BackRequested;
    public event Action? SettingsRequested;
    public event Action? ClearRequested;
    /// <summary>文档（笔记）专用：单页/双页切换（true = 双页）。</summary>
    public event Action<bool>? PageModeChanged;
    public bool IsDoublePage { get; private set; }

    private readonly HapticEngine? _haptic;
    private readonly bool _documentMode;
    private Border _pageModeBox = null!;
    private Rectangle _pageModeBack = null!, _pageModeFront = null!;
    private readonly List<Action> _mainPaints = new();
    private readonly List<Action> _penPaints = new();

    // 主栏
    private Border _chrome = null!;
    private Border _grip = null!;
    private StackPanel _pensPanel = null!;
    private Border _eraserBox = null!;
    private Polygon _eraserBody = null!;
    private Line _eraserBand = null!;
    private Border _widthBox = null!;
    private Border _fsBox = null!;
    private FontIcon _fsIcon = null!;

    // 颜色二级（调色盘 + 无级微调）

    // 粗细二级（悬停/点按弹出；笔移开 0.5 秒后消失）
    private readonly Flyout _widthFlyout = new() { Placement = FlyoutPlacementMode.Bottom };
    private readonly DispatcherTimer _widthHideTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Slider _widthSlider = null!;
    private TextBlock _widthValText = null!;

    // 橡皮二级（清屏）
    private readonly Flyout _eraserFlyout = new() { Placement = FlyoutPlacementMode.Bottom };
    private readonly DispatcherTimer _eraserHideTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private bool _flyLock;

    // 拖动
    private bool _dragging;
    private uint? _dragPointer;
    private double _dragDx, _dragDy;
    private Canvas? _hookedCanvas;

    public PenPalette(HapticEngine haptic, bool documentMode = false)
    {
        _haptic = haptic;
        _documentMode = documentMode;
        Color = AppSettings.ActiveColor;
        StrokeWidth = Math.Clamp(AppSettings.StrokeWidth, 1, 12);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;

        BuildMain();

        _widthFlyout.Opening += (_, _) => SyncWidthUi();
        _widthHideTimer.Tick += (_, _) => { _widthHideTimer.Stop(); if (_widthFlyout.IsOpen) _widthFlyout.Hide(); };
        _eraserHideTimer.Tick += (_, _) => { _eraserHideTimer.Stop(); if (_eraserFlyout.IsOpen) _eraserFlyout.Hide(); };

        ApplyTheme();
        Loaded += (_, _) => { HookParentCanvas(); ClampIntoParent(); };
    }

    // ================= 主栏 =================

    private void BuildMain()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };

        // 拖拽把手
        _grip = new Border
        {
            Width = 26,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new TextBlock { Text = "⋮⋮", FontSize = 15, Foreground = Ui.Brush("#9AA0AC"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTipService.SetToolTip(_grip, "按住拖动面板");
        _grip.PointerPressed += Grip_Pressed;
        _grip.PointerMoved += Grip_Moved;
        _grip.PointerReleased += Grip_Released;
        _grip.PointerCaptureLost += Grip_CaptureLost;
        panel.Children.Add(_grip);
        panel.Children.Add(Ui.Separator());

        // 返回（唯一返回入口）
        var back = MakeItem(ThemedIcon("\uE72B"));
        ToolTipService.SetToolTip(back, "返回主页");
        Hook(back, () => BackRequested?.Invoke());
        panel.Children.Add(back);

        // 各支笔（色点，点按切换当前笔）
        _pensPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(_pensPanel);
        RefreshPensPanel();

        // 橡皮（图标；点按选中橡皮；悬停/点按弹出二级：清屏）
        _eraserBox = MakeItem(EraserIcon());
        ToolTipService.SetToolTip(_eraserBox, "橡皮（悬停或点按弹出：清屏）");
        SetupEraserBox();
        panel.Children.Add(_eraserBox);
        if (_documentMode) panel.Children.Add(BuildPageModeButton());
        panel.Children.Add(Ui.Separator());

        // 粗细（图标按钮，悬停或点按弹出无级调节框）
        _widthBox = MakeItem(ThicknessIcon());
        _widthBox.Width = 38;
        ToolTipService.SetToolTip(_widthBox, "笔迹粗细（无级调节，悬停或点按弹出）");
        SetupWidthBox();
        panel.Children.Add(_widthBox);
        panel.Children.Add(Ui.Separator());

        // 撤销 / 重做（用图标字体的撤/重做字形，垂直居中，不再用居低下沉的文字箭头）
        var undo = MakeItem(ThemedIcon("\uE7A7", 16));
        ToolTipService.SetToolTip(undo, "撤销上一笔");
        Hook(undo, () => UndoClicked?.Invoke());
        panel.Children.Add(undo);

        var redo = MakeItem(ThemedIcon("\uE7A6", 16));
        ToolTipService.SetToolTip(redo, "重做");
        Hook(redo, () => RedoClicked?.Invoke());
        panel.Children.Add(redo);
        panel.Children.Add(Ui.Separator());

        // 全屏 / 退出全屏
        _fsIcon = ThemedIcon("\uE740");
        _fsBox = MakeItem(_fsIcon);
        ToolTipService.SetToolTip(_fsBox, "全屏");
        Hook(_fsBox, () => FullscreenClicked?.Invoke());
        panel.Children.Add(_fsBox);
        panel.Children.Add(Ui.Separator());

        // 设置（最右边）→ 独立界面
        var settingsBox = MakeItem(ThemedIcon("\uE713"));
        ToolTipService.SetToolTip(settingsBox, "设置（其他设置 / 笔设置 / 白板设置 / 文档设置）");
        Hook(settingsBox, () => SettingsRequested?.Invoke());
        panel.Children.Add(settingsBox);

        _chrome = new Border
        {
            CornerRadius = new CornerRadius(20),
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.BorderSoft),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            Child = panel,
        };
        Content = _chrome;
    }

    private static string ToolLabel(string tool) => tool switch
    {
        "Pen" => "钢笔",
        "Pencil" => "铅笔",
        "Marker" => "马克笔",
        "Highlighter" => "荧光笔",
        "Eraser" => "橡皮",
        _ => "钢笔",
    };

    private void RefreshPensPanel()
    {
        if (_pensPanel == null) return;
        _pensPanel.Children.Clear();
        _penPaints.Clear();

        foreach (var pen in AppSettings.Pens)
        {
            var p = pen;
            bool pIsEraser = string.Equals(p.Tool, "Eraser", StringComparison.OrdinalIgnoreCase);
            UIElement icon;
            if (string.Equals(p.Tool, "Highlighter", StringComparison.OrdinalIgnoreCase))
            {
                icon = HighlighterPenIcon(p.Color); // 荧光笔用专属的斜方形图标，下方带颜色椭圆
            }
            else if (pIsEraser)
            {
                icon = EraserPenIcon(p.Color); // 橡皮笔：斜放的橡皮线条图，描边是这支笔的颜色
            }
            else
            {
                icon = new Ellipse
                {
                    Width = 18,
                    Height = 18,
                    Fill = Ui.Brush(p.Color),
                    Stroke = Ui.Brush(Theme.Pick("#9A94A8", "#6E6E78")),
                    StrokeThickness = 1,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            var box = MakeItem(icon);
            ToolTipService.SetToolTip(box, $"{p.Name}（{ToolLabel(p.Tool)}）");
            Hook(box, () =>
            {
                AppSettings.ActivePenId = p.Id;
                AppSettings.Tool = p.Tool;
                AppSettings.Save();
                Color = p.Color;
                RefreshPensPanel();
                RepaintAll();
                SettingsChanged?.Invoke();
            }, selected: () => AppSettings.ActivePenId == p.Id && (AppSettings.Tool == "Eraser") == pIsEraser, paints: _penPaints);
            _pensPanel.Children.Add(box);
        }
    }

    /// <summary>荧光笔专属图标：一个斜着的方形轮廓（线条图），下面一个椭圆就是这支笔的颜色。</summary>
    private UIElement HighlighterPenIcon(uint color)
    {
        var canvas = new Canvas
        {
            Width = 24,
            Height = 26,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var line = Ui.Brush(Theme.TextSoft);
        // 斜着的方形（倾斜约 35°）
        canvas.Children.Add(new Polygon
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(18.7, 11.8),
                new Windows.Foundation.Point(10.2, 17.7),
                new Windows.Foundation.Point(4.3, 9.2),
                new Windows.Foundation.Point(12.8, 3.3),
            },
            Stroke = line,
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Clear(),
        });
        // 下面一个椭圆：这支荧光笔的颜色
        var swash = new Ellipse
        {
            Width = 17.4,
            Height = 6.2,
            Fill = Ui.Brush(color),
            Stroke = Ui.Brush(Theme.BorderSoft),
            StrokeThickness = 1,
        };
        Canvas.SetLeft(swash, 3.0);
        Canvas.SetTop(swash, 18.4);
        canvas.Children.Add(swash);
        return canvas;
    }

    /// <summary>橡皮笔（“我的笔”里选了橡皮工具的笔）：斜放橡皮线条图，描边用这支笔的颜色。</summary>
    private UIElement EraserPenIcon(uint color)
    {
        var canvas = new Canvas
        {
            Width = 22,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var stroke = Ui.Brush(color);
        canvas.Children.Add(new Polygon
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(3.0, 11.7),
                new Windows.Foundation.Point(14.4, 3.7),
                new Windows.Foundation.Point(19.0, 10.3),
                new Windows.Foundation.Point(7.6, 18.3),
            },
            Stroke = stroke,
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Clear(),
        });
        canvas.Children.Add(new Line
        {
            X1 = 10.1, Y1 = 6.7, X2 = 14.7, Y2 = 13.3,
            Stroke = stroke,
            StrokeThickness = 1.4,
        });
        return canvas;
    }

    /// <summary>给按钮挂：悬浮/按下视觉变化 + Hover/Click 触觉 + 点按动作。</summary>
    private void Hook(Border box, Action onTap, Func<bool>? selected = null, Action? extra = null, List<Action>? paints = null)
    {
        var list = paints ?? _mainPaints;
        bool hover = false, press = false;
        void Paint()
        {
            bool sel = selected?.Invoke() ?? false;
            box.Background = sel ? Ui.Brush(Theme.SelBg) : press ? Ui.Brush(Theme.Pressed) : hover ? Ui.Brush(Theme.Hover) : Clear();
            box.BorderBrush = sel ? Ui.Brush(Theme.SelBorder) : press ? Ui.Brush(Theme.BorderSoft) : Clear();
            extra?.Invoke();
        }
        list.Add(Paint);
        box.PointerEntered += (_, e) =>
        {
            hover = true;
            Paint();
            if (box != _widthBox && _widthFlyout.IsOpen) _widthFlyout.Hide();
            if (box != _eraserBox && _eraserFlyout.IsOpen) _eraserFlyout.Hide();
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen) _haptic?.FireEvent("Hover");
        };
        box.PointerExited += (_, _) => { hover = false; press = false; Paint(); };
        box.PointerPressed += (_, _) => { press = true; Paint(); };
        box.PointerReleased += (_, _) => { press = false; Paint(); };
        box.PointerCaptureLost += (_, _) => { press = false; Paint(); };
        box.Tapped += (_, _) =>
        {
            _haptic?.FireEvent("Click");
            onTap();
        };
    }

    private void SetupWidthBox()
    {
        bool hover = false, press = false;
        void Paint()
        {
            _widthBox.Background = press ? Ui.Brush(Theme.Pressed) : hover ? Ui.Brush(Theme.Hover) : Clear();
            _widthBox.BorderBrush = hover || press ? Ui.Brush(Theme.BorderSoft) : Clear();
        }
        _mainPaints.Add(Paint);
        _widthBox.PointerEntered += (_, e) =>
        {
            hover = true;
            Paint();
            if (_eraserFlyout.IsOpen) _eraserFlyout.Hide();
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) ShowWidthFlyout();
        };
        _widthBox.PointerExited += (_, _) => { hover = false; press = false; Paint(); ArmHide(_widthFlyout, _widthHideTimer); };
        _widthBox.PointerPressed += (_, _) => { press = true; Paint(); };
        _widthBox.PointerReleased += (_, _) => { press = false; Paint(); };
        _widthBox.PointerCaptureLost += (_, _) => { press = false; Paint(); };
        _widthBox.Tapped += (_, _) =>
        {
            _haptic?.FireEvent("Click");
            if (_widthFlyout.IsOpen) _widthFlyout.Hide();
            else ShowWidthFlyout();
        };
    }

    private void SetupEraserBox()
    {
        bool hover = false, press = false;
        void Paint()
        {
            // 若当前选中的就是“我的笔”里的橡皮笔，高亮显示在那支笔的按钮上，这个专用橡皮按钮不再重复高亮
            bool sel = AppSettings.Tool == "Eraser" && !string.Equals(AppSettings.ActivePen?.Tool, "Eraser", StringComparison.OrdinalIgnoreCase);
            _eraserBox.Background = sel ? Ui.Brush(Theme.SelBg) : press ? Ui.Brush(Theme.Pressed) : hover ? Ui.Brush(Theme.Hover) : Clear();
            _eraserBox.BorderBrush = sel ? Ui.Brush(Theme.SelBorder) : press ? Ui.Brush(Theme.BorderSoft) : Clear();
            var ic = Ui.Brush(sel ? Theme.Accent : Theme.TextSoft);
            _eraserBody.Stroke = ic;
            _eraserBand.Stroke = ic;
        }
        _mainPaints.Add(Paint);
        _eraserBox.PointerEntered += (_, e) =>
        {
            hover = true;
            Paint();
            if (_widthFlyout.IsOpen) _widthFlyout.Hide();
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) ShowEraserFlyout();
        };
        _eraserBox.PointerExited += (_, _) => { hover = false; press = false; Paint(); ArmHide(_eraserFlyout, _eraserHideTimer); };
        _eraserBox.PointerPressed += (_, _) => { press = true; Paint(); };
        _eraserBox.PointerReleased += (_, _) => { press = false; Paint(); };
        _eraserBox.PointerCaptureLost += (_, _) => { press = false; Paint(); };
        _eraserBox.Tapped += (_, _) =>
        {
            _haptic?.FireEvent("Click");
            AppSettings.Tool = "Eraser";
            AppSettings.Save();
            RepaintAll();
            SettingsChanged?.Invoke();
            ShowEraserFlyout();
        };
    }

    /// <summary>文档悬浮窗独有：单页 / 双页切换（图标：单页=一个页面；双页=两个页面叠在一起）。白板悬浮窗没有这个按钮。</summary>
    private Border BuildPageModeButton()
    {
        var canvas = new Canvas
        {
            Width = 22,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        _pageModeBack = new Rectangle
        {
            Width = 10,
            Height = 13,
            RadiusX = 2,
            RadiusY = 2,
            StrokeThickness = 1.3,
            Fill = Clear(),
        };
        Canvas.SetLeft(_pageModeBack, 3);
        Canvas.SetTop(_pageModeBack, 3.5);
        canvas.Children.Add(_pageModeBack);

        _pageModeFront = new Rectangle
        {
            Width = 10,
            Height = 13,
            RadiusX = 2,
            RadiusY = 2,
            StrokeThickness = 1.4,
            Fill = Clear(),
        };
        Canvas.SetLeft(_pageModeFront, 5.5);
        Canvas.SetTop(_pageModeFront, 4.5);
        canvas.Children.Add(_pageModeFront);

        _pageModeBox = MakeItem(canvas);
        _pageModeBox.Width = 38;
        UpdatePageModeTip();
        PaintPageModeIcon();
        Hook(_pageModeBox, () =>
        {
            IsDoublePage = !IsDoublePage;
            UpdatePageModeUi();
            PageModeChanged?.Invoke(IsDoublePage);
        }, selected: () => IsDoublePage, extra: PaintPageModeIcon);
        return _pageModeBox;
    }

    private void PaintPageModeIcon()
    {
        if (_pageModeFront == null) return;
        bool dbl = IsDoublePage;
        _pageModeBack.Visibility = dbl ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(_pageModeFront, dbl ? 8.5 : 6);
        Canvas.SetTop(_pageModeFront, dbl ? 6.5 : 4.5);
        var stroke = Ui.Brush(dbl ? Theme.Accent : Theme.TextSoft);
        _pageModeBack.Stroke = stroke;
        _pageModeFront.Stroke = stroke;
        _pageModeFront.Fill = _pageModeBox.Background ?? Clear();
    }

    private void UpdatePageModeTip() => ToolTipService.SetToolTip(_pageModeBox, IsDoublePage ? "当前：双页（点按切换为单页）" : "当前：单页（点按切换为双页）");

    private void UpdatePageModeUi()
    {
        UpdatePageModeTip();
        RepaintAll();
    }

    public void SetDoublePage(bool dbl)
    {
        if (IsDoublePage == dbl) return;
        IsDoublePage = dbl;
        if (_pageModeBox != null) UpdatePageModeUi();
    }

    private void ShowWidthFlyout()
    {
        _widthHideTimer.Stop();
        if (_widthFlyout.IsOpen) return;
        try { _widthFlyout.ShowAt(_widthBox); } catch { }
    }

    private void ShowEraserFlyout()
    {
        _eraserHideTimer.Stop();
        if (_eraserFlyout.IsOpen) return;
        try { _eraserFlyout.ShowAt(_eraserBox); } catch { }
    }

    /// <summary>笔离开按钮/弹框 0.5 秒后自动收起弹框。</summary>
    private static void ArmHide(Flyout flyout, DispatcherTimer timer)
    {
        timer.Stop();
        if (flyout.IsOpen) timer.Start();
    }

    private void RepaintAll()
    {
        foreach (var p in _mainPaints) p();
        foreach (var p in _penPaints) p();
    }

    public void SetFullscreen(bool on)
    {
        IsFullscreen = on;
        _fsIcon.Glyph = on ? "\uE73F" : "\uE740";
        ToolTipService.SetToolTip(_fsBox, on ? "退出全屏" : "全屏");
    }

    /// <summary>悬浮栏整体大小：按设置缩放整个面板（0.7–1.6 倍），以左上角为锚点。</summary>
    public void ApplyScale()
    {
        double s = Math.Clamp(AppSettings.PaletteScale, 0.7, 1.6);
        RenderTransformOrigin = new Windows.Foundation.Point(0, 0);
        RenderTransform = new ScaleTransform { ScaleX = s, ScaleY = s };
        ClampIntoParent();
    }

    /// <summary>监听所在画布尺寸变化：窗口放大/缩小/退出全屏后把悬浮栏夹回页面内。</summary>
    private void HookParentCanvas()
    {
        if (Parent is Canvas c && !ReferenceEquals(c, _hookedCanvas))
        {
            _hookedCanvas = c;
            c.SizeChanged += (_, _) => ClampIntoParent();
        }
    }

    /// <summary>把悬浮栏（含缩放后的视觉尺寸）限制在所在画布内，不跑出页面。</summary>
    public void ClampIntoParent()
    {
        if (Parent is not Canvas canvas) return;
        double s = Math.Clamp(AppSettings.PaletteScale, 0.7, 1.6);
        double w = ActualWidth * s, h = ActualHeight * s;
        if (canvas.ActualWidth <= 0 || canvas.ActualHeight <= 0 || w <= 0 || h <= 0) return;
        double left = Canvas.GetLeft(this); if (double.IsNaN(left)) left = 0;
        double top = Canvas.GetTop(this); if (double.IsNaN(top)) top = 0;
        double maxLeft = Math.Max(6, canvas.ActualWidth - w - 6);
        double maxTop = Math.Max(6, canvas.ActualHeight - h - 6);
        double nx = Math.Clamp(left, 6, maxLeft);
        double ny = Math.Clamp(top, 6, maxTop);
        if (Math.Abs(nx - left) > 0.01) Canvas.SetLeft(this, nx);
        if (Math.Abs(ny - top) > 0.01) Canvas.SetTop(this, ny);
    }

    /// <summary>整套换肤（亮/暗切换后调用）。</summary>
    public void ApplyTheme()
    {
        ApplyScale();
        _chrome.Background = Ui.Brush(Theme.Surface);
        _chrome.BorderBrush = Ui.Brush(Theme.BorderSoft);
        RefreshPensPanel();
        RepaintAll();
        BuildWidthFlyoutContent();
        BuildEraserFlyoutContent();
    }

    /// <summary>从设置界面返回后同步：当前笔/颜色/粗细/笔列表。</summary>
    public void RefreshFromSettings()
    {
        ApplyScale();
        Color = AppSettings.ActiveColor;
        StrokeWidth = Math.Clamp(AppSettings.StrokeWidth, 1, 12);
        _flyLock = true;
        if (_widthSlider != null) _widthSlider.Value = StrokeWidth;
        _flyLock = false;
        if (_widthValText != null) _widthValText.Text = StrokeWidth.ToString("0.0");
        RefreshPensPanel();
        RepaintAll();
    }

    // ================= 基础工厂 =================

    private FontIcon ThemedIcon(string glyph, double size = 15)
    {
        var ic = new FontIcon { Glyph = glyph, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void P() => ic.Foreground = Ui.Brush(Theme.TextSoft);
        P();
        _mainPaints.Add(P);
        return ic;
    }

    /// <summary>橡皮图标：一块斜放的橡皮（外轮廓 + 分界带）。</summary>
    private UIElement EraserIcon()
    {
        var canvas = new Canvas
        {
            Width = 22,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        _eraserBody = new Polygon
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(3.0, 11.7),
                new Windows.Foundation.Point(14.4, 3.7),
                new Windows.Foundation.Point(19.0, 10.3),
                new Windows.Foundation.Point(7.6, 18.3),
            },
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Clear(),
        };
        _eraserBand = new Line
        {
            X1 = 10.1,
            Y1 = 6.7,
            X2 = 14.7,
            Y2 = 13.3,
            StrokeThickness = 1.4,
        };
        canvas.Children.Add(_eraserBody);
        canvas.Children.Add(_eraserBand);
        return canvas;
    }

    /// <summary>粗细图标：三根由细到粗的横条。</summary>
    private UIElement ThicknessIcon()
    {
        var sp = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (double h in new[] { 1.6, 3.2, 4.8 })
        {
            var bar = new Border
            {
                Width = 15,
                Height = h,
                CornerRadius = new CornerRadius(h / 2),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            void P() => bar.Background = Ui.Brush(Theme.TextSoft);
            P();
            _mainPaints.Add(P);
            sp.Children.Add(bar);
        }
        return sp;
    }

    private static Border MakeItem(UIElement? child)
    {
        return new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(1),
            Child = child,
        };
    }

    private static SolidColorBrush Clear() => new(Microsoft.UI.Colors.Transparent);

    // ================= 粗细二级框（只有滑块 + 数值） =================

    private void BuildWidthFlyoutContent()
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

        _widthSlider = new Slider
        {
            Minimum = 1,
            Maximum = 12,
            StepFrequency = 0.1,
            Value = Math.Clamp(StrokeWidth, 1, 12),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _widthSlider.ValueChanged += (_, e) =>
        {
            if (_flyLock) return;
            StrokeWidth = Math.Round(e.NewValue, 1);
            _widthValText.Text = StrokeWidth.ToString("0.0");
            AppSettings.StrokeWidth = StrokeWidth;
            AppSettings.Save();
            SettingsChanged?.Invoke();
        };
        Ui.AttachSliderHaptics(_haptic, _widthSlider, 24, () => _flyLock);
        row.Children.Add(_widthSlider);

        _widthValText = new TextBlock
        {
            Text = StrokeWidth.ToString("0.0"),
            FontSize = 12,
            Foreground = Ui.Brush(Theme.Text),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_widthValText, 1);
        row.Children.Add(_widthValText);

        var host = new Border
        {
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4, 10, 4),
            Child = row,
        };
        host.PointerEntered += (_, _) => _widthHideTimer.Stop();
        host.PointerExited += (_, _) => ArmHide(_widthFlyout, _widthHideTimer);
        _widthFlyout.Content = host;
    }

    private void SyncWidthUi()
    {
        if (_widthSlider == null) return;
        _flyLock = true;
        _widthSlider.Value = Math.Clamp(StrokeWidth, 1, 12);
        _flyLock = false;
        if (_widthValText != null) _widthValText.Text = StrokeWidth.ToString("0.0");
    }

    // ================= 橡皮二级框：清屏 =================

    private void BuildEraserFlyoutContent()
    {
        var clear = new Border
        {
            MinWidth = 104,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush(Theme.SelBg),
            BorderBrush = Ui.Brush(Theme.SelBorder),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "清屏",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Ui.Brush(Theme.Accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        clear.Tapped += (_, _) =>
        {
            _haptic?.FireEvent("Click");
            _eraserFlyout.Hide();
            ClearRequested?.Invoke();
        };

        var host = new Border
        {
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6, 8, 6),
            Child = clear,
        };
        host.PointerEntered += (_, _) => _eraserHideTimer.Stop();
        host.PointerExited += (_, _) => ArmHide(_eraserFlyout, _eraserHideTimer);
        _eraserFlyout.Content = host;
    }

    // ================= 拖动 =================

    private void Grip_Pressed(object sender, PointerRoutedEventArgs e)
    {
        if (Parent is not Canvas canvas) return;
        _dragging = true;
        _dragPointer = e.Pointer.PointerId;
        var p = e.GetCurrentPoint(canvas).Position;
        double left = double.IsNaN(Canvas.GetLeft(this)) ? 0 : Canvas.GetLeft(this);
        double top = double.IsNaN(Canvas.GetTop(this)) ? 0 : Canvas.GetTop(this);
        _dragDx = p.X - left;
        _dragDy = p.Y - top;
        _grip.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Grip_Moved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || _dragPointer != e.Pointer.PointerId || Parent is not Canvas canvas) return;
        var p = e.GetCurrentPoint(canvas).Position;
        double s = Math.Clamp(AppSettings.PaletteScale, 0.7, 1.6);
        double maxLeft = Math.Max(6, canvas.ActualWidth - ActualWidth * s - 6);
        double maxTop = Math.Max(6, canvas.ActualHeight - ActualHeight * s - 6);
        Canvas.SetLeft(this, Math.Clamp(p.X - _dragDx, 6, maxLeft));
        Canvas.SetTop(this, Math.Clamp(p.Y - _dragDy, 6, maxTop));
        e.Handled = true;
    }

    private void Grip_Released(object sender, PointerRoutedEventArgs e) => Grip_End(e.Pointer);

    private void Grip_CaptureLost(object sender, PointerRoutedEventArgs e) => _dragging = false;

    private void Grip_End(Microsoft.UI.Xaml.Input.Pointer pointer)
    {
        if (_dragPointer != pointer.PointerId) return;
        _dragging = false;
        try { _grip.ReleasePointerCapture(pointer); } catch { }
    }
}
