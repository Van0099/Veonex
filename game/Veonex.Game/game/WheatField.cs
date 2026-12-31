using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.ExceptionServices;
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

	/// <summary>
	/// Maximum estimated CPU memory reserved by background generation and completed
	/// results waiting for the scene thread. Committed plant/far-cover geometry is
	/// reported separately and is not included in this temporary build budget.
	/// </summary>
	public long MaximumBackgroundBuildBytes { get; init; } = 256L * 1024L * 1024L;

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
public sealed class WheatField : IDisposable, IAsyncDisposable
{
	private const int HardMaximumLodCount = 8;
	private const int HardMaximumFarCoverVertexCount = 1_048_576;
	private const int HardMaximumPlantCount = 1_000_000;
	private const int EstimatedInstanceGpuBytes = 112;
	private const int EstimatedInstanceCpuBytes = 40;
	private const long EstimatedPlantSeedBytes = 48;
	private const long EstimatedArrayOverheadBytes = 64;
	private const long EstimatedBuildObjectOverheadBytes = 4_096;


	private readonly Scene _scene;
	private readonly Terrain _terrain;
	private readonly WheatFieldSettings _settings;
	private readonly LodDefinition[] _lods;
	private readonly WheatPlacement _placement;
	private readonly MultiMeshRenderer _multiMeshRenderer;
	private readonly Entity _fieldEntity;
	private readonly Material? _farMaterial;
	private readonly string _entityPrefix;
	private readonly int _farResolution;
	private readonly int[] _lodPlantCounts;
	private readonly Dictionary<WheatCellCoordinate, PlantRecord> _plants = new();
	private readonly List<WheatCellCoordinate> _removeScratch = new(1_024);
	private readonly object _disposeSync = new();

	private double _lodCenterX;
	private double _lodCenterZ;
	private bool _hasLodCenter;

	private double _coverageCenterX;
	private double _coverageCenterZ;
	private bool _hasCoverageCenter;

	private double _pruneCenterX;
	private double _pruneCenterZ;
	private bool _hasPruneCenter;

	private Task<WheatPlantSeed[]?>? _plantBuildTask;
	private CancellationTokenSource? _plantBuildCancellation;
	private BuildMemoryReservation? _plantBuildReservation;
	private double _plantBuildCenterX;
	private double _plantBuildCenterZ;
	private WheatPlantSeed[]? _pendingPlantSeeds;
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
	private BuildMemoryReservation? _farCoverBuildReservation;
	private long _farCoverBuildCenterX;
	private long _farCoverBuildCenterZ;

	private bool _disposed;
	private Task? _disposeTask;

	private long _reservedBuildBytes;
	private long _inFlightBuildBytes;
	private long _pendingBuildBytes;
	private long _pendingReleaseBuildBytes;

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

	/// <summary>Number of worker tasks whose result has not yet been consumed by the scene thread.</summary>
	public int ActiveBuildCount =>
		(_plantBuildTask is null ? 0 : 1) + (_farCoverBuildTask is null ? 0 : 1);

	/// <summary>Number of build jobs still holding an in-flight or pending-release reservation.</summary>
	public int InFlightBuildCount => ActiveBuildCount;

	/// <summary>Budget reserved for work accepted but not yet started.</summary>
	public long ReservedBuildBytes => _reservedBuildBytes;

	/// <summary>Estimated temporary CPU bytes retained by worker tasks until their results are consumed.</summary>
	public long InFlightBuildBytes => _inFlightBuildBytes;

	/// <summary>Estimated CPU bytes held by completed results awaiting scene-thread commit.</summary>
	public long PendingBuildBytes => _pendingBuildBytes;

	/// <summary>Estimated CPU bytes retained by cancelled workers until they finish.</summary>
	public long PendingReleaseBuildBytes => _pendingReleaseBuildBytes;

	/// <summary>Configured upper bound for temporary background-build memory.</summary>
	public long MaximumBackgroundBuildBytes => _settings.MaximumBackgroundBuildBytes;

