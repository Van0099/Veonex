using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;
using Veonex.Core;
using Veonex.Mathematics;

// Collects renderable scene data for the rendering backend.
// Handles scene traversal, visibility checks, render batch classification,
// transparent sorting, directional light lookup and shadow caster collection.
// Does not create or manage GPU resources.
namespace Veonex.Render;

[StructLayout(LayoutKind.Sequential)]
internal struct RenderInstanceData
{
	public Matrix4x4 Model;

	public Vector4 NormalRow0;
	public Vector4 NormalRow1;
	public Vector4 NormalRow2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RenderOcclusionInstanceData
{
	public Vector4 CenterRadius;

	public uint BatchIndex;
	public uint OutputStart;

	public uint Padding0;
	public uint Padding1;
}

internal readonly record struct SceneDirectionalLightData(
	bool Enabled,
	Vector3 Direction,
	Vector3 Color,
	float Intensity);

internal sealed class SceneDrawBatch
{
	private const int InitialInstanceCapacity = 4;

	private RenderInstanceData[] _instances = new RenderInstanceData[InitialInstanceCapacity];
	private RenderOcclusionInstanceData[] _occlusionInstances =
		new RenderOcclusionInstanceData[InitialInstanceCapacity];

	public Mesh Mesh { get; }
	public Material Material { get; }

	public int InstanceCount { get; private set; }
	public int InstanceStart { get; set; }
	public int BatchIndex { get; set; }

	public SceneDrawBatch(Mesh mesh, Material material)
	{
		Mesh = mesh;
		Material = material;
	}

	public void Reset()
	{
		InstanceCount = 0;
		InstanceStart = 0;
		BatchIndex = 0;
	}

	public void AddInstance(
		RenderInstanceData instance,
		Vector3 relativeCenter,
		float worldRadius)
	{
		EnsureCapacity(InstanceCount + 1);

		_instances[InstanceCount] = instance;
		_occlusionInstances[InstanceCount] = new RenderOcclusionInstanceData
		{
			CenterRadius = new Vector4(relativeCenter, worldRadius)
		};

		InstanceCount++;
	}

	public void CopyInstancesTo(
		RenderInstanceData[] destination,
		int destinationStart)
	{
		Array.Copy(_instances, 0, destination, destinationStart, InstanceCount);
	}

	public void CopyOcclusionInstancesTo(
		RenderOcclusionInstanceData[] destination,
		int destinationStart)
	{
		uint batchIndex = (uint)BatchIndex;
		uint instanceStart = (uint)InstanceStart;

		for (int i = 0; i < InstanceCount; i++)
		{
			RenderOcclusionInstanceData data = _occlusionInstances[i];
			data.BatchIndex = batchIndex;
			data.OutputStart = instanceStart;
			destination[destinationStart + i] = data;
		}
	}

	internal void EnsureCapacity(int requiredCapacity)
	{
		if (requiredCapacity < 0)
			throw new ArgumentOutOfRangeException(nameof(requiredCapacity));
		if (requiredCapacity <= _instances.Length)
			return;

		int newCapacity = Math.Max(InitialInstanceCapacity, _instances.Length);
		while (newCapacity < requiredCapacity)
			newCapacity = newCapacity > int.MaxValue / 2 ? requiredCapacity : newCapacity * 2;

		Array.Resize(ref _instances, newCapacity);
		Array.Resize(ref _occlusionInstances, newCapacity);
	}
}

internal sealed class SceneTransparentBatch
{
	private const int InitialInstanceCapacity = 4;

	private RenderInstanceData[] _instances = new RenderInstanceData[InitialInstanceCapacity];
	private float[] _viewDepths = new float[InitialInstanceCapacity];
	private double _viewDepthSum;

	public Mesh Mesh { get; }
	public Material Material { get; }

	public int InstanceCount { get; private set; }
	public int InstanceStart { get; set; }

	public double AverageViewDepth =>
		InstanceCount == 0
			? double.NegativeInfinity
			: _viewDepthSum / InstanceCount;

	public SceneTransparentBatch(Mesh mesh, Material material)
	{
		Mesh = mesh;
		Material = material;
	}

	public void Reset()
	{
		InstanceCount = 0;
		InstanceStart = 0;
		_viewDepthSum = 0.0;
	}

	public void AddInstance(RenderInstanceData instance, float viewDepth)
	{
		EnsureCapacity(InstanceCount + 1);

		_instances[InstanceCount] = instance;
		_viewDepths[InstanceCount] = viewDepth;
		_viewDepthSum += viewDepth;
		InstanceCount++;
	}

	public void SortInstances()
	{
		if (InstanceCount <= 1)
			return;

		Array.Sort(
			_viewDepths,
			_instances,
			0,
			InstanceCount,
			TransparentDepthComparer.Instance);
	}

	public void CopyInstancesTo(
		RenderInstanceData[] destination,
		int destinationStart)
	{
		Array.Copy(_instances, 0, destination, destinationStart, InstanceCount);
	}

	internal void EnsureCapacity(int requiredCapacity)
	{
		if (requiredCapacity < 0)
			throw new ArgumentOutOfRangeException(nameof(requiredCapacity));
		if (requiredCapacity <= _instances.Length)
			return;

		int newCapacity = Math.Max(InitialInstanceCapacity, _instances.Length);
		while (newCapacity < requiredCapacity)
			newCapacity = newCapacity > int.MaxValue / 2 ? requiredCapacity : newCapacity * 2;

		Array.Resize(ref _instances, newCapacity);
		Array.Resize(ref _viewDepths, newCapacity);
	}

	private sealed class TransparentDepthComparer : IComparer<float>
	{
		public static readonly TransparentDepthComparer Instance = new();

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public int Compare(float left, float right) => right.CompareTo(left);
	}
}

internal sealed class SceneShadowDrawBatch
{
	private const int InitialInstanceCapacity = 4;

	private RenderInstanceData[] _instances = new RenderInstanceData[InitialInstanceCapacity];

	public Mesh Mesh { get; }
	public int InstanceCount { get; private set; }
	public int InstanceStart { get; set; }

	public SceneShadowDrawBatch(Mesh mesh)
	{
		Mesh = mesh;
	}

	public void Reset()
	{
		InstanceCount = 0;
		InstanceStart = 0;
	}

	public void AddInstance(RenderInstanceData instance)
	{
		EnsureCapacity(InstanceCount + 1);
		_instances[InstanceCount++] = instance;
	}

