using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.App.Controls;
using SPainter.Application;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.App.ViewModels;

/// <summary>One row of the properties panel. Rows read the document in <see cref="Sync"/> and write only through commands.</summary>
public abstract partial class PropertyRowViewModel : ObservableObject
{
    protected bool Syncing;
    public virtual void Sync() { }
}

/// <summary>Slider rows: a drag becomes one undo step.</summary>
public interface IDragEdit
{
    void BeginDrag();
    void EndDrag();
}

public sealed class SectionViewModel(string title, HeaderKind kind = HeaderKind.Section, bool collapsed = false) : PropertyRowViewModel
{
    /// <summary>Closed until the user opens it.</summary>
    public bool StartsCollapsed { get; } = collapsed;
    public string Title { get; } = title;
    public HeaderKind Kind { get; } = kind;
}

/// <summary>One collapsible section of the properties panel.</summary>
public sealed class PropertyGroupViewModel(string title, IReadOnlyList<PropertyRowViewModel> rows, bool collapsed = false)
{
    public bool StartsCollapsed { get; } = collapsed;
    public string Title { get; } = title;
    public string Key => "properties." + Title;
    public IReadOnlyList<PropertyRowViewModel> Rows { get; } = rows;
}

/// <summary>Number row bound to any getter and command factory (layer opacity, mask opacity, schema floats).</summary>
public sealed partial class NumberViewModel : PropertyRowViewModel, IDragEdit
{
    readonly Func<double> _get;
    readonly Func<double, ICommand> _set;
    readonly EditorSession _session;
    public string Label { get; }
    public string Description { get; }
    public double Min { get; }
    public double Max { get; }
    public bool IsInteger { get; }
    [ObservableProperty] public partial double Value { get; set; }

    public NumberViewModel(EditorSession session, string label, string description, double min, double max, Func<double> get, Func<double, ICommand> set, bool isInteger = false)
    {
        _session = session; _get = get; _set = set;
        Label = label; Description = description; Min = min; Max = max; IsInteger = isInteger;
        Sync();
    }

    public static NumberViewModel ForParameter(EditorSession s, IParameterOwner owner, ParameterDescriptor d)
    {
        var isInt = d.Type is ParameterType.Int or ParameterType.Seed;
        return new(s, d.Label, d.Description, d.Min ?? 0, d.Max ?? 1,
            () => isInt ? owner.Parameters.Get<int>(d.Id) : owner.Parameters.GetFloat(d.Id),
            v => new SetParameterCommand(owner, d.Id, isInt ? (object)(int)Math.Round(v) : (float)v), isInt);
    }

    public override void Sync() { Syncing = true; Value = _get(); Syncing = false; }

    partial void OnValueChanged(double value)
    {
        if (Syncing) return;
        if (IsInteger && Math.Abs(value - Math.Round(value)) > 1e-9) { Value = Math.Round(value); return; }
        if (Math.Abs(value - _get()) > 1e-6) _session.Bus.Execute(_set(value));
    }

    public void BeginDrag() => _session.Bus.BeginInteraction($"Set {Label}");
    public void EndDrag() => _session.Bus.EndInteraction();
}

public sealed partial class ColorViewModel : PropertyRowViewModel, IDragEdit
{
    readonly IParameterOwner _owner;
    readonly ParameterDescriptor _d;
    readonly EditorSession _session;
    public string Label => _d.Label;
    public string Description => _d.Description;
    [ObservableProperty] public partial string Hex { get; set; } = "";
    [ObservableProperty] public partial Avalonia.Media.Color Swatch { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }

    public ColorViewModel(EditorSession session, IParameterOwner owner, ParameterDescriptor d)
    {
        _owner = owner; _d = d; _session = session;
        Sync();
    }

    public void BeginDrag() => _session.Bus.BeginInteraction($"Set {Label}");
    public void EndDrag() => _session.Bus.EndInteraction();
    public override void Sync()
    {
        Syncing = true;
        var c = _owner.Parameters.GetColor(_d.Id);
        Hex = c.ToSrgbHex();
        Swatch = Avalonia.Media.Color.Parse(Hex.Length == 7 ? Hex : Hex[..7]);
        Error = null;
        Syncing = false;
    }

    partial void OnHexChanged(string value)
    {
        if (Syncing) return;
        try
        {
            var c = ColorRgba.FromSrgbHex(value);
            Error = null;
            if (c != _owner.Parameters.GetColor(_d.Id)) _session.Bus.Execute(new SetParameterCommand(_owner, _d.Id, c));
        }
        catch (FormatException e) { Error = e.Message; }
    }
}

