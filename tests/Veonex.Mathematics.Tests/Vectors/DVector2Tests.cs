using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DVector2Tests
{
    [Fact]
    public void Constants_HaveExpectedComponents()
    {
        Assert.Equal(new DVector2(0.0, 0.0), DVector2.Zero);
        Assert.Equal(new DVector2(1.0, 1.0), DVector2.One);
        Assert.Equal(new DVector2(1.0, 0.0), DVector2.UnitX);
        Assert.Equal(new DVector2(0.0, 1.0), DVector2.UnitY);
    }

    [Fact]
    public void LengthAndLengthSquared_UseEuclideanMetric()
    {
        var value = new DVector2(3.0, 4.0);
        Assert.Equal(5.0, value.Length);
        Assert.Equal(25.0, value.LengthSquared);
        Assert.Equal(0.0, DVector2.Zero.Length);
        Assert.Equal(0.0, DVector2.Zero.LengthSquared);
    }

    [Fact]
    public void Length_IsStableForLargeComponentsEvenWhenTrueLengthOverflows()
    {
        var value = new DVector2(double.MaxValue, double.MaxValue);
        Assert.True(double.IsPositiveInfinity(value.Length));
        var normalized = value.Normalized();
        MathTestHelpers.Near(1.0, normalized.Length);
        MathTestHelpers.Near(1.0 / Math.Sqrt(2.0), normalized.X);
        MathTestHelpers.Near(1.0 / Math.Sqrt(2.0), normalized.Y);
    }

    [Fact]
    public void Normalized_HandlesOrdinaryTinyAndSubnormalValues()
    {
        var expected = new DVector2(1.0 / Math.Sqrt(2.0), 1.0 / Math.Sqrt(2.0));
        MathTestHelpers.VectorNear(expected, new DVector2(3.0, 3.0).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector2(1e-300, 1e-300).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector2(double.Epsilon, double.Epsilon).Normalized());
    }

    [Fact]
    public void Normalized_ReturnsZeroForZeroVector()
    {
        Assert.Equal(DVector2.Zero, DVector2.Zero.Normalized());
    }

    [Fact]
    public void Normalized_RejectsNonFiniteComponents()
    {
        Assert.Throws<ArgumentException>(() => new DVector2(double.NaN, 0.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DVector2(0.0, double.PositiveInfinity).Normalized());
        Assert.Throws<ArgumentException>(() => new DVector2(double.NegativeInfinity, 1.0).Normalized());
    }

    [Fact]
    public void Dot_IsSymmetricAndMatchesKnownValues()
    {
        var a = new DVector2(1.0, 2.0);
        var b = new DVector2(3.0, 4.0);
        Assert.Equal(11.0, DVector2.Dot(a, b));
        Assert.Equal(DVector2.Dot(a, b), DVector2.Dot(b, a));
        Assert.Equal(0.0, DVector2.Dot(DVector2.UnitX, DVector2.UnitY));
    }

    [Fact]
    public void Lerp_InterpolatesAndExtrapolatesComponentWise()
    {
        var a = new DVector2(0.0, 10.0);
        var b = new DVector2(10.0, 20.0);
        Assert.Equal(new DVector2(5.0, 15.0), DVector2.Lerp(a, b, 0.5));
        Assert.Equal(new DVector2(-5.0, 5.0), DVector2.Lerp(a, b, -0.5));
        Assert.Equal(new DVector2(15.0, 25.0), DVector2.Lerp(a, b, 1.5));
        Assert.Equal(a, DVector2.Lerp(a, b, 0.0));
        Assert.Equal(b, DVector2.Lerp(a, b, 1.0));
    }

    [Fact]
    public void DistanceAndDistanceSquared_AreConsistent()
    {
        var a = new DVector2(1.0, 1.0);
        var b = new DVector2(4.0, 5.0);
        Assert.Equal(5.0, DVector2.Distance(a, b));
        Assert.Equal(25.0, DVector2.DistanceSquared(a, b));
        MathTestHelpers.Near(DVector2.Distance(a, b) * DVector2.Distance(a, b), DVector2.DistanceSquared(a, b));
    }

    [Fact]
    public void MinMaxAndAbs_AreComponentWise()
    {
        var a = new DVector2(-2.0, 5.0);
        var b = new DVector2(3.0, -4.0);
        Assert.Equal(new DVector2(-2.0, -4.0), DVector2.Min(a, b));
        Assert.Equal(new DVector2(3.0, 5.0), DVector2.Max(a, b));
        Assert.Equal(new DVector2(2.0, 5.0), DVector2.Abs(a));
    }

    [Fact]
    public void Clamp_ClampsEachComponentAndAcceptsEqualBounds()
    {
        Assert.Equal(
            new DVector2(0.0, 10.0),
            DVector2.Clamp(
                new DVector2(-5.0, 15.0),
                new DVector2(0.0, 0.0),
                new DVector2(10.0, 10.0)));

        Assert.Equal(
            new DVector2(2.0, 3.0),
            DVector2.Clamp(
                new DVector2(-5.0, 15.0),
                new DVector2(2.0, 3.0),
                new DVector2(2.0, 3.0)));
    }

    [Fact]
    public void Clamp_RejectsAnyReversedComponentBounds()
    {
        Assert.Throws<ArgumentException>(() => DVector2.Clamp(
            new DVector2(0.0, 0.0), new DVector2(2.0, 0.0), new DVector2(1.0, 1.0)));
        Assert.Throws<ArgumentException>(() => DVector2.Clamp(
            new DVector2(0.0, 0.0), new DVector2(0.0, 2.0), new DVector2(1.0, 1.0)));
    }

    [Fact]
    public void ArithmeticOperators_OperateComponentWise()
    {
        var a = new DVector2(1.0, -2.0);
        var b = new DVector2(3.0, 4.0);
        Assert.Equal(new DVector2(4.0, 2.0), a + b);
        Assert.Equal(new DVector2(-2.0, -6.0), a - b);
        Assert.Equal(new DVector2(-1.0, 2.0), -a);
        Assert.Equal(new DVector2(2.0, -4.0), a * 2.0);
        Assert.Equal(new DVector2(2.0, -4.0), 2.0 * a);
        Assert.Equal(new DVector2(0.5, -1.0), a / 2.0);
    }

    [Fact]
    public void ScalarDivision_UsesIeee754BehaviorForZeroAndNonFiniteValues()
    {
        var result = new DVector2(1.0, -1.0) / 0.0;
        Assert.True(double.IsPositiveInfinity(result.X));
        Assert.True(double.IsNegativeInfinity(result.Y));
        var nan = new DVector2(0.0, 0.0) / 0.0;
        Assert.True(double.IsNaN(nan.X));
        Assert.True(double.IsNaN(nan.Y));
    }

    [Fact]
    public void EqualityAndHashing_CompareAllComponents()
    {
        var a = new DVector2(1.0, 2.0);
        var b = new DVector2(1.0, 2.0);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new DVector2(1.0, 2.0001));
        Assert.True(a == b);
        Assert.False(a != b);
    }

    [Fact]
    public void Equality_TreatsSignedZeroAndNanAccordingToDoubleEquals()
    {
        Assert.Equal(new DVector2(0.0, double.NaN), new DVector2(-0.0, double.NaN));
    }

    [Fact]
    public void RandomizedVectorIdentities_HoldAcrossDeterministicSamples()
    {
        var random = new Random(0x2D2201);
        for (var i = 0; i < 1024; i++)
        {
            var a = new DVector2(random.NextDouble() * 200.0 - 100.0, random.NextDouble() * 200.0 - 100.0);
            var b = new DVector2(random.NextDouble() * 200.0 - 100.0, random.NextDouble() * 200.0 - 100.0);
            MathTestHelpers.Near(DVector2.Dot(a, b), DVector2.Dot(b, a));
            MathTestHelpers.VectorNear(a, (a + b) - b, 1e-11, 1e-11);
            MathTestHelpers.Near(a.Length * a.Length, a.LengthSquared, 1e-10, 1e-10);
            MathTestHelpers.Near(DVector2.Distance(a, b), DVector2.Distance(b, a));
        }
    }
}
