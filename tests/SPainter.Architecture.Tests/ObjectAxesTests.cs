using System.Numerics;
using SPainter.Engine;
using Xunit;

namespace SPainter.Architecture.Tests;

public class ObjectAxesTests
{
    /// <summary>A surface tilted away from flat (0°) towards a heading (0° = front, 90° = +X).</summary>
    static Vector3 Normal(float tilt, float heading)
    {
        var (st, ct) = MathF.SinCos(tilt * MathF.PI / 180);
        var (sh, ch) = MathF.SinCos(heading * MathF.PI / 180);
        return new(st * sh, ct, st * ch);
    }
    static Vector3 Up(Vector3 normal) => MaterialEngine.ObjectAxes(normal, 0).Up;

    [Fact]
    public void SlightlyTiltedTopsKeepTheirTopAtTheBack()
    {
        for (var tilt = 0; tilt <= 10; tilt++)
            for (var heading = 0; heading < 360; heading += 15)
                Assert.True(Vector3.Dot(Up(Normal(tilt, heading)), -Vector3.UnitZ) > 0.97f, $"tilt {tilt}, heading {heading}");
    }
    [Fact]
    public void WallsAreUprightAndCeilingsPointToTheFront()
    {
        for (var heading = 0; heading < 360; heading += 45) Assert.True(Vector3.Dot(Up(Normal(90, heading)), Vector3.UnitY) > 0.999f);
        Assert.True(Vector3.Dot(Up(-Vector3.UnitY), Vector3.UnitZ) > 0.999f);
    }
    [Fact]
    public void EveryNormalGivesAValidFrame()
    {
        for (var tilt = 0f; tilt <= 180; tilt += 0.5f)
            for (var heading = 0; heading < 360; heading += 5)
            {
                var n = Normal(tilt, heading);
                var (right, up) = MaterialEngine.ObjectAxes(n, 0);
                Assert.Equal(1, up.Length(), 3);
                Assert.Equal(1, right.Length(), 3);
                Assert.Equal(0, Vector3.Dot(up, n), 3);
            }
    }
}