	/// <summary>Total temporary build memory currently charged against the configured budget.</summary>
	public long AccountedBuildBytes => checked(
		_reservedBuildBytes + _inFlightBuildBytes + _pendingBuildBytes + _pendingReleaseBuildBytes);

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
		WheatPlacementLod[] placementLods = new WheatPlacementLod[_lods.Length];
		for (int i = 0; i < _lods.Length; i++)
			placementLods[i] = new WheatPlacementLod(_lods[i].StartDistance, _lods[i].Density);
		_placement = new WheatPlacement(_settings, placementLods);
		_sourceCpuBytes = sourceCpuBytes;
		_sourceGpuBytes = sourceGpuBytes;

		SourceMeshCount = _lods[0].Meshes.Length;
		VerticesPerPlant = _lods[0].VerticesPerPlant;
		TrianglesPerPlant = _lods[0].TrianglesPerPlant;
		_lodPlantCounts = new int[_lods.Length];
		_farResolution = _settings.FarCoverResolution > 0
			? _settings.FarCoverResolution
			: terrain.Resolution;
		ValidateBuildMemorySettings();
		_plants.EnsureCapacity(_settings.MaximumPlantCount);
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

		CancelObsoletePlantBuild(targetPosition.X, targetPosition.Z);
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

	private void CancelObsoletePlantBuild(double targetX, double targetZ)
	{
		if (_plantBuildTask is null && _pendingPlantSeeds is null)
			return;

		double dx = targetX - _plantBuildCenterX;
		double dz = targetZ - _plantBuildCenterZ;
		double threshold = _settings.StreamingUpdateDistance;
		if (dx * dx + dz * dz < threshold * threshold)
			return;

		if (_plantBuildTask is not null && _plantBuildCancellation is not null)
			CancelWorker(_plantBuildCancellation, _plantBuildReservation);
		if (_pendingPlantSeeds is not null)
			DiscardPendingPlantSeeds();
	}

	/// <summary>
	/// Stops new work, cancels and awaits every worker, then releases scene-owned
	/// entities. Call from the scene-owning thread. The synchronous scene cleanup
	/// is performed before the first asynchronous wait so no worker can commit to
	/// the Scene and no continuation needs to mutate it from another thread.
	/// </summary>
	public ValueTask DisposeAsync()
	{
		lock (_disposeSync)
		{
			Task disposeTask = _disposeTask ??= DisposeAsyncCore();
			return new ValueTask(disposeTask);
		}
	}

	/// <summary>
	/// Synchronously completes the same shutdown contract and keeps the caller on
	/// the Scene-owning thread for subsequent resource teardown. This blocks until
	/// all background workers have stopped.
	/// </summary>
	public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

