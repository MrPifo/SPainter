using System.Globalization;
using System.Reflection;
using System.Text;
using Tomlyn;
using Tomlyn.Model;

namespace SPainter.Core.Config;

[AttributeUsage(AttributeTargets.Property)]
public sealed class InAttribute(double min, double max) : Attribute
{
    public double Min { get; } = min;
    public double Max { get; } = max;
    public bool PowerOfTwo { get; init; }
}
/// <summary>
/// Reads config/*.toml: from the repository folder in development, else the copy built into the assembly.
/// Every key is checked against its property (kebab-case name, range), so a typo names file, key and what is allowed.
/// </summary>
public static class TomlConfig
{
    public static string Read(string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SPainter.slnx")) && File.Exists(Path.Combine(d.FullName, "config", file)))
                return File.ReadAllText(Path.Combine(d.FullName, "config", file));
        using var stream = typeof(TomlConfig).Assembly.GetManifestResourceStream("config/" + file)
            ?? throw new FileNotFoundException($"Built-in config '{file}' not found.");
        return new StreamReader(stream).ReadToEnd();
    }
    public static T Load<T>(string file) where T : new() => Parse<T>(file, Read(file));
    /// <summary>Each property of <typeparamref name="T"/> is one [section]: a class with typed keys, or a dictionary with free keys.</summary>
    public static T Parse<T>(string file, string text) where T : new()
    {
        var doc = TomlSerializer.Deserialize<TomlTable>(text) ?? throw new FormatException($"{file}: empty.");
        var result = new T();
        var sections = typeof(T).GetProperties().Where(p => p.CanWrite).ToDictionary(p => Kebab(p.Name));
        if (doc.Keys.FirstOrDefault(k => !sections.ContainsKey(k)) is { } extra)
            throw new FormatException($"{file}: unknown section [{extra}]. Allowed: {string.Join(", ", sections.Keys)}.");
        foreach (var (name, property) in sections)
        {
            if (!doc.TryGetValue(name, out var raw) || raw is not TomlTable table) throw new FormatException($"{file}: section [{name}] is missing.");
            if (property.PropertyType == typeof(Dictionary<string, string>))
                property.SetValue(result, table.ToDictionary(kv => kv.Key, kv => kv.Value as string ?? throw new FormatException($"{file} [{name}] {kv.Key}: must be a text in quotes.")));
            else
                property.SetValue(result, Section(file, name, table, property.PropertyType));
        }
        return result;
    }
    static object Section(string file, string section, TomlTable table, Type type)
    {
        var target = Activator.CreateInstance(type)!;
        var keys = type.GetProperties().ToDictionary(p => Kebab(p.Name));
        if (table.Keys.FirstOrDefault(k => !keys.ContainsKey(k)) is { } extra)
            throw new FormatException($"{file} [{section}]: unknown key '{extra}'. Allowed: {string.Join(", ", keys.Keys)}.");
        foreach (var (key, property) in keys)
        {
            var at = $"{file} [{section}] {key}";
            if (!table.TryGetValue(key, out var raw)) throw new FormatException($"{at} is missing.");
            if (property.PropertyType == typeof(string)) { property.SetValue(target, raw as string ?? throw new FormatException($"{at}: must be a text in quotes.")); continue; }
            var range = property.GetCustomAttribute<InAttribute>() ?? throw new InvalidOperationException($"{type.Name}.{property.Name} has no [In] range.");
            var allowed = string.Create(CultureInfo.InvariantCulture, $"{(range.PowerOfTwo ? "a power of two " : "")}from {range.Min} to {range.Max}");
            var whole = property.PropertyType == typeof(int);
            if (raw is not long and not double || whole && raw is double) throw new FormatException($"{at}: must be a {(whole ? "whole number" : "number")}, {allowed}.");
            var value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            if (value < range.Min || value > range.Max || range.PowerOfTwo && ((long)value & ((long)value - 1)) != 0)
                throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"{at} = {value}: must be {allowed}."));
            property.SetValue(target, Convert.ChangeType(value, property.PropertyType, CultureInfo.InvariantCulture));
        }
        return target;
    }
    public static string Kebab(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsUpper(c) && text.Length > 0) text.Append('-');
            text.Append(char.ToLowerInvariant(c));
        }
        return text.ToString();
    }
}
