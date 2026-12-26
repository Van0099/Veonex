using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Veonex.Core;
using Veonex.Mathematics;

namespace Veonex.Game;

/// <summary>Configuration for one radial wheat LOD.</summary>
public sealed class WheatFieldLodSettings
{
	public string Name { get; init; } = "LOD";
	public double StartDistance { get; init; }
	public double Density { get; init; } = 1.0;
	public IReadOnlyList<Mesh>? Meshes { get; init; }
	public Material? Material { get; init; }
}

/// <summary>Configuration for a deterministic, continuously streamed wheat field.</summary>
public sealed class WheatFieldSettings
{
	public double CenterX { get; init; }
	public double CenterZ { get; init; }

	public double Spacing { get; init; } = 0.55;
	public double Jitter { get; init; } = 0.35;
	public double EmptyCellProbability { get; init; } = 0.04;

	public double MinimumScale { get; init; } = 0.9;
	public double MaximumScale { get; init; } = 1.1;
	public double MinimumYaw { get; init; } = 0.0;
	public double MaximumYaw { get; init; } = 360.0;

	/// <summary>Radius within which new plant instances are streamed.</summary>
	public double LoadDistance { get; init; } = 192.0;

	/// <summary>Radius beyond which existing plant instances are removed.</summary>
	public double UnloadDistance { get; init; } = 224.0;

	/// <summary>Minimum target movement before generating the newly entered radial area.</summary>
	public double StreamingUpdateDistance { get; init; } = 8.0;

	/// <summary>Minimum target movement before reclassifying plants across radial LOD boundaries.</summary>
	public double LodUpdateDistance { get; init; } = 2.0;

	/// <summary>Maximum number of completed plant candidates committed to MultiMesh batches per frame.</summary>
	public int MaximumPlantAddsPerFrame { get; init; } = 8_192;

	/// <summary>Hard cap for active plant instances across every LOD.</summary>
	public int MaximumPlantCount { get; init; } = 180_000;

	/// <summary>Whether the vegetation contributes to the directional shadow map. Disabled by default for low-cost foliage rendering.</summary>
	public bool CastShadows { get; init; }

	/// <summary>Additional radial LODs. Constructor meshes represent the innermost/highest-detail LOD.</summary>
	public IReadOnlyList<WheatFieldLodSettings> Lods { get; init; } = Array.Empty<WheatFieldLodSettings>();

	/// <summary>Creates a distant wheat-colored surface over the currently rendered Terrain area.</summary>
	public bool EnableFarCover { get; init; } = true;
	public int FarCoverResolution { get; init; }
	public double FarCoverStartDistance { get; init; } = 128.0;
	public double FarPlaneYOffset { get; init; } = 0.035;
	public DVector4 FarColor { get; init; } = new(0.68, 0.55, 0.23, 1.0);
	public Material? FarMaterial { get; init; }
	public ulong Seed { get; init; } = 0xD1B54A32D192ED03UL;
}

/// <summary>
/// Streams deterministic vegetation as MultiMesh instances. No per-plant entities,
/// per-region meshes, or duplicated plant vertex/index buffers are created.
/// The spacing lattice is only a deterministic placement index; it is not a render chunk system.
/// Call UpdateStreaming from the scene thread before RenderFrame.
/// </summary>
public sealed class WheatField : IDisposable
{
	private const int HardMaximumLodCount = 8;
	private const int HardMaximumFarCoverVertexCount = 1_048_576;
	private const int HardMaximumPlantCount = 1_000_000;
	private const double DegreesToRadians = Math.PI / 180.0;
	private const int EstimatedInstanceGpuBytes = 112;
	private const int EstimatedInstanceCpuBytes = 40;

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
	private readonly MultiMeshRenderer _multiMeshRenderer;
	private readonly Entity _fieldEntity;
	private readonly Material? _farMaterial;
	private readonly string _entityPrefix;
	private readonly int _farResolution;
	private readonly int[] _lodPlantCounts;
	private readonly Dictionary<CellCoordinate, PlantRecord> _plants = new();
	private readonly List<CellCoordinate> _removeScratch = new(1_024);

	private double _lodCenterX;
	private double _lodCenterZ;
	private bool _hasLodCenter;

	private double _coverageCenterX;
	private double _coverageCenterZ;
	private bool _hasCoverageCenter;

	private double _pruneCenterX;
	private double _pruneCenterZ;
	private bool _hasPruneCenter;

	private Task<PlantSeed[]?>? _plantBuildTask;
	private CancellationTokenSource? _plantBuildCancellation;
	private double _plantBuildCenterX;
	private double _plantBuildCenterZ;
	private PlantSeed[]? _pendingPlantSeeds;
	private int _pendingPlantSeedIndex;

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

	private bool _disposed;

	public int PlantCount => _plants.Count;

	/// <summary>Compatibility diagnostic. Vegetation is no longer stored in geometry chunks.</summary>
	public int LoadedChunkCount => 0;

	public bool HasFarCover => _farCoverEntity is not null;

	/// <summary>One field entity plus an optional distant cover entity.</summary>
	public int RenderObjectCount => 1 + (_farCoverEntity is null ? 0 : 1);

	public int VisibleRenderObjectCount => RenderObjectCount;
	public int LodCount => _lods.Length;
	public int SourceMeshCount { get; }
	public int VerticesPerPlant { get; }
	public long TrianglesPerPlant { get; }
	public IReadOnlyList<int> LodPlantCounts => _lodPlantCounts;
	public long EstimatedTotalTriangles
	{
		get
		{
			long total = _farCoverTriangleCount;
			for (int i = 0; i < _lods.Length; i++)
				total = checked(total + (long)_lodPlantCounts[i] * _lods[i].TrianglesPerPlant);
			return total;
		}
	}

	public long EstimatedCpuGeometryBytes =>
		checked((long)PlantCount * EstimatedInstanceCpuBytes + _farCoverCpuBytes + _sourceCpuBytes);

