using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using XPath = Microsoft.UI.Xaml.Shapes.Path;

namespace StudyPad;

public enum ToolKind { Pen, Pencil, Marker, Highlighter, Eraser }

public sealed class InkPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public float P { get; set; } = 0.5f;
}

public sealed class StrokeData
{
    public string Tool { get; set; } = "Pen";
    public uint Color { get; set; } = 0xFF23272F;
    public double Width { get; set; } = 3.5;
    public List<InkPoint> Points { get; set; } = new();
}

/// <summary>
/// 自研墨迹画布：
///  - 白板模式（IsWhiteboard=true）：世界坐标无限画布，单指平移、双指缩放、滚轮缩放；笔/鼠标书写。
///  - 笔记模式：背景页图片 + 页面坐标系（页像素）墨迹，自动适配居中。
/// 压感决定笔迹粗细；橡皮按整笔擦除；支持撤销/重做与序列化。
/// </summary>
public sealed class InkSurface : Grid
{
    public bool IsWhiteboard { get; }

    private readonly Canvas _content = new();
    private readonly Canvas _hlLayer = new();       // 荧光高亮层（在墨迹下面、页面图上面）
    private readonly Canvas _inkLayer = new();
    private readonly Image _pageImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly CompositeTransform _tx = new();

    private readonly List<StrokeData> _strokes = new();
    private readonly List<HighlightData> _highlights = new();
    private readonly Stack<Snapshot> _undo = new();
    private readonly Stack<Snapshot> _redo = new();

    private sealed class Snapshot
    {
        public List<StrokeData> Strokes = new();
        public List<HighlightData> Highlights = new();
    }

    private Snapshot TakeSnapshot() => new()
    {
        Strokes = new List<StrokeData>(_strokes),
        Highlights = new List<HighlightData>(_highlights),
    };

    private void RestoreSnapshot(Snapshot s)
    {
        _strokes.Clear();
        _strokes.AddRange(s.Strokes);
        _highlights.Clear();
        _highlights.AddRange(s.Highlights);
        RebuildInk();
        RebuildHighlights();
    }

    private ToolKind _tool = ToolKind.Pen;
    private uint _color = 0xFF23272F;
    private double _width = 3.5;

    // 书写状态
    private uint? _activePointerId;
    private StrokeData? _cur;
    private SolidColorBrush? _curBrush;
    private Point _lastContent;
    private float _lastP;

    // 橡皮
    private bool _erasing;
    private bool _eraseSnapshotTaken;

    // 荧光笔：划词高亮（落在文字上才吸附，没碰到文字按自由荧光笔写）
    private bool _hlActive;
    private Point _hlStart, _hlCur;
    private List<TextWordBox>? _hlWords;
    private int _hlStartIdx = -1; // ≥0：连续文字选择（阅读顺序起笔词下标）；-1：框选

    // 白板视图
    private double _zoom = 1, _offX, _offY;
    private const double MinZoom = 0.3, MaxZoom = 4.0;

    // 笔记适配
    private double _pageW, _pageH;
    private double _fitScale = 1, _fitX, _fitY;

    // 触控手势
    private readonly Dictionary<uint, Point> _touches = new();
    private Point _panLast;
    private double _pinchStartDist = 1, _pinchStartZoom = 1, _pinchWorldX, _pinchWorldY;
    private double _minScale = 0.1;

    // 白板底纹（空白 / 横线 / 方格 / 点阵）
    private string _pattern = AppSettings.WhiteboardPattern;
    private XPath? _patternPath;
    private const double PatternMinX = -560, PatternMaxX = 2240, PatternMinY = -560, PatternMaxY = 2240;
    private static double PatternStep => Math.Clamp(AppSettings.WhiteboardPatternSize, 20, 160);

    public event Action? Changed;
    public event Action? ViewChanged;
    public event Action? Activated;
    public Action<PointerPoint>? PenContact;
    public Action<ToolKind>? StrokeStarted;
    public Action? StrokeEnded;
    /// <summary>笔记页提供：当前页的文字词框（页面内容坐标）；无文本层/还没识别出来时返回 null。</summary>
    public Func<List<TextWordBox>?>? GetTextWords;

