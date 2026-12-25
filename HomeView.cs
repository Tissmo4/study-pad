using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudyPad;

/// <summary>主页：两个圆角方形大按钮，点进去各自是单独界面。颜色跟随亮/暗主题。</summary>
public sealed class HomeView : Grid
{
    public HomeView(Action openWhiteboard, Action openNotes)
    {
        Background = Ui.Brush(Theme.Bg);

        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 44,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stack.Children.Add(MakeTile("白板", "\uE70B", Theme.Pick("#EDE4FF", "#25252A"), Theme.Pick("#5B21B6", "#C4B0FF"), openWhiteboard));
        stack.Children.Add(MakeTile("笔记", "\uE8A5", Theme.Pick("#F6E4FF", "#25252A"), Theme.Pick("#7E22CE", "#E879F9"), openNotes));
        Children.Add(stack);
    }

    private static Button MakeTile(string title, string glyph, string iconBg, string iconFg, Action onClick)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 42,
            Foreground = Ui.Brush(iconFg),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var bubble = new Border
        {
            Width = 104,
            Height = 104,
            CornerRadius = new CornerRadius(28),
            Background = Ui.Brush(iconBg),
            Child = icon,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        var sp = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 14,
        };
        sp.Children.Add(bubble);
        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Brush(Theme.Text),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var btn = new Button
        {
            Width = 300,
            Height = 300,
            CornerRadius = new CornerRadius(32),
            Padding = new Thickness(0),
            Background = Ui.Brush(Theme.Surface),
            BorderBrush = Ui.Brush(Theme.Border),
            BorderThickness = new Thickness(1),
            Content = sp,
        };
        btn.Resources["ButtonBackgroundPointerOver"] = Ui.Brush(Theme.Dark ? "#232326" : "#F6F1FF");
        btn.Resources["ButtonBackgroundPressed"] = Ui.Brush(Theme.Dark ? "#2E2E33" : "#ECE3FC");
        btn.Resources["ButtonBorderBrushPointerOver"] = Ui.Brush(Theme.Dark ? "#5A4A80" : "#C9B5F5");
        btn.Resources["ButtonBorderBrushPressed"] = Ui.Brush(Theme.Dark ? "#6D28D9" : "#B79CFF");
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
