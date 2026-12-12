using System.Text;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace SPainter.App.Services;

/// <summary>Writes a crash report (exception, recent commands, GPU, recent log) to %LOCALAPPDATA%\SPainter\crashes. Nothing is uploaded.</summary>
public static class CrashHandler
{
    public static string CrashDir => Path.Combine(AppServices.DataDir, "crashes");

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "AppDomain");
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception, "Task"); e.SetObserved(); };
    }

    public static void InstallDispatcher() => Dispatcher.UIThread.UnhandledException += (_, e) =>
    {
        Write(e.Exception, "UI");
        e.Handled = false;
    };

    public static string? Write(Exception? ex, string source)
    {
        try
        {
            Directory.CreateDirectory(CrashDir);
            var path = Path.Combine(CrashDir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            var sb = new StringBuilder();
            sb.AppendLine($"SPainter {typeof(CrashHandler).Assembly.GetName().Version} crash ({source}) at {DateTime.Now:O}");
            sb.AppendLine($"OS: {System.Environment.OSVersion}, .NET {System.Environment.Version}");
            sb.AppendLine($"GPU: {AppServices.Gpu?.Device.AdapterName ?? "not created"}");
            sb.AppendLine().AppendLine("Exception:").AppendLine(ex?.ToString() ?? "(none)");
            sb.AppendLine().AppendLine("Recent commands:");
            try { foreach (var j in AppServices.Session?.Bus.Journal ?? []) sb.AppendLine("  " + j); } catch { }
            sb.AppendLine().AppendLine("Recent log:");
            try { foreach (var l in AppServices.UiLog.Entries.Take(50)) sb.AppendLine("  " + l); } catch { }
            File.WriteAllText(path, sb.ToString());
            AppServices.Logging?.CreateLogger("Crash").LogCritical(ex, "Crash report written to {Path}", path);
            return path;
        }
        catch { return null; }
    }
}