	private async Task DisposeAsyncCore()
	{
		if (_disposed)
			return;

		_disposed = true;

		Task<WheatPlantSeed[]?>? plantTask = _plantBuildTask;
		CancellationTokenSource? plantCancellation = _plantBuildCancellation;
		BuildMemoryReservation? plantReservation = _plantBuildReservation;

		Task<FarCoverBuildResult?>? farCoverTask = _farCoverBuildTask;
		CancellationTokenSource? farCoverCancellation = _farCoverBuildCancellation;
		BuildMemoryReservation? farCoverReservation = _farCoverBuildReservation;

		List<Exception> failures = [];
		TryCancelWorker(plantCancellation, plantReservation, failures);
		TryCancelWorker(farCoverCancellation, farCoverReservation, failures);
		try
		{
			DiscardPendingPlantSeeds();
		}
		catch (Exception exception)
		{
			failures.Add(exception);
		}

		TryRemoveEntity(_farCoverEntity, failures);
		_farCoverEntity = null;
		TryRemoveEntity(_fieldEntity, failures);

		_plants.Clear();
		Array.Clear(_lodPlantCounts, 0, _lodPlantCounts.Length);
		_removeScratch.Clear();
		_farCoverVertexCount = 0;
		_farCoverTriangleCount = 0;
		_farCoverCpuBytes = 0;
		_farCoverGpuBytes = 0;

		List<Task> workers = [];
		if (plantTask is not null)
			workers.Add(plantTask);
		if (farCoverTask is not null)
			workers.Add(farCoverTask);

		if (workers.Count > 0)
		{
			try
			{
				await Task.WhenAll(workers).ConfigureAwait(false);
			}
			catch
			{
				// Every worker is observed below so multiple failures are not lost.
			}
		}

		CollectWorkerFailure(plantTask, failures);
		CollectWorkerFailure(farCoverTask, failures);

		TryReleaseBuildReservation(plantReservation, failures);
		TryReleaseBuildReservation(farCoverReservation, failures);
		TryDisposeCancellation(plantCancellation, failures);
		TryDisposeCancellation(farCoverCancellation, failures);

		_plantBuildTask = null;
		_plantBuildCancellation = null;
		_plantBuildReservation = null;
		_farCoverBuildTask = null;
		_farCoverBuildCancellation = null;
		_farCoverBuildReservation = null;
		_pendingPlantSeeds = null;
		_pendingPlantSeedIndex = 0;

		if (AccountedBuildBytes != 0)
		{
			failures.Add(new InvalidOperationException(
				$"WheatField shutdown left {AccountedBuildBytes} bytes charged to the background-build budget."));
		}

		if (failures.Count == 1)
			ExceptionDispatchInfo.Capture(failures[0]).Throw();
		if (failures.Count > 1)
			throw new AggregateException("WheatField shutdown encountered multiple failures.", failures);
	}

	private void TryCancelWorker(
		CancellationTokenSource? cancellation,
		BuildMemoryReservation? reservation,
		List<Exception> failures)
	{
		try
		{
			CancelWorker(cancellation, reservation);
		}
		catch (Exception exception)
		{
			failures.Add(exception);
		}
	}

	private void TryReleaseBuildReservation(
		BuildMemoryReservation? reservation,
		List<Exception> failures)
	{
		try
		{
			ReleaseBuildReservation(reservation);
		}
		catch (Exception exception)
		{
			failures.Add(exception);
		}
	}

	private static void TryDisposeCancellation(
		CancellationTokenSource? cancellation,
		List<Exception> failures)
	{
		try
		{
			cancellation?.Dispose();
		}
		catch (Exception exception)
		{
			failures.Add(exception);
		}
	}

	private void TryRemoveEntity(Entity? entity, List<Exception> failures)
	{
		if (entity is null)
			return;

		try
		{
			_scene.Remove(entity);
		}
		catch (Exception exception)
		{
			failures.Add(exception);
		}
	}

	private static void CollectWorkerFailure(Task? task, List<Exception> failures)
	{
		if (task?.IsFaulted != true || task.Exception is not AggregateException aggregate)
			return;

		failures.AddRange(aggregate.Flatten().InnerExceptions);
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
		long reservationBytes = EstimatePlantBuildReservationBytes();
		if (!TryReserveBuildMemory(reservationBytes, "plant placement", out BuildMemoryReservation reservation))
			return;

		CancellationTokenSource? cancellation = null;

		try
		{
			cancellation = new CancellationTokenSource();
			CancellationToken cancellationToken = cancellation.Token;
			_plantBuildCancellation = cancellation;
			_plantBuildReservation = reservation;
			_plantBuildCenterX = centerX;
			_plantBuildCenterZ = centerZ;
			MoveBuildReservation(reservation, BuildMemoryState.InFlight, reservation.Bytes);

			// The token is observed by the worker. It is deliberately not passed to Task.Run,
			// so cancellation completes through the same result path as a normal build.
			int maximumCandidateCount = checked((int)EstimatePlantCandidateUpperBound());
			_plantBuildTask = Task.Run(() => WheatSeedGenerator.Build(
				_terrain,
				_placement,
				centerX,
				centerZ,
				oldCenterX,
				oldCenterZ,
				hasOldCoverage,
				_settings.LoadDistance,
				Math.Min(_settings.MaximumPlantCount, 32_768),
				maximumCandidateCount,
				cancellationToken));
		}
		catch
		{
			_plantBuildTask = null;
			_plantBuildCancellation = null;
			_plantBuildReservation = null;
			cancellation?.Dispose();
			ReleaseBuildReservation(reservation);
			throw;
		}
	}

