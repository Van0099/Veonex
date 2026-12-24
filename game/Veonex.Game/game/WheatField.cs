using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veonex.Core;
using Veonex.Mathematics;

namespace Veonex.Game;

/// <summary>Configuration for one radial wheat LOD.</summary>
public sealed class WheatFieldLodSettings
{
	public string Name { get; init; } = "LOD";
	/// <summary>World-space radius at which this LOD starts.</summary>
	public double StartDistance { get; init; }
	/// <summary>Deterministic fraction of cells retained by this LOD.</summary>
	public double Density { get; init; } = 1.0;
	public IReadOnlyList<Mesh>? Meshes { get; init; }
	public Material? Material { get; init; }
	public int? MaximumVerticesPerChunk { get; init; }
}

/// <summary>Configuration for an asynchronously streamed, procedurally populated wheat field.</summary>
public sealed class WheatFieldSettings
{
	public double CenterX { get; init; }
	public double CenterZ { get; init; }

	/// <summary>World-space width/depth of one detailed chunk.</summary>
	public double ChunkSize { get; init; } = 32.0;
	public double Spacing { get; init; } = 0.55;
	public double Jitter { get; init; } = 0.35;
	public double EmptyCellProbability { get; init; } = 0.04;

	public double MinimumScale { get; init; } = 0.9;
	public double MaximumScale { get; init; } = 1.1;
	public double MinimumYaw { get; init; } = 0.0;
	public double MaximumYaw { get; init; } = 360.0;

	public double LoadDistance { get; init; } = 192.0;
	public double UnloadDistance { get; init; } = 224.0;

	/// <summary>Maximum number of background builds started in one UpdateStreaming call.</summary>
	public int MaximumChunkBuildsPerFrame { get; init; } = 1;

	/// <summary>Maximum number of chunk geometry jobs running simultaneously.</summary>
	public int MaximumConcurrentChunkBuilds { get; init; } = 1;

	/// <summary>Maximum number of completed chunks committed to the scene per frame.</summary>
	public int MaximumChunkCommitsPerFrame { get; init; } = 1;

	public int MaximumLoadedChunkCount { get; init; } = 192;
	public int MaximumPlantsPerChunk { get; init; } = 8_192;
	public int MaximumVerticesPerChunk { get; init; } = 3_000_000;
	public long MaximumTotalVertexCount { get; init; } = 8_000_000;
	public long MaximumTotalTriangleCount { get; init; } = 40_000_000;

	/// <summary>
	/// The radial LOD center is refreshed after the target moves this far.
	/// A small dead zone avoids rebuilding ring-intersecting chunks every frame.
	/// </summary>
	public double LodUpdateDistance { get; init; } = 1.0;

	/// <summary>Kept for compatibility with earlier settings. Radial per-plant LODs do not use chunk hysteresis.</summary>
	public double TransitionHysteresis { get; init; } = 2.0;

	/// <summary>Additional radial LODs. Constructor meshes represent the innermost/highest-detail LOD.</summary>
	public IReadOnlyList<WheatFieldLodSettings> Lods { get; init; } = Array.Empty<WheatFieldLodSettings>();

	/// <summary>Creates one merged wheat-colored surface over the currently rendered Terrain area.</summary>
	public bool EnableFarCover { get; init; } = true;
	public int FarCoverResolution { get; init; }
	public double FarCoverStartDistance { get; init; } = 128.0;
	public double FarPlaneYOffset { get; init; } = 0.035;
	public DVector4 FarColor { get; init; } = new(0.68, 0.55, 0.23, 1.0);
	public Material? FarMaterial { get; init; }
	public ulong Seed { get; init; } = 0xD1B54A32D192ED03UL;
}

/// <summary>
/// Streams deterministic wheat chunks around a moving target.
/// CPU-side geometry generation runs on worker threads. Scene/entity/renderer
/// creation and removal always happen on the thread calling UpdateStreaming.
/// Chunks are only spatial streaming/build units. Each plant independently selects
/// its LOD from radial distance to the target, forming concentric LOD circles.
/// </summary>
public sealed class WheatField : IDisposable
{
	private const int HardMaximumPlantCountPerChunk = 262_144;
	private const int HardMaximumVerticesPerChunk = 4_000_000;
	private const int HardMaximumLodCount = 8;
	private const int HardMaximumFarCoverVertexCount = 1_048_576;
	private const long HardMaximumTotalVertexCount = 64_000_000;
	private const long HardMaximumTotalTriangleCount = 200_000_000;
	private const double DegreesToRadians = Math.PI / 180.0;

	private const ulong PositionXSalt = 0xA24BAED4963EE407UL;
	private const ulong PositionZSalt = 0x9FB21C651E98DF25UL;
	private const ulong RotationSalt = 0xC13FA9A902A6328FUL;
	private const ulong ScaleSalt = 0x91E10DA5C79E7B1DUL;
	private const ulong EmptyCellSalt = 0xDB4F0B9175AE2165UL;
	private const ulong LodDensitySalt = 0xB7E151628AED2A6BUL;

	private readonly Scene _scene;
	private readonly Terrain _terrain;
	private readonly WheatFieldSettings _settings;
	private readonly LodDefinition[] _lods;
	private readonly Material? _farMaterial;
	private readonly string _entityPrefix;

	private readonly Dictionary<ChunkCoordinate, LoadedChunk> _loadedChunks = new();
	private readonly Dictionary<ChunkCoordinate, PendingBuild> _buildingChunks = new();
	private readonly HashSet<ChunkCoordinate> _desiredChunks = new();
	private readonly HashSet<ChunkCoordinate> _chunksToRebuild = new();
	private readonly HashSet<ChunkCoordinate> _blockedChunks = new();
	private readonly PriorityQueue<ChunkCoordinate, double> _pendingChunks = new();
	private readonly List<ChunkCoordinate> _chunksToRemove = new();
	private readonly List<ChunkCoordinate> _completedBuilds = new();

	private readonly int _cellsPerChunk;
	private readonly double _cellSize;
	private readonly int _farResolution;
	private readonly int[] _lodPlantCounts;

	private Entity? _farCoverEntity;
	private long _farCoverCenterX;
	private long _farCoverCenterZ;
	private bool _hasFarCover;
	private int _farCoverVertexCount;
	private long _farCoverTriangleCount;
	private long _farCoverCpuBytes;
	private long _farCoverGpuBytes;

	private Task<FarCoverBuildResult?>? _farCoverBuildTask;
	private CancellationTokenSource? _farCoverBuildCancellation;
	private long _farCoverBuildCenterX;
	private long _farCoverBuildCenterZ;

	private bool _hasLodCenter;
	private double _lodCenterX;
	private double _lodCenterZ;
	private double _lodDirectionX;
	private double _lodDirectionZ;
	private int _lodRevision;

	private long _loadedPlants;
	private long _loadedVertices;
	private long _loadedTriangles;
	private long _loadedCpuBytes;
	private long _loadedGpuBytes;
	private bool _disposed;

	public int PlantCount => checked((int)_loadedPlants);
	public int LoadedChunkCount => _loadedChunks.Count;
	public bool HasFarCover => _farCoverEntity is not null;

	/// <summary>Number of active MeshRenderer entities owned by the field.</summary>
	public int RenderObjectCount
	{
		get
		{
			int count = _farCoverEntity is null ? 0 : 1;
			foreach (LoadedChunk chunk in _loadedChunks.Values)
				count += chunk.Parts.Count;
			return count;
		}
	}

	public int VisibleRenderObjectCount => RenderObjectCount;
	public int LodCount => _lods.Length;
	public int SourceMeshCount { get; }
	public int VerticesPerPlant { get; }
	public long TrianglesPerPlant { get; }
	public IReadOnlyList<int> LodPlantCounts => _lodPlantCounts;
	public long EstimatedTotalTriangles => _loadedTriangles;
	public long EstimatedCpuGeometryBytes => _loadedCpuBytes;
	public long EstimatedGpuGeometryBytes => _loadedGpuBytes;
	public int ActiveBuildCount => _buildingChunks.Count;

	public WheatField(
		Scene scene,
		Terrain terrain,
		IReadOnlyList<Mesh> meshes,
		Material material,
		WheatFieldSettings? settings = null)
	{
		ArgumentNullException.ThrowIfNull(scene);
		ArgumentNullException.ThrowIfNull(terrain);
		ArgumentNullException.ThrowIfNull(meshes);
		ArgumentNullException.ThrowIfNull(material);

		if (meshes.Count == 0)
			throw new ArgumentException("At least one wheat mesh is required.", nameof(meshes));

		_scene = scene;
		_terrain = terrain;
		_settings = settings ?? new WheatFieldSettings();
		_entityPrefix = $"WheatField_{Guid.NewGuid():N}";

		ValidateSettings(_settings);
		_lods = CreateLodDefinitions(meshes, material, _settings);
		SourceMeshCount = _lods[0].Meshes.Length;
		VerticesPerPlant = _lods[0].VerticesPerPlant;
		TrianglesPerPlant = _lods[0].TrianglesPerPlant;
		_lodPlantCounts = new int[_lods.Length];

		_cellsPerChunk = Math.Max(1, checked((int)Math.Ceiling(_settings.ChunkSize / _settings.Spacing)));
		_cellSize = _settings.ChunkSize / _cellsPerChunk;
		_farResolution = _settings.FarCoverResolution > 0
			? _settings.FarCoverResolution
			: terrain.Resolution;

		_farMaterial = _settings.EnableFarCover
			? _settings.FarMaterial ?? new Material("WheatFieldFarMaterial", "Basic", _settings.FarColor)
			: null;
	}

