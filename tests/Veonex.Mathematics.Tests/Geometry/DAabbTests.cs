using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DAabbTests
{
    [Fact]
    public void Constructor_NormalizesReversedCorners()
    {
        var box = new DAabb(new DVector3(5.0, 4.0, 3.0), new DVector3(-1.0, -2.0, -3.0));
        Assert.Equal(new DVector3(-1.0, -2.0, -3.0), box.Min);
        Assert.Equal(new DVector3(5.0, 4.0, 3.0), box.Max);
    }

    [Fact]
    public void CenterSizeAndExtents_ReturnExpectedValues()
    {
        var box = new DAabb(new DVector3(-2.0, -4.0, -6.0), new DVector3(4.0, 8.0, 10.0));
        Assert.Equal(new DVector3(1.0, 2.0, 2.0), box.Center);
        Assert.Equal(new DVector3(6.0, 12.0, 16.0), box.Size);
        Assert.Equal(new DVector3(3.0, 6.0, 8.0), box.Extents);
    }

    [Fact]
    public void CenterAndExtents_AvoidOverflowForOppositeMaximumCoordinates()
    {
        var box = new DAabb(
            new DVector3(-double.MaxValue, -double.MaxValue, -double.MaxValue),
            new DVector3(double.MaxValue, double.MaxValue, double.MaxValue));
        Assert.Equal(DVector3.Zero, box.Center);
        Assert.Equal(new DVector3(double.MaxValue, double.MaxValue, double.MaxValue), box.Extents);
        Assert.True(double.IsPositiveInfinity(box.Size.X));
        Assert.True(double.IsPositiveInfinity(box.Size.Y));
        Assert.True(double.IsPositiveInfinity(box.Size.Z));
    }

    [Fact]
    public void CenterAndExtents_HandleLargeSameSignCoordinates()
    {
        var box = new DAabb(
            new DVector3(1e308, 1e308, 1e308),
            new DVector3(1.7e308, 1.7e308, 1.7e308));
        MathTestHelpers.Near(1.35e308, box.Center.X, 1e292, 1e-15);
        MathTestHelpers.Near(3.5e307, box.Extents.X, 1e292, 1e-15);
    }

    [Fact]
    public void ZeroSizeBox_HasEqualCornersAndZeroMeasurements()
    {
        var point = new DVector3(5.0, -7.0, 9.0);
        var box = new DAabb(point, point);
        Assert.Equal(point, box.Min);
        Assert.Equal(point, box.Max);
        Assert.Equal(point, box.Center);
        Assert.Equal(DVector3.Zero, box.Size);
        Assert.Equal(DVector3.Zero, box.Extents);
        Assert.True(box.Contains(point));
    }

    [Fact]
    public void Contains_IncludesAllFacesEdgesAndCorners()
    {
        var box = new DAabb(new DVector3(-1.0, -2.0, -3.0), new DVector3(1.0, 2.0, 3.0));
        Assert.True(box.Contains(new DVector3(-1.0, -2.0, -3.0)));
        Assert.True(box.Contains(new DVector3(1.0, 2.0, 3.0)));
        Assert.True(box.Contains(new DVector3(0.0, 0.0, 0.0)));
        Assert.False(box.Contains(new DVector3(1.0000001, 0.0, 0.0)));
        Assert.False(box.Contains(new DVector3(0.0, -2.0000001, 0.0)));
        Assert.False(box.Contains(new DVector3(0.0, 0.0, 3.0000001)));
    }

    [Fact]
    public void Intersects_DetectsOverlapContainmentAndTouchingBoundaries()
    {
        var a = new DAabb(new DVector3(0.0, 0.0, 0.0), new DVector3(2.0, 2.0, 2.0));
        var overlap = new DAabb(new DVector3(1.0, 1.0, 1.0), new DVector3(3.0, 3.0, 3.0));
        var contained = new DAabb(new DVector3(0.5, 0.5, 0.5), new DVector3(1.0, 1.0, 1.0));
        var touching = new DAabb(new DVector3(2.0, 0.0, 0.0), new DVector3(4.0, 2.0, 2.0));
        var separate = new DAabb(new DVector3(2.000001, 0.0, 0.0), new DVector3(4.0, 2.0, 2.0));
        Assert.True(a.Intersects(overlap));
        Assert.True(overlap.Intersects(a));
        Assert.True(a.Intersects(contained));
        Assert.True(contained.Intersects(a));
        Assert.True(a.Intersects(touching));
        Assert.False(a.Intersects(separate));
    }

    [Fact]
    public void EncapsulatePoint_ExpandsOnlyRequiredBounds()
    {
        var box = new DAabb(new DVector3(0.0, 0.0, 0.0), new DVector3(1.0, 1.0, 1.0));
        var expanded = box.Encapsulate(new DVector3(-2.0, 0.5, 3.0));
        Assert.Equal(new DVector3(-2.0, 0.0, 0.0), expanded.Min);
        Assert.Equal(new DVector3(1.0, 1.0, 3.0), expanded.Max);
        Assert.Equal(box, box.Encapsulate(new DVector3(0.5, 0.5, 0.5)));
    }

    [Fact]
    public void EncapsulateBox_ContainsBothInputBoxes()
    {
        var first = new DAabb(new DVector3(-2.0, 0.0, 1.0), new DVector3(1.0, 2.0, 3.0));
        var second = new DAabb(new DVector3(0.0, -4.0, -1.0), new DVector3(5.0, 1.0, 2.0));
        var combined = first.Encapsulate(second);
        Assert.Equal(new DVector3(-2.0, -4.0, -1.0), combined.Min);
        Assert.Equal(new DVector3(5.0, 2.0, 3.0), combined.Max);
        Assert.True(combined.Contains(first.Min));
        Assert.True(combined.Contains(first.Max));
        Assert.True(combined.Contains(second.Min));
        Assert.True(combined.Contains(second.Max));
    }

    [Fact]
    public void EqualityAndHashing_UseNormalizedBounds()
    {
        var a = new DAabb(new DVector3(0.0, 0.0, 0.0), new DVector3(1.0, 1.0, 1.0));
        var b = new DAabb(new DVector3(1.0, 1.0, 1.0), new DVector3(0.0, 0.0, 0.0));
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new DAabb(DVector3.Zero, DVector3.One * 2.0));
    }
}
