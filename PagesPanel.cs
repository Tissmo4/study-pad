using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace StudyPad;

/// <summary>
/// 页面排版面板：把页面框按 Columns（1=单页，2=双页）排成网格，列间距 Spacing。
/// 切单/双页只改 Columns 并重排，不搬运子元素（避免把已挂到树上的页面框反复摘下再添加导致 WinUI 抛 0x800F1000）。
/// </summary>
public sealed class PagesPanel : Panel
{
    public int Columns { get; set; } = 1;
    public double Spacing { get; set; } = 14;
    public double ColumnWidth { get; set; } = 600;

    protected override Size MeasureOverride(Size availableSize)
    {
        int cols = Math.Max(1, Columns);
        int count = Children.Count;
        double totalH = 0, rowMax = 0;
        int col = 0, rows = 0;
        for (int i = 0; i < count; i++)
        {
            var child = Children[i];
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            rowMax = Math.Max(rowMax, child.DesiredSize.Height);
            col++;
            if (col == cols) { totalH += rowMax; rowMax = 0; col = 0; rows++; }
        }
        if (col != 0) { totalH += rowMax; rows++; }
        if (rows > 1) totalH += Spacing * (rows - 1);
        double width = cols * ColumnWidth + Spacing * (cols - 1);
        return new Size(width, totalH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int cols = Math.Max(1, Columns);
        int count = Children.Count;
        double acc = 0, rowMax = 0, rowTopY = 0;
        int col = 0;
        for (int i = 0; i < count; i++)
        {
            var child = Children[i];
            if (col == 0) { rowTopY = acc; rowMax = 0; }
            rowMax = Math.Max(rowMax, child.DesiredSize.Height);
            double cw = child.DesiredSize.Width;
            double ch = child.DesiredSize.Height;
            double x = col * (ColumnWidth + Spacing) + Math.Max(0, (ColumnWidth - cw) / 2);
            child.Arrange(new Rect(x, rowTopY, cw, ch));
            col++;
            if (col == cols) { acc += rowMax + Spacing; col = 0; }
        }
        return finalSize;
    }
}
