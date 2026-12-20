using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Veonex.Mathematics;

[StructLayout(LayoutKind.Sequential)]
public readonly struct DMatrix4x4 : IEquatable<DMatrix4x4>
{
    public double M11 { get; }
    public double M12 { get; }
    public double M13 { get; }
    public double M14 { get; }
    public double M21 { get; }
    public double M22 { get; }
    public double M23 { get; }
    public double M24 { get; }
    public double M31 { get; }
    public double M32 { get; }
    public double M33 { get; }
    public double M34 { get; }
    public double M41 { get; }
    public double M42 { get; }
    public double M43 { get; }
    public double M44 { get; }

    public DMatrix4x4(
        double m11, double m12, double m13, double m14,
        double m21, double m22, double m23, double m24,
        double m31, double m32, double m33, double m34,
        double m41, double m42, double m43, double m44)
    {
        M11 = m11; M12 = m12; M13 = m13; M14 = m14;
        M21 = m21; M22 = m22; M23 = m23; M24 = m24;
        M31 = m31; M32 = m32; M33 = m33; M34 = m34;
        M41 = m41; M42 = m42; M43 = m43; M44 = m44;
    }

    public static DMatrix4x4 Identity => new(
        1.0, 0.0, 0.0, 0.0,
        0.0, 1.0, 0.0, 0.0,
        0.0, 0.0, 1.0, 0.0,
        0.0, 0.0, 0.0, 1.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateScale(double scale)
        => CreateScale(scale, scale, scale);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateScale(in DVector3 scale)
        => CreateScale(scale.X, scale.Y, scale.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateScale(double x, double y, double z)
        => new(
            x, 0.0, 0.0, 0.0,
            0.0, y, 0.0, 0.0,
            0.0, 0.0, z, 0.0,
            0.0, 0.0, 0.0, 1.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateTranslation(in DVector3 translation)
        => new(
            1.0, 0.0, 0.0, 0.0,
            0.0, 1.0, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            translation.X, translation.Y, translation.Z, 1.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateRotationX(double radians)
    {
        var s = Math.Sin(radians);
        var c = Math.Cos(radians);

        return new(
            1.0, 0.0, 0.0, 0.0,
            0.0, c, s, 0.0,
            0.0, -s, c, 0.0,
            0.0, 0.0, 0.0, 1.0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateRotationY(double radians)
    {
        var s = Math.Sin(radians);
        var c = Math.Cos(radians);

        return new(
            c, 0.0, -s, 0.0,
            0.0, 1.0, 0.0, 0.0,
            s, 0.0, c, 0.0,
            0.0, 0.0, 0.0, 1.0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateRotationZ(double radians)
    {
        var s = Math.Sin(radians);
        var c = Math.Cos(radians);

        return new(
            c, s, 0.0, 0.0,
            -s, c, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0,
            0.0, 0.0, 0.0, 1.0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateFromQuaternion(in DQuaternion quaternion)
    {
        var q = quaternion.Normalized();

        var x2 = q.X + q.X;
        var y2 = q.Y + q.Y;
        var z2 = q.Z + q.Z;

        var xx = q.X * x2;
        var yy = q.Y * y2;
        var zz = q.Z * z2;
        var xy = q.X * y2;
        var xz = q.X * z2;
        var yz = q.Y * z2;
        var wx = q.W * x2;
        var wy = q.W * y2;
        var wz = q.W * z2;

        return new DMatrix4x4(
            1.0 - (yy + zz), xy + wz, xz - wy, 0.0,
            xy - wz, 1.0 - (xx + zz), yz + wx, 0.0,
            xz + wy, yz - wx, 1.0 - (xx + yy), 0.0,
            0.0, 0.0, 0.0, 1.0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 CreateWorld(in DVector3 position, in DQuaternion rotation, in DVector3 scale)
        => CreateScale(scale) * CreateFromQuaternion(rotation) * CreateTranslation(position);


	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static DMatrix4x4 CreateLookAt(
	in DVector3 cameraPosition,
	in DVector3 cameraTarget,
	in DVector3 cameraUpVector)
	{
		if (!IsFinite(cameraPosition))
			throw new ArgumentException(
				"Camera position must contain finite components.",
				nameof(cameraPosition));

		if (!IsFinite(cameraTarget))
			throw new ArgumentException(
				"Camera target must contain finite components.",
				nameof(cameraTarget));

		if (!IsFinite(cameraUpVector))
			throw new ArgumentException(
				"Camera up vector must contain finite components.",
				nameof(cameraUpVector));

		var direction = cameraTarget - cameraPosition;

		if (!IsFinite(direction))
			throw new ArgumentException(
				"Camera direction must contain finite components.",
				nameof(cameraTarget));

		return CreateLookTo(
			cameraPosition,
			direction,
			cameraUpVector);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static DMatrix4x4 CreateLookTo(
		in DVector3 cameraPosition,
		in DVector3 cameraDirection,
		in DVector3 cameraUpVector)
	{
		if (!IsFinite(cameraPosition))
			throw new ArgumentException(
				"Camera position must contain finite components.",
				nameof(cameraPosition));

		if (!IsFinite(cameraDirection))
			throw new ArgumentException(
				"Camera direction must contain finite components.",
				nameof(cameraDirection));

		if (!IsFinite(cameraUpVector))
			throw new ArgumentException(
				"Camera up vector must contain finite components.",
				nameof(cameraUpVector));

		var forward = cameraDirection.Normalized();

		if (forward == DVector3.Zero)
			throw new ArgumentException(
				"Camera direction must not be zero.",
				nameof(cameraDirection));

		var upReference = cameraUpVector.Normalized();

		if (upReference == DVector3.Zero)
			throw new ArgumentException(
				"Camera up vector must not be zero.",
				nameof(cameraUpVector));

		var rightUnnormalized = DVector3.Cross(upReference, forward);

		if (rightUnnormalized.Length <= 1e-12)
			throw new ArgumentException(
				"Camera up vector must not be parallel to the viewing direction.",
				nameof(cameraUpVector));

		var right = rightUnnormalized.Normalized();
		var up = DVector3.Cross(forward, right).Normalized();

		return new DMatrix4x4(
			right.X, up.X, forward.X, 0.0,
			right.Y, up.Y, forward.Y, 0.0,
			right.Z, up.Z, forward.Z, 0.0,

			-DVector3.Dot(right, cameraPosition),
			-DVector3.Dot(up, cameraPosition),
			-DVector3.Dot(forward, cameraPosition),
			1.0);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static DMatrix4x4 CreatePerspectiveFieldOfView(
		double fieldOfView,
		double aspectRatio,
		double nearPlaneDistance,
		double farPlaneDistance)
	{
		if (!double.IsFinite(fieldOfView) ||
			fieldOfView <= 0.0 ||
			fieldOfView >= Math.PI)
		{
			throw new ArgumentOutOfRangeException(nameof(fieldOfView));
		}

		if (!double.IsFinite(aspectRatio) || aspectRatio <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(aspectRatio));

		if (!double.IsFinite(nearPlaneDistance) || nearPlaneDistance <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(nearPlaneDistance));

		if (!double.IsFinite(farPlaneDistance) ||
			farPlaneDistance <= nearPlaneDistance)
		{
			throw new ArgumentOutOfRangeException(nameof(farPlaneDistance));
		}

		var tangent = Math.Tan(fieldOfView * 0.5);

		if (!double.IsFinite(tangent) || tangent <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(fieldOfView));

		var yScale = 1.0 / tangent;
		var xScale = yScale / aspectRatio;

		if (!double.IsFinite(yScale))
			throw new ArgumentOutOfRangeException(nameof(fieldOfView));

		if (!double.IsFinite(xScale))
			throw new ArgumentOutOfRangeException(nameof(aspectRatio));

		var depthDenominator = 1.0 - nearPlaneDistance / farPlaneDistance;

		if (!double.IsFinite(depthDenominator) || depthDenominator <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(farPlaneDistance));

		var depthScale = 1.0 / depthDenominator;
		var depthOffset = -nearPlaneDistance / depthDenominator;

		if (!double.IsFinite(depthScale) || !double.IsFinite(depthOffset))
			throw new ArgumentOutOfRangeException(nameof(farPlaneDistance));

		return new DMatrix4x4(
			xScale, 0.0, 0.0, 0.0,
			0.0, yScale, 0.0, 0.0,
			0.0, 0.0, depthScale, 1.0,
			0.0, 0.0, depthOffset, 0.0);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static DMatrix4x4 CreateOrthographic(
		double width,
		double height,
		double nearPlaneDistance,
		double farPlaneDistance)
	{
		if (!double.IsFinite(width) || width <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(width));

		if (!double.IsFinite(height) || height <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(height));

		if (!double.IsFinite(nearPlaneDistance))
			throw new ArgumentOutOfRangeException(nameof(nearPlaneDistance));

		if (!double.IsFinite(farPlaneDistance) ||
			farPlaneDistance <= nearPlaneDistance)
		{
			throw new ArgumentOutOfRangeException(nameof(farPlaneDistance));
		}

		var xScale = 2.0 / width;
		var yScale = 2.0 / height;

		if (!double.IsFinite(xScale))
			throw new ArgumentOutOfRangeException(nameof(width));

		if (!double.IsFinite(yScale))
			throw new ArgumentOutOfRangeException(nameof(height));

		if (!TryGetRangeFactors(
			nearPlaneDistance,
			farPlaneDistance,
			out var depthScale,
			out var depthOffset))
		{
			throw new ArgumentOutOfRangeException(
				nameof(farPlaneDistance),
				"Depth range produces non-finite projection coefficients.");
		}

		return new DMatrix4x4(
			xScale, 0.0, 0.0, 0.0,
			0.0, yScale, 0.0, 0.0,
			0.0, 0.0, depthScale, 0.0,
			0.0, 0.0, depthOffset, 1.0);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static DMatrix4x4 CreateOrthographicOffCenter(
		double left,
		double right,
		double bottom,
		double top,
		double nearPlaneDistance,
		double farPlaneDistance)
	{
		if (!double.IsFinite(left))
			throw new ArgumentOutOfRangeException(nameof(left));

		if (!double.IsFinite(right) || right <= left)
			throw new ArgumentOutOfRangeException(nameof(right));

		if (!double.IsFinite(bottom))
			throw new ArgumentOutOfRangeException(nameof(bottom));

		if (!double.IsFinite(top) || top <= bottom)
			throw new ArgumentOutOfRangeException(nameof(top));

		if (!double.IsFinite(nearPlaneDistance))
			throw new ArgumentOutOfRangeException(nameof(nearPlaneDistance));

		if (!double.IsFinite(farPlaneDistance) ||
			farPlaneDistance <= nearPlaneDistance)
		{
			throw new ArgumentOutOfRangeException(nameof(farPlaneDistance));
		}

		if (!TryGetRangeFactors(
			left,
			right,
			out var inverseWidth,
			out _))
		{
			throw new ArgumentOutOfRangeException(nameof(right));
		}

		if (!TryGetRangeFactors(
			bottom,
			top,
			out var inverseHeight,
			out _))
		{
			throw new ArgumentOutOfRangeException(nameof(top));
		}

		if (!TryGetCenteredOffset(left, right, out var xOffset))
			throw new ArgumentOutOfRangeException(nameof(left));

		if (!TryGetCenteredOffset(bottom, top, out var yOffset))
			throw new ArgumentOutOfRangeException(nameof(bottom));

		if (!TryGetRangeFactors(
			nearPlaneDistance,
			farPlaneDistance,
			out var depthScale,
			out var depthOffset))
		{
			throw new ArgumentOutOfRangeException(nameof(farPlaneDistance));
		}

		var xScale = 2.0 * inverseWidth;
		var yScale = 2.0 * inverseHeight;

		if (!double.IsFinite(xScale))
			throw new ArgumentOutOfRangeException(nameof(right));

		if (!double.IsFinite(yScale))
			throw new ArgumentOutOfRangeException(nameof(top));

		return new DMatrix4x4(
			xScale, 0.0, 0.0, 0.0,
			0.0, yScale, 0.0, 0.0,
			0.0, 0.0, depthScale, 0.0,
			xOffset, yOffset, depthOffset, 1.0);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 Transpose(in DMatrix4x4 matrix)
        => new(
            matrix.M11, matrix.M21, matrix.M31, matrix.M41,
            matrix.M12, matrix.M22, matrix.M32, matrix.M42,
            matrix.M13, matrix.M23, matrix.M33, matrix.M43,
            matrix.M14, matrix.M24, matrix.M34, matrix.M44);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool Invert(in DMatrix4x4 matrix, out DMatrix4x4 result)
	{
		Span<double> source = stackalloc double[16]
		{
		matrix.M11, matrix.M12, matrix.M13, matrix.M14,
		matrix.M21, matrix.M22, matrix.M23, matrix.M24,
		matrix.M31, matrix.M32, matrix.M33, matrix.M34,
		matrix.M41, matrix.M42, matrix.M43, matrix.M44
	};

		Span<double> rowScales = stackalloc double[4];
		Span<double> a = stackalloc double[32];

		for (int row = 0; row < 4; row++)
		{
			int offset = row * 4;

			double scale = 0.0;

			for (int col = 0; col < 4; col++)
			{
				double value = source[offset + col];

				if (!double.IsFinite(value))
				{
					result = default;
					return false;
				}

				scale = Math.Max(scale, Math.Abs(value));
			}

			if (scale == 0.0)
			{
				result = default;
				return false;
			}

			rowScales[row] = scale;

			int augmentedOffset = row * 8;

			for (int col = 0; col < 4; col++)
				a[augmentedOffset + col] = source[offset + col] / scale;

			for (int col = 0; col < 4; col++)
				a[augmentedOffset + 4 + col] = row == col ? 1.0 : 0.0;
		}

		for (int col = 0; col < 4; col++)
		{
			int pivotRow = col;
			double pivotAbs = Math.Abs(a[pivotRow * 8 + col]);

			for (int row = col + 1; row < 4; row++)
			{
				double candidate = Math.Abs(a[row * 8 + col]);

				if (candidate > pivotAbs)
				{
					pivotAbs = candidate;
					pivotRow = row;
				}
			}

			if (pivotAbs == 0.0)
			{
				result = default;
				return false;
			}

			if (pivotRow != col)
			{
				int first = col * 8;
				int second = pivotRow * 8;

				for (int i = 0; i < 8; i++)
					(a[first + i], a[second + i]) =
						(a[second + i], a[first + i]);
			}

			int pivotOffset = col * 8;
			double pivot = a[pivotOffset + col];

			for (int i = 0; i < 8; i++)
			{
				a[pivotOffset + i] /= pivot;

				if (!double.IsFinite(a[pivotOffset + i]))
				{
					result = default;
					return false;
				}
			}

			for (int row = 0; row < 4; row++)
			{
				if (row == col)
					continue;

				int rowOffset = row * 8;
				double factor = a[rowOffset + col];

				if (factor == 0.0)
					continue;

				for (int i = 0; i < 8; i++)
				{
					a[rowOffset + i] -= factor * a[pivotOffset + i];

					if (!double.IsFinite(a[rowOffset + i]))
					{
						result = default;
						return false;
					}
				}

				a[rowOffset + col] = 0.0;
			}
		}

		Span<double> inverse = stackalloc double[16];

		for (int row = 0; row < 4; row++)
		{
			for (int col = 0; col < 4; col++)
			{
				double value =
					a[row * 8 + 4 + col] / rowScales[col];

				if (!double.IsFinite(value))
				{
					result = default;
					return false;
				}

				inverse[row * 4 + col] = value;
			}
		}

		result = new DMatrix4x4(
			inverse[0], inverse[1], inverse[2], inverse[3],
			inverse[4], inverse[5], inverse[6], inverse[7],
			inverse[8], inverse[9], inverse[10], inverse[11],
			inverse[12], inverse[13], inverse[14], inverse[15]);

		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public DVector3 TransformPoint(in DVector3 point)
	{
		if (!TryTransformPoint(point, out var result))
		{
			throw new InvalidOperationException(
				"The matrix cannot transform the point into a finite Cartesian position.");
		}

		return result;
	}

	public bool TryTransformPoint(
		in DVector3 point,
		out DVector3 result)
	{
		result = default;

		if (!IsFinite(point))
			return false;

		var x = point.X * M11 + point.Y * M21 + point.Z * M31 + M41;
		var y = point.X * M12 + point.Y * M22 + point.Z * M32 + M42;
		var z = point.X * M13 + point.Y * M23 + point.Z * M33 + M43;
		var w = point.X * M14 + point.Y * M24 + point.Z * M34 + M44;

		if (!double.IsFinite(w) || w == 0.0)
			return false;

		if (w != 1.0)
		{
			x /= w;
			y /= w;
			z /= w;
		}

		var transformed = new DVector3(x, y, z);

		if (!IsFinite(transformed))
			return false;

		result = transformed;
		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DVector3 TransformVector(in DVector3 vector)
        => new(
            vector.X * M11 + vector.Y * M21 + vector.Z * M31,
            vector.X * M12 + vector.Y * M22 + vector.Z * M32,
            vector.X * M13 + vector.Y * M23 + vector.Z * M33);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public DVector3 TransformNormal(in DVector3 normal)
	{
		if (!TryTransformNormal(normal, out var result))
		{
			throw new InvalidOperationException(
				"The matrix cannot produce a finite transformed normal.");
		}

		return result;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool TryTransformNormal(
		in DVector3 normal,
		out DVector3 result)
	{
		if (!IsFinite(normal) || !Invert(this, out var inverted))
		{
			result = default;
			return false;
		}

		var transposed = Transpose(inverted);
		var transformed = transposed.TransformVector(normal);

		if (!IsFinite(transformed))
		{
			result = default;
			return false;
		}

		result = transformed;
		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DMatrix4x4 operator *(in DMatrix4x4 left, in DMatrix4x4 right)
    {
        return new DMatrix4x4(
            left.M11 * right.M11 + left.M12 * right.M21 + left.M13 * right.M31 + left.M14 * right.M41,
            left.M11 * right.M12 + left.M12 * right.M22 + left.M13 * right.M32 + left.M14 * right.M42,
            left.M11 * right.M13 + left.M12 * right.M23 + left.M13 * right.M33 + left.M14 * right.M43,
            left.M11 * right.M14 + left.M12 * right.M24 + left.M13 * right.M34 + left.M14 * right.M44,

            left.M21 * right.M11 + left.M22 * right.M21 + left.M23 * right.M31 + left.M24 * right.M41,
            left.M21 * right.M12 + left.M22 * right.M22 + left.M23 * right.M32 + left.M24 * right.M42,
            left.M21 * right.M13 + left.M22 * right.M23 + left.M23 * right.M33 + left.M24 * right.M43,
            left.M21 * right.M14 + left.M22 * right.M24 + left.M23 * right.M34 + left.M24 * right.M44,

            left.M31 * right.M11 + left.M32 * right.M21 + left.M33 * right.M31 + left.M34 * right.M41,
            left.M31 * right.M12 + left.M32 * right.M22 + left.M33 * right.M32 + left.M34 * right.M42,
            left.M31 * right.M13 + left.M32 * right.M23 + left.M33 * right.M33 + left.M34 * right.M43,
            left.M31 * right.M14 + left.M32 * right.M24 + left.M33 * right.M34 + left.M34 * right.M44,

            left.M41 * right.M11 + left.M42 * right.M21 + left.M43 * right.M31 + left.M44 * right.M41,
            left.M41 * right.M12 + left.M42 * right.M22 + left.M43 * right.M32 + left.M44 * right.M42,
            left.M41 * right.M13 + left.M42 * right.M23 + left.M43 * right.M33 + left.M44 * right.M43,
            left.M41 * right.M14 + left.M42 * right.M24 + left.M43 * right.M34 + left.M44 * right.M44);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DVector4 operator *(in DMatrix4x4 matrix, in DVector4 vector)
        => new(
            vector.X * matrix.M11 + vector.Y * matrix.M21 + vector.Z * matrix.M31 + vector.W * matrix.M41,
            vector.X * matrix.M12 + vector.Y * matrix.M22 + vector.Z * matrix.M32 + vector.W * matrix.M42,
            vector.X * matrix.M13 + vector.Y * matrix.M23 + vector.Z * matrix.M33 + vector.W * matrix.M43,
            vector.X * matrix.M14 + vector.Y * matrix.M24 + vector.Z * matrix.M34 + vector.W * matrix.M44);

	private static bool TryGetRangeFactors(
	double start,
	double end,
	out double inverseRange,
	out double negativeStartOverRange)
	{
		var range = end - start;

		if (double.IsFinite(range))
		{
			inverseRange = 1.0 / range;
			negativeStartOverRange = -start / range;
		}
		else
		{
			var halfRange = end * 0.5 - start * 0.5;

			inverseRange = 0.5 / halfRange;

			var scale = Math.Max(
				Math.Abs(start),
				Math.Abs(end));

			var normalizedStart = start / scale;
			var normalizedRange = end / scale - normalizedStart;

			negativeStartOverRange =
				-normalizedStart / normalizedRange;
		}

		return double.IsFinite(inverseRange) &&
			   double.IsFinite(negativeStartOverRange);
	}

	private static bool TryGetCenteredOffset(
		double minimum,
		double maximum,
		out double offset)
	{
		var scale = Math.Max(
			Math.Abs(minimum),
			Math.Abs(maximum));

		if (scale == 0.0)
		{
			offset = 0.0;
			return false;
		}

		var normalizedMinimum = minimum / scale;
		var normalizedMaximum = maximum / scale;

		offset =
			-(normalizedMinimum + normalizedMaximum) /
			(normalizedMaximum - normalizedMinimum);

		return double.IsFinite(offset);
	}

	private static bool IsFinite(in DVector3 value)
		=> double.IsFinite(value.X) &&
		   double.IsFinite(value.Y) &&
		   double.IsFinite(value.Z);

	public bool Equals(DMatrix4x4 other)
        => M11.Equals(other.M11) && M12.Equals(other.M12) && M13.Equals(other.M13) && M14.Equals(other.M14)
        && M21.Equals(other.M21) && M22.Equals(other.M22) && M23.Equals(other.M23) && M24.Equals(other.M24)
        && M31.Equals(other.M31) && M32.Equals(other.M32) && M33.Equals(other.M33) && M34.Equals(other.M34)
        && M41.Equals(other.M41) && M42.Equals(other.M42) && M43.Equals(other.M43) && M44.Equals(other.M44);

    public override bool Equals(object? obj) => obj is DMatrix4x4 other && Equals(other);

    public override int GetHashCode()
    {
        HashCode hash = new();

        hash.Add(M11); hash.Add(M12); hash.Add(M13); hash.Add(M14);
        hash.Add(M21); hash.Add(M22); hash.Add(M23); hash.Add(M24);
        hash.Add(M31); hash.Add(M32); hash.Add(M33); hash.Add(M34);
        hash.Add(M41); hash.Add(M42); hash.Add(M43); hash.Add(M44);

        return hash.ToHashCode();
    }

    public static bool operator ==(DMatrix4x4 left, DMatrix4x4 right) => left.Equals(right);
    public static bool operator !=(DMatrix4x4 left, DMatrix4x4 right) => !left.Equals(right);

    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture,
            $"[{M11}, {M12}, {M13}, {M14}] [{M21}, {M22}, {M23}, {M24}] [{M31}, {M32}, {M33}, {M34}] [{M41}, {M42}, {M43}, {M44}]");
}
