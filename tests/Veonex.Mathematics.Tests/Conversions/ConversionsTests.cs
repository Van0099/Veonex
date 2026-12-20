using System.Numerics;
using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class ConversionsTests
{
    [Fact]
    public void Vector2Conversions_PreserveRepresentableComponents()
    {
        var source = new DVector2(1.25, -9.5);
        var system = source.ToSystemVector2();
        Assert.Equal(new Vector2(1.25f, -9.5f), system);
        Assert.Equal(source.X, system.ToDVector2().X);
        Assert.Equal(source.Y, system.ToDVector2().Y);
    }

    [Fact]
    public void Vector3Conversions_PreserveRepresentableComponents()
    {
        var source = new DVector3(1.25, -9.5, 1000.125);
        var system = source.ToSystemVector3();
        Assert.Equal(new Vector3(1.25f, -9.5f, 1000.125f), system);
        Assert.Equal(new DVector3(system.X, system.Y, system.Z), system.ToDVector3());
    }

    [Fact]
    public void Vector4Conversions_PreserveRepresentableComponents()
    {
        var source = new DVector4(1.25, -9.5, 1000.125, -0.125);
        var system = source.ToSystemVector4();
        Assert.Equal(new Vector4(1.25f, -9.5f, 1000.125f, -0.125f), system);
        Assert.Equal(new DVector4(system.X, system.Y, system.Z, system.W), system.ToDVector4());
    }

    [Fact]
    public void QuaternionConversions_PreserveRepresentableComponents()
    {
        var source = new DQuaternion(0.125, -0.25, 0.5, -1.0);
        var system = source.ToSystemQuaternion();
        Assert.Equal(new Quaternion(0.125f, -0.25f, 0.5f, -1.0f), system);
        Assert.Equal(new DQuaternion(system.X, system.Y, system.Z, system.W), system.ToDQuaternion());
    }

    [Fact]
    public void MatrixConversions_PreserveElementOrder()
    {
        var source = new DMatrix4x4(
            1.0, 2.0, 3.0, 4.0,
            5.0, 6.0, 7.0, 8.0,
            9.0, 10.0, 11.0, 12.0,
            13.0, 14.0, 15.0, 16.0);
        var system = source.ToSystemMatrix4x4();
        Assert.Equal(1.0f, system.M11);
        Assert.Equal(4.0f, system.M14);
        Assert.Equal(5.0f, system.M21);
        Assert.Equal(8.0f, system.M24);
        Assert.Equal(9.0f, system.M31);
        Assert.Equal(12.0f, system.M34);
        Assert.Equal(13.0f, system.M41);
        Assert.Equal(16.0f, system.M44);
        Assert.Equal(source, system.ToDMatrix4x4());
    }

    [Fact]
    public void DoubleToFloatConversions_UseIeee754RoundingAndOverflow()
    {
        var value = new DVector3(1.0 / 3.0, double.MaxValue, double.Epsilon);
        var converted = value.ToSystemVector3();
        Assert.Equal((float)value.X, converted.X);
        Assert.True(float.IsPositiveInfinity(converted.Y));
        Assert.Equal((float)value.Z, converted.Z);
        Assert.Equal((double)converted.X, converted.ToDVector3().X);
    }

    [Fact]
    public void FloatToDoubleConversions_PreserveEveryFloatExactly()
    {
        var source = new Vector4(float.Epsilon, float.MaxValue, float.NegativeInfinity, float.NaN);
        var converted = source.ToDVector4();
        Assert.Equal((double)source.X, converted.X);
        Assert.Equal((double)source.Y, converted.Y);
        Assert.Equal((double)source.Z, converted.Z);
        Assert.True(double.IsNaN(converted.W));
    }

    [Fact]
    public void ConversionRoundTrips_AreLosslessForExactlyRepresentableFloatValues()
    {
        var source = new Vector3(1.5f, -0.25f, 65536.0f);
        Assert.Equal(source, source.ToDVector3().ToSystemVector3());

        var matrix = Matrix4x4.CreateScale(2.0f) * Matrix4x4.CreateTranslation(3.0f, 4.0f, 5.0f);
        Assert.Equal(matrix, matrix.ToDMatrix4x4().ToSystemMatrix4x4());
    }
}
