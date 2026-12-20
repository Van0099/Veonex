
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Veonex.Mathematics;

public readonly struct DRay
{
	public DVector3 Origin { get; }
	public DVector3 Direction { get; }

	public DRay(DVector3 origin, DVector3 direction)
	{
		if (!IsFinite(origin))
			throw new ArgumentException(
				"Ray origin must contain finite components.",
				nameof(origin));

		if (!IsFinite(direction))
			throw new ArgumentException(
				"Ray direction must contain finite components.",
				nameof(direction));

		var normalizedDirection = direction.Normalized();

		if (normalizedDirection == DVector3.Zero)
			throw new ArgumentException(
				"Ray direction must not be zero.",
				nameof(direction));

		Origin = origin;
		Direction = normalizedDirection;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public DVector3 GetPoint(double distance)
		=> Origin + Direction * distance;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Intersects(DPlane plane, out double distance)
	{
		distance = 0.0;

		var denominator = DVector3.Dot(plane.Normal, Direction);

		if (!double.IsFinite(denominator) ||
			Math.Abs(denominator) < 1e-12)
		{
			return false;
		}

		var numerator = DVector3.Dot(plane.Normal, Origin) + plane.D;

		if (!double.IsFinite(numerator))
			return false;

		var candidate = -numerator / denominator;

		if (!double.IsFinite(candidate) || candidate < 0.0)
			return false;

		distance = candidate;
		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Intersects(DAabb box, out double distance)
	{
		distance = 0.0;

		if (!IsFinite(box.Min) || !IsFinite(box.Max))
			return false;

		double tmin = double.NegativeInfinity;
		double tmax = double.PositiveInfinity;

		if (!UpdateSlab(
			Origin.X, Direction.X,
			box.Min.X, box.Max.X,
			ref tmin, ref tmax))
		{
			return false;
		}

		if (!UpdateSlab(
			Origin.Y, Direction.Y,
			box.Min.Y, box.Max.Y,
			ref tmin, ref tmax))
		{
			return false;
		}

		if (!UpdateSlab(
			Origin.Z, Direction.Z,
			box.Min.Z, box.Max.Z,
			ref tmin, ref tmax))
		{
			return false;
		}

		var candidate = tmin >= 0.0 ? tmin : tmax;

		if (!double.IsFinite(candidate) || candidate < 0.0)
			return false;

		distance = candidate;
		return true;
	}

	private static bool UpdateSlab(
		double origin,
		double direction,
		double min,
		double max,
		ref double tmin,
		ref double tmax)
	{
		if (direction == 0.0)
			return origin >= min && origin <= max;

		var t1 = (min - origin) / direction;
		var t2 = (max - origin) / direction;

		if (t1 > t2)
			(t1, t2) = (t2, t1);

		tmin = Math.Max(tmin, t1);
		tmax = Math.Min(tmax, t2);

		return tmin <= tmax;
	}

	private static bool IsFinite(in DVector3 value)
		=> double.IsFinite(value.X) &&
		   double.IsFinite(value.Y) &&
		   double.IsFinite(value.Z);

	public override string ToString()
		=> string.Create(
			CultureInfo.InvariantCulture,
			$"(Origin={Origin}, Direction={Direction})");
}
