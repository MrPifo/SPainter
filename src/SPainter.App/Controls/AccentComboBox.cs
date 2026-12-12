using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SPainter.App.Controls;

/// <summary>
/// The one dropdown of the app (AditoHub standard). Template in Theme/Controls.axaml, base look in the global ComboBox styles.
/// Options: Size, Accent, Icon (file name in Assets/icons), EnableSearch, PlaceholderText, MaxDropDownHeight.
/// </summary>
public class AccentComboBox : ComboBox
{
    public static readonly StyledProperty<AccentButtonSize> SizeProperty = AvaloniaProperty.Register<AccentComboBox, AccentButtonSize>(nameof(Size), AccentButtonSize.Medium);
    public static readonly StyledProperty<Color?> AccentProperty = AvaloniaProperty.Register<AccentComboBox, Color?>(nameof(Accent));
    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<AccentComboBox, string?>(nameof(Icon));
    /// <summary>From this many items on the search box shows automatically (0 = never).</summary>
    public static readonly StyledProperty<int> AutoSearchFromProperty = AvaloniaProperty.Register<AccentComboBox, int>(nameof(AutoSearchFrom), 12);
    private bool _searchVisible;
    public static readonly DirectProperty<AccentComboBox, bool> SearchVisibleProperty = AvaloniaProperty.RegisterDirect<AccentComboBox, bool>(nameof(SearchVisible), b => b._searchVisible);
    public bool SearchVisible => _searchVisible;
    public int AutoSearchFrom { get => GetValue(AutoSearchFromProperty); set => SetValue(AutoSearchFromProperty, value); }
    public static readonly StyledProperty<bool> EnableSearchProperty = AvaloniaProperty.Register<AccentComboBox, bool>(nameof(EnableSearch));

    private string? _iconPath;
    private bool _hasIcon;
    private Thickness _contentPadding = new(10, 0, 0, 0);
    public static readonly DirectProperty<AccentComboBox, string?> IconPathProperty = AvaloniaProperty.RegisterDirect<AccentComboBox, string?>(nameof(IconPath), b => b._iconPath);
    public static readonly DirectProperty<AccentComboBox, bool> HasIconProperty = AvaloniaProperty.RegisterDirect<AccentComboBox, bool>(nameof(HasIcon), b => b._hasIcon);
    public static readonly DirectProperty<AccentComboBox, Thickness> ContentPaddingProperty = AvaloniaProperty.RegisterDirect<AccentComboBox, Thickness>(nameof(ContentPadding), b => b._contentPadding);
    public string? IconPath => _iconPath;
    public bool HasIcon => _hasIcon;
    public Thickness ContentPadding => _contentPadding;

    private Border? _popupBorder;
    private TextBox? _search;
    private Control? _noResults;

    public AccentButtonSize Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Color? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    /// <summary>Search box on top of the list, filters items while typing.</summary>
    public bool EnableSearch { get => GetValue(EnableSearchProperty); set => SetValue(EnableSearchProperty, value); }

    static AccentComboBox()
    {
        SizeProperty.Changed.AddClassHandler<AccentComboBox>((b, _) => b.ApplySize());
        AccentProperty.Changed.AddClassHandler<AccentComboBox>((b, _) => b.ApplyAccent());
        IconProperty.Changed.AddClassHandler<AccentComboBox>((b, _) => b.ApplyIcon());
        PaddingProperty.Changed.AddClassHandler<AccentComboBox>((b, _) => b.ApplyIcon());
    }

    public AccentComboBox()
    {
        ApplySize();
        ApplyIcon();
        DropDownOpened += OnOpened;
        DropDownClosed += OnClosed;
    }

    private void ApplySize()
    {
        var (height, font) = Size switch
        {
            AccentButtonSize.Small => (26d, 11d),
            AccentButtonSize.Big => (38d, 13d),
            _ => (32d, 12d),
        };
        SetCurrentValue(MinHeightProperty, height);
        SetCurrentValue(FontSizeProperty, font);
    }

    private void ApplyAccent()
    {
        if (Accent is not { } c)
        {
            Resources.Remove("ComboBoxItemPillFillBrush");
            Resources.Remove("ComboBoxBorderBrushPressed");
            return;
        }
        var brush = new SolidColorBrush(c);
        Resources["ComboBoxItemPillFillBrush"] = brush;
        Resources["ComboBoxBorderBrushPressed"] = brush;
    }

    private void ApplyIcon()
    {
        var has = !string.IsNullOrEmpty(Icon);
        var asm = typeof(AccentComboBox).Assembly.GetName().Name;
        SetAndRaise(IconPathProperty, ref _iconPath, has ? $"avares://{asm}/Assets/icons/{Icon}.svg" : null);
        SetAndRaise(HasIconProperty, ref _hasIcon, has);
        var p = Padding;
        SetAndRaise(ContentPaddingProperty, ref _contentPadding, new Thickness(p.Left + (has ? 22 : 0), p.Top, p.Right, p.Bottom));
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_search != null) _search.TextChanged -= OnSearchChanged;
        _popupBorder = e.NameScope.Find<Border>("PopupBorder");
        _search = e.NameScope.Find<TextBox>("PART_SearchBox");
        _noResults = e.NameScope.Find<Control>("PART_NoResults");
        if (_search != null) _search.TextChanged += OnSearchChanged;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Typing in the search box must not close the dropdown (space/enter would select).
        if (_search is { IsKeyboardFocusWithin: true })
        {
            if (e.Key == Key.Enter)
            {
                var first = VisibleItems().FirstOrDefault(i => i.IsEnabled);
                if (first != null) { SelectedItem = ItemFromContainer(first); IsDropDownOpen = false; }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) base.OnKeyDown(e);
            return;
        }
        base.OnKeyDown(e);
    }

    private System.Collections.Generic.IEnumerable<Control> VisibleItems() =>
        ItemsPanelRoot?.Children.OfType<Control>().Where(c => c.IsVisible) ?? Enumerable.Empty<Control>();

    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => ApplyFilter(_search?.Text);

    private static string ItemText(Control c)
    {
        if (c is ComboBoxItem { Content: string s }) return s;
        var parts = c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t));
        var joined = string.Join(" ", parts);
        return joined.Length > 0 ? joined : (c.DataContext?.ToString() ?? "");
    }

    private void ApplyFilter(string? text)
    {
        if (ItemsPanelRoot == null) return;
        var query = (text ?? "").Trim();
        var any = false;
        foreach (var c in ItemsPanelRoot.Children.OfType<Control>())
        {
            var show = query.Length == 0 || (c.IsEnabled && ItemText(c).Contains(query, StringComparison.OrdinalIgnoreCase));
            c.IsVisible = show;
            any |= show;
        }
        if (_noResults != null) _noResults.IsVisible = query.Length > 0 && !any;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        SetAndRaise(SearchVisibleProperty, ref _searchVisible, EnableSearch || (AutoSearchFrom > 0 && Items.Count >= AutoSearchFrom));
        if (_search != null)
        {
            _search.Text = "";
            ApplyFilter("");
            if (_searchVisible) Dispatcher.UIThread.Post(() => _search.Focus(), DispatcherPriority.Input);
        }
        if (_popupBorder != null) DropdownMotion.Play(_popupBorder);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_popupBorder != null) DropdownMotion.Reset(_popupBorder);
    }
}
