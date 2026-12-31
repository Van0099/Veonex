using Veonex.Core;
using Veonex.Game;
using Veonex.Mathematics;

namespace Veonex.Game.Tests.Streaming;

public sealed class TerrainStreamingTests
{
	[Fact]
	public void Update_ReusesOverlappingChunksAndReleasesChunksOutsideTheWindow()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene, renderDistance: 1);

		terrain.Update(DVector3.Zero);

		Dictionary<string, Mesh> initialMeshes = CaptureMeshes(scene);
		Assert.Equal(9, terrain.LoadedVisualChunkCount);
		Assert.Equal(9, terrain.LoadedChunkCount);
		Assert.Equal(18, initialMeshes.Count);
		Assert.All(initialMeshes.Values, mesh => Assert.Equal(1, mesh.ReferenceCount));

		// Both coordinates remain inside the initial [0, ChunkSize) segment.
		terrain.Update(new DVector3(0.25, 0.0, 0.25));
		Assert.Equal(initialMeshes.Count, CaptureMeshes(scene).Count);

		terrain.Update(new DVector3(16.0, 0.0, 0.0));

		Dictionary<string, Mesh> shiftedMeshes = CaptureMeshes(scene);
		Assert.Equal(9, terrain.LoadedVisualChunkCount);
		Assert.Equal(9, terrain.LoadedChunkCount);
		Assert.Equal(18, shiftedMeshes.Count);

		int reusedCount = 0;
		foreach ((string name, Mesh mesh) in initialMeshes)
		{
			if (shiftedMeshes.TryGetValue(name, out Mesh? shiftedMesh))
			{
				Assert.Same(mesh, shiftedMesh);
				Assert.Equal(1, mesh.ReferenceCount);
				reusedCount++;
			}
			else
			{
				Assert.Equal(0, mesh.ReferenceCount);
			}
		}

		Assert.Equal(12, reusedCount);
		Assert.Equal(6, shiftedMeshes.Values.Count(mesh => !initialMeshes.ContainsValue(mesh)));
		Assert.Equal(18, scene.Entities.Count);
	}

	[Fact]
	public void Update_CrossingNegativeChunkBoundary_ReleasesChunksOutsideTheWindow()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene, renderDistance: 1);

		terrain.Update(DVector3.Zero);
		Dictionary<string, Mesh> initialMeshes = CaptureMeshes(scene);
		Mesh meshLeavingTheWindow = initialMeshes["TerrainVisual_0_1"];

		// Floor(-0.25 / ChunkSize) is -1, so this movement crosses the negative boundary.
		terrain.Update(new DVector3(0.25, 0.0, -0.25));

		Dictionary<string, Mesh> shiftedMeshes = CaptureMeshes(scene);
		Assert.Equal(18, shiftedMeshes.Count);
		Assert.Equal(9, terrain.LoadedVisualChunkCount);
		Assert.Equal(9, terrain.LoadedChunkCount);
		Assert.DoesNotContain("TerrainVisual_0_1", shiftedMeshes.Keys);
		Assert.Equal(0, meshLeavingTheWindow.ReferenceCount);
	}

	[Fact]
	public void LargeWindow_UsesCoarseVisualChunksAndRetainsTheirIdentityUntilTileBoundary()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene, renderDistance: 6);

		terrain.Update(DVector3.Zero);

		Assert.Equal(4, terrain.VisualChunkSegmentSpan);
		Assert.Equal(16, terrain.LoadedVisualChunkCount);
		Assert.Equal(169, terrain.LoadedChunkCount);

		Dictionary<string, Mesh> initialVisualMeshes = CaptureMeshes(scene, visible: true);
		Assert.Equal(16, initialVisualMeshes.Count);

		// The logical window moves one 16-unit segment, but remains inside the same
		// world-aligned 4x4 visual tile coverage.
		terrain.Update(new DVector3(16.0, 0.0, 0.0));

		Dictionary<string, Mesh> firstShiftMeshes = CaptureMeshes(scene, visible: true);
		Assert.Equal(16, firstShiftMeshes.Count);
		foreach ((string name, Mesh mesh) in initialVisualMeshes)
		{
			Assert.Same(mesh, firstShiftMeshes[name]);
			Assert.Equal(1, mesh.ReferenceCount);
		}

		// The second segment move crosses a visual-tile boundary: one tile column
		// is released and one new column is created, while the other 12 tiles survive.
		terrain.Update(new DVector3(32.0, 0.0, 0.0));

		Dictionary<string, Mesh> secondShiftMeshes = CaptureMeshes(scene, visible: true);
		Assert.Equal(16, secondShiftMeshes.Count);

		int retained = 0;
		foreach ((string name, Mesh mesh) in initialVisualMeshes)
		{
			if (secondShiftMeshes.TryGetValue(name, out Mesh? current))
			{
				Assert.Same(mesh, current);
				Assert.Equal(1, mesh.ReferenceCount);
				retained++;
			}
			else
			{
				Assert.Equal(0, mesh.ReferenceCount);
			}
		}

		Assert.Equal(12, retained);
		Assert.Equal(169, terrain.LoadedChunkCount);
	}

	[Fact]
	public void NegativeCoordinates_UseStableWorldAlignedVisualChunkKeys()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene, renderDistance: 6);
		terrain.Update(DVector3.Zero);

		Dictionary<string, Mesh> initialVisualMeshes = CaptureMeshes(scene, visible: true);

		terrain.Update(new DVector3(-16.0, 0.0, 0.0));
		Dictionary<string, Mesh> firstShiftMeshes = CaptureMeshes(scene, visible: true);
		Assert.Equal(initialVisualMeshes.Count, firstShiftMeshes.Count);
		foreach ((string name, Mesh mesh) in initialVisualMeshes)
			Assert.Same(mesh, firstShiftMeshes[name]);

		terrain.Update(new DVector3(-32.0, 0.0, 0.0));
		Dictionary<string, Mesh> secondShiftMeshes = CaptureMeshes(scene, visible: true);
		Assert.Equal(initialVisualMeshes.Count, secondShiftMeshes.Count);
		foreach ((string name, Mesh mesh) in initialVisualMeshes)
			Assert.Same(mesh, secondShiftMeshes[name]);

		terrain.Update(new DVector3(-48.0, 0.0, 0.0));
		Dictionary<string, Mesh> thirdShiftMeshes = CaptureMeshes(scene, visible: true);
		Assert.Equal(16, thirdShiftMeshes.Count);

		int retained = 0;
		foreach ((string name, Mesh mesh) in initialVisualMeshes)
		{
			if (thirdShiftMeshes.TryGetValue(name, out Mesh? current))
			{
				Assert.Same(mesh, current);
				retained++;
			}
			else
			{
				Assert.Equal(0, mesh.ReferenceCount);
			}
		}

		Assert.Equal(12, retained);
		Assert.Equal(16, terrain.LoadedVisualChunkCount);
	}

	[Fact]
	public void AdjacentVisualChunks_HaveContinuousHeightAndNormalsAtTheirSharedEdge()
	{
		Scene scene = new();
		using Terrain terrain = CreateTerrain(scene, renderDistance: 6);
		terrain.Update(DVector3.Zero);

		Mesh left = CaptureMeshes(scene, visible: true)["TerrainVisual_0_0"];
		Mesh right = CaptureMeshes(scene, visible: true)["TerrainVisual_1_0"];

		int vertexSide = terrain.VisualChunkSegmentSpan * terrain.Resolution + 1;
		for (int z = 0; z < vertexSide; z++)
		{
			int leftIndex = z * vertexSide + vertexSide - 1;
			int rightIndex = z * vertexSide;

			Assert.Equal(left.Data.Positions[leftIndex].Y, right.Data.Positions[rightIndex].Y);
			Assert.Equal(left.Data.Normals[leftIndex].X, right.Data.Normals[rightIndex].X);
			Assert.Equal(left.Data.Normals[leftIndex].Y, right.Data.Normals[rightIndex].Y);
			Assert.Equal(left.Data.Normals[leftIndex].Z, right.Data.Normals[rightIndex].Z);
		}
	}

	[Fact]
	public void RepeatedTraversal_ReleasesEveryMeshReferenceAndKeepsChunkCountsBounded()
	{
		Scene scene = new();
		Terrain terrain = CreateTerrain(scene, renderDistance: 1);
		HashSet<Mesh> createdMeshes = [];
		Dictionary<Mesh, int> releaseCounts = [];

		for (int step = 0; step < 256; step++)
		{
			terrain.Update(new DVector3(step * 16.0, 0.0, 0.0));

			Mesh[] currentMeshes = CaptureMeshes(scene).Values.ToArray();
			Assert.Equal(18, currentMeshes.Length);
			Assert.Equal(9, terrain.LoadedVisualChunkCount);
			Assert.Equal(9, terrain.LoadedChunkCount);
			Assert.Equal(18, scene.Entities.Count);

			foreach (Mesh mesh in currentMeshes)
			{
				Assert.Equal(1, mesh.ReferenceCount);
				if (createdMeshes.Add(mesh))
				{
					releaseCounts.Add(mesh, 0);
					mesh.LastReferenceReleased += released => releaseCounts[released]++;
				}
			}

			HashSet<Mesh> currentSet = [.. currentMeshes];
			foreach (Mesh mesh in createdMeshes)
			{
				Assert.Equal(currentSet.Contains(mesh) ? 1 : 0, mesh.ReferenceCount);
			}
		}

		terrain.Dispose();

		Assert.Empty(scene.Entities);
		Assert.All(createdMeshes, mesh => Assert.Equal(0, mesh.ReferenceCount));
		Assert.All(releaseCounts.Values, count => Assert.Equal(1, count));
		Assert.Equal(0, terrain.LoadedVisualChunkCount);
		Assert.Equal(0, terrain.LoadedChunkCount);
	}

	private static Terrain CreateTerrain(Scene scene, int renderDistance) => new(
		scene,
		new Material("Terrain", "Basic", new DVector4(1.0, 1.0, 1.0, 1.0)),
		chunkSize: 16.0,
		resolution: 2,
		renderDistance: renderDistance,
		textureRepeat: 12.0,
		seed: 0xD1B54A32D192ED03UL,
		collisionResolution: 2);

	private static Dictionary<string, Mesh> CaptureMeshes(Scene scene, bool? visible = null)
	{
		Dictionary<string, Mesh> meshes = new(StringComparer.Ordinal);

		foreach (Entity entity in scene.Entities)
		{
			if (!entity.Has<MeshRenderer>())
				continue;

			MeshRenderer renderer = entity.Get<MeshRenderer>();
			if (visible.HasValue && renderer.Visible != visible.Value)
				continue;

			Mesh? mesh = renderer.Mesh;
			if (mesh is not null)
				meshes.Add(mesh.Name, mesh);
		}

		return meshes;
	}
}
