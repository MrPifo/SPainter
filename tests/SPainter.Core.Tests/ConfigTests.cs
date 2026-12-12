using SPainter.Core.Config;
using Xunit;

namespace SPainter.Core.Tests;

public class ConfigTests
{
    static readonly string[] Files = ["limits.toml", "behavior.toml", "theme.toml", "style.toml", "shortcuts.toml"];

    [Fact]
    public void AllFiles_Load()
    {
        Assert.True(AppConfig.Limits.Paint.TileSize > 0);
        Assert.True(AppConfig.Behavior.Camera.OrbitSpeed > 0);
        Assert.NotEmpty(AppConfig.Theme.Colors);
        Assert.True(AppConfig.Style.Font.Body > 0);
        Assert.NotEmpty(AppConfig.Shortcuts.Keys);
    }
    /// <summary>Numbers explain themselves in the file: every number key has a comment. Colors and spacings explain by name or file head.</summary>
    [Fact]
    public void Numbers_HaveComments()
    {
        var missing = (from f in Files
                       from line in TomlConfig.Read(f).Split('\n')
                       let parts = line.Split('=', 2)
                       where parts.Length == 2 && !line.StartsWith('#') && double.TryParse(parts[1].Split('#')[0], System.Globalization.CultureInfo.InvariantCulture, out _) && !parts[1].Contains('#')
                       select $"{f}: {line.Trim()}").ToList();
        Assert.True(missing.Count == 0, "Numbers without a comment: " + string.Join(", ", missing));
    }
    [Theory]
    [InlineData("tile-size = 65\nmax-dabs = 4096", "power of two")]
    [InlineData("tile-size = 8\nmax-dabs = 4096", "from 16 to 256")]
    [InlineData("tile-size = 64", "max-dabs is missing")]
    [InlineData("tile-size = 64\nmax-dabs = 4096\ntypo = 1", "unknown key 'typo'")]
    public void WrongValues_NameTheProblem(string body, string message)
    {
        var error = Assert.Throws<FormatException>(() => TomlConfig.Parse<OnlyPaint>("test.toml", "[paint]\n" + body));
        Assert.Contains(message, error.Message);
        Assert.Contains("test.toml", error.Message);
    }
    public sealed class OnlyPaint
    {
        public PaintLimits Paint { get; set; } = null!;
    }
}
