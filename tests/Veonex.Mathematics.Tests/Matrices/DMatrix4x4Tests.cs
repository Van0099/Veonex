using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

public sealed class DMatrix4x4Tests
{
    [Fact]
    public void Identity_IsNeutralForMatrixAndVectorOperations()
    {
        var matrix = DMatrix4x4.Identity;
        var point = new DVector3(3.0, -4.0, 5.0);
        var vector = new DVector3(-2.0, 7.0, 11.0);
        MathTestHelpers.MatrixNear(matrix, matrix * matrix);
        Assert.Equal(point, matrix.TransformPoint(point));
        Assert.Equal(vector, matrix.TransformVector(vector));
        Assert.Equal(new DVector4(1.0, 2.0, 3.0, 1.0), matrix * new DVector4(1.0, 2.0, 3.0, 1.0));
    }

    [Fact]
    public void CreateScale_ScalesEachAxisIndependently()
    {
        var point = new DVector3(1.0, 2.0, 3.0);
        Assert.Equal(new DVector3(2.0, 6.0, 12.0), DMatrix4x4.CreateScale(2.0, 3.0, 4.0).TransformPoint(point));
        Assert.Equal(new DVector3(2.0, 4.0, 6.0), DMatrix4x4.CreateScale(2.0).TransformPoint(point));
        Assert.Equal(new DVector3(2.0, 6.0, 12.0), DMatrix4x4.CreateScale(new DVector3(2.0, 3.0, 4.0)).TransformPoint(point));
    }

    [Fact]
    public void CreateTranslation_UsesFourthRowAndDoesNotAffectVectors()
    {
        var translation = new DVector3(10.0, -20.0, 30.0);
        var matrix = DMatrix4x4.CreateTranslation(translation);
        Assert.Equal(10.0, matrix.M41);
        Assert.Equal(-20.0, matrix.M42);
        Assert.Equal(30.0, matrix.M43);
        Assert.Equal(new DVector3(11.0, -18.0, 33.0), matrix.TransformPoint(new DVector3(1.0, 2.0, 3.0)));
        Assert.Equal(new DVector3(1.0, 2.0, 3.0), matrix.TransformVector(new DVector3(1.0, 2.0, 3.0)));
    }

    [Fact]
    public void RotationMatrices_UsePositiveRightHandedAxisRotations()
    {
        var halfPi = Math.PI / 2.0;
        MathTestHelpers.VectorNear(DVector3.Forward, DMatrix4x4.CreateRotationX(halfPi).TransformVector(DVector3.Up));
        MathTestHelpers.VectorNear(DVector3.Right, DMatrix4x4.CreateRotationY(halfPi).TransformVector(DVector3.Forward));
        MathTestHelpers.VectorNear(DVector3.Up, DMatrix4x4.CreateRotationZ(halfPi).TransformVector(DVector3.Right));
    }

    [Fact]
    public void RotationMatrices_PreserveLengthsAndOrthogonality()
    {
        var random = new Random(0x4D4154);
        for (var i = 0; i < 512; i++)
        {
            var vector = MathTestHelpers.RandomVector3(random, 100.0);
            var angle = (random.NextDouble() * 2.0 - 1.0) * Math.PI;
            var matrices = new[]
            {
                DMatrix4x4.CreateRotationX(angle),
                DMatrix4x4.CreateRotationY(angle),
                DMatrix4x4.CreateRotationZ(angle)
            };

            foreach (var matrix in matrices)
            {
                MathTestHelpers.Near(vector.Length, matrix.TransformVector(vector).Length, 1e-9, 1e-10);
                MathTestHelpers.MatrixNear(DMatrix4x4.Identity, matrix * DMatrix4x4.Transpose(matrix), 1e-10);
            }
        }
    }

    [Fact]
    public void CreateFromQuaternion_MatchesQuaternionVectorTransform()
    {
        var random = new Random(0x4D4155);
        for (var i = 0; i < 512; i++)
        {
            var axis = MathTestHelpers.RandomVector3(random);
            if (axis.Length < 1e-8)
                axis = DVector3.UnitY;
            var rotation = DQuaternion.CreateFromAxisAngle(axis, random.NextDouble() * Math.PI * 2.0 - Math.PI);
            var point = MathTestHelpers.RandomVector3(random, 50.0);
            var matrix = DMatrix4x4.CreateFromQuaternion(rotation);
            MathTestHelpers.VectorNear(DQuaternion.Transform(rotation, point), matrix.TransformVector(point), 1e-9, 1e-10);
        }
    }

