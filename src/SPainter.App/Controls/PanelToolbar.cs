using Avalonia.Controls;
using Avalonia.Layout;

namespace SPainter.App.Controls;

/// <summary>Standard action row at the top of a panel: AccentButtons (Size Small) side by side with a fixed gap.</summary>
public class PanelToolbar : StackPanel
{
    protected override Type StyleKeyOverride => typeof(PanelToolbar);

    public PanelToolbar()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
    }
}