public sealed partial class ToggleViewModel : PropertyRowViewModel
{
    readonly Func<bool> _get;
    readonly Func<bool, ICommand> _set;
    readonly EditorSession _session;
    public string Label { get; }
    public string Description { get; }
    [ObservableProperty] public partial bool IsOn { get; set; }

    public ToggleViewModel(EditorSession session, string label, string description, Func<bool> get, Func<bool, ICommand> set)
    {
        _session = session; _get = get; _set = set; Label = label; Description = description;
        Sync();
    }

    public static ToggleViewModel ForParameter(EditorSession s, IParameterOwner owner, ParameterDescriptor d) =>
        new(s, d.Label, d.Description, () => owner.Parameters.Get<bool>(d.Id), v => new SetParameterCommand(owner, d.Id, v));

    public override void Sync() { Syncing = true; IsOn = _get(); Syncing = false; }
    partial void OnIsOnChanged(bool value) { if (!Syncing && value != _get()) _session.Bus.Execute(_set(value)); }
}

/// <summary>Several on/off switches in one row (the channels a fill layer writes).</summary>
public sealed class ToggleGroupViewModel(string label, IReadOnlyList<ToggleViewModel> toggles) : PropertyRowViewModel
{
    public string Label { get; } = label;
    public IReadOnlyList<ToggleViewModel> Toggles { get; } = toggles;
    public override void Sync() { foreach (var t in Toggles) t.Sync(); }
}

public sealed partial class ChoiceViewModel : PropertyRowViewModel
{
    readonly Func<string> _get;
    readonly Func<string, ICommand> _set;
    readonly EditorSession _session;
    public string Label { get; }
    public string Description { get; }
    public IReadOnlyList<string> Options { get; }
    [ObservableProperty] public partial string? Selected { get; set; }

    public ChoiceViewModel(EditorSession session, string label, string description, IReadOnlyList<string> options, Func<string> get, Func<string, ICommand> set)
    {
        _session = session; _get = get; _set = set; Label = label; Description = description; Options = options;
        Sync();
    }

    public static ChoiceViewModel ForParameter(EditorSession s, IParameterOwner owner, ParameterDescriptor d) =>
        new(s, d.Label, d.Description, d.EnumValues, () => owner.Parameters.Get<string>(d.Id), v => new SetParameterCommand(owner, d.Id, v));

    public static ChoiceViewModel ForEnum<T>(EditorSession s, string label, string description, Func<T> get, Func<T, ICommand> set) where T : struct, Enum =>
        new(s, label, description, Enum.GetNames<T>(), () => get().ToString(), v => set(Enum.Parse<T>(v)));

    public override void Sync() { Syncing = true; Selected = _get(); Syncing = false; }
    partial void OnSelectedChanged(string? value) { if (!Syncing && value != null && value != _get()) _session.Bus.Execute(_set(value)); }
}

/// <summary>Header of one mask effect: on/off, name, remove.</summary>
public sealed partial class MaskHeaderViewModel : PropertyRowViewModel
{
    readonly EditorSession _session;
    public MaskEffect Mask { get; }
    public string Title => Mask.Name;
    public string Detail => Mask.Type.Kind == MaskKind.Filter ? "Filter" : "Generator";
    [ObservableProperty] public partial bool IsOn { get; set; }

    public MaskHeaderViewModel(EditorSession session, MaskEffect mask)
    {
        _session = session; Mask = mask;
        Sync();
    }

    public override void Sync() { Syncing = true; IsOn = Mask.Visible; Syncing = false; }
    partial void OnIsOnChanged(bool value) { if (!Syncing && value != Mask.Visible) _session.Bus.Execute(LayerCommands.SetMaskVisible(Mask, value)); }

    [RelayCommand] void Remove() => _session.Bus.Execute(new RemoveMaskCommand(Mask));

    /// <summary>Paint masks: makes the brush paint into this mask.</summary>
    public bool IsPaintable => Mask.Type.TypeId == "sp.mask.paint";
    [RelayCommand] void Select() { _session.SelectMask(Mask); Services.AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Paint; }
}

