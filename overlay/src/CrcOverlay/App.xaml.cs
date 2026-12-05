using System.Windows;

namespace CrcOverlay;

/// <summary>
/// Command line:
///   CrcOverlay.exe                         follow %LOCALAPPDATA%\CRC\Logs\AFV.log
///   CrcOverlay.exe --log &lt;path&gt;           follow a different file
///   CrcOverlay.exe --replay &lt;path&gt; [--speed N]
///                                          replay a saved log excerpt (testing)
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? Arg(string name)
        {
            int i = Array.FindIndex(e.Args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }

        var settings = Settings.Load();
        var options = new StartupOptions(
            LogPath: Arg("--log") ?? settings.LogPath ?? Settings.DefaultLogPath,
            ReplayPath: Arg("--replay"),
            ReplaySpeed: double.TryParse(Arg("--speed"), out var s) && s > 0 ? s : 1.0);

        MainWindow = new MainWindow(settings, options);
        MainWindow.Show();
    }
}

public sealed record StartupOptions(string LogPath, string? ReplayPath, double ReplaySpeed);
