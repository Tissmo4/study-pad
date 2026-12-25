using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace StudyPad;

/// <summary>独立设置界面：顶部四个标签 —— 其他设置（黑白切换 + 触感大小）/ 笔设置（笔列表与触觉细项）/ 白板设置（底纹）/ 文档设置。</summary>
public sealed class SettingsView : Grid
{
    public static readonly string[] TabNames = { "其他设置", "笔设置", "白板设置", "文档设置" };

    private readonly HapticEngine _haptic;
    private readonly Action<int> _onTabChanged;
    private readonly Action _onThemeChanged;
    private readonly List<(Border Box, TextBlock Label, int Index)> _tabs = new();
    private readonly StackPanel[] _pages = new StackPanel[4];
    private int _tab;

    // 笔设置：我的笔
    private StackPanel _pensList = null!;
    // 笔设置：默认粗细
    private Slider _widthSlider = null!;
    private TextBlock _widthValue = null!;
    // 笔设置：触觉总控
    private Border _hapticOnBox = null!, _hapticOffBox = null!;
    private Slider _scaleSlider = null!;
    private TextBlock _scaleValue = null!;

    // 外观设置：白底 / 黑底
    private Border _lightBox = null!, _darkBox = null!;

    // 笔设置：荧光笔划词方式
    private Border _hlFlowBox = null!, _hlBoxBox = null!;

    // 白板设置：底纹
    private Border _patNoneBox = null!, _patLinesBox = null!, _patGridBox = null!, _patDotsBox = null!;
    private Slider _patSizeSlider = null!;
    private TextBlock _patSizeValue = null!;

    // 其他设置：无极调节反馈 / 悬浮栏大小
    private Slider _adjSlider = null!;
    private TextBlock _adjValue = null!;
    private Slider _palSlider = null!;
    private TextBlock _palValue = null!;

    // 文档设置
    private Border _docSingleBox = null!, _docDoubleBox = null!;

    private static readonly string[] InkWaveNames =
    {
        "InkContinuous", "PencilContinuous", "MarkerContinuous", "BrushContinuous",
        "EraserContinuous", "ChiselMarkerContinuous", "GalaxyContinuous",
    };
    private static readonly string[] InkToolKeys = { "钢笔", "铅笔", "马克笔", "橡皮" };
    private static readonly string[] EventKeys = { "Click", "Hover", "Press", "Release", "Success", "Error" };
    private static readonly string[] EventWaveNames = { "Click", "Press", "Release", "Hover", "Success", "Error", "BuzzContinuous", "RumbleContinuous" };

