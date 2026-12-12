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
        await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT_DELAY"), out var ms) ? ms : 4000);
        if (Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT_TOOL") == "1") { AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Paint; await Task.Delay(500); }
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
            var view = window.GetVisualDescendants().OfType<Views.ViewportView>().First().FindControl<AccentComboBox>("ViewBox")!;
            window.KeyBindings.First(k => k.Gesture.Key == Avalonia.Input.Key.F2).Command.Execute(null); // Quick Bake, as the key would
            var log = new List<string>();
            for (var i = 0; i < 80; i++)
            {
                await Task.Delay(50);
                var engine = AppServices.Gpu?.Engine;
                log.Add($"{i * 50} ms: baking={engine?.IsBaking} map={engine?.CurrentMap} view={view.SelectedItem} [{string.Join(" ", engine?.MapProgress.Select(v => $"{v * 100:0}") ?? [])}]");
                if (i == 9) Save(window, Path.Combine(folder, "baking.png"));
            }
            File.WriteAllLines(Path.Combine(folder, "bake.txt"), log);
            Save(window, Path.Combine(folder, "after.png"));
            return;
        }
        if (Environment.GetEnvironmentVariable("SPAINTER_SNAPSHOT_SETTINGS") == "1")
        {
            var settings = new Dialogs.SettingsDialog();
            settings.Show(window);
            await Task.Delay(1000);
            Save(settings, Path.Combine(folder, "settings.png"));
            // Simulated input: record a combination, then click elsewhere while a second field listens.
            var fields = settings.GetVisualDescendants().OfType<ShortcutField>().ToList();
            var log = new List<string>();
            void Press(ShortcutField f, Avalonia.Input.Key key, Avalonia.Input.KeyModifiers mods) =>
                f.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = f });
            fields[2].StartListening();
            Press(fields[2], Avalonia.Input.Key.LWin, Avalonia.Input.KeyModifiers.Shift);
            log.Add($"after LWin: listening={fields[2].IsListening} content={fields[2].Content}");
            Press(fields[2], Avalonia.Input.Key.O, Avalonia.Input.KeyModifiers.Control);
            log.Add($"after Ctrl+O: listening={fields[2].IsListening} save={fields[2].Gesture} open={fields[1].Gesture}|");
            fields[3].StartListening();
            await Task.Delay(300);
            Save(settings, Path.Combine(folder, "listening.png"));
            var label = settings.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Undo");
            label.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(label, new Avalonia.Input.Pointer(1, Avalonia.Input.PointerType.Mouse, true), settings, default, 0,
                new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.LeftButtonPressed), Avalonia.Input.KeyModifiers.None));
            await Task.Delay(200);
            log.Add($"after click elsewhere: listening={fields[3].IsListening} focus={settings.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"} saveAs={fields[3].Gesture}");
            File.WriteAllLines(Path.Combine(folder, "keys.txt"), log);
            var section = settings.GetVisualDescendants().OfType<Section>().First();
            section.IsExpanded = false;
            await Task.Delay(300);
            Save(settings, Path.Combine(folder, "collapsed.png"));
            section.IsExpanded = true; // leave nothing collapsed behind
            await Task.Delay(800);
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
