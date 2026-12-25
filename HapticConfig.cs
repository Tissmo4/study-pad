using System.Text.Encodings.Web;
using System.Text.Json;

namespace StudyPad;

public sealed class ToolConfig
{
    public string Waveform { get; set; } = "InkContinuous";
    public double Intensity { get; set; } = 0.6;
    public double DownPulseIntensity { get; set; }
    public double UpPulseIntensity { get; set; }
}

public sealed class EventConfig
{
    public string Waveform { get; set; } = "Click";
    public double Intensity { get; set; } = 0.7;
}

public sealed class HapticConfig
{
    public string ActiveTool { get; set; } = "钢笔";
    public Dictionary<string, ToolConfig> Tools { get; set; } = new();
    public Dictionary<string, EventConfig> Events { get; set; } = new();
}

/// <summary>触觉配置：读取 exe 同目录 haptic-config.json（真机调好的那份），没有则用内置默认。</summary>
public static class HapticConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "haptic-config.json");

    public static HapticConfig Defaults() => new()
    {
        ActiveTool = "钢笔",
        Tools = new Dictionary<string, ToolConfig>
        {
            ["钢笔"] = new() { Waveform = "InkContinuous", Intensity = 0.90 },
            ["铅笔"] = new() { Waveform = "PencilContinuous", Intensity = 0.85 },
            ["马克笔"] = new() { Waveform = "MarkerContinuous", Intensity = 0.95 },
            ["橡皮"] = new() { Waveform = "EraserContinuous", Intensity = 0.80 },
        },
        Events = new Dictionary<string, EventConfig>
        {
            ["Click"] = new() { Waveform = "Click", Intensity = 0.70 },
            ["Press"] = new() { Waveform = "Press", Intensity = 0.60 },
            ["Release"] = new() { Waveform = "Release", Intensity = 0.45 },
            ["Hover"] = new() { Waveform = "Hover", Intensity = 0.35 },
            ["Success"] = new() { Waveform = "Success", Intensity = 0.65 },
            ["Error"] = new() { Waveform = "Error", Intensity = 0.80 },
            ["BuzzContinuous"] = new() { Waveform = "BuzzContinuous", Intensity = 0.50 },
            ["RumbleContinuous"] = new() { Waveform = "RumbleContinuous", Intensity = 0.50 },
        },
    };

    public static HapticConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var c = JsonSerializer.Deserialize<HapticConfig>(File.ReadAllText(FilePath));
                if (c != null) return Merge(c);
            }
        }
        catch { }
        return Defaults();
    }

    /// <summary>把当前配置写回 exe 同目录 haptic-config.json。</summary>
    public static void Save(HapticConfig c)
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(c, JsonOpts)); } catch { }
    }

    private static HapticConfig Merge(HapticConfig c)
    {
        var d = Defaults();
        c.Tools ??= new();
        c.Events ??= new();
        foreach (var kv in d.Tools)
            if (!c.Tools.ContainsKey(kv.Key)) c.Tools[kv.Key] = kv.Value;
        foreach (var kv in d.Events)
            if (!c.Events.ContainsKey(kv.Key)) c.Events[kv.Key] = kv.Value;
        return c;
    }
}