	/// <summary>Call once per frame on the Scene/render thread, before RenderFrame.</summary>
	public void UpdateStreaming(DVector3 targetPosition)
	{
		ThrowIfDisposed();

		if (!double.IsFinite(targetPosition.X) ||
			!double.IsFinite(targetPosition.Y) ||
			!double.IsFinite(targetPosition.Z))
		{
			throw new ArgumentOutOfRangeException(nameof(targetPosition), "Target position must contain finite coordinates.");
		}

		UpdateLodCenter(targetPosition);

		if (_settings.EnableFarCover)
			UpdateFarCover(targetPosition);

		UpdateDetailedStreaming(targetPosition);
	}

	private void ThrowIfDisposed()
	{
		if (_disposed)
			throw new ObjectDisposedException(nameof(WheatField));
	}

	public void Dispose()
	{
		if (_disposed)
			return;

		_disposed = true;

		if (_farCoverBuildTask is not null && _farCoverBuildCancellation is not null)
		{
			Task<FarCoverBuildResult?> farTask = _farCoverBuildTask;
			CancellationTokenSource farCancellation = _farCoverBuildCancellation;
			farCancellation.Cancel();

			_ = farTask.ContinueWith(
				task =>
				{
					_ = task.Exception;
					farCancellation.Dispose();
				},
				CancellationToken.None,
				TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);
		}

		_farCoverBuildTask = null;
		_farCoverBuildCancellation = null;

		foreach (PendingBuild pending in _buildingChunks.Values)
		{
			pending.Cancellation.Cancel();
			_ = pending.Task.ContinueWith(
				task =>
				{
					_ = task.Exception;
					pending.Cancellation.Dispose();
				},
				CancellationToken.None,
				TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);
		}

		_buildingChunks.Clear();

		foreach (LoadedChunk chunk in _loadedChunks.Values)
			RemoveLoadedChunkEntities(chunk);

		_loadedChunks.Clear();
		_desiredChunks.Clear();
		_chunksToRebuild.Clear();
		_blockedChunks.Clear();
		_pendingChunks.Clear();

		if (_farCoverEntity is not null)
			_scene.Remove(_farCoverEntity);

		_farCoverEntity = null;
		Array.Clear(_lodPlantCounts, 0, _lodPlantCounts.Length);
		_loadedPlants = 0;
		_loadedVertices = 0;
		_loadedTriangles = 0;
		_loadedCpuBytes = 0;
		_loadedGpuBytes = 0;
		_farCoverVertexCount = 0;
		_farCoverTriangleCount = 0;
		_farCoverCpuBytes = 0;
		_farCoverGpuBytes = 0;
	}

	// -------------------------------------------------------------------------
	// Radial LOD center
	// -------------------------------------------------------------------------

	private void UpdateLodCenter(DVector3 targetPosition)
	{
		if (!_hasLodCenter)
		{
			_lodCenterX = targetPosition.X;
			_lodCenterZ = targetPosition.Z;
			_hasLodCenter = true;
			_lodRevision++;
			return;
		}

		double dx = targetPosition.X - _lodCenterX;
		double dz = targetPosition.Z - _lodCenterZ;
		double movementSquared = dx * dx + dz * dz;
		double updateDistance = _settings.LodUpdateDistance;

		if (movementSquared < updateDistance * updateDistance)
			return;

		double oldX = _lodCenterX;
		double oldZ = _lodCenterZ;
		double movement = Math.Sqrt(movementSquared);
		_lodCenterX = targetPosition.X;
		_lodCenterZ = targetPosition.Z;
		_lodDirectionX = dx / movement;
		_lodDirectionZ = dz / movement;
		_lodRevision++;
		_blockedChunks.Clear();

		// Chunks are only spatial build containers. LOD is evaluated per plant
		// against circular distance from the current target. Rebuild only chunks
		// where at least one plant actually changes its radial LOD or density.
		foreach (ChunkCoordinate coordinate in _loadedChunks.Keys)
		{
			if (ChunkMayCrossLodBoundary(coordinate, oldX, oldZ, _lodCenterX, _lodCenterZ, movement) &&
				ChunkHasLodChanges(coordinate, oldX, oldZ, _lodCenterX, _lodCenterZ))
			{
				_chunksToRebuild.Add(coordinate);
			}
		}

		foreach ((ChunkCoordinate coordinate, PendingBuild pending) in _buildingChunks)
		{
			bool changed = ChunkMayCrossLodBoundary(
				coordinate,
				oldX,
				oldZ,
				_lodCenterX,
				_lodCenterZ,
				movement) &&
				ChunkHasLodChanges(coordinate, oldX, oldZ, _lodCenterX, _lodCenterZ);

			if (changed)
				pending.Cancellation.Cancel();
			else
				// The pending geometry remains valid because no plant in this chunk
				// changed its radial LOD assignment between the two centers.
				pending.Revision = _lodRevision;
		}
	}

	private bool ChunkHasLodChanges(
		ChunkCoordinate coordinate,
		double oldCenterX,
		double oldCenterZ,
		double newCenterX,
		double newCenterZ)
	{
		if (_lods.Length <= 1)
			return false;

		for (int z = 0; z < _cellsPerChunk; z++)
		{
			long globalZ = checked(coordinate.Z * _cellsPerChunk + z);

			for (int x = 0; x < _cellsPerChunk; x++)
			{
				long globalX = checked(coordinate.X * _cellsPerChunk + x);

				bool existedBefore = TryGetPlantPlacement(
					coordinate, x, z, globalX, globalZ,
					oldCenterX, oldCenterZ,
					out PlantPlacement oldPlacement);

				bool existsNow = TryGetPlantPlacement(
					coordinate, x, z, globalX, globalZ,
					newCenterX, newCenterZ,
					out PlantPlacement newPlacement);

				if (existedBefore != existsNow ||
					(existedBefore && oldPlacement.LodIndex != newPlacement.LodIndex))
				{
					return true;
				}
			}
		}

		return false;
	}

	private bool ChunkMayCrossLodBoundary(
		ChunkCoordinate coordinate,
		double oldCenterX,
		double oldCenterZ,
		double newCenterX,
		double newCenterZ,
		double movement)
	{
		if (_lods.Length <= 1)
			return false;

		GetChunkBounds(coordinate, out double minX, out double maxX, out double minZ, out double maxZ);

		for (int i = 1; i < _lods.Length; i++)
		{
			double radius = _lods[i].StartDistance;
			if (CircleMayIntersectBounds(radius, oldCenterX, oldCenterZ, minX, maxX, minZ, maxZ, movement) ||
				CircleMayIntersectBounds(radius, newCenterX, newCenterZ, minX, maxX, minZ, maxZ, movement))
			{
				return true;
			}
		}

		return false;
	}

	private static bool CircleMayIntersectBounds(
		double radius,
		double centerX,
		double centerZ,
		double minX,
		double maxX,
		double minZ,
		double maxZ,
		double margin)
	{
		double nearestX = centerX < minX ? minX - centerX : centerX > maxX ? centerX - maxX : 0.0;
		double nearestZ = centerZ < minZ ? minZ - centerZ : centerZ > maxZ ? centerZ - maxZ : 0.0;
		double minDistance = Math.Sqrt(nearestX * nearestX + nearestZ * nearestZ);

		double farthestX = Math.Max(Math.Abs(centerX - minX), Math.Abs(centerX - maxX));
		double farthestZ = Math.Max(Math.Abs(centerZ - minZ), Math.Abs(centerZ - maxZ));
		double maxDistance = Math.Sqrt(farthestX * farthestX + farthestZ * farthestZ);

		return radius >= minDistance - margin && radius <= maxDistance + margin;
	}

	// -------------------------------------------------------------------------
	// Far cover
	// -------------------------------------------------------------------------

	private void UpdateFarCover(DVector3 targetPosition)
	{
		long centerX = ToChunkCoordinate(targetPosition.X, _terrain.ChunkSize);
		long centerZ = ToChunkCoordinate(targetPosition.Z, _terrain.ChunkSize);

		ProcessFarCoverBuild(targetPosition, centerX, centerZ);

		if (_farCoverBuildTask is not null)
		{
			if (_farCoverBuildCenterX != centerX || _farCoverBuildCenterZ != centerZ)
				_farCoverBuildCancellation?.Cancel();

			return;
		}

		if (_hasFarCover && centerX == _farCoverCenterX && centerZ == _farCoverCenterZ)
			return;

		StartFarCoverBuild(centerX, centerZ);
	}

