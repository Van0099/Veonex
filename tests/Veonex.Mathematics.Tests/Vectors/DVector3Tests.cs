using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DVector3Tests
{
    [Fact]
    public void Constants_HaveExpectedComponents()
    {
        Assert.Equal(new DVector3(0.0, 0.0, 0.0), DVector3.Zero);
        Assert.Equal(new DVector3(1.0, 1.0, 1.0), DVector3.One);
        Assert.Equal(new DVector3(1.0, 0.0, 0.0), DVector3.UnitX);
        Assert.Equal(new DVector3(0.0, 1.0, 0.0), DVector3.UnitY);
        Assert.Equal(new DVector3(0.0, 0.0, 1.0), DVector3.UnitZ);
        Assert.Equal(DVector3.UnitY, DVector3.Up);
        Assert.Equal(new DVector3(0.0, -1.0, 0.0), DVector3.Down);
        Assert.Equal(DVector3.UnitX, DVector3.Right);
        Assert.Equal(new DVector3(-1.0, 0.0, 0.0), DVector3.Left);
        Assert.Equal(DVector3.UnitZ, DVector3.Forward);
        Assert.Equal(new DVector3(0.0, 0.0, -1.0), DVector3.Backward);
    }

    [Fact]
    public void LengthAndLengthSquared_UseEuclideanMetric()
    {
        var value = new DVector3(2.0, 3.0, 6.0);
        Assert.Equal(7.0, value.Length);
        Assert.Equal(49.0, value.LengthSquared);
        Assert.Equal(0.0, DVector3.Zero.Length);
    }

    [Fact]
    public void Normalized_HandlesOrdinaryTinyLargeAndSubnormalValues()
    {
        var expected = new DVector3(1.0 / 3.0, 2.0 / 3.0, 2.0 / 3.0);
        MathTestHelpers.VectorNear(expected, new DVector3(1.0, 2.0, 2.0).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector3(1e-300, 2e-300, 2e-300).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector3(double.Epsilon, 2.0 * double.Epsilon, 2.0 * double.Epsilon).Normalized());

        var large = new DVector3(double.MaxValue, double.MaxValue, double.MaxValue).Normalized();
        var component = 1.0 / Math.Sqrt(3.0);
        MathTestHelpers.VectorNear(new DVector3(component, component, component), large);
    }

    [Fact]
    public void Normalized_ReturnsZeroForZeroAndRejectsNonFinite()
    {
        Assert.Equal(DVector3.Zero, DVector3.Zero.Normalized());
        Assert.Throws<ArgumentException>(() => new DVector3(double.NaN, 0.0, 0.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DVector3(0.0, double.PositiveInfinity, 0.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DVector3(0.0, 0.0, double.NegativeInfinity).Normalized());
    }

    [Fact]
    public void WithComponentMethods_ReplaceOnlyRequestedComponent()
    {
        var value = new DVector3(1.0, 2.0, 3.0);
        Assert.Equal(new DVector3(10.0, 2.0, 3.0), value.WithX(10.0));
        Assert.Equal(new DVector3(1.0, 10.0, 3.0), value.WithY(10.0));
        Assert.Equal(new DVector3(1.0, 2.0, 10.0), value.WithZ(10.0));
    }

    [Fact]
    public void DotAndCross_MatchRightHandedBasis()
    {
        Assert.Equal(32.0, DVector3.Dot(new DVector3(1.0, 2.0, 3.0), new DVector3(4.0, 5.0, 6.0)));
        Assert.Equal(DVector3.Forward, DVector3.Cross(DVector3.Right, DVector3.Up));
        Assert.Equal(DVector3.Backward, DVector3.Cross(DVector3.Up, DVector3.Right));
        Assert.Equal(DVector3.Zero, DVector3.Cross(DVector3.Right, DVector3.Right));
    }

    [Fact]
    public void Cross_IsOrthogonalAndAnticommutative()
    {
        var a = new DVector3(1.0, 2.0, 3.0);
        var b = new DVector3(-4.0, 5.0, 6.0);
        var cross = DVector3.Cross(a, b);
        MathTestHelpers.Near(0.0, DVector3.Dot(cross, a), 1e-12, 1e-12);
        MathTestHelpers.Near(0.0, DVector3.Dot(cross, b), 1e-12, 1e-12);
        MathTestHelpers.VectorNear(-cross, DVector3.Cross(b, a));
    }

    [Fact]
    public void Lerp_InterpolatesAndExtrapolates()
    {
        var a = new DVector3(0.0, 10.0, 20.0);
        var b = new DVector3(10.0, 20.0, 30.0);
        Assert.Equal(new DVector3(5.0, 15.0, 25.0), DVector3.Lerp(a, b, 0.5));
        Assert.Equal(new DVector3(-5.0, 5.0, 15.0), DVector3.Lerp(a, b, -0.5));
        Assert.Equal(new DVector3(15.0, 25.0, 35.0), DVector3.Lerp(a, b, 1.5));
    }

    [Fact]
    public void MinMaxAbsAndClamp_AreComponentWise()
    {
        var a = new DVector3(-2.0, 5.0, -8.0);
        var b = new DVector3(3.0, -4.0, 7.0);
        Assert.Equal(new DVector3(-2.0, -4.0, -8.0), DVector3.Min(a, b));
        Assert.Equal(new DVector3(3.0, 5.0, 7.0), DVector3.Max(a, b));
        Assert.Equal(new DVector3(2.0, 5.0, 8.0), DVector3.Abs(a));
        Assert.Equal(
            new DVector3(0.0, 5.0, 10.0),
            DVector3.Clamp(new DVector3(-1.0, 5.0, 12.0), DVector3.Zero, new DVector3(10.0, 10.0, 10.0)));
    }

    [Fact]
    public void Clamp_RejectsInvalidBoundsOnAnyAxis()
    {
        Assert.Throws<ArgumentException>(() => DVector3.Clamp(
            DVector3.Zero, new DVector3(2.0, 0.0, 0.0), new DVector3(1.0, 1.0, 1.0)));
        Assert.Throws<ArgumentException>(() => DVector3.Clamp(
            DVector3.Zero, new DVector3(0.0, 2.0, 0.0), new DVector3(1.0, 1.0, 1.0)));
        Assert.Throws<ArgumentException>(() => DVector3.Clamp(
            DVector3.Zero, new DVector3(0.0, 0.0, 2.0), new DVector3(1.0, 1.0, 1.0)));
    }

    [Fact]
    public void DistanceAndDistanceSquared_AreConsistent()
    {
        var a = new DVector3(1.0, 1.0, 1.0);
        var b = new DVector3(4.0, 5.0, 1.0);
        Assert.Equal(5.0, DVector3.Distance(a, b));
        Assert.Equal(25.0, DVector3.DistanceSquared(a, b));
        MathTestHelpers.Near(25.0, DVector3.Distance(a, b) * DVector3.Distance(a, b));
    }

    [Fact]
    public void ProjectAndReject_DecomposeVectorIntoParallelAndPerpendicularParts()
    {
        var value = new DVector3(2.0, 3.0, 4.0);
        var normal = new DVector3(0.0, 5.0, 0.0);
        var projected = DVector3.Project(value, normal);
        var rejected = DVector3.Reject(value, normal);
        Assert.Equal(new DVector3(0.0, 3.0, 0.0), projected);
        Assert.Equal(new DVector3(2.0, 0.0, 4.0), rejected);
        MathTestHelpers.VectorNear(value, projected + rejected);
        MathTestHelpers.Near(0.0, DVector3.Dot(projected, rejected));
    }

    [Fact]
    public void ProjectAndReject_ReturnZeroProjectionForZeroNormal()
    {
        var value = new DVector3(2.0, 3.0, 4.0);
        Assert.Equal(DVector3.Zero, DVector3.Project(value, DVector3.Zero));
        Assert.Equal(value, DVector3.Reject(value, DVector3.Zero));
    }

    [Fact]
    public void Reflect_ReflectsAcrossPlaneWithUnitNormal()
    {
        var value = new DVector3(1.0, 2.0, 3.0);
        Assert.Equal(new DVector3(1.0, 2.0, -3.0), DVector3.Reflect(value, DVector3.Backward));
        Assert.Equal(value, DVector3.Reflect(value, DVector3.Zero));
    }

    [Fact]
    public void AngleBetween_ReturnsRadiansInClosedPiRange()
    {
        MathTestHelpers.Near(Math.PI / 2.0, DVector3.AngleBetween(DVector3.Right, DVector3.Up));
        MathTestHelpers.Near(Math.PI, DVector3.AngleBetween(DVector3.Forward, DVector3.Backward));
        MathTestHelpers.Near(0.0, DVector3.AngleBetween(DVector3.Up, DVector3.Up));
        MathTestHelpers.Near(Math.PI / 4.0, DVector3.AngleBetween(DVector3.Right, new DVector3(1.0, 1.0, 0.0)));
    }

    [Fact]
    public void AngleBetween_IsSymmetricAndScaleInvariant()
    {
        var a = new DVector3(1.0, 2.0, 3.0);
        var b = new DVector3(-2.0, 4.0, 1.0);
        var expected = DVector3.AngleBetween(a, b);
        MathTestHelpers.Near(expected, DVector3.AngleBetween(b, a));
        MathTestHelpers.Near(expected, DVector3.AngleBetween(a * 1e200, b * 1e-200));
        MathTestHelpers.Near(expected, DVector3.AngleBetween(a * 1e-200, b * 1e200));
    }

    [Fact]
    public void AngleBetween_ReturnsZeroWhenEitherVectorIsZero()
    {
        Assert.Equal(0.0, DVector3.AngleBetween(DVector3.Zero, DVector3.Right));
        Assert.Equal(0.0, DVector3.AngleBetween(DVector3.Zero, DVector3.Zero));
    }

    [Fact]
    public void AngleBetween_RejectsNonFiniteVectors()
    {
        Assert.Throws<ArgumentException>(() => DVector3.AngleBetween(new DVector3(double.NaN, 0.0, 0.0), DVector3.Right));
        Assert.Throws<ArgumentException>(() => DVector3.AngleBetween(new DVector3(double.PositiveInfinity, 0.0, 0.0), DVector3.Right));
    }

    [Fact]
    public void ArithmeticOperators_OperateComponentWise()
    {
        var a = new DVector3(1.0, -2.0, 3.0);
        var b = new DVector3(4.0, 5.0, -6.0);
        Assert.Equal(new DVector3(5.0, 3.0, -3.0), a + b);
        Assert.Equal(new DVector3(-3.0, -7.0, 9.0), a - b);
        Assert.Equal(new DVector3(-1.0, 2.0, -3.0), -a);
        Assert.Equal(new DVector3(2.0, -4.0, 6.0), a * 2.0);
        Assert.Equal(new DVector3(2.0, -4.0, 6.0), 2.0 * a);
        Assert.Equal(new DVector3(0.5, -1.0, 1.5), a / 2.0);
    }

    [Fact]
    public void EqualityAndHashing_CompareAllComponents()
    {
        var a = new DVector3(1.0, 2.0, 3.0);
        var b = new DVector3(1.0, 2.0, 3.0);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new DVector3(1.0, 2.0, 3.0001));
        Assert.True(a == b);
        Assert.False(a != b);
    }

    [Fact]
    public void RandomizedVectorIdentities_HoldAcrossDeterministicSamples()
    {
        var random = new Random(0x3D3301);
        for (var i = 0; i < 2048; i++)
        {
            var a = MathTestHelpers.RandomVector3(random, 100.0);
            var b = MathTestHelpers.RandomVector3(random, 100.0);
            MathTestHelpers.Near(DVector3.Dot(a, b), DVector3.Dot(b, a));
            MathTestHelpers.VectorNear(a, (a + b) - b, 1e-10, 1e-10);
            MathTestHelpers.VectorNear(-DVector3.Cross(a, b), DVector3.Cross(b, a), 1e-9, 1e-10);
            MathTestHelpers.Near(a.Length * a.Length, a.LengthSquared, 1e-9, 1e-10);
            var cross = DVector3.Cross(a, b);
            MathTestHelpers.Near(0.0, DVector3.Dot(cross, a), 1e-8, 1e-10);
            MathTestHelpers.Near(0.0, DVector3.Dot(cross, b), 1e-8, 1e-10);
        }
    }
}
