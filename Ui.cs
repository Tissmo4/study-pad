using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace StudyPad;

public static class ColorHelper
{
    public static Color FromHex(string hex)
    {
        hex = hex.TrimStart('#');
        byte a = 255;
        if (hex.Length == 8)
        {
            a = Convert.ToByte(hex.Substring(0, 2), 16);
            hex = hex.Substring(2);
        }
        byte r = Convert.ToByte(hex.Substring(0, 2), 16);
        byte g = Convert.ToByte(hex.Substring(2, 2), 16);
        byte b = Convert.ToByte(hex.Substring(4, 2), 16);
        return Color.FromArgb(a, r, g, b);
    }

    public static Color FromUint(uint v) => Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);

    public static uint ToUint(Color c) => ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
}

public static class Ui
{
    public static SolidColorBrush Brush(string hex) => new(ColorHelper.FromHex(hex));

    public static SolidColorBrush Brush(uint argb) => new(ColorHelper.FromUint(argb));

    public static TextBlock Label(string text, double size = 13, string color = "#3A3F4B", bool semi = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = Brush(color),
        FontWeight = semi ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static Button FlatButton(string text, double fontSize = 13)
    {
        return new Button
        {
            Content = new TextBlock { Text = text, FontSize = fontSize },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8),
            MinWidth = 0,
            MinHeight = 0,
        };
    }

    /// <summary>
    /// 无极滑块挂“无极调节反馈”：拖动时笔持续震动（连续波形），松手或停住 130ms 后停；
    /// 强度取“无极调节反馈 → 反馈大小”设置（×整体触觉力度），并按笔压做反向补偿：
    /// 压得越重给的驱动越低（轻按≤0.25 拉满，压到 1.0 时给 25%），抵消笔/系统按压力调制振幅，
    /// 让轻按与重按的震动尽量一致。笔尖进入或按到滑块时顺带尝试附着触觉控制器。
    /// suppress 返回 true 时（程序同步值）不震动。
    /// </summary>
    public static void AttachSliderHaptics(HapticEngine? haptic, Slider slider, int divisions = 24, Func<bool>? suppress = null)
    {
        if (haptic == null) return;
        var stopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        stopTimer.Tick += (_, _) => { stopTimer.Stop(); haptic.StopAdjust(); };

        bool penDown = false;
        double penPressure = 0;

        // 笔压反向补偿：轻按（≤0.25）给满驱动，越重越低（0.5→50%，1.0→25%）
        static double Drive(double pressure)
        {
            if (pressure <= 0.0001) return 1.0;
            return Math.Clamp(0.25 / Math.Clamp(pressure, 0.05, 1.0), 0.12, 1.0);
        }

        void StopNow()
        {
            stopTimer.Stop();
            penDown = false;
            penPressure = 0;
            haptic.StopAdjust();
        }

        slider.ValueChanged += (_, _) =>
        {
            if (suppress?.Invoke() == true) { StopNow(); return; }
            haptic.AdjustDrag(penDown && penPressure > 0 ? Drive(penPressure) : 1.0);
            stopTimer.Stop();
            stopTimer.Start();
        };

        void TryAttach(PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen)
                haptic.TryAttach(e.GetCurrentPoint(slider));
        }
        slider.PointerEntered += (_, e) => TryAttach(e);
        slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            TryAttach(e);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Pen)
            {
                penDown = true;
                penPressure = e.GetCurrentPoint(slider).Properties.Pressure;
            }
        }), true);
        slider.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!penDown || e.Pointer.PointerDeviceType != PointerDeviceType.Pen) return;
            penPressure = e.GetCurrentPoint(slider).Properties.Pressure;
            if (stopTimer.IsEnabled) haptic.AdjustDrag(Drive(penPressure));
        }), true);
        // 松手 / 失去捕获 / 取消 立即停震
        slider.PointerReleased += (_, _) => StopNow();
        slider.PointerCaptureLost += (_, _) => StopNow();
        slider.PointerCanceled += (_, _) => StopNow();
    }

    public static Border Separator() => new()
    {
        Width = 1,
        Height = 22,
        Background = Brush("#E4E1D8"),
        Margin = new Thickness(5, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
