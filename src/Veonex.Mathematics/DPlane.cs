using System.Globalization;
using System.Runtime.CompilerServices;

namespace Veonex.Mathematics;

public readonly struct DPlane : IEquatable<DPlane>
{
	public DVector3 Normal { get; }
	public double D { get; }

	public DPlane(DVector3 normal, double d)
	{
		if (!double.IsFinite(d))
			throw new ArgumentOutOfRangeException(nameof(d), "Plane offset must be finite.");

		var normalizedNormal = NormalizeNormal(normal, out var scale, out var scaledLength);
		var normalizedD = NormalizeOffset(d, scale, scaledLength);

		if (d != 0.0 && normalizedD == 0.0)
		{
			throw new ArgumentOutOfRangeException(
				nameof(d),
				"Normalized plane offset underflows double precision.");
		}

		if (!double.IsFinite(normalizedD))
		{
			throw new ArgumentOutOfRangeException(
				nameof(d),
				"Normalized plane offset must be finite.");
		}

		Normal = normalizedNormal;
		D = normalizedD;
	}

	public DPlane(DVector3 normal, DVector3 point)
	{
		if (!double.IsFinite(point.X) ||
			!double.IsFinite(point.Y) ||
			!double.IsFinite(point.Z))
		{
			throw new ArgumentOutOfRangeException(nameof(point), "Plane point must contain finite components.");
		}

		var normalizedNormal = NormalizeNormal(normal, out _, out _);
		var d = -DVector3.Dot(normalizedNormal, point);

		if (!double.IsFinite(d))
			throw new ArgumentOutOfRangeException(nameof(point), "Plane offset must be finite.");

		Normal = normalizedNormal;
		D = d;
	}

	public double SignedDistanceTo(in DVector3 point)
		=> DVector3.Dot(Normal, point) + D;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public DVector3 ProjectPoint(in DVector3 point)
		=> point - SignedDistanceTo(point) * Normal;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public DVector3 ReflectPoint(in DVector3 point)
		=> point - 2.0 * SignedDistanceTo(point) * Normal;

	private static double NormalizeOffset(
		double d,
		double scale,
		double scaledLength)
	{
		if (d == 0.0)
			return d;

		var dExponent = Math.ILogB(Math.Abs(d));
		var scaleExponent = Math.ILogB(scale);

		var dMantissa = Math.ScaleB(d, -dExponent);
		var scaleMantissa = Math.ScaleB(scale, -scaleExponent);

		var mantissa = (dMantissa / scaleMantissa) / scaledLength;
		var exponent = dExponent - scaleExponent;

		return Math.ScaleB(mantissa, exponent);
	}

	private static DVector3 NormalizeNormal(
		in DVector3 normal,
		out double scale,
		out double scaledLength)
	{
		if (!double.IsFinite(normal.X) ||
			!double.IsFinite(normal.Y) ||
			!double.IsFinite(normal.Z))
		{
			throw new ArgumentException("Plane normal must contain finite components.", nameof(normal));
		}

		scale = Math.Max(
			Math.Abs(normal.X),
			Math.Max(Math.Abs(normal.Y), Math.Abs(normal.Z)));

		if (scale == 0.0)
			throw new ArgumentException("Plane normal must not be zero.", nameof(normal));

		var scaledNormal = normal / scale;
		scaledLength = scaledNormal.Length;

		return scaledNormal / scaledLength;
	}

	public bool Equals(DPlane other)
		=> Normal == other.Normal && D.Equals(other.D);

	public override bool Equals(object? obj)
		=> obj is DPlane other && Equals(other);

	public override int GetHashCode()
		=> HashCode.Combine(Normal, D);

	public static bool operator ==(DPlane left, DPlane right)
		=> left.Equals(right);

	public static bool operator !=(DPlane left, DPlane right)
		=> !left.Equals(right);

	public override string ToString()
		=> string.Create(CultureInfo.InvariantCulture, $"(N={Normal}, D={D})");
}