    private static readonly (string Key, string Glyph, string Tip)[] PenToolDefs =
    {
        ("Pen", "钢", "钢笔"),
        ("Pencil", "铅", "铅笔"),
        ("Marker", "马", "马克笔"),
        ("Highlighter", "荧", "荧光笔"),
        ("Eraser", "橡", "橡皮"),
    };

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["InkContinuous"] = "钢笔 InkContinuous",
        ["PencilContinuous"] = "铅笔 PencilContinuous",
        ["MarkerContinuous"] = "马克笔 MarkerContinuous",
        ["BrushContinuous"] = "毛笔 BrushContinuous",
        ["EraserContinuous"] = "橡皮 EraserContinuous",
        ["ChiselMarkerContinuous"] = "斜头马克 ChiselMarkerContinuous",
        ["GalaxyContinuous"] = "银河 GalaxyContinuous",
        ["Click"] = "点击 Click",
        ["Press"] = "按下 Press",
        ["Release"] = "松开 Release",
        ["Hover"] = "悬停 Hover",
        ["Success"] = "成功 Success",
        ["Error"] = "错误 Error",
        ["BuzzContinuous"] = "蜂鸣 Buzz",
        ["RumbleContinuous"] = "隆隆 Rumble",
    };

    private static string LabelOf(string name) => Labels.TryGetValue(name, out var l) ? l : name;

    private static string ToolLabel(string tool) => tool switch
    {
        "Pen" => "钢笔",
        "Pencil" => "铅笔",
        "Marker" => "马克笔",
        "Highlighter" => "荧光笔",
        "Eraser" => "橡皮",
        _ => "钢笔",
    };

    public SettingsView(HapticEngine haptic, int initialTab, Action<int> onTabChanged, Action onThemeChanged, Action onClose)
    {
        _haptic = haptic;
        _onTabChanged = onTabChanged;
        _onThemeChanged = onThemeChanged;
        _tab = Math.Clamp(initialTab, 0, TabNames.Length - 1);

        Background = Ui.Brush(Theme.Bg);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headGrid = new Grid { ColumnSpacing = 12 };
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var back = Ui.FlatButton("← 返回", 14);
        back.Click += (_, _) => onClose();
        SetButtonTextColor(back, Theme.TextSoft);
        headGrid.Children.Add(back);
        // 把焦点放到返回按钮上，保证 Escape 键事件能沿目录树冒泡到主窗口
        Loaded += (_, _) => { try { back.Focus(FocusState.Programmatic); } catch { } };

        var title = new TextBlock { Text = "设置", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Ui.Brush(Theme.Text), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        headGrid.Children.Add(title);

        // 标签条
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        for (int i = 0; i < TabNames.Length; i++)
        {
            int idx = i;
            var label = new TextBlock { Text = TabNames[i], FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var box = new Border
            {
                Width = 108,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Child = label,
            };
            box.PointerEntered += (_, _) => { if (idx != _tab) { box.BorderBrush = Ui.Brush(Theme.BorderSoft); box.Background = Ui.Brush(Theme.Hover); } };
            box.PointerExited += (_, _) => PaintTab(box, label, idx);
            box.Tapped += (_, _) =>
            {
                _haptic.FireEvent("Click");
                SelectTab(idx, true);
            };
            _tabs.Add((box, label, i));
            tabRow.Children.Add(box);
        }

        var headStack = new StackPanel();
        headStack.Children.Add(headGrid);
        headStack.Children.Add(tabRow);
        Children.Add(new Border
        {
            Background = Ui.Brush(Theme.Chrome),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 10, 18, 10),
            Child = headStack,
        });

        // ================= 四页内容 =================
        var host = new Grid();
        Grid.SetRow(host, 1);

        // 标签 0：其他设置（白底 / 黑底 + 无极调节反馈）
        _pages[0] = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(26, 20, 26, 40) };
        _pages[0].Children.Add(BuildCanvasCard());
        _pages[0].Children.Add(BuildAdjustFeedbackCard());
        _pages[0].Children.Add(BuildPaletteScaleCard());

        // 标签 1：笔设置（我的笔 / 粗细默认 / 触觉反馈总控 / 触觉细项）
        _pages[1] = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(26, 20, 26, 40) };
        _pages[1].Children.Add(BuildPensCard());
        _pages[1].Children.Add(BuildWidthDefaultCard());
        _pages[1].Children.Add(BuildHighlightSelectCard());
        _pages[1].Children.Add(BuildHapticMasterCard());
        _pages[1].Children.Add(BuildInkHapticCard());
        _pages[1].Children.Add(BuildEventHapticCard());

        // 标签 2：白板设置（底纹）
        _pages[2] = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(26, 20, 26, 40) };
        _pages[2].Children.Add(BuildPatternCard());

        // 标签 3：文档设置
        _pages[3] = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(26, 20, 26, 40) };
        _pages[3].Children.Add(BuildDocDefaultCard());

        foreach (var p in _pages)
        {
            p.Visibility = Visibility.Collapsed;
            host.Children.Add(p);
        }

        var scroll = new ScrollViewer
        {
            Content = host,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scroll, 1);
        Children.Add(scroll);

        SelectTab(_tab, false);
        RefreshDarkUi();
        RefreshPatternUi();
        RefreshHapticSwitchUi();
        RefreshDocUi();
        RefreshPensListUi();
    }

    private void SelectTab(int index, bool notify)
    {
        _tab = index;
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            var (box, label, _) = _tabs[i];
            PaintTab(box, label, i);
        }
        if (notify) _onTabChanged(index);
    }

    private void PaintTab(Border box, TextBlock label, int index)
    {
        bool sel = index == _tab;
        box.Background = sel ? Ui.Brush(Theme.PillBg) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        box.BorderBrush = sel ? Ui.Brush(Theme.PillBg) : Ui.Brush(Theme.Border);
        label.Foreground = Ui.Brush(sel ? Theme.PillText : Theme.TextSoft);
    }

    // ================= 通用卡片/小部件 =================

    private static Border Card(string title, UIElement content)
    {
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Ui.Brush(Theme.Text) });
        sp.Children.Add(content);
        return new Border
        {
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 18),
            Child = sp,
        };
    }

    private static TextBlock Head(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Ui.Brush(Theme.TextMuted),
        VerticalAlignment = VerticalAlignment.Bottom,
    };

    private static void SetButtonTextColor(Button b, string hex)
    {
        if (b.Content is TextBlock tb) tb.Foreground = Ui.Brush(hex);
    }

    private static ComboBox WaveCombo(string[] names, string current, Action<string> onPick)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
        foreach (var n in names) combo.Items.Add(LabelOf(n));
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(names, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= names.Length) return;
            onPick(names[combo.SelectedIndex]);
        };
        return combo;
    }

    /// <summary>触觉细项用滑块（0–1）：统一挂刻度触觉。</summary>
    private Slider UnitSlider(double value, Action<double> onChanged)
    {
        var s = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 0.05,
            Value = Math.Clamp(value, 0, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 0),
        };
        s.ValueChanged += (_, e) => onChanged(e.NewValue);
        Ui.AttachSliderHaptics(_haptic, s, 20);
        return s;
    }

    private static Border MakeToggle(string text, double width = 96) => new()
    {
        Width = width,
        Height = 36,
        CornerRadius = new CornerRadius(9),
        BorderThickness = new Thickness(1),
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        Child = new TextBlock { Text = text, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    private static void ApplyToggle(Border box, bool active)
    {
        box.Background = active ? Ui.Brush(Theme.PillBg) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        box.BorderBrush = active ? Ui.Brush(Theme.PillBg) : Ui.Brush(Theme.BorderSoft);
        if (box.Child is TextBlock tb) tb.Foreground = Ui.Brush(active ? Theme.PillText : Theme.TextSoft);
    }

    private static void SetRowTextColors(Border box, string hex)
    {
        if (box.Child is StackPanel sp)
        {
            foreach (var c in sp.Children)
                if (c is TextBlock tb) tb.Foreground = Ui.Brush(hex);
        }
        else if (box.Child is TextBlock single)
        {
            single.Foreground = Ui.Brush(hex);
        }
    }

    // ================= 标签 0：笔设置 =================

    private Border BuildPensCard()
    {
        var wrap = new StackPanel { Spacing = 10 };
        _pensList = new StackPanel { Spacing = 4 };
        wrap.Children.Add(_pensList);

        var addBtn = Ui.FlatButton("＋ 添加笔", 13);
        SetButtonTextColor(addBtn, Theme.Accent);
        addBtn.HorizontalAlignment = HorizontalAlignment.Left;
        addBtn.Click += async (_, _) => await EditPenAsync(null);
        wrap.Children.Add(addBtn);

        return Card("我的笔", wrap);
    }

    private void RefreshPensListUi()
    {
        if (_pensList == null) return;
        _pensList.Children.Clear();

        foreach (var pen in AppSettings.Pens)
        {
            var p = pen;
            bool sel = AppSettings.ActivePenId == p.Id;
            var row = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 6, 4, 6),
                Background = sel ? Ui.Brush(Theme.SelBg) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };

            var g = new Grid { ColumnSpacing = 6 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = Ui.Brush(p.Color),
                Stroke = Ui.Brush(Theme.BorderSoft),
                StrokeThickness = 1,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            g.Children.Add(dot);

            var name = new TextBlock
            {
                Text = p.Name,
                FontSize = 13,
                FontWeight = sel ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = Ui.Brush(sel ? Theme.Accent : Theme.Text),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(name, 1);
            g.Children.Add(name);

            var tool = new TextBlock { Text = ToolLabel(p.Tool), FontSize = 12, Foreground = Ui.Brush(Theme.TextMuted), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(tool, 2);
            g.Children.Add(tool);

            var edit = Ui.FlatButton("✎", 12);
            ToolTipService.SetToolTip(edit, "编辑这支笔（名字 / 工具 / 颜色）");
            edit.Click += async (_, _) => await EditPenAsync(p);
            Grid.SetColumn(edit, 3);
            g.Children.Add(edit);

            var del = Ui.FlatButton("✕", 12);
            ToolTipService.SetToolTip(del, "删除这支笔");
            del.Click += async (_, _) => await DeletePenAsync(p);
            Grid.SetColumn(del, 4);
            g.Children.Add(del);

            row.Child = g;
            row.Tapped += (_, _) =>
            {
                _haptic.FireEvent("Click");
                AppSettings.ActivePenId = p.Id;
                AppSettings.Tool = p.Tool;
                AppSettings.Save();
                RefreshPensListUi();
            };
            _pensList.Children.Add(row);
        }
    }

    private async Task DeletePenAsync(PenProfile pen)
    {
        if (AppSettings.Pens.Count <= 1) return;
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除这支笔？",
            Content = new TextBlock { Text = $"“{pen.Name}”会从笔列表中移除，已写下的笔迹不受影响。", TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        AppSettings.Pens.Remove(pen);
        if (AppSettings.ActivePenId == pen.Id)
        {
            var first = AppSettings.Pens[0];
            AppSettings.ActivePenId = first.Id;
            AppSettings.Tool = first.Tool;
        }
        AppSettings.Save();
        RefreshPensListUi();
    }

    /// <summary>添加/编辑笔的二级界面：名字、工具（钢/铅/马/荧/橡）、颜色（调色盘）。</summary>
    private async Task EditPenAsync(PenProfile? existing)
    {
        bool isNew = existing == null;
        string tool = existing?.Tool ?? "Pen";
        uint color = existing?.Color ?? (AppSettings.DarkCanvas ? 0xFFF2F2F4 : 0xFF23272F);

        var panel = new StackPanel { Spacing = 10, Width = 364 };

        panel.Children.Add(new TextBlock { Text = "名字", FontSize = 12, Foreground = Ui.Brush(Theme.TextMuted) });
        var nameBox = new TextBox { Text = existing?.Name ?? "", PlaceholderText = "如：红笔 / 白色铅笔", MaxLength = 24 };
        panel.Children.Add(nameBox);

        panel.Children.Add(new TextBlock { Text = "工具（笔尖类型）", FontSize = 12, Foreground = Ui.Brush(Theme.TextMuted) });
        var toolRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var toolBoxes = new List<(Border Box, string Key, TextBlock Tb)>();
        void PaintTools()
        {
            foreach (var (b, k, t) in toolBoxes)
            {
                bool s = k == tool;
                b.Background = s ? Ui.Brush(Theme.SelBg) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                b.BorderBrush = s ? Ui.Brush(Theme.SelBorder) : Ui.Brush(Theme.BorderSoft);
                t.Foreground = Ui.Brush(s ? Theme.Accent : Theme.TextSoft);
            }
        }
        foreach (var def in PenToolDefs)
        {
            var key = def.Key;
            var tb = new TextBlock { Text = def.Glyph, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border
            {
                Width = 62,
                Height = 36,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { tb, new TextBlock { Text = def.Tip, FontSize = 12, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            ToolTipService.SetToolTip(b, def.Tip);
            b.Tapped += (_, _) => { tool = key; PaintTools(); };
            toolBoxes.Add((b, key, tb));
            toolRow.Children.Add(b);
        }
        PaintTools();
        panel.Children.Add(toolRow);

        panel.Children.Add(new TextBlock { Text = "颜色", FontSize = 12, Foreground = Ui.Brush(Theme.TextMuted) });
        var preview = new Border
        {
            Width = 54,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush(color),
            BorderBrush = Ui.Brush(Theme.BorderSoft),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        panel.Children.Add(preview);

        var colorGrid = new Grid { ColumnSpacing = 2, RowSpacing = 2 };
        for (int c = 0; c < 12; c++) colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 4; r++) colorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 12; c++)
            {
                uint argb;
                if (r == 3)
                {
                    double v = 0.97 - c * 0.082;
                    argb = HsvToArgb(0, 0, Math.Clamp(v, 0.03, 1.0));
                }
                else
                {
                    double hue = c * 30;
                    if (r == 0) argb = HsvToArgb(hue, 1.0, 1.0);
                    else if (r == 1) argb = HsvToArgb(hue, 1.0, 0.68);
                    else argb = HsvToArgb(hue, 0.42, 1.0);
                }
                var col = argb;
                var sw = new Border
                {
                    Height = 20,
                    CornerRadius = new CornerRadius(5),
                    Background = Ui.Brush(col),
                    BorderBrush = Ui.Brush("#00000033"),
                    BorderThickness = new Thickness(1),
                };
                sw.Tapped += (_, _) =>
                {
                    color = col;
                    preview.Background = Ui.Brush(color);
                };
                Grid.SetRow(sw, r);
                Grid.SetColumn(sw, c);
                colorGrid.Children.Add(sw);
            }
        }
        panel.Children.Add(colorGrid);

        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = isNew ? "添加笔" : "编辑笔",
            Content = panel,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        string name = nameBox.Text.Trim();
        if (name.Length == 0) name = ToolLabel(tool);

        if (isNew)
        {
            var p = new PenProfile { Id = Guid.NewGuid().ToString("N"), Name = name, Tool = tool, Color = color };
            AppSettings.Pens.Add(p);
            AppSettings.ActivePenId = p.Id;
            AppSettings.Tool = p.Tool;
        }
        else
        {
            existing!.Name = name;
            existing.Tool = tool;
            existing.Color = color;
            if (AppSettings.ActivePenId == existing.Id) AppSettings.Tool = existing.Tool;
        }
        AppSettings.Save();
        RefreshPensListUi();
    }

    private static uint HsvToArgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r, g, b;
        if (h < 60) { r = c; g = x; b = 0; }
        else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; }
        else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return 0xFF000000u
            | ((uint)Math.Round((r + m) * 255) << 16)
            | ((uint)Math.Round((g + m) * 255) << 8)
            | (uint)Math.Round((b + m) * 255);
    }

    private Border BuildWidthDefaultCard()
    {
        var wrap = new StackPanel { Spacing = 8 };
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });

        grid.Children.Add(new TextBlock { Text = "笔迹粗细", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center });

        _widthSlider = new Slider
        {
            Minimum = 1,
            Maximum = 12,
            StepFrequency = 0.1,
            Value = Math.Clamp(AppSettings.StrokeWidth, 1, 12),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _widthValue = new TextBlock { Text = AppSettings.StrokeWidth.ToString("0.0"), FontSize = 12, Foreground = Ui.Brush(Theme.TextSoft), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _widthSlider.ValueChanged += (_, e) =>
        {
            double v = Math.Round(e.NewValue, 1);
            AppSettings.StrokeWidth = v;
            AppSettings.Save();
            _widthValue.Text = v.ToString("0.0");
        };
        Ui.AttachSliderHaptics(_haptic, _widthSlider, 24);
        Grid.SetColumn(_widthSlider, 1);
        grid.Children.Add(_widthSlider);
        Grid.SetColumn(_widthValue, 2);
        grid.Children.Add(_widthValue);

        wrap.Children.Add(grid);
        return Card("笔迹粗细（默认值，无级）", wrap);
    }

    /// <summary>荧光笔划词方式：连续文字（像复制文字整段选中） / 框选（矩形内文字）。</summary>
    private Border BuildHighlightSelectCard()
    {
        var wrap = new StackPanel { Spacing = 12 };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _hlFlowBox = MakeToggle("连续文字（复制式）", double.NaN);
        _hlBoxBox = MakeToggle("框选（矩形内）", double.NaN);
        _hlFlowBox.Tapped += (_, _) => SetHighlightMode("Flow");
        _hlBoxBox.Tapped += (_, _) => SetHighlightMode("Box");
        row.Children.Add(_hlFlowBox);
        Grid.SetColumn(_hlBoxBox, 1);
        row.Children.Add(_hlBoxBox);
        wrap.Children.Add(row);
        RefreshHighlightModeUi();
        return Card("荧光笔划词方式", wrap);
    }

    private void SetHighlightMode(string mode)
    {
        _haptic.FireEvent("Click");
        AppSettings.HighlightSelectMode = mode;
        AppSettings.Save();
        RefreshHighlightModeUi();
    }

    private void RefreshHighlightModeUi()
    {
        bool flow = AppSettings.HighlightSelectMode != "Box";
        ApplyToggle(_hlFlowBox, flow);
        ApplyToggle(_hlBoxBox, !flow);
    }

    // ================= 标签 0：其他设置 =================

    /// <summary>无极调节（拖滑块）时的持续触觉大小：0 关闭，100% 标准，150% 更重。</summary>
    private Border BuildAdjustFeedbackCard()
    {
        var wrap = new StackPanel { Spacing = 12 };
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

        grid.Children.Add(new TextBlock { Text = "反馈大小", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center });

        _adjSlider = new Slider
        {
            Minimum = 0,
            Maximum = 150,
            StepFrequency = 0.5,
            Value = Math.Clamp(AppSettings.AdjustFeedbackScale * 100, 0, 150),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _adjValue = new TextBlock
        {
            Text = $"{AppSettings.AdjustFeedbackScale * 100:0}%",
            FontSize = 12,
            Foreground = Ui.Brush(Theme.TextSoft),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _adjSlider.ValueChanged += (_, _) =>
        {
            AppSettings.AdjustFeedbackScale = _adjSlider.Value / 100.0;
            AppSettings.Save();
            _adjValue.Text = $"{_adjSlider.Value:0}%";
        };
        Ui.AttachSliderHaptics(_haptic, _adjSlider, 30);
        Grid.SetColumn(_adjSlider, 1);
        grid.Children.Add(_adjSlider);
        Grid.SetColumn(_adjValue, 2);
        grid.Children.Add(_adjValue);
        wrap.Children.Add(grid);
        return Card("无极调节反馈", wrap);
    }

    /// <summary>悬浮栏整体大小：70%–160%，返回白板/笔记时生效。</summary>
    private Border BuildPaletteScaleCard()
    {
        var wrap = new StackPanel { Spacing = 12 };
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

        grid.Children.Add(new TextBlock { Text = "整体大小", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center });

        _palSlider = new Slider
        {
            Minimum = 70,
            Maximum = 160,
            StepFrequency = 0.5,
            Value = Math.Clamp(AppSettings.PaletteScale * 100, 70, 160),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _palValue = new TextBlock
        {
            Text = $"{Math.Clamp(AppSettings.PaletteScale * 100, 70, 160):0}%",
            FontSize = 12,
            Foreground = Ui.Brush(Theme.TextSoft),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _palSlider.ValueChanged += (_, _) =>
        {
            AppSettings.PaletteScale = _palSlider.Value / 100.0;
            AppSettings.Save();
            _palValue.Text = $"{_palSlider.Value:0}%";
        };
        Ui.AttachSliderHaptics(_haptic, _palSlider, 30);
        Grid.SetColumn(_palSlider, 1);
        grid.Children.Add(_palSlider);
        Grid.SetColumn(_palValue, 2);
        grid.Children.Add(_palValue);
        wrap.Children.Add(grid);
        return Card("悬浮栏大小", wrap);
    }

    private Border BuildCanvasCard()
    {
        var wrap = new StackPanel { Spacing = 12 };
        // 选项占满整行、随窗口宽度伸缩
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _lightBox = MakeToggle("白底", double.NaN);
        _darkBox = MakeToggle("黑底", double.NaN);
        _lightBox.Tapped += (_, _) => SetDark(false);
        _darkBox.Tapped += (_, _) => SetDark(true);
        row.Children.Add(_lightBox);
        Grid.SetColumn(_darkBox, 1);
        row.Children.Add(_darkBox);
        wrap.Children.Add(row);
        return Card("白底 / 黑底", wrap);
    }

    private void SetDark(bool dark)
    {
        _haptic.FireEvent("Click");
        if (AppSettings.DarkCanvas == dark) { RefreshDarkUi(); return; }
        AppSettings.DarkCanvas = dark;
        AppSettings.Save();
        RefreshDarkUi();
        _onThemeChanged(); // 主窗口整体换肤并重建本页（保持当前标签）
    }

    private void RefreshDarkUi()
    {
        ApplyToggle(_lightBox, !AppSettings.DarkCanvas);
        ApplyToggle(_darkBox, AppSettings.DarkCanvas);
    }

    // ================= 标签 2：白板设置（底纹） =================

    private static readonly (string Key, string Label)[] PatternDefs =
    {
        ("None", "空白"),
        ("Lines", "横线"),
        ("Grid", "方格"),
        ("Dots", "点阵"),
    };

    private Border BuildPatternCard()
    {
        var wrap = new StackPanel { Spacing = 12 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        _patNoneBox = MakeToggle("空白", 88);
        _patLinesBox = MakeToggle("横线", 88);
        _patGridBox = MakeToggle("方格", 88);
        _patDotsBox = MakeToggle("点阵", 88);
        _patNoneBox.Tapped += (_, _) => SetPattern("None");
        _patLinesBox.Tapped += (_, _) => SetPattern("Lines");
        _patGridBox.Tapped += (_, _) => SetPattern("Grid");
        _patDotsBox.Tapped += (_, _) => SetPattern("Dots");

        row.Children.Add(_patNoneBox);
        row.Children.Add(_patLinesBox);
        row.Children.Add(_patGridBox);
        row.Children.Add(_patDotsBox);
        wrap.Children.Add(row);

        // 底纹大小（间距 + 点的大小一起缩放，横线/方格/点阵通用）
        var sizeGrid = new Grid { ColumnSpacing = 8 };
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        sizeGrid.Children.Add(new TextBlock { Text = "底纹大小", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center });

        _patSizeSlider = new Slider
        {
            Minimum = 20,
            Maximum = 160,
            StepFrequency = 1,
            Value = Math.Clamp(AppSettings.WhiteboardPatternSize, 20, 160),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _patSizeValue = new TextBlock
        {
            Text = $"{Math.Clamp(AppSettings.WhiteboardPatternSize, 20, 160):0}",
            FontSize = 12,
            Foreground = Ui.Brush(Theme.TextSoft),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _patSizeSlider.ValueChanged += (_, e) =>
        {
            double v = Math.Round(e.NewValue);
            AppSettings.WhiteboardPatternSize = v;
            AppSettings.Save();
            _patSizeValue.Text = $"{v:0}";
        };
        Ui.AttachSliderHaptics(_haptic, _patSizeSlider, 28);
        Grid.SetColumn(_patSizeSlider, 1);
        sizeGrid.Children.Add(_patSizeSlider);
        Grid.SetColumn(_patSizeValue, 2);
        sizeGrid.Children.Add(_patSizeValue);
        wrap.Children.Add(sizeGrid);
        return Card("底纹", wrap);
    }

    private void SetPattern(string pattern)
    {
        _haptic.FireEvent("Click");
        AppSettings.WhiteboardPattern = pattern;
        AppSettings.Save();
        RefreshPatternUi();
    }

    private void RefreshPatternUi()
    {
        ApplyToggle(_patNoneBox, AppSettings.WhiteboardPattern == "None");
        ApplyToggle(_patLinesBox, AppSettings.WhiteboardPattern == "Lines");
        ApplyToggle(_patGridBox, AppSettings.WhiteboardPattern == "Grid");
        ApplyToggle(_patDotsBox, AppSettings.WhiteboardPattern == "Dots");
    }

    // ================= 标签 3：文档设置 =================

    private Border BuildDocDefaultCard()
    {
        var wrap = new StackPanel { Spacing = 12 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _docSingleBox = MakeToggle("单页");
        _docDoubleBox = MakeToggle("双页");
        _docSingleBox.Tapped += (_, _) => SetDocDouble(false);
        _docDoubleBox.Tapped += (_, _) => SetDocDouble(true);
        row.Children.Add(_docSingleBox);
        row.Children.Add(_docDoubleBox);
        wrap.Children.Add(row);
        return Card("默认打开方式", wrap);
    }

    private void SetDocDouble(bool dbl)
    {
        _haptic.FireEvent("Click");
        AppSettings.DefaultDoublePage = dbl;
        AppSettings.Save();
        RefreshDocUi();
    }

    private void RefreshDocUi()
    {
        ApplyToggle(_docSingleBox, !AppSettings.DefaultDoublePage);
        ApplyToggle(_docDoubleBox, AppSettings.DefaultDoublePage);
    }

    // ================= 标签 0 内：触觉设置 =================

    private Border BuildHapticMasterCard()
    {
        var wrap = new StackPanel { Spacing = 12 };

        // 触觉反馈总开关（原悬浮栏“触”按钮移到这里）
        var swRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _hapticOnBox = MakeToggle("开", 76);
        _hapticOffBox = MakeToggle("关", 76);
        _hapticOnBox.Tapped += (_, _) => SetHapticOn(true);
        _hapticOffBox.Tapped += (_, _) => SetHapticOn(false);
        swRow.Children.Add(new TextBlock { Text = "触觉反馈", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        swRow.Children.Add(_hapticOnBox);
        swRow.Children.Add(_hapticOffBox);
        wrap.Children.Add(swRow);

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

        grid.Children.Add(new TextBlock { Text = "触觉力度", FontSize = 13, Foreground = Ui.Brush(Theme.TextSoft), VerticalAlignment = VerticalAlignment.Center });

        _scaleSlider = new Slider
        {
            Minimum = 0,
            Maximum = 150,
            StepFrequency = 0.5,
            Value = Math.Clamp(AppSettings.HapticScale * 100, 0, 150),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _scaleValue = new TextBlock { Text = $"{AppSettings.HapticScale * 100:0}%", FontSize = 12, Foreground = Ui.Brush(Theme.TextSoft), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _scaleSlider.ValueChanged += (_, _) =>
        {
            AppSettings.HapticScale = _scaleSlider.Value / 100.0;
            AppSettings.Save();
            _scaleValue.Text = $"{_scaleSlider.Value:0}%";
        };
        Ui.AttachSliderHaptics(_haptic, _scaleSlider, 30);
        Grid.SetColumn(_scaleSlider, 1);
        grid.Children.Add(_scaleSlider);
        Grid.SetColumn(_scaleValue, 2);
        grid.Children.Add(_scaleValue);
        wrap.Children.Add(grid);

        return Card("触觉反馈总控", wrap);
    }

    private void SetHapticOn(bool on)
    {
        _haptic.FireEvent("Click");
        AppSettings.HapticEnabled = on;
        AppSettings.Save();
        _haptic.Enabled = on;
        RefreshHapticSwitchUi();
    }

    private void RefreshHapticSwitchUi()
    {
        ApplyToggle(_hapticOnBox, AppSettings.HapticEnabled);
        ApplyToggle(_hapticOffBox, !AppSettings.HapticEnabled);
    }

    private Border BuildInkHapticCard()
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r <= InkToolKeys.Length; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string[] heads = { "工具", "纹理波形", "纹理强度", "落笔脉冲", "抬笔脉冲" };
        for (int c = 0; c < heads.Length; c++)
        {
            var h = Head(heads[c]);
            Grid.SetRow(h, 0);
            Grid.SetColumn(h, c);
            grid.Children.Add(h);
        }

        var config = _haptic.Config;
        int row = 1;
        foreach (var key in InkToolKeys)
        {
            if (!config.Tools.TryGetValue(key, out var tc)) { tc = new ToolConfig(); config.Tools[key] = tc; }
            var cfg = tc;

            var name = new TextBlock { Text = key, FontSize = 13, Foreground = Ui.Brush(Theme.Text), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(name, row);
            Grid.SetColumn(name, 0);
            grid.Children.Add(name);

            var combo = WaveCombo(InkWaveNames, cfg.Waveform, n => { cfg.Waveform = n; SaveConfig(); });
            Grid.SetRow(combo, row);
            Grid.SetColumn(combo, 1);
            grid.Children.Add(combo);

            var s1 = UnitSlider(cfg.Intensity, v => { cfg.Intensity = v; SaveConfig(); });
            Grid.SetRow(s1, row); Grid.SetColumn(s1, 2); grid.Children.Add(s1);

            var s2 = UnitSlider(cfg.DownPulseIntensity, v => { cfg.DownPulseIntensity = v; SaveConfig(); });
            Grid.SetRow(s2, row); Grid.SetColumn(s2, 3); grid.Children.Add(s2);

            var s3 = UnitSlider(cfg.UpPulseIntensity, v => { cfg.UpPulseIntensity = v; SaveConfig(); });
            Grid.SetRow(s3, row); Grid.SetColumn(s3, 4); grid.Children.Add(s3);
            row++;
        }

        var wrap = new StackPanel { Spacing = 8 };
        wrap.Children.Add(grid);
        return Card("书写触觉（按工具）", wrap);
    }

    private Border BuildEventHapticCard()
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r <= EventKeys.Length; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string[] heads = { "事件", "波形", "强度" };
        for (int c = 0; c < heads.Length; c++)
        {
            var h = Head(heads[c]);
            Grid.SetRow(h, 0);
            Grid.SetColumn(h, c);
            grid.Children.Add(h);
        }

        var config = _haptic.Config;
        int row = 1;
        foreach (var key in EventKeys)
        {
            if (!config.Events.TryGetValue(key, out var ec)) { ec = new EventConfig(); config.Events[key] = ec; }
            var cfg = ec;

            var name = new TextBlock { Text = LabelOf(key), FontSize = 13, Foreground = Ui.Brush(Theme.Text), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(name, row);
            Grid.SetColumn(name, 0);
            grid.Children.Add(name);

            var combo = WaveCombo(EventWaveNames, cfg.Waveform, n => { cfg.Waveform = n; SaveConfig(); });
            Grid.SetRow(combo, row);
            Grid.SetColumn(combo, 1);
            grid.Children.Add(combo);

            var s = UnitSlider(cfg.Intensity, v => { cfg.Intensity = v; SaveConfig(); });
            Grid.SetRow(s, row);
            Grid.SetColumn(s, 2);
            grid.Children.Add(s);
            row++;
        }

        var wrap = new StackPanel { Spacing = 8 };
        wrap.Children.Add(grid);
        return Card("事件反馈触觉", wrap);
    }

    private void SaveConfig() => HapticConfigStore.Save(_haptic.Config);
}
