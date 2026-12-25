using UglyToad.PdfPig;
using Windows.Foundation;

namespace StudyPad;

/// <summary>整齐的荧光笔高亮：页面内容坐标（左上原点，单位同页面 DIP）里的一个圆角矩形。</summary>
public sealed class HighlightData
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public uint Color { get; set; } = 0xFFFACC15;
    public double Opacity { get; set; } = 0.4;
}

/// <summary>一页的旁挂批注：手写笔画 + 划词荧光高亮。</summary>
public sealed class PageAnnotations
{
    public List<StrokeData> Strokes { get; set; } = new();
    public List<HighlightData> Highlights { get; set; } = new();
}

/// <summary>页面上一个可高亮的词框（页面内容坐标，左上原点）。</summary>
public sealed class TextWordBox
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>
/// 文本层：用 PdfPig 读取 PDF 自带文字层并换算到页面内容坐标；扫描件由笔记页用 Windows 自带 OCR 兜底。
/// 只在内存里按页缓存词框，不写入磁盘（存储占用可忽略）。
/// </summary>
public static class TextLayer
{
    public static List<TextWordBox> ExtractFromPdf(string pdfPath, int pageIndex, double pageW, double pageH)
    {
        var list = new List<TextWordBox>();
        try
        {
            using var doc = PdfDocument.Open(pdfPath);
            if (pageIndex < 0 || pageIndex + 1 > doc.NumberOfPages) return list;
            var page = doc.GetPage(pageIndex + 1);
            if (page.Width <= 1 || page.Height <= 1) return list;
            if (page.Rotation.Value % 360 != 0) return list; // 旋转页交给 OCR 兜底，避免坐标错位
            double kx = pageW / page.Width, ky = pageH / page.Height;
            foreach (var w in page.GetWords())
            {
                var b = w.BoundingBox;
                double l = b.Left * kx, r = b.Right * kx;
                double top = pageH - b.Top * ky, bot = pageH - b.Bottom * ky;
                if (bot - top < 1 || r - l < 1) continue;
                if (string.IsNullOrWhiteSpace(w.Text)) continue;
                list.Add(new TextWordBox { X = l, Y = top, W = r - l, H = bot - top, Text = w.Text });
            }
        }
        catch { }
        return list;
    }

    /// <summary>落笔点是否碰到某个词框（略微放宽，好落笔）。</summary>
    public static bool HitWord(List<TextWordBox> words, Point p) => HitWordIndex(words, p) >= 0;

