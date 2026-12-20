using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DVector4Tests
{
    [Fact]
    public void Constants_HaveExpectedComponents()
    {
        Assert.Equal(new DVector4(0.0, 0.0, 0.0, 0.0), DVector4.Zero);
        Assert.Equal(new DVector4(1.0, 1.0, 1.0, 1.0), DVector4.One);
        Assert.Equal(new DVector4(1.0, 0.0, 0.0, 0.0), DVector4.UnitX);
        Assert.Equal(new DVector4(0.0, 1.0, 0.0, 0.0), DVector4.UnitY);
        Assert.Equal(new DVector4(0.0, 0.0, 1.0, 0.0), DVector4.UnitZ);
        Assert.Equal(new DVector4(0.0, 0.0, 0.0, 1.0), DVector4.UnitW);
    }

    [Fact]
    public void LengthAndLengthSquared_UseEuclideanMetric()
    {
        var value = new DVector4(1.0, 2.0, 2.0, 4.0);
        Assert.Equal(5.0, value.Length);
        Assert.Equal(25.0, value.LengthSquared);
        Assert.Equal(0.0, DVector4.Zero.Length);
    }

    [Fact]
    public void Normalized_HandlesOrdinaryLargeTinyAndSubnormalValues()
    {
        var expected = new DVector4(0.5, 0.5, 0.5, 0.5);
        MathTestHelpers.VectorNear(expected, new DVector4(1.0, 1.0, 1.0, 1.0).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector4(double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector4(1e-300, 1e-300, 1e-300, 1e-300).Normalized());
        MathTestHelpers.VectorNear(expected, new DVector4(double.Epsilon, double.Epsilon, double.Epsilon, double.Epsilon).Normalized());
    }

    [Fact]
    public void Normalized_ReturnsZeroForZeroAndRejectsNonFinite()
    {
        Assert.Equal(DVector4.Zero, DVector4.Zero.Normalized());
        Assert.Throws<ArgumentException>(() => new DVector4(double.NaN, 0.0, 0.0, 0.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DVector4(0.0, double.PositiveInfinity, 0.0, 0.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DVector4(0.0, 0.0, 0.0, double.NegativeInfinity).Normalized());
    }

    [Fact]
    public void Dot_IsSymmetricAndMatchesKnownValue()
    {
        var a = new DVector4(1.0, 2.0, 3.0, 4.0);
        var b = new DVector4(5.0, 6.0, 7.0, 8.0);
        Assert.Equal(70.0, DVector4.Dot(a, b));
        Assert.Equal(DVector4.Dot(a, b), DVector4.Dot(b, a));
        Assert.Equal(0.0, DVector4.Dot(DVector4.UnitX, DVector4.UnitW));
    }

    [Fact]
    public void Lerp_InterpolatesAndExtrapolates()
    {
        var a = DVector4.Zero;
        var b = new DVector4(10.0, 20.0, 30.0, 40.0);
        Assert.Equal(new DVector4(5.0, 10.0, 15.0, 20.0), DVector4.Lerp(a, b, 0.5));
        Assert.Equal(new DVector4(-5.0, -10.0, -15.0, -20.0), DVector4.Lerp(a, b, -0.5));
        Assert.Equal(new DVector4(15.0, 30.0, 45.0, 60.0), DVector4.Lerp(a, b, 1.5));
        Assert.Equal(a, DVector4.Lerp(a, b, 0.0));
        Assert.Equal(b, DVector4.Lerp(a, b, 1.0));
    }

    [Fact]
    public void FromVector3_UsesPointDefaultAndSupportsCustomW()
    {
        Assert.Equal(new DVector4(1.0, 2.0, 3.0, 1.0), DVector4.FromVector3(new DVector3(1.0, 2.0, 3.0)));
        Assert.Equal(new DVector4(1.0, 2.0, 3.0, 0.0), DVector4.FromVector3(new DVector3(1.0, 2.0, 3.0), 0.0));
        Assert.Equal(new DVector4(1.0, 2.0, 3.0, -5.0), DVector4.FromVector3(new DVector3(1.0, 2.0, 3.0), -5.0));
    }

    [Fact]
    public void ArithmeticOperators_OperateComponentWise()
    {
        var a = new DVector4(1.0, -2.0, 3.0, -4.0);
        var b = new DVector4(5.0, 6.0, -7.0, -8.0);
        Assert.Equal(new DVector4(6.0, 4.0, -4.0, -12.0), a + b);
        Assert.Equal(new DVector4(-4.0, -8.0, 10.0, 4.0), a - b);
        Assert.Equal(new DVector4(-1.0, 2.0, -3.0, 4.0), -a);
        Assert.Equal(new DVector4(2.0, -4.0, 6.0, -8.0), a * 2.0);
        Assert.Equal(new DVector4(2.0, -4.0, 6.0, -8.0), 2.0 * a);
        Assert.Equal(new DVector4(0.5, -1.0, 1.5, -2.0), a / 2.0);
    }

    [Fact]
    public void EqualityAndHashing_CompareAllComponents()
    {
        var a = new DVector4(1.0, 2.0, 3.0, 4.0);
        var b = new DVector4(1.0, 2.0, 3.0, 4.0);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new DVector4(1.0, 2.0, 3.0, 4.1));
    }

    [Fact]
    public void RandomizedVectorIdentities_HoldAcrossDeterministicSamples()
    {
        var random = new Random(0x4D4401);
        for (var i = 0; i < 1024; i++)
        {
            var a = new DVector4(random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble());
            var b = new DVector4(random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble());
            MathTestHelpers.Near(DVector4.Dot(a, b), DVector4.Dot(b, a));
            MathTestHelpers.VectorNear(a, (a + b) - b, 1e-11, 1e-11);
            MathTestHelpers.Near(a.Length * a.Length, a.LengthSquared, 1e-10, 1e-10);
        }
    }
}
