using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DQuaternionTests
{
    [Fact]
    public void Identity_IsUnitAndLeavesVectorsUnchanged()
    {
        Assert.Equal(new DQuaternion(0.0, 0.0, 0.0, 1.0), DQuaternion.Identity);
        Assert.Equal(1.0, DQuaternion.Identity.Length);
        var point = new DVector3(3.0, -4.0, 5.0);
        Assert.Equal(point, DQuaternion.Transform(DQuaternion.Identity, point));
    }

    [Fact]
    public void LengthAndLengthSquared_ReturnExpectedValues()
    {
        var value = new DQuaternion(1.0, 2.0, 2.0, 4.0);
        Assert.Equal(5.0, value.Length);
        Assert.Equal(25.0, value.LengthSquared);
    }

    [Fact]
    public void Length_UsesScaledHypotForLargeAndSubnormalInputs()
    {
        Assert.True(double.IsPositiveInfinity(new DQuaternion(double.MaxValue, double.MaxValue, 0.0, 0.0).Length));
        var subnormalLength = new DQuaternion(double.Epsilon, double.Epsilon, 0.0, 0.0).Length;
        Assert.True(subnormalLength > 0.0);
        Assert.True(double.IsFinite(subnormalLength));
    }

    [Fact]
    public void Normalized_ReturnsUnitQuaternionAndHandlesExtremeMagnitudes()
    {
        var expected = new DQuaternion(0.2, 0.4, 0.4, 0.8);
        MathTestHelpers.QuaternionNear(expected, new DQuaternion(1.0, 2.0, 2.0, 4.0).Normalized());

        var equalComponents = new DQuaternion(0.5, 0.5, 0.5, 0.5);
        MathTestHelpers.QuaternionNear(equalComponents,
            new DQuaternion(double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue).Normalized());
        MathTestHelpers.QuaternionNear(equalComponents,
            new DQuaternion(1e-300, 1e-300, 1e-300, 1e-300).Normalized());
        MathTestHelpers.QuaternionNear(equalComponents,
            new DQuaternion(double.Epsilon, double.Epsilon, double.Epsilon, double.Epsilon).Normalized());
        MathTestHelpers.Near(1.0, equalComponents.Length);
    }

    [Fact]
    public void Normalized_ReturnsIdentityForZeroQuaternion()
    {
        Assert.Equal(DQuaternion.Identity, new DQuaternion(0.0, 0.0, 0.0, 0.0).Normalized());
    }

    [Fact]
    public void Normalized_RejectsNonFiniteComponents()
    {
        Assert.Throws<ArgumentException>(() => new DQuaternion(double.NaN, 0.0, 0.0, 1.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DQuaternion(0.0, double.PositiveInfinity, 0.0, 1.0).Normalized());
        Assert.Throws<ArgumentException>(() => new DQuaternion(0.0, 0.0, double.NegativeInfinity, 1.0).Normalized());
    }

    [Fact]
    public void Conjugated_NegatesVectorPartOnly()
    {
        var value = new DQuaternion(1.0, -2.0, 3.0, -4.0);
        Assert.Equal(new DQuaternion(-1.0, 2.0, -3.0, -4.0), value.Conjugated());
        Assert.Equal(value, value.Conjugated().Conjugated());
    }

    [Fact]
    public void Inverted_ReturnsTwoSidedMultiplicativeInverse()
    {
        var value = new DQuaternion(1.0, 2.0, 3.0, 4.0);
        var inverse = value.Inverted();
        MathTestHelpers.QuaternionNear(DQuaternion.Identity, value * inverse, 1e-11);
        MathTestHelpers.QuaternionNear(DQuaternion.Identity, inverse * value, 1e-11);
    }

    [Fact]
    public void Inverted_HandlesLargeFiniteQuaternion()
    {
        var value = new DQuaternion(
            double.MaxValue,
            double.MaxValue,
            double.MaxValue,
            double.MaxValue);

        var inverse = value.Inverted();
        Assert.True(double.IsFinite(inverse.X));
        Assert.True(double.IsFinite(inverse.Y));
        Assert.True(double.IsFinite(inverse.Z));
        Assert.True(double.IsFinite(inverse.W));
        MathTestHelpers.QuaternionNear(DQuaternion.Identity, value * inverse, 1e-10);
    }

    [Fact]
    public void Inverted_RejectsZeroQuaternion()
    {
        Assert.Throws<InvalidOperationException>(
            () => new DQuaternion(0.0, 0.0, 0.0, 0.0).Inverted());
    }

    [Fact]
    public void Inverted_RejectsUnrepresentableInverse()
    {
        var value = new DQuaternion(double.Epsilon, 0.0, 0.0, 0.0);
        Assert.Throws<InvalidOperationException>(() => value.Inverted());
    }

    [Fact]
    public void Inverted_RejectsNonFiniteComponents()
    {
        Assert.Throws<ArgumentException>(() => new DQuaternion(double.NaN, 0.0, 0.0, 1.0).Inverted());
        Assert.Throws<ArgumentException>(() => new DQuaternion(0.0, double.PositiveInfinity, 0.0, 1.0).Inverted());
    }

    [Fact]
    public void TryInverted_ReturnsFalseAndDefaultForInvalidValues()
    {
        Assert.False(new DQuaternion(0.0, 0.0, 0.0, 0.0).TryInverted(out var zeroResult));
        Assert.Equal(default, zeroResult);

        Assert.False(new DQuaternion(double.Epsilon, 0.0, 0.0, 0.0).TryInverted(out var tinyResult));
        Assert.Equal(default, tinyResult);

        Assert.False(new DQuaternion(double.NaN, 0.0, 0.0, 1.0).TryInverted(out var nanResult));
        Assert.Equal(default, nanResult);
    }

    [Fact]
    public void TryInverted_ReturnsFiniteInverseForRepresentableValues()
    {
        var value = new DQuaternion(2.0, -3.0, 4.0, 5.0);
        Assert.True(value.TryInverted(out var inverse));
        Assert.True(double.IsFinite(inverse.X));
        Assert.True(double.IsFinite(inverse.Y));
        Assert.True(double.IsFinite(inverse.Z));
        Assert.True(double.IsFinite(inverse.W));
        MathTestHelpers.QuaternionNear(DQuaternion.Identity, value * inverse, 1e-11);
    }

    [Fact]
    public void CreateFromAxisAngle_NormalizesAxisAndProducesExpectedRotation()
    {
        var expected = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        var actual = DQuaternion.CreateFromAxisAngle(new DVector3(0.0, 10.0, 0.0), Math.PI / 2.0);
        MathTestHelpers.QuaternionNear(expected, actual);
        MathTestHelpers.Near(1.0, actual.Length);
        MathTestHelpers.VectorNear(DVector3.Right, DQuaternion.Transform(actual, DVector3.Forward));
    }

    [Fact]
    public void CreateFromAxisAngle_SupportsNegativeAndFullTurnAngles()
    {
        var positive = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 3.0);
        var negative = DQuaternion.CreateFromAxisAngle(DVector3.Up, -Math.PI / 3.0);
        MathTestHelpers.VectorNear(
            new DVector3(Math.Sin(Math.PI / 3.0), 0.0, Math.Cos(Math.PI / 3.0)),
            DQuaternion.Transform(positive, DVector3.Forward));
        MathTestHelpers.VectorNear(
            new DVector3(-Math.Sin(Math.PI / 3.0), 0.0, Math.Cos(Math.PI / 3.0)),
            DQuaternion.Transform(negative, DVector3.Forward));

        var fullTurn = DQuaternion.CreateFromAxisAngle(DVector3.Up, DMath.TwoPi);
        MathTestHelpers.RotationEquivalent(DQuaternion.Identity, fullTurn);
    }

    [Fact]
    public void CreateFromAxisAngle_RejectsZeroAxisAndNonFiniteAngle()
    {
        Assert.Throws<ArgumentException>(() => DQuaternion.CreateFromAxisAngle(DVector3.Zero, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DQuaternion.CreateFromAxisAngle(DVector3.Up, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => DQuaternion.CreateFromAxisAngle(DVector3.Up, double.PositiveInfinity));
    }

    [Fact]
    public void CreateFromYawPitchRoll_UsesYawAroundY_PitchAroundX_AndRollAroundZ()
    {
        var yaw = DQuaternion.CreateFromYawPitchRoll(Math.PI / 2.0, 0.0, 0.0);
        var pitch = DQuaternion.CreateFromYawPitchRoll(0.0, Math.PI / 2.0, 0.0);
        var roll = DQuaternion.CreateFromYawPitchRoll(0.0, 0.0, Math.PI / 2.0);

        MathTestHelpers.VectorNear(DVector3.Right, DQuaternion.Transform(yaw, DVector3.Forward));
        MathTestHelpers.VectorNear(DVector3.Forward, DQuaternion.Transform(pitch, DVector3.Up));
        MathTestHelpers.VectorNear(DVector3.Up, DQuaternion.Transform(roll, DVector3.Right));
    }

    [Fact]
    public void CreateFromEuler_MapsXToPitchYToYawAndZToRoll()
    {
        var fromEuler = DQuaternion.CreateFromEuler(0.0, Math.PI / 2.0, 0.0);
        var fromYawPitchRoll = DQuaternion.CreateFromYawPitchRoll(Math.PI / 2.0, 0.0, 0.0);
        MathTestHelpers.RotationEquivalent(fromYawPitchRoll, fromEuler);
    }

    [Fact]
    public void CreateFromEulerDegrees_ConvertsDegreesToRadians()
    {
        var degrees = new DVector3(15.0, 30.0, -20.0);
        var actual = DQuaternion.CreateFromEulerDegrees(degrees);
        var expected = DQuaternion.CreateFromEuler(
            DMath.ToRadians(degrees.X),
            DMath.ToRadians(degrees.Y),
            DMath.ToRadians(degrees.Z));
        MathTestHelpers.RotationEquivalent(expected, actual);
    }

    [Theory]
    [InlineData(10.0, 20.0, 30.0)]
    [InlineData(-45.0, 90.0, 15.0)]
    [InlineData(25.0, -90.0, -35.0)]
    [InlineData(89.0, 179.0, -179.0)]
    [InlineData(-30.0, 60.0, 120.0)]
    public void EulerConversion_RoundTripsRotationIncludingGimbalLock(
        double pitch, double yaw, double roll)
    {
        var original = DQuaternion.CreateFromEulerDegrees(new DVector3(pitch, yaw, roll));
        var reconstructed = DQuaternion.CreateFromEulerDegrees(original.ToEulerDegrees());
        MathTestHelpers.RotationEquivalent(original, reconstructed, 1e-8);
    }

    [Fact]
    public void CreateFromRotationMatrix_RoundTripsValidRotationMatrices()
    {
        var random = new Random(0x515151);
        for (var i = 0; i < 512; i++)
        {
            var axis = MathTestHelpers.RandomVector3(random);
            if (axis.Length < 1e-8)
                axis = DVector3.UnitX;
            var angle = (random.NextDouble() * 2.0 - 1.0) * Math.PI;
            var quaternion = DQuaternion.CreateFromAxisAngle(axis, angle);
            var reconstructed = DQuaternion.CreateFromRotationMatrix(quaternion.ToMatrix4x4());
            MathTestHelpers.RotationEquivalent(quaternion, reconstructed, 1e-9);
        }
    }

    [Fact]
    public void CreateFromRotationMatrix_HandlesHalfTurnMatrices()
    {
        foreach (var axis in new[] { DVector3.UnitX, DVector3.UnitY, DVector3.UnitZ })
        {
            var quaternion = DQuaternion.CreateFromAxisAngle(axis, Math.PI);
            var reconstructed = DQuaternion.CreateFromRotationMatrix(quaternion.ToMatrix4x4());
            MathTestHelpers.RotationEquivalent(quaternion, reconstructed, 1e-9);
        }
    }

    [Fact]
    public void QuaternionMultiplication_ComposesRotationsInHamiltonOrder()
    {
        var first = DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.7);
        var second = DQuaternion.CreateFromAxisAngle(DVector3.Right, -0.4);
        var point = new DVector3(2.0, -3.0, 5.0);

        var composed = DQuaternion.Transform(first * second, point);
        var sequential = DQuaternion.Transform(first, DQuaternion.Transform(second, point));
        MathTestHelpers.VectorNear(sequential, composed, 1e-10, 1e-10);
    }

    [Fact]
    public void QuaternionComposition_MatchesRowVectorMatrixCompositionOrder()
    {
        var first = DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.7);
        var second = DQuaternion.CreateFromAxisAngle(DVector3.Right, -0.4);
        var combinedMatrix = (first * second).ToMatrix4x4();
        var expectedMatrix = second.ToMatrix4x4() * first.ToMatrix4x4();
        MathTestHelpers.MatrixNear(expectedMatrix, combinedMatrix, 1e-10);
    }

    [Fact]
    public void QuaternionRotation_MatchesMatrixRotation()
    {
        var random = new Random(0x5152);
        for (var i = 0; i < 512; i++)
        {
            var axis = MathTestHelpers.RandomVector3(random);
            if (axis.Length < 1e-8)
                axis = DVector3.UnitY;
            var q = DQuaternion.CreateFromAxisAngle(axis, random.NextDouble() * Math.PI * 2.0 - Math.PI);
            var point = MathTestHelpers.RandomVector3(random, 100.0);
            MathTestHelpers.VectorNear(DQuaternion.Transform(q, point), q.ToMatrix4x4().TransformVector(point), 1e-9, 1e-10);
        }
    }

    [Fact]
    public void Transform_NormalizesInputQuaternion()
    {
        var rotation = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 3.0);
        var point = new DVector3(1.0, 2.0, 3.0);
        MathTestHelpers.VectorNear(
            DQuaternion.Transform(rotation, point),
            DQuaternion.Transform(rotation * 17.0, point));
    }

    [Fact]
    public void Lerp_ReturnsNormalizedShortestPathRotation()
    {
        var start = DQuaternion.Identity;
        var end = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        var middle = DQuaternion.Lerp(start, end, 0.5);
        var expected = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 4.0);
        MathTestHelpers.RotationEquivalent(expected, middle);
        MathTestHelpers.Near(1.0, middle.Length);
    }

    [Fact]
    public void Lerp_HandlesEquivalentOppositeRepresentations()
    {
        var value = DQuaternion.CreateFromAxisAngle(DVector3.Up, 1.2);
        MathTestHelpers.RotationEquivalent(value,
            DQuaternion.Lerp(value, -value, 0.5));
    }

    [Fact]
    public void Lerp_NormalizesEndpointsAndSupportsExtrapolation()
    {
        var start = DQuaternion.Identity * 2.0;
        var end = DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.5) * 3.0;
        MathTestHelpers.RotationEquivalent(start, DQuaternion.Lerp(start, end, 0.0));
        MathTestHelpers.RotationEquivalent(end, DQuaternion.Lerp(start, end, 1.0));
        MathTestHelpers.Near(1.0, DQuaternion.Lerp(start, end, -0.5).Length);
        MathTestHelpers.Near(1.0, DQuaternion.Lerp(start, end, 1.5).Length);
    }

    [Fact]
    public void Slerp_InterpolatesShortestArcAndReturnsUnitValues()
    {
        var start = DQuaternion.Identity;
        var end = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        var middle = DQuaternion.Slerp(start, end, 0.5);
        var expected = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 4.0);
        MathTestHelpers.RotationEquivalent(expected, middle);
        MathTestHelpers.Near(1.0, middle.Length);
    }

    [Fact]
    public void Slerp_HandlesNearlyParallelAndOppositeRepresentations()
    {
        var first = DQuaternion.Identity;
        var nearlySame = DQuaternion.CreateFromAxisAngle(DVector3.Up, 1e-7);
        var result = DQuaternion.Slerp(first, nearlySame, 0.25);
        MathTestHelpers.Near(1.0, result.Length);

        var other = DQuaternion.CreateFromAxisAngle(DVector3.Right, 1.0);
        MathTestHelpers.RotationEquivalent(other, DQuaternion.Slerp(other, -other, 0.5));
    }

    [Fact]
    public void Slerp_SupportsExtrapolationWithoutLosingUnitLength()
    {
        var start = DQuaternion.Identity;
        var end = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        MathTestHelpers.Near(1.0, DQuaternion.Slerp(start, end, -0.5).Length);
        MathTestHelpers.Near(1.0, DQuaternion.Slerp(start, end, 1.5).Length);
    }

    [Fact]
    public void DotAndArithmeticOperators_MatchComponentDefinitions()
    {
        var a = new DQuaternion(1.0, 2.0, 3.0, 4.0);
        var b = new DQuaternion(5.0, 6.0, 7.0, 8.0);
        Assert.Equal(70.0, DQuaternion.Dot(a, b));
        Assert.Equal(new DQuaternion(6.0, 8.0, 10.0, 12.0), a + b);
        Assert.Equal(new DQuaternion(-4.0, -4.0, -4.0, -4.0), a - b);
        Assert.Equal(new DQuaternion(-1.0, -2.0, -3.0, -4.0), -a);
        Assert.Equal(new DQuaternion(2.0, 4.0, 6.0, 8.0), a * 2.0);
        Assert.Equal(new DQuaternion(2.0, 4.0, 6.0, 8.0), 2.0 * a);
        Assert.Equal(new DQuaternion(0.5, 1.0, 1.5, 2.0), a / 2.0);
    }

    [Fact]
    public void EqualityAndHashing_CompareAllComponents()
    {
        var a = new DQuaternion(1.0, 2.0, 3.0, 4.0);
        var b = new DQuaternion(1.0, 2.0, 3.0, 4.0);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new DQuaternion(1.0, 2.0, 3.0, 4.1));
    }
}
