using Veonex.Core;
using Veonex.Game;
using Veonex.Mathematics;

namespace Veonex.Game.Tests.Streaming;

public sealed class WheatFieldDeterminismTests
{
	[Fact]
	public async Task IdenticalSettingsAndSeed_ProduceIdenticalInstanceTransforms()
	{
		MultiMeshInstance[] first = await BuildInstancesAsync(0xD1B54A32D192ED03UL);
		MultiMeshInstance[] second = await BuildInstancesAsync(0xD1B54A32D192ED03UL);

		Assert.NotEmpty(first);
		Assert.Equal(first.Length, second.Length);
		for (int i = 0; i < first.Length; i++)
		{
			Assert.Equal(first[i].Position, second[i].Position);
			Assert.Equal(first[i].Rotation, second[i].Rotation);
			Assert.Equal(first[i].Scale, second[i].Scale);
		}
	}

	private static async Task<MultiMeshInstance[]> BuildInstancesAsync(ulong seed)
	{
		Scene scene = new();
		using Terrain terrain = new(
			scene,
			new Material("Terrain", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
			chunkSize: 64.0,
			resolution: 2,
			renderDistance: 0,
			collisionResolution: 2);

		WheatField field = new(
			scene,
			terrain,
			[CreateSourceMesh()],
			new Material("Wheat", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
			new WheatFieldSettings
			{
				Spacing = 1.0,
				Jitter = 0.2,
				EmptyCellProbability = 0.08,
				MinimumScale = 0.9,
				MaximumScale = 1.1,
				MinimumYaw = 0.0,
				MaximumYaw = 360.0,
				LoadDistance = 8.0,
				UnloadDistance = 10.0,
				StreamingUpdateDistance = 1.0,
				LodUpdateDistance = 1.0,
				MaximumPlantAddsPerFrame = 1_024,
				MaximumPlantCount = 256,
				EnableFarCover = false,
				Seed = seed
			});

		field.UpdateStreaming(DVector3.Zero);
		bool completed = false;
		for (int attempt = 0; attempt < 1_000; attempt++)
		{
			await Task.Delay(2);
			field.UpdateStreaming(DVector3.Zero);
			if (field.ActiveBuildCount == 0 && field.AccountedBuildBytes == 0)
			{
				completed = true;
				break;
			}
		}

		if (!completed)
		{
			await field.DisposeAsync();
			throw new TimeoutException("Wheat placement did not finish within the test iteration limit.");
		}

		Entity fieldEntity = Assert.Single(scene.Entities, entity => entity.Has<MultiMeshRenderer>());
		MultiMeshRenderer renderer = fieldEntity.Get<MultiMeshRenderer>();
		MultiMeshInstance[] instances = renderer.GetBatch(0).Instances.ToArray();
		await field.DisposeAsync();
		return instances;
	}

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
