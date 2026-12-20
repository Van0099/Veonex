using Veonex.Mathematics;
using Xunit;

namespace Veonex.Core.Tests;

public sealed class CameraTests
{
    [Fact]
    public void Defaults_UseExpectedProjectionSettings()
    {
        var (_, _, camera) = CreateCamera();

        Assert.Equal(60.0, camera.FieldOfView);
        Assert.Equal(0.01, camera.NearClip);
        Assert.Equal(1000.0, camera.FarClip);
        Assert.Equal(16.0 / 9.0, camera.AspectRatio);
    }

    [Fact]
    public void GetViewMatrix_MapsCameraPositionAndBasisToViewSpace()
    {
        var (_, transform, camera) = CreateCamera();
        var position = new DVector3(123.5, -45.25, 678.75);
        var rotation = DQuaternion.CreateFromAxisAngle(
            new DVector3(1.0, 2.0, 3.0),
            0.73);

        transform.Position = position;
        transform.Quaternion = rotation;

        var view = camera.GetViewMatrix();

        CoreMathAssert.VectorNear(
            DVector3.Zero,
            view.TransformPoint(position));

        CoreMathAssert.VectorNear(
            DVector3.Right,
            view.TransformVector(rotation * DVector3.Right));
        CoreMathAssert.VectorNear(
            DVector3.Up,
            view.TransformVector(rotation * DVector3.Up));
        CoreMathAssert.VectorNear(
            DVector3.Forward,
            view.TransformVector(rotation * DVector3.Forward));
    }

    [Fact]
    public void GetViewMatrix_PreservesCameraBasisAtLargeWorldCoordinates()
    {
        var (_, transform, camera) = CreateCamera();
        var position = new DVector3(
            1_000_000_000_000.0,
            -2_000_000_000_000.0,
            3_000_000_000_000.0);
        var rotation = DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.91);

        transform.Position = position;
        transform.Quaternion = rotation;

        var view = camera.GetViewMatrix();

        CoreMathAssert.VectorNear(
            DVector3.Zero,
            view.TransformPoint(position),
            tolerance: 0.01);
        CoreMathAssert.VectorNear(
            DVector3.Forward,
            view.TransformVector(rotation * DVector3.Forward));
    }

    [Fact]
    public void GetProjectionMatrix_ConvertsDegreesAndUsesPositiveZForwardDepth()
    {
        var (_, _, camera) = CreateCamera();
        camera.FieldOfView = 60.0;
        camera.AspectRatio = 2.0;
        camera.NearClip = 0.25;
        camera.FarClip = 250.0;

        var projection = camera.GetProjectionMatrix();
        var expected = DMatrix4x4.CreatePerspectiveFieldOfView(
            camera.FieldOfView * Math.PI / 180.0,
            camera.AspectRatio,
            camera.NearClip,
            camera.FarClip);

        CoreMathAssert.MatrixNear(expected, projection);
        CoreMathAssert.Near(
            projection.M22 / camera.AspectRatio,
            projection.M11);

        var near = projection.TransformPoint(
            new DVector3(0.0, 0.0, camera.NearClip));
        var far = projection.TransformPoint(
            new DVector3(0.0, 0.0, camera.FarClip));

        CoreMathAssert.Near(0.0, near.Z);
        CoreMathAssert.Near(1.0, far.Z);
    }

    [Fact]
    public void GetViewMatrix_RequiresAnAttachedTransformModule()
    {
        var scene = new Scene();
        var entity = scene.Add("CameraWithoutTransform");
        var camera = entity.Add<Camera>();

        Assert.Throws<InvalidOperationException>(() => camera.GetViewMatrix());
    }

    private static (Entity Entity, Transform Transform, Camera Camera) CreateCamera()
    {
        var scene = new Scene();
        var entity = scene.Add("Camera");
        var transform = entity.Add<Transform>();
        var camera = entity.Add<Camera>();
        return (entity, transform, camera);
    }
}
