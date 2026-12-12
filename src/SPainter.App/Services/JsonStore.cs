using SPainter.Core.Config;
using System.Text.Json;
using Avalonia.Threading;

namespace SPainter.App.Services;

/// <summary>
/// Small settings file in %LOCALAPPDATA%\SPainter: loaded once, saved 500 ms after the last change
/// (sliders and window moves fire often). Broken or missing files give defaults.
/// </summary>
public sealed class JsonStore<T> where T : class, new()
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    readonly string _file;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(AppConfig.Behavior.App.SaveDelayMs) };
    T? _value;

    public JsonStore(string fileName)
    {
        _file = Path.Combine(AppServices.DataDir, fileName);
        _timer.Tick += (_, _) => Save();
    }

    public T Value
    {
        get
        {
            if (_value != null) return _value;
            try { _value = File.Exists(_file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(_file)) : null; }
            catch (Exception) { _value = null; }
            return _value ??= new T();
        }
    }

    public void Change(Action<T> change)
    {
        change(Value);
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Writes now (app closing).</summary>
    public void Save()
    {
        _timer.Stop();
        try { File.WriteAllText(_file, JsonSerializer.Serialize(Value, Options)); }
        catch (Exception) { /* not critical: the next change tries again */ }
    }
}
