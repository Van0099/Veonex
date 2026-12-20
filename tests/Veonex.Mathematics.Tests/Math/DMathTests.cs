using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DMathTests
{
    [Fact]
    public void Constants_MatchSystemMath()
    {
        Assert.Equal(Math.PI, DMath.Pi);
        Assert.Equal(Math.PI * 2.0, DMath.TwoPi);
        Assert.Equal(Math.PI * 0.5, DMath.HalfPi);
        Assert.Equal(Math.PI / 180.0, DMath.Deg2Rad);
        Assert.Equal(180.0 / Math.PI, DMath.Rad2Deg);
    }

    [Theory]
    [InlineData(-1080.0)]
    [InlineData(-360.0)]
    [InlineData(-180.0)]
    [InlineData(-90.0)]
    [InlineData(-0.125)]
    [InlineData(0.0)]
    [InlineData(0.125)]
    [InlineData(45.0)]
    [InlineData(90.0)]
    [InlineData(180.0)]
    [InlineData(360.0)]
    [InlineData(1080.0)]
    public void AngleConversions_RoundTripFiniteValues(double degrees)
    {
        MathTestHelpers.Near(degrees, DMath.ToDegrees(DMath.ToRadians(degrees)));
    }

    [Fact]
    public void AngleConversions_PreserveNonFiniteValues()
    {
        Assert.True(double.IsNaN(DMath.ToRadians(double.NaN)));
        Assert.True(double.IsPositiveInfinity(DMath.ToRadians(double.PositiveInfinity)));
        Assert.True(double.IsNegativeInfinity(DMath.ToDegrees(double.NegativeInfinity)));
    }

    [Theory]
    [InlineData(-5.0, 0.0, 10.0, 0.0)]
    [InlineData(0.0, 0.0, 10.0, 0.0)]
    [InlineData(5.0, 0.0, 10.0, 5.0)]
    [InlineData(10.0, 0.0, 10.0, 10.0)]
    [InlineData(15.0, 0.0, 10.0, 10.0)]
    [InlineData(5.0, 5.0, 5.0, 5.0)]
    public void Clamp_ClampsAndPreservesInclusiveBounds(
        double value, double minimum, double maximum, double expected)
    {
        Assert.Equal(expected, DMath.Clamp(value, minimum, maximum));
    }

    [Fact]
    public void Clamp_PreservesNaNValue()
    {
        Assert.True(double.IsNaN(DMath.Clamp(double.NaN, 0.0, 1.0)));
    }

    [Fact]
    public void Clamp_HandlesInfiniteValueAndBounds()
    {
        Assert.Equal(10.0, DMath.Clamp(double.PositiveInfinity, -10.0, 10.0));
        Assert.Equal(-10.0, DMath.Clamp(double.NegativeInfinity, -10.0, 10.0));
        Assert.Equal(0.0, DMath.Clamp(0.0, double.NegativeInfinity, double.PositiveInfinity));
    }

    [Fact]
    public void Clamp_RejectsNaNBoundsAndReversedBounds()
    {
        Assert.Throws<ArgumentException>(() => DMath.Clamp(0.0, 2.0, 1.0));
        Assert.Throws<ArgumentException>(() => DMath.Clamp(0.0, double.NaN, 1.0));
        Assert.Throws<ArgumentException>(() => DMath.Clamp(0.0, 0.0, double.NaN));
    }

    [Theory]
    [InlineData(-1.0, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(0.25, 0.25)]
    [InlineData(1.0, 1.0)]
    [InlineData(2.0, 1.0)]
    public void Clamp01_ClampsToUnitInterval(double value, double expected)
    {
        Assert.Equal(expected, DMath.Clamp01(value));
    }

    [Fact]
    public void Lerp_ReturnsExactEndpoints()
    {
        Assert.Equal(-double.MaxValue, DMath.Lerp(-double.MaxValue, double.MaxValue, 0.0));
        Assert.Equal(double.MaxValue, DMath.Lerp(-double.MaxValue, double.MaxValue, 1.0));
    }

    [Fact]
    public void Lerp_InterpolatesAndExtrapolates()
    {
        Assert.Equal(5.0, DMath.Lerp(0.0, 10.0, 0.5));
        Assert.Equal(15.0, DMath.Lerp(0.0, 10.0, 1.5));
        Assert.Equal(-5.0, DMath.Lerp(0.0, 10.0, -0.5));
        Assert.Equal(5.0, DMath.Lerp(10.0, 0.0, 0.5));
    }

    [Fact]
    public void Lerp_AvoidsOverflowBetweenOppositeLargeFiniteValues()
    {
        Assert.Equal(0.0, DMath.Lerp(-1e308, 1e308, 0.5));
        MathTestHelpers.Near(5e307, DMath.Lerp(1e308, -1e308, 0.25), 1e293, 1e-12);
    }

    [Fact]
    public void Lerp_HandlesEqualEndpointsAndNonFiniteParameters()
    {
        Assert.Equal(7.0, DMath.Lerp(7.0, 7.0, 0.37));
        Assert.True(double.IsNaN(DMath.Lerp(0.0, 1.0, double.NaN)));
    }

    [Theory]
    [InlineData(0.0, 10.0, 0.0, 0.0)]
    [InlineData(0.0, 10.0, 5.0, 0.5)]
    [InlineData(0.0, 10.0, 10.0, 1.0)]
    [InlineData(10.0, 0.0, 5.0, 0.5)]
    [InlineData(10.0, 0.0, 0.0, 1.0)]
    public void InverseLerp_ReturnsNormalizedPosition(
        double a, double b, double value, double expected)
    {
        MathTestHelpers.Near(expected, DMath.InverseLerp(a, b, value));
    }

    [Fact]
    public void InverseLerp_ReturnsZeroForEqualEndpoints()
    {
        Assert.Equal(0.0, DMath.InverseLerp(5.0, 5.0, double.NaN));
    }

    [Fact]
    public void InverseLerp_HandlesOppositeLargeEndpoints()
    {
        Assert.Equal(0.5, DMath.InverseLerp(-double.MaxValue, double.MaxValue, 0.0));
    }

    [Fact]
    public void InverseLerp_HandlesNarrowRangeAtLargeMagnitude()
    {
        var a = 1e308;
        var b = 1.1e308;
        var value = a + (b - a) * 0.5;
        MathTestHelpers.Near(0.5, DMath.InverseLerp(a, b, value), 1e-14, 1e-12);
    }

    [Fact]
    public void InverseLerp_ReturnsNaNForNonFiniteDegenerateArithmetic()
    {
        Assert.True(double.IsNaN(DMath.InverseLerp(double.PositiveInfinity, 0.0, 1.0)));
    }

    [Fact]
    public void SmoothStep_UsesCubicHermiteCurveAndClampsParameter()
    {
        Assert.Equal(0.0, DMath.SmoothStep(0.0, 10.0, -1.0));
        Assert.Equal(0.0, DMath.SmoothStep(0.0, 10.0, 0.0));
        Assert.Equal(5.0, DMath.SmoothStep(0.0, 10.0, 0.5));
        Assert.Equal(10.0, DMath.SmoothStep(0.0, 10.0, 1.0));
        Assert.Equal(10.0, DMath.SmoothStep(0.0, 10.0, 2.0));
    }

    [Fact]
    public void SmoothStep_SupportsDescendingRanges()
    {
        Assert.Equal(10.0, DMath.SmoothStep(10.0, 0.0, 0.0));
        Assert.Equal(5.0, DMath.SmoothStep(10.0, 0.0, 0.5));
        Assert.Equal(0.0, DMath.SmoothStep(10.0, 0.0, 1.0));
    }

    [Fact]
    public void SmoothStep_PreservesNaNParameter()
    {
        Assert.True(double.IsNaN(DMath.SmoothStep(0.0, 1.0, double.NaN)));
    }

    [Fact]
    public void MoveTowards_MovesInBothDirectionsAndStopsAtTarget()
    {
        Assert.Equal(2.0, DMath.MoveTowards(0.0, 10.0, 2.0));
        Assert.Equal(8.0, DMath.MoveTowards(10.0, 0.0, 2.0));
        Assert.Equal(10.0, DMath.MoveTowards(9.0, 10.0, 2.0));
        Assert.Equal(5.0, DMath.MoveTowards(5.0, 5.0, 1.0));
    }

    [Fact]
    public void MoveTowards_UsesCurrentNegativeDeltaSemantics()
    {
        Assert.Equal(-2.0, DMath.MoveTowards(0.0, 10.0, -2.0));
    }

    [Fact]
    public void MoveTowards_HandlesZeroAndInfiniteMaximumDelta()
    {
        Assert.Equal(0.0, DMath.MoveTowards(0.0, 10.0, 0.0));
        Assert.Equal(10.0, DMath.MoveTowards(0.0, 10.0, double.PositiveInfinity));
    }

    [Theory]
    [InlineData(10.0, 3.0, 1.0)]
    [InlineData(9.0, 3.0, 0.0)]
    [InlineData(-1.0, 3.0, 2.0)]
    [InlineData(-0.25, 1.0, 0.75)]
    [InlineData(0.0, 5.0, 0.0)]
    public void Repeat_ReturnsRemainderInHalfOpenRange(double value, double length, double expected)
    {
        Assert.Equal(expected, DMath.Repeat(value, length));
        var result = DMath.Repeat(value, length);
        Assert.True(result >= 0.0 && result < length);
    }

    [Fact]
    public void Repeat_ReturnsZeroForZeroLengthBeforeInspectingInput()
    {
        Assert.Equal(0.0, DMath.Repeat(double.NaN, 0.0));
        Assert.Equal(0.0, DMath.Repeat(double.PositiveInfinity, 0.0));
    }

    [Fact]
    public void Repeat_ReturnsNaNForNonFiniteInputAndPositiveLength()
    {
        Assert.True(double.IsNaN(DMath.Repeat(double.NaN, 1.0)));
        Assert.True(double.IsNaN(DMath.Repeat(double.PositiveInfinity, 1.0)));
    }

    [Fact]
    public void Repeat_RejectsNegativeOrNonFiniteLength()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DMath.Repeat(1.0, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMath.Repeat(1.0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMath.Repeat(1.0, double.PositiveInfinity));
    }

    [Fact]
    public void Repeat_HandlesVeryLargeFiniteInput()
    {
        var result = DMath.Repeat(double.MaxValue, 7.0);
        Assert.True(double.IsFinite(result));
        Assert.InRange(result, 0.0, 7.0);
    }

    [Fact]
    public void DeltaAngle_ReturnsShortestSignedDifference()
    {
        MathTestHelpers.Near(DMath.ToRadians(20.0), DMath.DeltaAngle(DMath.ToRadians(350.0), DMath.ToRadians(10.0)));
        MathTestHelpers.Near(DMath.ToRadians(-20.0), DMath.DeltaAngle(DMath.ToRadians(10.0), DMath.ToRadians(350.0)));
        MathTestHelpers.Near(DMath.ToRadians(20.0), DMath.DeltaAngle(DMath.ToRadians(-10.0), DMath.ToRadians(10.0)));
    }

    [Fact]
    public void DeltaAngle_UsesPositivePiForOppositeDirections()
    {
        Assert.Equal(Math.PI, DMath.DeltaAngle(0.0, Math.PI));
        Assert.Equal(Math.PI, DMath.DeltaAngle(0.0, -Math.PI));
    }

    [Fact]
    public void DeltaAngle_AlwaysReturnsPrincipalRangeForFiniteAngles()
    {
        var values = new[] { -1e308, -1000.0, -Math.PI, -0.0, 0.0, Math.PI, 1000.0, 1e308 };
        foreach (var current in values)
        foreach (var target in values)
        {
            var delta = DMath.DeltaAngle(current, target);
            Assert.True(double.IsFinite(delta));
            Assert.InRange(delta, -Math.PI, Math.PI);
        }
    }

    [Fact]
    public void DeltaAngle_ReturnsNaNForNonFiniteAngles()
    {
        Assert.True(double.IsNaN(DMath.DeltaAngle(double.NaN, 0.0)));
        Assert.True(double.IsNaN(DMath.DeltaAngle(0.0, double.PositiveInfinity)));
    }

    [Fact]
    public void Approximately_UsesAbsoluteTolerance()
    {
        Assert.True(DMath.Approximately(1.0, 1.0 + 1e-13));
        Assert.False(DMath.Approximately(1.0, 1.0 + 1e-8));
        Assert.True(DMath.Approximately(1.0, 1.0, 0.0));
        Assert.False(DMath.Approximately(1.0, 1.1, 0.0));
    }

    [Fact]
    public void Approximately_ReturnsFalseForNaNAndInfiniteOperands()
    {
        Assert.False(DMath.Approximately(double.NaN, double.NaN));
        Assert.False(DMath.Approximately(double.PositiveInfinity, double.PositiveInfinity));
        Assert.False(DMath.Approximately(double.NegativeInfinity, double.NegativeInfinity));
    }

    [Fact]
    public void Approximately_RejectsInvalidEpsilon()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DMath.Approximately(1.0, 1.0, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMath.Approximately(1.0, 1.0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMath.Approximately(1.0, 1.0, double.PositiveInfinity));
    }

    [Fact]
    public void ScalarWrappers_MatchSystemMath()
    {
        const double value = 0.75;
        Assert.Equal(Math.Abs(-value), DMath.Abs(-value));
        Assert.Equal(Math.Min(1.0, 2.0), DMath.Min(1.0, 2.0));
        Assert.Equal(Math.Max(1.0, 2.0), DMath.Max(1.0, 2.0));
        Assert.Equal(Math.Sign(-value), DMath.Sign(-value));
        Assert.Equal(Math.Sqrt(value), DMath.Sqrt(value));
        Assert.Equal(Math.Sin(value), DMath.Sin(value));
        Assert.Equal(Math.Cos(value), DMath.Cos(value));
        Assert.Equal(Math.Tan(value), DMath.Tan(value));
        Assert.Equal(Math.Acos(value), DMath.Acos(value));
        Assert.Equal(Math.Asin(value), DMath.Asin(value));
        Assert.Equal(Math.Atan2(1.0, 2.0), DMath.Atan2(1.0, 2.0));
    }

    [Fact]
    public void Sign_ThrowsForNaNLikeSystemMath()
    {
        Assert.Throws<ArithmeticException>(() => DMath.Sign(double.NaN));
    }
}
