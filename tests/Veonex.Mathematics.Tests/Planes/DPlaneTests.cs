using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DPlaneTests
{
    [Fact]
    public void Constructor_NormalizesNormalAndScalesOffsetBySameMagnitude()
    {
        var plane = new DPlane(new DVector3(0.0, 2.0, 0.0), -4.0);
        Assert.Equal(DVector3.UnitY, plane.Normal);
        Assert.Equal(-2.0, plane.D);
        MathTestHelpers.Near(1.0, plane.Normal.Length);
    }

    [Fact]
    public void Constructor_ProducesEquivalentPlaneForPositiveCoefficientScaling()
    {
        var reference = new DPlane(new DVector3(1.0, -2.0, 3.0), -7.0);
        foreach (var scale in new[] { 1e-250, 1e-150, 1e-50, 0.125, 1.0, 8.0, 1e50, 1e150, 1e250 })
        {
            var scaled = new DPlane(new DVector3(1.0, -2.0, 3.0) * scale, -7.0 * scale);
            MathTestHelpers.VectorNear(reference.Normal, scaled.Normal, 1e-11, 1e-11);
            MathTestHelpers.Near(reference.D, scaled.D, 1e-11, 1e-11);
        }
    }

    [Fact]
    public void Constructor_NegativeCoefficientScalingReversesOrientationOnly()
    {
        var first = new DPlane(new DVector3(1.0, 2.0, 3.0), -5.0);
        var second = new DPlane(new DVector3(-1.0, -2.0, -3.0), 5.0);
        MathTestHelpers.VectorNear(-first.Normal, second.Normal);
        MathTestHelpers.Near(-first.D, second.D);
        var point = new DVector3(4.0, -2.0, 7.0);
        MathTestHelpers.Near(-first.SignedDistanceTo(point), second.SignedDistanceTo(point));
    }

    [Fact]
    public void Constructor_HandlesLargeSmallAndSubnormalCoefficients()
    {
        var large = new DPlane(new DVector3(1e308, 0.0, 0.0), -1e308);
        Assert.Equal(DVector3.UnitX, large.Normal);
        Assert.Equal(-1.0, large.D);

        var small = new DPlane(new DVector3(1e-308, 0.0, 0.0), -1e-308);
        Assert.Equal(DVector3.UnitX, small.Normal);
        Assert.Equal(-1.0, small.D);

        var subnormal = new DPlane(
            new DVector3(double.Epsilon, double.Epsilon, double.Epsilon),
            -double.Epsilon);
        MathTestHelpers.Near(1.0, subnormal.Normal.Length);
        MathTestHelpers.Near(-1.0 / Math.Sqrt(3.0), subnormal.D);
    }

    [Fact]
    public void Constructor_NormalizesOffsetWithoutIntermediateOverflow()
    {
        var plane = new DPlane(new DVector3(0.5, 0.5, 0.5), 1e308);
        var expected = 1e308 / Math.Sqrt(0.75);
        MathTestHelpers.Near(expected, plane.D, 1e295, 1e-12);
        MathTestHelpers.Near(1.0, plane.Normal.Length);
    }

    [Fact]
    public void Constructor_RejectsNormalizedOffsetOverflowAndUnderflow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(
            new DVector3(double.Epsilon, 0.0, 0.0), double.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(
            new DVector3(double.MaxValue, 0.0, 0.0), double.Epsilon));
    }

    [Fact]
    public void Constructor_WithPoint_NormalizesNormalAndPlacesPointOnPlane()
    {
        var point = new DVector3(2.0, 3.0, 4.0);
        var plane = new DPlane(new DVector3(0.0, 2.0, 0.0), point);
        Assert.Equal(DVector3.UnitY, plane.Normal);
        Assert.Equal(-3.0, plane.D);
        MathTestHelpers.Near(0.0, plane.SignedDistanceTo(point));
    }

    [Fact]
    public void Constructors_RejectZeroAndNonFiniteNormals()
    {
        Assert.Throws<ArgumentException>(() => new DPlane(DVector3.Zero, 0.0));
        Assert.Throws<ArgumentException>(() => new DPlane(DVector3.Zero, DVector3.Zero));
        Assert.Throws<ArgumentException>(() => new DPlane(new DVector3(double.NaN, 0.0, 0.0), 0.0));
        Assert.Throws<ArgumentException>(() => new DPlane(new DVector3(0.0, double.PositiveInfinity, 0.0), 0.0));
        Assert.Throws<ArgumentException>(() => new DPlane(new DVector3(0.0, 0.0, double.NegativeInfinity), DVector3.Zero));
    }

    [Fact]
    public void Constructors_RejectNonFiniteOffsetAndPoint()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(DVector3.UnitY, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(DVector3.UnitY, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(DVector3.UnitY, double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(DVector3.UnitY, new DVector3(0.0, double.NaN, 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DPlane(DVector3.UnitY, new DVector3(0.0, double.PositiveInfinity, 0.0)));
    }

    [Fact]
    public void SignedDistanceTo_ReturnsCorrectSignedDistance()
    {
        var plane = new DPlane(DVector3.UnitY, -3.0);
        Assert.Equal(2.0, plane.SignedDistanceTo(new DVector3(0.0, 5.0, 0.0)));
        Assert.Equal(0.0, plane.SignedDistanceTo(new DVector3(0.0, 3.0, 0.0)));
        Assert.Equal(-2.0, plane.SignedDistanceTo(new DVector3(0.0, 1.0, 0.0)));
    }

    [Fact]
    public void SignedDistanceTo_IsInvariantUnderPositiveCoefficientScaling()
    {
        var normal = new DVector3(1.25, -2.5, 3.75);
        const double offset = -7.5;
        var point = new DVector3(17.0, -13.0, 5.0);
        var reference = new DPlane(normal, offset);
        foreach (var scale in new[] { 0.01, 0.5, 2.0, 100.0, 1e100, 1e-100 })
        {
            var scaled = new DPlane(normal * scale, offset * scale);
            MathTestHelpers.Near(reference.SignedDistanceTo(point), scaled.SignedDistanceTo(point));
        }
    }

    [Fact]
    public void SignedDistanceTo_IncreasesBySignedNormalDisplacement()
    {
        var plane = new DPlane(new DVector3(1.0, 2.0, 3.0), -4.0);
        var point = new DVector3(5.0, -2.0, 7.0);
        var displacement = 13.0;
        MathTestHelpers.Near(
            plane.SignedDistanceTo(point) + displacement,
            plane.SignedDistanceTo(point + plane.Normal * displacement));
    }

    [Fact]
    public void ProjectPoint_ReturnsPointOnPlaneAndIsIdempotent()
    {
        var plane = new DPlane(DVector3.UnitY, -3.0);
        var point = new DVector3(2.0, 5.0, -1.0);
        var projected = plane.ProjectPoint(point);
        Assert.Equal(new DVector3(2.0, 3.0, -1.0), projected);
        MathTestHelpers.Near(0.0, plane.SignedDistanceTo(projected));
        MathTestHelpers.VectorNear(projected, plane.ProjectPoint(projected));
    }

    [Fact]
    public void ProjectPoint_DisplacementIsNormalAndHasMinimumPossibleLength()
    {
        var random = new Random(0xD1A6E);
        for (var i = 0; i < 512; i++)
        {
            var normal = MathTestHelpers.RandomVector3(random);
            if (normal.Length < 1e-8)
                continue;
            var plane = new DPlane(normal, random.NextDouble() * 100.0 - 50.0);
            var point = MathTestHelpers.RandomVector3(random, 100.0);
            var projected = plane.ProjectPoint(point);
            var displacement = projected - point;
            var tangent = displacement - plane.Normal * DVector3.Dot(displacement, plane.Normal);
            MathTestHelpers.VectorNear(DVector3.Zero, tangent, 1e-9, 1e-9);
            MathTestHelpers.Near(Math.Abs(plane.SignedDistanceTo(point)), DVector3.Distance(point, projected), 1e-9, 1e-10);
            MathTestHelpers.Near(0.0, plane.SignedDistanceTo(projected), 1e-9, 1e-10);
        }
    }

    [Fact]
    public void ReflectPoint_ReflectsAcrossPlaneAndPreservesTangentialCoordinates()
    {
        var plane = new DPlane(DVector3.UnitY, -3.0);
        var point = new DVector3(2.0, 5.0, -1.0);
        Assert.Equal(new DVector3(2.0, 1.0, -1.0), plane.ReflectPoint(point));

        var random = new Random(0xD1A6F);
        for (var i = 0; i < 512; i++)
        {
            var normal = MathTestHelpers.RandomVector3(random);
            if (normal.Length < 1e-8)
                continue;
            var randomPlane = new DPlane(normal, random.NextDouble() * 20.0 - 10.0);
            var sample = MathTestHelpers.RandomVector3(random, 50.0);
            var reflected = randomPlane.ReflectPoint(sample);
            MathTestHelpers.Near(-randomPlane.SignedDistanceTo(sample), randomPlane.SignedDistanceTo(reflected), 1e-9, 1e-10);
            MathTestHelpers.VectorNear(sample, randomPlane.ReflectPoint(reflected), 1e-8, 1e-9);
        }
    }

    [Fact]
    public void EqualityAndHashing_CompareNormalizedCoefficients()
    {
        var first = new DPlane(DVector3.UnitY, -2.0);
        var second = new DPlane(new DVector3(0.0, 5.0, 0.0), -10.0);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, new DPlane(DVector3.UnitY, -3.0));
    }
}
