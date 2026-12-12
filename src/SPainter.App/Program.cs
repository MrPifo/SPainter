using Avalonia;
using SPainter.App.Services;

namespace SPainter.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Must run first: handles install/update/uninstall hooks of the Velopack installer.
        // On Windows the hooks also register/unregister .spt for the user.
        var velopack = Velopack.VelopackApp.Build();
        if (OperatingSystem.IsWindows()) velopack = WithFileHooks(velopack);
        velopack.Run();
        // English UI: invariant number formatting everywhere (0.5, not 0,5)
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        AppServices.Init();
        CrashHandler.Install();
        try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        catch (Exception e) { CrashHandler.Write(e, "Main"); throw; }
        finally { AppServices.Shutdown(); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static Velopack.VelopackApp WithFileHooks(Velopack.VelopackApp app) => app
        .OnAfterInstallFastCallback(_ => FileAssociation.Register(Environment.ProcessPath!))
        .OnAfterUpdateFastCallback(_ => FileAssociation.Register(Environment.ProcessPath!))
        .OnBeforeUninstallFastCallback(_ => FileAssociation.Unregister());

    /// <summary>ANGLE (D3D11) compositor: the viewport bridge imports keyed-mutex D3D11 textures (Spike S1).</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.AngleEgl] })
        .WithInterFont()
        .LogToTrace();
}
