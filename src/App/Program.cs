using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace AssemblyDesk;

public sealed class DeskApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var planner = new Planner();
            var window = new PlannerWindow(planner);
            planner.Finished += () =>
            {
                if (OperatingSystem.IsWindows() && GameScreen.RobloxInFront) window.Activate();
            };
            window.Closing += (_, _) => planner.Stop();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    // The text reader needs Microsoft's C++ runtime. Versions before 14.40
    // can crash it, so treat those as missing.
    private static bool RuntimeReady()
    {
        var ok = new[] { "msvcp140.dll", "msvcp140_1.dll", "vcruntime140.dll", "vcruntime140_1.dll" }.All(name =>
        {
            var path = Path.Combine(Environment.SystemDirectory, name);
            if (!File.Exists(path)) return false;
            var v = FileVersionInfo.GetVersionInfo(path);
            return v.FileMajorPart > 14 || (v.FileMajorPart == 14 && v.FileMinorPart >= 40);
        });
        if (ok) return true;
        const string text = "Assembly Desk needs the current Microsoft Visual C++ Redistributable (x64), a free download from Microsoft.\n\n" +
            "Download it now? Install it, then open Assembly Desk again.";
        if (Native.MessageBox(0, text, "Assembly Desk", 0x4 | 0x30) == 6)
            Process.Start(new ProcessStartInfo("https://aka.ms/vc14/vc_redist.x64.exe") { UseShellExecute = true });
        return false;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsWindows() && !RuntimeReady()) return;
        try
        {
            AppBuilder.Configure<DeskApp>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e) when (OperatingSystem.IsWindows())
        {
            Native.MessageBox(0, $"Assembly Desk could not continue.\n\n{e}", "Assembly Desk", 0x10);
        }
    }
}