/// <summary>The mask field: chooses the generator of a layer.</summary>
public sealed partial class GeneratorViewModel : PropertyRowViewModel
{
    readonly EditorSession _session;
    readonly Layer _layer;
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Detail { get; set; } = "";
    [ObservableProperty] public partial string Icon { get; set; } = "";
    [ObservableProperty] public partial Avalonia.Media.IImage? Preview { get; set; }
    public bool IsPaintable => _layer.Generator?.Type.Category == MaskCategory.Paint;

    public GeneratorViewModel(EditorSession session, Layer layer)
    {
        _session = session; _layer = layer;
        Sync();
    }

    public override void Sync()
    {
        var mask = _layer.Generator;
        Title = mask?.Name ?? "No generator";
        Detail = mask == null ? "Click to choose" : MaskPickerPanel.CategoryName(mask.Type.Category);
        Icon = MaskPickerPanel.IconFor(mask?.Type);
        Preview = mask == null ? null : Services.MaskPreviews.Get(mask.Type, mask.Parameters);
    }

    [RelayCommand] void Pick(MaskType? type) => SetGenerator(_session, _layer, type);
    [RelayCommand]
    void Paint()
    {
        if (_layer.Generator is not { } mask) return;
        _session.SelectMask(mask);
        Services.AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Paint;
    }

    public static void SetGenerator(EditorSession session, Layer layer, MaskType? type)
    {
        if (type != null && layer.Generator?.Type == type) return;
        var selected = session.ActiveMask != null && session.ActiveMask == layer.Generator;
        var mask = type == null ? null : MaskEffect.Create(type.TypeId);
        session.Bus.Execute(new SetGeneratorCommand(layer, mask));
        if (selected && mask != null) session.SelectMask(mask);
    }
}

/// <summary>The breakup field: chooses the generator that shapes the breakup of a mask effect.</summary>
public sealed partial class BreakupViewModel : PropertyRowViewModel
{
    readonly EditorSession _session;
    readonly MaskEffect _effect;
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Detail { get; set; } = "";
    [ObservableProperty] public partial string Icon { get; set; } = "";
    [ObservableProperty] public partial Avalonia.Media.IImage? Preview { get; set; }

    public BreakupViewModel(EditorSession session, MaskEffect effect)
    {
        _session = session; _effect = effect;
        Sync();
    }

    public override void Sync()
    {
        var breakup = _effect.Breakup;
        Title = breakup?.Name ?? "No breakup";
        Detail = breakup == null ? "Click to choose" : MaskPickerPanel.CategoryName(breakup.Type.Category);
        Icon = MaskPickerPanel.IconFor(breakup?.Type);
        Preview = breakup == null ? null : Services.MaskPreviews.Get(breakup.Type, breakup.Parameters);
    }

    [RelayCommand]
    void Pick(MaskType? type)
    {
        if (_effect.Breakup?.Type == type) return;
        using var _ = _session.Bus.BeginGroup("Set Breakup");
        _session.Bus.Execute(new SetBreakupCommand(_effect, type == null ? null : MaskEffect.Create(type.TypeId)));
        // A new breakup without strength would be invisible.
        if (type != null && _effect.Parameters.GetFloat(MaskTypes.Breakup) <= 0) _session.Bus.Execute(new SetParameterCommand(_effect, MaskTypes.Breakup, 1f));
    }
}

/// <summary>Adds a generator or filter on top of the mask stack.</summary>
public sealed partial class AddEffectViewModel(EditorSession session, Layer layer) : PropertyRowViewModel
{
    [RelayCommand]
    void Pick(MaskType? type)
    {
        if (type != null) session.Bus.Execute(new AddMaskCommand(layer, MaskEffect.Create(type.TypeId)));
    }
}

/// <summary>Image file parameter (fill maps, image masks).</summary>
public sealed partial class TextureViewModel : PropertyRowViewModel
{
    readonly IParameterOwner _owner;
    readonly ParameterDescriptor _d;
    readonly EditorSession _session;
    public string Label => _d.Label;
    public string Description => _d.Description;
    [ObservableProperty] public partial string? Path { get; set; }

    public TextureViewModel(EditorSession session, IParameterOwner owner, ParameterDescriptor d)
    {
        _owner = owner; _d = d; _session = session;
        Sync();
    }

    public override void Sync() { Syncing = true; Path = _owner.Parameters.Get<string>(_d.Id); Syncing = false; }
    partial void OnPathChanged(string? value) { if (!Syncing && (value ?? "") != _owner.Parameters.Get<string>(_d.Id)) _session.Bus.Execute(new SetParameterCommand(_owner, _d.Id, value ?? "")); }
}
