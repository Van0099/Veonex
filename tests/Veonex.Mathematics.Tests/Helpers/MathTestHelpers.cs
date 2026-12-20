using Xunit;

namespace Veonex.Mathematics.Tests;

internal static class MathTestHelpers
{
    public static void Near(
        double expected,
        double actual,
        double absoluteTolerance = 1e-10,
        double relativeTolerance = 1e-10)
    {
        if (double.IsNaN(expected))
        {
            Assert.True(double.IsNaN(actual), $"Expected NaN, actual {actual:R}.");
            return;
        }

        if (double.IsInfinity(expected))
        {
            Assert.Equal(expected, actual);
            return;
        }

        Assert.True(double.IsFinite(actual), $"Expected finite {expected:R}, actual {actual:R}.");

        if (expected == actual)
            return;

        var scale = Math.Max(Math.Abs(expected), Math.Abs(actual));
        var tolerance = Math.Max(absoluteTolerance, relativeTolerance * scale);
        var difference = Math.Abs(expected - actual);

        Assert.True(
            difference <= tolerance,
            $"Expected {expected:R}, actual {actual:R}, difference {difference:R}, tolerance {tolerance:R}.");
    }

    public static void VectorNear(
        DVector2 expected,
        DVector2 actual,
        double absoluteTolerance = 1e-10,
        double relativeTolerance = 1e-10)
    {
        Near(expected.X, actual.X, absoluteTolerance, relativeTolerance);
        Near(expected.Y, actual.Y, absoluteTolerance, relativeTolerance);
    }

    public static void VectorNear(
        DVector3 expected,
        DVector3 actual,
        double absoluteTolerance = 1e-10,
        double relativeTolerance = 1e-10)
    {
        Near(expected.X, actual.X, absoluteTolerance, relativeTolerance);
        Near(expected.Y, actual.Y, absoluteTolerance, relativeTolerance);
        Near(expected.Z, actual.Z, absoluteTolerance, relativeTolerance);
    }

    public static void VectorNear(
        DVector4 expected,
        DVector4 actual,
        double absoluteTolerance = 1e-10,
        double relativeTolerance = 1e-10)
    {
        Near(expected.X, actual.X, absoluteTolerance, relativeTolerance);
        Near(expected.Y, actual.Y, absoluteTolerance, relativeTolerance);
        Near(expected.Z, actual.Z, absoluteTolerance, relativeTolerance);
        Near(expected.W, actual.W, absoluteTolerance, relativeTolerance);
    }

    public static void QuaternionNear(
        DQuaternion expected,
        DQuaternion actual,
        double tolerance = 1e-10)
    {
        Near(expected.X, actual.X, tolerance, tolerance);
        Near(expected.Y, actual.Y, tolerance, tolerance);
        Near(expected.Z, actual.Z, tolerance, tolerance);
        Near(expected.W, actual.W, tolerance, tolerance);
    }

    public static void RotationEquivalent(
        DQuaternion expected,
        DQuaternion actual,
        double tolerance = 1e-10)
    {
        var a = expected.Normalized();
        var b = actual.Normalized();
        var dot = Math.Abs(DQuaternion.Dot(a, b));
        Near(1.0, dot, tolerance, tolerance);
    }

    public static void MatrixNear(
        DMatrix4x4 expected,
        DMatrix4x4 actual,
        double tolerance = 1e-10)
    {
        Near(expected.M11, actual.M11, tolerance, tolerance);
        Near(expected.M12, actual.M12, tolerance, tolerance);
        Near(expected.M13, actual.M13, tolerance, tolerance);
        Near(expected.M14, actual.M14, tolerance, tolerance);
        Near(expected.M21, actual.M21, tolerance, tolerance);
        Near(expected.M22, actual.M22, tolerance, tolerance);
        Near(expected.M23, actual.M23, tolerance, tolerance);
        Near(expected.M24, actual.M24, tolerance, tolerance);
        Near(expected.M31, actual.M31, tolerance, tolerance);
        Near(expected.M32, actual.M32, tolerance, tolerance);
        Near(expected.M33, actual.M33, tolerance, tolerance);
        Near(expected.M34, actual.M34, tolerance, tolerance);
        Near(expected.M41, actual.M41, tolerance, tolerance);
        Near(expected.M42, actual.M42, tolerance, tolerance);
        Near(expected.M43, actual.M43, tolerance, tolerance);
        Near(expected.M44, actual.M44, tolerance, tolerance);
    }

    public static DVector3 RandomVector3(Random random, double magnitude = 1.0)
        => new(
            (random.NextDouble() * 2.0 - 1.0) * magnitude,
            (random.NextDouble() * 2.0 - 1.0) * magnitude,
            (random.NextDouble() * 2.0 - 1.0) * magnitude);
}
