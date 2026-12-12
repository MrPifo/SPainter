using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SPainter.Core.Config;

namespace SPainter.App.Controls;

/// <summary>
/// The mask field of a layer: preview and name of the generator, a click opens the <see cref="MaskPickerPanel"/>.
/// In Effect mode it is the "Add effect" button.
/// </summary>
public class MaskField : Button
{
    protected override Type StyleKeyOverride => typeof(Button);
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<MaskField, string?>(nameof(Title));
    public static readonly StyledProperty<string?> DetailProperty = AvaloniaProperty.Register<MaskField, string?>(nameof(Detail));
    public static readonly StyledProperty<IImage?> PreviewProperty = AvaloniaProperty.Register<MaskField, IImage?>(nameof(Preview));
    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<MaskField, string?>(nameof(Icon), "/Assets/icons/plus.svg");
    public static readonly StyledProperty<MaskPickerMode> ModeProperty = AvaloniaProperty.Register<MaskField, MaskPickerMode>(nameof(Mode));
    public static readonly StyledProperty<bool> AllowNoneProperty = AvaloniaProperty.Register<MaskField, bool>(nameof(AllowNone));
    /// <summary>Gets the chosen MaskType, null for "None".</summary>
    public static readonly StyledProperty<ICommand?> PickedProperty = AvaloniaProperty.Register<MaskField, ICommand?>(nameof(Picked));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Detail { get => GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public IImage? Preview { get => GetValue(PreviewProperty); set => SetValue(PreviewProperty, value); }
    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public MaskPickerMode Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public bool AllowNone { get => GetValue(AllowNoneProperty); set => SetValue(AllowNoneProperty, value); }
    public ICommand? Picked { get => GetValue(PickedProperty); set => SetValue(PickedProperty, value); }

    readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    readonly LucideIcon _icon = new() { Classes = { "maskIcon" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _detail = new() { Classes = { "muted" } };
    readonly Border _preview;

    public MaskField()
    {
        Classes.Add("maskField");
        _preview = new Border { Classes = { "maskPreview" }, Child = new Panel { Children = { _icon, _image } } };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { _title, _detail } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(text, 1);
        grid.Children.AddRange([_preview, text]);
        Content = grid;
        Refresh();
        Click += (_, _) => MaskPickerPanel.Show(this, Mode, AllowNone, type => Picked?.Execute(type));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_preview != null && (change.Property == TitleProperty || change.Property == DetailProperty || change.Property == PreviewProperty || change.Property == IconProperty || change.Property == ModeProperty)) Refresh();
    }

    void Refresh()
    {
        var size = Mode == MaskPickerMode.Effect ? AppConfig.Style.Size.RowEffect : AppConfig.Style.Size.MaskPreview;
        _preview.Width = _preview.Height = size;
        _title.Text = Title;
        _detail.Text = Detail;
        _detail.IsVisible = !string.IsNullOrEmpty(Detail);
        _image.Source = Preview;
        _icon.Path = Icon;
        _icon.IsVisible = Preview == null;
    }
}
