using System;
using Veonex.Mathematics;

namespace Veonex.Game;

/// <summary>
/// Specialized Wheat shader vertex convention. The normal direction remains the
/// shading normal; its magnitude stores the normalized local blade-height weight.
/// </summary>
internal static class WheatVertexEncoding
{
	public const double HeightWeightOffset = 0.5;
	public const double BaseNormalMagnitude = 1.0;
	public const double HeightWeightScale = 1.0;

	public static DVector3 EncodeNormal(DVector3 normal, double localY)
	{
		if (!double.IsFinite(normal.X) || !double.IsFinite(normal.Y) || !double.IsFinite(normal.Z))
			throw new ArgumentOutOfRangeException(nameof(normal));
		if (!double.IsFinite(localY))
			throw new ArgumentOutOfRangeException(nameof(localY));

		double lengthSquared = normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z;
		if (!double.IsFinite(lengthSquared) || lengthSquared <= 1e-20)
			throw new ArgumentOutOfRangeException(nameof(normal));

		double inverseLength = 1.0 / Math.Sqrt(lengthSquared);
		double heightWeight = Math.Clamp(localY + HeightWeightOffset, 0.0, 1.0);
		double encodedMagnitude = BaseNormalMagnitude + heightWeight * HeightWeightScale;
		return new DVector3(
			normal.X * inverseLength * encodedMagnitude,
			normal.Y * inverseLength * encodedMagnitude,
			normal.Z * inverseLength * encodedMagnitude);
	}
}
