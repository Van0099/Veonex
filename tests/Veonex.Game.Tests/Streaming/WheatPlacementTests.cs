using Veonex.Game;

namespace Veonex.Game.Tests.Streaming;

public sealed class WheatPlacementTests
{
	[Fact]
	public void SameSeedAndSettings_ProduceIdenticalPlacementAndLodResults()
	{
		WheatFieldSettings settings = CreateSettings(0xD1B54A32D192ED03UL);
		WheatPlacementLod[] lods =
		[
			new WheatPlacementLod(0.0, 1.0),
			new WheatPlacementLod(12.0, 0.55),
			new WheatPlacementLod(40.0, 0.4),
			new WheatPlacementLod(96.0, 0.2)
		];
		WheatPlacement first = new(settings, lods);
		WheatPlacement second = new(settings, lods);

		(long X, long Z)[] cells =
		[
			(-512, -1024),
			(-17, 23),
			(-1, -1),
			(0, 0),
			(1, 1),
			(127, -255),
			(4096, 8192)
		];

		foreach ((long x, long z) in cells)
		{
			WheatCellCoordinate cell = new(x, z);
			first.GetCellWorldPosition(cell, out double firstWorldX, out double firstWorldZ);
			second.GetCellWorldPosition(cell, out double secondWorldX, out double secondWorldZ);

			Assert.Equal(firstWorldX, secondWorldX);
			Assert.Equal(firstWorldZ, secondWorldZ);
			Assert.Equal(first.GetScale(x, z), second.GetScale(x, z));
			Assert.Equal(first.GetYawRadians(x, z), second.GetYawRadians(x, z));

			bool firstHasLod = first.TryGetLod(x, z, firstWorldX, firstWorldZ, 3.0, -7.0, out int firstLod);
			bool secondHasLod = second.TryGetLod(x, z, secondWorldX, secondWorldZ, 3.0, -7.0, out int secondLod);
			Assert.Equal(firstHasLod, secondHasLod);
			Assert.Equal(firstLod, secondLod);
		}
	}

	[Fact]
	public void DifferentSeeds_ChangeDeterministicPlacementVariation()
	{
		WheatPlacement first = CreatePlacement(1);
		WheatPlacement second = CreatePlacement(2);
		bool foundDifference = false;

		for (long x = -16; x <= 16 && !foundDifference; x++)
		{
			for (long z = -16; z <= 16; z++)
			{
				first.GetCellWorldPosition(new WheatCellCoordinate(x, z), out double firstX, out double firstZ);
				second.GetCellWorldPosition(new WheatCellCoordinate(x, z), out double secondX, out double secondZ);

				if (firstX != secondX || firstZ != secondZ ||
					first.GetScale(x, z) != second.GetScale(x, z) ||
					first.GetYawRadians(x, z) != second.GetYawRadians(x, z))
				{
					foundDifference = true;
					break;
				}
			}
		}

		Assert.True(foundDifference);
	}

	[Fact]
	public void RadialLodSelection_ChangesAtConfiguredBoundaries()
	{
		WheatPlacement placement = new(
			CreateSettings(123, emptyCellProbability: 0.0),
			[
				new WheatPlacementLod(0.0, 1.0),
				new WheatPlacementLod(10.0, 1.0),
				new WheatPlacementLod(20.0, 1.0)
			]);

		Assert.True(placement.TryGetLod(1, 2, 9.999, 0.0, 0.0, 0.0, out int inner));
		Assert.True(placement.TryGetLod(1, 2, 10.0, 0.0, 0.0, 0.0, out int middle));
		Assert.True(placement.TryGetLod(1, 2, 20.0, 0.0, 0.0, 0.0, out int outer));

		Assert.Equal(0, inner);
		Assert.Equal(1, middle);
		Assert.Equal(2, outer);
	}

	[Fact]
	public void CellCoordinates_UseFloorForNegativeLocalPositions()
	{
		WheatPlacement placement = CreatePlacement(123);

		Assert.Equal(new WheatCellCoordinate(-1, -2), placement.GetCellCoordinate(-0.01f, -0.99f));
		Assert.Equal(new WheatCellCoordinate(-2, -3), placement.GetCellCoordinate(-1.01f, -1.99f));
		Assert.Equal(new WheatCellCoordinate(0, 0), placement.GetCellCoordinate(0.0f, 0.0f));
	}

	private static WheatPlacement CreatePlacement(ulong seed) => new(
		CreateSettings(seed),
		[
			new WheatPlacementLod(0.0, 1.0),
			new WheatPlacementLod(12.0, 0.55),
			new WheatPlacementLod(40.0, 0.4)
		]);

	private static WheatFieldSettings CreateSettings(ulong seed, double emptyCellProbability = 0.04) => new()
	{
		CenterX = -13.25,
		CenterZ = 7.5,
		Spacing = 0.7,
		Jitter = 0.25,
		EmptyCellProbability = emptyCellProbability,
		MinimumScale = 0.9,
		MaximumScale = 1.1,
		MinimumYaw = 0.0,
		MaximumYaw = 360.0,
		Seed = seed
	};
}
