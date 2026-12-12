using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using SPainter.App.Controls;
using Avalonia.Markup.Xaml;
using SPainter.App.Services;
using SPainter.App.ViewModels;
using SPainter.App.Views;

namespace SPainter.App;

public partial class App : Avalonia.Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ConfigResources.Apply(this);
        AccentTheme.Apply(null);
        FocusRelease.Install();
        // Flyouts and menus play the shared open animation (the ComboBox list and tooltips animate themselves).
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, e) =>
        {
            if (popup.Child is not Control child || child is ToolTip || child.Name == "PopupBorder") return;
            if (e.NewValue is true) DropdownMotion.Play(child);
            else DropdownMotion.Reset(child);
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        CrashHandler.InstallDispatcher();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { DataContext = new MainWindowViewModel(AppServices.Session) };
            desktop.MainWindow = window;
            // Double-clicked .spt (file association) or command line: open it.
            if (desktop.Args?.FirstOrDefault(a => a.EndsWith(".spt", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) is { } file)
                window.Opened += async (_, _) => await window.OpenFileAsync(file);
        }
        // Dev/test hook: load a mesh at startup (screenshots, automated checks).
        if (System.Environment.GetEnvironmentVariable("SPAINTER_MESH") is { Length: > 0 } mesh)
            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                await AppServices.Session.ImportMeshAsync(mesh);
                if (System.Environment.GetEnvironmentVariable("SPAINTER_DEMO") == "1") SPainter.Application.Demo.DemoStack.Apply(AppServices.Session);
                if (System.Environment.GetEnvironmentVariable("SPAINTER_EXPORT") is { Length: > 0 } folder)
                {
                    await Task.Delay(3000); // let the viewport create the GPU context
                    if (AppServices.Gpu is { } gpu)
                    {
                        var exporter = new SPainter.Export.Exporter(gpu.Engine, AppServices.Log<SPainter.Export.Exporter>());
                        await exporter.ExportAsync(AppServices.Session.Project, SPainter.Export.ExportTemplates.UnityUrpLit, folder);
                        await exporter.ExportAsync(AppServices.Session.Project, SPainter.Export.ExportTemplates.UnityUrpLit, folder); // second run: all unchanged
                    }
                }
            });
        base.OnFrameworkInitializationCompleted();
    }
}
