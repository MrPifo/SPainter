using Avalonia;
using Avalonia.Controls;

namespace SPainter.App.Controls;

/// <summary>
/// Joined buttons of a group: as many per row as fit at their natural width, each row filled completely.
/// The one pixel between them shows the background of the frame around it (Border.segments).
/// </summary>
public sealed class SegmentPanel : Panel
{
    const double Gap = 1;
    int _rows;
    (List<Control> Items, int Rows, double Height) Plan(double width)
    {
        var items = Children.Where(c => c.IsVisible).ToList();
        if (items.Count == 0) return (items, 0, 0);
        foreach (var c in items) c.Measure(Size.Infinity);
        var widest = items.Max(c => c.DesiredSize.Width);
        var fit = double.IsFinite(width) ? Math.Clamp((int)((width + Gap) / (widest + Gap)), 1, items.Count) : items.Count;
        return (items, (items.Count + fit - 1) / fit, items.Max(c => c.DesiredSize.Height));
    }
    /// <summary>The items of one row: the rows differ by one at most.</summary>
    static List<Control> Row(List<Control> items, int rows, int row)
    {
        int First(int r) => (r * items.Count + rows - 1) / rows;
        return items.GetRange(First(row), First(row + 1) - First(row));
    }

    protected override Size MeasureOverride(Size available)
    {
        var (items, rows, height) = Plan(available.Width);
        _rows = rows;
        if (rows == 0) return default;
        var width = double.IsFinite(available.Width) ? available.Width : items.Sum(c => c.DesiredSize.Width + Gap) - Gap;
        return new Size(width, rows * (height + Gap) - Gap);
    }

    protected override Size ArrangeOverride(Size size)
    {
        // The rows of the measure pass: the arranged width can differ a little (rounding, scroll bar), and another
        // count would leave an empty row in the frame.
        var (items, _, height) = Plan(size.Width);
        var rows = Math.Min(_rows, items.Count);
        for (var r = 0; r < rows; r++)
        {
            var row = Row(items, rows, r);
            var width = (size.Width - Gap * (row.Count - 1)) / row.Count;
            for (var i = 0; i < row.Count; i++) row[i].Arrange(new Rect(i * (width + Gap), r * (height + Gap), width, height));
        }
        return size;
    }
}