    [Fact]
    public void CreateFromQuaternion_NormalizesNonUnitQuaternion()
    {
        var rotation = DQuaternion.CreateFromAxisAngle(DVector3.Up, 0.8);
        var normal = DMatrix4x4.CreateFromQuaternion(rotation);
        var scaled = DMatrix4x4.CreateFromQuaternion(rotation * 37.0);
        MathTestHelpers.MatrixNear(normal, scaled);
    }

    [Fact]
    public void CreateWorld_AppliesScaleThenRotationThenTranslation()
    {
        var position = new DVector3(10.0, 20.0, 30.0);
        var rotation = DQuaternion.CreateFromAxisAngle(DVector3.Up, Math.PI / 2.0);
        var scale = new DVector3(2.0, 3.0, 4.0);
        var matrix = DMatrix4x4.CreateWorld(position, rotation, scale);
        var point = new DVector3(0.0, 0.0, 1.0);

        var expected = DMatrix4x4.CreateTranslation(position).TransformPoint(
            DMatrix4x4.CreateFromQuaternion(rotation).TransformPoint(
                DMatrix4x4.CreateScale(scale).TransformPoint(point)));
        MathTestHelpers.VectorNear(expected, matrix.TransformPoint(point));
        MathTestHelpers.VectorNear(new DVector3(14.0, 20.0, 30.0), matrix.TransformPoint(point));
    }

    [Fact]
    public void MatrixMultiplication_IsAssociativeWithinFloatingPointTolerance()
    {
        var random = new Random(0x4D4156);
        for (var i = 0; i < 256; i++)
        {
            var a = DMatrix4x4.CreateWorld(
                MathTestHelpers.RandomVector3(random, 10.0),
                DQuaternion.CreateFromAxisAngle(DVector3.UnitY, random.NextDouble()),
                new DVector3(0.5 + random.NextDouble(), 0.5 + random.NextDouble(), 0.5 + random.NextDouble()));
            var b = DMatrix4x4.CreateWorld(
                MathTestHelpers.RandomVector3(random, 10.0),
                DQuaternion.CreateFromAxisAngle(DVector3.UnitX, random.NextDouble()),
                new DVector3(0.5 + random.NextDouble(), 0.5 + random.NextDouble(), 0.5 + random.NextDouble()));
            var c = DMatrix4x4.CreateTranslation(MathTestHelpers.RandomVector3(random, 10.0));
            MathTestHelpers.MatrixNear((a * b) * c, a * (b * c), 1e-9);
        }
    }

    [Fact]
    public void MatrixMultiplication_IdentityIsNeutralOnBothSides()
    {
        var matrix = new DMatrix4x4(
            1.0, 2.0, 3.0, 4.0,
            5.0, 6.0, 7.0, 8.0,
            9.0, 10.0, 11.0, 12.0,
            13.0, 14.0, 15.0, 16.0);
        Assert.Equal(matrix, matrix * DMatrix4x4.Identity);
        Assert.Equal(matrix, DMatrix4x4.Identity * matrix);
    }

    [Fact]
    public void Transpose_SwapsRowsAndColumnsAndIsInvolution()
    {
        var matrix = new DMatrix4x4(
            1.0, 2.0, 3.0, 4.0,
            5.0, 6.0, 7.0, 8.0,
            9.0, 10.0, 11.0, 12.0,
            13.0, 14.0, 15.0, 16.0);
        var transposed = DMatrix4x4.Transpose(matrix);
        Assert.Equal(1.0, transposed.M11);
        Assert.Equal(5.0, transposed.M12);
        Assert.Equal(2.0, transposed.M21);
        Assert.Equal(16.0, transposed.M44);
        Assert.Equal(matrix, DMatrix4x4.Transpose(transposed));
    }

    [Fact]
    public void MatrixVectorMultiplication_UsesRowVectorConvention()
    {
        var matrix = DMatrix4x4.CreateTranslation(new DVector3(10.0, 20.0, 30.0));
        var transformed = matrix * new DVector4(1.0, 2.0, 3.0, 1.0);
        Assert.Equal(new DVector4(11.0, 22.0, 33.0, 1.0), transformed);

        var direction = matrix * new DVector4(1.0, 2.0, 3.0, 0.0);
        Assert.Equal(new DVector4(1.0, 2.0, 3.0, 0.0), direction);
    }

