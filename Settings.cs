using System.Text.Json;

namespace StudyPad;

/// <summary>用户自定义的一支“笔”：工具类型 + 颜色（可在笔设置里添加/编辑/删除）。</summary>
public sealed class PenProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Pen / Pencil / Marker / Highlighter</summary>
    public string Tool { get; set; } = "Pen";
    public uint Color { get; set; } = 0xFF23272F;
}

/// <summary>应用设置：主题、笔列表、当前笔、粗细、触觉开关/倍率、文档默认视图。存 %LocalAppData%\StudyPad\settings.json。</summary>
public static class AppSettings
{
    public static double HapticScale { get; set; } = 1.0;
    /// <summary>无极调节（拖滑块）时的持续触觉大小倍率：0 关闭，1 = 标准，1.5 = 更重。</summary>
    public static double AdjustFeedbackScale { get; set; } = 1.0;
    /// <summary>悬浮笔面板整体缩放：0.7–1.6 倍。</summary>
    public static double PaletteScale { get; set; } = 1.0;
    public static bool DarkCanvas { get; set; } = true; // 默认深色
    public static string Tool { get; set; } = "Pen";
    public static double StrokeWidth { get; set; } = 3.5;
    public static bool HapticEnabled { get; set; } = true;
    public static bool DefaultDoublePage { get; set; }
    /// <summary>荧光笔划词方式：Flow = 连续文字（像复制文字：起笔到收笔整段选中）；Box = 框选（矩形内文字）。</summary>
    public static string HighlightSelectMode { get; set; } = "Flow";
    /// <summary>白板底纹：None / Lines / Grid / Dots。</summary>
    public static string WhiteboardPattern { get; set; } = "Grid";
    /// <summary>白板底纹大小（世界坐标间距；横线/方格的行列间距，点阵的横纵间距）。</summary>
    public static double WhiteboardPatternSize { get; set; } = 56;
    public static List<PenProfile> Pens { get; set; } = new();
    public static string ActivePenId { get; set; } = "";

    private static string FilePath => Path.Combine(LibraryStore.DataRoot, "settings.json");
    private static bool _loaded;

    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(FilePath))
            {
                var d = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath), LibraryStore.JsonOpts);
                if (d != null)
                {
                    HapticScale = Math.Clamp(d.HapticScale, 0, 1.5);
                    AdjustFeedbackScale = Math.Clamp(d.AdjustFeedbackScale, 0, 1.5);
                    PaletteScale = Math.Clamp(d.PaletteScale, 0.7, 1.6);
                    DarkCanvas = d.DarkCanvas;
                    if (!string.IsNullOrEmpty(d.Tool)) Tool = d.Tool;
                    StrokeWidth = Math.Clamp(d.StrokeWidth, 1, 12);
                    HapticEnabled = d.HapticEnabled;
                    DefaultDoublePage = d.DefaultDoublePage;
                    if (!string.IsNullOrEmpty(d.HighlightSelectMode)) HighlightSelectMode = d.HighlightSelectMode;
                    if (!string.IsNullOrEmpty(d.WhiteboardPattern)) WhiteboardPattern = d.WhiteboardPattern;
                    WhiteboardPatternSize = Math.Clamp(d.WhiteboardPatternSize, 20, 160);
                    ActivePenId = d.ActivePenId ?? "";
                    if (d.Pens != null && d.Pens.Count > 0) Pens = d.Pens;
                }
            }
        }
        catch { }

        if (Pens == null || Pens.Count == 0) Pens = DefaultPens();
        foreach (var p in Pens)
        {
            if (string.IsNullOrEmpty(p.Id)) p.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(p.Name)) p.Name = "未命名笔";
            if (string.IsNullOrEmpty(p.Tool)) p.Tool = "Pen";
        }
        // 加入默认的黄色荧光笔（已有荧光笔则不重复添加）：悬浮栏多一个黄色色点，选中即可划荧光笔
        if (!Pens.Any(p => string.Equals(p.Tool, "Highlighter", StringComparison.OrdinalIgnoreCase)))
            Pens.Add(new PenProfile { Id = Guid.NewGuid().ToString("N"), Name = "黄色荧光笔", Tool = "Highlighter", Color = 0xFFFACC15 });
        if (!Pens.Any(p => p.Id == ActivePenId)) ActivePenId = Pens[0].Id;
        if (ActivePen is { } ap) Tool = ap.Tool;
    }

    public static List<PenProfile> DefaultPens() => new()
    {
        new PenProfile { Id = Guid.NewGuid().ToString("N"), Name = "白色钢笔", Tool = "Pen", Color = 0xFFF2F2F4 },
        new PenProfile { Id = Guid.NewGuid().ToString("N"), Name = "红色钢笔", Tool = "Pen", Color = 0xFFEF4444 },
        new PenProfile { Id = Guid.NewGuid().ToString("N"), Name = "黑色钢笔", Tool = "Pen", Color = 0xFF23272F },
    };

    public static PenProfile? ActivePen => Pens.FirstOrDefault(p => p.Id == ActivePenId) ?? Pens.FirstOrDefault();

    public static uint ActiveColor => ActivePen?.Color ?? 0xFFF2F2F4;

    /// <summary>改当前笔的颜色（悬浮栏调色盘改色时调用）。</summary>
    public static void SetActivePenColor(uint color)
    {
        var p = ActivePen;
        if (p == null) return;
        p.Color = color;
        Save();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(LibraryStore.DataRoot);
            var d = new SettingsData
            {
                HapticScale = HapticScale,
                AdjustFeedbackScale = AdjustFeedbackScale,
                PaletteScale = PaletteScale,
                DarkCanvas = DarkCanvas,
                Tool = Tool,
                StrokeWidth = StrokeWidth,
                HapticEnabled = HapticEnabled,
                DefaultDoublePage = DefaultDoublePage,
                HighlightSelectMode = HighlightSelectMode,
                WhiteboardPattern = WhiteboardPattern,
                WhiteboardPatternSize = WhiteboardPatternSize,
                ActivePenId = ActivePenId,
                Pens = Pens,
            };
            File.WriteAllText(FilePath, JsonSerializer.Serialize(d, LibraryStore.JsonOpts));
        }
        catch { }
    }

    private sealed class SettingsData
    {
        public double HapticScale { get; set; } = 1.0;
        public double AdjustFeedbackScale { get; set; } = 1.0;
        public double PaletteScale { get; set; } = 1.0;
        public bool DarkCanvas { get; set; } = true;
        public string Tool { get; set; } = "Pen";
        public double StrokeWidth { get; set; } = 3.5;
        public bool HapticEnabled { get; set; } = true;
        public bool DefaultDoublePage { get; set; }
        public string HighlightSelectMode { get; set; } = "Flow";
        public string WhiteboardPattern { get; set; } = "Grid";
        public double WhiteboardPatternSize { get; set; } = 56;
        public string ActivePenId { get; set; } = "";
        public List<PenProfile>? Pens { get; set; }
    }
}