	internal void EnsureCapacity(int requiredCapacity)
	{
		if (requiredCapacity < 0)
			throw new ArgumentOutOfRangeException(nameof(requiredCapacity));
		if (requiredCapacity <= _instances.Length)
			return;

		int capacity = Math.Max(InitialInstanceCapacity, _instances.Length);
		while (capacity < requiredCapacity)
			capacity = capacity > int.MaxValue / 2 ? requiredCapacity : capacity * 2;

		Array.Resize(ref _instances, capacity);
	}

	public void CopyInstancesTo(
		RenderInstanceData[] destination,
		int destinationStart)
	{
		Array.Copy(_instances, 0, destination, destinationStart, InstanceCount);
	}
}

internal sealed class SceneCollector
{
	private const int FrustumPlaneCount = 6;
	private const int MultiMeshSpatialChunkMinimumInstances = 128;
	private const float MultiMeshSpatialChunkSize = 16f;

	private readonly Func<string?, bool> _textureHasAlpha;

	private readonly Dictionary<BatchKey, SceneDrawBatch> _opaqueBatches = [];
	private readonly Dictionary<BatchKey, SceneTransparentBatch> _transparentBatches = [];
	private readonly List<SceneTransparentBatch> _sortedTransparentBatches = [];
	private readonly Dictionary<Guid, SceneShadowDrawBatch> _shadowBatches = [];
	private readonly Dictionary<Guid, MeshBoundsEntry> _meshBoundsCache = [];
	private readonly ConcurrentQueue<Mesh> _releasedMeshes = new();
	private readonly Dictionary<MultiMeshBatch, MultiMeshBatchRenderCache> _multiMeshRenderCaches = new();
	private readonly List<MultiMeshBatch> _disposedMultiMeshScratch = new(8);
	private readonly Dictionary<Guid, bool> _materialTransparencyCache = new();
	private readonly List<BatchKey> _batchKeyScratch = new(16);
	private long _meshBoundsReleaseCount;

	public IEnumerable<SceneDrawBatch> OpaqueBatches => _opaqueBatches.Values;
	public IReadOnlyList<SceneTransparentBatch> SortedTransparentBatches => _sortedTransparentBatches;
	public IEnumerable<SceneShadowDrawBatch> ShadowBatches => _shadowBatches.Values;

	public int VisibleInstanceCount { get; private set; }
	public int OpaqueInstanceCount { get; private set; }
	public int TransparentInstanceCount { get; private set; }
	public int OpaqueBatchCount { get; private set; }

	internal int MeshBoundsCacheEntryCount => _meshBoundsCache.Count;
	internal long MeshBoundsCacheReleaseCount => _meshBoundsReleaseCount;

	public SceneCollector(Func<string?, bool> textureHasAlpha)
	{
		ArgumentNullException.ThrowIfNull(textureHasAlpha);
		_textureHasAlpha = textureHasAlpha;
	}

	public SceneDirectionalLightData FindDirectionalLight(Scene scene)
	{
		foreach (Entity entity in scene.Entities)
		{
			if (!entity.Has<Light>() || !entity.Has<Transform>())
				continue;

			Light light = entity.Get<Light>();
			if (!light.Enabled || light.Type != LightType.Directional)
				continue;

			DVector3 directionD = light.Direction;
			Vector3 direction = new(
				(float)directionD.X,
				(float)directionD.Y,
				(float)directionD.Z);

			if (direction.LengthSquared() <= 0.000001f)
				direction = Vector3.UnitZ;
			else
				direction = Vector3.Normalize(direction);

			Vector3 color = new(
				(float)light.Color.X,
				(float)light.Color.Y,
				(float)light.Color.Z);

			return new SceneDirectionalLightData(
				true,
				direction,
				color,
				(float)light.Intensity);
		}

		return new SceneDirectionalLightData(
			false,
			Vector3.UnitZ,
			Vector3.One,
			0f);
	}

	public void CollectVisibleInstances(
		Scene scene,
		double cameraX,
		double cameraY,
		double cameraZ,
		Vector3 cameraForward,
		Matrix4x4 viewProjection)
	{
		ProcessPendingMeshReleases();
		_materialTransparencyCache.Clear();
		ResetVisibleBatches();

		Span<FrustumPlane> frustumPlanes = stackalloc FrustumPlane[FrustumPlaneCount];
		CreateFrustumPlanes(viewProjection, frustumPlanes);

		foreach (Entity entity in scene.Entities)
		{
			if (entity.Has<MultiMeshRenderer>() && entity.Has<Transform>())
			{
				MultiMeshRenderer multiMeshRenderer = entity.Get<MultiMeshRenderer>();
				if (multiMeshRenderer.Visible)
					CollectMultiMeshInstances(
						multiMeshRenderer,
						entity.Get<Transform>(),
						cameraX,
						cameraY,
						cameraZ,
						cameraForward,
						frustumPlanes);
			}

			if (!TryGetRenderable(entity, out Mesh mesh, out Material material, out Transform transform))
				continue;

			// Build only the model matrix before culling. Normal-matrix work is deferred
			// until the instance is known to be visible.
			Matrix4x4 model = CreateModelMatrix(
				transform,
				cameraX,
				cameraY,
				cameraZ,
				out Vector3 scale,
				out Matrix4x4 rotationMatrix);

			MeshBounds bounds = GetOrCreateMeshBounds(mesh);
			Vector3 relativeCenter = Vector3.Transform(bounds.Center, model);
			float worldRadius = ComputeWorldRadius(bounds, scale);

			if (!IsSphereVisible(relativeCenter, worldRadius, frustumPlanes))
				continue;

			RenderInstanceData instance = CreateInstanceData(model, scale, rotationMatrix);
			bool transparent = IsTransparentCached(material);
			float viewDepth = transparent
				? Vector3.Dot(relativeCenter, cameraForward)
				: 0f;

			AddInstance(
				mesh,
				material,
				instance,
				relativeCenter,
				worldRadius,
				viewDepth,
				transparent);
		}

		PruneDisposedMultiMeshCaches();
	}

