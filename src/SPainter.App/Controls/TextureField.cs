using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace SPainter.App.Controls;

/// <summary>Standard image-file row: label, file name, browse and clear. Template in Theme/Controls.axaml.</summary>
public class TextureField : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<TextureField, string?>(nameof(Label));
    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<TextureField, string?>(nameof(Path), defaultBindingMode: BindingMode.TwoWay);

    string _fileName = "";
    public static readonly DirectProperty<TextureField, string> FileNameProperty = AvaloniaProperty.RegisterDirect<TextureField, string>(nameof(FileName), f => f._fileName);

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Path { get => GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public string FileName => _fileName;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathProperty) SetAndRaise(FileNameProperty, ref _fileName, string.IsNullOrEmpty(Path) ? "(none)" : System.IO.Path.GetFileName(Path));
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (e.NameScope.Find<Button>("PART_Browse") is { } browse) browse.Click += OnBrowse;
        if (e.NameScope.Find<Button>("PART_Clear") is { } clear) clear.Click += (_, _) => Path = "";
        SetAndRaise(FileNameProperty, ref _fileName, string.IsNullOrEmpty(Path) ? "(none)" : System.IO.Path.GetFileName(Path));
    }

    async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Label ?? "Image",
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.tga", "*.bmp", "*.psd"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) Path = p;
    }
}