	private void ProcessPlantBuild()
	{
		Task<WheatPlantSeed[]?>? task = _plantBuildTask;
		if (task is null || !task.IsCompleted)
			return;

		CancellationTokenSource cancellation = _plantBuildCancellation!;
		BuildMemoryReservation reservation = _plantBuildReservation!;
		_plantBuildTask = null;
		_plantBuildCancellation = null;
		_plantBuildReservation = null;

		WheatPlantSeed[]? result = null;
		bool cancellationRequested = cancellation.IsCancellationRequested;
		try
		{
			if (!task.IsCanceled)
				result = task.GetAwaiter().GetResult();
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			result = null;
		}
		catch (Exception exception)
		{
			ReleaseBuildReservation(reservation);
			throw new InvalidOperationException(
				$"Wheat instance streaming build around ({_plantBuildCenterX:F1}, {_plantBuildCenterZ:F1}) failed.",
				exception);
		}
		finally
		{
			cancellation.Dispose();
		}

		if (result is null || cancellationRequested)
		{
			result = null;
			ReleaseBuildReservation(reservation);
			return;
		}

		long pendingBytes = EstimatePlantSeedsBytes(result.Length);
		try
		{
			MoveBuildReservation(reservation, BuildMemoryState.PendingCommit, pendingBytes);
		}
		catch
		{
			result = null;
			ReleaseBuildReservation(reservation);
			throw;
		}
		_plantBuildReservation = reservation;

		_pendingPlantSeeds = result;
		_pendingPlantSeedIndex = 0;
	}

