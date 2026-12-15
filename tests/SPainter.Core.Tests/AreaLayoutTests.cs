using SPainter.Core.Layout;
using Xunit;

namespace SPainter.Core.Tests;

public class AreaLayoutTests
{
    static AreaLayout One() => new([new Area { View = "a" }]);

    [Fact]
    public void SplitThenJoin_RestoresTheArea()
    {
        var layout = One();
        var a = layout.Areas[0];
        var b = layout.Split(a, true, 0.4, "b");
        Assert.True(layout.IsValid());
        Assert.True(layout.Join(b, a));
        Assert.Equal((0d, 1d), (b.L, b.R));
        Assert.Single(layout.Areas);
    }

    [Fact]
    public void Border_MovesEveryEdgeOnItsLine_AndJoinNeedsAWholeEdge()
    {
        var layout = One();
        var left = layout.Areas[0];
        var right = layout.Split(left, true, 0.5, "b");
        var low = layout.Split(right, false, 0.5, "c");
        var border = layout.Borders().Single(x => x.Vertical);
        AreaLayout.Move(border, 0.3, 0.1);
        Assert.Equal((0.3, 0.3, 0.3), (left.R, right.L, low.L));
        Assert.False(AreaLayout.CanJoin(left, right));
        Assert.True(AreaLayout.CanJoin(right, low));
        Assert.True(layout.IsValid());
    }

    [Theory]
    [InlineData(AreaSide.Left)]
    [InlineData(AreaSide.Right)]
    [InlineData(AreaSide.Up)]
    [InlineData(AreaSide.Down)]
    public void JoinToward_CutsNeighborsThatDoNotMatch(AreaSide side)
    {
        // A small area in the middle of a 3x3 board; its neighbor on the given side is longer than it.
        static Area A(double l, double t, double r, double b) => new() { View = "n", L = l, T = t, R = r, B = b };
        const double a = 1.0 / 3, b = 2.0 / 3;
        var middle = A(a, a, b, b);
        var layout = side is AreaSide.Left or AreaSide.Right
            ? new AreaLayout([A(0, 0, a, 1), middle, A(b, 0, 1, 1), A(a, 0, b, a), A(a, b, b, 1)])
            : new AreaLayout([A(0, 0, 1, a), middle, A(0, b, 1, 1), A(0, a, a, b), A(b, a, 1, b)]);
        Assert.True(layout.IsValid());
        Assert.True(layout.JoinToward(middle, side, v => v));
        Assert.True(layout.IsValid());
        Assert.Equal(2 * a * a, (middle.R - middle.L) * (middle.B - middle.T), 6);
        Assert.Equal(6, layout.Areas.Count); // the long neighbor became two pieces
    }

    [Fact]
    public void Close_LetsNeighborsGrow()
    {
        var layout = One();
        var left = layout.Areas[0];
        var right = layout.Split(left, true, 0.5, "b");
        layout.Split(right, false, 0.5, "c");
        Assert.True(layout.Close(left)); // two areas share its right edge
        Assert.True(layout.IsValid());
        Assert.Equal(2, layout.Areas.Count);
    }
}