	private void CollectMultiMeshInstances(
		MultiMeshRenderer renderer,
		Transform rootTransform,
		double cameraX,
		double cameraY,
		double cameraZ,
		Vector3 cameraForward,
		ReadOnlySpan<FrustumPlane> frustumPlanes)
	{
		MultiMeshRootTransform root = CreateMultiMeshRootTransform(
			rootTransform,
			cameraX,
			cameraY,
			cameraZ);

		int batchCount = renderer.BatchCount;
		for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
		{
			MultiMeshBatch sourceBatch = renderer.GetBatch(batchIndex);
			int sourceCount = sourceBatch.Count;
			if (sourceCount == 0)
			{
				sourceBatch.ClearDirtyIndices();
				continue;
			}

			Mesh mesh = sourceBatch.Mesh;
			Material material = sourceBatch.Material;
			if (!IsValidRenderable(mesh, material))
				continue;

			bool transparent = IsTransparentCached(material);
			SceneDrawBatch? opaqueBatch = null;
			SceneTransparentBatch? transparentBatch = null;
			BatchKey key = new(mesh.Id, material.Id);

			if (transparent)
			{
				if (!_transparentBatches.TryGetValue(key, out transparentBatch))
				{
					transparentBatch = new SceneTransparentBatch(mesh, material);
					_transparentBatches.Add(key, transparentBatch);
				}
			}
			else if (!_opaqueBatches.TryGetValue(key, out opaqueBatch))
			{
				opaqueBatch = new SceneDrawBatch(mesh, material);
				_opaqueBatches.Add(key, opaqueBatch);
			}

			MeshBounds bounds = GetOrCreateMeshBounds(mesh);
			ReadOnlySpan<MultiMeshInstance> instances = sourceBatch.Instances;
			MultiMeshBatchRenderCache cache = GetOrUpdateMultiMeshCache(
				sourceBatch,
				instances,
				bounds,
				root,
				allowSpatialChunkBuild: true);

			Vector3 rootTranslation = root.Translation;
			List<MultiMeshSpatialChunk> spatialChunks = cache.SpatialChunks;

			if (spatialChunks.Count == 0)
			{
				for (int instanceIndex = 0; instanceIndex < sourceCount; instanceIndex++)
				{
					Vector3 relativeCenter = cache.RelativeCenters[instanceIndex] + rootTranslation;
					float worldRadius = cache.WorldRadii[instanceIndex];
					if (!IsSphereVisible(relativeCenter, worldRadius, frustumPlanes))
						continue;

					RenderInstanceData instance = cache.Instances[instanceIndex];
					Matrix4x4 model = instance.Model;
					model.M41 += rootTranslation.X;
					model.M42 += rootTranslation.Y;
					model.M43 += rootTranslation.Z;
					instance.Model = model;

					if (transparentBatch is not null)
					{
						float viewDepth = Vector3.Dot(relativeCenter, cameraForward);
						transparentBatch.AddInstance(instance, viewDepth);
					}
					else
					{
						opaqueBatch!.AddInstance(instance, relativeCenter, worldRadius);
					}
				}

				continue;
			}

			for (int chunkIndex = 0; chunkIndex < spatialChunks.Count; chunkIndex++)
			{
				MultiMeshSpatialChunk chunk = spatialChunks[chunkIndex];
				Vector3 chunkCenter = chunk.Center + rootTranslation;
				if (!IsSphereVisible(chunkCenter, chunk.Radius, frustumPlanes))
					continue;

				List<int> chunkIndices = chunk.InstanceIndices;
				for (int chunkInstanceIndex = 0;
					chunkInstanceIndex < chunkIndices.Count;
					chunkInstanceIndex++)
				{
					int instanceIndex = chunkIndices[chunkInstanceIndex];
					Vector3 relativeCenter = cache.RelativeCenters[instanceIndex] + rootTranslation;
					float worldRadius = cache.WorldRadii[instanceIndex];
					if (!IsSphereVisible(relativeCenter, worldRadius, frustumPlanes))
						continue;

					RenderInstanceData instance = cache.Instances[instanceIndex];
					Matrix4x4 model = instance.Model;
					model.M41 += rootTranslation.X;
					model.M42 += rootTranslation.Y;
					model.M43 += rootTranslation.Z;
					instance.Model = model;

					if (transparentBatch is not null)
					{
						float viewDepth = Vector3.Dot(relativeCenter, cameraForward);
						transparentBatch.AddInstance(instance, viewDepth);
					}
					else
					{
						opaqueBatch!.AddInstance(instance, relativeCenter, worldRadius);
					}
				}
			}
		}
	}

	private MultiMeshBatchRenderCache GetOrUpdateMultiMeshCache(
		MultiMeshBatch sourceBatch,
		ReadOnlySpan<MultiMeshInstance> instances,
		MeshBounds bounds,
		in MultiMeshRootTransform root,
		bool allowSpatialChunkBuild)
	{
		if (!_multiMeshRenderCaches.TryGetValue(
			sourceBatch,
			out MultiMeshBatchRenderCache? cache))
		{
			cache = new MultiMeshBatchRenderCache();
			_multiMeshRenderCaches.Add(sourceBatch, cache);
		}

		cache.EnsureCapacity(instances.Length);

		bool rebuildAll =
			!cache.HasRootTransform ||
			cache.RootScale != root.Scale ||
			cache.RootRotation != root.Rotation;

		if (rebuildAll)
		{
			cache.RootScale = root.Scale;
			cache.RootRotation = root.Rotation;
			cache.HasRootTransform = true;

			for (int i = 0; i < instances.Length; i++)
				UpdateCachedMultiMeshInstance(cache, i, instances[i], bounds, root);

			RebuildMultiMeshSpatialChunks(cache, instances.Length);
			cache.SpatialChunkRebuildPending = false;
			sourceBatch.ClearDirtyIndices();
			return cache;
		}

		List<int> dirtyIndices = sourceBatch.DirtyIndices;
		bool cacheChanged = dirtyIndices.Count != 0;
		for (int i = 0; i < dirtyIndices.Count; i++)
		{
			int instanceIndex = dirtyIndices[i];
			if ((uint)instanceIndex >= (uint)instances.Length)
				continue;

			UpdateCachedMultiMeshInstance(
				cache,
				instanceIndex,
				instances[instanceIndex],
				bounds,
				root);
		}

		if (cacheChanged)
		{
			// Defer the full index rebuild until the next stable visible collection.
			cache.BeginSpatialChunkRebuild();
			cache.SpatialChunkRebuildPending =
				instances.Length >= MultiMeshSpatialChunkMinimumInstances;
		}
		else if (allowSpatialChunkBuild && cache.SpatialChunkRebuildPending)
		{
			RebuildMultiMeshSpatialChunks(cache, instances.Length);
			cache.SpatialChunkRebuildPending = false;
		}

		sourceBatch.ClearDirtyIndices();
		return cache;
	}

	private static void RebuildMultiMeshSpatialChunks(
		MultiMeshBatchRenderCache cache,
		int instanceCount)
	{
		cache.BeginSpatialChunkRebuild();
		if (instanceCount < MultiMeshSpatialChunkMinimumInstances)
			return;

		for (int i = 0; i < instanceCount; i++)
		{
			cache.AddSpatialInstance(
				i,
				cache.RelativeCenters[i],
				cache.WorldRadii[i]);
		}

		cache.FinishSpatialChunkRebuild();
	}