	public long EstimatedGpuGeometryBytes =>
		checked((long)PlantCount * EstimatedInstanceGpuBytes + _farCoverGpuBytes + _sourceGpuBytes);

	/// <summary>One active worker for instance placement and an optional far-cover worker.</summary>
	public int ActiveBuildCount =>
		(_plantBuildTask is null ? 0 : 1) + (_farCoverBuildTask is null ? 0 : 1);

	private readonly long _sourceCpuBytes;
	private readonly long _sourceGpuBytes;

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
		_lods = CreateLodDefinitions(meshes, material, _settings, out long sourceCpuBytes, out long sourceGpuBytes);
		_sourceCpuBytes = sourceCpuBytes;
		_sourceGpuBytes = sourceGpuBytes;

		SourceMeshCount = _lods[0].Meshes.Length;
		VerticesPerPlant = _lods[0].VerticesPerPlant;
		TrianglesPerPlant = _lods[0].TrianglesPerPlant;
		_lodPlantCounts = new int[_lods.Length];
		_plants.EnsureCapacity(_settings.MaximumPlantCount);
		_farResolution = _settings.FarCoverResolution > 0
			? _settings.FarCoverResolution
			: terrain.Resolution;
		_farMaterial = _settings.EnableFarCover
			? _settings.FarMaterial ?? new Material("WheatFieldFarMaterial", "Basic", _settings.FarColor)
			: null;