    [Fact]
    public void TransformPoint_DividesByHomogeneousWWhenRequired()
    {
        var matrix = new DMatrix4x4(
            1.0, 0.0, 0.0, 0.0,
            0.0, 1.0, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 2.0);
        Assert.Equal(new DVector3(1.0, 2.0, 3.0), matrix.TransformPoint(new DVector3(2.0, 4.0, 6.0)));
    }

    [Fact]
    public void TryTransformPoint_RejectsZeroWAndNonFiniteResults()
    {
        var zeroW = new DMatrix4x4(
            1.0, 0.0, 0.0, 0.0,
            0.0, 1.0, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 0.0);
        Assert.False(zeroW.TryTransformPoint(new DVector3(1.0, 2.0, 3.0), out var result));
        Assert.Equal(default, result);
        Assert.Throws<InvalidOperationException>(() => zeroW.TransformPoint(new DVector3(1.0, 2.0, 3.0)));

        Assert.False(DMatrix4x4.Identity.TryTransformPoint(new DVector3(double.NaN, 0.0, 0.0), out _));
        var nonFinite = new DMatrix4x4(
            double.PositiveInfinity, 0.0, 0.0, 0.0,
            0.0, 1.0, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 1.0);
        Assert.False(nonFinite.TryTransformPoint(new DVector3(0.0, 1.0, 1.0), out _));
    }

    [Fact]
    public void TransformVector_IgnoresTranslation()
    {
        var matrix = DMatrix4x4.CreateTranslation(new DVector3(100.0, -200.0, 300.0));
        Assert.Equal(new DVector3(2.0, 3.0, 4.0), matrix.TransformVector(new DVector3(2.0, 3.0, 4.0)));
    }

    [Fact]
    public void Invert_InvertsIdentityAndAffineMatrices()
    {
        Assert.True(DMatrix4x4.Invert(DMatrix4x4.Identity, out var identityInverse));
        Assert.Equal(DMatrix4x4.Identity, identityInverse);

        var matrix = DMatrix4x4.CreateWorld(
            new DVector3(10.0, -20.0, 30.0),
            DQuaternion.CreateFromAxisAngle(new DVector3(1.0, 2.0, 3.0), 0.7),
            new DVector3(2.0, 3.0, 0.5));
        Assert.True(DMatrix4x4.Invert(matrix, out var inverse));
        MathTestHelpers.MatrixNear(DMatrix4x4.Identity, matrix * inverse, 1e-9);
        MathTestHelpers.MatrixNear(DMatrix4x4.Identity, inverse * matrix, 1e-9);
    }

    [Fact]
    public void Invert_HandlesDeterministicRandomInvertibleAffineMatrices()
    {
        var random = new Random(0x1A2B3C);
        for (var i = 0; i < 512; i++)
        {
            var scale = new DVector3(
                0.1 + random.NextDouble() * 10.0,
                0.1 + random.NextDouble() * 10.0,
                0.1 + random.NextDouble() * 10.0);
            var matrix = DMatrix4x4.CreateWorld(
                MathTestHelpers.RandomVector3(random, 1e4),
                DQuaternion.CreateFromAxisAngle(MathTestHelpers.RandomVector3(random), random.NextDouble() * Math.PI * 2.0),
                scale);
            Assert.True(DMatrix4x4.Invert(matrix, out var inverse), $"Matrix {i} should be invertible.");
            MathTestHelpers.MatrixNear(DMatrix4x4.Identity, matrix * inverse, 1e-8);
        }
    }

    [Fact]
    public void Invert_UsesPivotingForInvertibleMatricesWithZeroLeadingPivot()
    {
        var permutation = new DMatrix4x4(
            0.0, 1.0, 0.0, 0.0,
            1.0, 0.0, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 1.0);

        Assert.True(DMatrix4x4.Invert(permutation, out var inverse));
        MathTestHelpers.MatrixNear(DMatrix4x4.Identity, permutation * inverse);
        Assert.Equal(permutation, inverse);
    }

