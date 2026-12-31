using System;
using System.Collections.Generic;
using System.Threading;

namespace Veonex.Game;

internal readonly record struct WheatPlantSeed(
	WheatCellCoordinate Cell,
	double WorldX,
	double WorldZ,
	double GroundY,
	float Scale,
	float YawRadians);

/// <summary>
/// Builds CPU-only placement candidates. It reads deterministic Terrain heights,
/// but does not schedule work, own reservations, mutate Scene, or create GPU data.
/// </summary>
internal static class WheatSeedGenerator
{
	public static WheatPlantSeed[]? Build(
		Terrain terrain,
		WheatPlacement placement,
		double centerX,
		double centerZ,
		double oldCenterX,
		double oldCenterZ,
		bool hasOldCoverage,
		double loadDistance,
		int initialCapacity,
		int maximumCandidateCount,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(terrain);
		ArgumentNullException.ThrowIfNull(placement);
		if (!double.IsFinite(loadDistance) || loadDistance <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(loadDistance));
		if (initialCapacity < 0)
			throw new ArgumentOutOfRangeException(nameof(initialCapacity));
		if (maximumCandidateCount <= 0)
			throw new ArgumentOutOfRangeException(nameof(maximumCandidateCount));

		List<WheatPlantSeed> seeds = new(initialCapacity);
		int visited = 0;
		VisitNewCoverageCells(
			placement,
			centerX,
			centerZ,
			oldCenterX,
			oldCenterZ,
			hasOldCoverage,
			loadDistance,
			cell =>
			{
				if ((visited++ & 511) == 0 && cancellationToken.IsCancellationRequested)
					return;

				placement.GetCellWorldPosition(cell, out double worldX, out double worldZ);
				if (!placement.TryGetLod(cell.X, cell.Z, worldX, worldZ, centerX, centerZ, out _))
					return;

				double scale = placement.GetScale(cell.X, cell.Z);
				double yaw = placement.GetYawRadians(cell.X, cell.Z);
				double groundY = terrain.GetHeight(worldX, worldZ);
				if (seeds.Count >= maximumCandidateCount)
				{
					throw new InvalidOperationException(
						$"Plant build exceeded its reserved candidate bound of {maximumCandidateCount:N0}.");
				}

				seeds.Add(new WheatPlantSeed(
					cell,
					worldX,
					worldZ,
					groundY,
					(float)scale,
					(float)yaw));
			},
			cancellationToken);

		if (cancellationToken.IsCancellationRequested)
			return null;

		seeds.Sort(new SeedDistanceComparer(centerX, centerZ));
		return seeds.ToArray();
	}

	private static void VisitNewCoverageCells(
		WheatPlacement placement,
		double centerX,
		double centerZ,
		double oldCenterX,
		double oldCenterZ,
		bool hasOldCoverage,
		double radius,
		Action<WheatCellCoordinate> visitor,
		CancellationToken cancellationToken)
	{
		double radiusSquared = radius * radius;
		double jitterBound = placement.Jitter * placement.Spacing * 0.5;
		long minX = placement.MinimumCellIndex(centerX - radius, jitterBound, placement.CenterX) - 1;
		long maxX = placement.MaximumCellIndex(centerX + radius, jitterBound, placement.CenterX) + 1;

		for (long cellX = minX; cellX <= maxX; cellX++)
		{
			if (((cellX - minX) & 63) == 0 && cancellationToken.IsCancellationRequested)
				return;

			double worldX = placement.GetCellWorldX(cellX);
			double dxNew = worldX - centerX;
			double dxNewSquared = dxNew * dxNew;
			if (dxNewSquared > radiusSquared)
				continue;

			double newHalf = Math.Sqrt(Math.Max(0.0, radiusSquared - dxNewSquared));
			long minZ = placement.MinimumCellIndex(centerZ - newHalf, jitterBound, placement.CenterZ) - 1;
			long maxZ = placement.MaximumCellIndex(centerZ + newHalf, jitterBound, placement.CenterZ) + 1;
			long certainOldMin = 1;
			long certainOldMax = 0;

			if (hasOldCoverage)
			{
				double dxOld = worldX - oldCenterX;
				double dxOldSquared = dxOld * dxOld;
				if (dxOldSquared < radiusSquared)
				{
					double oldHalf = Math.Sqrt(radiusSquared - dxOldSquared);
					certainOldMin = placement.MinimumCellIndex(oldCenterZ - oldHalf + jitterBound, 0.0, placement.CenterZ);
					certainOldMax = placement.MaximumCellIndex(oldCenterZ + oldHalf - jitterBound, 0.0, placement.CenterZ);
				}
			}

			VisitNewCoverageZRange(
				placement, cellX, worldX, minZ, Math.Min(maxZ, certainOldMin - 1),
				centerX, centerZ, oldCenterX, oldCenterZ, hasOldCoverage, radiusSquared, visitor, cancellationToken);
			VisitNewCoverageZRange(
				placement, cellX, worldX, Math.Max(minZ, certainOldMax + 1), maxZ,
				centerX, centerZ, oldCenterX, oldCenterZ, hasOldCoverage, radiusSquared, visitor, cancellationToken);
		}
	}

	private static void VisitNewCoverageZRange(
		WheatPlacement placement,
		long cellX,
		double worldX,
		long minZ,
		long maxZ,
		double centerX,
		double centerZ,
		double oldCenterX,
		double oldCenterZ,
		bool hasOldCoverage,
		double radiusSquared,
		Action<WheatCellCoordinate> visitor,
		CancellationToken cancellationToken)
	{
		if (minZ > maxZ)
			return;

		for (long cellZ = minZ; cellZ <= maxZ; cellZ++)
		{
			if ((cellZ & 127) == 0 && cancellationToken.IsCancellationRequested)
				return;

			double worldZ = placement.GetCellWorldZ(cellZ);
			double dxNew = worldX - centerX;
			double dzNew = worldZ - centerZ;
			if (dxNew * dxNew + dzNew * dzNew > radiusSquared)
				continue;

			if (hasOldCoverage)
			{
				double dxOld = worldX - oldCenterX;
				double dzOld = worldZ - oldCenterZ;
				if (dxOld * dxOld + dzOld * dzOld <= radiusSquared)
					continue;
			}

			visitor(new WheatCellCoordinate(cellX, cellZ));
		}
	}

	private sealed class SeedDistanceComparer : IComparer<WheatPlantSeed>
	{
		private readonly double _centerX;
		private readonly double _centerZ;

		public SeedDistanceComparer(double centerX, double centerZ)
		{
			_centerX = centerX;
			_centerZ = centerZ;
		}

		public int Compare(WheatPlantSeed left, WheatPlantSeed right)
		{
			double leftX = left.WorldX - _centerX;
			double leftZ = left.WorldZ - _centerZ;
			double rightX = right.WorldX - _centerX;
			double rightZ = right.WorldZ - _centerZ;
			int distanceComparison = (leftX * leftX + leftZ * leftZ).CompareTo(rightX * rightX + rightZ * rightZ);
			if (distanceComparison != 0)
				return distanceComparison;

			int xComparison = left.Cell.X.CompareTo(right.Cell.X);
			return xComparison != 0 ? xComparison : left.Cell.Z.CompareTo(right.Cell.Z);
		}
	}
}