		Entity? fieldEntity = null;
		try
		{
			fieldEntity = _scene.Add(_entityPrefix);
			Transform transform = fieldEntity.Add<Transform>();
			transform.Position = new DVector3(_settings.CenterX, 0.0, _settings.CenterZ);
			transform.Rotation = DVector3.Zero;
			transform.Scale = DVector3.One;

			_multiMeshRenderer = fieldEntity.Add<MultiMeshRenderer>();
			_multiMeshRenderer.CastShadows = _settings.CastShadows;
			for (int lodIndex = 0; lodIndex < _lods.Length; lodIndex++)
			{
				LodDefinition lod = _lods[lodIndex];
				lod.Batches = new MultiMeshBatch[lod.Meshes.Length];
				for (int meshIndex = 0; meshIndex < lod.Meshes.Length; meshIndex++)
				{
					lod.Batches[meshIndex] = _multiMeshRenderer.CreateBatch(
						lod.Meshes[meshIndex],
						lod.Material,
						initialCapacity: 64);
				}
			}

			_fieldEntity = fieldEntity;
		}
		catch
		{
			if (fieldEntity is not null)
				_scene.Remove(fieldEntity);
			throw;
		}
	}

	/// <summary>Call once per frame on the scene/render thread, before RenderFrame.</summary>
	public void UpdateStreaming(DVector3 targetPosition)
	{
		ThrowIfDisposed();
		if (!double.IsFinite(targetPosition.X) || !double.IsFinite(targetPosition.Y) || !double.IsFinite(targetPosition.Z))
			throw new ArgumentOutOfRangeException(nameof(targetPosition), "Target position must contain finite coordinates.");

		// Establish the first LOD center before committing asynchronous candidates.
		if (!_hasLodCenter)
			UpdateLodCenter(targetPosition.X, targetPosition.Z);

		ProcessPlantBuild();
		bool hadPendingSeeds = _pendingPlantSeeds is not null;
		CommitPendingPlantSeeds(targetPosition.X, targetPosition.Z);
		bool completedPlantBuild = hadPendingSeeds && _pendingPlantSeeds is null;

		// Reevaluate after committing. The worker may have filtered candidates using an
		// older LOD center, so the complete build-center shift must also be revisited.
		UpdateLodCenter(targetPosition.X, targetPosition.Z);
		if (completedPlantBuild && _hasCoverageCenter)
			ReevaluateLodTransitionRegion(
				_plantBuildCenterX, _plantBuildCenterZ, targetPosition.X, targetPosition.Z);

		PruneDistantPlants(targetPosition.X, targetPosition.Z);

		if (_plantBuildTask is null && _pendingPlantSeeds is null)
			TryStartCoverageBuild(targetPosition.X, targetPosition.Z);

		if (_settings.EnableFarCover)
			UpdateFarCover(targetPosition);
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
		CancelWorker(_plantBuildTask, _plantBuildCancellation);
		CancelWorker(_farCoverBuildTask, _farCoverBuildCancellation);

		_plantBuildTask = null;
		_plantBuildCancellation = null;
		_farCoverBuildTask = null;
		_farCoverBuildCancellation = null;
		_pendingPlantSeeds = null;
		_pendingPlantSeedIndex = 0;

		if (_farCoverEntity is not null)
			_scene.Remove(_farCoverEntity);
		_farCoverEntity = null;

		_scene.Remove(_fieldEntity);
		_plants.Clear();
		Array.Clear(_lodPlantCounts, 0, _lodPlantCounts.Length);
		_removeScratch.Clear();
		_farCoverVertexCount = 0;
		_farCoverTriangleCount = 0;
		_farCoverCpuBytes = 0;
		_farCoverGpuBytes = 0;
	}

	private static void CancelWorker<T>(Task<T>? task, CancellationTokenSource? cancellation)
	{
		if (task is null || cancellation is null)
			return;

		cancellation.Cancel();
		_ = task.ContinueWith(
			completed =>
			{
				_ = completed.Exception;
				cancellation.Dispose();
			},
			CancellationToken.None,
			TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}

	// -------------------------------------------------------------------------
	// Streaming: logical placement grid, radial differences, and async candidates
	// -------------------------------------------------------------------------

	private void TryStartCoverageBuild(double targetX, double targetZ)
	{
		if (!_hasCoverageCenter)
		{
			StartPlantBuild(targetX, targetZ, 0.0, 0.0, hasOldCoverage: false);
			return;
		}

		double dx = targetX - _coverageCenterX;
		double dz = targetZ - _coverageCenterZ;
		if (dx * dx + dz * dz < _settings.StreamingUpdateDistance * _settings.StreamingUpdateDistance)
			return;

		StartPlantBuild(targetX, targetZ, _coverageCenterX, _coverageCenterZ, hasOldCoverage: true);
	}

	private void StartPlantBuild(
		double centerX,
		double centerZ,
		double oldCenterX,
		double oldCenterZ,
		bool hasOldCoverage)
	{
		CancellationTokenSource cancellation = new();
		_plantBuildCancellation = cancellation;
		_plantBuildCenterX = centerX;
		_plantBuildCenterZ = centerZ;

		try
		{
			// The token is observed by the worker. It is deliberately not passed to Task.Run,
			// so cancellation completes through the same result path as a normal build.
			_plantBuildTask = Task.Run(() => BuildPlantSeeds(
				centerX,
				centerZ,
				oldCenterX,
				oldCenterZ,
				hasOldCoverage,
				cancellation.Token));
		}
		catch
		{
			_plantBuildTask = null;
			_plantBuildCancellation = null;
			cancellation.Dispose();
			throw;
		}
	}

	private void ProcessPlantBuild()
	{
		Task<PlantSeed[]?>? task = _plantBuildTask;
		if (task is null || !task.IsCompleted)
			return;

		CancellationTokenSource cancellation = _plantBuildCancellation!;
		_plantBuildTask = null;
		_plantBuildCancellation = null;

		PlantSeed[]? result = null;
		try
		{
			if (!task.IsCanceled && !cancellation.IsCancellationRequested)
				result = task.GetAwaiter().GetResult();
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			result = null;
		}
		catch (Exception exception)
		{
			throw new InvalidOperationException(
				$"Wheat instance streaming build around ({_plantBuildCenterX:F1}, {_plantBuildCenterZ:F1}) failed.",
				exception);
		}
		finally
		{
			cancellation.Dispose();
		}

		if (result is null)
			return;

		_pendingPlantSeeds = result;
		_pendingPlantSeedIndex = 0;
	}

	private void CommitPendingPlantSeeds(double targetX, double targetZ)
	{
		PlantSeed[]? seeds = _pendingPlantSeeds;
		if (seeds is null)
			return;

		int processed = 0;
		while (_pendingPlantSeedIndex < seeds.Length && processed < _settings.MaximumPlantAddsPerFrame)
		{
			PlantSeed seed = seeds[_pendingPlantSeedIndex];
			if (_plants.ContainsKey(seed.Cell))
			{
				_pendingPlantSeedIndex++;
				processed++;
				continue;
			}

			double dx = seed.WorldX - targetX;
			double dz = seed.WorldZ - targetZ;
			if (dx * dx + dz * dz > _settings.LoadDistance * _settings.LoadDistance)
			{
				_pendingPlantSeedIndex++;
				processed++;
				continue;
			}

			if (!TryGetLod(seed.Cell, seed.WorldX, seed.WorldZ, _lodCenterX, _lodCenterZ, out int lodIndex))
			{
				_pendingPlantSeedIndex++;
				processed++;
				continue;
			}

			if (_plants.Count >= _settings.MaximumPlantCount)
				break;

			AddPlant(seed, lodIndex);
			_pendingPlantSeedIndex++;
			processed++;
		}

		if (_pendingPlantSeedIndex < seeds.Length)
			return;

		_coverageCenterX = _plantBuildCenterX;
		_coverageCenterZ = _plantBuildCenterZ;
		_hasCoverageCenter = true;
		_pendingPlantSeeds = null;
		_pendingPlantSeedIndex = 0;
	}

	private PlantSeed[]? BuildPlantSeeds(
		double centerX,
		double centerZ,
		double oldCenterX,
		double oldCenterZ,
		bool hasOldCoverage,
		CancellationToken cancellationToken)
	{
		List<PlantSeed> seeds = new(Math.Min(_settings.MaximumPlantCount, 32_768));
		int visited = 0;
		VisitNewCoverageCells(
			centerX,
			centerZ,
			oldCenterX,
			oldCenterZ,
			hasOldCoverage,
			cell =>
			{
				if ((visited++ & 511) == 0 && cancellationToken.IsCancellationRequested)
					return;

				GetCellWorldPosition(cell, out double worldX, out double worldZ);
				if (!TryGetLod(cell, worldX, worldZ, centerX, centerZ, out _))
					return;

				double scale = Lerp(
					_settings.MinimumScale,
					_settings.MaximumScale,
					Hash01(cell.X, cell.Z, ScaleSalt));
				double yaw = Lerp(
					_settings.MinimumYaw,
					_settings.MaximumYaw,
					Hash01(cell.X, cell.Z, RotationSalt)) * DegreesToRadians;
				double groundY = _terrain.GetHeight(worldX, worldZ);
				seeds.Add(new PlantSeed(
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

		seeds.Sort(new PlantSeedDistanceComparer(centerX, centerZ));
		return seeds.ToArray();
	}

	private void VisitNewCoverageCells(
		double centerX,
		double centerZ,
		double oldCenterX,
		double oldCenterZ,
		bool hasOldCoverage,
		Action<CellCoordinate> visitor,
		CancellationToken cancellationToken)
	{
		double radius = _settings.LoadDistance;
		double radiusSquared = radius * radius;
		double jitterBound = _settings.Jitter * _settings.Spacing * 0.5;

		long minX = MinimumCellIndex(centerX - radius, jitterBound, _settings.CenterX) - 1;
		long maxX = MaximumCellIndex(centerX + radius, jitterBound, _settings.CenterX) + 1;

		for (long cellX = minX; cellX <= maxX; cellX++)
		{
			if (((cellX - minX) & 63) == 0 && cancellationToken.IsCancellationRequested)
				return;

			double worldX = GetCellWorldX(cellX);
			double dxNew = worldX - centerX;
			double dxNewSquared = dxNew * dxNew;
			if (dxNewSquared > radiusSquared)
				continue;

			double newHalf = Math.Sqrt(Math.Max(0.0, radiusSquared - dxNewSquared));
			long minZ = MinimumCellIndex(centerZ - newHalf, jitterBound, _settings.CenterZ) - 1;
			long maxZ = MaximumCellIndex(centerZ + newHalf, jitterBound, _settings.CenterZ) + 1;
			long certainOldMin = 1;
			long certainOldMax = 0;

			if (hasOldCoverage)
			{
				double dxOld = worldX - oldCenterX;
				double dxOldSquared = dxOld * dxOld;
				if (dxOldSquared < radiusSquared)
				{
					double oldHalf = Math.Sqrt(radiusSquared - dxOldSquared);
					certainOldMin = MinimumCellIndex(oldCenterZ - oldHalf + jitterBound, 0.0, _settings.CenterZ);
					certainOldMax = MaximumCellIndex(oldCenterZ + oldHalf - jitterBound, 0.0, _settings.CenterZ);
				}
			}

			VisitNewCoverageZRange(cellX, worldX, minZ, Math.Min(maxZ, certainOldMin - 1),
				centerX, centerZ, oldCenterX, oldCenterZ, hasOldCoverage, radiusSquared, visitor, cancellationToken);
			VisitNewCoverageZRange(cellX, worldX, Math.Max(minZ, certainOldMax + 1), maxZ,
				centerX, centerZ, oldCenterX, oldCenterZ, hasOldCoverage, radiusSquared, visitor, cancellationToken);
		}
	}

	private void VisitNewCoverageZRange(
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
		Action<CellCoordinate> visitor,
		CancellationToken cancellationToken)
	{
		if (minZ > maxZ)
			return;

		for (long cellZ = minZ; cellZ <= maxZ; cellZ++)
		{
			if ((cellZ & 127) == 0 && cancellationToken.IsCancellationRequested)
				return;

			GetCellWorldZ(cellZ, out double worldZ);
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

			visitor(new CellCoordinate(cellX, cellZ));
		}
	}

	private void UpdateLodCenter(double targetX, double targetZ)
	{
		if (!_hasLodCenter)
		{
			_lodCenterX = targetX;
			_lodCenterZ = targetZ;
			_hasLodCenter = true;
			return;
		}

		double dx = targetX - _lodCenterX;
		double dz = targetZ - _lodCenterZ;
		double movementSquared = dx * dx + dz * dz;
		double threshold = _settings.LodUpdateDistance;
		if (movementSquared < threshold * threshold)
			return;

		double oldX = _lodCenterX;
		double oldZ = _lodCenterZ;
		_lodCenterX = targetX;
		_lodCenterZ = targetZ;
		ReevaluateLodTransitionRegion(oldX, oldZ, targetX, targetZ);
	}

	/// <summary>Reevaluates every cell whose radial LOD may have changed between two centers.</summary>
	private void ReevaluateLodTransitionRegion(
		double oldCenterX,
		double oldCenterZ,
		double targetX,
		double targetZ)
	{
		if (_lods.Length <= 1)
			return;

		double dx = targetX - oldCenterX;
		double dz = targetZ - oldCenterZ;
		double movementSquared = dx * dx + dz * dz;
		if (movementSquared <= 1e-12)
			return;

		double movement = Math.Sqrt(movementSquared);
		double fullRefreshDistance = Math.Max(
			_settings.LoadDistance * 0.25,
			_settings.StreamingUpdateDistance * 4.0);
		if (movement >= fullRefreshDistance)
		{
			_removeScratch.Clear();
			foreach (CellCoordinate cell in _plants.Keys)
				_removeScratch.Add(cell);

			for (int i = 0; i < _removeScratch.Count; i++)
				ReevaluatePlant(_removeScratch[i], targetX, targetZ);

			_plantBuildCancellation?.Cancel();
			_pendingPlantSeeds = null;
			_pendingPlantSeedIndex = 0;
			_hasCoverageCenter = false;
			return;
		}

		// The placement worker filters candidates using its build-time LOD center.
		// Revisit the entire swept boundary region after its result is committed, not
		// only the small movement since the previous frame. This also inserts plants
		// that were rejected by a lower-density LOD before they entered a denser one.
		double placementMargin = _settings.Spacing * (0.5 + _settings.Jitter * 0.5);
		for (int lodIndex = 1; lodIndex < _lods.Length; lodIndex++)
		{
			double boundary = _lods[lodIndex].StartDistance;
			double inner = Math.Max(0.0, boundary - movement - placementMargin);
			double outer = boundary + movement + placementMargin;
			VisitAnnulus(targetX, targetZ, inner, outer, cell => ReevaluatePlant(cell, targetX, targetZ));
		}
	}

	private void VisitAnnulus(
		double centerX,
		double centerZ,
		double innerRadius,
		double outerRadius,
		Action<CellCoordinate> visitor)
	{
		if (outerRadius <= 0.0 || innerRadius > outerRadius)
			return;

		double outerSquared = outerRadius * outerRadius;
		double innerSquared = innerRadius * innerRadius;
		double jitterBound = _settings.Jitter * _settings.Spacing * 0.5;
		long minX = MinimumCellIndex(centerX - outerRadius, jitterBound, _settings.CenterX) - 1;
		long maxX = MaximumCellIndex(centerX + outerRadius, jitterBound, _settings.CenterX) + 1;

		for (long cellX = minX; cellX <= maxX; cellX++)
		{
			double worldX = GetCellWorldX(cellX);
			double dx = worldX - centerX;
			double dxSquared = dx * dx;
			if (dxSquared > outerSquared)
				continue;

			double outerHalf = Math.Sqrt(Math.Max(0.0, outerSquared - dxSquared));
			long minZ = MinimumCellIndex(centerZ - outerHalf, jitterBound, _settings.CenterZ) - 1;
			long maxZ = MaximumCellIndex(centerZ + outerHalf, jitterBound, _settings.CenterZ) + 1;
			long certainInnerMin = 1;
			long certainInnerMax = 0;

			if (innerRadius > 0.0 && dxSquared < innerSquared)
			{
				double innerHalf = Math.Sqrt(innerSquared - dxSquared);
				certainInnerMin = MinimumCellIndex(centerZ - innerHalf + jitterBound, 0.0, _settings.CenterZ);
				certainInnerMax = MaximumCellIndex(centerZ + innerHalf - jitterBound, 0.0, _settings.CenterZ);
			}

			VisitAnnulusZRange(cellX, worldX, minZ, Math.Min(maxZ, certainInnerMin - 1),
				centerX, centerZ, innerSquared, outerSquared, visitor);
			VisitAnnulusZRange(cellX, worldX, Math.Max(minZ, certainInnerMax + 1), maxZ,
				centerX, centerZ, innerSquared, outerSquared, visitor);
		}
	}

	private void VisitAnnulusZRange(
		long cellX,
		double worldX,
		long minZ,
		long maxZ,
		double centerX,
		double centerZ,
		double innerSquared,
		double outerSquared,
		Action<CellCoordinate> visitor)
	{
		if (minZ > maxZ)
			return;

		for (long cellZ = minZ; cellZ <= maxZ; cellZ++)
		{
			GetCellWorldZ(cellZ, out double worldZ);
			double dx = worldX - centerX;
			double dz = worldZ - centerZ;
			double distanceSquared = dx * dx + dz * dz;
			if (distanceSquared < innerSquared || distanceSquared > outerSquared)
				continue;

			visitor(new CellCoordinate(cellX, cellZ));
		}
	}

	private void ReevaluatePlant(CellCoordinate cell, double centerX, double centerZ)
	{
		GetCellWorldPosition(cell, out double worldX, out double worldZ);
		bool hasCurrent = _plants.TryGetValue(cell, out PlantRecord current);
		if (!TryGetLod(cell, worldX, worldZ, centerX, centerZ, out int desiredLod))
		{
			if (hasCurrent)
				RemovePlant(cell);
			return;
		}

		if (hasCurrent)
		{
			if (current.LodIndex == desiredLod)
				return;

			MovePlant(cell, current, desiredLod);
			return;
		}

		double dx = worldX - centerX;
		double dz = worldZ - centerZ;
		if (dx * dx + dz * dz > _settings.LoadDistance * _settings.LoadDistance ||
			_plants.Count >= _settings.MaximumPlantCount)
		{
			return;
		}

		double scale = Lerp(
			_settings.MinimumScale,
			_settings.MaximumScale,
			Hash01(cell.X, cell.Z, ScaleSalt));
		double yaw = Lerp(
			_settings.MinimumYaw,
			_settings.MaximumYaw,
			Hash01(cell.X, cell.Z, RotationSalt)) * DegreesToRadians;
		double groundY = _terrain.GetHeight(worldX, worldZ);
		AddPlant(new PlantSeed(cell, worldX, worldZ, groundY, (float)scale, (float)yaw), desiredLod);
	}

	private void MovePlant(CellCoordinate cell, PlantRecord current, int destinationLod)
	{
		LodDefinition oldLod = _lods[current.LodIndex];
		MultiMeshInstance oldInstance = oldLod.Batches[0].Instances[current.InstanceIndex];
		float scale = oldInstance.Scale.Y;
		double groundY = oldInstance.Position.Y + oldLod.MinimumModelY * scale;
		GetCellWorldPosition(cell, out double worldX, out double worldZ);
		PlantSeed seed = new(cell, worldX, worldZ, groundY, scale, 0f);
		RemovePlant(cell);
		AddPlant(seed, destinationLod, oldInstance.Rotation, oldInstance.Scale);
	}

	private void PruneDistantPlants(double targetX, double targetZ)
	{
		if (_plants.Count == 0)
		{
			_pruneCenterX = targetX;
			_pruneCenterZ = targetZ;
			_hasPruneCenter = true;
			return;
		}

		if (_hasPruneCenter)
		{
			double dx = targetX - _pruneCenterX;
			double dz = targetZ - _pruneCenterZ;
			double pruneDistance = Math.Max(
				_settings.StreamingUpdateDistance,
				_settings.UnloadDistance - _settings.LoadDistance);
			if (dx * dx + dz * dz < pruneDistance * pruneDistance)
				return;
		}

		_pruneCenterX = targetX;
		_pruneCenterZ = targetZ;
		_hasPruneCenter = true;
		double unloadSquared = _settings.UnloadDistance * _settings.UnloadDistance;
		_removeScratch.Clear();

		foreach (CellCoordinate cell in _plants.Keys)
		{
			GetCellWorldPosition(cell, out double worldX, out double worldZ);
			double dx = worldX - targetX;
			double dz = worldZ - targetZ;
			if (dx * dx + dz * dz > unloadSquared)
				_removeScratch.Add(cell);
		}

		for (int i = 0; i < _removeScratch.Count; i++)
			RemovePlant(_removeScratch[i]);
	}

	private void AddPlant(PlantSeed seed, int lodIndex)
	{
		AddPlant(seed, lodIndex, Quaternion.CreateFromAxisAngle(Vector3.UnitY, seed.YawRadians), new Vector3(seed.Scale));
	}

	private void AddPlant(
		PlantSeed seed,
		int lodIndex,
		Quaternion rotation,
		Vector3 scale)
	{
		if (_plants.ContainsKey(seed.Cell))
			return;

		LodDefinition lod = _lods[lodIndex];
		MultiMeshInstance instance = new(
			new Vector3(
				(float)(seed.WorldX - _settings.CenterX),
				(float)(seed.GroundY - lod.MinimumModelY * scale.Y),
				(float)(seed.WorldZ - _settings.CenterZ)),
			rotation,
			scale);

		// Reserve all backing arrays before mutating any batch. This keeps their indices
		// synchronized even when an allocation fails during capacity growth.
		for (int i = 0; i < lod.Batches.Length; i++)
			lod.Batches[i].EnsureCapacity(checked(lod.Batches[i].Count + 1));

		int instanceIndex = -1;
		for (int i = 0; i < lod.Batches.Length; i++)
		{
			int index = lod.Batches[i].Add(instance);
			if (instanceIndex < 0)
				instanceIndex = index;
			else if (index != instanceIndex)
				throw new InvalidOperationException("MultiMesh LOD batches lost their shared instance ordering.");
		}

		_plants.Add(seed.Cell, new PlantRecord(lodIndex, instanceIndex));
		_lodPlantCounts[lodIndex]++;
	}

	private void RemovePlant(CellCoordinate cell)
	{
		if (!_plants.Remove(cell, out PlantRecord record))
			return;

		LodDefinition lod = _lods[record.LodIndex];
		bool moved = false;
		MultiMeshInstance movedInstance = default;
		for (int i = 0; i < lod.Batches.Length; i++)
		{
			lod.Batches[i].RemoveAtSwapBack(record.InstanceIndex, out bool batchMoved, out MultiMeshInstance batchMovedInstance);
			if (i == 0)
			{
				moved = batchMoved;
				movedInstance = batchMovedInstance;
			}
			else if (moved != batchMoved)
			{
				throw new InvalidOperationException("MultiMesh LOD batches lost their shared instance ordering.");
			}
		}

		_lodPlantCounts[record.LodIndex]--;
		if (!moved)
			return;

		CellCoordinate movedCell = GetCellCoordinate(movedInstance.Position.X, movedInstance.Position.Z);
		if (!_plants.TryGetValue(movedCell, out PlantRecord movedRecord) || movedRecord.LodIndex != record.LodIndex)
			throw new InvalidOperationException("MultiMesh swap-back could not resolve the displaced wheat instance.");

		_plants[movedCell] = movedRecord with { InstanceIndex = record.InstanceIndex };
	}

	private bool TryGetLod(
		CellCoordinate cell,
		double worldX,
		double worldZ,
		double centerX,
		double centerZ,
		out int lodIndex)
	{
		if (Hash01(cell.X, cell.Z, EmptyCellSalt) < _settings.EmptyCellProbability)
		{
			lodIndex = -1;
			return false;
		}

		double dx = worldX - centerX;
		double dz = worldZ - centerZ;
		lodIndex = FindPlantLod(dx * dx + dz * dz);
		return Hash01(cell.X, cell.Z, LodDensitySalt) < _lods[lodIndex].Density;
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

	private void GetCellWorldPosition(CellCoordinate cell, out double worldX, out double worldZ)
	{
		double jitterX = (Hash01(cell.X, 0, PositionXSalt) - 0.5) * _settings.Jitter;
		double jitterZ = (Hash01(0, cell.Z, PositionZSalt) - 0.5) * _settings.Jitter;
		worldX = _settings.CenterX + (cell.X + 0.5 + jitterX) * _settings.Spacing;
		worldZ = _settings.CenterZ + (cell.Z + 0.5 + jitterZ) * _settings.Spacing;
	}

	private double GetCellWorldX(long cellX)
	{
		double jitter = (Hash01(cellX, 0, PositionXSalt) - 0.5) * _settings.Jitter;
		return _settings.CenterX + (cellX + 0.5 + jitter) * _settings.Spacing;
	}

	private void GetCellWorldZ(long cellZ, out double worldZ)
	{
		double jitter = (Hash01(0, cellZ, PositionZSalt) - 0.5) * _settings.Jitter;
		worldZ = _settings.CenterZ + (cellZ + 0.5 + jitter) * _settings.Spacing;
	}

	private long MinimumCellIndex(double worldMinimum, double jitterBound, double origin)
	{
		return checked((long)Math.Ceiling(
			(worldMinimum - jitterBound - origin) / _settings.Spacing - 0.5));
	}

	private long MaximumCellIndex(double worldMaximum, double jitterBound, double origin)
	{
		return checked((long)Math.Floor(
			(worldMaximum + jitterBound - origin) / _settings.Spacing - 0.5));
	}

	private CellCoordinate GetCellCoordinate(float localX, float localZ)
	{
		return new CellCoordinate(
			checked((long)Math.Floor(localX / _settings.Spacing)),
			checked((long)Math.Floor(localZ / _settings.Spacing)));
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
			value ^= _settings.Seed;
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

	private static long ToChunkCoordinate(double worldCoordinate, double chunkSize) =>
		checked((long)Math.Floor(worldCoordinate / chunkSize));

	private static long EstimateCpuBytes(int vertexCount, bool hasUvs, int indexCount) => checked(
		(long)vertexCount * sizeof(double) * 6L +
		(hasUvs ? (long)vertexCount * sizeof(double) * 2L : 0L) +
		(long)indexCount * sizeof(uint));

	private static long EstimateGpuBytes(int vertexCount, bool hasUvs, int indexCount) => checked(
		(long)vertexCount * sizeof(float) * 6L +
		(hasUvs ? (long)vertexCount * sizeof(float) * 2L : 0L) +
		(long)indexCount * sizeof(uint));

	// -------------------------------------------------------------------------
	// Distant cover: one terrain-following mesh, never per-plant geometry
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

	private void ProcessFarCoverBuild(DVector3 targetPosition, long targetCenterX, long targetCenterZ)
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
			if (!task.IsCanceled && !cancellation.IsCancellationRequested)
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

		if (!canceled && result is not null &&
			result.CenterX == targetCenterX && result.CenterZ == targetCenterZ)
		{
			CommitFarCoverBuild(result);
		}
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
			cellsPerEdge, originX, originZ, vertexStep, centerX, centerZ, cancellationToken, out bool canceled);
		if (canceled || cancellationToken.IsCancellationRequested)
			return null;
		if (indexCount == 0)
			throw new InvalidOperationException("Far-cover settings produced an empty mesh.");

		long triangleCount = indexCount / 3L;
		FarCoverGeometry? geometry = BuildFarCoverMesh(
			originX, originZ, cellsPerEdge, vertexCount, indexCount, centerX, centerZ, cancellationToken);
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

	private void CommitFarCoverBuild(FarCoverBuildResult result)
	{
		Mesh mesh = new(
			$"WheatField_FarCover_{result.CenterX}_{result.CenterZ}",
			new MeshData(
				result.Geometry.Positions,
				result.Geometry.Indices,
				result.Geometry.Normals,
				result.Geometry.UVs));
		Entity entity = CreateFarCoverEntity(mesh, result.OriginX, result.OriginZ, result.CenterX, result.CenterZ);

		Entity? previous = _farCoverEntity;
		_farCoverEntity = entity;
		_farCoverCenterX = result.CenterX;
		_farCoverCenterZ = result.CenterZ;
		_hasFarCover = true;
		_farCoverVertexCount = result.VertexCount;
		_farCoverTriangleCount = result.TriangleCount;
		_farCoverCpuBytes = result.CpuBytes;
		_farCoverGpuBytes = result.GpuBytes;
		if (previous is not null)
			_scene.Remove(previous);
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
				paddedHeights[row + x + 1] = _terrain.GetHeight(originX + x * vertexStep, worldZ);
			}
		}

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

				DVector3 normal = new(
					paddedHeights[paddedIndex - 1] - paddedHeights[paddedIndex + 1],
					2.0 * vertexStep,
					paddedHeights[paddedIndex - paddedSide] - paddedHeights[paddedIndex + paddedSide]);
				normals[vertexIndex] = normal.Normalized();
				uvs[vertexIndex] = new DVector2(worldX / 32.0, worldZ / 32.0);
			}
		}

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
			transform.Rotation = DVector3.Zero;
			transform.Scale = DVector3.One;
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
	// Source mesh preparation and validation
	// -------------------------------------------------------------------------

	private static LodDefinition[] CreateLodDefinitions(
		IReadOnlyList<Mesh> baseMeshes,
		Material baseMaterial,
		WheatFieldSettings settings,
		out long sourceCpuBytes,
		out long sourceGpuBytes)
	{
		Dictionary<Guid, Mesh> preparedMeshes = new();
		HashSet<Guid> measuredMeshes = [];
		List<LodDefinition> definitions = new(settings.Lods.Count + 1);
		sourceCpuBytes = 0;
		sourceGpuBytes = 0;

		Mesh[] highOriginals = CopyMeshes(baseMeshes);
		Mesh[] highMeshes = PrepareMeshes(highOriginals, preparedMeshes, measuredMeshes, ref sourceCpuBytes, ref sourceGpuBytes,
			out int highVertices, out int highIndices, out int highTriangles, out double highMinimumY);
		definitions.Add(new LodDefinition(
			"High", 0.0, 1.0, highMeshes, baseMaterial, highVertices, highIndices, highTriangles, highMinimumY));

		for (int i = 0; i < settings.Lods.Count; i++)
		{
			WheatFieldLodSettings lodSettings = settings.Lods[i];
			Mesh[] originals = lodSettings.Meshes is { Count: > 0 }
				? CopyMeshes(lodSettings.Meshes)
				: highOriginals;
			Mesh[] prepared = PrepareMeshes(originals, preparedMeshes, measuredMeshes, ref sourceCpuBytes, ref sourceGpuBytes,
				out int vertices, out int indices, out int triangles, out double minimumY);
			definitions.Add(new LodDefinition(
				lodSettings.Name,
				lodSettings.StartDistance,
				lodSettings.Density,
				prepared,
				lodSettings.Material ?? baseMaterial,
				vertices,
				indices,
				triangles,
				minimumY));
		}

		return definitions.ToArray();
	}

	private static Mesh[] PrepareMeshes(
		IReadOnlyList<Mesh> originals,
		Dictionary<Guid, Mesh> preparedCache,
		HashSet<Guid> measured,
		ref long sourceCpuBytes,
		ref long sourceGpuBytes,
		out int totalVertices,
		out int totalIndices,
		out int totalTriangles,
		out double minimumY)
	{
		long vertices = 0;
		long indices = 0;
		minimumY = double.PositiveInfinity;
		Mesh[] prepared = new Mesh[originals.Count];

		for (int meshIndex = 0; meshIndex < originals.Count; meshIndex++)
		{
			Mesh source = originals[meshIndex];
			MeshData data = source.Data;
			ValidateMesh(source);
			minimumY = Math.Min(minimumY, GetMinimumY(data));
			vertices = checked(vertices + data.VertexCount);
			indices = checked(indices + data.IndexCount);

			if (!preparedCache.TryGetValue(source.Id, out Mesh? preparedMesh))
			{
				preparedMesh = PrepareWheatMesh(source);
				preparedCache.Add(source.Id, preparedMesh);
			}
			prepared[meshIndex] = preparedMesh;

			if (measured.Add(preparedMesh.Id))
			{
				MeshData preparedData = preparedMesh.Data;
				sourceCpuBytes = checked(sourceCpuBytes +
					(long)preparedData.VertexCount * sizeof(double) *
					(preparedData.HasUVs ? 8L : 6L) +
					(long)preparedData.IndexCount * sizeof(uint));
				sourceGpuBytes = checked(sourceGpuBytes +
					(long)preparedData.VertexCount * sizeof(float) * 8L +
					(long)preparedData.IndexCount * sizeof(uint));
			}
		}

		if (vertices <= 0 || vertices > int.MaxValue || indices <= 0 || indices > int.MaxValue || !double.IsFinite(minimumY))
			throw new ArgumentOutOfRangeException(nameof(originals), "The combined wheat source mesh exceeds the supported range.");

		totalVertices = (int)vertices;
		totalIndices = (int)indices;
		totalTriangles = checked(totalIndices / 3);
		return prepared;
	}

	private static Mesh PrepareWheatMesh(Mesh source)
	{
		MeshData data = source.Data;
		DVector3[] encodedNormals = new DVector3[data.VertexCount];
		for (int i = 0; i < data.VertexCount; i++)
		{
			DVector3 normal = data.Normals[i];
			double inverseLength = 1.0 / Math.Sqrt(
				normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
			double heightWeight = Math.Clamp(data.Positions[i].Y + 0.5, 0.0, 1.0);
			double encodedScale = 1.0 + heightWeight;
			encodedNormals[i] = new DVector3(
				normal.X * inverseLength * encodedScale,
				normal.Y * inverseLength * encodedScale,
				normal.Z * inverseLength * encodedScale);
		}

		// Only the normal stream is derived. Position/index/UV arrays remain shared with the source.
		return new Mesh(
			$"{source.Name}_WheatInstance",
			new MeshData(data.Positions, data.Indices, encodedNormals, data.UVs));
	}

	private static void ValidateMesh(Mesh mesh)
	{
		MeshData data = mesh.Data;
		if (!data.HasNormals || data.VertexCount <= 0 || data.Positions.Length != data.VertexCount || data.Normals.Length != data.VertexCount)
			throw new ArgumentException($"Wheat mesh '{mesh.Name}' has invalid positions or normals.", nameof(mesh));
		if (data.IndexCount <= 0 || data.IndexCount % 3 != 0)
			throw new ArgumentException($"Wheat mesh '{mesh.Name}' has an invalid index count.", nameof(mesh));
		if (data.HasUVs && data.UVs.Length != data.VertexCount)
			throw new ArgumentException($"Wheat mesh '{mesh.Name}' has an invalid UV array.", nameof(mesh));

		for (int i = 0; i < data.VertexCount; i++)
		{
			DVector3 position = data.Positions[i];
			DVector3 normal = data.Normals[i];
			if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z) ||
				!double.IsFinite(normal.X) || !double.IsFinite(normal.Y) || !double.IsFinite(normal.Z))
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains non-finite vertex data.", nameof(mesh));
			if (normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z <= 1e-20)
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains a zero-length normal.", nameof(mesh));
			if (data.HasUVs && (!double.IsFinite(data.UVs[i].X) || !double.IsFinite(data.UVs[i].Y)))
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains a non-finite UV.", nameof(mesh));
		}

		for (int i = 0; i < data.IndexCount; i++)
		{
			if (data.Indices[i] >= data.VertexCount)
				throw new ArgumentException($"Wheat mesh '{mesh.Name}' contains an invalid index.", nameof(mesh));
		}
	}

	private static double GetMinimumY(MeshData data)
	{
		double minimum = double.PositiveInfinity;
		for (int i = 0; i < data.VertexCount; i++)
			minimum = Math.Min(minimum, data.Positions[i].Y);
		return minimum;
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

	// -------------------------------------------------------------------------
	// Settings validation and internal data
	// -------------------------------------------------------------------------

	private static void ValidateSettings(WheatFieldSettings settings)
	{
		ValidateFinite(settings.CenterX, nameof(settings.CenterX));
		ValidateFinite(settings.CenterZ, nameof(settings.CenterZ));
		ValidatePositiveFinite(settings.Spacing, nameof(settings.Spacing));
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

		ValidatePositiveFinite(settings.StreamingUpdateDistance, nameof(settings.StreamingUpdateDistance));
		ValidatePositiveFinite(settings.LodUpdateDistance, nameof(settings.LodUpdateDistance));
		if (settings.MaximumPlantAddsPerFrame < 1 || settings.MaximumPlantAddsPerFrame > 100_000)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumPlantAddsPerFrame));
		if (settings.MaximumPlantCount < 1 || settings.MaximumPlantCount > HardMaximumPlantCount)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumPlantCount));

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

	private sealed class LodDefinition
	{
		public string Name { get; }
		public double StartDistance { get; }
		public double Density { get; }
		public Mesh[] Meshes { get; }
		public Material Material { get; }
		public int VerticesPerPlant { get; }
		public int IndicesPerPlant { get; }
		public int TrianglesPerPlant { get; }
		public double MinimumModelY { get; }
		public MultiMeshBatch[] Batches { get; set; } = [];

		public LodDefinition(
			string name,
			double startDistance,
			double density,
			Mesh[] meshes,
			Material material,
			int verticesPerPlant,
			int indicesPerPlant,
			int trianglesPerPlant,
			double minimumModelY)
		{
			Name = name;
			StartDistance = startDistance;
			Density = density;
			Meshes = meshes;
			Material = material;
			VerticesPerPlant = verticesPerPlant;
			IndicesPerPlant = indicesPerPlant;
			TrianglesPerPlant = trianglesPerPlant;
			MinimumModelY = minimumModelY;
		}
	}

	private readonly record struct CellCoordinate(long X, long Z);
	private readonly record struct PlantRecord(int LodIndex, int InstanceIndex);
	private readonly record struct PlantSeed(
		CellCoordinate Cell,
		double WorldX,
		double WorldZ,
		double GroundY,
		float Scale,
		float YawRadians);

	private sealed class PlantSeedDistanceComparer : IComparer<PlantSeed>
	{
		private readonly double _centerX;
		private readonly double _centerZ;

		public PlantSeedDistanceComparer(double centerX, double centerZ)
		{
			_centerX = centerX;
			_centerZ = centerZ;
		}

		public int Compare(PlantSeed left, PlantSeed right)
		{
			double leftX = left.WorldX - _centerX;
			double leftZ = left.WorldZ - _centerZ;
			double rightX = right.WorldX - _centerX;
			double rightZ = right.WorldZ - _centerZ;
			return (leftX * leftX + leftZ * leftZ).CompareTo(rightX * rightX + rightZ * rightZ);
		}
	}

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
}