	private void StartFarCoverBuild(long centerX, long centerZ)
	{
		CancellationTokenSource cancellation = new();
		_farCoverBuildCenterX = centerX;
		_farCoverBuildCenterZ = centerZ;
		_farCoverBuildCancellation = cancellation;

		try
		{
			// Do not pass the token to Task.Run. The worker observes cancellation
			// cooperatively and returns null instead of producing a canceled Task.
			_farCoverBuildTask = Task.Run(
				() => BuildFarCoverData(centerX, centerZ, cancellation.Token));
		}
		catch
		{
			_farCoverBuildTask = null;
			_farCoverBuildCancellation = null;
			cancellation.Dispose();
			throw;
		}
	}

	private void ProcessFarCoverBuild(
		DVector3 targetPosition,
		long targetCenterX,
		long targetCenterZ)
	{
		Task<FarCoverBuildResult?>? task = _farCoverBuildTask;
		if (task is null || !task.IsCompleted)
			return;

		CancellationTokenSource cancellation = _farCoverBuildCancellation!;
		_farCoverBuildTask = null;
		_farCoverBuildCancellation = null;

		FarCoverBuildResult? result = null;
		bool canceled = cancellation.IsCancellationRequested || task.IsCanceled;

		try
		{
			if (!task.IsCanceled)
				result = task.GetAwaiter().GetResult();
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			canceled = true;
		}
		catch (Exception exception)
		{
			throw new InvalidOperationException(
				$"Asynchronous far-cover build ({_farCoverBuildCenterX}, {_farCoverBuildCenterZ}) failed.",
				exception);
		}
		finally
		{
			cancellation.Dispose();
		}

		if (canceled || result is null)
			return;

		// The player may have moved while the mesh was being generated.
		if (result.CenterX != targetCenterX || result.CenterZ != targetCenterZ)
			return;

		CommitFarCoverBuild(result, targetPosition);
	}

	private FarCoverBuildResult? BuildFarCoverData(
		long centerX,
		long centerZ,
		CancellationToken cancellationToken)
	{
		if (cancellationToken.IsCancellationRequested)
			return null;

		int segmentsPerSide = checked(_terrain.RenderDistance * 2 + 1);
		int cellsPerEdge = checked(segmentsPerSide * _farResolution);
		int vertexSide = checked(cellsPerEdge + 1);
		long vertexCountLong = checked((long)vertexSide * vertexSide);

		if (vertexCountLong > HardMaximumFarCoverVertexCount)
		{
			throw new InvalidOperationException(
				$"The far wheat cover requires {vertexCountLong:N0} vertices. " +
				$"The hard limit is {HardMaximumFarCoverVertexCount:N0}.");
		}

		int vertexCount = checked((int)vertexCountLong);
		double originX = (centerX - _terrain.RenderDistance) * _terrain.ChunkSize;
		double originZ = (centerZ - _terrain.RenderDistance) * _terrain.ChunkSize;
		double vertexStep = _terrain.ChunkSize / _farResolution;

		int indexCount = CountFarCoverIndices(
			cellsPerEdge,
			originX,
			originZ,
			vertexStep,
			centerX,
			centerZ,
			cancellationToken,
			out bool canceled);

		if (canceled || cancellationToken.IsCancellationRequested)
			return null;

		long triangleCount = indexCount / 3L;
		if (indexCount == 0)
			throw new InvalidOperationException("Far-cover settings produced an empty mesh.");

		if (vertexCount > _settings.MaximumTotalVertexCount || triangleCount > _settings.MaximumTotalTriangleCount)
			throw new InvalidOperationException("The configured total geometry budget is too small for the far wheat cover.");

		FarCoverGeometry? geometry = BuildFarCoverMesh(
			originX,
			originZ,
			cellsPerEdge,
			vertexCount,
			indexCount,
			centerX,
			centerZ,
			cancellationToken);

		if (geometry is null || cancellationToken.IsCancellationRequested)
			return null;

		return new FarCoverBuildResult(
			geometry,
			centerX,
			centerZ,
			originX,
			originZ,
			vertexCount,
			triangleCount,
			EstimateCpuBytes(vertexCount, true, indexCount),
			EstimateGpuBytes(vertexCount, true, indexCount));
	}

	private void CommitFarCoverBuild(FarCoverBuildResult result, DVector3 targetPosition)
	{
		EnsureFarCoverBudget(result.VertexCount, result.TriangleCount, targetPosition);

		Mesh mesh = new(
			$"WheatField_FarCover_{result.CenterX}_{result.CenterZ}",
			new MeshData(
				result.Geometry.Positions,
				result.Geometry.Indices,
				result.Geometry.Normals,
				result.Geometry.UVs));

		Entity entity = CreateFarCoverEntity(
			mesh,
			result.OriginX,
			result.OriginZ,
			result.CenterX,
			result.CenterZ);

		if (_farCoverEntity is not null)
		{
			_scene.Remove(_farCoverEntity);
			_loadedVertices -= _farCoverVertexCount;
			_loadedTriangles -= _farCoverTriangleCount;
			_loadedCpuBytes -= _farCoverCpuBytes;
			_loadedGpuBytes -= _farCoverGpuBytes;
		}

		_farCoverEntity = entity;
		_farCoverCenterX = result.CenterX;
		_farCoverCenterZ = result.CenterZ;
		_hasFarCover = true;
		_farCoverVertexCount = result.VertexCount;
		_farCoverTriangleCount = result.TriangleCount;
		_farCoverCpuBytes = result.CpuBytes;
		_farCoverGpuBytes = result.GpuBytes;

		_loadedVertices += _farCoverVertexCount;
		_loadedTriangles += _farCoverTriangleCount;
		_loadedCpuBytes += _farCoverCpuBytes;
		_loadedGpuBytes += _farCoverGpuBytes;
	}

	private void EnsureFarCoverBudget(int requiredVertices, long requiredTriangles, DVector3 targetPosition)
	{
		while (_loadedVertices - _farCoverVertexCount + requiredVertices > _settings.MaximumTotalVertexCount ||
			_loadedTriangles - _farCoverTriangleCount + requiredTriangles > _settings.MaximumTotalTriangleCount)
		{
			if (!TryFindFarthestDetailedChunk(null, targetPosition, out ChunkCoordinate coordinate, out _))
			{
				throw new InvalidOperationException(
					"The wheat field cannot fit the far cover inside MaximumTotalVertexCount / MaximumTotalTriangleCount.");
			}

			RemoveLoadedChunk(coordinate);
		}
	}

	private int CountFarCoverIndices(
		int cellsPerEdge,
		double originX,
		double originZ,
		double vertexStep,
		long centerX,
		long centerZ,
		CancellationToken cancellationToken,
		out bool canceled)
	{
		canceled = false;
		int visibleCellCount = 0;

		for (int z = 0; z < cellsPerEdge; z++)
		{
			if (cancellationToken.IsCancellationRequested)
			{
				canceled = true;
				return 0;
			}

			for (int x = 0; x < cellsPerEdge; x++)
			{
				if (IsFarCoverCellVisible(x, z, originX, originZ, vertexStep, centerX, centerZ))
					visibleCellCount++;
			}
		}

		return checked(visibleCellCount * 6);
	}

	private bool IsFarCoverCellVisible(
		int cellX,
		int cellZ,
		double originX,
		double originZ,
		double vertexStep,
		long centerX,
		long centerZ)
	{
		double worldX = originX + (cellX + 0.5) * vertexStep;
		double worldZ = originZ + (cellZ + 0.5) * vertexStep;
		double centerWorldX = (centerX + 0.5) * _terrain.ChunkSize;
		double centerWorldZ = (centerZ + 0.5) * _terrain.ChunkSize;
		double dx = worldX - centerWorldX;
		double dz = worldZ - centerWorldZ;
		double innerRadius = _settings.FarCoverStartDistance;
		return dx * dx + dz * dz >= innerRadius * innerRadius;
	}

	private FarCoverGeometry? BuildFarCoverMesh(
		double originX,
		double originZ,
		int cellsPerEdge,
		int vertexCount,
		int indexCount,
		long centerX,
		long centerZ,
		CancellationToken cancellationToken)
	{
		int vertexSide = cellsPerEdge + 1;
		double vertexStep = _terrain.ChunkSize / _farResolution;

		if (cancellationToken.IsCancellationRequested)
			return null;

		DVector3[] positions = new DVector3[vertexCount];
		DVector3[] normals = new DVector3[vertexCount];
		DVector2[] uvs = new DVector2[vertexCount];
		uint[] indices = new uint[indexCount];

		int paddedSide = checked(cellsPerEdge + 3);
		double[] paddedHeights = new double[checked(paddedSide * paddedSide)];

		// Sample terrain heights.
		for (int z = -1; z <= cellsPerEdge + 1; z++)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			double worldZ = originZ + z * vertexStep;
			int row = (z + 1) * paddedSide;

			for (int x = -1; x <= cellsPerEdge + 1; x++)
			{
				if ((x & 127) == 0 && cancellationToken.IsCancellationRequested)
					return null;

				double worldX = originX + x * vertexStep;
				paddedHeights[row + x + 1] = _terrain.GetHeight(worldX, worldZ);
			}
		}

		// Generate vertices and normals.
		for (int z = 0; z <= cellsPerEdge; z++)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			int paddedRow = (z + 1) * paddedSide;
			int vertexRow = z * vertexSide;