	private static void UpdateCachedMultiMeshInstance(
		MultiMeshBatchRenderCache cache,
		int instanceIndex,
		in MultiMeshInstance sourceInstance,
		MeshBounds bounds,
		in MultiMeshRootTransform root)
	{
		RenderInstanceData instance = CreateLocalInstanceData(root, sourceInstance);
		cache.Instances[instanceIndex] = instance;
		cache.RelativeCenters[instanceIndex] =
			Vector3.Transform(bounds.Center, instance.Model);
		cache.WorldRadii[instanceIndex] =
			ComputeWorldRadius(bounds, root, sourceInstance.Scale);
	}

	private void PruneDisposedMultiMeshCaches()
	{
		_disposedMultiMeshScratch.Clear();
		foreach (MultiMeshBatch batch in _multiMeshRenderCaches.Keys)
		{
			if (batch.IsDisposed)
				_disposedMultiMeshScratch.Add(batch);
		}

		for (int i = 0; i < _disposedMultiMeshScratch.Count; i++)
			_multiMeshRenderCaches.Remove(_disposedMultiMeshScratch[i]);
	}

	public void SortTransparentBatches()
	{
		_sortedTransparentBatches.Clear();

		foreach (SceneTransparentBatch batch in _transparentBatches.Values)
		{
			if (batch.InstanceCount == 0)
				continue;

			batch.SortInstances();
			_sortedTransparentBatches.Add(batch);
		}

		_sortedTransparentBatches.Sort(TransparentBatchComparer.Instance);

		int opaqueInstances = 0;
		int opaqueBatches = 0;
		foreach (SceneDrawBatch batch in _opaqueBatches.Values)
		{
			if (batch.InstanceCount == 0)
				continue;

			opaqueInstances = checked(opaqueInstances + batch.InstanceCount);
			opaqueBatches++;
		}

		int transparentInstances = 0;
		foreach (SceneTransparentBatch batch in _sortedTransparentBatches)
			transparentInstances = checked(transparentInstances + batch.InstanceCount);

		OpaqueInstanceCount = opaqueInstances;
		OpaqueBatchCount = opaqueBatches;
		TransparentInstanceCount = transparentInstances;
		VisibleInstanceCount = checked(opaqueInstances + transparentInstances);
	}

	public int CollectShadowCasters(
		Scene scene,
		double cameraX,
		double cameraY,
		double cameraZ,
		Matrix4x4 shadowViewProjection)
	{
		ProcessPendingMeshReleases();
		_materialTransparencyCache.Clear();
		ResetShadowCasters();

		Span<FrustumPlane> shadowPlanes = stackalloc FrustumPlane[FrustumPlaneCount];
		CreateFrustumPlanes(shadowViewProjection, shadowPlanes);

		foreach (Entity entity in scene.Entities)
		{
			if (entity.Has<MultiMeshRenderer>() && entity.Has<Transform>())
			{
				MultiMeshRenderer multiMeshRenderer = entity.Get<MultiMeshRenderer>();
				if (multiMeshRenderer.Visible && multiMeshRenderer.CastShadows)
					CollectMultiMeshShadowCasters(
						multiMeshRenderer,
						entity.Get<Transform>(),
						cameraX,
						cameraY,
						cameraZ,
						shadowPlanes);
			}

			if (!TryGetRenderable(entity, out Mesh mesh, out Material material, out Transform transform))
				continue;

			if (IsTransparentCached(material))
				continue;

			Matrix4x4 model = CreateModelMatrix(
				transform,
				cameraX,
				cameraY,
				cameraZ,
				out Vector3 scale,
				out Matrix4x4 rotationMatrix);

			MeshBounds bounds = GetOrCreateMeshBounds(mesh);
			Vector3 relativeCenter = Vector3.Transform(bounds.Center, model);
			float worldRadius = ComputeWorldRadius(bounds, scale);

			if (!IsSphereVisible(relativeCenter, worldRadius, shadowPlanes))
				continue;

			GetOrCreateShadowBatch(mesh).AddInstance(
				CreateInstanceData(model, scale, rotationMatrix));
		}

		int total = 0;
		foreach (SceneShadowDrawBatch batch in _shadowBatches.Values)
			total = checked(total + batch.InstanceCount);

		return total;
	}

	private void CollectMultiMeshShadowCasters(
		MultiMeshRenderer renderer,
		Transform rootTransform,
		double cameraX,
		double cameraY,
		double cameraZ,
		ReadOnlySpan<FrustumPlane> shadowPlanes)
	{
		MultiMeshRootTransform root = CreateMultiMeshRootTransform(
			rootTransform,
			cameraX,
			cameraY,
			cameraZ);

		for (int batchIndex = 0; batchIndex < renderer.BatchCount; batchIndex++)
		{
			MultiMeshBatch sourceBatch = renderer.GetBatch(batchIndex);
			int sourceCount = sourceBatch.Count;
			if (sourceCount == 0)
			{
				sourceBatch.ClearDirtyIndices();
				continue;
			}

			Mesh mesh = sourceBatch.Mesh;
			Material material = sourceBatch.Material;
			if (!IsValidRenderable(mesh, material) || IsTransparentCached(material))
				continue;

			MeshBounds bounds = GetOrCreateMeshBounds(mesh);
			ReadOnlySpan<MultiMeshInstance> instances = sourceBatch.Instances;
			MultiMeshBatchRenderCache cache = GetOrUpdateMultiMeshCache(
				sourceBatch,
				instances,
				bounds,
				root,
				allowSpatialChunkBuild: false);

			Vector3 rootTranslation = root.Translation;
			SceneShadowDrawBatch? targetBatch = null;
			List<MultiMeshSpatialChunk> spatialChunks = cache.SpatialChunks;

			if (spatialChunks.Count == 0)
			{
				for (int instanceIndex = 0; instanceIndex < sourceCount; instanceIndex++)
				{
					Vector3 relativeCenter = cache.RelativeCenters[instanceIndex] + rootTranslation;
					if (!IsSphereVisible(relativeCenter, cache.WorldRadii[instanceIndex], shadowPlanes))
						continue;

					RenderInstanceData instance = cache.Instances[instanceIndex];
					Matrix4x4 model = instance.Model;
					model.M41 += rootTranslation.X;
					model.M42 += rootTranslation.Y;
					model.M43 += rootTranslation.Z;
					instance.Model = model;

					targetBatch ??= GetOrCreateShadowBatch(mesh);
					targetBatch.AddInstance(instance);
				}

				continue;
			}

			for (int chunkIndex = 0; chunkIndex < spatialChunks.Count; chunkIndex++)
			{
				MultiMeshSpatialChunk chunk = spatialChunks[chunkIndex];
				Vector3 chunkCenter = chunk.Center + rootTranslation;
				if (!IsSphereVisible(chunkCenter, chunk.Radius, shadowPlanes))
					continue;

				List<int> chunkIndices = chunk.InstanceIndices;
				for (int chunkInstanceIndex = 0;
					chunkInstanceIndex < chunkIndices.Count;
					chunkInstanceIndex++)
				{
					int instanceIndex = chunkIndices[chunkInstanceIndex];
					Vector3 relativeCenter = cache.RelativeCenters[instanceIndex] + rootTranslation;
					if (!IsSphereVisible(relativeCenter, cache.WorldRadii[instanceIndex], shadowPlanes))
						continue;

					RenderInstanceData instance = cache.Instances[instanceIndex];
					Matrix4x4 model = instance.Model;
					model.M41 += rootTranslation.X;
					model.M42 += rootTranslation.Y;
					model.M43 += rootTranslation.Z;
					instance.Model = model;

					targetBatch ??= GetOrCreateShadowBatch(mesh);
					targetBatch.AddInstance(instance);
				}
			}
		}
	}

