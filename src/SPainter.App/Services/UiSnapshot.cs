using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SPainter.App.Controls;

namespace SPainter.App.Services;

/// <summary>
/// Test hook (SPAINTER_SNAPSHOT=folder): saves the main window as window.png, opens the first color picker and saves
/// it as colorpicker.png. For checking UI without a person at the screen.
/// </summary>
static class UiSnapshot
{
    public static async Task RunAsync(Window window, string folder)
    {
        Directory.CreateDirectory(folder);
        await Task.Delay(4000);
        Save(window, Path.Combine(folder, "window.png"));
        if (Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT_RECENT") == "1")
        {
            // Fills File > Open Recent like the menu does when it opens (this crashed once with an XAML placeholder item).
            var fill = window.GetType().GetMethod("OnRecentOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            fill.Invoke(window, [null, new Avalonia.Interactivity.RoutedEventArgs()]);
            fill.Invoke(window, [null, new Avalonia.Interactivity.RoutedEventArgs()]); // twice: the second call must replace, not fail
            var menu = window.FindControl<MenuItem>("RecentMenu")!;
            File.WriteAllText(Path.Combine(folder, "recent.txt"), string.Join("\n", menu.Items.OfType<MenuItem>().Select(m => m.Header)));
            return;
        }
        if (Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT_BAKE") == "2")
        {
            // A long bake (1024 rays): the lock overlay with the progress card must be visible in the middle of it.
            var b = AppServices.Session.Project.Bake;
            AppServices.Session.Bus.Execute(SPainter.Core.Commands.LayerCommands.SetBake(b, b.Values with { AoSamples = 1024, Smooth = 2 }));
            AppServices.Gpu?.StartBake(AppServices.Session.Project);
            await Task.Delay(250);
            Save(window, Path.Combine(folder, "baking.png"));
            await Task.Delay(15000);
            Save(window, Path.Combine(folder, "after.png"));
            return;
        }
        if (Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT_BAKE") == "1")
        {
            Dialogs.BakePanel.ShowFor(window, AppServices.Session.Project.Bake);
            await Task.Delay(1500);
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime l && l.Windows.OfType<Dialogs.BakePanel>().FirstOrDefault() is { } panel)
                Save(panel, Path.Combine(folder, "bakepanel.png"));
            return;
        }
        if (window.GetVisualDescendants().OfType<ColorField>().FirstOrDefault(f => f.IsEffectivelyVisible) is { } field && field.OpenPicker() is { } picker)
        {
            await Task.Delay(800);
            if (TopLevel.GetTopLevel(picker) is not Visual popup) return;
            Save(popup, Path.Combine(folder, "colorpicker.png"));
        }
    }

    static void Save(Visual v, string file)
    {
        var size = v.Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return;
        using var bmp = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height));
        bmp.Render(v);
#pragma warning disable CS0618 // PNG defaults are fine for a test snapshot
        bmp.Save(file);
#pragma warning restore CS0618
    }
}