			for (int x = 0; x <= cellsPerEdge; x++)
			{
				int vertexIndex = vertexRow + x;
				int paddedIndex = paddedRow + x + 1;
				double localX = x * vertexStep;
				double localZ = z * vertexStep;
				double worldX = originX + localX;
				double worldZ = originZ + localZ;

				positions[vertexIndex] = new DVector3(
					localX,
					paddedHeights[paddedIndex] + _settings.FarPlaneYOffset,
					localZ);

				double heightLeft = paddedHeights[paddedIndex - 1];
				double heightRight = paddedHeights[paddedIndex + 1];
				double heightBack = paddedHeights[paddedIndex - paddedSide];
				double heightForward = paddedHeights[paddedIndex + paddedSide];

				DVector3 normal = new(
					heightLeft - heightRight,
					2.0 * vertexStep,
					heightBack - heightForward);

				normals[vertexIndex] = normal.Normalized();
				uvs[vertexIndex] = new DVector2(worldX / 32.0, worldZ / 32.0);
			}
		}

		// Generate indices.
		int index = 0;
		for (int z = 0; z < cellsPerEdge; z++)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			int row = z * vertexSide;
			int nextRow = (z + 1) * vertexSide;

			for (int x = 0; x < cellsPerEdge; x++)
			{
				if (!IsFarCoverCellVisible(x, z, originX, originZ, vertexStep, centerX, centerZ))
					continue;

				uint a = (uint)(row + x);
				uint b = (uint)(row + x + 1);
				uint c = (uint)(nextRow + x);
				uint d = (uint)(nextRow + x + 1);

				indices[index++] = a;
				indices[index++] = b;
				indices[index++] = d;
				indices[index++] = a;
				indices[index++] = d;
				indices[index++] = c;
			}
		}

		if (cancellationToken.IsCancellationRequested)
			return null;

		if (index != indices.Length)
			throw new InvalidOperationException("Far-cover index count changed during mesh generation.");

		return new FarCoverGeometry(positions, indices, normals, uvs);
	}

	private Entity CreateFarCoverEntity(Mesh mesh, double originX, double originZ, long centerX, long centerZ)
	{
		Entity entity = _scene.Add($"{_entityPrefix}_FarCover_{centerX}_{centerZ}");
		try
		{
			Transform transform = entity.Add<Transform>();
			transform.Position = new DVector3(originX, 0.0, originZ);
			transform.Rotation = new DVector3(0.0, 0.0, 0.0);
			transform.Scale = new DVector3(1.0, 1.0, 1.0);

			MeshRenderer renderer = entity.Add<MeshRenderer>();
			renderer.Mesh = mesh;
			renderer.Material = _farMaterial!;
			renderer.Visible = true;
			return entity;
		}
		catch
		{
			_scene.Remove(entity);
			throw;
		}
	}

	// -------------------------------------------------------------------------
	// Streaming and async build scheduling
	// -------------------------------------------------------------------------

	private void UpdateDetailedStreaming(DVector3 targetPosition)
	{
		_desiredChunks.Clear();

		long centerChunkX = ToChunkCoordinate(targetPosition.X - _settings.CenterX, _settings.ChunkSize);
		long centerChunkZ = ToChunkCoordinate(targetPosition.Z - _settings.CenterZ, _settings.ChunkSize);
		int range = checked((int)Math.Ceiling(_settings.LoadDistance / _settings.ChunkSize) + 1);

		for (int offsetZ = -range; offsetZ <= range; offsetZ++)
		{
			long chunkZ = checked(centerChunkZ + offsetZ);
			for (int offsetX = -range; offsetX <= range; offsetX++)
			{
				long chunkX = checked(centerChunkX + offsetX);
				ChunkCoordinate coordinate = new(chunkX, chunkZ);
				double distance = GetChunkDistance(coordinate, targetPosition);
				if (distance <= _settings.LoadDistance)
					_desiredChunks.Add(coordinate);
			}
		}

		_chunksToRemove.Clear();
		foreach (ChunkCoordinate coordinate in _loadedChunks.Keys)
		{
			if (_desiredChunks.Contains(coordinate))
				continue;

			double distance = GetChunkDistance(coordinate, targetPosition);
			if (distance > _settings.UnloadDistance)
				_chunksToRemove.Add(coordinate);
			else
				_desiredChunks.Add(coordinate);
		}

		for (int i = 0; i < _chunksToRemove.Count; i++)
			RemoveLoadedChunk(_chunksToRemove[i]);

		// Cancel jobs that are no longer relevant. They remain in the dictionary until
		// their worker exits, preventing duplicate jobs for the same chunk.
		foreach ((ChunkCoordinate coordinate, PendingBuild pending) in _buildingChunks)
		{
			// Once a build becomes outdated, let it finish.
			// Its result will be committed and the chunk will be queued again.
			if (pending.RequiresRefresh)
				continue;

			double pendingDx = _lodCenterX - pending.LodCenterX;
			double pendingDz = _lodCenterZ - pending.LodCenterZ;

			double pendingMovement = Math.Sqrt(
				pendingDx * pendingDx +
				pendingDz * pendingDz);

			bool changed =
				pendingMovement > 0.0 &&
				ChunkMayCrossLodBoundary(
					coordinate,
					pending.LodCenterX,
					pending.LodCenterZ,
					_lodCenterX,
					_lodCenterZ,
					pendingMovement) &&
				ChunkHasLodChanges(
					coordinate,
					pending.LodCenterX,
					pending.LodCenterZ,
					_lodCenterX,
					_lodCenterZ);

			if (changed)
			{
				pending.RequiresRefresh = true;
				_chunksToRebuild.Add(coordinate);
			}
			else
			{
				// The generated geometry still has the correct LOD assignments.
				// Advance the reference center without restarting the build.
				pending.Revision = _lodRevision;
				pending.LodCenterX = _lodCenterX;
				pending.LodCenterZ = _lodCenterZ;
			}
		}

		ProcessCompletedBuilds(targetPosition);

		_pendingChunks.Clear();
		foreach (ChunkCoordinate coordinate in _desiredChunks)
		{
			bool missing = !_loadedChunks.ContainsKey(coordinate);
			bool needsRebuild = _chunksToRebuild.Contains(coordinate);
			if ((!missing && !needsRebuild) || _blockedChunks.Contains(coordinate) || _buildingChunks.ContainsKey(coordinate))
				continue;

			_pendingChunks.Enqueue(coordinate, GetChunkBuildPriority(coordinate, targetPosition));
		}

		int started = 0;
		while (started < _settings.MaximumChunkBuildsPerFrame &&
			_buildingChunks.Count < _settings.MaximumConcurrentChunkBuilds &&
			_pendingChunks.TryDequeue(out ChunkCoordinate coordinate, out _))
		{
			if (!_desiredChunks.Contains(coordinate) || _buildingChunks.ContainsKey(coordinate))
				continue;

			StartChunkBuild(coordinate);
			started++;
		}
	}

	private void StartChunkBuild(ChunkCoordinate coordinate)
	{
		CancellationTokenSource cancellation = new();
		int revision = _lodRevision;
		double lodCenterX = _lodCenterX;
		double lodCenterZ = _lodCenterZ;

		try
		{
			// Do not pass the token to Task.Run. The worker handles cancellation
			// cooperatively and returns null; this avoids Task.Run's canceled-task path.
			Task<ChunkBuildResult?> task = Task.Run(
				() => BuildDetailedChunkData(coordinate, lodCenterX, lodCenterZ, cancellation.Token));

			_buildingChunks.Add(
				coordinate,
				new PendingBuild(
					task,
					cancellation,
					revision,
					lodCenterX,
					lodCenterZ));
		}
		catch
		{
			cancellation.Dispose();
			throw;
		}
	}

	private void ProcessCompletedBuilds(DVector3 targetPosition)
	{
		_completedBuilds.Clear();
		foreach ((ChunkCoordinate coordinate, PendingBuild pending) in _buildingChunks)
		{
			if (pending.Task.IsCompleted)
				_completedBuilds.Add(coordinate);
		}

		_completedBuilds.Sort((left, right) =>
			GetChunkBuildPriority(left, targetPosition).CompareTo(
				GetChunkBuildPriority(right, targetPosition)));

		int committed = 0;
		for (int i = 0; i < _completedBuilds.Count; i++)
		{
			ChunkCoordinate coordinate = _completedBuilds[i];
			if (!_buildingChunks.Remove(coordinate, out PendingBuild? pending))
				continue;

			ChunkBuildResult? result = null;
			bool canceled = pending.Cancellation.IsCancellationRequested || pending.Task.IsCanceled;

			try
			{
				if (!canceled)
					result = pending.Task.GetAwaiter().GetResult();
			}
			catch (OperationCanceledException) when (pending.Cancellation.IsCancellationRequested)
			{
				canceled = true;
			}
			catch (Exception exception)
			{
				throw new InvalidOperationException(
					$"Asynchronous wheat chunk build ({coordinate.X}, {coordinate.Z}) failed.",
					exception);
			}
			finally
			{
				pending.Cancellation.Dispose();
			}

			if (canceled || result is null)
				continue;

			if (!_desiredChunks.Contains(coordinate))
				continue;

			bool requiresRefresh =
				pending.RequiresRefresh ||
				pending.Revision != _lodRevision;

			CommitChunkBuild(result, targetPosition, requiresRefresh);
			committed++;
			if (committed >= _settings.MaximumChunkCommitsPerFrame)
				break;
		}
	}

	private void CommitChunkBuild(
		ChunkBuildResult result,
		DVector3 targetPosition,
		bool requiresRefresh)
	{
		ChunkCoordinate coordinate = result.Coordinate;
		if (result.PlantCount == 0)
		{
			if (requiresRefresh)
			{
				// Keep the previous geometry until the current build is ready.
				_chunksToRebuild.Add(coordinate);
				_blockedChunks.Remove(coordinate);
			}
			else
			{
				RemoveLoadedChunk(coordinate);
				_chunksToRebuild.Remove(coordinate);
				_blockedChunks.Remove(coordinate);
			}

			return;
		}

		if (!EnsureDetailedGeometryBudget(coordinate, result.VertexCount, result.TriangleCount, targetPosition))
		{
			_blockedChunks.Add(coordinate);
			return;
		}

		List<LoadedLodPart> parts = new(result.LodBuilds.Length);
		try
		{
			for (int lodIndex = 0; lodIndex < result.LodBuilds.Length; lodIndex++)
			{
				ChunkBuild? build = result.LodBuilds[lodIndex];
				if (build is null)
					continue;

				LodDefinition lod = _lods[lodIndex];
				Mesh mesh = new(
					$"WheatField_{lod.Name}_{coordinate.X}_{coordinate.Z}",
					new MeshData(build.Positions, build.Indices, build.Normals, build.UVs));
				Entity entity = CreateDetailedChunkEntity(coordinate, lod, mesh);
				parts.Add(new LoadedLodPart(entity, lodIndex));
			}
		}
		catch
		{
			for (int i = 0; i < parts.Count; i++)
				_scene.Remove(parts[i].Entity);
			throw;
		}

		if (_loadedChunks.Remove(coordinate, out LoadedChunk? previous))
		{
			RemoveLoadedChunkCounters(previous);
			RemoveLoadedChunkEntities(previous);
		}

		LoadedChunk loaded = new(
			parts,
			result.PlantCounts,
			result.PlantCount,
			result.VertexCount,
			result.TriangleCount,
			result.CpuBytes,
			result.GpuBytes);
		_loadedChunks.Add(coordinate, loaded);
		AddLoadedChunkCounters(loaded);
		if (requiresRefresh)
			_chunksToRebuild.Add(coordinate);
		else
			_chunksToRebuild.Remove(coordinate);

		_blockedChunks.Remove(coordinate);
	}

	// -------------------------------------------------------------------------
	// Worker-thread geometry generation (no Scene or Entity access in this section)
	// -------------------------------------------------------------------------

	private ChunkBuildResult? BuildDetailedChunkData(
		ChunkCoordinate coordinate,
		double lodCenterX,
		double lodCenterZ,
		CancellationToken cancellationToken)
	{
		int[] plantCounts = new int[_lods.Length];
		int totalPlants = 0;

		for (int z = 0; z < _cellsPerChunk; z++)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			long globalZ = checked(coordinate.Z * _cellsPerChunk + z);
			for (int x = 0; x < _cellsPerChunk; x++)
			{
				if ((x & 31) == 0 && cancellationToken.IsCancellationRequested)
					return null;

				long globalX = checked(coordinate.X * _cellsPerChunk + x);
				if (!TryGetPlantPlacement(coordinate, x, z, globalX, globalZ, lodCenterX, lodCenterZ, out PlantPlacement placement))
					continue;

				plantCounts[placement.LodIndex]++;
				totalPlants++;
			}
		}

		if (cancellationToken.IsCancellationRequested)
			return null;

		if (totalPlants > _settings.MaximumPlantsPerChunk)
		{
			throw new InvalidOperationException(
				$"Wheat chunk ({coordinate.X}, {coordinate.Z}) requires {totalPlants:N0} plants. " +
				$"MaximumPlantsPerChunk is {_settings.MaximumPlantsPerChunk:N0}.");
		}

		if (totalPlants == 0)
			return new ChunkBuildResult(coordinate, plantCounts, Array.Empty<ChunkBuild?>(), 0, 0, 0, 0, 0);

		ChunkBuild?[] lodBuilds = new ChunkBuild?[_lods.Length];
		long totalVertices = 0;
		long totalIndices = 0;
		long cpuBytes = 0;
		long gpuBytes = 0;

		for (int lodIndex = 0; lodIndex < _lods.Length; lodIndex++)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			int count = plantCounts[lodIndex];
			if (count == 0)
				continue;

			LodDefinition lod = _lods[lodIndex];
			long vertexCount = checked((long)count * lod.VerticesPerPlant);
			long indexCount = checked((long)count * lod.IndexCountPerPlant);

			if (vertexCount > lod.MaximumVerticesPerChunk || vertexCount > int.MaxValue || indexCount > int.MaxValue)
			{
				throw new InvalidOperationException(
					$"Wheat chunk ({coordinate.X}, {coordinate.Z}) at LOD '{lod.Name}' exceeds its geometry budget. " +
					$"Plants: {count:N0}, Vertices: {vertexCount:N0}/{lod.MaximumVerticesPerChunk:N0}, " +
					$"Indices: {indexCount:N0}/{int.MaxValue:N0}, " +
					$"Vertices per plant: {lod.VerticesPerPlant:N0}, Indices per plant: {lod.IndexCountPerPlant:N0}.");
			}

			totalVertices = checked(totalVertices + vertexCount);
			totalIndices = checked(totalIndices + indexCount);
			cpuBytes = checked(cpuBytes + EstimateCpuBytes((int)vertexCount, lod.HasUvs, (int)indexCount));
			gpuBytes = checked(gpuBytes + EstimateGpuBytes((int)vertexCount, lod.HasUvs, (int)indexCount));
			lodBuilds[lodIndex] = new ChunkBuild(
				new DVector3[(int)vertexCount],
				new DVector3[(int)vertexCount],
				lod.HasUvs ? new DVector2[(int)vertexCount] : null,
				new uint[(int)indexCount]);
		}

		if (totalVertices > HardMaximumVerticesPerChunk)
		{
			throw new InvalidOperationException(
				$"Wheat chunk ({coordinate.X}, {coordinate.Z}) requires {totalVertices:N0} total vertices across its radial LOD meshes. " +
				$"The hard per-chunk limit is {HardMaximumVerticesPerChunk:N0}. Increase chunk size or use simpler LOD meshes.");
		}

		double originX = _settings.CenterX + coordinate.X * _settings.ChunkSize;
		double originZ = _settings.CenterZ + coordinate.Z * _settings.ChunkSize;

		for (int z = 0; z < _cellsPerChunk; z++)
		{
			if (cancellationToken.IsCancellationRequested)
				return null;

			long globalZ = checked(coordinate.Z * _cellsPerChunk + z);
			for (int x = 0; x < _cellsPerChunk; x++)
			{
				if ((x & 31) == 0 && cancellationToken.IsCancellationRequested)
					return null;

				long globalX = checked(coordinate.X * _cellsPerChunk + x);
				if (!TryGetPlantPlacement(coordinate, x, z, globalX, globalZ, lodCenterX, lodCenterZ, out PlantPlacement placement))
					continue;

				LodDefinition lod = _lods[placement.LodIndex];
				ChunkBuild build = lodBuilds[placement.LodIndex]!;
				double groundY = _terrain.GetHeight(placement.WorldX, placement.WorldZ);
				double scale = Lerp(
					_settings.MinimumScale,
					_settings.MaximumScale,
					Hash01(globalX, globalZ, ScaleSalt));
				double yaw = Lerp(
					_settings.MinimumYaw,
					_settings.MaximumYaw,
					Hash01(globalX, globalZ, RotationSalt));
				double radians = yaw * DegreesToRadians;

				bool appended = AppendPlant(
					build,
					lod,
					placement.WorldX - _settings.CenterX,
					groundY,
					placement.WorldZ - _settings.CenterZ,
					scale,
					Math.Sin(radians),
					Math.Cos(radians),
					cancellationToken);

				if (!appended)
					return null;
			}
		}

		if (cancellationToken.IsCancellationRequested)
			return null;

		for (int i = 0; i < lodBuilds.Length; i++)
		{
			ChunkBuild? build = lodBuilds[i];
			if (build is null)
				continue;
			if (build.VertexWriteOffset != build.Positions.Length || build.IndexWriteOffset != build.Indices.Length)
				throw new InvalidOperationException($"Wheat chunk ({coordinate.X}, {coordinate.Z}) was not completely generated.");
		}

		return new ChunkBuildResult(
			coordinate,
			plantCounts,
			lodBuilds,
			totalPlants,
			checked((int)totalVertices),
			totalIndices / 3L,
			cpuBytes,
			gpuBytes);
	}

	private bool TryGetPlantPlacement(
		ChunkCoordinate coordinate,
		int cellX,
		int cellZ,
		long globalX,
		long globalZ,
		double lodCenterX,
		double lodCenterZ,
		out PlantPlacement placement)
	{
		placement = default;

		if (Hash01(globalX, globalZ, EmptyCellSalt) < _settings.EmptyCellProbability)
			return false;

		double jitterX = (Hash01(globalX, globalZ, PositionXSalt) - 0.5) * _settings.Jitter;
		double jitterZ = (Hash01(globalX, globalZ, PositionZSalt) - 0.5) * _settings.Jitter;
		double worldX = _settings.CenterX + coordinate.X * _settings.ChunkSize + (cellX + 0.5 + jitterX) * _cellSize;
		double worldZ = _settings.CenterZ + coordinate.Z * _settings.ChunkSize + (cellZ + 0.5 + jitterZ) * _cellSize;

		double dx = worldX - lodCenterX;
		double dz = worldZ - lodCenterZ;
		int lodIndex = FindPlantLod(dx * dx + dz * dz);
		if (Hash01(globalX, globalZ, LodDensitySalt) >= _lods[lodIndex].Density)
			return false;

		placement = new PlantPlacement(worldX, worldZ, lodIndex);
		return true;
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

	private static bool AppendPlant(
		ChunkBuild chunk,
		LodDefinition lod,
		double localX,
		double groundY,
		double localZ,
		double scale,
		double sinYaw,
		double cosYaw,
		CancellationToken cancellationToken)
	{
		for (int meshIndex = 0; meshIndex < lod.Meshes.Length; meshIndex++)
		{
			if (cancellationToken.IsCancellationRequested)
				return false;

			MeshData source = lod.Meshes[meshIndex].Data;
			int vertexStart = chunk.VertexWriteOffset;
			int indexStart = chunk.IndexWriteOffset;

			for (int i = 0; i < source.VertexCount; i++)
			{
				if ((i & 255) == 0 && cancellationToken.IsCancellationRequested)
					return false;

				DVector3 sourcePosition = source.Positions[i];
				DVector3 sourceNormal = source.Normals[i];
				double scaledX = sourcePosition.X * scale;
				double scaledZ = sourcePosition.Z * scale;

				chunk.Positions[vertexStart + i] = new DVector3(
					localX + scaledX * cosYaw + scaledZ * sinYaw,
					groundY + (sourcePosition.Y - lod.MinimumModelY) * scale,
					localZ - scaledX * sinYaw + scaledZ * cosYaw);

				double inverseNormalLength = 1.0 / Math.Sqrt(
					sourceNormal.X * sourceNormal.X +
					sourceNormal.Y * sourceNormal.Y +
					sourceNormal.Z * sourceNormal.Z);

				// Preserve the height encoding consumed by the existing Wheat vertex shader.
				double heightWeight = Math.Clamp(sourcePosition.Y + 0.5, 0.0, 1.0);
				double encodedNormalScale = 1.0 + heightWeight;
				chunk.Normals[vertexStart + i] = new DVector3(
					(sourceNormal.X * cosYaw + sourceNormal.Z * sinYaw) * inverseNormalLength * encodedNormalScale,
					sourceNormal.Y * inverseNormalLength * encodedNormalScale,
					(-sourceNormal.X * sinYaw + sourceNormal.Z * cosYaw) * inverseNormalLength * encodedNormalScale);
			}

			if (chunk.UVs is not null && source.HasUVs)
				Array.Copy(source.UVs, 0, chunk.UVs, vertexStart, source.VertexCount);

			for (int i = 0; i < source.IndexCount; i++)
			{
				if ((i & 255) == 0 && cancellationToken.IsCancellationRequested)
					return false;

				chunk.Indices[indexStart + i] = checked((uint)vertexStart + source.Indices[i]);
			}

			chunk.VertexWriteOffset += source.VertexCount;
			chunk.IndexWriteOffset += source.IndexCount;
		}

		return true;
	}

	private Entity CreateDetailedChunkEntity(
		ChunkCoordinate coordinate,
		LodDefinition lod,
		Mesh mesh)
	{
		// A chunk can be rebuilt while its previous entity is still alive.
		// Use a unique generation suffix because CommitChunkBuild creates the
		// replacement before removing the old entity (transactional replacement).
		Entity entity = _scene.Add(
			$"{_entityPrefix}_{lod.Name}_{coordinate.X}_{coordinate.Z}_{Guid.NewGuid():N}");
		try
		{
			Transform transform = entity.Add<Transform>();
			// Geometry is field-relative, so all LOD parts share one stable field origin.
			transform.Position = new DVector3(_settings.CenterX, 0.0, _settings.CenterZ);
			transform.Rotation = new DVector3(0.0, 0.0, 0.0);
			transform.Scale = new DVector3(1.0, 1.0, 1.0);

			MeshRenderer renderer = entity.Add<MeshRenderer>();
			renderer.Mesh = mesh;
			renderer.Material = lod.Material;
			renderer.Visible = true;
			return entity;
		}
		catch
		{
			_scene.Remove(entity);
			throw;
		}
	}

	// -------------------------------------------------------------------------
	// Geometry budgets and loaded chunk accounting
	// -------------------------------------------------------------------------

	private bool EnsureDetailedGeometryBudget(
		ChunkCoordinate replacingCoordinate,
		int requiredVertices,
		long requiredTriangles,
		DVector3 targetPosition)
	{
		if (requiredVertices > _settings.MaximumTotalVertexCount ||
			requiredTriangles > _settings.MaximumTotalTriangleCount)
		{
			throw new InvalidOperationException(
				$"Wheat chunk ({replacingCoordinate.X}, {replacingCoordinate.Z}) alone exceeds the total field geometry budget.");
		}

		bool replacing = _loadedChunks.ContainsKey(replacingCoordinate);
		double candidateDistance = GetChunkDistance(replacingCoordinate, targetPosition);

		while (true)
		{
			_loadedChunks.TryGetValue(replacingCoordinate, out LoadedChunk? oldChunk);
			long oldVertices = oldChunk?.VertexCount ?? 0L;
			long oldTriangles = oldChunk?.TriangleCount ?? 0L;
			long projectedVertices = _loadedVertices - oldVertices + requiredVertices;
			long projectedTriangles = _loadedTriangles - oldTriangles + requiredTriangles;
			int projectedChunkCount = _loadedChunks.Count + (replacing ? 0 : 1);

			if (projectedChunkCount <= _settings.MaximumLoadedChunkCount &&
				projectedVertices <= _settings.MaximumTotalVertexCount &&
				projectedTriangles <= _settings.MaximumTotalTriangleCount)
			{
				return true;
			}

			if (!TryFindFarthestDetailedChunk(replacingCoordinate, targetPosition, out ChunkCoordinate farthestCoordinate, out double farthestDistance) ||
				farthestDistance <= candidateDistance)
			{
				return false;
			}

			RemoveLoadedChunk(farthestCoordinate);
		}
	}

	private bool TryFindFarthestDetailedChunk(
		ChunkCoordinate? excluded,
		DVector3 targetPosition,
		out ChunkCoordinate farthestCoordinate,
		out double farthestDistance)
	{
		farthestCoordinate = default;
		farthestDistance = double.NegativeInfinity;
		bool found = false;

		foreach (ChunkCoordinate coordinate in _loadedChunks.Keys)
		{
			if (excluded.HasValue && coordinate == excluded.Value)
				continue;

			double distance = GetChunkDistance(coordinate, targetPosition);
			if (distance <= farthestDistance)
				continue;

			farthestDistance = distance;
			farthestCoordinate = coordinate;
			found = true;
		}

		return found;
	}

	private double GetChunkDistance(ChunkCoordinate coordinate, DVector3 targetPosition)
	{
		GetChunkBounds(coordinate, out double minX, out double maxX, out double minZ, out double maxZ);
		return DistanceToBounds(targetPosition.X, targetPosition.Z, minX, maxX, minZ, maxZ);
	}

	private double GetChunkBuildPriority(ChunkCoordinate coordinate, DVector3 targetPosition)
	{
		double distance = GetChunkDistance(coordinate, targetPosition);
		if (!_chunksToRebuild.Contains(coordinate))
			return distance;

		GetChunkBounds(coordinate, out double minX, out double maxX, out double minZ, out double maxZ);
		double chunkCenterX = (minX + maxX) * 0.5;
		double chunkCenterZ = (minZ + maxZ) * 0.5;
		double fromLodCenterX = chunkCenterX - _lodCenterX;
		double fromLodCenterZ = chunkCenterZ - _lodCenterZ;
		double radialLength = Math.Sqrt(fromLodCenterX * fromLodCenterX + fromLodCenterZ * fromLodCenterZ);
		double forward = radialLength > 1e-6
			? (fromLodCenterX * _lodDirectionX + fromLodCenterZ * _lodDirectionZ) / radialLength
			: 0.0;

		// All radial-LOD refreshes are scheduled before new distant chunks.
		// The leading side of each circle receives priority so upgrades are ready
		// before the player reaches the affected plants.
		return distance - _settings.LoadDistance - _settings.ChunkSize - forward * _settings.ChunkSize;
	}

	private void GetChunkBounds(
		ChunkCoordinate coordinate,
		out double minX,
		out double maxX,
		out double minZ,
		out double maxZ)
	{
		minX = _settings.CenterX + coordinate.X * _settings.ChunkSize;
		maxX = minX + _settings.ChunkSize;
		minZ = _settings.CenterZ + coordinate.Z * _settings.ChunkSize;
		maxZ = minZ + _settings.ChunkSize;
	}

	private void RemoveLoadedChunk(ChunkCoordinate coordinate)
	{
		if (!_loadedChunks.Remove(coordinate, out LoadedChunk? loaded))
			return;

		RemoveLoadedChunkEntities(loaded);
		RemoveLoadedChunkCounters(loaded);
		_chunksToRebuild.Remove(coordinate);
		_blockedChunks.Remove(coordinate);
	}

	private void RemoveLoadedChunkEntities(LoadedChunk loaded)
	{
		for (int i = 0; i < loaded.Parts.Count; i++)
			_scene.Remove(loaded.Parts[i].Entity);
	}

	private void AddLoadedChunkCounters(LoadedChunk loaded)
	{
		_loadedPlants += loaded.PlantCount;
		for (int i = 0; i < loaded.PlantCounts.Length; i++)
			_lodPlantCounts[i] = checked(_lodPlantCounts[i] + loaded.PlantCounts[i]);
		_loadedVertices += loaded.VertexCount;
		_loadedTriangles += loaded.TriangleCount;
		_loadedCpuBytes += loaded.CpuBytes;
		_loadedGpuBytes += loaded.GpuBytes;
	}

	private void RemoveLoadedChunkCounters(LoadedChunk loaded)
	{
		_loadedPlants -= loaded.PlantCount;
		for (int i = 0; i < loaded.PlantCounts.Length; i++)
			_lodPlantCounts[i] -= loaded.PlantCounts[i];
		_loadedVertices -= loaded.VertexCount;
		_loadedTriangles -= loaded.TriangleCount;
		_loadedCpuBytes -= loaded.CpuBytes;
		_loadedGpuBytes -= loaded.GpuBytes;
	}

	// -------------------------------------------------------------------------
	// Deterministic placement and basic helpers
	// -------------------------------------------------------------------------

	private double Hash01(long x, long z, ulong salt)
	{
		unchecked
		{
			ulong value = (ulong)x * 0x9E3779B185EBCA87UL;
			value ^= (ulong)z * 0xC2B2AE3D27D4EB4FUL;
			value ^= _settings.Seed;
			value ^= salt;
			value ^= value >> 30;
			value *= 0xBF58476D1CE4E5B9UL;
			value ^= value >> 27;
			value *= 0x94D049BB133111EBUL;
			value ^= value >> 31;
			return (value >> 11) * (1.0 / 9007199254740992.0);
		}
	}

	private static long ToChunkCoordinate(double worldCoordinate, double chunkSize)
	{
		return checked((long)Math.Floor(worldCoordinate / chunkSize));
	}

	private static double DistanceToBounds(
		double x,
		double z,
		double minX,
		double maxX,
		double minZ,
		double maxZ)
	{
		double dx = x < minX ? minX - x : x > maxX ? x - maxX : 0.0;
		double dz = z < minZ ? minZ - z : z > maxZ ? z - maxZ : 0.0;
		return Math.Sqrt(dx * dx + dz * dz);
	}

	private static double Lerp(double minimum, double maximum, double amount)
	{
		return minimum + (maximum - minimum) * amount;
	}

	private static long EstimateCpuBytes(int vertexCount, bool hasUvs, int indexCount)
	{
		return checked(
			(long)vertexCount * sizeof(double) * 6L +
			(hasUvs ? (long)vertexCount * sizeof(double) * 2L : 0L) +
			(long)indexCount * sizeof(uint));
	}

	private static long EstimateGpuBytes(int vertexCount, bool hasUvs, int indexCount)
	{
		return checked(
			(long)vertexCount * sizeof(float) * 6L +
			(hasUvs ? (long)vertexCount * sizeof(float) * 2L : 0L) +
			(long)indexCount * sizeof(uint));
	}

	// -------------------------------------------------------------------------
	// LOD source validation and settings validation
	// -------------------------------------------------------------------------

	private static LodDefinition[] CreateLodDefinitions(
		IReadOnlyList<Mesh> baseMeshes,
		Material baseMaterial,
		WheatFieldSettings settings)
	{
		Mesh[] highMeshes = CopyMeshes(baseMeshes);
		ValidateAndMeasureMeshes(highMeshes, out int highVertices, out int highIndices, out bool highHasUvs, out double highMinimumY);

		LodDefinition[] result = new LodDefinition[settings.Lods.Count + 1];
		result[0] = new LodDefinition(
			"High", 0.0, 1.0, highMeshes, baseMaterial,
			settings.MaximumVerticesPerChunk, highVertices, highIndices, highHasUvs, highMinimumY);

		for (int i = 0; i < settings.Lods.Count; i++)
		{
			WheatFieldLodSettings lodSettings = settings.Lods[i];
			Mesh[] lodMeshes = lodSettings.Meshes is { Count: > 0 }
				? CopyMeshes(lodSettings.Meshes)
				: highMeshes;
			ValidateAndMeasureMeshes(lodMeshes, out int vertices, out int indices, out bool hasUvs, out double minimumY);

			result[i + 1] = new LodDefinition(
				lodSettings.Name,
				lodSettings.StartDistance,
				lodSettings.Density,
				lodMeshes,
				lodSettings.Material ?? baseMaterial,
				lodSettings.MaximumVerticesPerChunk ?? settings.MaximumVerticesPerChunk,
				vertices,
				indices,
				hasUvs,
				minimumY);
		}

		return result;
	}

	private static Mesh[] CopyMeshes(IReadOnlyList<Mesh> meshes)
	{
		Mesh[] result = new Mesh[meshes.Count];
		for (int i = 0; i < meshes.Count; i++)
			result[i] = meshes[i] ?? throw new ArgumentException($"Mesh at index {i} is null.", nameof(meshes));
		if (result.Length == 0)
			throw new ArgumentException("At least one mesh is required.", nameof(meshes));
		return result;
	}

	private static void ValidateAndMeasureMeshes(
		IReadOnlyList<Mesh> meshes,
		out int totalVertexCount,
		out int totalIndexCount,
		out bool hasUvs,
		out double minimumY)
	{
		long vertices = 0;
		long indices = 0;
		hasUvs = false;
		minimumY = double.PositiveInfinity;

		for (int meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
		{
			Mesh mesh = meshes[meshIndex] ?? throw new ArgumentException($"Mesh at index {meshIndex} is null.", nameof(meshes));
			MeshData data = mesh.Data;
			if (!data.HasNormals || data.VertexCount <= 0 || data.Positions.Length != data.VertexCount || data.Normals.Length != data.VertexCount)
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' has invalid positions or normals.", nameof(meshes));
			if (data.IndexCount <= 0 || data.IndexCount % 3 != 0)
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' has an invalid index count.", nameof(meshes));
			if (data.HasUVs && data.UVs.Length != data.VertexCount)
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' has an invalid UV array.", nameof(meshes));

			for (int i = 0; i < data.VertexCount; i++)
			{
				DVector3 position = data.Positions[i];
				DVector3 normal = data.Normals[i];
				if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z) ||
					!double.IsFinite(normal.X) || !double.IsFinite(normal.Y) || !double.IsFinite(normal.Z))
					throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains non-finite vertex data.", nameof(meshes));

				double normalLengthSquared = normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z;
				if (normalLengthSquared <= 1e-20)
					throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains a zero-length normal.", nameof(meshes));

				if (data.HasUVs)
				{
					DVector2 uv = data.UVs[i];
					if (!double.IsFinite(uv.X) || !double.IsFinite(uv.Y))
						throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains a non-finite UV.", nameof(meshes));
				}
				minimumY = Math.Min(minimumY, position.Y);
			}

			for (int i = 0; i < data.IndexCount; i++)
			{
				if (data.Indices[i] >= data.VertexCount)
					throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains an invalid index.", nameof(meshes));
			}

			vertices = checked(vertices + data.VertexCount);
			indices = checked(indices + data.IndexCount);
			hasUvs |= data.HasUVs;
		}

		if (vertices <= 0 || vertices > int.MaxValue || indices <= 0 || indices > int.MaxValue || !double.IsFinite(minimumY))
			throw new ArgumentOutOfRangeException(nameof(meshes), "The combined wheat source mesh exceeds the supported range.");

		totalVertexCount = (int)vertices;
		totalIndexCount = (int)indices;
	}

	private static void ValidateSettings(WheatFieldSettings settings)
	{
		ValidateFinite(settings.CenterX, nameof(settings.CenterX));
		ValidateFinite(settings.CenterZ, nameof(settings.CenterZ));
		ValidatePositiveFinite(settings.ChunkSize, nameof(settings.ChunkSize));
		ValidatePositiveFinite(settings.Spacing, nameof(settings.Spacing));
		if (settings.ChunkSize < settings.Spacing)
			throw new ArgumentOutOfRangeException(nameof(settings.ChunkSize));
		ValidatePositiveFinite(settings.LoadDistance, nameof(settings.LoadDistance));
		ValidatePositiveFinite(settings.UnloadDistance, nameof(settings.UnloadDistance));
		if (settings.UnloadDistance < settings.LoadDistance)
			throw new ArgumentOutOfRangeException(nameof(settings.UnloadDistance), "UnloadDistance must be greater than or equal to LoadDistance.");

		if (!double.IsFinite(settings.Jitter) || settings.Jitter < 0.0 || settings.Jitter > 0.95)
			throw new ArgumentOutOfRangeException(nameof(settings.Jitter));
		if (!double.IsFinite(settings.EmptyCellProbability) || settings.EmptyCellProbability < 0.0 || settings.EmptyCellProbability >= 1.0)
			throw new ArgumentOutOfRangeException(nameof(settings.EmptyCellProbability));

		ValidatePositiveFinite(settings.MinimumScale, nameof(settings.MinimumScale));
		ValidatePositiveFinite(settings.MaximumScale, nameof(settings.MaximumScale));
		if (settings.MaximumScale < settings.MinimumScale)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumScale));
		ValidateFinite(settings.MinimumYaw, nameof(settings.MinimumYaw));
		ValidateFinite(settings.MaximumYaw, nameof(settings.MaximumYaw));
		if (settings.MaximumYaw < settings.MinimumYaw)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumYaw));

		if (settings.MaximumChunkBuildsPerFrame < 1 || settings.MaximumChunkBuildsPerFrame > 8)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumChunkBuildsPerFrame));
		if (settings.MaximumConcurrentChunkBuilds < 1 || settings.MaximumConcurrentChunkBuilds > 8)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumConcurrentChunkBuilds));
		if (settings.MaximumChunkCommitsPerFrame < 1 || settings.MaximumChunkCommitsPerFrame > 8)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumChunkCommitsPerFrame));
		if (settings.MaximumLoadedChunkCount < 1)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumLoadedChunkCount));
		if (settings.MaximumPlantsPerChunk < 1 || settings.MaximumPlantsPerChunk > HardMaximumPlantCountPerChunk)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumPlantsPerChunk));
		ValidateVertexLimit(settings.MaximumVerticesPerChunk, nameof(settings.MaximumVerticesPerChunk));

		if (settings.MaximumTotalVertexCount < 1 || settings.MaximumTotalVertexCount > HardMaximumTotalVertexCount)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumTotalVertexCount));
		if (settings.MaximumTotalTriangleCount < 1 || settings.MaximumTotalTriangleCount > HardMaximumTotalTriangleCount)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumTotalTriangleCount));

		ValidatePositiveFinite(settings.LodUpdateDistance, nameof(settings.LodUpdateDistance));
		if (!double.IsFinite(settings.TransitionHysteresis) || settings.TransitionHysteresis < 0.0)
			throw new ArgumentOutOfRangeException(nameof(settings.TransitionHysteresis));

		if (settings.Lods is null)
			throw new ArgumentNullException(nameof(settings.Lods));
		if (settings.Lods.Count + 1 > HardMaximumLodCount)
			throw new ArgumentOutOfRangeException(nameof(settings.Lods));

		double previousDistance = 0.0;
		double previousDensity = 1.0;
		for (int i = 0; i < settings.Lods.Count; i++)
		{
			WheatFieldLodSettings lod = settings.Lods[i] ?? throw new ArgumentException($"LOD at index {i} is null.", nameof(settings.Lods));
			if (string.IsNullOrWhiteSpace(lod.Name))
				throw new ArgumentException($"LOD at index {i} has no name.", nameof(settings.Lods));
			if (!double.IsFinite(lod.StartDistance) || lod.StartDistance <= previousDistance)
				throw new ArgumentOutOfRangeException(nameof(lod.StartDistance), "LOD distances must be finite and strictly increasing.");
			if (!double.IsFinite(lod.Density) || lod.Density <= 0.0 || lod.Density > previousDensity)
				throw new ArgumentOutOfRangeException(nameof(lod.Density), "LOD density must be greater than zero and cannot increase at farther LODs.");
			if (lod.MaximumVerticesPerChunk.HasValue)
				ValidateVertexLimit(lod.MaximumVerticesPerChunk.Value, nameof(lod.MaximumVerticesPerChunk));
			previousDistance = lod.StartDistance;
			previousDensity = lod.Density;
		}

		if (settings.LoadDistance < previousDistance)
			throw new ArgumentOutOfRangeException(nameof(settings.LoadDistance), "LoadDistance must reach at least the last detailed LOD boundary.");

		if (settings.EnableFarCover)
		{
			if (settings.FarCoverResolution != 0 && (settings.FarCoverResolution < 2 || settings.FarCoverResolution > 256))
				throw new ArgumentOutOfRangeException(nameof(settings.FarCoverResolution));
			ValidatePositiveFinite(settings.FarCoverStartDistance, nameof(settings.FarCoverStartDistance));
			if (!double.IsFinite(settings.FarPlaneYOffset) || settings.FarPlaneYOffset < 0.0)
				throw new ArgumentOutOfRangeException(nameof(settings.FarPlaneYOffset));
			ValidateFinite(settings.FarColor.X, nameof(settings.FarColor));
			ValidateFinite(settings.FarColor.Y, nameof(settings.FarColor));
			ValidateFinite(settings.FarColor.Z, nameof(settings.FarColor));
			ValidateFinite(settings.FarColor.W, nameof(settings.FarColor));
		}
	}

	private static void ValidateVertexLimit(int value, string parameterName)
	{
		if (value < 1 || value > HardMaximumVerticesPerChunk)
			throw new ArgumentOutOfRangeException(parameterName, $"The vertex limit must be between 1 and {HardMaximumVerticesPerChunk:N0}.");
	}

	private static void ValidateFinite(double value, string parameterName)
	{
		if (!double.IsFinite(value))
			throw new ArgumentOutOfRangeException(parameterName);
	}

	private static void ValidatePositiveFinite(double value, string parameterName)
	{
		if (!double.IsFinite(value) || value <= 0.0)
			throw new ArgumentOutOfRangeException(parameterName);
	}

	// -------------------------------------------------------------------------
	// Internal data types
	// -------------------------------------------------------------------------

	private sealed class LodDefinition
	{
		public string Name { get; }
		public double StartDistance { get; }
		public double Density { get; }
		public Mesh[] Meshes { get; }
		public Material Material { get; }
		public int MaximumVerticesPerChunk { get; }
		public int VerticesPerPlant { get; }
		public int IndexCountPerPlant { get; }
		public long TrianglesPerPlant => IndexCountPerPlant / 3L;
		public bool HasUvs { get; }
		public double MinimumModelY { get; }

		public LodDefinition(
			string name,
			double startDistance,
			double density,
			Mesh[] meshes,
			Material material,
			int maximumVerticesPerChunk,
			int verticesPerPlant,
			int indexCountPerPlant,
			bool hasUvs,
			double minimumModelY)
		{
			Name = name;
			StartDistance = startDistance;
			Density = density;
			Meshes = meshes;
			Material = material;
			MaximumVerticesPerChunk = maximumVerticesPerChunk;
			VerticesPerPlant = verticesPerPlant;
			IndexCountPerPlant = indexCountPerPlant;
			HasUvs = hasUvs;
			MinimumModelY = minimumModelY;
		}
	}

	private readonly record struct ChunkCoordinate(long X, long Z);
	private readonly record struct PlantPlacement(double WorldX, double WorldZ, int LodIndex);
	private sealed record LoadedLodPart(Entity Entity, int LodIndex);

	private sealed record LoadedChunk(
		List<LoadedLodPart> Parts,
		int[] PlantCounts,
		int PlantCount,
		int VertexCount,
		long TriangleCount,
		long CpuBytes,
		long GpuBytes);

	private sealed record FarCoverGeometry(
		DVector3[] Positions,
		uint[] Indices,
		DVector3[] Normals,
		DVector2[] UVs);

	private sealed record FarCoverBuildResult(
		FarCoverGeometry Geometry,
		long CenterX,
		long CenterZ,
		double OriginX,
		double OriginZ,
		int VertexCount,
		long TriangleCount,
		long CpuBytes,
		long GpuBytes);

	private sealed class PendingBuild
	{
		public Task<ChunkBuildResult?> Task { get; }
		public CancellationTokenSource Cancellation { get; }

		public int Revision { get; set; }

		public double LodCenterX { get; set; }
		public double LodCenterZ { get; set; }

		public bool RequiresRefresh { get; set; }

		public PendingBuild(
			Task<ChunkBuildResult?> task,
			CancellationTokenSource cancellation,
			int revision,
			double lodCenterX,
			double lodCenterZ)
		{
			Task = task;
			Cancellation = cancellation;
			Revision = revision;
			LodCenterX = lodCenterX;
			LodCenterZ = lodCenterZ;
		}
	}

	private sealed class ChunkBuild
	{
		public DVector3[] Positions { get; }
		public DVector3[] Normals { get; }
		public DVector2[]? UVs { get; }
		public uint[] Indices { get; }
		public int VertexWriteOffset { get; set; }
		public int IndexWriteOffset { get; set; }

		public ChunkBuild(DVector3[] positions, DVector3[] normals, DVector2[]? uvs, uint[] indices)
		{
			Positions = positions;
			Normals = normals;
			UVs = uvs;
			Indices = indices;
		}
	}

	private sealed record ChunkBuildResult(
		ChunkCoordinate Coordinate,
		int[] PlantCounts,
		ChunkBuild?[] LodBuilds,
		int PlantCount,
		int VertexCount,
		long TriangleCount,
		long CpuBytes,
		long GpuBytes);
}