	private SceneShadowDrawBatch GetOrCreateShadowBatch(Mesh mesh)
	{
		if (_shadowBatches.TryGetValue(mesh.Id, out SceneShadowDrawBatch? batch))
			return batch;

		batch = new SceneShadowDrawBatch(mesh);
		_shadowBatches.Add(mesh.Id, batch);
		return batch;
	}

	public void ResetShadowCasters()
	{
		foreach (SceneShadowDrawBatch batch in _shadowBatches.Values)
			batch.Reset();
	}

	public void Clear()
	{
		foreach (MeshBoundsEntry entry in _meshBoundsCache.Values)
			entry.Mesh.LastReferenceReleased -= OnMeshLastReferenceReleased;

		_opaqueBatches.Clear();
		_transparentBatches.Clear();
		_sortedTransparentBatches.Clear();
		_shadowBatches.Clear();
		_multiMeshRenderCaches.Clear();
		_disposedMultiMeshScratch.Clear();
		_meshBoundsCache.Clear();
		_materialTransparencyCache.Clear();
		_batchKeyScratch.Clear();
		_releasedMeshes.Clear();

		VisibleInstanceCount = 0;
		OpaqueInstanceCount = 0;
		TransparentInstanceCount = 0;
		OpaqueBatchCount = 0;
	}

	private void ResetVisibleBatches()
	{
		foreach (SceneDrawBatch batch in _opaqueBatches.Values)
			batch.Reset();

		foreach (SceneTransparentBatch batch in _transparentBatches.Values)
			batch.Reset();

		_sortedTransparentBatches.Clear();

		VisibleInstanceCount = 0;
		OpaqueInstanceCount = 0;
		TransparentInstanceCount = 0;
		OpaqueBatchCount = 0;
	}

