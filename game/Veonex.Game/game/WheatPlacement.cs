using System;

namespace Veonex.Game;

internal readonly record struct WheatCellCoordinate(long X, long Z);

internal readonly record struct WheatPlacementLod(double StartDistance, double Density);

/// <summary>
/// Pure deterministic placement and radial LOD classification for a WheatField.
/// This type has no Scene, Terrain, renderer, scheduler, or resource ownership.
/// </summary>
internal sealed class WheatPlacement
{
	private const double DegreesToRadians = Math.PI / 180.0;

	private const ulong PositionXSalt = 0xA24BAED4963EE407UL;
	private const ulong PositionZSalt = 0x9FB21C651E98DF25UL;
	private const ulong RotationSalt = 0xC13FA9A902A6328FUL;
	private const ulong ScaleSalt = 0x91E10DA5C79E7B1DUL;
	private const ulong EmptyCellSalt = 0xDB4F0B9175AE2165UL;
	private const ulong LodDensitySalt = 0xB7E151628AED2A6BUL;

	private readonly double _centerX;
	private readonly double _centerZ;
	private readonly double _spacing;
	private readonly double _jitter;
	private readonly double _emptyCellProbability;
	private readonly double _minimumScale;
	private readonly double _maximumScale;
	private readonly double _minimumYaw;
	private readonly double _maximumYaw;
	private readonly ulong _seed;
	private readonly WheatPlacementLod[] _lods;

	public double CenterX => _centerX;
	public double CenterZ => _centerZ;
	public double Spacing => _spacing;
	public double Jitter => _jitter;

	public WheatPlacement(WheatFieldSettings settings, ReadOnlySpan<WheatPlacementLod> lods)
	{
		ArgumentNullException.ThrowIfNull(settings);
		if (lods.IsEmpty)
			throw new ArgumentException("At least one LOD rule is required.", nameof(lods));

		_centerX = settings.CenterX;
		_centerZ = settings.CenterZ;
		_spacing = settings.Spacing;
		_jitter = settings.Jitter;
		_emptyCellProbability = settings.EmptyCellProbability;
		_minimumScale = settings.MinimumScale;
		_maximumScale = settings.MaximumScale;
		_minimumYaw = settings.MinimumYaw;
		_maximumYaw = settings.MaximumYaw;
		_seed = settings.Seed;
		_lods = lods.ToArray();
	}

	public void GetCellWorldPosition(WheatCellCoordinate cell, out double worldX, out double worldZ)
	{
		double jitterX = (Hash01(cell.X, 0, PositionXSalt) - 0.5) * _jitter;
		double jitterZ = (Hash01(0, cell.Z, PositionZSalt) - 0.5) * _jitter;
		worldX = _centerX + (cell.X + 0.5 + jitterX) * _spacing;
		worldZ = _centerZ + (cell.Z + 0.5 + jitterZ) * _spacing;
	}

	public double GetCellWorldX(long cellX)
	{
		double jitter = (Hash01(cellX, 0, PositionXSalt) - 0.5) * _jitter;
		return _centerX + (cellX + 0.5 + jitter) * _spacing;
	}

	public double GetCellWorldZ(long cellZ)
	{
		double jitter = (Hash01(0, cellZ, PositionZSalt) - 0.5) * _jitter;
		return _centerZ + (cellZ + 0.5 + jitter) * _spacing;
	}

	public long MinimumCellIndex(double worldMinimum, double jitterBound, double origin) =>
		checked((long)Math.Ceiling((worldMinimum - jitterBound - origin) / _spacing - 0.5));

	public long MaximumCellIndex(double worldMaximum, double jitterBound, double origin) =>
		checked((long)Math.Floor((worldMaximum + jitterBound - origin) / _spacing - 0.5));

	public WheatCellCoordinate GetCellCoordinate(float localX, float localZ) => new(
		checked((long)Math.Floor(localX / _spacing)),
		checked((long)Math.Floor(localZ / _spacing)));

	public double GetScale(long cellX, long cellZ) =>
		Lerp(_minimumScale, _maximumScale, Hash01(cellX, cellZ, ScaleSalt));

	public double GetYawRadians(long cellX, long cellZ) =>
		Lerp(_minimumYaw, _maximumYaw, Hash01(cellX, cellZ, RotationSalt)) * DegreesToRadians;

	public bool TryGetLod(
		long cellX,
		long cellZ,
		double worldX,
		double worldZ,
		double centerX,
		double centerZ,
		out int lodIndex)
	{
		if (Hash01(cellX, cellZ, EmptyCellSalt) < _emptyCellProbability)
		{
			lodIndex = -1;
			return false;
		}

		double dx = worldX - centerX;
		double dz = worldZ - centerZ;
		lodIndex = FindPlantLod(dx * dx + dz * dz);
		return Hash01(cellX, cellZ, LodDensitySalt) < _lods[lodIndex].Density;
	}

	private int FindPlantLod(double distanceSquared)
	{
		int result = 0;
		for (int i = 1; i < _lods.Length; i++)
		{
			double boundary = _lods[i].StartDistance;
			if (distanceSquared < boundary * boundary)
				break;

			result = i;
		}

		return result;
	}

	private double Hash01(long x, long z, ulong salt)
	{
		ulong value = HashBits(x, z, salt);
		return (value >> 11) * (1.0 / 9007199254740992.0);
	}

	private ulong HashBits(long x, long z, ulong salt)
	{
		unchecked
		{
			ulong value = (ulong)x * 0x9E3779B185EBCA87UL;
			value ^= (ulong)z * 0xC2B2AE3D27D4EB4FUL;
			value ^= _seed;
			value ^= salt;
			value ^= value >> 30;
			value *= 0xBF58476D1CE4E5B9UL;
			value ^= value >> 27;
			value *= 0x94D049BB133111EBUL;
			value ^= value >> 31;
			return value;
		}
	}

	private static double Lerp(double minimum, double maximum, double amount) =>
		minimum + (maximum - minimum) * amount;
}
