using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DTransformTests
{
    [Fact]
    public void DefaultTransform_HasIdentityComponentsAndMatrix()
    {
        var transform = new DTransform();
        Assert.Equal(DVector3.Zero, transform.Position);
        Assert.Equal(DQuaternion.Identity, transform.Rotation);
        Assert.Equal(DVector3.One, transform.Scale);
        Assert.Equal(DMatrix4x4.Identity, transform.ToMatrix());
    }

    [Fact]
    public void Constructor_StoresPositionRotationAndScale()
    {
        var position = new DVector3(10.0, 20.0, 30.0);
        var rotation = DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.75);
        var scale = new DVector3(2.0, 3.0, 4.0);
        var transform = new DTransform(position, rotation, scale);
        Assert.Equal(position, transform.Position);
        MathTestHelpers.RotationEquivalent(rotation, transform.Rotation);
        Assert.Equal(scale, transform.Scale);
    }

    [Fact]
    public void ToMatrix_MatchesCreateWorldAndAppliesScaleRotationTranslation()
    {
        var transform = new DTransform(
            new DVector3(10.0, -20.0, 30.0),
            DQuaternion.CreateFromAxisAngle(new DVector3(1.0, 2.0, 3.0), 0.8),
            new DVector3(2.0, 3.0, 0.5));
        var expected = DMatrix4x4.CreateWorld(transform.Position, transform.Rotation, transform.Scale);
        MathTestHelpers.MatrixNear(expected, transform.ToMatrix());
    }

    [Fact]
    public void ToMatrixRelativeTo_SubtractsOriginBeforeWorldTransform()
    {
        var transform = new DTransform(
            new DVector3(1005.0, 1990.0, -2970.0),
            DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.5),
            new DVector3(2.0, 1.0, 3.0));
        var origin = new DVector3(1000.0, 2000.0, -3000.0);
        var expected = DMatrix4x4.CreateWorld(
            transform.Position - origin,
            transform.Rotation,
            transform.Scale);
        MathTestHelpers.MatrixNear(expected, transform.ToMatrixRelativeTo(origin));
    }

    [Fact]
    public void PositionSetter_UpdatesGeneratedMatrix()
    {
        var transform = new DTransform();
        transform.Position = new DVector3(1.0, 2.0, 3.0);
        Assert.Equal(new DVector3(1.0, 2.0, 3.0), transform.ToMatrix().TransformPoint(DVector3.Zero));
    }

    [Fact]
    public void ScaleSetter_UpdatesGeneratedMatrix()
    {
        var transform = new DTransform { Scale = new DVector3(2.0, 3.0, 4.0) };
        Assert.Equal(new DVector3(2.0, 6.0, 12.0), transform.ToMatrix().TransformPoint(new DVector3(1.0, 2.0, 3.0)));
    }

    [Fact]
    public void RotationSetter_NormalizesQuaternionAndUpdatesMatrix()
    {
        var rotation = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        var transform = new DTransform { Rotation = rotation * 5.0 };
        MathTestHelpers.RotationEquivalent(rotation, transform.Rotation);
        MathTestHelpers.VectorNear(DVector3.Right, transform.ToMatrix().TransformVector(DVector3.Forward));
    }

    [Fact]
    public void RotationSetter_UsesIdentityForZeroQuaternionAccordingToCurrentContract()
    {
        var transform = new DTransform
        {
            Rotation = new DQuaternion(0.0, 0.0, 0.0, 0.0)
        };
        Assert.Equal(DQuaternion.Identity, transform.Rotation);
        Assert.Equal(DMatrix4x4.Identity, transform.ToMatrix());
    }

    [Fact]
    public void EulerRotationProperty_RoundTripsTypicalAnglesAsEquivalentRotation()
    {
        var transform = new DTransform();
        var angles = new DVector3(25.0, 70.0, -35.0);
        transform.Rotation = DQuaternion.CreateFromEulerDegrees(angles);
        var returnedAngles = transform.Rotation.ToEulerDegrees();
        var reconstructed = DQuaternion.CreateFromEulerDegrees(returnedAngles);
        MathTestHelpers.RotationEquivalent(transform.Rotation, reconstructed, 1e-8);
    }

    [Fact]
    public void NegativeAndZeroScale_ArePreservedInWorldMatrix()
    {
        var transform = new DTransform(
            DVector3.Zero,
            DQuaternion.Identity,
            new DVector3(-2.0, 0.0, 3.0));
        Assert.Equal(new DVector3(-2.0, 0.0, 9.0), transform.ToMatrix().TransformPoint(new DVector3(1.0, 2.0, 3.0)));
    }
}
