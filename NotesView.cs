using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace StudyPad;

/// <summary>
/// 笔记（PDF）：默认连续上下滚动（单页/双页切换在文档悬浮窗里）、预加载 5 页、四周纯黑、
/// 只能在页面内书写、每页墨迹旁挂自动保存；资料库默认收起为窄条，文件行支持右键 / 笔长按菜单（打开 / 重命名 / 移动到文件夹 / 删除）。
/// 资料库只保存源文件路径，一切改名、分组都不改动源文件。
/// </summary>
public sealed class NotesView : Grid
{
    private readonly HapticEngine _haptic;
    private readonly LibraryStore _store = new();
    private readonly PenPalette _palette;

    // 顶栏
    private readonly TextBlock _docTitle = Ui.Label("未打开文档", 15, Theme.Text, semi: true);
    private readonly TextBlock _pageInfo = Ui.Label("", 13, Theme.TextSoft);
    private Button _backBtn = null!;
    private Border _headerBorder = null!;
    private TextBlock _libTitle = null!;
    private FontIcon _railIcon = null!;
    private TextBlock _railText = null!;
    private TextBlock _emptyTitle = null!, _emptySub = null!;

    // 资料库（默认收起为左侧窄条）
    private readonly ColumnDefinition _railCol = new() { Width = new GridLength(46) };
    private Border _libPanel = null!;
    private TranslateTransform _libTx = null!;
    private Border _libRail = null!;
    private Border _libDismiss = null!; // 资料库展开时盖在文档区上的透明遮罩：点一下收回资料库，不落墨
    private readonly StackPanel _libList = new() { Spacing = 2 };
    private readonly Button _importBtnTop = Ui.FlatButton("导入 PDF", 13);
    private bool _libOpen;
    private string? _selFolder;
    private string? _openItemId;

