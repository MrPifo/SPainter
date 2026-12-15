using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SPainter.Application.Library;

namespace SPainter.App.Services;

/// <summary>Text as a decal: white letters on transparent, so the object color tints them.</summary>
public static class TextStamp
{
    const double FontSize = 160, Padding = 12;

    /// <summary>Renders the text into the decal cache. Returns the image and its height divided by its width.</summary>
    public static (string File, float Stretch) Render(string text)
    {
        var type = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Black);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, type, FontSize, Brushes.White);
        var size = new PixelSize((int)Math.Clamp(Math.Ceiling(formatted.Width + Padding * 2), 8, 4096), (int)Math.Clamp(Math.Ceiling(formatted.Height + Padding * 2), 8, 4096));
        var folder = Path.Combine(LibraryPaths.Root, "TextStamps");
        var file = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16] + ".png");
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(folder);
            using var bitmap = new RenderTargetBitmap(size);
            using (var context = bitmap.CreateDrawingContext()) context.DrawText(formatted, new Point(Padding, Padding));
#pragma warning disable CS0618 // PNG defaults are fine here
            bitmap.Save(file);
#pragma warning restore CS0618
        }
        return (file, (float)size.Height / size.Width);
    }
}