    [Fact]
    public void Invert_HandlesGeneralNonAffineMatrix()
    {
        var matrix = new DMatrix4x4(
            4.0, 7.0, 2.0, 3.0,
            0.0, 5.0, 0.0, 1.0,
            0.0, 0.0, 4.0, 2.0,
            0.0, 0.0, 0.0, 1.0);

        Assert.True(DMatrix4x4.Invert(matrix, out var inverse));
        MathTestHelpers.MatrixNear(DMatrix4x4.Identity, matrix * inverse, 1e-10);
        MathTestHelpers.MatrixNear(DMatrix4x4.Identity, inverse * matrix, 1e-10);
    }

    [Fact]
    public void Invert_ReturnsFalseForSingularMatrices()
    {
        var zero = default(DMatrix4x4);
        Assert.False(DMatrix4x4.Invert(zero, out var zeroInverse));
        Assert.Equal(default, zeroInverse);

        var duplicateRows = new DMatrix4x4(
            1.0, 2.0, 3.0, 4.0,
            1.0, 2.0, 3.0, 4.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 1.0);
        Assert.False(DMatrix4x4.Invert(duplicateRows, out _));

        Assert.False(DMatrix4x4.Invert(DMatrix4x4.CreateScale(1.0, 0.0, 1.0), out _));
    }

    [Fact]
    public void Invert_ReturnsFalseForNonFiniteInput()
    {
        var matrix = new DMatrix4x4(
            1.0, 0.0, 0.0, 0.0,
            0.0, double.NaN, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 1.0);
        Assert.False(DMatrix4x4.Invert(matrix, out var result));
        Assert.Equal(default, result);
    }

    [Fact]
    public void Invert_HandlesWideButRepresentableDiagonalScales()
    {
        var matrix = DMatrix4x4.CreateScale(1e-200, 1.0, 1e200);
        Assert.True(DMatrix4x4.Invert(matrix, out var inverse));
        MathTestHelpers.MatrixNear(DMatrix4x4.Identity, matrix * inverse, 1e-12);
    }

    [Fact]
    public void TransformNormal_UsesInverseTransposeForNonUniformScale()
    {
        var matrix = DMatrix4x4.CreateScale(2.0, 1.0, 0.5);
        var normal = new DVector3(1.0, 1.0, 0.0);
        var tangent = new DVector3(1.0, -1.0, 0.0);
        var transformedNormal = matrix.TransformNormal(normal);
        var transformedTangent = matrix.TransformVector(tangent);
        MathTestHelpers.Near(0.0, DVector3.Dot(transformedNormal, transformedTangent));
        MathTestHelpers.VectorNear(new DVector3(0.5, 1.0, 0.0), transformedNormal);
    }

    [Fact]
    public void TryTransformNormal_ReturnsFalseForSingularMatrixOrInvalidNormal()
    {
        Assert.False(DMatrix4x4.CreateScale(1.0, 0.0, 1.0).TryTransformNormal(DVector3.Up, out var singularResult));
        Assert.Equal(default, singularResult);
        Assert.False(DMatrix4x4.Identity.TryTransformNormal(new DVector3(double.NaN, 0.0, 0.0), out var invalidResult));
        Assert.Equal(default, invalidResult);
    }

    [Fact]
    public void CreateLookAt_DefaultCameraOrientationProducesIdentity()
    {
        var view = DMatrix4x4.CreateLookAt(DVector3.Zero, DVector3.Forward, DVector3.Up);
        Assert.Equal(DMatrix4x4.Identity, view);
    }

    [Fact]
    public void CreateLookAt_MapsCameraPositionToOriginAndTargetToPositiveZ()
    {
        var position = new DVector3(7.0, -3.0, 11.0);
        var target = new DVector3(-2.0, 5.0, 19.0);
        var distance = (target - position).Length;
        var view = DMatrix4x4.CreateLookAt(position, target, DVector3.Up);
        MathTestHelpers.VectorNear(DVector3.Zero, view.TransformPoint(position), 1e-10);
        MathTestHelpers.VectorNear(new DVector3(0.0, 0.0, distance), view.TransformPoint(target), 1e-10);
    }

    [Fact]
    public void CreateLookTo_HandlesLargeWorldCoordinatesWithoutTargetAddition()
    {
        var position = new DVector3(1e20, -2e20, 3e20);
        var view = DMatrix4x4.CreateLookTo(position, DVector3.Forward, DVector3.Up);
        MathTestHelpers.VectorNear(DVector3.Zero, view.TransformPoint(position), 1e-10);
        MathTestHelpers.VectorNear(DVector3.Forward, view.TransformVector(DVector3.Forward), 1e-10);
    }

