using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Input.Interop;
using Windows.Devices.Haptics;
using PenDevice = Windows.Devices.Input.PenDevice;

namespace StudyPad;

/// <summary>触觉引擎：从已测通的测试程序移植，按工具发连续纹理 + 落笔/抬笔脉冲。</summary>
public sealed class HapticEngine
{
    private static readonly Dictionary<string, ushort> WaveTable = BuildWaveTable();

    private static Dictionary<string, ushort> BuildWaveTable()
    {
        var dict = new Dictionary<string, ushort>();
        var t = typeof(KnownSimpleHapticsControllerWaveforms);
        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            try { if (f.GetValue(null) is ushort v) dict[f.Name] = v; } catch { }
        }
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            try { if (p.GetValue(null) is ushort v) dict[p.Name] = v; } catch { }
        }
        return dict;
    }

    private readonly HapticConfig _config;
    private SimpleHapticsController? _controller;
    private readonly HashSet<ushort> _supported = new();
    private bool _penDown;
    private string _toolKey = "钢笔";

    public bool Enabled { get; set; } = true;

    /// <summary>当前触觉配置（设置界面直接改它，并调用 HapticConfigStore.Save 保存）。</summary>
    public HapticConfig Config => _config;

    private string _status = "触觉：等待笔接触画布";
    public string Status => _status;
    public event Action? StatusChanged;

    public HapticEngine()
    {
        _config = HapticConfigStore.Load();
    }

    private void SetStatus(string s)
    {
        _status = s;
        StatusChanged?.Invoke();
    }

    /// <summary>用笔指针点尝试附着触觉控制器（只需成功一次）。</summary>
    public void TryAttach(PointerPoint pt)
    {
        if (_controller != null) return;
        try
        {
            if (!Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.Devices.Input.PenDevice", "SimpleHapticsController"))
            {
                SetStatus("触觉：此系统不支持（需要 Windows 11）");
                return;
            }
            var dev = PenDeviceInterop.FromPointerPoint(pt);
            var ctrl = dev?.SimpleHapticsController;
            if (ctrl == null)
            {
                SetStatus("触觉：当前笔不支持触觉");
                return;
            }
            _controller = ctrl;
            _supported.Clear();
            foreach (var fb in ctrl.SupportedFeedback) _supported.Add(fb.Waveform);
            SetStatus("触觉：已连接 Slim Pen");
        }
        catch (Exception ex)
        {
            SetStatus("触觉：初始化失败 " + ex.Message);
        }
    }

    public void BeginStroke(string toolKey)
    {
        if (_penDown) return;
        _penDown = true;
        _toolKey = toolKey;
        if (!Enabled || _controller == null) return;

        if (!_config.Tools.TryGetValue(toolKey, out var tc))
        {
            if (!_config.Tools.TryGetValue("钢笔", out tc)) return;
        }

        // 落笔脉冲
        if (tc.DownPulseIntensity > 0 && WaveTable.TryGetValue("Press", out var press))
            Send(press, tc.DownPulseIntensity);

        // 持续纹理
        if (tc.Waveform == "Off") return;
        if (WaveTable.TryGetValue(tc.Waveform, out var wf) && Send(wf, tc.Intensity)) return;
        if (WaveTable.TryGetValue("InkContinuous", out var ink)) Send(ink, tc.Intensity);
    }

    public void EndStroke()
    {
        if (!_penDown) return;
        _penDown = false;
        try { _controller?.StopFeedback(); } catch { }

        if (!Enabled || _controller == null) return;

        // 抬笔脉冲（先停后发）
        if (_config.Tools.TryGetValue(_toolKey, out var tc) && tc.UpPulseIntensity > 0 && WaveTable.TryGetValue("Release", out var rel))
            Send(rel, tc.UpPulseIntensity);
    }

    /// <summary>立即发一个短促事件反馈（Click / Hover / Success / Error 等，按 haptic-config.json 的 Events 配置）。</summary>
    public void FireEvent(string eventName)
    {
        if (!Enabled || _controller == null) return;
        if (!_config.Events.TryGetValue(eventName, out var ec)) return;
        if (string.IsNullOrEmpty(ec.Waveform) || ec.Waveform == "Off") return;
        if (WaveTable.TryGetValue(ec.Waveform, out var wf)) Send(wf, ec.Intensity);
    }

    private bool _adjustActive;
    private ushort _adjustWaveform;
    private double _adjustLastIntensity = -1;
    private long _adjustLastSendMs;

    /// <summary>
    /// 无极调节（拖动滑块）的持续触觉：strength 0..1（由拖动速度决定：慢=轻、快=重），
    /// 再乘“无极调节反馈”大小与整体触觉倍率。发连续波形（优先用配置里“钢笔”的连续纹理，否则 InkContinuous），
    /// 会一直震到调用 <see cref="StopAdjust"/> 或笔离开/松手。
    /// </summary>
    public void AdjustDrag(double strength)
    {
        if (!Enabled || _controller == null) return;
        double s = Math.Clamp(strength, 0, 1) * AppSettings.AdjustFeedbackScale;
        if (s <= 0.002) { StopAdjust(); return; }

        ushort wf = PickAdjustWaveform();
        if (wf == 0) return;

        long now = Environment.TickCount64;
        if (_adjustActive && wf == _adjustWaveform)
        {
            // 强度变化不大就沿用正在震的连续波形，避免高频重发把波形打断
            if (Math.Abs(s - _adjustLastIntensity) < 0.025 || now - _adjustLastSendMs < 24) return;
        }
        if (Send(wf, s))
        {
            _adjustActive = true;
            _adjustWaveform = wf;
            _adjustLastIntensity = s;
            _adjustLastSendMs = now;
        }
    }

    /// <summary>停止无极调节的持续震动。</summary>
    public void StopAdjust()
    {
        if (!_adjustActive) return;
        _adjustActive = false;
        _adjustLastIntensity = -1;
        if (_penDown) return; // 正在书写画布时不要打断书写纹理
        try { _controller?.StopFeedback(); } catch { }
    }

    private static readonly string[] AdjustWaveCandidates = { "RumbleContinuous", "BuzzContinuous", "InkContinuous" };

    /// <summary>
    /// 无极调节反馈专用波形：优先用“交互类”连续波形（Rumble / Buzz / InkContinuous），它们不隶属墨迹纹理，
    /// 不会像书写纹理（如 PencilContinuous）那样受笔压调制；最后才回退到配置里钢笔的波形。
    /// </summary>
    private ushort PickAdjustWaveform()
    {
        foreach (var key in AdjustWaveCandidates)
            if (WaveTable.TryGetValue(key, out var wf) && _supported.Contains(wf)) return wf;
        if (_config.Tools.TryGetValue("钢笔", out var tc) && !string.IsNullOrEmpty(tc.Waveform) && tc.Waveform != "Off"
            && WaveTable.TryGetValue(tc.Waveform, out var penWf) && _supported.Contains(penWf))
            return penWf;
        return 0;
    }

    private bool Send(ushort wf, double intensity)
    {
        if (_controller == null) return false;
        SimpleHapticsControllerFeedback? fb = null;
        foreach (var f in _controller.SupportedFeedback)
        {
            if (f.Waveform == wf) { fb = f; break; }
        }
        if (fb == null) return false;
        try
        {
            // 触觉力度细调：在配置强度上乘一个整体倍率
            double scaled = Math.Clamp(intensity * AppSettings.HapticScale, 0, 1);
            _controller.SendHapticFeedback(fb, scaled);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