    public InkSurface(bool whiteboard)
    {
        IsWhiteboard = whiteboard;
        Background = Ui.Brush(whiteboard ? "#FCFBF8" : "#FFFFFF");
        _content.RenderTransform = _tx;
        _inkLayer.IsHitTestVisible = false;

        if (whiteboard)
        {
            BuildPattern();
        }
        else
        {
            _content.Children.Add(_pageImage);
        }
        _content.Children.Add(_hlLayer);
        _hlLayer.IsHitTestVisible = false;
        _content.Children.Add(_inkLayer);
        Children.Add(_content);

        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;
        PointerWheelChanged += OnWheel;
        SizeChanged += (_, _) => { if (!IsWhiteboard) FitPage(); };
    }

    /// <summary>把 AppSettings.Tool 里的字符串解析成工具类型。</summary>
    public static ToolKind ParseTool(string name) => Enum.TryParse<ToolKind>(name, out var t) ? t : ToolKind.Pen;

    public static string HapticToolKey(ToolKind t) => t switch
    {
        ToolKind.Pen => "钢笔",
        ToolKind.Pencil => "铅笔",
        ToolKind.Marker => "马克笔",
        ToolKind.Highlighter => "马克笔",
        ToolKind.Eraser => "橡皮",
        _ => "钢笔",
    };

    private static string ToolName(ToolKind t) => t switch
    {
        ToolKind.Pen => "Pen",
        ToolKind.Pencil => "Pencil",
        ToolKind.Marker => "Marker",
        ToolKind.Highlighter => "Highlighter",
        _ => "Pen",
    };

    // ================= 工具/设置 =================

    public void SetTool(ToolKind tool, uint color, double width)
    {
        _tool = tool;
        _color = color;
        _width = width;
    }

    // ================= 笔宽/透明度 =================

    private static double ThicknessFor(string tool, double baseW, float p) => tool switch
    {
        "Pen" => baseW * (0.45 + 1.05 * p),
        "Pencil" => baseW * (0.45 + 0.55 * p),
        "Marker" => baseW * 2.0,
        "Highlighter" => baseW * 6.0,
        _ => baseW,
    };

    private static double OpacityFor(string tool) => tool switch
    {
        "Pencil" => 0.82,
        "Marker" => 0.9,
        "Highlighter" => 0.32,
        _ => 1.0,
    };

    // ================= 白板底纹（空白 / 横线 / 方格 / 点阵） =================

    private static string PatternColorHex(bool dark, bool dots) => dots
        ? (dark ? "#3E404B" : "#BDB8AC")
        : (dark ? "#2E2E36" : "#E3DFD4");

    /// <summary>切换白板底纹。pattern: None / Lines / Grid / Dots。</summary>
    public void SetPattern(string pattern)
    {
        if (!IsWhiteboard) return;
        _pattern = string.IsNullOrEmpty(pattern) ? "None" : pattern;
        BuildPattern();
    }

    private void BuildPattern()
    {
        if (_patternPath != null) { _content.Children.Remove(_patternPath); _patternPath = null; }
        if (_pattern == "None" || string.IsNullOrEmpty(_pattern)) return;

        double step = PatternStep;
        bool dots = _pattern == "Dots";
        var geo = new GeometryGroup();
        var path = new XPath
        {
            Data = geo,
            Stroke = Ui.Brush(PatternColorHex(AppSettings.DarkCanvas, dots)),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };

        if (dots)
        {
            // 点阵：每行一根虚线，圆形端帽形成圆点（避免生成成千上万个椭圆几何体）
            double thick = Math.Clamp(step / 20.0, 1.6, 6.0);
            path.StrokeThickness = thick;
            path.StrokeDashCap = PenLineCap.Round;
            path.StrokeStartLineCap = PenLineCap.Round;
            path.StrokeEndLineCap = PenLineCap.Round;
            path.StrokeDashArray = new DoubleCollection { 0.05, Math.Max(0.5, step / thick - 0.05) };
            for (double y = PatternMinY + step; y <= PatternMaxY; y += step)
                geo.Children.Add(new LineGeometry { StartPoint = new Point(PatternMinX, y), EndPoint = new Point(PatternMaxX, y) });
        }
        else
        {
            if (_pattern == "Lines" || _pattern == "Grid")
                for (double y = PatternMinY; y <= PatternMaxY; y += step)
                    geo.Children.Add(new LineGeometry { StartPoint = new Point(PatternMinX, y), EndPoint = new Point(PatternMaxX, y) });
            if (_pattern == "Grid")
                for (double x = PatternMinX; x <= PatternMaxX; x += step)
                    geo.Children.Add(new LineGeometry { StartPoint = new Point(x, PatternMinY), EndPoint = new Point(x, PatternMaxY) });
        }
        _patternPath = path;
        _content.Children.Insert(0, path);
    }

