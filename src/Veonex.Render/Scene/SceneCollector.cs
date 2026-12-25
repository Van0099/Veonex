using System.Collections.Concurrent;
using System.Numerics;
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

	private void EnsureCapacity(int requiredCapacity)
	{
		if (requiredCapacity <= _instances.Length)
			return;

		int newCapacity = checked(_instances.Length * 2);
		if (newCapacity < requiredCapacity)
			newCapacity = requiredCapacity;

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

	private void EnsureCapacity(int requiredCapacity)
	{
		if (requiredCapacity <= _instances.Length)
			return;

		int newCapacity = checked(_instances.Length * 2);
		if (newCapacity < requiredCapacity)
			newCapacity = requiredCapacity;

		Array.Resize(ref _instances, newCapacity);
		Array.Resize(ref _viewDepths, newCapacity);
	}

	private sealed class TransparentDepthComparer : IComparer<float>
	{
		public static readonly TransparentDepthComparer Instance = new();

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
		if (InstanceCount == _instances.Length)
		{
			Array.Resize(ref _instances, checked(_instances.Length * 2));
		}

		_instances[InstanceCount++] = instance;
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

	private readonly Func<string?, bool> _textureHasAlpha;

	private readonly Dictionary<BatchKey, SceneDrawBatch> _opaqueBatches = [];
	private readonly Dictionary<BatchKey, SceneTransparentBatch> _transparentBatches = [];
	private readonly List<SceneTransparentBatch> _sortedTransparentBatches = [];
	private readonly Dictionary<Guid, SceneShadowDrawBatch> _shadowBatches = [];
	private readonly Dictionary<Guid, MeshBoundsEntry> _meshBoundsCache = [];
	private readonly ConcurrentQueue<Mesh> _releasedMeshes = new();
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
		ResetVisibleBatches();

		Span<FrustumPlane> frustumPlanes = stackalloc FrustumPlane[FrustumPlaneCount];
		CreateFrustumPlanes(viewProjection, frustumPlanes);

		foreach (Entity entity in scene.Entities)
		{
			if (!TryGetRenderable(entity, out Mesh mesh, out Material material, out Transform transform))
				continue;

			RenderInstanceData instance = CreateInstanceData(
				transform,
				cameraX,
				cameraY,
				cameraZ);

			MeshBounds bounds = GetOrCreateMeshBounds(mesh);
			Vector3 relativeCenter = Vector3.Transform(bounds.Center, instance.Model);
			float worldRadius = ComputeWorldRadius(bounds, transform);

			if (!IsSphereVisible(relativeCenter, worldRadius, frustumPlanes))
				continue;

			float viewDepth = Vector3.Dot(relativeCenter, cameraForward);
			AddInstance(
				mesh,
				material,
				instance,
				relativeCenter,
				worldRadius,
				viewDepth);
		}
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
		ResetShadowCasters();

		Span<FrustumPlane> shadowPlanes = stackalloc FrustumPlane[FrustumPlaneCount];
		CreateFrustumPlanes(shadowViewProjection, shadowPlanes);

		foreach (Entity entity in scene.Entities)
		{
			if (!TryGetRenderable(entity, out Mesh mesh, out Material material, out Transform transform))
				continue;

			if (IsTransparent(material))
				continue;

			RenderInstanceData instance = CreateInstanceData(
				transform,
				cameraX,
				cameraY,
				cameraZ);

			MeshBounds bounds = GetOrCreateMeshBounds(mesh);
			Vector3 relativeCenter = Vector3.Transform(bounds.Center, instance.Model);
			float worldRadius = ComputeWorldRadius(bounds, transform);

			if (!IsSphereVisible(relativeCenter, worldRadius, shadowPlanes))
				continue;

			if (!_shadowBatches.TryGetValue(mesh.Id, out SceneShadowDrawBatch? batch))
			{
				batch = new SceneShadowDrawBatch(mesh);
				_shadowBatches.Add(mesh.Id, batch);
			}

			batch.AddInstance(instance);
		}

		int total = 0;
		foreach (SceneShadowDrawBatch batch in _shadowBatches.Values)
			total = checked(total + batch.InstanceCount);

		return total;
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
		_meshBoundsCache.Clear();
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
		float viewDepth)
	{
		BatchKey key = new(mesh.Id, material.Id);

		if (IsTransparent(material))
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

		MeshData data = renderer.Mesh.Data;
		if (data.VertexCount <= 0 || data.IndexCount <= 0 || !data.HasNormals)
			return false;

		if (renderer.Material.Opacity <= 0.0 || renderer.Material.AlbedoColor.W <= 0.0)
			return false;

		mesh = renderer.Mesh;
		material = renderer.Material;
		transform = entity.Get<Transform>();
		return true;
	}

	private MeshBounds GetOrCreateMeshBounds(Mesh mesh)
	{
		if (_meshBoundsCache.TryGetValue(mesh.Id, out MeshBoundsEntry? existing))
			return existing.Bounds;

		MeshData data = mesh.Data;
		MeshBounds bounds;

		if (data.VertexCount == 0)
		{
			bounds = new MeshBounds(Vector3.Zero, 0f);
		}
		else
		{
			Vector3 firstPosition = ToVector3(data.Positions[0]);
			Vector3 min = firstPosition;
			Vector3 max = firstPosition;

			for (int i = 1; i < data.VertexCount; i++)
			{
				Vector3 position = ToVector3(data.Positions[i]);
				min = Vector3.Min(min, position);
				max = Vector3.Max(max, position);
			}

			Vector3 center = (min + max) * 0.5f;
			float radiusSquared = 0f;

			for (int i = 0; i < data.VertexCount; i++)
			{
				Vector3 position = ToVector3(data.Positions[i]);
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

		foreach (BatchKey key in _opaqueBatches.Keys
			.Where(key => key.MeshId == meshId)
			.ToArray())
		{
			_opaqueBatches.Remove(key);
		}

		foreach (BatchKey key in _transparentBatches.Keys
			.Where(key => key.MeshId == meshId)
			.ToArray())
		{
			_transparentBatches.Remove(key);
		}

		_sortedTransparentBatches.RemoveAll(batch => batch.Mesh.Id == meshId);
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

	private static Vector3 ToVector3(DVector3 value) =>
		new((float)value.X, (float)value.Y, (float)value.Z);

	private static float ComputeWorldRadius(MeshBounds bounds, Transform transform)
	{
		Vector3 scale = new(
			(float)transform.Scale.X,
			(float)transform.Scale.Y,
			(float)transform.Scale.Z);

		float maxScale = MathF.Max(
			MathF.Abs(scale.X),
			MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));

		return bounds.Radius * maxScale;
	}

	private static RenderInstanceData CreateInstanceData(
		Transform transform,
		double cameraX,
		double cameraY,
		double cameraZ)
	{
		Vector3 position = new(
			(float)(transform.Position.X - cameraX),
			(float)(transform.Position.Y - cameraY),
			(float)(transform.Position.Z - cameraZ));

		Vector3 scale = new(
			(float)transform.Scale.X,
			(float)transform.Scale.Y,
			(float)transform.Scale.Z);

		Vector3 rotation = new(
			(float)transform.Rotation.X,
			(float)transform.Rotation.Y,
			(float)transform.Rotation.Z);

		const float DegreesToRadians = MathF.PI / 180f;
		Quaternion quaternion = Quaternion.CreateFromYawPitchRoll(
			rotation.Y * DegreesToRadians,
			rotation.X * DegreesToRadians,
			rotation.Z * DegreesToRadians);

		Matrix4x4 rotationMatrix = Matrix4x4.CreateFromQuaternion(quaternion);
		Matrix4x4 model =
			Matrix4x4.CreateScale(scale) *
			rotationMatrix *
			Matrix4x4.CreateTranslation(position);

		Matrix4x4 normalMatrix = Matrix4x4.Identity;
		if (MathF.Abs(scale.X) > 0.00000001f &&
			MathF.Abs(scale.Y) > 0.00000001f &&
			MathF.Abs(scale.Z) > 0.00000001f)
		{
			normalMatrix =
				Matrix4x4.CreateScale(
					1f / scale.X,
					1f / scale.Y,
					1f / scale.Z) *
				rotationMatrix;
		}

		return new RenderInstanceData
		{
			Model = model,
			NormalRow0 = new Vector4(
				normalMatrix.M11,
				normalMatrix.M12,
				normalMatrix.M13,
				normalMatrix.M14),
			NormalRow1 = new Vector4(
				normalMatrix.M21,
				normalMatrix.M22,
				normalMatrix.M23,
				normalMatrix.M24),
			NormalRow2 = new Vector4(
				normalMatrix.M31,
				normalMatrix.M32,
				normalMatrix.M33,
				normalMatrix.M34)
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

	private static bool IsSphereVisible(
		Vector3 center,
		float radius,
		ReadOnlySpan<FrustumPlane> planes)
	{
		for (int i = 0; i < planes.Length; i++)
		{
			FrustumPlane plane = planes[i];
			float distance = Vector3.Dot(plane.Normal, center) + plane.Distance;

			if (distance < -radius)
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

	[StructLayout(LayoutKind.Sequential)]
	private readonly struct FrustumPlane
	{
		public Vector3 Normal { get; }
		public float Distance { get; }

		public FrustumPlane(Vector3 normal, float distance)
		{
			float lengthSquared = normal.LengthSquared();
			if (lengthSquared > 0.000000000001f)
			{
				float inverseLength = 1f / MathF.Sqrt(lengthSquared);
				Normal = normal * inverseLength;
				Distance = distance * inverseLength;
			}
			else
			{
				Normal = normal;
				Distance = distance;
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