    [Fact]
    public void CreateLookTo_ProducesOrthonormalRightHandedBasis()
    {
        var direction = new DVector3(1.0, 2.0, 3.0).Normalized();
        var view = DMatrix4x4.CreateLookTo(DVector3.Zero, direction, DVector3.Up);
        var right = new DVector3(view.M11, view.M21, view.M31);
        var up = new DVector3(view.M12, view.M22, view.M32);
        var forward = new DVector3(view.M13, view.M23, view.M33);
        MathTestHelpers.Near(1.0, right.Length);
        MathTestHelpers.Near(1.0, up.Length);
        MathTestHelpers.Near(1.0, forward.Length);
        MathTestHelpers.Near(0.0, DVector3.Dot(right, up));
        MathTestHelpers.Near(0.0, DVector3.Dot(right, forward));
        MathTestHelpers.Near(0.0, DVector3.Dot(up, forward));
        MathTestHelpers.Near(1.0, DVector3.Dot(DVector3.Cross(right, up), forward));
    }

    [Fact]
    public void CreateLookAtAndCreateLookTo_AgreeForRepresentableTargetDifference()
    {
        var position = new DVector3(10.0, -20.0, 30.0);
        var direction = new DVector3(2.0, 3.0, 5.0);
        var byTarget = DMatrix4x4.CreateLookAt(position, position + direction, DVector3.Up);
        var byDirection = DMatrix4x4.CreateLookTo(position, direction, DVector3.Up);
        MathTestHelpers.MatrixNear(byTarget, byDirection, 1e-10);
    }

