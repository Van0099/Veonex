using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DRayTests
{
    [Fact]
    public void Constructor_NormalizesDirectionAndPreservesOrigin()
    {
        var origin = new DVector3(1.0, 2.0, 3.0);
        var ray = new DRay(origin, new DVector3(0.0, 10.0, 0.0));
        Assert.Equal(origin, ray.Origin);
        Assert.Equal(DVector3.Up, ray.Direction);
        MathTestHelpers.Near(1.0, ray.Direction.Length);
    }

    [Fact]
    public void Constructor_RejectsZeroAndNonFiniteInputs()
    {
        Assert.Throws<ArgumentException>(() => new DRay(DVector3.Zero, DVector3.Zero));
        Assert.Throws<ArgumentException>(() => new DRay(new DVector3(double.NaN, 0.0, 0.0), DVector3.Forward));
        Assert.Throws<ArgumentException>(() => new DRay(DVector3.Zero, new DVector3(double.PositiveInfinity, 0.0, 0.0)));
        Assert.Throws<ArgumentException>(() => new DRay(DVector3.Zero, new DVector3(0.0, double.NaN, 0.0)));
    }

    [Fact]
    public void Constructor_NormalizesExtremeFiniteDirection()
    {
        var ray = new DRay(DVector3.Zero, new DVector3(double.MaxValue, double.MaxValue, 0.0));
        MathTestHelpers.Near(1.0, ray.Direction.Length);
        MathTestHelpers.Near(1.0 / Math.Sqrt(2.0), ray.Direction.X);
        MathTestHelpers.Near(1.0 / Math.Sqrt(2.0), ray.Direction.Y);
    }

    [Fact]
    public void GetPoint_UsesNormalizedDirectionAndAllowsNegativeDistance()
    {
        var ray = new DRay(new DVector3(1.0, 2.0, 3.0), new DVector3(0.0, 0.0, 5.0));
        Assert.Equal(new DVector3(1.0, 2.0, 8.0), ray.GetPoint(5.0));
        Assert.Equal(new DVector3(1.0, 2.0, 1.0), ray.GetPoint(-2.0));
        Assert.Equal(ray.Origin, ray.GetPoint(0.0));
    }

    [Fact]
    public void IntersectsPlane_ReturnsForwardHitDistance()
    {
        var plane = new DPlane(DVector3.UnitY, -3.0);
        var ray = new DRay(DVector3.Zero, DVector3.Up);
        Assert.True(ray.Intersects(plane, out var distance));
        Assert.Equal(3.0, distance);
        Assert.Equal(new DVector3(0.0, 3.0, 0.0), ray.GetPoint(distance));
    }

    [Fact]
    public void IntersectsPlane_HandlesOppositeDirectionAndOriginOnPlane()
    {
        var plane = new DPlane(DVector3.UnitY, -3.0);
        var downward = new DRay(new DVector3(0.0, 5.0, 0.0), DVector3.Down);
        Assert.True(downward.Intersects(plane, out var distance));
        Assert.Equal(2.0, distance);

        var onPlane = new DRay(new DVector3(0.0, 3.0, 0.0), DVector3.Up);
        Assert.True(onPlane.Intersects(plane, out distance));
        Assert.Equal(0.0, distance);
    }

    [Fact]
    public void IntersectsPlane_RejectsParallelBehindAndNearParallelRays()
    {
        var plane = new DPlane(DVector3.UnitY, -3.0);
        var parallel = new DRay(DVector3.Zero, DVector3.Right);
        Assert.False(parallel.Intersects(plane, out var distance));
        Assert.Equal(0.0, distance);

        var away = new DRay(new DVector3(0.0, 5.0, 0.0), DVector3.Up);
        Assert.False(away.Intersects(plane, out distance));
        Assert.Equal(0.0, distance);

        var almostParallel = new DRay(DVector3.Zero, new DVector3(1.0, 1e-13, 0.0));
        Assert.False(almostParallel.Intersects(plane, out distance));

        var shallowButAccepted = new DRay(DVector3.Zero, new DVector3(1.0, 1e-8, 0.0));
        Assert.True(shallowButAccepted.Intersects(plane, out distance));
        Assert.True(double.IsFinite(distance));
        Assert.True(distance > 1e8);
    }

    [Fact]
    public void IntersectsAabb_ReturnsEntryDistanceForOutsideRay()
    {
        var box = new DAabb(new DVector3(-1.0, -1.0, -1.0), new DVector3(1.0, 1.0, 1.0));
        var ray = new DRay(new DVector3(-3.0, 0.0, 0.0), DVector3.Right);
        Assert.True(ray.Intersects(box, out var distance));
        Assert.Equal(2.0, distance);
        Assert.Equal(new DVector3(-1.0, 0.0, 0.0), ray.GetPoint(distance));
    }

    [Fact]
    public void IntersectsAabb_ReturnsExitDistanceWhenOriginIsInside()
    {
        var box = new DAabb(new DVector3(-1.0, -1.0, -1.0), new DVector3(1.0, 1.0, 1.0));
        var ray = new DRay(DVector3.Zero, DVector3.Right);
        Assert.True(ray.Intersects(box, out var distance));
        Assert.Equal(1.0, distance);
        Assert.Equal(new DVector3(1.0, 0.0, 0.0), ray.GetPoint(distance));
    }

    [Fact]
    public void IntersectsAabb_HandlesDiagonalRayAndNormalizedDistance()
    {
        var box = new DAabb(new DVector3(-1.0, -1.0, -1.0), new DVector3(1.0, 1.0, 1.0));
        var ray = new DRay(DVector3.Zero, new DVector3(10.0, 10.0, 0.0));
        Assert.True(ray.Intersects(box, out var distance));
        MathTestHelpers.Near(Math.Sqrt(2.0), distance);
        MathTestHelpers.Near(1.0, ray.GetPoint(distance).X);
        MathTestHelpers.Near(1.0, ray.GetPoint(distance).Y);
    }

    [Fact]
    public void IntersectsAabb_HandlesParallelSlabs()
    {
        var box = new DAabb(new DVector3(-1.0, -1.0, -1.0), new DVector3(1.0, 1.0, 1.0));
        var insideSlabs = new DRay(new DVector3(-3.0, 0.0, 0.0), DVector3.Right);
        Assert.True(insideSlabs.Intersects(box, out _));

        var outsideSlab = new DRay(new DVector3(-3.0, 2.0, 0.0), DVector3.Right);
        Assert.False(outsideSlab.Intersects(box, out var distance));
        Assert.Equal(0.0, distance);

        var parallelOutsideX = new DRay(new DVector3(-3.0, 0.0, 0.0), DVector3.Up);
        Assert.False(parallelOutsideX.Intersects(box, out _));
    }

    [Fact]
    public void IntersectsAabb_HandlesBoundaryAndBehindCases()
    {
        var box = new DAabb(new DVector3(-1.0, -1.0, -1.0), new DVector3(1.0, 1.0, 1.0));
        var boundaryInward = new DRay(new DVector3(-1.0, 0.0, 0.0), DVector3.Right);
        Assert.True(boundaryInward.Intersects(box, out var distance));
        Assert.Equal(0.0, distance);

        var behind = new DRay(new DVector3(3.0, 0.0, 0.0), DVector3.Right);
        Assert.False(behind.Intersects(box, out distance));
        Assert.Equal(0.0, distance);
    }

    [Fact]
    public void IntersectsAabb_RejectsNonFiniteBoxBounds()
    {
        var invalid = new DAabb(
            new DVector3(double.NegativeInfinity, -1.0, -1.0),
            new DVector3(double.PositiveInfinity, 1.0, 1.0));
        var ray = new DRay(DVector3.Zero, DVector3.Forward);
        Assert.False(ray.Intersects(invalid, out var distance));
        Assert.Equal(0.0, distance);
    }
}
