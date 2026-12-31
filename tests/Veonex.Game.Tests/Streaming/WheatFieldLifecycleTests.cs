using Veonex.Core;
using Veonex.Game;
using Veonex.Mathematics;

namespace Veonex.Game.Tests.Streaming;

public sealed class WheatFieldLifecycleTests
{
	[Fact]
	public async Task DisposeAsync_CancelsAndAwaitsWorkersBeforeTerrainCanBeDisposed()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene);
		WheatField field = CreateField(scene, terrain, loadDistance: 100.0, spacing: 0.3);

		field.UpdateStreaming(DVector3.Zero);

		Assert.Equal(2, field.ActiveBuildCount);
		Assert.True(field.AccountedBuildBytes > 0);
		Assert.Single(scene.Entities);

		await field.DisposeAsync();

		Assert.Equal(0, field.ActiveBuildCount);
		Assert.Equal(0, field.InFlightBuildCount);
		Assert.Equal(0, field.ReservedBuildBytes);
		Assert.Equal(0, field.InFlightBuildBytes);
		Assert.Equal(0, field.PendingBuildBytes);
		Assert.Equal(0, field.PendingReleaseBuildBytes);
		Assert.Equal(0, field.AccountedBuildBytes);
		Assert.Empty(scene.Entities);
		Assert.True(double.IsFinite(terrain.GetHeight(0.0, 0.0)));

		await field.DisposeAsync();
		Assert.Throws<ObjectDisposedException>(() => field.UpdateStreaming(DVector3.Zero));
	}

	[Fact]
	public async Task CompletedBuildResults_ReleaseTheirTemporaryReservationsAfterCommit()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene);
		WheatField field = CreateField(scene, terrain);

		field.UpdateStreaming(DVector3.Zero);

		for (int attempt = 0; attempt < 1_000; attempt++)
		{
			await Task.Delay(5, TestContext.Current.CancellationToken);
			field.UpdateStreaming(DVector3.Zero);
			Assert.True(field.AccountedBuildBytes <= field.MaximumBackgroundBuildBytes);

			if (field.ActiveBuildCount == 0 && field.AccountedBuildBytes == 0)
				break;
		}

		Assert.Equal(0, field.ActiveBuildCount);
		Assert.Equal(0, field.AccountedBuildBytes);
		Assert.True(field.EstimatedCpuGeometryBytes >= 0);

		await field.DisposeAsync();
	}

	[Fact]
	public async Task ObsoletePendingPlantResults_AreDiscardedWhenCoverageCenterMoves()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene);
		WheatField field = CreateField(
			scene,
			terrain,
			maximumPlantAddsPerFrame: 1,
			enableFarCover: false);

		field.UpdateStreaming(DVector3.Zero);

		for (int attempt = 0; attempt < 1_000 && field.PendingBuildBytes == 0; attempt++)
		{
			await Task.Delay(5, TestContext.Current.CancellationToken);
			field.UpdateStreaming(DVector3.Zero);
		}

		Assert.True(field.PendingBuildBytes > 0);
		int committedBeforeMove = field.PlantCount;
		Assert.Equal(1, committedBeforeMove);

		field.UpdateStreaming(new DVector3(2.0, 0.0, 0.0));

		Assert.Equal(committedBeforeMove, field.PlantCount);
		Assert.Equal(0, field.PendingBuildBytes);
		Assert.True(field.AccountedBuildBytes <= field.MaximumBackgroundBuildBytes);

		await field.DisposeAsync();
	}

	[Fact]
	public async Task BuildBudget_DefersFarCoverUntilPlantReservationIsReleased()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene);
		WheatField field = CreateField(
			scene,
			terrain,
			maximumBackgroundBuildBytes: 25_000);

		field.UpdateStreaming(DVector3.Zero);

		// Both jobs fit independently, but their combined reservations exceed 25,000 bytes.
		// Plant placement is scheduled first; far cover must remain deferred.
		Assert.Equal(1, field.ActiveBuildCount);
		Assert.True(field.InFlightBuildBytes > 0);
		Assert.False(field.HasFarCover);
		Assert.True(field.AccountedBuildBytes <= field.MaximumBackgroundBuildBytes);

		for (int attempt = 0; attempt < 1_000; attempt++)
		{
			await Task.Delay(5, TestContext.Current.CancellationToken);
			field.UpdateStreaming(DVector3.Zero);
			Assert.True(field.AccountedBuildBytes <= field.MaximumBackgroundBuildBytes);

			if (field.HasFarCover && field.ActiveBuildCount == 0 && field.AccountedBuildBytes == 0)
				break;
		}

		Assert.True(field.HasFarCover);
		Assert.InRange(field.PlantCount, 0, 256);
		Assert.Equal(0, field.AccountedBuildBytes);

		await field.DisposeAsync();
	}

	[Fact]
	public void Constructor_RejectsBudgetThatCannotFitOnePlantBuild()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene);

		ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
			new WheatField(
				scene,
				terrain,
				[CreateSourceMesh()],
				new Material("Wheat", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
				new WheatFieldSettings
				{
					EnableFarCover = false,
					LoadDistance = 8.0,
					UnloadDistance = 8.0,
					MaximumPlantCount = 64,
					MaximumBackgroundBuildBytes = 1_024
				}));

		Assert.Contains("plant build requires", exception.Message, StringComparison.OrdinalIgnoreCase);
		Assert.Empty(scene.Entities);
	}

	[Fact]
	public void Constructor_RejectsBudgetThatCannotFitOneFarCoverBuild()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene);

		ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
			new WheatField(
				scene,
				terrain,
				[CreateSourceMesh()],
				new Material("Wheat", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
				new WheatFieldSettings
				{
					LoadDistance = 8.0,
					UnloadDistance = 8.0,
					MaximumPlantCount = 1,
					FarCoverResolution = 256,
					MaximumBackgroundBuildBytes = 1_000_000
				}));

		Assert.Contains("far-cover build requires", exception.Message, StringComparison.OrdinalIgnoreCase);
		Assert.Empty(scene.Entities);
	}

	private static Terrain CreateTerrain(Scene scene) => new(
		scene,
		new Material("Terrain", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
		chunkSize: 64.0,
		resolution: 2,
		renderDistance: 0,
		collisionResolution: 2);

	private static WheatField CreateField(
		Scene scene,
		Terrain terrain,
		double loadDistance = 12.0,
		double spacing = 2.0,
		long maximumBackgroundBuildBytes = 64L * 1024L * 1024L,
		int maximumPlantAddsPerFrame = 256,
		bool enableFarCover = true) => new(
		scene,
		terrain,
		[CreateSourceMesh()],
		new Material("Wheat", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
		new WheatFieldSettings
		{
			Spacing = spacing,
			Jitter = 0.2,
			LoadDistance = loadDistance,
			UnloadDistance = loadDistance + 4.0,
			StreamingUpdateDistance = 1.0,
			MaximumPlantAddsPerFrame = maximumPlantAddsPerFrame,
			MaximumPlantCount = 256,
			MaximumBackgroundBuildBytes = maximumBackgroundBuildBytes,
			EnableFarCover = enableFarCover,
			FarCoverResolution = 2,
			FarCoverStartDistance = 1.0
		});

	private static Mesh CreateSourceMesh() => new(
		"TestWheat",
		new MeshData(
		[
			new DVector3(-0.5, 0.0, 0.0),
			new DVector3(0.5, 0.0, 0.0),
			new DVector3(0.0, 1.0, 0.0)
		],
		[0, 1, 2],
		[
			new DVector3(0.0, 0.0, 1.0),
			new DVector3(0.0, 0.0, 1.0),
			new DVector3(0.0, 0.0, 1.0)
		],
		[
			new DVector2(0.0, 0.0),
			new DVector2(1.0, 0.0),
			new DVector2(0.5, 1.0)
		]));
}