    [Fact]
    public void CreateLookAtAndCreateLookTo_RejectInvalidInputs()
    {
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookAt(DVector3.Zero, DVector3.Zero, DVector3.Up));
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookAt(DVector3.Zero, DVector3.Forward, DVector3.Zero));
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookAt(DVector3.Zero, DVector3.Forward, DVector3.Forward));
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookTo(DVector3.Zero, DVector3.Zero, DVector3.Up));
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookTo(DVector3.Zero, DVector3.Forward, DVector3.Zero));
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookTo(DVector3.Zero, new DVector3(double.NaN, 0.0, 1.0), DVector3.Up));
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookTo(new DVector3(double.PositiveInfinity, 0.0, 0.0), DVector3.Forward, DVector3.Up));
    }

    [Fact]
    public void CreateLookTo_RejectsNearlyParallelUpAndForward()
    {
        Assert.Throws<ArgumentException>(() => DMatrix4x4.CreateLookTo(
            DVector3.Zero,
            new DVector3(0.0, 1.0, 1e-14),
            DVector3.Up));
    }

    [Fact]
    public void CreatePerspectiveFieldOfView_MapsNearAndFarDepthToZeroAndOne()
    {
        var projection = DMatrix4x4.CreatePerspectiveFieldOfView(Math.PI / 2.0, 1.0, 1.0, 100.0);
        MathTestHelpers.VectorNear(new DVector3(0.0, 0.0, 0.0), projection.TransformPoint(new DVector3(0.0, 0.0, 1.0)));
        MathTestHelpers.VectorNear(new DVector3(0.0, 0.0, 1.0), projection.TransformPoint(new DVector3(0.0, 0.0, 100.0)));
    }

    [Fact]
    public void CreatePerspectiveFieldOfView_MapsFrustumEdgesToNormalizedDeviceCoordinates()
    {
        var fov = Math.PI / 2.0;
        var aspect = 16.0 / 9.0;
        var near = 0.5;
        var projection = DMatrix4x4.CreatePerspectiveFieldOfView(fov, aspect, near, 100.0);
        var halfHeight = near * Math.Tan(fov * 0.5);
        var halfWidth = halfHeight * aspect;
        MathTestHelpers.VectorNear(new DVector3(1.0, 1.0, 0.0), projection.TransformPoint(new DVector3(halfWidth, halfHeight, near)), 1e-10);
        MathTestHelpers.VectorNear(new DVector3(-1.0, -1.0, 0.0), projection.TransformPoint(new DVector3(-halfWidth, -halfHeight, near)), 1e-10);
    }

    [Fact]
    public void CreatePerspectiveFieldOfView_UsesPositiveViewZAndZeroToOneDepth()
    {
        var projection = DMatrix4x4.CreatePerspectiveFieldOfView(Math.PI / 3.0, 2.0, 0.1, 1000.0);
        var behindCamera = new DVector3(0.0, 0.0, -1.0);
        Assert.True(projection.TransformPoint(behindCamera).Z > 1.0);
        var between = projection.TransformPoint(new DVector3(0.0, 0.0, 10.0));
        Assert.InRange(between.Z, 0.0, 1.0);
    }

    [Fact]
    public void CreatePerspectiveFieldOfView_RejectsInvalidParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(0.0, 1.0, 0.1, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(Math.PI, 1.0, 0.1, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(double.NaN, 1.0, 0.1, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(1.0, 0.0, 0.1, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(1.0, double.PositiveInfinity, 0.1, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(1.0, 1.0, 0.0, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(1.0, 1.0, 1.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreatePerspectiveFieldOfView(1.0, 1.0, 2.0, 1.0));
    }

    [Fact]
    public void CreateOrthographic_MapsBoundsAndDepthRange()
    {
        var projection = DMatrix4x4.CreateOrthographic(20.0, 10.0, 1.0, 11.0);
        MathTestHelpers.VectorNear(new DVector3(-1.0, -1.0, 0.0), projection.TransformPoint(new DVector3(-10.0, -5.0, 1.0)));
        MathTestHelpers.VectorNear(new DVector3(1.0, 1.0, 1.0), projection.TransformPoint(new DVector3(10.0, 5.0, 11.0)));
        MathTestHelpers.VectorNear(DVector3.Zero, projection.TransformPoint(new DVector3(0.0, 0.0, 1.0)));
    }

    [Fact]
    public void CreateOrthographic_RejectsInvalidDimensionsAndDepthRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographic(0.0, 10.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographic(10.0, -1.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographic(double.NaN, 10.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographic(10.0, 10.0, 2.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographic(10.0, 10.0, 0.0, double.PositiveInfinity));
    }

    [Fact]
    public void CreateOrthographicOffCenter_MapsEachSpecifiedBoundary()
    {
        var projection = DMatrix4x4.CreateOrthographicOffCenter(-2.0, 6.0, -4.0, 2.0, 1.0, 9.0);
        MathTestHelpers.VectorNear(new DVector3(-1.0, -1.0, 0.0), projection.TransformPoint(new DVector3(-2.0, -4.0, 1.0)));
        MathTestHelpers.VectorNear(new DVector3(1.0, 1.0, 1.0), projection.TransformPoint(new DVector3(6.0, 2.0, 9.0)));
        MathTestHelpers.VectorNear(new DVector3(0.0, 0.0, 0.5), projection.TransformPoint(new DVector3(2.0, -1.0, 5.0)));
    }

    [Fact]
    public void CreateOrthographicOffCenter_RejectsDegenerateAndNonFiniteBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographicOffCenter(1.0, 1.0, -1.0, 1.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographicOffCenter(-1.0, 1.0, 1.0, 1.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographicOffCenter(double.NaN, 1.0, -1.0, 1.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographicOffCenter(-1.0, double.PositiveInfinity, -1.0, 1.0, 0.1, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DMatrix4x4.CreateOrthographicOffCenter(-1.0, 1.0, -1.0, 1.0, 2.0, 1.0));
    }

    [Fact]
    public void CreateOrthographicOffCenter_HandlesLargeFiniteBoundsWhenCoefficientsAreRepresentable()
    {
        var projection = DMatrix4x4.CreateOrthographicOffCenter(-1e300, 1e300, -1e300, 1e300, 0.0, 10.0);
        Assert.True(double.IsFinite(projection.M11));
        Assert.True(double.IsFinite(projection.M22));
        MathTestHelpers.Near(-1.0, projection.TransformPoint(new DVector3(-1e300, -1e300, 0.0)).X);
        MathTestHelpers.Near(1.0, projection.TransformPoint(new DVector3(1e300, 1e300, 10.0)).X);
    }

    [Fact]
    public void EqualityAndHashing_CompareAllSixteenElements()
    {
        var a = DMatrix4x4.CreateTranslation(new DVector3(1.0, 2.0, 3.0));
        var b = DMatrix4x4.CreateTranslation(new DVector3(1.0, 2.0, 3.0));
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, DMatrix4x4.CreateTranslation(new DVector3(1.0, 2.0, 3.1)));
    }
}
