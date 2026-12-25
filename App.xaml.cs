using System.IO;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace StudyPad;

public partial class App : Application
{
    private Window? _window;
    public static Window? Shell { get; private set; }
    public static bool IsFullScreen { get; private set; }
    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "startup-error.log");

    public App()
    {
        InitializeComponent();
        UnhandledException += (s, e) => WriteLog("[Unhandled] " + e.Message + "\n" + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => WriteLog("[AppDomain] " + e.ExceptionObject);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var cmd = Environment.GetCommandLineArgs();
        AppSettings.Load();
        if (cmd.Length >= 2 && cmd[1] == "--selftest")
        {
            try
            {
                var w = new MainWindow();
                Shell = w;
                w.Activate();
                w.RunSelfTest();
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selftest.log"), "FAIL " + ex); } catch { }
                Exit();
            }
            return;
        }

        try
        {
            _window = new MainWindow();
            Shell = _window;
            _window.Activate();
        }
        catch (Exception ex)
        {
            WriteLog("[OnLaunched] " + ex);
            throw;
        }
    }

    /// <summary>切换全屏 / 退出全屏，返回切换后的状态。全屏时覆盖整个屏幕（任务栏不显示）。</summary>
    public static bool ToggleFullScreen()
    {
        if (Shell == null) return false;
        try
        {
            var aw = Shell.AppWindow;
            if (IsFullScreen) aw.SetPresenter(AppWindowPresenterKind.Default);
            else aw.SetPresenter(AppWindowPresenterKind.FullScreen);
            IsFullScreen = !IsFullScreen;
        }
        catch (Exception ex)
        {
            WriteLog("[FullScreen] " + ex.Message);
        }
        return IsFullScreen;
    }

    private static void WriteLog(string text)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {text}\n\n"); } catch { }
    }
}