    private void ApplyPatternTheme()
    {
        if (_patternPath == null) return;
        _patternPath.Stroke = Ui.Brush(PatternColorHex(AppSettings.DarkCanvas, _pattern == "Dots"));
    }

    /// <summary>白板底色：白 / 黑。底纹颜色随之换深浅。</summary>
    public void SetCanvasTheme(bool dark)
    {
        if (!IsWhiteboard) return;
        Background = Ui.Brush(dark ? "#1E2025" : "#FCFBF8");
        ApplyPatternTheme();
    }

    // ================= 变换/坐标 =================

    private void ApplyTransform()
    {
        if (IsWhiteboard)
        {
            _tx.ScaleX = _zoom;
            _tx.ScaleY = _zoom;
            _tx.TranslateX = _offX;
            _tx.TranslateY = _offY;
        }
        else
        {
            _tx.ScaleX = _fitScale;
            _tx.ScaleY = _fitScale;
            _tx.TranslateX = _fitX;
            _tx.TranslateY = _fitY;
        }
    }

    private Point ToContent(Point p) => IsWhiteboard
        ? new Point((p.X - _offX) / _zoom, (p.Y - _offY) / _zoom)
        : new Point((p.X - _fitX) / _fitScale, (p.Y - _fitY) / _fitScale);

    private double ScreenToContent(double len) => len / (IsWhiteboard ? _zoom : _fitScale);

    public (double OffX, double OffY, double Zoom) GetView() => (_offX, _offY, _zoom);

    public void SetView(double offX, double offY, double zoom)
    {
        _offX = offX;
        _offY = offY;
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        ApplyTransform();
    }