    // 页面区（连续上下滚动）
    private readonly Grid _empty = new();
    private readonly Grid _pageArea = new();
    private readonly Canvas _overlay = new();
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Enabled,
        HorizontalScrollMode = ScrollMode.Enabled,
        ZoomMode = ZoomMode.Enabled,
        MinZoomFactor = 0.4f,
        MaxZoomFactor = 5f,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
    };
    private readonly StackPanel _pagesHost = new() { Margin = new Thickness(12, 12, 12, 28), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly PagesPanel _pagesPanel = new() { Columns = 1, Spacing = 14 };
    private readonly DispatcherTimer _zoomTimer = new() { Interval = TimeSpan.FromMilliseconds(320) };
    private readonly DispatcherTimer _sharpTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _viewTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private double _lastViewZoom = 1f; // 上一次真正计算过可见窗口时的缩放
    private bool _sharpBusy;
    private int _winFirst = -1, _winLast = -1;
    private int _firstVisible, _lastVisible;
    private float _lastZoom = 1f;
    private readonly List<PageSlot> _slots = new();
    private readonly HashSet<int> _loading = new();
    private bool _palettePlaced;
    private int _activePage = -1;
    private int _pendingJumpPage = -1; // 单/双页重排后待跳回的页

    // 底部：左下角“目录”按钮 + 右下角页码跳转
    private Border _tocBtn = null!;
    private FontIcon _tocBtnIcon = null!;
    private TextBlock _tocBtnText = null!;
    private Border _pageBar = null!;
    private TextBox _pageBox = null!;
    private TextBlock _pageTotalText = null!;
    private bool _pageBoxEditing;
    private int _activeVisiblePage;

    // 目录 / 缩略图面板
    private Border _tocPanel = null!;
    private Border _tocDismiss = null!; // 目录展开时盖在文档区上的透明遮罩：点别处收回目录，不落墨
    private TextBlock _tocHeaderTitle = null!;
    private ScrollViewer _tocScroll = null!, _thumbScroll = null!;
    private StackPanel _outlineList = null!, _thumbList = null!;
    private bool _tocOpen;
    private List<TocEntry> _toc = new();
    private bool _useOutline;
    private int _thumbToken;
    private readonly Dictionary<int, BitmapImage> _thumbCache = new();
    private readonly HashSet<int> _thumbLoading = new();
    private readonly List<ThumbMeta> _thumbMetas = new();

    private sealed class TocEntry
    {
        public string Title = "";
        public int Level;
        public int Page = -1; // 0 基；-1 表示无可用目标页
    }

    private sealed class ThumbMeta
    {
        public int Page;
        public double Top, Bottom;
        public Image Img = null!;
        public Border Frame = null!;
    }

    private sealed class PageSlot
    {
        public int Index;
        public Border Frame = null!;
        public InkSurface Surface = null!;
        public BitmapImage? Bmp;
        public double Pw, Ph;
        public int Sharpness = 1; // 1=适配 2=2.5 倍 3=3.4 倍位图
        public int Retries;
    }

    // 文档状态
    private PdfDocument? _pdf;
    private int _pageCount;
    private bool _doubleMode;
    private string? _docPath;
    private string? _annPath;
    private Dictionary<int, PageAnnotations> _ann = new();
    private readonly Dictionary<(int Page, int Tier), BitmapImage> _pageCache = new();
    private readonly Dictionary<int, (double W, double H)> _pageSizes = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private bool _dirty;

    // 文字层（荧光笔划词高亮用）：按页在内存里缓存词框，不写磁盘；PDF 有文本层用 PdfPig，扫描件用系统 OCR 兜底
    private readonly Dictionary<int, List<TextWordBox>> _textCache = new();
    private readonly HashSet<int> _textLoading = new();
    private int _docToken;

    // 阅读进度（记住每份文档上次看到第几页）
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(420) };
    private int _progressPage = -1;      // 已确认保存的页
    private int _progressCandidate = -1; // 等滚动停稳后要保存的页
    private bool _restoringProgress;     // 正在恢复上次页，期间不写进度，避免把第 1 页写回去

    private const int PreloadCount = 5; // 预加载 5 页（可见页 + 前后若干页）

    public NotesView(HapticEngine haptic, Action onBack, Action onOpenSettings)
    {
        _haptic = haptic;
        _palette = new PenPalette(_haptic, documentMode: true);
        _doubleMode = AppSettings.DefaultDoublePage;
        _palette.SetDoublePage(_doubleMode);
        Background = Ui.Brush(Theme.Bg);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ================= 顶栏（返回 + 文档名 + 页码） =================
        var header = new Grid { Padding = new Thickness(14, 8, 18, 8), ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // back
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // title
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // spacer
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // page info

        _backBtn = Ui.FlatButton("← 返回", 14);
        if (_backBtn.Content is TextBlock backTb) backTb.Foreground = Ui.Brush(Theme.TextSoft);
        _backBtn.Click += async (_, _) => { await LeaveDocumentAsync(); onBack(); };
        header.Children.Add(_backBtn);

        var titlePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _docTitle.MaxWidth = 420;
        _docTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        titlePanel.Children.Add(_docTitle);
        Grid.SetColumn(titlePanel, 1);
        header.Children.Add(titlePanel);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _pageInfo.MinWidth = 64;
        _pageInfo.TextAlignment = TextAlignment.Center;
        right.Children.Add(_pageInfo);
        Grid.SetColumn(right, 3);
        header.Children.Add(right);

        _headerBorder = new Border
        {
            Background = Ui.Brush(Theme.Chrome),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header,
        };
        Children.Add(_headerBorder);

        // ================= 主体 =================
        var body = new Grid();
        body.ColumnDefinitions.Add(_railCol);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        Children.Add(body);

        _libRail = BuildRail();
        Grid.SetColumn(_libRail, 0);
        Canvas.SetZIndex(_libRail, 10);
        body.Children.Add(_libRail);

        // ----- 资料库抽屉（默认收起，展开/收起带动画；收起按钮在抽屉头部里） -----
        _libList.Children.Clear();
        var libHead = new Grid { ColumnSpacing = 4 };
        libHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        libHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        libHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        libHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var collapseBtn = Ui.FlatButton("‹", 16);
        ToolTipService.SetToolTip(collapseBtn, "收起资料库");
        collapseBtn.Click += (_, _) => ToggleLibrary(false);
        libHead.Children.Add(collapseBtn);

        _libTitle = Ui.Label("资料库", 15, Theme.Text, semi: true);
        _libTitle.Margin = new Thickness(2, 0, 0, 0);
        Grid.SetColumn(_libTitle, 1);
        libHead.Children.Add(_libTitle);

        var addFolderBtn = Ui.FlatButton("＋ 文件夹", 12);
        addFolderBtn.Click += async (_, _) => await AddFolderAsync();
        Grid.SetColumn(addFolderBtn, 2);
        libHead.Children.Add(addFolderBtn);

        _importBtnTop.Content = new TextBlock { Text = "导入 PDF", FontSize = 12, Foreground = Ui.Brush(Theme.Accent) };
        ToolTipService.SetToolTip(_importBtnTop, "导入 PDF（快捷键 Ctrl+O）");
        _importBtnTop.Click += Import_Click;
        Grid.SetColumn(_importBtnTop, 3);
        libHead.Children.Add(_importBtnTop);

        var libScroll = new ScrollViewer
        {
            Content = _libList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 10, 0, 0),
        };

        var libContent = new Grid { Padding = new Thickness(10, 10, 8, 10) };
        libContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        libContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        libContent.Children.Add(libHead);
        Grid.SetRow(libScroll, 1);
        libContent.Children.Add(libScroll);

        _libTx = new TranslateTransform { X = -296 };
        _libPanel = new Border
        {
            Width = 296,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Ui.Brush(Theme.Chrome),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = libContent,
            RenderTransform = _libTx,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(_libPanel, 0);
        Grid.SetColumnSpan(_libPanel, 2);
        Canvas.SetZIndex(_libPanel, 100);
        body.Children.Add(_libPanel);

        // ----- 页面区（四周纯黑，页面在中间纵向滚动） -----
        _pageArea = new Grid { Background = Ui.Brush(Theme.PageArea) };
        Grid.SetColumn(_pageArea, 1);
        body.Children.Add(_pageArea);

        // 资料库展开时盖在文档区上的透明遮罩：点文档区任意处先收回资料库，且不会落墨
        _libDismiss = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(_libDismiss, 1);
        Canvas.SetZIndex(_libDismiss, 50);
        _libDismiss.PointerPressed += (_, e) => { ToggleLibrary(false); e.Handled = true; };
        body.Children.Add(_libDismiss);

        _scroll.Content = _pagesHost;
        _pagesHost.Children.Add(_pagesPanel);
        _scroll.ViewChanged += (_, _) =>
        {
            // 缩放进行中 ZoomFactor 与 Offset 的更新不同步，按中间态算可见范围会算错、把正在看的页提前释放成空白；
            // 所以缩放中只更新页码，等停稳 150ms 后再重算窗口。
            if (Math.Abs(_scroll.ZoomFactor - _lastViewZoom) > 0.01)
            {
                _viewTimer.Stop();
                _viewTimer.Start();
            }
            else
            {
                UpdateVisiblePages();
            }
            if (Math.Abs(_scroll.ZoomFactor - _lastZoom) > 0.01f)
            {
                _lastZoom = _scroll.ZoomFactor;
                _zoomTimer.Stop();
                _zoomTimer.Start(); // 缩放停稳后按新档位重新渲染位图（放大不发虚）
            }
        };
        _viewTimer.Tick += (_, _) =>
        {
            _viewTimer.Stop();
            UpdateVisiblePages();
        };
        _zoomTimer.Tick += async (_, _) =>
        {
            _zoomTimer.Stop();
            await UpgradeSharpnessAsync();
        };
        _sharpTimer.Tick += async (_, _) =>
        {
            _sharpTimer.Stop();
            await UpgradeSharpnessAsync();
        };
        _scroll.SizeChanged += (_, _) => { LayoutPages(); UpdateVisiblePages(); };

        // 笔只写字、不滑页面：落在页面外灰色边距上的笔接触也取消滚动区域的直接操作（系统平移/缩放）；
        // 触摸不拦截，单指滚动与双指捏合缩放保持原样。
        _scroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen)
            {
                _scroll.CancelDirectManipulations();
                e.Handled = true;
            }
        }), true);
        _pageArea.Children.Add(_scroll);

        // 空状态
        var emptyPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 12 };
        _emptyTitle = new TextBlock { Text = "还没有打开的文档", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush(Theme.Text), HorizontalAlignment = HorizontalAlignment.Center };
        emptyPanel.Children.Add(_emptyTitle);
        _emptySub = new TextBlock
        {
            Text = "从左侧资料库选一个 PDF，或直接导入 PDF 后在上面记笔记。\n资料库只记录源文件路径，改名、建文件夹、删除都不会动源文件。",
            FontSize = 13,
            Foreground = Ui.Brush(Theme.TextMuted),
            TextAlignment = TextAlignment.Center,
            LineHeight = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var importBig = new Button
        {
            Content = "导入 PDF",
            FontSize = 14,
            Padding = new Thickness(22, 9, 22, 9),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        importBig.Click += Import_Click;
        emptyPanel.Children.Add(importBig);
        _empty.Children.Add(emptyPanel);
        _pageArea.Children.Add(_empty);

        // 悬浮笔面板（文档版：多一个 单/双 页按钮）
        _overlay = new Canvas();
        _pageArea.Children.Add(_overlay);
        _overlay.Children.Add(_palette);
        Canvas.SetLeft(_palette, 18);
        Canvas.SetTop(_palette, 14);
        _pageArea.SizeChanged += (_, _) =>
        {
            if (!_palettePlaced && _pageArea.ActualWidth > 0 && _palette.ActualWidth > 0)
            {
                _palettePlaced = true;
                PlacePalette();
            }
            LayoutPages();
            UpdateVisiblePages();
        };

        _palette.SettingsChanged += ApplyPalette;
        _palette.UndoClicked += () => { var s = ActiveSlot(); s?.Surface.Undo(); };
        _palette.RedoClicked += () => { var s = ActiveSlot(); s?.Surface.Redo(); };
        _palette.FullscreenClicked += () => _palette.SetFullscreen(App.ToggleFullScreen());
        _palette.BackRequested += async () => { await LeaveDocumentAsync(); onBack(); };
        _palette.SettingsRequested += onOpenSettings;
        _palette.PageModeChanged += dbl => SetDoubleMode(dbl);
        _palette.ClearRequested += async () =>
        {
            // 清屏：二次确认后清掉当前已加载页面的墨迹，可撤销
            int loaded = _slots.Count(s => s.Bmp != null && (s.Surface.GetStrokes().Count > 0 || s.Surface.GetHighlights().Count > 0));
            if (loaded == 0) return;
            bool ok = await ConfirmAsync("清屏？", $"会清除当前已加载的 {loaded} 页上的全部手写内容。\n清屏后仍可用撤销 ↶ 一步步恢复。", "清屏");
            if (!ok) return;
            foreach (var s in _slots)
                if (s.Bmp != null) s.Surface.ClearAllWithUndo();
        };
        ApplyPalette();

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
        _progressTimer.Tick += (_, _) =>
        {
            _progressTimer.Stop();
            if (_docPath == null || _restoringProgress) return;
            if (_progressCandidate < 0 || _progressCandidate == _progressPage) return;
            _progressPage = _progressCandidate;
            LibraryStore.SaveProgress(_docPath, _progressPage);
        };

        BuildTocUi();
        RefreshLibrary();

        // 资料库默认展开（进入文档页、还没打开文档时）；打开文档后会在 OpenItemAsync 里收起
        OpenLibraryInstant();

        // 点击资料库面板以外的地方（顶栏等）也收回资料库
        AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnViewPointerPressed), true);

        // 每次重新进入文档页：没打开文档时资料库默认展开；已打开文档则保持收起/当前状态
        Loaded += (_, _) =>
        {
            if (_pdf == null && !_libOpen) ToggleLibrary(true);
        };

        // 单/双页重排后等布局完成，再滚回原来那一页（否则内容高度变了会跳到别的位置）
        _pagesHost.LayoutUpdated += (_, _) =>
        {
            if (_pendingJumpPage < 0) return;
            int idx = _pendingJumpPage;
            _pendingJumpPage = -1;
            JumpToPage(idx);
        };
    }

    private void OnViewPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_libOpen)
        {
            var p = e.GetCurrentPoint(_libPanel).Position;
            bool inside = p.X >= 0 && p.Y >= 0 && p.X <= _libPanel.ActualWidth && p.Y <= _libPanel.ActualHeight;
            if (!inside) ToggleLibrary(false);
        }
        if (_tocOpen)
        {
            // 点击目录面板之外的任何地方（顶栏等）也收回目录
            var q = e.GetCurrentPoint(_tocPanel).Position;
            bool insideToc = q.X >= 0 && q.Y >= 0 && q.X <= _tocPanel.ActualWidth && q.Y <= _tocPanel.ActualHeight;
            if (!insideToc) ToggleToc(false);
        }
    }

    /// <summary>立刻展开资料库（不做动画），用于进入文档页时的默认状态。</summary>
    private void OpenLibraryInstant()
    {
        _libOpen = true;
        _libPanel.Visibility = Visibility.Visible;
        _libTx.X = 0;
        _libRail.Visibility = Visibility.Collapsed;
        if (_libDismiss != null) _libDismiss.Visibility = Visibility.Visible;
    }

    // ================= 底部：目录按钮 + 页码跳转 + 目录/缩略图面板 =================

    private void BuildTocUi()
    {
        // 左下角：目录按钮
        var tocBtnContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _tocBtnIcon = new FontIcon { Glyph = "\uE8FD", FontSize = 14, Foreground = Ui.Brush(Theme.TextSoft) };
        _tocBtnText = new TextBlock { Text = "目录", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft) };
        tocBtnContent.Children.Add(_tocBtnIcon);
        tocBtnContent.Children.Add(_tocBtnText);
        _tocBtn = new Border
        {
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.BorderSoft),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16, 0, 0, 16),
            Child = tocBtnContent,
            Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(_tocBtn, "目录 / 页面缩略图");
        _tocBtn.Tapped += (_, _) => ToggleToc();
        Canvas.SetZIndex(_tocBtn, 60);
        _pageArea.Children.Add(_tocBtn);

        // 右下角：页码显示与跳转
        var pageRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _pageBox = new TextBox
        {
            Width = 46,
            MinWidth = 0,
            Height = 28,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = Ui.Brush(Theme.Text),
            TextAlignment = TextAlignment.Center,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _pageBox.GotFocus += (_, _) => _pageBoxEditing = true;
        _pageBox.LostFocus += (_, _) => { _pageBoxEditing = false; CommitPageBox(); };
        _pageBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                CommitPageBox();
                e.Handled = true;
            }
        };
        _pageTotalText = new TextBlock { Text = "/ 0", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center };
        pageRow.Children.Add(_pageBox);
        pageRow.Children.Add(_pageTotalText);
        _pageBar = new Border
        {
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.BorderSoft),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8, 2, 12, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 18, 14),
            Child = pageRow,
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetZIndex(_pageBar, 60);
        _pageArea.Children.Add(_pageBar);

        // 目录 / 缩略图面板（左侧滑出盖在文档上）
        _tocHeaderTitle = Ui.Label("目录", 16, Theme.Text, semi: true);
        var closeBtn = Ui.FlatButton("✕", 14);
        ToolTipService.SetToolTip(closeBtn, "关闭目录");
        closeBtn.Click += (_, _) => ToggleToc(false);
        if (closeBtn.Content is TextBlock ctb) ctb.Foreground = Ui.Brush(Theme.TextSoft);
        var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(14, 10, 8, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(_tocHeaderTitle);
        Grid.SetColumn(closeBtn, 1);
        head.Children.Add(closeBtn);

        _outlineList = new StackPanel { Spacing = 2, Margin = new Thickness(6, 4, 6, 16) };
        _tocScroll = new ScrollViewer
        {
            Content = _outlineList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };
        _thumbList = new StackPanel { Spacing = 12, Margin = new Thickness(0, 10, 0, 20), HorizontalAlignment = HorizontalAlignment.Center };
        _thumbScroll = new ScrollViewer
        {
            Content = _thumbList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };
        _thumbScroll.ViewChanged += (_, _) => LoadVisibleThumbs();

        var tocHost = new Grid();
        tocHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tocHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        tocHost.Children.Add(head);
        var contentHost = new Grid();
        contentHost.Children.Add(_tocScroll);
        contentHost.Children.Add(_thumbScroll);
        Grid.SetRow(contentHost, 1);
        tocHost.Children.Add(contentHost);

        // 目录展开时盖在文档区上的透明遮罩（目录面板 zindex 200 在它上面）：点文档区任意处收回目录，不落墨
        _tocDismiss = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetZIndex(_tocDismiss, 150);
        _tocDismiss.PointerPressed += (_, e) => { ToggleToc(false); e.Handled = true; };
        _pageArea.Children.Add(_tocDismiss);

        _tocPanel = new Border
        {
            Width = 300,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(2, 12, 0, 12), // 悬浮卡片：页面区本身已从 46 的资料库窄条后开始，这里只留 2px 紧贴窄条
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Child = tocHost,
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetZIndex(_tocPanel, 200);
        _pageArea.Children.Add(_tocPanel);
    }

    private void ToggleToc() => ToggleToc(!_tocOpen);

    private void ToggleToc(bool open)
    {
        _tocOpen = open;
        _tocPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (_tocDismiss != null) _tocDismiss.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) BuildTocContent();
    }

    /// <summary>有书签（PDF 目录）就列目录，没有就列页面缩略图。</summary>
    private void BuildTocContent()
    {
        _useOutline = _toc.Count > 0;
        _tocScroll.Visibility = _useOutline ? Visibility.Visible : Visibility.Collapsed;
        _thumbScroll.Visibility = _useOutline ? Visibility.Collapsed : Visibility.Visible;

        if (_useOutline)
        {
            _outlineList.Children.Clear();
            foreach (var e in _toc)
            {
                var entry = e;
                var tb = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(entry.Title) ? "（无标题）" : entry.Title,
                    FontSize = 13,
                    Foreground = Ui.Brush(entry.Page >= 0 ? Theme.Text : Theme.TextMuted),
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var row = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8 + Math.Min(entry.Level, 6) * 14, 6, 8, 6),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Child = tb,
                };
                if (entry.Page >= 0)
                {
                    row.Tapped += (_, _) => JumpToPage(entry.Page);
                    row.PointerEntered += (_, _) => row.Background = Ui.Brush(Theme.Hover);
                    row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                }
                _outlineList.Children.Add(row);
            }
        }
        else
        {
            if (_thumbMetas.Count == 0) BuildThumbItems();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_tocOpen || _useOutline || _thumbMetas.Count == 0) return;
                int cur = Math.Clamp(_activeVisiblePage, 0, _thumbMetas.Count - 1);
                var m = _thumbMetas[cur];
                try { _thumbScroll.ChangeView(null, Math.Max(0, m.Top - 80), null, true); } catch { }
                LoadVisibleThumbs();
            });
        }
    }

    private void BuildThumbItems()
    {
        _thumbList.Children.Clear();
        _thumbMetas.Clear();
        _thumbCache.Clear();
        _thumbLoading.Clear();
        _thumbToken++;
        if (_pageCount <= 0) return;

        const double w = 168;
        double y = 0;
        for (int i = 0; i < _pageCount; i++)
        {
            double ph = _pageSizes.TryGetValue(i, out var sz) && sz.W > 0 ? w * sz.H / sz.W : w * 1.414;
            var img = new Image { Width = w, Height = ph, Stretch = Stretch.Uniform };
            var frame = new Border
            {
                Width = w,
                Height = ph,
                Background = Ui.Brush("#FFFFFF"),
                BorderBrush = Ui.Brush(Theme.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Child = img,
            };
            var num = new TextBlock
            {
                Text = (i + 1).ToString(),
                FontSize = 13,
                Foreground = Ui.Brush(Theme.TextSoft),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
            };
            var sp = new StackPanel();
            sp.Children.Add(frame);
            sp.Children.Add(num);
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 8, 8, 6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = sp,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            int page = i;
            row.Tapped += (_, _) => JumpToPage(page);
            row.PointerEntered += (_, _) => row.Background = Ui.Brush(Theme.Hover);
            row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

            double itemH = ph + 16 + 6 + 20 + 6; // 上下内边距 + 数字高度 + 余量
            _thumbMetas.Add(new ThumbMeta { Page = i, Top = y, Bottom = y + itemH, Img = img, Frame = frame });
            _thumbList.Children.Add(row);
            y += itemH + 12;
        }
    }

    /// <summary>按可见范围懒加载缩略图，远处释放。</summary>
    private void LoadVisibleThumbs()
    {
        if (!_tocOpen || _useOutline || _thumbMetas.Count == 0) return;
        double vTop = _thumbScroll.VerticalOffset;
        double vBot = vTop + Math.Max(1, _thumbScroll.ViewportHeight);
        double keepTop = vTop - 600, keepBot = vBot + 600;
        foreach (var m in _thumbMetas)
        {
            bool vis = m.Bottom >= keepTop && m.Top <= keepBot;
            if (vis)
            {
                if (m.Img.Source == null) _ = EnsureThumbAsync(m.Page, m.Img);
            }
            else if (m.Top < vTop - 2200 || m.Top > vBot + 2200)
            {
                if (m.Img.Source != null)
                {
                    m.Img.Source = null;
                    _thumbCache.Remove(m.Page);
                }
            }
        }
    }

    private async Task EnsureThumbAsync(int pageIndex, Image target)
    {
        if (_thumbCache.TryGetValue(pageIndex, out var cached))
        {
            target.Source = cached;
            return;
        }
        if (_pdf == null || !_thumbLoading.Add(pageIndex)) return;
        int token = _thumbToken;
        try
        {
            using var page = _pdf.GetPage((uint)pageIndex);
            using var ms = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = 220 });
            if (token != _thumbToken || _pdf == null) return;
            ms.Seek(0);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(ms);
            if (token != _thumbToken) return;
            _thumbCache[pageIndex] = bmp;
            target.Source = bmp;
        }
        catch { }
        finally { _thumbLoading.Remove(pageIndex); }
    }

    private void CommitPageBox()
    {
        if (_slots.Count == 0) return;
        int n = int.TryParse(_pageBox.Text.Trim(), out int v) ? Math.Clamp(v, 1, _slots.Count) : Math.Clamp(_activeVisiblePage + 1, 1, _slots.Count);
        _pageBox.Text = n.ToString();
        JumpToPage(n - 1);
    }

    /// <summary>某一页所在行在滚动内容里的顶部位置（内容坐标，不含 pagesHost 外边距）。</summary>
    private double RowTopForPage(int index)
    {
        int cols = _doubleMode ? 2 : 1;
        int rowStart = (index / cols) * cols;
        double acc = 0;
        for (int start = 0; start < _slots.Count; start += cols)
        {
            if (start == rowStart) return acc;
            double rh = 0;
            for (int c = 0; c < cols && start + c < _slots.Count; c++)
                rh = Math.Max(rh, _slots[start + c].Frame.Height);
            if (rh <= 0) rh = 400;
            acc += rh + 14;
        }
        return acc;
    }

    /// <summary>跳到指定页（0 基）：按该页所在行的位置滚动（不依赖 TransformToVisual，布局中调用也准）。</summary>
    public void JumpToPage(int index)
    {
        if (index < 0 || index >= _slots.Count) return;
        double zoom = Math.Max(0.05, _scroll.ZoomFactor);
        double y = Math.Max(0, (RowTopForPage(index) + _pagesHost.Margin.Top) * zoom);
        try { _scroll.ChangeView(0, y, null, true); }
        catch { }
        _activeVisiblePage = index;
        _activePage = index;
        if (!_pageBoxEditing && _pageBox != null) _pageBox.Text = (index + 1).ToString();
        // 跳页是明确的目标页：立即记住进度，不受 ChangeView 异步完成的中间态影响
        if (_docPath != null)
        {
            _progressTimer.Stop();
            _restoringProgress = false;
            _progressPage = index;
            _progressCandidate = index;
            LibraryStore.SaveProgress(_docPath, index);
        }
        // ChangeView 是异步的：先排一次，ViewChanged 后还会再刷新一次，确保目标页进预加载窗口
        UpdateVisiblePages();
        DispatcherQueue.TryEnqueue(UpdateVisiblePages);
    }

    /// <summary>用 PdfPig 读 PDF 书签（目录）；没有或读取失败返回空。</summary>
    private static List<TocEntry> ReadOutline(string path)
    {
        var list = new List<TocEntry>();
        try
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(path);
            if (doc.TryGetBookmarks(out var bookmarks) && bookmarks.Roots.Count > 0)
            {
                void Walk(UglyToad.PdfPig.Outline.BookmarkNode node, int depth)
                {
                    int pg = -1;
                    if (node is UglyToad.PdfPig.Outline.DocumentBookmarkNode dn) pg = dn.PageNumber - 1; // PdfPig 页码 1 基
                    list.Add(new TocEntry { Title = node.Title ?? "", Level = depth, Page = pg });
                    foreach (var c in node.Children) Walk(c, depth + 1);
                }
                foreach (var r in bookmarks.Roots) Walk(r, 0);
            }
        }
        catch { }
        return list;
    }

    // ================= 全局设置 =================

    private void PlacePalette()
    {
        if (_pageArea.ActualWidth <= 0 || _palette.ActualWidth <= 0) return;
        double s = Math.Clamp(AppSettings.PaletteScale, 0.7, 1.6);
        Canvas.SetLeft(_palette, Math.Max(12, _pageArea.ActualWidth - _palette.ActualWidth * s - 16));
    }

    public void ApplyGlobalSettings()
    {
        _pageArea.Background = Ui.Brush(Theme.PageArea);
        _palette.RefreshFromSettings();
        if (_palettePlaced) PlacePalette();
        ApplyPalette();
    }

    public void ApplyTheme()
    {
        Background = Ui.Brush(Theme.Bg);
        _headerBorder.Background = Ui.Brush(Theme.Chrome);
        _headerBorder.BorderBrush = Ui.Brush(Theme.Border);
        _docTitle.Foreground = Ui.Brush(Theme.Text);
        if (_backBtn != null && _backBtn.Content is TextBlock backTb) backTb.Foreground = Ui.Brush(Theme.TextSoft);
        if (_tocBtn != null)
        {
            _tocBtn.Background = Ui.Brush(Theme.Surface);
            _tocBtn.BorderBrush = Ui.Brush(Theme.BorderSoft);
            _tocBtnIcon.Foreground = Ui.Brush(Theme.TextSoft);
            _tocBtnText.Foreground = Ui.Brush(Theme.TextSoft);
            _pageBar.Background = Ui.Brush(Theme.Surface);
            _pageBar.BorderBrush = Ui.Brush(Theme.BorderSoft);
            _pageBox.Foreground = Ui.Brush(Theme.Text);
            _pageTotalText.Foreground = Ui.Brush(Theme.TextSoft);
            _tocPanel.Background = Ui.Brush(Theme.Surface);
            _tocPanel.BorderBrush = Ui.Brush(Theme.Border);
            _tocHeaderTitle.Foreground = Ui.Brush(Theme.Text);
            if (_tocOpen) BuildTocContent();
        }
        _pageInfo.Foreground = Ui.Brush(Theme.TextSoft);
        _libPanel.Background = Ui.Brush(Theme.Chrome);
        _libPanel.BorderBrush = Ui.Brush(Theme.Border);
        _libRail.Background = Ui.Brush(Theme.Chrome);
        _libRail.BorderBrush = Ui.Brush(Theme.Border);
        _railIcon.Foreground = Ui.Brush(Theme.TextMuted);
        _railText.Foreground = Ui.Brush(Theme.TextMuted);
        _libTitle.Foreground = Ui.Brush(Theme.Text);
        if (_importBtnTop.Content is TextBlock itb) itb.Foreground = Ui.Brush(Theme.Accent);
        _emptyTitle.Foreground = Ui.Brush(Theme.Text);
        _emptySub.Foreground = Ui.Brush(Theme.TextMuted);
        foreach (var s in _slots) s.Frame.BorderBrush = Ui.Brush(Theme.Border);
        RefreshLibrary();
        _palette.ApplyTheme();
        _pageArea.Background = Ui.Brush(Theme.PageArea);
    }

    private PageSlot? ActiveSlot()
    {
        if (_activePage >= 0 && _activePage < _slots.Count) return _slots[_activePage];
        return _slots.FirstOrDefault(s => s.Bmp != null);
    }

    private void ApplyPalette()
    {
        var tool = InkSurface.ParseTool(AppSettings.Tool);
        foreach (var s in _slots) s.Surface.SetTool(tool, _palette.Color, _palette.StrokeWidth);
        _haptic.Enabled = AppSettings.HapticEnabled;
    }

    // ================= 资料库 UI =================

    private Border BuildRail()
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _railIcon = new FontIcon
        {
            Glyph = "\uE8B7",
            FontSize = 16,
            Foreground = Ui.Brush(Theme.TextMuted),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        sp.Children.Add(_railIcon);
        _railText = new TextBlock
        {
            Text = "资\n料\n库",
            FontSize = 12,
            Foreground = Ui.Brush(Theme.TextMuted),
            TextAlignment = TextAlignment.Center,
            LineHeight = 17,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        sp.Children.Add(_railText);
        var rail = new Border
        {
            Background = Ui.Brush(Theme.Chrome),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sp,
        };
        ToolTipService.SetToolTip(rail, "展开资料库");
        rail.Tapped += (_, _) => ToggleLibrary(true);
        return rail;
    }

    private void ToggleLibrary(bool open)
    {
        if (_libOpen == open) return;
        _libOpen = open;
        var sb = new Storyboard();
        if (open)
        {
            if (_tocOpen) ToggleToc(false); // 资料库展开时收起目录，避免互相遮挡
            _libPanel.Visibility = Visibility.Visible;
            _libRail.Visibility = Visibility.Collapsed;
            _libDismiss.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation
            {
                From = -296,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(240)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(anim, _libTx);
            Storyboard.SetTargetProperty(anim, "X");
            sb.Children.Add(anim);
        }
        else
        {
            var anim = new DoubleAnimation
            {
                From = _libTx.X,
                To = -296,
                Duration = new Duration(TimeSpan.FromMilliseconds(190)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            };
            Storyboard.SetTarget(anim, _libTx);
            Storyboard.SetTargetProperty(anim, "X");
            sb.Children.Add(anim);
            sb.Completed += (_, _) =>
            {
                if (_libOpen) return;
                _libPanel.Visibility = Visibility.Collapsed;
                _libRail.Visibility = Visibility.Visible;
                _libDismiss.Visibility = Visibility.Collapsed;
            };
        }
        sb.Begin();
    }

    private void RefreshLibrary()
    {
        if (_libList == null) return;
        _libList.Children.Clear();

        _libList.Children.Add(FolderRow(null, "未分组", _store.Data.Items.Count(i => i.FolderId == null), false));
        foreach (var f in _store.Data.Folders)
            _libList.Children.Add(FolderRow(f.Id, f.Name, _store.Data.Items.Count(i => i.FolderId == f.Id), true));

        var items = _store.Data.Items
            .Where(i => i.FolderId == _selFolder)
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var it in items) _libList.Children.Add(ItemRow(it));
    }

    private Border FolderRow(string? folderId, string name, int count, bool real)
    {
        bool selected = folderId == _selFolder;
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 4, 6),
            Background = selected ? Ui.Brush(Theme.SelBg) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        var grid = new Grid { ColumnSpacing = 2 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new FontIcon
        {
            Glyph = real ? "\uE8B7" : "\uE8A5",
            FontSize = 13,
            Foreground = Ui.Brush(selected ? Theme.Accent : Theme.TextMuted),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 13,
            Foreground = Ui.Brush(selected ? Theme.Accent : Theme.Text),
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 130,
        });
        left.Children.Add(new TextBlock { Text = $"({count})", FontSize = 12, Foreground = Ui.Brush(Theme.TextMuted), VerticalAlignment = VerticalAlignment.Center });
        grid.Children.Add(left);

        if (real)
        {
            var rename = Ui.FlatButton("✎", 12);
            ToolTipService.SetToolTip(rename, "重命名文件夹");
            rename.Click += async (_, _) =>
            {
                var f = _store.Data.Folders.FirstOrDefault(x => x.Id == folderId);
                if (f == null) return;
                var nn = await PromptAsync("重命名文件夹", f.Name);
                if (nn == null) return;
                _store.RenameFolder(f.Id, nn);
                RefreshLibrary();
            };
            Grid.SetColumn(rename, 1);
            grid.Children.Add(rename);

            var del = Ui.FlatButton("✕", 12);
            ToolTipService.SetToolTip(del, "删除文件夹（里面的文件回到未分组）");
            del.Click += async (_, _) =>
            {
                var f = _store.Data.Folders.FirstOrDefault(x => x.Id == folderId);
                if (f == null) return;
                bool ok = await ConfirmAsync("删除文件夹？", $"“{f.Name}”会被删除，里面的文件记录会回到“未分组”，不会删除任何源文件。", "删除");
                if (!ok) return;
                _store.DeleteFolder(f.Id);
                if (_selFolder == f.Id) _selFolder = null;
                RefreshLibrary();
            };
            Grid.SetColumn(del, 2);
            grid.Children.Add(del);
        }

        row.Child = grid;
        row.Tapped += (_, _) =>
        {
            _selFolder = folderId;
            RefreshLibrary();
        };
        return row;
    }

    /// <summary>文件行：左键打开；右键或笔长按（Holding）弹出菜单（打开 / 重命名 / 移动到文件夹 / 删除）。</summary>
    private Border ItemRow(LibraryItem it)
    {
        bool opened = it.Id == _openItemId;
        var name = new TextBlock
        {
            Text = it.Name,
            FontSize = 13,
            Foreground = Ui.Brush(opened ? Theme.Accent : Theme.Text),
            FontWeight = opened ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 7, 8, 7),
            Background = opened ? Ui.Brush(Theme.Surface2) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = name,
        };
        ToolTipService.SetToolTip(row, it.Path + "\n右键 / 笔长按：打开、重命名、移动到文件夹、删除");

        var menu = BuildItemMenu(it);
        row.ContextFlyout = menu;
        row.Tapped += async (_, _) => await OpenItemSafeAsync(it);
        row.RightTapped += (_, e) =>
        {
            menu.ShowAt(row, e.GetPosition(row));
            e.Handled = true;
        };
        row.Holding += (_, e) =>
        {
            if (e.PointerDeviceType == PointerDeviceType.Pen || e.PointerDeviceType == PointerDeviceType.Touch)
            {
                menu.ShowAt(row, e.GetPosition(row));
                e.Handled = true;
            }
        };
        return row;
    }

    private MenuFlyout BuildItemMenu(LibraryItem it)
    {
        var menu = new MenuFlyout();

        var open = new MenuFlyoutItem { Text = "打开" };
        open.Click += async (_, _) => await OpenItemSafeAsync(it);
        menu.Items.Add(open);

        var rename = new MenuFlyoutItem { Text = "重命名…" };
        rename.Click += async (_, _) => await RenameItemAsync(it);
        menu.Items.Add(rename);

        var move = new MenuFlyoutItem { Text = "移动到文件夹…" };
        move.Click += async (_, _) => await MoveItemAsync(it);
        menu.Items.Add(move);

        menu.Items.Add(new MenuFlyoutSeparator());

        var del = new MenuFlyoutItem { Text = "删除（仅从资料库移除）" };
        del.Click += async (_, _) => await DeleteItemAsync(it);
        menu.Items.Add(del);

        return menu;
    }

    private async Task RenameItemAsync(LibraryItem it)
    {
        var nn = await PromptAsync("重命名", it.Name, "资料库里的显示名称，不会改动源文件");
        if (nn == null) return;
        _store.RenameItem(it.Id, nn);
        if (_docPath != null && string.Equals(_docPath, it.Path, StringComparison.OrdinalIgnoreCase)) _docTitle.Text = nn;
        RefreshLibrary();
    }

    private async Task DeleteItemAsync(LibraryItem it)
    {
        bool ok = await ConfirmAsync("从资料库删除？", $"只会移除这条记录，不会删除源文件：\n{it.Path}", "删除");
        if (!ok) return;
        _store.RemoveItem(it.Id);
        if (_openItemId == it.Id) CloseDocument();
        RefreshLibrary();
    }

    // ================= 资料库操作 =================

    private async Task AddFolderAsync()
    {
        var name = await PromptAsync("新建文件夹", "", "文件夹名称");
        if (name == null) return;
        _store.AddFolder(name);
        RefreshLibrary();
    }

    private async Task MoveItemAsync(LibraryItem it)
    {
        var options = new List<(string? Id, string Name)> { (null, "未分组") };
        foreach (var f in _store.Data.Folders) options.Add((f.Id, f.Name));

        var list = new ListView { Width = 300, MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
        foreach (var o in options) list.Items.Add(o.Name);
        int cur = options.FindIndex(o => o.Id == it.FolderId);
        list.SelectedIndex = cur < 0 ? 0 : cur;

        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "移动到…",
            Content = list,
            PrimaryButtonText = "移动",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        int ix = list.SelectedIndex;
        if (ix < 0 || ix >= options.Count) return;
        _store.MoveItem(it.Id, options[ix].Id);
        RefreshLibrary();
    }

    private async void Import_Click(object? sender, RoutedEventArgs e) => await ImportPdfAsync();

    private bool _importBusy;

    /// <summary>弹出文件选择器导入 PDF 并直接打开（“导入 PDF”按钮与 Ctrl+O 共用）。</summary>
    public async Task ImportPdfAsync()
    {
        if (_importBusy) return;
        _importBusy = true;
        try
        {
            if (App.Shell == null) return;
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".pdf");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Shell));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            var existing = _store.Data.Items.FirstOrDefault(i => string.Equals(i.Path, file.Path, StringComparison.OrdinalIgnoreCase));
            var item = existing ?? _store.AddItem(file.Path, _selFolder);
            RefreshLibrary();
            await OpenItemSafeAsync(item);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("导入失败", ex.Message);
        }
        finally { _importBusy = false; }
    }

    private async Task OpenItemSafeAsync(LibraryItem item)
    {
        try { await OpenItemAsync(item); }
        catch (Exception ex) { await ShowMessageAsync("打开失败", ex.Message); }
    }

    // ================= 文档打开 / 连续滚动页面 =================

    private async Task OpenItemAsync(LibraryItem item)
    {
        if (!File.Exists(item.Path))
        {
            await ShowMessageAsync("找不到源文件", $"源文件被移动或删除了：\n{item.Path}\n\n把它放回原位置即可重新打开；也可以从资料库移除这条记录（不会删除任何文件）。");
            return;
        }

        // 切换到另一份 PDF 时先弹出保存提示（保存当前批注 + 记住当前页），取消则不切换
        bool switching = _pdf != null && _docPath != null && !string.Equals(_docPath, item.Path, StringComparison.OrdinalIgnoreCase);
        if (switching)
        {
            string curName = _docTitle.Text;
            int curPage = Math.Clamp(_activeVisiblePage, 0, Math.Max(0, _pageCount - 1)) + 1;
            bool ok = await ConfirmAsync(
                "切换文档？",
                $"当前文档《{curName}》的手写批注会写入源 PDF 并先保存，当前看到第 {curPage} 页也会记住。\n确定打开《{item.Name}》？",
                "保存并打开");
            if (!ok) return;
        }

        await BakeCurrentBeforeSwitchAsync();
        PdfDocument doc;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(item.Path);
            doc = await PdfDocument.LoadFromFileAsync(file);
            if (doc.PageCount == 0)
            {
                await ShowMessageAsync("打不开", "这个 PDF 没有页面。");
                return;
            }
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("打不开这个 PDF", "读取失败：" + ex.Message);
            return;
        }

        _pdf = doc;
        _pageCount = (int)doc.PageCount;
        _docPath = item.Path;
        _openItemId = item.Id;
        _pageCache.Clear();
        _pageSizes.Clear();
        _annPath = LibraryStore.AnnotationPath(item.Path);
        _ann = LibraryStore.LoadAnnotations(_annPath);
        _docToken++;
        _textCache.Clear();
        _textLoading.Clear();
        _docTitle.Text = item.Name;
        _activePage = -1;
        _progressTimer.Stop();
        _progressCandidate = -1;
        _progressPage = -1;
        _restoringProgress = false;
        int savedPage = LibraryStore.LoadProgress(item.Path); // 上次看到第几页（0 基），没有为 -1

        for (int i = 0; i < _pageCount; i++)
        {
            try
            {
                using var pg = doc.GetPage((uint)i);
                _pageSizes[i] = (pg.Size.Width, pg.Size.Height);
            }
            catch { _pageSizes[i] = (595, 842); }
        }

        // 读 PDF 书签（目录）：有则目录面板显示书签，无则显示页面缩略图
        try
        {
            string pth = item.Path;
            _toc = await Task.Run(() => ReadOutline(pth));
        }
        catch { _toc = new List<TocEntry>(); }
        _thumbCache.Clear();
        _thumbLoading.Clear();
        _thumbMetas.Clear();
        _thumbList.Children.Clear();
        _outlineList.Children.Clear();
        _thumbToken++;
        ToggleToc(false);

        _doubleMode = AppSettings.DefaultDoublePage;
        _palette.SetDoublePage(_doubleMode);

        BuildSlots();

        _empty.Visibility = Visibility.Collapsed;
        _scroll.Visibility = Visibility.Visible;
        RefreshLibrary();
        _lastZoom = 1f;
        _scroll.ChangeView(0, 0, 1f, true);
        LayoutPages();

        // 恢复上次看到的页（等布局完成后由 _pendingJumpPage 跳过去）；恢复期间不写进度，避免把第 1 页写回去
        int restore = Math.Clamp(savedPage, 0, Math.Max(0, _pageCount - 1));
        if (savedPage < 0) restore = 0;
        _restoringProgress = restore > 0;
        _progressPage = restore;
        _progressCandidate = restore;
        _pendingJumpPage = restore > 0 ? restore : -1;
        UpdateVisiblePages();

        // 打开文档后资料库收起
        if (_libOpen) ToggleLibrary(false);

        // 底部目录按钮、页码跳转显示出来
        _tocBtn.Visibility = Visibility.Visible;
        _pageBar.Visibility = Visibility.Visible;
        _pageTotalText.Text = "/ " + _pageCount;
        _pageBox.Text = (restore + 1).ToString();
        _activeVisiblePage = restore;
    }

    private void CloseDocument()
    {
        SaveNow();
        _progressTimer.Stop();
        _pdf = null;
        _docPath = null;
        _annPath = null;
        _openItemId = null;
        _pageCount = 0;
        _activePage = -1;
        _progressPage = -1;
        _progressCandidate = -1;
        _restoringProgress = false;
        _pageCache.Clear();
        _pageSizes.Clear();
        _ann = new();
        _docToken++;
        _textCache.Clear();
        _textLoading.Clear();
        _loading.Clear();
        _slots.Clear();
        _pagesPanel.Children.Clear();
        _scroll.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Visible;
        _docTitle.Text = "未打开文档";
        _pageInfo.Text = "";
        ToggleToc(false);
        _tocBtn.Visibility = Visibility.Collapsed;
        _pageBar.Visibility = Visibility.Collapsed;
        _toc.Clear();
        _thumbCache.Clear();
        _thumbLoading.Clear();
        _thumbMetas.Clear();
        _thumbList.Children.Clear();
        _outlineList.Children.Clear();
        _thumbToken++;
    }

    private void BuildSlots()
    {
        _slots.Clear();
        _pagesPanel.Children.Clear();
        _loading.Clear();
        if (_pdf == null) return;

        for (int i = 0; i < _pageCount; i++)
        {
            var slot = new PageSlot { Index = i };
            slot.Surface = new InkSurface(false);
            slot.Frame = new Border
            {
                Background = Ui.Brush("#FFFFFF"),
                BorderBrush = Ui.Brush(Theme.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Child = slot.Surface,
            };
            slot.Surface.Activated += () => _activePage = slot.Index;
            slot.Surface.PenContact += pt => _haptic.TryAttach(pt);
            slot.Surface.StrokeStarted += t => _haptic.BeginStroke(InkSurface.HapticToolKey(t));
            slot.Surface.StrokeEnded += () => _haptic.EndStroke();
            slot.Surface.Changed += () => OnSurfaceChanged(slot);
            // 荧光笔划词高亮需要当前页的文字词框；还没识别/扫描件未 OCR 完时返回 null（退回自由荧光笔）
            var captured = slot;
            slot.Surface.GetTextWords = () => _textCache.TryGetValue(captured.Index, out var w) && w.Count > 0 ? w : null;
            _slots.Add(slot);
        }
        ApplyPalette();
        // 新的页面框直接放进排版面板（只加新元素，不搬运旧元素）
        _pagesPanel.Children.Clear();
        _pagesPanel.Columns = _doubleMode ? 2 : 1;
        foreach (var s in _slots) _pagesPanel.Children.Add(s.Frame);
        LayoutPages();
    }

    /// <summary>按可用宽度等比例设置每页容器尺寸，并让排版面板按单/双页重排。</summary>
    private void LayoutPages()
    {
        if (_slots.Count == 0) return;
        double avail = _pageArea.ActualWidth - 24 - 16; // 左右边距 12 + 给纵向滚动条预留
        if (avail < 120) return;
        int cols = _doubleMode ? 2 : 1;
        double colW = Math.Max(80, (avail - 14 * (cols - 1)) / cols);
        _pagesPanel.Columns = cols;
        _pagesPanel.Spacing = 14;
        _pagesPanel.ColumnWidth = colW;
        _pagesPanel.InvalidateMeasure();
        foreach (var s in _slots)
        {
            if (!_pageSizes.TryGetValue(s.Index, out var sz) || sz.W <= 0) continue;
            s.Pw = sz.W;
            s.Ph = sz.H;
            s.Frame.Width = colW - 2;
            s.Frame.Height = Math.Max(40, colW * sz.H / sz.W - 2);
        }
    }

    private void SetDoubleMode(bool dbl)
    {
        if (_doubleMode == dbl) return;
        int keep = Math.Clamp(_activeVisiblePage, 0, Math.Max(0, _slots.Count - 1));
        _doubleMode = dbl;
        _palette.SetDoublePage(dbl);
        if (_pdf == null) return;
        // 只改排版面板的列数并重排，不搬运页面框（避免 WinUI COMException）
        _pagesPanel.Columns = dbl ? 2 : 1;
        LayoutPages();
        UpdateVisiblePages();
        // 布局高度变了：等下一轮布局后跳回切换前看的页
        _pendingJumpPage = keep;
    }

    /// <summary>
    /// 计算当前可见页并维护“预加载 5 页”窗口：窗口外的页面位图释放，回到窗口内时重新渲染并恢复该页墨迹。
    /// 同时更新顶栏页码指示。
    /// </summary>
    private void UpdateVisiblePages()
    {
        if (_slots.Count == 0 || _pdf == null) return;
        _lastViewZoom = _scroll.ZoomFactor;
        int cols = _doubleMode ? 2 : 1;
        double zoom = Math.Max(0.05, _scroll.ZoomFactor); // 缩放后 Offset/Viewport 是按显示像素计的，先换回内容坐标
        double viewTop = _scroll.VerticalOffset / zoom - 12;
        double viewBottom = viewTop + _scroll.ViewportHeight / zoom;

        int firstVisible = -1, lastVisible = -1;
        double acc = 0;
        for (int start = 0; start < _slots.Count; start += cols)
        {
            double rh = 0;
            for (int c = 0; c < cols && start + c < _slots.Count; c++)
                rh = Math.Max(rh, _slots[start + c].Frame.Height);
            if (rh <= 0) rh = 400;
            double rTop = acc, rBot = acc + rh;
            if (rBot >= viewTop && rTop <= viewBottom)
            {
                if (firstVisible < 0) firstVisible = start;
                lastVisible = Math.Min(start + cols - 1, _slots.Count - 1);
            }
            acc = rBot + 14;
        }
        if (firstVisible < 0) { firstVisible = 0; lastVisible = Math.Min(cols - 1, _slots.Count - 1); }

        // 预加载窗口：覆盖“当前所有可见页 + 前后各 2 页”，且至少 PreloadCount 页。
        // 缩小后一屏可能同时露出远多于 5 页，固定 5 页会让很多可见页一直空着。
        int winFirst = Math.Max(0, firstVisible - 2);
        int winLast = Math.Min(_slots.Count - 1, lastVisible + 2);
        if (winLast - winFirst + 1 < PreloadCount)
        {
            // 不足 5 页时以可见区为中心向前后补齐
            int need = PreloadCount - (winLast - winFirst + 1);
            int addBefore = Math.Min(winFirst, need / 2);
            winFirst -= addBefore;
            need -= addBefore;
            int addAfter = Math.Min(_slots.Count - 1 - winLast, need);
            winLast += addAfter;
            need -= addAfter;
            winFirst = Math.Max(0, winFirst - need);
        }

        _winFirst = winFirst;
        _winLast = winLast;
        _firstVisible = firstVisible;
        _lastVisible = lastVisible;
        for (int i = winFirst; i <= winLast; i++) _ = EnsureSlotLoadedAsync(i);

        // 窗口外：释放位图（墨迹数据仍在 _ann / 已保存）；留 4 页缓冲，避免边缘滚动/缩放时刚滑出去的页被立刻清空闪白
        int keepFirst = Math.Max(0, winFirst - 4);
        int keepLast = Math.Min(_slots.Count - 1, winLast + 4);
        for (int i = 0; i < _slots.Count; i++)
        {
            if (i >= keepFirst && i <= keepLast) continue;
            var s = _slots[i];
            if (s.Bmp != null)
            {
                s.Bmp = null;
                s.Surface.ShowPage(null, 0, 0, null);
            }
        }
        foreach (var key in _pageCache.Keys.ToList())
            if (key.Page < keepFirst || key.Page > keepLast) _pageCache.Remove(key);
        ArmSharpUpgradeIfNeeded();

        _pageInfo.Text = lastVisible > firstVisible ? $"{firstVisible + 1}-{lastVisible + 1} / {_slots.Count}" : $"{firstVisible + 1} / {_slots.Count}";
        _activeVisiblePage = firstVisible;
        if (!_pageBoxEditing && _pageBox != null) _pageBox.Text = (firstVisible + 1).ToString();
        if (_pageTotalText != null) _pageTotalText.Text = "/ " + _slots.Count;

        // 记住当前页：滚动/跳页停稳约 0.4 秒后保存，避免缩放瞬间或异步滚动的中间值把进度写乱
        if (_docPath != null && !_restoringProgress)
        {
            if (firstVisible == _progressPage)
            {
                _progressTimer.Stop();
                _progressCandidate = _progressPage;
            }
            else if (firstVisible != _progressCandidate || !_progressTimer.IsEnabled)
            {
                _progressCandidate = firstVisible;
                _progressTimer.Stop();
                _progressTimer.Start();
            }
        }
    }

    private async Task EnsureSlotLoadedAsync(int idx)
    {
        if (_pdf == null || idx < 0 || idx >= _slots.Count) return;
        var slot = _slots[idx];
        if (slot.Bmp != null) return; // 已有图（低清预览或清晰版）
        if (!_loading.Add(idx)) return;
        _ = EnsureTextLayerAsync(idx); // 后台准备该页文字层（划词高亮用），不阻塞页面渲染
        try
        {
            if (!_pageSizes.TryGetValue(idx, out var sz)) sz = (595, 842);
            slot.Pw = sz.W;
            slot.Ph = sz.H;

            // 该页已有够清晰的缓存（例如缩放/翻回看过的页）就直接用高清图，不再闪一下模糊预览
            if (TryGetCachedSharp(idx, out var cachedHi, out int cachedTier))
            {
                slot.Bmp = cachedHi;
                slot.Sharpness = cachedTier;
                _ann.TryGetValue(idx, out var cachedAnnot);
                slot.Surface.ShowPage(cachedHi, slot.Pw, slot.Ph,
                    cachedAnnot != null ? new List<StrokeData>(cachedAnnot.Strokes) : null,
                    cachedAnnot != null ? new List<HighlightData>(cachedAnnot.Highlights) : null);
                ApplyPalette();
                slot.Retries = 0;
                ArmSharpUpgradeIfNeeded();
                return;
            }

            // 第一次出现的页：只先渲染低清预览图（类似 Edge 先出模糊图，很快）；清晰版交给 UpgradeSharpnessAsync 串行补
            var low = await RenderPageAsync(idx, 0);
            if (low == null || _pdf == null || idx >= _slots.Count || _slots[idx] != slot) return;
            slot.Bmp = low;
            slot.Sharpness = 0;
            _ann.TryGetValue(idx, out var annot);
            slot.Surface.ShowPage(low, slot.Pw, slot.Ph,
                annot != null ? new List<StrokeData>(annot.Strokes) : null,
                annot != null ? new List<HighlightData>(annot.Highlights) : null);
            ApplyPalette();
            slot.Retries = 0;
            ArmSharpUpgrade();
        }
        catch
        {
            if (slot.Retries < 2 && _pdf != null)
            {
                slot.Retries++;
                _ = RetryLoadAsync(idx, slot);
            }
        }
        finally { _loading.Remove(idx); }
    }

    private void ArmSharpUpgrade()
    {
        _sharpTimer.Stop();
        _sharpTimer.Start();
    }

    /// <summary>当前预加载窗口里还有只有低清预览的页时，安排一次高清升级。</summary>
    private void ArmSharpUpgradeIfNeeded()
    {
        int tier = CurrentTier();
        for (int i = Math.Max(0, _winFirst); i <= _winLast && i < _slots.Count; i++)
        {
            var s = _slots[i];
            if (s.Bmp != null && s.Sharpness < tier) { ArmSharpUpgrade(); return; }
        }
    }

    private async Task RetryLoadAsync(int idx, PageSlot slot)
    {
        await Task.Delay(350);
        if (_pdf == null || idx < 0 || idx >= _slots.Count || _slots[idx] != slot) return;
        if (slot.Bmp != null) return;
        await EnsureSlotLoadedAsync(idx);
    }

    // ================= 文字层（荧光笔划词高亮） =================

    /// <summary>后台准备一页的文字词框：先读 PDF 文本层（PdfPig），没有文本层（扫描件）再用系统 OCR 兜底。</summary>
    private async Task EnsureTextLayerAsync(int idx)
    {
        if (_pdf == null || _docPath == null || idx < 0 || idx >= _pageCount) return;
        if (_textCache.ContainsKey(idx) || !_textLoading.Add(idx)) return;
        int token = _docToken;
        try
        {
            if (!_pageSizes.TryGetValue(idx, out var sz)) sz = (595, 842);
            List<TextWordBox> words;
            try { words = await Task.Run(() => TextLayer.ExtractFromPdf(_docPath, idx, sz.W, sz.H)); }
            catch { words = new List<TextWordBox>(); }
            if (token != _docToken || _pdf == null) return;
            if (words.Count == 0)
            {
                // 扫描件：用系统自带 OCR（不占应用体积）识别当前页渲染图
                try { words = await OcrPageAsync(idx, sz.W, sz.H); }
                catch { words = new List<TextWordBox>(); }
            }
            if (token != _docToken) return;
            _textCache[idx] = words;
        }
        finally { _textLoading.Remove(idx); }
    }

    /// <summary>对当前页渲染图做 Windows 系统 OCR，词框换算到页面内容坐标。</summary>
    private async Task<List<TextWordBox>> OcrPageAsync(int idx, double pageW, double pageH)
    {
        var list = new List<TextWordBox>();
        if (_pdf == null || idx < 0 || idx >= _pageCount) return list;
        try
        {
            if (Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Count == 0) return list;
            using var page = _pdf.GetPage((uint)idx);
            using var ms = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = 1400 });
            ms.Seek(0);
            var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ms);
            using var sb = await dec.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
            var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
                ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("zh-Hans-CN"))
                ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if (engine == null) return list;
            var res = await engine.RecognizeAsync(sb);
            double sx = pageW / Math.Max(1, dec.PixelWidth), sy = pageH / Math.Max(1, dec.PixelHeight);
            foreach (var line in res.Lines)
            {
                foreach (var w in line.Words)
                {
                    var r = w.BoundingRect;
                    if (r.Width < 1 || r.Height < 1) continue;
                    list.Add(new TextWordBox { X = r.X * sx, Y = r.Y * sy, W = r.Width * sx, H = r.Height * sy, Text = w.Text });
                }
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// 当前需要的清晰度档位：按“页面在当前缩放下实际占多少物理像素”算（考虑屏幕缩放 DPI 与窗口宽度），
    /// 保证缩放/放大/全屏后仍是 1:1 物理像素的清晰图，而不是固定倍数。
    /// </summary>
    private int CurrentTier()
    {
        double zoom = Math.Clamp((double)_scroll.ZoomFactor, 0.4, 5.0);
        double dpi = 1.0;
        try { if (XamlRoot != null) dpi = Math.Max(1.0, XamlRoot.RasterizationScale); } catch { }
        double need = Math.Max(200, _pagesPanel.ColumnWidth) * zoom * dpi;
        if (need <= 1500) return 1; // 1.7x ≈ 1348 像素宽
        if (need <= 2150) return 2; // 2.5x ≈ 1983
        return 3;                   // 3.4x ≈ 2696
    }

    /// <summary>缓存里已有不低于当前档位的图就返回（优先最高档），避免翻回/缩放回看过的页又闪模糊预览。</summary>
    private bool TryGetCachedSharp(int idx, out BitmapImage bmp, out int tier)
    {
        int need = Math.Max(1, CurrentTier());
        for (int t = 3; t >= need; t--)
        {
            if (_pageCache.TryGetValue((idx, t), out var c) && c != null)
            {
                bmp = c;
                tier = t;
                return true;
            }
        }
        bmp = null!;
        tier = 0;
        return false;
    }

    /// <summary>把当前窗口内仍是低清预览的页逐页升级为清晰版（串行，避免高并发渲染互相拖慢）。</summary>
    private async Task UpgradeSharpnessAsync()
    {
        if (_pdf == null || _sharpBusy) return;
        _sharpBusy = true;
        try
        {
            int tier = CurrentTier();
            int wf = Math.Max(0, _winFirst), wl = Math.Min(_slots.Count - 1, _winLast);
            if (wf > wl) return;
            int fv = Math.Max(wf, _firstVisible), lv = Math.Min(wl, _lastVisible);
            // 先升级当前屏幕上看得到的页，再补窗口前后缓冲页
            var order = new List<PageSlot>();
            for (int i = fv; i <= lv; i++) order.Add(_slots[i]);
            for (int i = wf; i <= wl; i++) { if (i < fv || i > lv) order.Add(_slots[i]); }
            foreach (var slot in order)
            {
                int idx = slot.Index;
                if (slot.Bmp == null || slot.Sharpness >= tier) continue;
                if (idx < 0 || idx >= _slots.Count || _slots[idx] != slot) continue;
                try
                {
                    var bmp = await RenderPageAsync(idx, tier);
                    if (bmp == null || _pdf == null || idx < 0 || idx >= _slots.Count || _slots[idx] != slot || slot.Bmp == null) continue;
                    slot.Bmp = bmp;
                    slot.Sharpness = tier;
                    slot.Surface.UpdatePageBitmap(bmp);
                    foreach (var key in _pageCache.Keys.ToList())
                        if (key.Page == idx && key.Tier != tier) _pageCache.Remove(key);
                }
                catch { }
            }
        }
        finally
        {
            _sharpBusy = false;
            // 渲染期间窗口可能变了：如果还有没升级完的，再安排一轮
            ArmSharpUpgradeIfNeeded();
        }
    }

    private async Task<BitmapImage?> RenderPageAsync(int pageIndex, int tier)
    {
        if (_pageCache.TryGetValue((pageIndex, tier), out var cached)) return cached;
        if (_pdf == null) return null;
        using var page = _pdf.GetPage((uint)pageIndex);
        double pw = page.Size.Width;
        using var ms = new InMemoryRandomAccessStream();
        double mult = tier <= 0 ? 0.7 : tier == 1 ? 1.7 : tier == 2 ? 2.5 : 3.4; // tier 0 = 低清预览（0.7x，不至太糊）
        uint minW = tier <= 0 ? 280u : 900u;
        uint maxW = tier <= 0 ? 760u : 3200u;
        var opts = new PdfPageRenderOptions { DestinationWidth = (uint)Math.Clamp(pw * mult, (double)minW, (double)maxW) };
        await page.RenderToStreamAsync(ms, opts);
        ms.Seek(0);
        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(ms);
        _pageCache[(pageIndex, tier)] = bmp;
        return bmp;
    }

    private void OnSurfaceChanged(PageSlot slot)
    {
        if (_docPath == null || _pdf == null) return;
        _ann[slot.Index] = new PageAnnotations
        {
            Strokes = new List<StrokeData>(slot.Surface.GetStrokes()),
            Highlights = new List<HighlightData>(slot.Surface.GetHighlights()),
        };
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        FlushProgress();
        if (!_dirty || _annPath == null) return;
        _dirty = false;
        LibraryStore.SaveAnnotations(_annPath, _ann);
    }

    /// <summary>把待保存的阅读进度立刻落盘（关闭、返回、切换文档前调用）。</summary>
    private void FlushProgress()
    {
        bool pending = _progressTimer.IsEnabled;
        _progressTimer.Stop();
        if (_docPath == null || _restoringProgress) return;
        int p = pending && _progressCandidate >= 0 ? _progressCandidate : _progressPage;
        if (p < 0 || p == _progressPage) return;
        _progressPage = p;
        LibraryStore.SaveProgress(_docPath, p);
    }

    // ================= 批注写入源 PDF（矢量追写，原内容与文字层保留） =================

    private bool HasAnnotations() => _ann.Values.Any(p => p.Strokes.Count > 0 || p.Highlights.Count > 0);

    private List<PdfInkBaker.PageInk> CollectInkPages()
    {
        var pages = new List<PdfInkBaker.PageInk>();
        foreach (var kv in _ann)
        {
            if (kv.Value.Strokes.Count == 0 && kv.Value.Highlights.Count == 0) continue;
            if (!_pageSizes.TryGetValue(kv.Key, out var sz)) continue;
            pages.Add(new PdfInkBaker.PageInk
            {
                Page = kv.Key,
                PageW = sz.W,
                PageH = sz.H,
                Strokes = new List<StrokeData>(kv.Value.Strokes),
                Highlights = new List<HighlightData>(kv.Value.Highlights),
            });
        }
        return pages;
    }

    /// <summary>写回源文件前释放 Windows.Data.Pdf 对源 PDF 的占用。</summary>
    private void ReleasePdfForBake()
    {
        _pdf = null;
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    /// <summary>
    /// 返回主页：先把批注落旁挂，再矢量写回源 PDF；成功则清掉旁挂并重载页面（字迹已烤进页面），
    /// 失败则源文件不动、旁挂保留，并提示原因。
    /// </summary>
    private async Task LeaveDocumentAsync()
    {
        SaveNow();
        if (_docPath == null || _annPath == null || !HasAnnotations()) return;
        var pages = CollectInkPages();
        if (pages.Count == 0) return;
        string path = _docPath, annPath = _annPath;
        _ann = new();
        _dirty = false;
        ReleasePdfForBake();
        var (ok, err) = await Task.Run(() => PdfInkBaker.Bake(path, pages));
        if (ok) { try { if (File.Exists(annPath)) File.Delete(annPath); } catch { } }
        await ReloadPdfAfterBakeAsync();
        if (!ok)
            await ShowMessageAsync("未能写入源文件", "批注仍保存在本机旁挂文件里，源 PDF 没有被改动。\n原因：" + (err ?? "未知错误"));
    }

    /// <summary>切换到别的文档前：把当前文档批注写回其源 PDF（随后会载入新文档，不重载旧页面）。</summary>
    private async Task BakeCurrentBeforeSwitchAsync()
    {
        if (_docPath == null) return;
        SaveNow();
        if (_annPath == null || !HasAnnotations()) { _ann = new(); _dirty = false; return; }
        var pages = CollectInkPages();
        string path = _docPath, annPath = _annPath;
        _ann = new();
        _dirty = false;
        if (pages.Count == 0) return;
        ReleasePdfForBake();
        var (ok, _) = await Task.Run(() => PdfInkBaker.Bake(path, pages));
        if (ok) { try { if (File.Exists(annPath)) File.Delete(annPath); } catch { } }
    }

    /// <summary>关闭应用时：同步把当前文档批注写回源 PDF（退出前完成）。</summary>
    public void SaveAndBakeOnExit()
    {
        try { SaveNow(); } catch { }
        if (_docPath == null || _annPath == null || !HasAnnotations()) return;
        var pages = CollectInkPages();
        if (pages.Count == 0) return;
        string path = _docPath, annPath = _annPath;
        _ann = new();
        _dirty = false;
        ReleasePdfForBake();
        try
        {
            var (ok, _) = PdfInkBaker.Bake(path, pages);
            if (ok) { try { if (File.Exists(annPath)) File.Delete(annPath); } catch { } }
        }
        catch { }
    }

    /// <summary>写回源 PDF 后重新载入该文件（页面图已含烘入的字迹）；旁挂还在（写回失败）时把批注读回来继续显示。</summary>
    private async Task ReloadPdfAfterBakeAsync()
    {
        if (_docPath == null) return;
        try
        {
            var sf = await StorageFile.GetFileFromPathAsync(_docPath);
            _pdf = await PdfDocument.LoadFromFileAsync(sf);
        }
        catch { _pdf = null; }
        _docToken++;
        _textCache.Clear();
        _textLoading.Clear();
        _pageCache.Clear();
        _thumbCache.Clear();
        _thumbLoading.Clear();
        _thumbMetas.Clear();
        _thumbList.Children.Clear();
        _outlineList.Children.Clear();
        _thumbToken++;
        _loading.Clear();
        ToggleToc(false);
        _ann = _annPath != null ? LibraryStore.LoadAnnotations(_annPath) : new();
        _dirty = false;
        if (_pdf == null) return; // 重载失败：批注旁挂还在，下次打开文档仍可恢复
        for (int i = 0; i < Math.Min(_pageCount, _slots.Count); i++)
        {
            try { using var pg = _pdf.GetPage((uint)i); _pageSizes[i] = (pg.Size.Width, pg.Size.Height); } catch { }
        }
        foreach (var s in _slots)
        {
            s.Bmp = null;
            s.Sharpness = -1;
            s.Retries = 0;
            s.Surface.SetAnnotations(null, null);
        }
        LayoutPages();
        UpdateVisiblePages();
    }

    // ================= 对话框 =================

    private async Task<string?> PromptAsync(string title, string initial, string placeholder = "")
    {
        var box = new TextBox { Text = initial, PlaceholderText = placeholder, MaxLength = 60 };
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = box,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        dlg.Opened += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;
        var t = box.Text.Trim();
        return t.Length == 0 ? null : t;
    }

    private async Task ShowMessageAsync(string title, string msg)
    {
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, LineHeight = 21 },
            CloseButtonText = "知道了",
        };
        await dlg.ShowAsync();
    }

    private async Task<bool> ConfirmAsync(string title, string msg, string okText)
    {
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, LineHeight = 21 },
            PrimaryButtonText = okText,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }

    // ================= 自检（--selftest 用） =================

    public string SelfCheckInfo { get; private set; } = "";

    public void TriggerSelfCheck() => _ = RunSelfCheckAsync();

    private async Task RunSelfCheckAsync()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var tmp = Path.Combine(Path.GetTempPath(), "studypad-selftest.pdf");
            File.WriteAllBytes(tmp, BuildMinimalPdf(12));
            var sf = await StorageFile.GetFileFromPathAsync(tmp);
            var doc = await PdfDocument.LoadFromFileAsync(sf);
            sb.Append($"pdfPages={doc.PageCount}; ");
            using (var page = doc.GetPage(0))
            {
                sb.Append($"pageSize={page.Size.Width:0}x{page.Size.Height:0}; ");
                using var ms = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ms);
                sb.Append($"renderBytes={ms.Size}; ");
            }

            var annPath = Path.Combine(Path.GetTempPath(), "studypad-selftest-ann.json");
            var ann = new Dictionary<int, PageAnnotations>
            {
                [0] = new PageAnnotations
                {
                    Strokes = new()
                    {
                        new StrokeData
                        {
                            Tool = "Pen",
                            Points =
                            {
                                new InkPoint { X = 10, Y = 20, P = 0.6f },
                                new InkPoint { X = 30, Y = 40, P = 0.8f },
                            },
                        },
                    },
                    Highlights = new() { new HighlightData { X = 12, Y = 30, W = 80, H = 14, Color = 0xFFFACC15 } },
                },
            };
            LibraryStore.SaveAnnotations(annPath, ann);
            var back = LibraryStore.LoadAnnotations(annPath);
            sb.Append($"annRoundtrip={(back.TryGetValue(0, out var st) && st.Strokes.Count == 1 && st.Strokes[0].Points.Count == 2 && st.Highlights.Count == 1 ? "ok" : "bad")}; ");

            // 批注矢量写回源 PDF：页数、文字层保留，文件增大
            try
            {
                var bakePath = Path.Combine(Path.GetTempPath(), "studypad-selftest-bake.pdf");
                File.WriteAllBytes(bakePath, BuildMinimalPdf(2));
                long before = new FileInfo(bakePath).Length;
                var bakePages = new List<PdfInkBaker.PageInk>
                {
                    new()
                    {
                        Page = 0, PageW = 793, PageH = 1123,
                        Strokes = new()
                        {
                            new StrokeData
                            {
                                Tool = "Pen", Color = 0xFFEF4444, Width = 3,
                                Points =
                                {
                                    new InkPoint { X = 100, Y = 100, P = 0.5f },
                                    new InkPoint { X = 300, Y = 220, P = 0.8f },
                                    new InkPoint { X = 360, Y = 160, P = 0.4f },
                                },
                            },
                        },
                        Highlights = new() { new HighlightData { X = 90, Y = 260, W = 220, H = 18, Color = 0xFFFACC15 } },
                    },
                };
                var (bakeOk, bakeErr) = PdfInkBaker.Bake(bakePath, bakePages);
                long after = new FileInfo(bakePath).Length;
                int bakePages2 = 0, bakeWords = 0;
                if (bakeOk)
                {
                    var sfB = await StorageFile.GetFileFromPathAsync(bakePath);
                    var d2 = await PdfDocument.LoadFromFileAsync(sfB);
                    bakePages2 = (int)d2.PageCount;
                    bakeWords = TextLayer.ExtractFromPdf(bakePath, 0, 793, 1123).Count;
                }
                sb.Append($"bake=(ok:{bakeOk},pages:{bakePages2},words:{bakeWords},size:{before}->{after}{(bakeErr != null ? ",err:" + bakeErr : "")}); ");
            }
            catch (Exception ex) { sb.Append($"bake=FAIL({ex.GetType().Name}:{ex.Message}); "); }

            // 打开临时 PDF：验证页面加载、单/双页切换（重排容器）、缩放
            var fake = new List<TextWordBox>
            {
                new() { X = 100, Y = 100, W = 40, H = 14, Text = "Hello" },
                new() { X = 146, Y = 101, W = 34, H = 14, Text = "World" },
            };
            var hlRects = TextLayer.BuildHighlightRects(fake, new Windows.Foundation.Point(103, 107), new Windows.Foundation.Point(175, 108), 0xFFFACC15);
            sb.Append($"hlRects={hlRects.Count}({(hlRects.Count > 0 ? $"{hlRects[0].X:0}-{hlRects[0].X + hlRects[0].W:0}" : "")}); ");
            // 连续文字选择：斜着拖到第二行右侧时，按阅读顺序第二行左侧的词也应选中（框选选不到它）
            var flowWords = TextLayer.OrderWords(new List<TextWordBox>
            {
                new() { X = 100, Y = 100, W = 40, H = 14 },
                new() { X = 200, Y = 140, W = 60, H = 14 },
                new() { X = 40, Y = 140, W = 50, H = 14 },
            });
            int flowStart = TextLayer.HitWordIndex(flowWords, new Windows.Foundation.Point(110, 107));
            var flowRects = TextLayer.BuildHighlightRects(flowWords, new Windows.Foundation.Point(110, 107), new Windows.Foundation.Point(210, 148), 0xFFFACC15, flowStart);
            sb.Append($"hlFlow={flowRects.Count}@{(flowRects.Count > 0 ? flowRects.Min(r => r.X) : 0):0}; ");
            var tmpItem = new LibraryItem { Id = "selftest-tmp", Name = "selftest", Path = tmp };
            LibraryStore.ClearProgress(tmp);
            bool libOpenOnEnter = _libOpen;
            await OpenItemAsync(tmpItem);
            await Task.Delay(900);
            sb.Append($"openedSlots={_slots.Count}; lib=(enter:{libOpenOnEnter},afterOpen:{_libOpen}); ");
            sb.Append($"tb0={(_textCache.TryGetValue(0, out var t0) ? t0.Count : -1)}; ");
            try
            {
                var sz0 = _pageSizes.TryGetValue(0, out var s0) ? s0 : (W: 793.0, H: 1123.0);
                var ocr = await OcrPageAsync(0, sz0.W, sz0.H);
                sb.Append($"ocr={ocr.Count}; ");
            }
            catch (Exception ex) { sb.Append($"ocr=FAIL({ex.GetType().Name}); "); }

            // 远距离跳页（第 9 页）：应滚动过去并把该页位图加载出来
            try
            {
                JumpToPage(8);
                await Task.Delay(1500);
                bool loaded = _slots.Count > 8 && _slots[8].Bmp != null;
                sb.Append($"jumpP9=(page={_pageBox.Text},off={_scroll.VerticalOffset:0},top={_activeVisiblePage},loaded={loaded}); ");
            }
            catch (Exception ex) { sb.Append($"jump=FAIL({ex.GetType().Name}:{ex.Message}); "); }

            try
            {
                int keepBefore = _activeVisiblePage;
                SetDoubleMode(true);
                await Task.Delay(600);
                int afterDouble = _activeVisiblePage;
                SetDoubleMode(false);
                await Task.Delay(600);
                int afterSingle = _activeVisiblePage;
                sb.Append($"toggle=ok(keep={keepBefore}->{afterDouble}->{afterSingle}); ");
            }
            catch (Exception ex) { sb.Append($"toggle=FAIL({ex.GetType().Name}:{ex.Message}); "); }

            try
            {
                _scroll.ChangeView(null, null, 2f, true);
                await Task.Delay(400);
                sb.Append($"zoom={_scroll.ZoomFactor:0.00} [ext={_scroll.ExtentHeight:0},vp={_scroll.ViewportHeight:0},off={_scroll.VerticalOffset:0}]; ");
                _scroll.ChangeView(null, null, 0.5f, true);
                await Task.Delay(300);
                sb.Append($"zoomOut={_scroll.ZoomFactor:0.00}; ");
                _scroll.ChangeView(0, 0, 1f, true);
                await Task.Delay(200);
            }
            catch (Exception ex) { sb.Append($"zoom=FAIL({ex.Message}); "); }
            try
            {
                ToggleToc(true);
                await Task.Delay(350);
                JumpToPage(1);
                await Task.Delay(250);
                sb.Append($"toc=ok(outline={_toc.Count},thumbs={_thumbMetas.Count},page={_pageBox.Text}); ");
                ToggleToc(false);
            }
            catch (Exception ex) { sb.Append($"toc=FAIL({ex.Message}); "); }
            // 关闭后重新打开：验证记住上次页面（toc 步骤跳到了第 2 页）
            try
            {
                CloseDocument();
                await Task.Delay(250);
                await OpenItemAsync(tmpItem);
                await Task.Delay(1200);
                sb.Append($"reopen=(page={_pageBox.Text},active={_activeVisiblePage},libClosed={!_libOpen}); ");
            }
            catch (Exception ex) { sb.Append($"reopen=FAIL({ex.Message}); "); }
            CloseDocument();
            LibraryStore.ClearProgress(tmp);
            sb.Append($"slots={_slots.Count}; ok");
        }
        catch (Exception ex)
        {
            sb.Append("FAIL " + ex.Message);
        }
        SelfCheckInfo = sb.ToString();
    }

    private static byte[] BuildMinimalPdf(int pages = 12)
    {
        // 对象编号：1 Catalog，2 Pages，3 Font，之后每页两个对象：页面(4+2i)、内容(5+2i)
        var pageRefs = new List<string>();
        for (int i = 0; i < pages; i++) pageRefs.Add($"{4 + i * 2} 0 R");
        var objs = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(" ", pageRefs)}] /Count {pages} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (int i = 0; i < pages; i++)
        {
            string content = $"BT /F1 24 Tf 72 760 Td (Page {i + 1}) Tj ET";
            objs.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents {5 + i * 2} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            objs.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        var sb = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objs.Count; i++)
        {
            offsets.Add(System.Text.Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n");
        }
        int xrefPos = System.Text.Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) sb.Append($"{off:0000000000} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
    }
}
