namespace StudyPad;

/// <summary>亮色 / 深色主题色板：深色为纯黑中性灰（黑底带一点白），按钮等主色为深紫。跟随 AppSettings.DarkCanvas。</summary>
public static class Theme
{
    public static bool Dark => AppSettings.DarkCanvas;

    public static string Pick(string light, string dark) => Dark ? dark : light;

    public static string Bg => Pick("#F7F4F1", "#0D0D0F");
    public static string Chrome => Pick("#FCFAF9", "#121214");
    public static string Surface => Pick("#FFFFFF", "#18181B");
    public static string Surface2 => Pick("#F5F0FA", "#202024");
    public static string Border => Pick("#E9E3F0", "#2A2A2E");
    public static string BorderSoft => Pick("#DCD3E8", "#3A3A40");
    public static string Text => Pick("#241F30", "#F2F2F4");
    public static string TextSoft => Pick("#3E384D", "#C9C9CE");
    public static string TextMuted => Pick("#8C86A0", "#8A8A92");
    public static string Accent => Pick("#5B21B6", "#C4B0FF");
    public static string SelBg => Pick("#EDE4FF", "#2E2148");
    public static string SelBorder => Pick("#B79CFF", "#6D4BC0");
    public static string Hover => Pick("#F1ECFA", "#232326");
    public static string Pressed => Pick("#E4DAF7", "#2E2E33");
    /// <summary>文档四周背景：比界面其他地方略暗的灰色，不是纯黑。</summary>
    public static string PageArea => Pick("#E6E1EC", "#101012");
    /// <summary>按钮 / 选中胶囊：深紫底 + 白字。</summary>
    public static string PillBg => Pick("#6D28D9", "#6D28D9");
    public static string PillText => "#FFFFFF";
    public static string AccentButtonBg => Pick("#6D28D9", "#6D28D9");
    public static string AccentButtonText => "#FFFFFF";
}