	private void CommitPendingPlantSeeds(double targetX, double targetZ)
	{
		WheatPlantSeed[]? seeds = _pendingPlantSeeds;
		if (seeds is null)
			return;

		try
		{
			int processed = 0;
			while (_pendingPlantSeedIndex < seeds.Length && processed < _settings.MaximumPlantAddsPerFrame)
			{
				WheatPlantSeed seed = seeds[_pendingPlantSeedIndex];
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

				if (!_placement.TryGetLod(seed.Cell.X, seed.Cell.Z, seed.WorldX, seed.WorldZ, _lodCenterX, _lodCenterZ, out int lodIndex))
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
			ReleaseBuildReservation(_plantBuildReservation);
			_plantBuildReservation = null;
		}
		catch
		{
			DiscardPendingPlantSeeds();
			throw;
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
			foreach (WheatCellCoordinate cell in _plants.Keys)
				_removeScratch.Add(cell);

			for (int i = 0; i < _removeScratch.Count; i++)
				ReevaluatePlant(_removeScratch[i], targetX, targetZ);

			CancelWorker(_plantBuildCancellation, _plantBuildReservation);
			DiscardPendingPlantSeeds();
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
		Action<WheatCellCoordinate> visitor)
	{
		if (outerRadius <= 0.0 || innerRadius > outerRadius)
			return;

		double outerSquared = outerRadius * outerRadius;
		double innerSquared = innerRadius * innerRadius;
		double jitterBound = _placement.Jitter * _placement.Spacing * 0.5;
		long minX = _placement.MinimumCellIndex(centerX - outerRadius, jitterBound, _settings.CenterX) - 1;
		long maxX = _placement.MaximumCellIndex(centerX + outerRadius, jitterBound, _settings.CenterX) + 1;

		for (long cellX = minX; cellX <= maxX; cellX++)
		{
			double worldX = _placement.GetCellWorldX(cellX);
			double dx = worldX - centerX;
			double dxSquared = dx * dx;
			if (dxSquared > outerSquared)
				continue;

			double outerHalf = Math.Sqrt(Math.Max(0.0, outerSquared - dxSquared));
			long minZ = _placement.MinimumCellIndex(centerZ - outerHalf, jitterBound, _settings.CenterZ) - 1;
			long maxZ = _placement.MaximumCellIndex(centerZ + outerHalf, jitterBound, _settings.CenterZ) + 1;
			long certainInnerMin = 1;
			long certainInnerMax = 0;

			if (innerRadius > 0.0 && dxSquared < innerSquared)
			{
				double innerHalf = Math.Sqrt(innerSquared - dxSquared);
				certainInnerMin = _placement.MinimumCellIndex(centerZ - innerHalf + jitterBound, 0.0, _settings.CenterZ);
				certainInnerMax = _placement.MaximumCellIndex(centerZ + innerHalf - jitterBound, 0.0, _settings.CenterZ);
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
		Action<WheatCellCoordinate> visitor)
	{
		if (minZ > maxZ)
			return;

		for (long cellZ = minZ; cellZ <= maxZ; cellZ++)
		{
			double worldZ = _placement.GetCellWorldZ(cellZ);
			double dx = worldX - centerX;
			double dz = worldZ - centerZ;
			double distanceSquared = dx * dx + dz * dz;
			if (distanceSquared < innerSquared || distanceSquared > outerSquared)
				continue;

			visitor(new WheatCellCoordinate(cellX, cellZ));
		}
	}

	private void ReevaluatePlant(WheatCellCoordinate cell, double centerX, double centerZ)
	{
		_placement.GetCellWorldPosition(cell, out double worldX, out double worldZ);
		bool hasCurrent = _plants.TryGetValue(cell, out PlantRecord current);
		if (!_placement.TryGetLod(cell.X, cell.Z, worldX, worldZ, centerX, centerZ, out int desiredLod))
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

		double scale = _placement.GetScale(cell.X, cell.Z);
		double yaw = _placement.GetYawRadians(cell.X, cell.Z);
		double groundY = _terrain.GetHeight(worldX, worldZ);
		AddPlant(new WheatPlantSeed(cell, worldX, worldZ, groundY, (float)scale, (float)yaw), desiredLod);
	}

	private void MovePlant(WheatCellCoordinate cell, PlantRecord current, int destinationLod)
	{
		LodDefinition oldLod = _lods[current.LodIndex];
		MultiMeshInstance oldInstance = oldLod.Batches[0].Instances[current.InstanceIndex];
		float scale = oldInstance.Scale.Y;
		double groundY = oldInstance.Position.Y + oldLod.MinimumModelY * scale;
		_placement.GetCellWorldPosition(cell, out double worldX, out double worldZ);
		WheatPlantSeed seed = new(cell, worldX, worldZ, groundY, scale, 0f);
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

		foreach (WheatCellCoordinate cell in _plants.Keys)
		{
			_placement.GetCellWorldPosition(cell, out double worldX, out double worldZ);
			double dx = worldX - targetX;
			double dz = worldZ - targetZ;
			if (dx * dx + dz * dz > unloadSquared)
				_removeScratch.Add(cell);
		}

		for (int i = 0; i < _removeScratch.Count; i++)
			RemovePlant(_removeScratch[i]);
	}

	private void AddPlant(WheatPlantSeed seed, int lodIndex)
	{
		AddPlant(seed, lodIndex, Quaternion.CreateFromAxisAngle(Vector3.UnitY, seed.YawRadians), new Vector3(seed.Scale));
	}

	private void AddPlant(
		WheatPlantSeed seed,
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

	private void RemovePlant(WheatCellCoordinate cell)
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

		WheatCellCoordinate movedCell = _placement.GetCellCoordinate(movedInstance.Position.X, movedInstance.Position.Z);
		if (!_plants.TryGetValue(movedCell, out PlantRecord movedRecord) || movedRecord.LodIndex != record.LodIndex)
			throw new InvalidOperationException("MultiMesh swap-back could not resolve the displaced wheat instance.");

		_plants[movedCell] = movedRecord with { InstanceIndex = record.InstanceIndex };
	}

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

	private void ValidateBuildMemorySettings()
	{
		long plantReservation = EstimatePlantBuildReservationBytes();
		if (plantReservation > _settings.MaximumBackgroundBuildBytes)
		{
			throw new ArgumentOutOfRangeException(
				nameof(_settings.MaximumBackgroundBuildBytes),
				$"The plant build requires an estimated reservation of {plantReservation:N0} bytes, " +
				$"but MaximumBackgroundBuildBytes is {_settings.MaximumBackgroundBuildBytes:N0}.");
		}

		if (_settings.EnableFarCover)
		{
			long farCoverReservation = EstimateFarCoverBuildReservationBytes();
			if (farCoverReservation > _settings.MaximumBackgroundBuildBytes)
			{
				throw new ArgumentOutOfRangeException(
					nameof(_settings.MaximumBackgroundBuildBytes),
					$"The far-cover build requires an estimated reservation of {farCoverReservation:N0} bytes, " +
					$"but MaximumBackgroundBuildBytes is {_settings.MaximumBackgroundBuildBytes:N0}.");
			}
		}
	}

	private long EstimatePlantBuildReservationBytes()
	{
		long maximumCandidateCount = EstimatePlantCandidateUpperBound();
		long initialCapacity = Math.Min(_settings.MaximumPlantCount, 32_768);
		long maximumListCapacity = initialCapacity;
		while (maximumListCapacity < maximumCandidateCount)
			maximumListCapacity = checked(maximumListCapacity * 2L);
		if (maximumListCapacity > int.MaxValue)
		{
			throw new ArgumentOutOfRangeException(
				nameof(_settings.LoadDistance),
				$"The plant build may require a list capacity of {maximumListCapacity:N0}, which exceeds the supported array length.");
		}

		long previousListCapacity = maximumListCapacity > initialCapacity
			? maximumListCapacity / 2
			: 0;

		// List<T> can temporarily retain both arrays while growing. ToArray then
		// allocates a second array while the final List<T> backing array is alive.
		long growthPeakEntries = checked(maximumListCapacity + previousListCapacity);
		long resultCopyPeakEntries = checked(maximumListCapacity + maximumCandidateCount);
		long peakEntries = Math.Max(growthPeakEntries, resultCopyPeakEntries);

		return checked(
			peakEntries * EstimatedPlantSeedBytes +
			2L * EstimatedArrayOverheadBytes + EstimatedBuildObjectOverheadBytes);
	}

	private long EstimatePlantCandidateUpperBound()
	{
		// Each accepted jittered point is within LoadDistance of the build center.
		// Its unjittered lattice point is therefore within an additional
		// Jitter * Spacing / sqrt(2). A spacing-sized cell around each lattice
		// point fits inside a further Spacing / sqrt(2) expansion. The expanded
		// circle area bounds the number of lattice points without scanning them.
		double expandedRadius = _settings.LoadDistance +
			(1.0 + _settings.Jitter) * _settings.Spacing / Math.Sqrt(2.0);
		double spacingSquared = _settings.Spacing * _settings.Spacing;
		double candidateCount = Math.PI * expandedRadius * expandedRadius / spacingSquared;
		if (!double.IsFinite(candidateCount) || candidateCount > int.MaxValue - 16.0)
		{
			throw new ArgumentOutOfRangeException(
				nameof(_settings.LoadDistance),
				"The configured plant coverage is too large for a single managed seed array.");
		}

		// Small fixed margin covers lattice points on the expanded-circle boundary
		// and floating-point rounding in the geometric upper bound.
		return checked((long)Math.Ceiling(candidateCount) + 16L);
	}

	private long EstimateFarCoverBuildReservationBytes()
	{
		long segmentsPerSide = checked(_terrain.RenderDistance * 2L + 1L);
		long cellsPerEdge = checked(segmentsPerSide * _farResolution);
		long vertexSide = checked(cellsPerEdge + 1L);
		long vertexCount = checked(vertexSide * vertexSide);
		if (vertexCount > HardMaximumFarCoverVertexCount)
		{
			throw new ArgumentOutOfRangeException(
				nameof(_settings.FarCoverResolution),
				$"The far-cover build requires {vertexCount:N0} vertices. " +
				$"The hard limit is {HardMaximumFarCoverVertexCount:N0}.");
		}

		long maximumIndexCount = checked(cellsPerEdge * cellsPerEdge * 6L);
		long paddedSide = checked(cellsPerEdge + 3L);
		long paddedHeightCount = checked(paddedSide * paddedSide);

		// Output arrays: positions, normals, UVs and a worst-case full index grid.
		// The padded height array remains live while those output arrays are built.
		return checked(
			vertexCount * (sizeof(double) * 8L) +
			maximumIndexCount * sizeof(uint) +
			paddedHeightCount * sizeof(double) +
			EstimatedBuildObjectOverheadBytes);
	}

	private bool TryReserveBuildMemory(
		long bytes,
		string description,
		out BuildMemoryReservation reservation)
	{
		if (bytes <= 0)
			throw new ArgumentOutOfRangeException(nameof(bytes));

		if (bytes > _settings.MaximumBackgroundBuildBytes)
		{
			throw new InvalidOperationException(
				$"The {description} build requires {bytes:N0} estimated CPU bytes, exceeding " +
				$"MaximumBackgroundBuildBytes ({_settings.MaximumBackgroundBuildBytes:N0}).");
		}

		long accounted = AccountedBuildBytes;
		if (accounted > _settings.MaximumBackgroundBuildBytes - bytes)
		{
			reservation = null!;
			return false;
		}

		reservation = new BuildMemoryReservation(bytes);
		_reservedBuildBytes = checked(_reservedBuildBytes + bytes);
		return true;
	}

	private void MoveBuildReservation(
		BuildMemoryReservation reservation,
		BuildMemoryState destination,
		long bytes)
	{
		ArgumentNullException.ThrowIfNull(reservation);
		if (reservation.State == BuildMemoryState.Released)
			throw new InvalidOperationException("A released build-memory reservation cannot be moved.");
		if (bytes < 0 || bytes > reservation.Bytes)
		{
			throw new InvalidOperationException(
				$"A build result requires {bytes:N0} bytes, exceeding its {reservation.Bytes:N0}-byte reservation.");
		}

		AdjustBuildMemoryCounter(reservation.State, -reservation.Bytes);
		reservation.Bytes = bytes;
		reservation.State = destination;
		AdjustBuildMemoryCounter(destination, bytes);
	}

	private void ReleaseBuildReservation(BuildMemoryReservation? reservation)
	{
		if (reservation is null || reservation.State == BuildMemoryState.Released)
			return;

		AdjustBuildMemoryCounter(reservation.State, -reservation.Bytes);
		reservation.Bytes = 0;
		reservation.State = BuildMemoryState.Released;
	}

	private void AdjustBuildMemoryCounter(BuildMemoryState state, long delta)
	{
		switch (state)
		{
			case BuildMemoryState.Reserved:
				_reservedBuildBytes = checked(_reservedBuildBytes + delta);
				if (_reservedBuildBytes < 0)
					throw new InvalidOperationException("The Reserved build-memory counter became negative.");
				break;
			case BuildMemoryState.InFlight:
				_inFlightBuildBytes = checked(_inFlightBuildBytes + delta);
				if (_inFlightBuildBytes < 0)
					throw new InvalidOperationException("The InFlight build-memory counter became negative.");
				break;
			case BuildMemoryState.PendingCommit:
				_pendingBuildBytes = checked(_pendingBuildBytes + delta);
				if (_pendingBuildBytes < 0)
					throw new InvalidOperationException("The PendingCommit build-memory counter became negative.");
				break;
			case BuildMemoryState.PendingRelease:
				_pendingReleaseBuildBytes = checked(_pendingReleaseBuildBytes + delta);
				if (_pendingReleaseBuildBytes < 0)
					throw new InvalidOperationException("The PendingRelease build-memory counter became negative.");
				break;
			default:
				throw new InvalidOperationException("Released reservations do not have a memory counter.");
		}
	}

	private void CancelWorker(
		CancellationTokenSource? cancellation,
		BuildMemoryReservation? reservation)
	{
		if (cancellation is null)
			return;

		if (!cancellation.IsCancellationRequested)
			cancellation.Cancel();

		if (reservation is { State: BuildMemoryState.InFlight })
			MoveBuildReservation(reservation, BuildMemoryState.PendingRelease, reservation.Bytes);
	}

	private void DiscardPendingPlantSeeds()
	{
		_pendingPlantSeeds = null;
		_pendingPlantSeedIndex = 0;

		if (_plantBuildReservation is { State: BuildMemoryState.PendingCommit } reservation)
		{
			ReleaseBuildReservation(reservation);
			_plantBuildReservation = null;
		}
	}

	private static long EstimatePlantSeedsBytes(int count) => checked(
		EstimatedArrayOverheadBytes + (long)count * EstimatedPlantSeedBytes);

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
				CancelWorker(_farCoverBuildCancellation, _farCoverBuildReservation);
			return;
		}

		if (_hasFarCover && centerX == _farCoverCenterX && centerZ == _farCoverCenterZ)
			return;

		StartFarCoverBuild(centerX, centerZ);
	}

	private void StartFarCoverBuild(long centerX, long centerZ)
	{
		long reservationBytes = EstimateFarCoverBuildReservationBytes();
		if (!TryReserveBuildMemory(reservationBytes, "far-cover mesh", out BuildMemoryReservation reservation))
			return;

		CancellationTokenSource? cancellation = null;

		try
		{
			cancellation = new CancellationTokenSource();
			CancellationToken cancellationToken = cancellation.Token;
			_farCoverBuildCenterX = centerX;
			_farCoverBuildCenterZ = centerZ;
			_farCoverBuildCancellation = cancellation;
			_farCoverBuildReservation = reservation;
			MoveBuildReservation(reservation, BuildMemoryState.InFlight, reservation.Bytes);

			_farCoverBuildTask = Task.Run(
				() => BuildFarCoverData(centerX, centerZ, cancellationToken));
		}
		catch
		{
			_farCoverBuildTask = null;
			_farCoverBuildCancellation = null;
			_farCoverBuildReservation = null;
			cancellation?.Dispose();
			ReleaseBuildReservation(reservation);
			throw;
		}
	}

	private void ProcessFarCoverBuild(DVector3 targetPosition, long targetCenterX, long targetCenterZ)
	{
		Task<FarCoverBuildResult?>? task = _farCoverBuildTask;
		if (task is null || !task.IsCompleted)
			return;

		CancellationTokenSource cancellation = _farCoverBuildCancellation!;
		BuildMemoryReservation reservation = _farCoverBuildReservation!;
		_farCoverBuildTask = null;
		_farCoverBuildCancellation = null;
		_farCoverBuildReservation = null;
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
			ReleaseBuildReservation(reservation);
			throw new InvalidOperationException(
				$"Asynchronous far-cover build ({_farCoverBuildCenterX}, {_farCoverBuildCenterZ}) failed.",
				exception);
		}
		finally
		{
			cancellation.Dispose();
		}

		if (canceled || result is null ||
			result.CenterX != targetCenterX || result.CenterZ != targetCenterZ)
		{
			ReleaseBuildReservation(reservation);
			return;
		}

		try
		{
			MoveBuildReservation(reservation, BuildMemoryState.PendingCommit, result.CpuBytes);
			CommitFarCoverBuild(result);
		}
		finally
		{
			ReleaseBuildReservation(reservation);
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
			encodedNormals[i] = WheatVertexEncoding.EncodeNormal(normal, data.Positions[i].Y);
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
		if (settings.MaximumBackgroundBuildBytes < 1)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumBackgroundBuildBytes));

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

	private enum BuildMemoryState : byte
	{
		Reserved,
		InFlight,
		PendingCommit,
		PendingRelease,
		Released
	}

	private sealed class BuildMemoryReservation
	{
		public long Bytes { get; set; }
		public BuildMemoryState State { get; set; }

		public BuildMemoryReservation(long bytes)
		{
			Bytes = bytes;
			State = BuildMemoryState.Reserved;
		}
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

	private readonly record struct PlantRecord(int LodIndex, int InstanceIndex);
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