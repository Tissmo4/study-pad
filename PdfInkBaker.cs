using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace StudyPad;

/// <summary>
/// 把旁挂批注（手写笔画 + 荧光高亮）以矢量方式“追写”回源 PDF 的页面上：
/// 原页面内容、文字层原样保留，只在页面内容流后面追加绘制指令；文件不会因重采样而变糊。
/// 先写入同目录临时文件，成功后再替换源文件；任何失败都不动源文件。
/// </summary>
public static class PdfInkBaker
{
    public sealed class PageInk
    {
        public int Page { get; set; }
        /// <summary>页面在应用内容坐标里的宽高（DIP，左上原点），用于把批注坐标换算成 PDF 点。</summary>
        public double PageW { get; set; }
        public double PageH { get; set; }
        public List<StrokeData> Strokes { get; set; } = new();
        public List<HighlightData> Highlights { get; set; } = new();
    }

    public static (bool Ok, string? Error) Bake(string pdfPath, List<PageInk> inks)
    {
        string? tmp = null;
        try
        {
            if (inks == null || inks.Count == 0) return (true, null);
            if (!File.Exists(pdfPath)) return (false, "找不到源文件");

            using var doc = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Modify);
            foreach (var ink in inks)
            {
                if (ink.Page < 0 || ink.Page >= doc.Pages.Count) continue;
                var page = doc.Pages[ink.Page];
                if (ink.PageW <= 1 || ink.PageH <= 1) continue;

                // PDF 点坐标（左上原点显示方向）与页面内容坐标（DIP）换算；旋转页按长宽比识别后交换
                double pw = page.Width.Point, ph = page.Height.Point;
                double sx = pw / ink.PageW, sy = ph / ink.PageH;
                if (Math.Abs(ink.PageW / ink.PageH - pw / ph) > 0.05 && Math.Abs(ink.PageW / ink.PageH - ph / pw) < 0.05)
                {
                    sx = ph / ink.PageW;
                    sy = pw / ink.PageH;
                }

                using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

                // 荧光高亮：半透明圆角感省去，直接画实心半透明矩形
                foreach (var h in ink.Highlights)
                {
                    if (h.W <= 0 || h.H <= 0) continue;
                    var color = WithAlpha(h.Color, h.Opacity);
                    var brush = new XSolidBrush(color);
                    gfx.DrawRectangle(brush, h.X * sx, h.Y * sy, h.W * sx, h.H * sy);
                }

                // 手写笔画：逐段绘制（每段按两端压感平均取粗细），圆头端点
                foreach (var s in ink.Strokes)
                {
                    if (s.Points.Count == 0) continue;
                    var color = WithAlpha(s.Color, OpacityFor(s.Tool));
                    double k = (sx + sy) / 2;
                    if (s.Points.Count == 1)
                    {
                        var p = s.Points[0];
                        double r = Math.Max(0.3, ThicknessFor(s.Tool, s.Width, p.P) * k / 2);
                        gfx.DrawEllipse(new XSolidBrush(color), p.X * sx - r, p.Y * sy - r, r * 2, r * 2);
                        continue;
                    }
                    for (int i = 1; i < s.Points.Count; i++)
                    {
                        var a = s.Points[i - 1];
                        var b = s.Points[i];
                        double th = Math.Max(0.3, ThicknessFor(s.Tool, s.Width, (a.P + b.P) / 2f) * k);
                        var pen = new XPen(color, th)
                        {
                            LineCap = XLineCap.Round,
                            LineJoin = XLineJoin.Round,
                        };
                        gfx.DrawLine(pen, a.X * sx, a.Y * sy, b.X * sx, b.Y * sy);
                    }
                }
            }

            string dir = Path.GetDirectoryName(pdfPath) ?? ".";
            tmp = Path.Combine(dir, "." + Path.GetFileName(pdfPath) + ".studypad-tmp");
            doc.Save(tmp);
            doc.Close();

            // 原子替换源文件（同一目录内改名）
            File.Move(tmp, pdfPath, true);
            tmp = null;
            return (true, null);
        }
        catch (Exception ex)
        {
            try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
            string msg = ex.GetType().Name + "：" + ex.Message;
            if (msg.Contains("password", StringComparison.OrdinalIgnoreCase) || msg.Contains("encrypt", StringComparison.OrdinalIgnoreCase))
                msg = "这份 PDF 有密码保护/加密，无法写入：" + ex.Message;
            return (false, msg);
        }
    }

    // 与画面渲染的笔宽/透明度保持一致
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

    private static XColor WithAlpha(uint argb, double opacity)
    {
        int a = (int)((argb >> 24) & 0xFF);
        int r = (int)((argb >> 16) & 0xFF);
        int g = (int)((argb >> 8) & 0xFF);
        int b = (int)(argb & 0xFF);
        int aa = (int)Math.Round(a * Math.Clamp(opacity, 0, 1));
        return XColor.FromArgb(Math.Clamp(aa, 0, 255), r, g, b);
    }
}
