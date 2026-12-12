using Avalonia;
using Avalonia.Controls;
using SPainter.App.Services;

namespace SPainter.App.Controls;

/// <summary>
/// The standard section of a panel or dialog: divider line, header with chevron, content that collapses. What the user
/// closed stays closed (state.json, keyed by <see cref="StateKey"/> or the title). Template in Theme/Controls.axaml.
/// </summary>
public class Section : Expander
{
    protected override Type StyleKeyOverride => typeof(Section);

    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<Section, string?>(nameof(Title));
    /// <summary>Only needed when two places have the same title or the title changes.</summary>
    public static readonly StyledProperty<string?> StateKeyProperty = AvaloniaProperty.Register<Section, string?>(nameof(StateKey));
    /// <summary>Closed until the user opens it once.</summary>
    public static readonly StyledProperty<bool> DefaultCollapsedProperty = AvaloniaProperty.Register<Section, bool>(nameof(DefaultCollapsed));
    public static readonly DirectProperty<Section, string?> ShownTitleProperty = AvaloniaProperty.RegisterDirect<Section, string?>(nameof(ShownTitle), s => s._shown);

    string? _shown;
    bool _restoring;

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? StateKey { get => GetValue(StateKeyProperty); set => SetValue(StateKeyProperty, value); }
    public string? ShownTitle => _shown;
    public bool DefaultCollapsed { get => GetValue(DefaultCollapsedProperty); set => SetValue(DefaultCollapsedProperty, value); }
    string Key => StateKey ?? Title ?? "";
    // Only the exception to the default is stored.
    string StoredKey => DefaultCollapsed ? "open:" + Key : Key;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty) SetAndRaise(ShownTitleProperty, ref _shown, Title?.ToUpperInvariant());
        if (change.Property == TitleProperty || change.Property == StateKeyProperty || change.Property == DefaultCollapsedProperty)
        {
            _restoring = true;
            IsExpanded = AppState.Current.Collapsed.Contains(StoredKey) == DefaultCollapsed;
            _restoring = false;
        }
        else if (change.Property == IsExpandedProperty && !_restoring && Key.Length > 0)
            AppState.Change(s => { if (IsExpanded == DefaultCollapsed) s.Collapsed.Add(StoredKey); else s.Collapsed.Remove(StoredKey); });
    }
}
