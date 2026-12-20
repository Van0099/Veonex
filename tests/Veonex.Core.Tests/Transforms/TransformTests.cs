using Veonex.Mathematics;
using Xunit;

namespace Veonex.Core.Tests;

public sealed class TransformTests
{
    [Fact]
    public void Defaults_HaveIdentityComponentsAndLocalMatrix()
    {
        var transform = CreateTransform();

        Assert.Equal(DVector3.Zero, transform.Position);
        Assert.Equal(DQuaternion.Identity, transform.Quaternion);
        Assert.Equal(DVector3.Zero, transform.Rotation);
        Assert.Equal(DVector3.One, transform.Scale);
        Assert.Equal(DMatrix4x4.Identity, transform.LocalMatrix);
    }

    [Fact]
    public void PositionSetter_UpdatesLocalMatrixTranslation()
    {
        var transform = CreateTransform();
        var position = new DVector3(10.5, -20.25, 30.75);

        transform.Position = position;

        CoreMathAssert.VectorNear(
            position,
            transform.LocalMatrix.TransformPoint(DVector3.Zero));
        CoreMathAssert.Near(position.X, transform.LocalMatrix.M41);
        CoreMathAssert.Near(position.Y, transform.LocalMatrix.M42);
        CoreMathAssert.Near(position.Z, transform.LocalMatrix.M43);
    }

    [Fact]
    public void RotationSetter_UsesDegreesAndUpdatesQuaternionAndMatrix()
    {
        var transform = CreateTransform();
        var eulerDegrees = new DVector3(25.0, 70.0, -35.0);
        var expected = DQuaternion.CreateFromEulerDegrees(eulerDegrees);

        transform.Rotation = eulerDegrees;

        CoreMathAssert.RotationEquivalent(expected, transform.Quaternion);

        var reconstructed = DQuaternion.CreateFromEulerDegrees(transform.Rotation);
        CoreMathAssert.RotationEquivalent(
            transform.Quaternion,
            reconstructed,
            tolerance: 1e-8);

        CoreMathAssert.VectorNear(
            expected * DVector3.Forward,
            transform.LocalMatrix.TransformVector(DVector3.Forward));
    }

    [Fact]
    public void QuaternionSetter_NormalizesInputAndUpdatesLocalMatrix()
    {
        var transform = CreateTransform();
        var expected = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        var nonUnit = expected * 4.0;

        transform.Quaternion = nonUnit;

        CoreMathAssert.RotationEquivalent(expected, transform.Quaternion);
        CoreMathAssert.VectorNear(
            expected * DVector3.Forward,
            transform.LocalMatrix.TransformVector(DVector3.Forward));
    }

    [Fact]
    public void QuaternionSetter_UsesIdentityForZeroQuaternion()
    {
        var transform = CreateTransform();

        transform.Quaternion = new DQuaternion(0.0, 0.0, 0.0, 0.0);

        Assert.Equal(DQuaternion.Identity, transform.Quaternion);
        Assert.Equal(DMatrix4x4.Identity, transform.LocalMatrix);
    }

    [Fact]
    public void ScaleSetter_UpdatesLocalMatrixAndPreservesZeroAndNegativeComponents()
    {
        var transform = CreateTransform();
        var scale = new DVector3(-2.0, 0.0, 3.0);

        transform.Scale = scale;

        CoreMathAssert.VectorNear(
            new DVector3(-2.0, 0.0, 9.0),
            transform.LocalMatrix.TransformPoint(new DVector3(1.0, 2.0, 3.0)));
    }

    [Fact]
    public void LocalMatrix_ComposesScaleThenRotationThenTranslation()
    {
        var transform = CreateTransform();
        var position = new DVector3(10.0, -20.0, 30.0);
        var rotation = DQuaternion.CreateFromAxisAngle(
            new DVector3(1.0, 2.0, 3.0),
            0.8);
        var scale = new DVector3(2.0, 3.0, 0.5);
        var point = new DVector3(1.0, -2.0, 0.5);

        transform.Position = position;
        transform.Quaternion = rotation;
        transform.Scale = scale;

        var scaled = new DVector3(
            point.X * scale.X,
            point.Y * scale.Y,
            point.Z * scale.Z);
        var expectedPoint = rotation * scaled + position;
        var expectedMatrix = DMatrix4x4.CreateWorld(position, rotation, scale);

        CoreMathAssert.MatrixNear(expectedMatrix, transform.LocalMatrix);
        CoreMathAssert.VectorNear(
            expectedPoint,
            transform.LocalMatrix.TransformPoint(point));
    }

    private static Transform CreateTransform()
    {
        var scene = new Scene();
        var entity = scene.Add("Transform");
        return entity.Add<Transform>();
    }
}