    public static int HitWordIndex(List<TextWordBox> words, Point p)
    {
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (p.X >= w.X - 3 && p.X <= w.X + w.W + 3 && p.Y >= w.Y - 3 && p.Y <= w.Y + w.H + 3) return i;
        }
        return -1;
    }

    /// <summary>把词框按阅读顺序排好：先按行（垂直中心相近归为一行）再按从左到右。</summary>
    public static List<TextWordBox> OrderWords(List<TextWordBox> words)
    {
        var result = new List<TextWordBox>();
        if (words == null || words.Count == 0) return result;
        var sorted = new List<TextWordBox>(words);
        sorted.Sort((p, q) =>
        {
            int c = (p.Y + p.H / 2).CompareTo(q.Y + q.H / 2);
            return c != 0 ? c : p.X.CompareTo(q.X);
        });
        var lines = new List<List<TextWordBox>>();
        double cy = 0, hh = 0;
        foreach (var w in sorted)
        {
            double wcy = w.Y + w.H / 2;
            if (lines.Count > 0 && Math.Abs(wcy - cy) <= Math.Max(4, hh * 0.55))
            {
                lines[^1].Add(w);
                var l = lines[^1];
                double s = 0, hs = 0;
                foreach (var x in l) { s += x.Y + x.H / 2; hs += x.H; }
                cy = s / l.Count;
                hh = hs / l.Count;
            }
            else
            {
                lines.Add(new List<TextWordBox> { w });
                cy = wcy;
                hh = w.H;
            }
        }
        foreach (var l in lines)
        {
            l.Sort((p, q) => p.X.CompareTo(q.X));
            result.AddRange(l);
        }
        return result;
    }

    /// <summary>
    /// 划词生成整齐的荧光线：
    ///  - flowStartIndex ≥ 0：像复制文字那样，从起笔词到当前笔尖所在词按阅读顺序整段选中（斜着拖也行）；
    ///  - flowStartIndex &lt; 0：框选，起笔点到当前点包围矩形内的词都选中。
    /// 同一行的词合并成一整条圆角矩形（词间小空隙补齐），跨行逐行生成。
    /// </summary>
    public static List<HighlightData> BuildHighlightRects(List<TextWordBox> words, Point a, Point b, uint color, int flowStartIndex = -1)
    {
        if (words == null || words.Count == 0) return new();
        List<TextWordBox> selected = flowStartIndex >= 0
            ? SelectFlow(words, flowStartIndex, b)
            : SelectBox(words, a, b);
        return MergeToRects(selected, color);
    }

    private static List<TextWordBox> SelectBox(List<TextWordBox> words, Point a, Point b)
    {
        double l = Math.Min(a.X, b.X), r = Math.Max(a.X, b.X);
        double t = Math.Min(a.Y, b.Y), btm = Math.Max(a.Y, b.Y);
        const double padX = 2.5, padY = 3;
        var sel = new List<TextWordBox>();
        foreach (var w in words)
        {
            if (w.W <= 0 || w.H <= 0) continue;
            if (w.X > r + padX || w.X + w.W < l - padX) continue;
            if (w.Y > btm + padY || w.Y + w.H < t - padY) continue;
            sel.Add(w);
        }
        return sel;
    }

    /// <summary>
    /// 连续文字选择（阅读顺序，words 需已按 OrderWords 排好）：
    /// 起笔词 .. 当前笔尖所指的词（笔尖在行间/页边时就近取所在行的行首或行尾）。
    /// </summary>
    private static List<TextWordBox> SelectFlow(List<TextWordBox> ordered, int startIndex, Point cur)
    {
        var sel = new List<TextWordBox>();
        if (ordered.Count == 0) return sel;
        startIndex = Math.Clamp(startIndex, 0, ordered.Count - 1);
        int focus = FocusIndex(ordered, cur);
        if (focus < 0) focus = startIndex;
        int lo = Math.Min(startIndex, focus), hi = Math.Max(startIndex, focus);
        for (int i = lo; i <= hi; i++) sel.Add(ordered[i]);
        return sel;
    }

    private static int FocusIndex(List<TextWordBox> ordered, Point p)
    {
        int hit = HitWordIndex(ordered, p);
        if (hit >= 0) return hit;
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < ordered.Count; i++)
        {
            var w = ordered[i];
            double dy = p.Y < w.Y ? w.Y - p.Y : (p.Y > w.Y + w.H ? p.Y - (w.Y + w.H) : 0);
            double dx = p.X < w.X ? w.X - p.X : (p.X > w.X + w.W ? p.X - (w.X + w.W) : 0);
            double score = dy * 1000 + dx; // 垂直距离优先：先落在最近的一行，再取该行左右最近的词
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    private static List<HighlightData> MergeToRects(List<TextWordBox> selected, uint color)
    {
        var result = new List<HighlightData>();
        if (selected == null || selected.Count == 0) return result;

        // 按行的垂直中心排序聚类成行
        selected.Sort((p, q) =>
        {
            int c = (p.Y + p.H / 2).CompareTo(q.Y + q.H / 2);
            return c != 0 ? c : p.X.CompareTo(q.X);
        });
        var rows = new List<List<TextWordBox>>();
        double rowCy = 0, rowH = 0;
        foreach (var w in selected)
        {
            if (w.W <= 0 || w.H <= 0) continue;
            double cy = w.Y + w.H / 2;
            if (rows.Count > 0 && Math.Abs(cy - rowCy) <= Math.Max(4, rowH * 0.55))
            {
                rows[^1].Add(w);
                var row = rows[^1];
                double sum = 0, hs = 0;
                foreach (var x in row) { sum += x.Y + x.H / 2; hs += x.H; }
                rowCy = sum / row.Count;
                rowH = hs / row.Count;
            }
            else
            {
                rows.Add(new List<TextWordBox> { w });
                rowCy = cy;
                rowH = w.H;
            }
        }

        foreach (var row in rows)
        {
            row.Sort((p, q) => p.X.CompareTo(q.X));
            var run = new List<TextWordBox> { row[0] };

            void Flush()
            {
                double minX = double.MaxValue, maxR = double.MinValue, cySum = 0, hSum = 0;
                foreach (var x in run)
                {
                    minX = Math.Min(minX, x.X);
                    maxR = Math.Max(maxR, x.X + x.W);
                    cySum += x.Y + x.H / 2;
                    hSum += x.H;
                }
                double cy = cySum / run.Count;
                double hh = Math.Max((hSum / run.Count) * 1.16, 6);
                result.Add(new HighlightData
                {
                    X = minX - 1.5,
                    Y = cy - hh / 2,
                    W = maxR - minX + 3,
                    H = hh,
                    Color = color,
                    Opacity = 0.4,
                });
            }

            for (int i = 1; i < row.Count; i++)
            {
                var prev = run[^1];
                var cur = row[i];
                double gap = cur.X - (prev.X + prev.W);
                double bridge = Math.Max(7, Math.Max(prev.H, cur.H) * 0.65);
                if (gap <= bridge) run.Add(cur);
                else { Flush(); run = new List<TextWordBox> { cur }; }
            }
            Flush();
        }
        return result;
    }
}