	private void AddInstance(
		Mesh mesh,
		Material material,
		RenderInstanceData instance,
		Vector3 relativeCenter,
		float worldRadius,
		float viewDepth,
		bool transparent)
	{
		BatchKey key = new(mesh.Id, material.Id);

		if (transparent)
		{
			if (!_transparentBatches.TryGetValue(key, out SceneTransparentBatch? batch))
			{
				batch = new SceneTransparentBatch(mesh, material);
				_transparentBatches.Add(key, batch);
			}

			batch.AddInstance(instance, viewDepth);
			return;
		}

		if (!_opaqueBatches.TryGetValue(key, out SceneDrawBatch? opaqueBatch))
		{
			opaqueBatch = new SceneDrawBatch(mesh, material);
			_opaqueBatches.Add(key, opaqueBatch);
		}

		opaqueBatch.AddInstance(instance, relativeCenter, worldRadius);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private bool IsTransparentCached(Material material)
	{
		Guid materialId = material.Id;
		if (_materialTransparencyCache.TryGetValue(materialId, out bool transparent))
			return transparent;

		transparent = IsTransparent(material);
		_materialTransparencyCache.Add(materialId, transparent);
		return transparent;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private bool IsTransparent(Material material) =>
		material.Opacity < 1.0 ||
		material.AlbedoColor.W < 1.0 ||
		material.UseAlphaBlending ||
		_textureHasAlpha(material.Albedo);

	private static bool TryGetRenderable(
		Entity entity,
		out Mesh mesh,
		out Material material,
		out Transform transform)
	{
		mesh = null!;
		material = null!;
		transform = default!;

		if (!entity.Has<MeshRenderer>())
			return false;

		MeshRenderer renderer = entity.Get<MeshRenderer>();
		if (!renderer.Visible ||
			renderer.Mesh == null ||
			renderer.Material == null ||
			!entity.Has<Transform>())
		{
			return false;
		}

		if (!IsValidRenderable(renderer.Mesh, renderer.Material))
			return false;

		mesh = renderer.Mesh;
		material = renderer.Material;
		transform = entity.Get<Transform>();
		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsValidRenderable(Mesh mesh, Material material)
	{
		MeshData data = mesh.Data;
		return data.VertexCount > 0 &&
			data.IndexCount > 0 &&
			data.HasNormals &&
			material.Opacity > 0.0 &&
			material.AlbedoColor.W > 0.0;
	}

	private MeshBounds GetOrCreateMeshBounds(Mesh mesh)
	{
		if (_meshBoundsCache.TryGetValue(mesh.Id, out MeshBoundsEntry? existing))
			return existing.Bounds;

		MeshData data = mesh.Data;
		int vertexCount = data.VertexCount;
		MeshBounds bounds;

		if (vertexCount == 0)
		{
			bounds = new MeshBounds(Vector3.Zero, 0f);
		}
		else
		{
			var positions = data.Positions;
			Vector3 firstPosition = ToVector3(positions[0]);
			Vector3 min = firstPosition;
			Vector3 max = firstPosition;

			for (int i = 1; i < vertexCount; i++)
			{
				Vector3 position = ToVector3(positions[i]);
				min = Vector3.Min(min, position);
				max = Vector3.Max(max, position);
			}

			Vector3 center = (min + max) * 0.5f;
			float radiusSquared = 0f;

			for (int i = 0; i < vertexCount; i++)
			{
				Vector3 position = ToVector3(positions[i]);
				radiusSquared = MathF.Max(
					radiusSquared,
					Vector3.DistanceSquared(center, position));
			}

			bounds = new MeshBounds(center, MathF.Sqrt(radiusSquared));
		}

		mesh.LastReferenceReleased += OnMeshLastReferenceReleased;
		_meshBoundsCache.Add(mesh.Id, new MeshBoundsEntry(mesh, bounds));

		// Cover a final release that races the subscription above.
		if (mesh.ReferenceCount == 0)
			_releasedMeshes.Enqueue(mesh);

		return bounds;
	}

	internal void ReleaseMesh(Guid meshId)
	{
		if (_meshBoundsCache.Remove(meshId, out MeshBoundsEntry? entry))
		{
			entry.Mesh.LastReferenceReleased -= OnMeshLastReferenceReleased;
			_meshBoundsReleaseCount++;
		}

		_batchKeyScratch.Clear();
		foreach (BatchKey key in _opaqueBatches.Keys)
		{
			if (key.MeshId == meshId)
				_batchKeyScratch.Add(key);
		}

		for (int i = 0; i < _batchKeyScratch.Count; i++)
			_opaqueBatches.Remove(_batchKeyScratch[i]);

		_batchKeyScratch.Clear();
		foreach (BatchKey key in _transparentBatches.Keys)
		{
			if (key.MeshId == meshId)
				_batchKeyScratch.Add(key);
		}

		for (int i = 0; i < _batchKeyScratch.Count; i++)
			_transparentBatches.Remove(_batchKeyScratch[i]);

		int writeIndex = 0;
		int sortedCount = _sortedTransparentBatches.Count;
		for (int readIndex = 0; readIndex < sortedCount; readIndex++)
		{
			SceneTransparentBatch batch = _sortedTransparentBatches[readIndex];
			if (batch.Mesh.Id == meshId)
				continue;

			_sortedTransparentBatches[writeIndex++] = batch;
		}

		if (writeIndex < sortedCount)
			_sortedTransparentBatches.RemoveRange(writeIndex, sortedCount - writeIndex);

		_shadowBatches.Remove(meshId);
	}

	private void OnMeshLastReferenceReleased(Mesh mesh) =>
		_releasedMeshes.Enqueue(mesh);

	internal void ProcessPendingMeshReleases()
	{
		while (_releasedMeshes.TryDequeue(out Mesh? mesh))
		{
			if (mesh is null || mesh.ReferenceCount != 0)
				continue;

			ReleaseMesh(mesh.Id);
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static Vector3 ToVector3(DVector3 value) =>
		new((float)value.X, (float)value.Y, (float)value.Z);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static float ComputeWorldRadius(MeshBounds bounds, Vector3 scale)
	{
		float maxScale = MathF.Max(
			MathF.Abs(scale.X),
			MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));

		return bounds.Radius * maxScale;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static float ComputeWorldRadius(
		MeshBounds bounds,
		in MultiMeshRootTransform root,
		Vector3 instanceScale)
	{
		float localMaximumScale = MathF.Max(
			MathF.Abs(instanceScale.X),
			MathF.Max(MathF.Abs(instanceScale.Y), MathF.Abs(instanceScale.Z)));
		return bounds.Radius * root.MaximumScale * localMaximumScale;
	}

	private static MultiMeshRootTransform CreateMultiMeshRootTransform(
		Transform transform,
		double cameraX,
		double cameraY,
		double cameraZ)
	{
		DVector3 positionD = transform.Position;
		DVector3 scaleD = transform.Scale;
		DQuaternion rotationD = transform.Quaternion;

		Vector3 translation = new(
			(float)(positionD.X - cameraX),
			(float)(positionD.Y - cameraY),
			(float)(positionD.Z - cameraZ));
		Vector3 scale = new((float)scaleD.X, (float)scaleD.Y, (float)scaleD.Z);
		Quaternion rotation = new(
			(float)rotationD.X,
			(float)rotationD.Y,
			(float)rotationD.Z,
			(float)rotationD.W);

		Matrix4x4 rotationMatrix = Matrix4x4.CreateFromQuaternion(rotation);
		Matrix4x4 model = Matrix4x4.CreateScale(scale) * rotationMatrix;

		bool invertible =
			MathF.Abs(scale.X) > 0.00000001f &&
			MathF.Abs(scale.Y) > 0.00000001f &&
			MathF.Abs(scale.Z) > 0.00000001f;

		Matrix4x4 normal = Matrix4x4.Identity;
		if (invertible)
		{
			normal = Matrix4x4.CreateScale(1f / scale.X, 1f / scale.Y, 1f / scale.Z) * rotationMatrix;
		}

		float maximumScale = MathF.Max(
			MathF.Abs(scale.X),
			MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));

		return new MultiMeshRootTransform(
			model,
			normal,
			invertible,
			maximumScale,
			translation,
			scale,
			rotation);
	}

	private static RenderInstanceData CreateLocalInstanceData(
		in MultiMeshRootTransform root,
		in MultiMeshInstance instance)
	{
		Quaternion rotation = instance.Rotation;
		Vector3 scale = instance.Scale;
		if (root.TranslationOnly &&
			MathF.Abs(rotation.X) <= 0.000001f &&
			MathF.Abs(rotation.Z) <= 0.000001f &&
			MathF.Abs(scale.X - scale.Y) <= 0.000001f &&
			MathF.Abs(scale.X - scale.Z) <= 0.000001f)
		{
			// Wheat instances use uniform scale and yaw. Cache the local transform once;
			// only the camera-relative root translation changes from frame to frame.
			float yawSin = 2f * rotation.Y * rotation.W;
			float yawCos = 1f - 2f * rotation.Y * rotation.Y;
			float uniformScale = scale.X;
			float inverseScale = MathF.Abs(uniformScale) > 0.00000001f ? 1f / uniformScale : 1f;

			Matrix4x4 fastModel = new(
				uniformScale * yawCos, 0f, -uniformScale * yawSin, 0f,
				0f, uniformScale, 0f, 0f,
				uniformScale * yawSin, 0f, uniformScale * yawCos, 0f,
				instance.Position.X, instance.Position.Y, instance.Position.Z, 1f);
			Matrix4x4 fastNormal = new(
				inverseScale * yawCos, 0f, -inverseScale * yawSin, 0f,
				0f, inverseScale, 0f, 0f,
				inverseScale * yawSin, 0f, inverseScale * yawCos, 0f,
				0f, 0f, 0f, 1f);

			return new RenderInstanceData
			{
				Model = fastModel,
				NormalRow0 = new Vector4(fastNormal.M11, fastNormal.M12, fastNormal.M13, 0f),
				NormalRow1 = new Vector4(fastNormal.M21, fastNormal.M22, fastNormal.M23, 0f),
				NormalRow2 = new Vector4(fastNormal.M31, fastNormal.M32, fastNormal.M33, 0f)
			};
		}

		Matrix4x4 localRotation = Matrix4x4.CreateFromQuaternion(rotation);
		Matrix4x4 model =
			Matrix4x4.CreateScale(scale) *
			localRotation *
			Matrix4x4.CreateTranslation(instance.Position) *
			root.Model;

		Matrix4x4 normal = Matrix4x4.Identity;
		if (root.Invertible &&
			MathF.Abs(scale.X) > 0.00000001f &&
			MathF.Abs(scale.Y) > 0.00000001f &&
			MathF.Abs(scale.Z) > 0.00000001f)
		{
			normal =
				Matrix4x4.CreateScale(1f / scale.X, 1f / scale.Y, 1f / scale.Z) *
				localRotation *
				root.Normal;
		}

		return new RenderInstanceData
		{
			Model = model,
			NormalRow0 = new Vector4(normal.M11, normal.M12, normal.M13, 0f),
			NormalRow1 = new Vector4(normal.M21, normal.M22, normal.M23, 0f),
			NormalRow2 = new Vector4(normal.M31, normal.M32, normal.M33, 0f)
		};
	}

	private static Matrix4x4 CreateModelMatrix(
		Transform transform,
		double cameraX,
		double cameraY,
		double cameraZ,
		out Vector3 scale,
		out Matrix4x4 rotationMatrix)
	{
		DVector3 positionD = transform.Position;
		DVector3 scaleD = transform.Scale;
		DVector3 rotationD = transform.Rotation;

		Vector3 position = new(
			(float)(positionD.X - cameraX),
			(float)(positionD.Y - cameraY),
			(float)(positionD.Z - cameraZ));

		scale = new Vector3(
			(float)scaleD.X,
			(float)scaleD.Y,
			(float)scaleD.Z);

		Vector3 rotation = new(
			(float)rotationD.X,
			(float)rotationD.Y,
			(float)rotationD.Z);

		const float DegreesToRadians = MathF.PI / 180f;
		Quaternion quaternion = Quaternion.CreateFromYawPitchRoll(
			rotation.Y * DegreesToRadians,
			rotation.X * DegreesToRadians,
			rotation.Z * DegreesToRadians);

		rotationMatrix = Matrix4x4.CreateFromQuaternion(quaternion);
		return Matrix4x4.CreateScale(scale) *
			rotationMatrix *
			Matrix4x4.CreateTranslation(position);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static RenderInstanceData CreateInstanceData(
		Matrix4x4 model,
		Vector3 scale,
		Matrix4x4 rotationMatrix)
	{
		Matrix4x4 normalMatrix = Matrix4x4.Identity;
		if (MathF.Abs(scale.X) > 0.00000001f &&
			MathF.Abs(scale.Y) > 0.00000001f &&
			MathF.Abs(scale.Z) > 0.00000001f)
		{
			normalMatrix = Matrix4x4.CreateScale(
				1f / scale.X,
				1f / scale.Y,
				1f / scale.Z) * rotationMatrix;
		}

		return new RenderInstanceData
		{
			Model = model,
			NormalRow0 = new Vector4(normalMatrix.M11, normalMatrix.M12, normalMatrix.M13, 0f),
			NormalRow1 = new Vector4(normalMatrix.M21, normalMatrix.M22, normalMatrix.M23, 0f),
			NormalRow2 = new Vector4(normalMatrix.M31, normalMatrix.M32, normalMatrix.M33, 0f)
		};
	}

	private static void CreateFrustumPlanes(
		Matrix4x4 matrix,
		Span<FrustumPlane> planes)
	{
		if (planes.Length < FrustumPlaneCount)
			throw new ArgumentException("Six frustum planes are required.", nameof(planes));

		planes[0] = new FrustumPlane(
			new Vector3(
				matrix.M11 + matrix.M14,
				matrix.M21 + matrix.M24,
				matrix.M31 + matrix.M34),
			matrix.M41 + matrix.M44);

		planes[1] = new FrustumPlane(
			new Vector3(
				matrix.M14 - matrix.M11,
				matrix.M24 - matrix.M21,
				matrix.M34 - matrix.M31),
			matrix.M44 - matrix.M41);

		planes[2] = new FrustumPlane(
			new Vector3(
				matrix.M12 + matrix.M14,
				matrix.M22 + matrix.M24,
				matrix.M32 + matrix.M34),
			matrix.M42 + matrix.M44);

		planes[3] = new FrustumPlane(
			new Vector3(
				matrix.M14 - matrix.M12,
				matrix.M24 - matrix.M22,
				matrix.M34 - matrix.M32),
			matrix.M44 - matrix.M42);

		planes[4] = new FrustumPlane(
			new Vector3(matrix.M13, matrix.M23, matrix.M33),
			matrix.M43);

		planes[5] = new FrustumPlane(
			new Vector3(
				matrix.M14 - matrix.M13,
				matrix.M24 - matrix.M23,
				matrix.M34 - matrix.M33),
			matrix.M44 - matrix.M43);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsSphereVisible(
		Vector3 center,
		float radius,
		ReadOnlySpan<FrustumPlane> planes)
	{
		if (Sse41.IsSupported)
			return IsSphereVisibleSse41(center, radius, planes);

		return IsSphereVisibleScalar(center, radius, planes);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsSphereVisibleSse41(
		Vector3 center,
		float radius,
		ReadOnlySpan<FrustumPlane> planes)
	{
		Vector128<float> sphere = Vector128.Create(center.X, center.Y, center.Z, 1f);
		float negativeRadius = -radius;

		for (int i = 0; i < planes.Length; i++)
		{
			float distance = Sse41.DotProduct(
				planes[i].Equation,
				sphere,
				0xF1).GetElement(0);

			if (distance < negativeRadius)
				return false;
		}

		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsSphereVisibleScalar(
		Vector3 center,
		float radius,
		ReadOnlySpan<FrustumPlane> planes)
	{
		float negativeRadius = -radius;
		for (int i = 0; i < planes.Length; i++)
		{
			Vector128<float> equation = planes[i].Equation;
			float distance =
				equation.GetElement(0) * center.X +
				equation.GetElement(1) * center.Y +
				equation.GetElement(2) * center.Z +
				equation.GetElement(3);

			if (distance < negativeRadius)
				return false;
		}

		return true;
	}

	private readonly record struct BatchKey(Guid MeshId, Guid MaterialId);

	private sealed class MeshBoundsEntry
	{
		public Mesh Mesh { get; }
		public MeshBounds Bounds { get; }

		public MeshBoundsEntry(Mesh mesh, MeshBounds bounds)
		{
			Mesh = mesh;
			Bounds = bounds;
		}
	}

	private readonly struct MultiMeshRootTransform
	{
		public Matrix4x4 Model { get; }
		public Matrix4x4 Normal { get; }
		public bool Invertible { get; }
		public float MaximumScale { get; }
		public Vector3 Translation { get; }
		public Vector3 Scale { get; }
		public Quaternion Rotation { get; }
		public bool TranslationOnly { get; }

		public MultiMeshRootTransform(
			Matrix4x4 model,
			Matrix4x4 normal,
			bool invertible,
			float maximumScale,
			Vector3 translation,
			Vector3 scale,
			Quaternion rotation)
		{
			Model = model;
			Normal = normal;
			Invertible = invertible;
			MaximumScale = maximumScale;
			Translation = translation;
			Scale = scale;
			Rotation = rotation;
			TranslationOnly =
				MathF.Abs(scale.X - 1f) <= 0.000001f &&
				MathF.Abs(scale.Y - 1f) <= 0.000001f &&
				MathF.Abs(scale.Z - 1f) <= 0.000001f &&
				MathF.Abs(rotation.X) <= 0.000001f &&
				MathF.Abs(rotation.Y) <= 0.000001f &&
				MathF.Abs(rotation.Z) <= 0.000001f &&
				MathF.Abs(rotation.W - 1f) <= 0.000001f;
		}
	}

	private readonly record struct MultiMeshSpatialChunkKey(int X, int Z);

	private sealed class MultiMeshSpatialChunk
	{
		private bool _hasBounds;
		private Vector3 _minimum;
		private Vector3 _maximum;
		private float _maximumInstanceRadius;

		public List<int> InstanceIndices { get; } = new();
		public Vector3 Center { get; private set; }
		public float Radius { get; private set; }

		public void Reset()
		{
			InstanceIndices.Clear();
			_hasBounds = false;
			_minimum = Vector3.Zero;
			_maximum = Vector3.Zero;
			_maximumInstanceRadius = 0f;
			Center = Vector3.Zero;
			Radius = 0f;
		}

		public void Add(int instanceIndex, Vector3 center, float radius)
		{
			InstanceIndices.Add(instanceIndex);
			if (!_hasBounds)
			{
				_minimum = center;
				_maximum = center;
				_maximumInstanceRadius = radius;
				_hasBounds = true;
				return;
			}

			_minimum = Vector3.Min(_minimum, center);
			_maximum = Vector3.Max(_maximum, center);
			_maximumInstanceRadius = MathF.Max(_maximumInstanceRadius, radius);
		}

		public void Complete()
		{
			if (!_hasBounds)
				return;

			Center = (_minimum + _maximum) * 0.5f;
			Vector3 extents = (_maximum - _minimum) * 0.5f;
			Radius = extents.Length() + _maximumInstanceRadius;
		}
	}

	private sealed class MultiMeshBatchRenderCache
	{
		public RenderInstanceData[] Instances = Array.Empty<RenderInstanceData>();
		public Vector3[] RelativeCenters = Array.Empty<Vector3>();
		public float[] WorldRadii = Array.Empty<float>();
		public List<MultiMeshSpatialChunk> SpatialChunks { get; } = new();
		private readonly Dictionary<MultiMeshSpatialChunkKey, MultiMeshSpatialChunk> _spatialChunkLookup = new();
		private readonly Stack<MultiMeshSpatialChunk> _spatialChunkPool = new();
		public Vector3 RootScale;
		public Quaternion RootRotation;
		public bool HasRootTransform;
		public bool SpatialChunkRebuildPending;

		public void EnsureCapacity(int required)
		{
			if (required <= Instances.Length)
				return;

			int capacity = Math.Max(64, Instances.Length);
			while (capacity < required)
				capacity = capacity > int.MaxValue / 2 ? required : capacity * 2;

			Array.Resize(ref Instances, capacity);
			Array.Resize(ref RelativeCenters, capacity);
			Array.Resize(ref WorldRadii, capacity);
		}

		public void BeginSpatialChunkRebuild()
		{
			for (int i = 0; i < SpatialChunks.Count; i++)
			{
				MultiMeshSpatialChunk chunk = SpatialChunks[i];
				chunk.Reset();
				_spatialChunkPool.Push(chunk);
			}

			SpatialChunks.Clear();
			_spatialChunkLookup.Clear();
		}

		private static int GetCellCoordinate(float value)
		{
			float cell = MathF.Floor(value / SceneCollector.MultiMeshSpatialChunkSize);
			if (float.IsNaN(cell))
				return 0;
			if (cell <= int.MinValue)
				return int.MinValue;
			if (cell >= int.MaxValue)
				return int.MaxValue;

			return (int)cell;
		}

		public void AddSpatialInstance(int instanceIndex, Vector3 center, float radius)
		{
			int cellX = GetCellCoordinate(center.X);
			int cellZ = GetCellCoordinate(center.Z);
			MultiMeshSpatialChunkKey key = new(cellX, cellZ);

			if (!_spatialChunkLookup.TryGetValue(key, out MultiMeshSpatialChunk? chunk))
			{
				chunk = _spatialChunkPool.Count > 0
					? _spatialChunkPool.Pop()
					: new MultiMeshSpatialChunk();
				_spatialChunkLookup.Add(key, chunk);
				SpatialChunks.Add(chunk);
			}

			chunk.Add(instanceIndex, center, radius);
		}

		public void FinishSpatialChunkRebuild()
		{
			for (int i = 0; i < SpatialChunks.Count; i++)
				SpatialChunks[i].Complete();
		}
	}

	private readonly struct MeshBounds
	{
		public Vector3 Center { get; }
		public float Radius { get; }

		public MeshBounds(Vector3 center, float radius)
		{
			Center = center;
			Radius = radius;
		}
	}

	private readonly struct FrustumPlane
	{
		public Vector128<float> Equation { get; }

		public FrustumPlane(Vector3 normal, float distance)
		{
			float lengthSquared = normal.LengthSquared();
			if (lengthSquared > 0.000000000001f)
			{
				float inverseLength = 1f / MathF.Sqrt(lengthSquared);
				Equation = Vector128.Create(
					normal.X * inverseLength,
					normal.Y * inverseLength,
					normal.Z * inverseLength,
					distance * inverseLength);
			}
			else
			{
				Equation = Vector128.Create(normal.X, normal.Y, normal.Z, distance);
			}
		}
	}

	private sealed class TransparentBatchComparer : IComparer<SceneTransparentBatch>
	{
		public static readonly TransparentBatchComparer Instance = new();

		public int Compare(SceneTransparentBatch? left, SceneTransparentBatch? right)
		{
			if (ReferenceEquals(left, right))
				return 0;
			if (left is null)
				return -1;
			if (right is null)
				return 1;

			int depthComparison = right.AverageViewDepth.CompareTo(left.AverageViewDepth);
			if (depthComparison != 0)
				return depthComparison;

			int meshComparison = left.Mesh.Id.CompareTo(right.Mesh.Id);
			if (meshComparison != 0)
				return meshComparison;

			return left.Material.Id.CompareTo(right.Material.Id);
		}
	}
}