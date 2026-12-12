using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SPainter.Core.Config;

namespace SPainter.App.Services;

/// <summary>Publishes theme.toml and style.toml as application resources; XAML reads them through DynamicResource.</summary>
public static class ConfigResources
{
    public static void Apply(Avalonia.Application app)
    {
        var theme = AppConfig.Theme;
        foreach (var (name, hex) in theme.Colors)
        {
            var color = Color.Parse(hex);
            app.Resources[name + "Color"] = color;
            app.Resources[name + "Brush"] = new SolidColorBrush(color);
        }
        foreach (var (name, value) in theme.Shadow) app.Resources[name] = BoxShadows.Parse(value);
        foreach (var (name, value) in theme.Font) app.Resources[name] = new FontFamily(value);

        var style = AppConfig.Style;
        foreach (var (section, prefix, convert) in new (object, string, Func<object, object>)[]
        {
            (style.Font, "Font", v => v),
            (style.Size, "Size", v => v),
            (style.Radius, "Radius", v => new CornerRadius((double)v)),
            (style.Space, "Space", v => Thickness.Parse((string)v)),
            (style.Motion, "Motion", v => TimeSpan.FromMilliseconds((int)v)),
        })
            foreach (var property in section.GetType().GetProperties())
                app.Resources[prefix + property.Name] = convert(property.GetValue(section)!);
        // Column widths need their own type.
        app.Resources["ColumnLabel"] = new GridLength(style.Size.LabelColumn);
        app.Resources["ColumnValue"] = new GridLength(style.Size.ValueColumn);
    }
}
