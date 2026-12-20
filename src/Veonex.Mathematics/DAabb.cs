
using System.Globalization;

namespace Veonex.Mathematics;

public readonly struct DAabb : IEquatable<DAabb>
{
	public DVector3 Min { get; }
	public DVector3 Max { get; }

	public DAabb(DVector3 min, DVector3 max)
	{
		Min = DVector3.Min(min, max);
		Max = DVector3.Max(min, max);
	}

	public DVector3 Center => new(
		Midpoint(Min.X, Max.X),
		Midpoint(Min.Y, Max.Y),
		Midpoint(Min.Z, Max.Z));

	public DVector3 Size => Max - Min;

	public DVector3 Extents => new(
		HalfDifference(Min.X, Max.X),
		HalfDifference(Min.Y, Max.Y),
		HalfDifference(Min.Z, Max.Z));

	public bool Contains(in DVector3 point)
		=> point.X >= Min.X && point.X <= Max.X
		&& point.Y >= Min.Y && point.Y <= Max.Y
		&& point.Z >= Min.Z && point.Z <= Max.Z;

	public bool Intersects(in DAabb other)
		=> Min.X <= other.Max.X && Max.X >= other.Min.X
		&& Min.Y <= other.Max.Y && Max.Y >= other.Min.Y
		&& Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

	public DAabb Encapsulate(in DVector3 point)
		=> new(DVector3.Min(Min, point), DVector3.Max(Max, point));

	public DAabb Encapsulate(in DAabb other)
		=> new(
			DVector3.Min(Min, other.Min),
			DVector3.Max(Max, other.Max));

	private static double Midpoint(double minimum, double maximum)
	{
		if (minimum == maximum)
			return minimum;

		if (!double.IsFinite(minimum) || !double.IsFinite(maximum))
			return minimum * 0.5 + maximum * 0.5;

		if (minimum <= 0.0 && maximum >= 0.0)
			return minimum * 0.5 + maximum * 0.5;

		return minimum + (maximum - minimum) * 0.5;
	}

	private static double HalfDifference(double minimum, double maximum)
	{
		if (minimum == maximum)
			return 0.0;

		if (!double.IsFinite(minimum) || !double.IsFinite(maximum))
			return maximum * 0.5 - minimum * 0.5;

		if (minimum <= 0.0 && maximum >= 0.0)
			return maximum * 0.5 - minimum * 0.5;

		return (maximum - minimum) * 0.5;
	}

	public bool Equals(DAabb other)
		=> Min == other.Min && Max == other.Max;

	public override bool Equals(object? obj)
		=> obj is DAabb other && Equals(other);

	public override int GetHashCode()
		=> HashCode.Combine(Min, Max);

	public static bool operator ==(DAabb left, DAabb right)
		=> left.Equals(right);

	public static bool operator !=(DAabb left, DAabb right)
		=> !left.Equals(right);

	public override string ToString()
		=> string.Create(
			CultureInfo.InvariantCulture,
			$"(Min={Min}, Max={Max})");
}