    private void FitPage()
    {
        if (IsWhiteboard) return;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _pageW <= 0 || _pageH <= 0) return;
        const double pad = 0; // 页面容器与页同比例，铺满
        _minScale = Math.Max(0.05, Math.Min((w - pad * 2) / _pageW, (h - pad * 2) / _pageH));
        _fitScale = _minScale;
        _fitX = (w - _pageW * _fitScale) / 2;
        _fitY = (h - _pageH * _fitScale) / 2;
        ApplyTransform();
    }

    // ================= 笔画 / 高亮存取 =================

    public List<StrokeData> GetStrokes() => _strokes;

    public List<HighlightData> GetHighlights() => _highlights;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void SetStrokes(List<StrokeData> strokes) => SetAnnotations(strokes, null);

    /// <summary>整页设置墨迹与荧光高亮（换页/恢复时调用），清空撤销栈。</summary>
    public void SetAnnotations(List<StrokeData>? strokes, List<HighlightData>? highlights)
    {
        _strokes.Clear();
        if (strokes != null) _strokes.AddRange(strokes);
        _highlights.Clear();
        if (highlights != null) _highlights.AddRange(highlights);
        _hlActive = false;
        _hlWords = null;
        _undo.Clear();
        _redo.Clear();
        RebuildInk();
        RebuildHighlights();
    }

    public void ShowPage(BitmapImage? image, double pageW, double pageH, List<StrokeData>? strokes, List<HighlightData>? highlights = null)
    {
        _pageImage.Source = image;
        _pageW = pageW;
        _pageH = pageH;
        if (image != null && pageW > 0 && pageH > 0)
        {
            _pageImage.Width = pageW;
            _pageImage.Height = pageH;
            Canvas.SetLeft(_pageImage, 0);
            Canvas.SetTop(_pageImage, 0);
        }
        SetAnnotations(strokes, highlights);
        FitPage();
    }

    /// <summary>只换背景位图（缩放后重渲染高清页），保留墨迹与撤销栈。</summary>
    public void UpdatePageBitmap(BitmapImage? image)
    {
        if (!IsWhiteboard) _pageImage.Source = image;
    }

    /// <summary>清屏：清掉当前全部墨迹与荧光高亮（可撤销）。</summary>
    public void ClearAllWithUndo()
    {
        if (_strokes.Count == 0 && _highlights.Count == 0) return;
        _undo.Push(TakeSnapshot());
        _redo.Clear();
        _strokes.Clear();
        _highlights.Clear();
        _hlActive = false;
        _hlWords = null;
        _inkLayer.Children.Clear();
        RebuildHighlights();
        Changed?.Invoke();
    }

    public void ClearInkOnly()
    {
        _strokes.Clear();
        _highlights.Clear();
        _undo.Clear();
        _redo.Clear();
        _hlActive = false;
        _hlWords = null;
        _inkLayer.Children.Clear();
        RebuildHighlights();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(TakeSnapshot());
        RestoreSnapshot(_undo.Pop());
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(TakeSnapshot());
        RestoreSnapshot(_redo.Pop());
        Changed?.Invoke();
    }

    private void RebuildInk()
    {
        _inkLayer.Children.Clear();
        foreach (var s in _strokes) DrawStroke(s);
    }

    // ================= 荧光高亮渲染 =================

    private void RebuildHighlights()
    {
        _hlLayer.Children.Clear();
        foreach (var h in _highlights) _hlLayer.Children.Add(MakeHighlightRect(h));
    }

    /// <summary>划词高亮预览：成品高亮 + 当前手势范围内的临时荧光线。</summary>
    private void RenderHighlightPreview()
    {
        RebuildHighlights();
        if (!_hlActive || _hlWords == null) return;
        foreach (var h in TextLayer.BuildHighlightRects(_hlWords, _hlStart, _hlCur, _color, _hlStartIdx))
            _hlLayer.Children.Add(MakeHighlightRect(h));
    }

    private static Rectangle MakeHighlightRect(HighlightData h)
    {
        double r = Math.Min(4, Math.Max(0, h.H / 3));
        var rect = new Rectangle
        {
            Width = Math.Max(1, h.W),
            Height = Math.Max(1, h.H),
            RadiusX = r,
            RadiusY = r,
            Fill = new SolidColorBrush(ColorHelper.FromUint(h.Color)),
            Opacity = Math.Clamp(h.Opacity, 0.05, 1),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(rect, h.X);
        Canvas.SetTop(rect, h.Y);
        return rect;
    }

    private void DrawStroke(StrokeData s)
    {
        if (s.Points.Count == 0) return;
        var brush = new SolidColorBrush(ColorHelper.FromUint(s.Color));
        double opacity = OpacityFor(s.Tool);
        if (s.Points.Count == 1)
        {
            var p = s.Points[0];
            var d = ThicknessFor(s.Tool, s.Width, p.P);
            _inkLayer.Children.Add(new Line
            {
                X1 = p.X, Y1 = p.Y, X2 = p.X + 0.01, Y2 = p.Y,
                Stroke = brush,
                StrokeThickness = Math.Max(1, d),
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Opacity = opacity,
                IsHitTestVisible = false,
            });
            return;
        }
        for (int i = 1; i < s.Points.Count; i++)
        {
            var a = s.Points[i - 1];
            var b = s.Points[i];
            _inkLayer.Children.Add(new Line
            {
                X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y,
                Stroke = brush,
                StrokeThickness = Math.Max(1, ThicknessFor(s.Tool, s.Width, (a.P + b.P) / 2f)),
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Opacity = opacity,
                IsHitTestVisible = false,
            });
        }
    }

    // ================= 指针 =================

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen)
        {
            // 笔记模式下笔一进入画布（悬停/接触）就把画布的 ManipulationMode 设为 None：
            // 直接操作在接触那一刻会沿父链走，遇到不含 System 的元素就中断，因此外层 ScrollViewer 不会把这次笔接触当成平移/缩放手势。
            if (!IsWhiteboard) ManipulationMode = ManipulationModes.None;
            PenContact?.Invoke(e.GetCurrentPoint(this));
        }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        // 笔离开画布（离开屏幕感应范围）后恢复 System，让手指单指滚动/双指缩放照常工作
        if (!IsWhiteboard && e.Pointer.PointerDeviceType == PointerDeviceType.Pen && _activePointerId == null)
            ManipulationMode = ManipulationModes.System;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var kind = e.Pointer.PointerDeviceType;
        var pt = e.GetCurrentPoint(this);

        if (kind == PointerDeviceType.Touch)
        {
            if (!IsWhiteboard)
            {
                // 笔记页触摸交给外层 ScrollViewer 上下滚动/捏合缩放；
                // 若刚才笔悬停把 ManipulationMode 设成了 None，这里恢复 System 并把这次手指接触接回直接操作
                if (ManipulationMode != ManipulationModes.System)
                {
                    ManipulationMode = ManipulationModes.System;
                    try { UIElement.TryStartDirectManipulation(e.Pointer); } catch { }
                }
                return;
            }
            _touches[e.Pointer.PointerId] = pt.Position;
            CapturePointer(e.Pointer);
            BeginTouchGesture();
            return;
        }

        bool draw = kind == PointerDeviceType.Pen || (kind == PointerDeviceType.Mouse && pt.Properties.IsLeftButtonPressed);
        if (!draw) return;

        // 笔只写字、不拖页面：笔（或鼠标左键）一接触就取消外层 ScrollViewer 的直接操作（系统平移/缩放），
        // 并把指针事件标记为已处理，不让它冒泡给滚动区域。触摸不拦截，仍可单指滚动、双指缩放。
        if (kind == PointerDeviceType.Pen)
        {
            ManipulationMode = ManipulationModes.None;
            CancelDirectManipulations();
            e.Handled = true;
        }
        else
        {
            e.Handled = true;
        }

        // 笔记：只能在页面范围内下笔
        if (!IsWhiteboard)
        {
            if (_pageW <= 0 || _pageH <= 0) return;
            var cc = ToContent(pt.Position);
            if (cc.X < 0 || cc.Y < 0 || cc.X > _pageW || cc.Y > _pageH) return;
        }

        if (kind == PointerDeviceType.Pen) PenContact?.Invoke(pt);

        Activated?.Invoke();
        _activePointerId = e.Pointer.PointerId;
        CapturePointer(e.Pointer);

        // 橡皮：选了橡皮工具，或笔尾（橡皮键）接触屏幕
        bool eraser = _tool == ToolKind.Eraser || (kind == PointerDeviceType.Pen && pt.Properties.IsEraser);
        if (eraser)
        {
            _erasing = true;
            _eraseSnapshotTaken = false;
            StrokeStarted?.Invoke(ToolKind.Eraser);
            EraseAt(ToContent(pt.Position));
            return;
        }

        _erasing = false;

        var c = ToContent(pt.Position);
        // 荧光笔落在文字上：改为划词高亮手势（松手生成整齐的荧光线）；没碰到文字仍按自由荧光笔手写
        if (_tool == ToolKind.Highlighter && !IsWhiteboard)
        {
            var words = GetTextWords?.Invoke();
            if (words != null && words.Count > 0)
            {
                if (AppSettings.HighlightSelectMode != "Box")
                {
                    // 连续文字选择（默认）：像复制文字那样，起笔词到收笔词按阅读顺序整段选中，斜着拖也行
                    var ordered = TextLayer.OrderWords(words);
                    int idx = TextLayer.HitWordIndex(ordered, c);
                    if (idx >= 0)
                    {
                        _hlActive = true;
                        _hlWords = ordered;
                        _hlStartIdx = idx;
                        _hlStart = c;
                        _hlCur = c;
                        RenderHighlightPreview();
                        StrokeStarted?.Invoke(ToolKind.Highlighter);
                        return;
                    }
                }
                else if (TextLayer.HitWord(words, c))
                {
                    // 框选：起笔点到当前点的矩形内文字都选中
                    _hlActive = true;
                    _hlWords = words;
                    _hlStartIdx = -1;
                    _hlStart = c;
                    _hlCur = c;
                    RenderHighlightPreview();
                    StrokeStarted?.Invoke(ToolKind.Highlighter);
                    return;
                }
            }
        }

        _undo.Push(TakeSnapshot());
        _redo.Clear();

        float p = kind == PointerDeviceType.Pen ? Math.Clamp(pt.Properties.Pressure, 0.02f, 1f) : 0.5f;
        var name = ToolName(_tool);
        _cur = new StrokeData { Tool = name, Color = _color, Width = _width };
        _cur.Points.Add(new InkPoint { X = c.X, Y = c.Y, P = p });
        _curBrush = new SolidColorBrush(ColorHelper.FromUint(_color));
        _lastContent = c;
        _lastP = p;
        _strokes.Add(_cur);
        StrokeStarted?.Invoke(_tool);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var kind = e.Pointer.PointerDeviceType;
        if (kind == PointerDeviceType.Touch)
        {
            if (_touches.ContainsKey(e.Pointer.PointerId))
            {
                _touches[e.Pointer.PointerId] = e.GetCurrentPoint(this).Position;
                UpdateTouchGesture();
            }
            return;
        }

        if (_activePointerId != e.Pointer.PointerId)
        {
            // 笔只是悬停（还没接触）：持续保持 None，保证落笔那一刻外层滚动区域不会接管
            if (kind == PointerDeviceType.Pen && !IsWhiteboard) ManipulationMode = ManipulationModes.None;
            return;
        }
        var pt = e.GetCurrentPoint(this);
        if (kind == PointerDeviceType.Pen) e.Handled = true; // 书写过程中不让笔事件继续冒泡给滚动区域
        if (kind == PointerDeviceType.Pen) PenContact?.Invoke(pt);

        if (_hlActive)
        {
            // 划词高亮拖动：实时把扫过的文字合并成整齐荧光线
            var hc = ToContent(pt.Position);
            if (!IsWhiteboard)
            {
                if (_pageW <= 0 || _pageH <= 0) return;
                hc = new Point(Math.Clamp(hc.X, 0, _pageW), Math.Clamp(hc.Y, 0, _pageH));
            }
            _hlCur = hc;
            RenderHighlightPreview();
            return;
        }

        if (_erasing)
        {
            var ec = ToContent(pt.Position);
            if (!IsWhiteboard && (ec.X < 0 || ec.Y < 0 || ec.X > _pageW || ec.Y > _pageH)) return;
            EraseAt(ec);
            return;
        }
        if (_cur == null) return;

        var c = ToContent(pt.Position);
        if (!IsWhiteboard)
        {
            if (_pageW <= 0 || _pageH <= 0) return;
            c = new Point(Math.Clamp(c.X, 0, _pageW), Math.Clamp(c.Y, 0, _pageH)); // 超出页面就贴着页边
        }
        double dx = c.X - _lastContent.X, dy = c.Y - _lastContent.Y;
        if (dx * dx + dy * dy < 0.12) return;

        float p = kind == PointerDeviceType.Pen ? Math.Clamp(pt.Properties.Pressure, 0.02f, 1f) : 0.5f;
        _cur.Points.Add(new InkPoint { X = c.X, Y = c.Y, P = p });

        _inkLayer.Children.Add(new Line
        {
            X1 = _lastContent.X,
            Y1 = _lastContent.Y,
            X2 = c.X,
            Y2 = c.Y,
            Stroke = _curBrush,
            StrokeThickness = Math.Max(1, ThicknessFor(_cur.Tool, _cur.Width, (_lastP + p) / 2f)),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = OpacityFor(_cur.Tool),
            IsHitTestVisible = false,
        });
        _lastContent = c;
        _lastP = p;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen)
        {
            e.Handled = true;
            CancelDirectManipulations(); // 抬笔时再兜底取消一次，避免惯性带动页面
        }
        EndActive(e.Pointer);
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen)
        {
            e.Handled = true;
            CancelDirectManipulations();
        }
        EndActive(e.Pointer);
    }

    private void EndActive(Microsoft.UI.Xaml.Input.Pointer pointer)
    {
        if (pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            if (_touches.Remove(pointer.PointerId))
            {
                try { ReleasePointerCapture(pointer); } catch { }
                BeginTouchGesture();
            }
            return;
        }

        if (_activePointerId != pointer.PointerId) return;
        _activePointerId = null;
        try { ReleasePointerCapture(pointer); } catch { }

        bool changed = false;
        if (_erasing)
        {
            _erasing = false;
            changed = _eraseSnapshotTaken;
        }
        else if (_hlActive)
        {
            // 划词高亮松手：生成整齐荧光线并记入撤销栈
            _hlActive = false;
            var words = _hlWords;
            _hlWords = null;
            int startIdx = _hlStartIdx;
            _hlStartIdx = -1;
            if (words != null)
            {
                var rects = TextLayer.BuildHighlightRects(words, _hlStart, _hlCur, _color, startIdx);
                if (rects.Count > 0)
                {
                    _undo.Push(TakeSnapshot());
                    _redo.Clear();
                    _highlights.AddRange(rects);
                    changed = true;
                }
            }
            RebuildHighlights(); // 清掉预览
        }
        else if (_cur != null)
        {
            var s = _cur;
            _cur = null;
            _curBrush = null;
            if (s.Points.Count == 1) DrawStroke(s); // 轻点成点
            changed = true;
        }

        StrokeEnded?.Invoke();
        if (changed) Changed?.Invoke();
    }

    // ================= 橡皮 =================

    private void EraseAt(Point c)
    {
        bool inkRemoved = false, hlRemoved = false;

        // 荧光高亮：橡皮碰到整块高亮就擦掉
        double margin = ScreenToContent(4);
        for (int i = _highlights.Count - 1; i >= 0; i--)
        {
            var h = _highlights[i];
            if (c.X >= h.X - margin && c.X <= h.X + h.W + margin && c.Y >= h.Y - margin && c.Y <= h.Y + h.H + margin)
            {
                if (!_eraseSnapshotTaken)
                {
                    _undo.Push(TakeSnapshot());
                    _redo.Clear();
                    _eraseSnapshotTaken = true;
                }
                _highlights.RemoveAt(i);
                hlRemoved = true;
            }
        }

        for (int i = _strokes.Count - 1; i >= 0; i--)
        {
            var s = _strokes[i];
            double r = Math.Max(ScreenToContent(8), ThicknessFor(s.Tool, s.Width, 1f) / 2 + 1);
            if (StrokeHit(s, c, r))
            {
                if (!_eraseSnapshotTaken)
                {
                    _undo.Push(TakeSnapshot());
                    _redo.Clear();
                    _eraseSnapshotTaken = true;
                }
                _strokes.RemoveAt(i);
                inkRemoved = true;
            }
        }
        if (inkRemoved) RebuildInk();
        if (hlRemoved) RebuildHighlights();
    }

    private static bool StrokeHit(StrokeData s, Point c, double r)
    {
        if (s.Points.Count == 1) return DistToPoint(s.Points[0].X, s.Points[0].Y, c) <= r;
        for (int i = 1; i < s.Points.Count; i++)
        {
            if (DistToSegment(c, s.Points[i - 1].X, s.Points[i - 1].Y, s.Points[i].X, s.Points[i].Y) <= r) return true;
        }
        return false;
    }

    private static double DistToPoint(double x, double y, Point c)
    {
        double dx = x - c.X, dy = y - c.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistToSegment(Point p, double ax, double ay, double bx, double by)
    {
        double vx = bx - ax, vy = by - ay;
        double wx = p.X - ax, wy = p.Y - ay;
        double len2 = vx * vx + vy * vy;
        double t = len2 <= 1e-9 ? 0 : Math.Clamp((wx * vx + wy * vy) / len2, 0, 1);
        double cx = ax + t * vx, cy = ay + t * vy;
        double dx = p.X - cx, dy = p.Y - cy;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // ================= 视图：滚轮缩放 / 触摸平移与捏合缩放（白板与笔记通用） =================

    private double CurZoom => IsWhiteboard ? _zoom : _fitScale;
    private double CurOffX => IsWhiteboard ? _offX : _fitX;
    private double CurOffY => IsWhiteboard ? _offY : _fitY;
    private double MinZoomForMode => IsWhiteboard ? MinZoom : _minScale;
    private double MaxZoomForMode => IsWhiteboard ? MaxZoom : _minScale * 8;

    private void SetViewRaw(double offX, double offY, double zoom)
    {
        if (IsWhiteboard)
        {
            _offX = offX;
            _offY = offY;
            _zoom = zoom;
        }
        else
        {
            _fitX = offX;
            _fitY = offY;
            _fitScale = zoom;
        }
    }

    /// <summary>笔记模式：限制平移范围，页面比窗口小时自动居中。</summary>
    private void ClampNotesView()
    {
        if (IsWhiteboard) return;
        double w = ActualWidth, h = ActualHeight;
        double pw = _pageW * _fitScale, ph = _pageH * _fitScale;
        if (pw <= w) _fitX = (w - pw) / 2;
        else _fitX = Math.Clamp(_fitX, w - pw, 0);
        if (ph <= h) _fitY = (h - ph) / 2;
        else _fitY = Math.Clamp(_fitY, h - ph, 0);
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!IsWhiteboard) return; // 笔记：滚轮交给外层滚动
        var pt = e.GetCurrentPoint(this);
        int delta = pt.Properties.MouseWheelDelta;
        ZoomAt(pt.Position, delta > 0 ? 1.12 : 1 / 1.12);
        e.Handled = true;
    }

    private void ZoomAt(Point screenPos, double factor)
    {
        ApplyZoom(screenPos, CurZoom * factor);
    }

    private void ApplyZoom(Point anchor, double targetZoom)
    {
        double nz = Math.Clamp(targetZoom, MinZoomForMode, MaxZoomForMode);
        double z = CurZoom, ox = CurOffX, oy = CurOffY;
        double wx = (anchor.X - ox) / z;
        double wy = (anchor.Y - oy) / z;
        SetViewRaw(anchor.X - wx * nz, anchor.Y - wy * nz, nz);
        ClampNotesView();
        ApplyTransform();
        ViewChanged?.Invoke();
    }

    private void PanBy(double dx, double dy)
    {
        if (IsWhiteboard)
        {
            _offX += dx;
            _offY += dy;
        }
        else
        {
            _fitX += dx;
            _fitY += dy;
            ClampNotesView();
        }
        ApplyTransform();
        ViewChanged?.Invoke();
    }

    private void BeginTouchGesture()
    {
        if (_touches.Count == 1)
        {
            _panLast = _touches.Values.First();
        }
        else if (_touches.Count >= 2)
        {
            var pts = _touches.Values.Take(2).ToArray();
            _pinchStartDist = Math.Max(1, Dist(pts[0], pts[1]));
            _pinchStartZoom = CurZoom;
            var mid = new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
            _pinchWorldX = (mid.X - CurOffX) / CurZoom;
            _pinchWorldY = (mid.Y - CurOffY) / CurZoom;
        }
    }

    private void UpdateTouchGesture()
    {
        if (_touches.Count == 1)
        {
            var p = _touches.Values.First();
            PanBy(p.X - _panLast.X, p.Y - _panLast.Y);
            _panLast = p;
        }
        else if (_touches.Count >= 2)
        {
            var pts = _touches.Values.Take(2).ToArray();
            double dist = Math.Max(1, Dist(pts[0], pts[1]));
            double nz = Math.Clamp(_pinchStartZoom * dist / _pinchStartDist, MinZoomForMode, MaxZoomForMode);
            var mid = new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
            SetViewRaw(mid.X - _pinchWorldX * nz, mid.Y - _pinchWorldY * nz, nz);
            ClampNotesView();
            ApplyTransform();
            ViewChanged?.Invoke();
        }
    }

    private static double Dist(Point a, Point b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
