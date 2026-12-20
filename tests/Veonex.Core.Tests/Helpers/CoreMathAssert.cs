using Veonex.Mathematics;
using Xunit;

namespace Veonex.Core.Tests;

internal static class CoreMathAssert
{
    public static void Near(double expected, double actual, double tolerance = 1e-10)
    {
        Assert.True(
            double.IsFinite(actual) && Math.Abs(expected - actual) <= tolerance,
            $"Expected {expected:R}, actual {actual:R}, tolerance {tolerance:R}.");
    }

    public static void VectorNear(
        DVector3 expected,
        DVector3 actual,
        double tolerance = 1e-10)
    {
        Near(expected.X, actual.X, tolerance);
        Near(expected.Y, actual.Y, tolerance);
        Near(expected.Z, actual.Z, tolerance);
    }

    public static void MatrixNear(
        DMatrix4x4 expected,
        DMatrix4x4 actual,
        double tolerance = 1e-10)
    {
        Near(expected.M11, actual.M11, tolerance);
        Near(expected.M12, actual.M12, tolerance);
        Near(expected.M13, actual.M13, tolerance);
        Near(expected.M14, actual.M14, tolerance);
        Near(expected.M21, actual.M21, tolerance);
        Near(expected.M22, actual.M22, tolerance);
        Near(expected.M23, actual.M23, tolerance);
        Near(expected.M24, actual.M24, tolerance);
        Near(expected.M31, actual.M31, tolerance);
        Near(expected.M32, actual.M32, tolerance);
        Near(expected.M33, actual.M33, tolerance);
        Near(expected.M34, actual.M34, tolerance);
        Near(expected.M41, actual.M41, tolerance);
        Near(expected.M42, actual.M42, tolerance);
        Near(expected.M43, actual.M43, tolerance);
        Near(expected.M44, actual.M44, tolerance);
    }

    public static void RotationEquivalent(
        DQuaternion expected,
        DQuaternion actual,
        double tolerance = 1e-10)
    {
        var a = expected.Normalized();
        var b = actual.Normalized();
        var dot = Math.Abs(DQuaternion.Dot(a, b));
        Near(1.0, dot, tolerance);
    }
}
