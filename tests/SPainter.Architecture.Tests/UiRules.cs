using System.Text.RegularExpressions;
using Xunit;

namespace SPainter.Architecture.Tests;

/// <summary>
/// Enforces the UI standard (docs/ui-standard.md): views compose shared controls and tokens only.
/// Colors live in config/theme.toml, looks live in Theme/Styles.axaml and Theme/Controls.axaml.
/// </summary>
public partial class UiRules
{
    static readonly string AppDir = Path.Combine(RepoRoot(), "src", "SPainter.App");

    /// <summary>Repo root above the test output, or above this source file (output outside the repo).</summary>
    static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(source) ?? "" })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "SPainter.slnx"))) return d.FullName;
        throw new InvalidOperationException("SPainter.slnx not found above the test folder.");
    }

    static IEnumerable<string> ViewFiles() => new[] { "Views", "Dialogs" }.Select(d => Path.Combine(AppDir, d)).Where(Directory.Exists)
        .SelectMany(d => Directory.EnumerateFiles(d, "*.axaml", SearchOption.AllDirectories));

    static void AssertNone(IEnumerable<string> files, Regex rule, string message)
    {
        var hits = (from f in files
                    let lines = File.ReadAllLines(f)
                    from i in Enumerable.Range(0, lines.Length)
                    where !lines[i].TrimStart().StartsWith("<!--") && rule.IsMatch(lines[i])
                    select $"{Path.GetRelativePath(AppDir, f)}:{i + 1}: {lines[i].Trim()}").ToList();
        Assert.True(hits.Count == 0, message + Environment.NewLine + string.Join(Environment.NewLine, hits));
    }

    [GeneratedRegex(@"=""#[0-9A-Fa-f]{3,8}""|>#[0-9A-Fa-f]{3,8}<")] private static partial Regex HexColor();
    [GeneratedRegex(@"<(Button|ToggleButton|RepeatButton|SplitButton|DropDownButton|ComboBox|ToggleSwitch)[\s/>]")] private static partial Regex RawControl();
    [GeneratedRegex(@"<(Style|Styles|ControlTheme)[\s>]|\.(Styles|Resources)>")] private static partial Regex LocalStyle();
    [GeneratedRegex(@"\s(FontFamily|CornerRadius|BoxShadow)=")] private static partial Regex LocalLook();

    [Fact]
    public void Views_UseTokens_NotColorCodes() =>
        AssertNone(ViewFiles(), HexColor(), "Color codes in views. Use a {DynamicResource ...} key from config/theme.toml:");

    [Fact]
    public void Views_UseSharedControls() =>
        AssertNone(ViewFiles(), RawControl(), "Raw controls in views. Use AccentButton (also for toggles) or AccentComboBox:");

    [Fact]
    public void Views_DefineNoOwnStyles() =>
        AssertNone(ViewFiles(), LocalStyle(), "Local styles or resources in views. Put looks into Theme/Styles.axaml or Theme/Controls.axaml:");

    [Fact]
    public void Views_SetNoLookProperties() =>
        AssertNone(ViewFiles(), LocalLook(), "Look properties set in views. Use a style class (for example mono, overlayCard) or a shared control:");

    [Fact]
    public void ThemeStyles_UseOnlyTokens() =>
        AssertNone(Directory.EnumerateFiles(Path.Combine(AppDir, "Theme"), "*.axaml"), HexColor(),
            "Color codes in theme styles. Add a token to config/theme.toml and reference it:");

    [GeneratedRegex(@"Color\.(Parse\(""#|FromRgb\(0x|FromArgb\(0x[0-9A-F]+, *0x)")] private static partial Regex CodeColor();
    [GeneratedRegex(@"\{DynamicResource (\w+?)(Color|Brush)\}")] private static partial Regex ColorKey();

    [Fact]
    public void Controls_HaveNoFixedColors() =>
        AssertNone(Directory.EnumerateFiles(Path.Combine(AppDir, "Controls"), "*.cs"), CodeColor(), "Fixed colors in controls. Add them to config/theme.toml:");

    [Fact]
    public void ColorKeys_ExistInTheme()
    {
        var theme = SPainter.Core.Config.AppConfig.Theme.Colors.Select(c => c.Key).ToHashSet();
        var missing = new[] { "Theme", "Views", "Dialogs" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(AppDir, d), "*.axaml"))
            .SelectMany(f => ColorKey().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Where(k => !k.StartsWith("ComboBox") && !theme.Contains(k)).Distinct().ToList();
        Assert.True(missing.Count == 0, "Color keys missing in config/theme.toml: " + string.Join(", ", missing));
    }
}
