using Veonex.Game;
using Veonex.Render;
#if VEONEX_RENDER_DIAGNOSTICS
using Veonex.Render.Diagnostics;
#endif

/// <summary>
/// Optional performance diagnostics for the sandbox.
/// The public surface remains available even when
/// VEONEX_RENDER_DIAGNOSTICS is not defined.
/// </summary>
internal sealed class Diagnostics
{
#if VEONEX_RENDER_DIAGNOSTICS
	private readonly PerformanceSession _session;
#endif

	public bool IsEnabled
	{
		get
		{
#if VEONEX_RENDER_DIAGNOSTICS
			return true;
#else
			return false;
#endif
		}
	}

	public Diagnostics(
		WindowParameters parameters,
		Terrain terrain,
		WheatField wheatField)
	{
#if VEONEX_RENDER_DIAGNOSTICS
		_session = new PerformanceSession(parameters, terrain, wheatField);
#endif
	}

	public bool TryFormatOverlay(
		RenderBackend renderer,
		out string content)
	{
#if VEONEX_RENDER_DIAGNOSTICS
		content = _session.FormatOverlay(renderer.LastFrameStatistics);
		return true;
#else
		content = string.Empty;
		return false;
#endif
	}

	public void Record(RenderBackend renderer)
	{
#if VEONEX_RENDER_DIAGNOSTICS
		_session.Record(renderer.LastFrameStatistics);
#endif
	}

	public void Save()
	{
#if VEONEX_RENDER_DIAGNOSTICS
		_session.Save();
#endif
	}

#if VEONEX_RENDER_DIAGNOSTICS
	private sealed class PerformanceSession
	{
		private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
		{
			WriteIndented = true,
			PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
		};

		private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
		private readonly System.Diagnostics.Stopwatch _stopwatch =
			System.Diagnostics.Stopwatch.StartNew();

		private readonly int _requestedWidth;
		private readonly int _requestedHeight;
		private readonly bool _vSync;
		private readonly bool _fullscreen;
		private readonly Terrain _terrain;
		private readonly WheatField _wheatField;

		private int _terrainVisualChunkCount;
		private int _terrainCollisionChunkCount;
		private int _maximumTerrainVisualChunkCount;
		private int _maximumTerrainCollisionChunkCount;

		private int _wheatPlantCount;
		private int _wheatRenderObjectCount;
		private int _wheatLoadedChunkCount;

		private int[] _wheatLodPlantCounts = [];

		private long _wheatTriangles;
		private long _wheatCpuBytes;
		private long _wheatGpuBytes;
		private long _wheatReservedBuildBytes;
		private long _wheatInFlightBuildBytes;
		private long _wheatPendingBuildBytes;
		private long _wheatPendingReleaseBuildBytes;
		private long _wheatAccountedBuildBytes;
		private int _wheatInFlightBuildCount;
		private long _maximumWheatCpuBytes;
		private long _maximumWheatReservedBuildBytes;
		private long _maximumWheatInFlightBuildBytes;
		private long _maximumWheatPendingBuildBytes;
		private long _maximumWheatPendingReleaseBuildBytes;
		private long _maximumWheatAccountedBuildBytes;
		private int _maximumWheatInFlightBuildCount;

		private bool _wheatHasFarCover;

		private long _frameCount;

		private double _renderFrameCpuTimeSumMs;
		private double _renderFrameCpuTimeMinMs = double.PositiveInfinity;
		private double _renderFrameCpuTimeMaxMs;

		private double _framePreparationSumMs;
		private double _sceneCollectionSumMs;
		private double _transparentSortSumMs;
		private double _instancePackingSumMs;
		private double _uiPreparationSumMs;
		private double _shaderPreparationSumMs;
		private double _directionalLightSearchSumMs;
		private double _shadowPreparationSumMs;
		private double _bufferUploadSumMs;
		private double _commandRecordingSumMs;
		private double _submitCommandsSumMs;
		private double _swapBuffersSumMs;

		private long _visibleInstanceSum;
		private long _opaqueInstanceSum;
		private long _transparentInstanceSum;
		private long _shadowInstanceSum;

		private long _drawCallSum;
		private long _shadowDrawCallSum;
		private long _opaqueDrawCallSum;
		private long _transparentDrawCallSum;

		private long _opaqueBatchSum;
		private long _transparentBatchSum;

		private int _maximumVisibleInstanceCount;
		private int _maximumDrawCallCount;
		private int _maximumMeshCacheCount;
		private int _maximumLiveMeshResourceCount;
		private int _maximumLiveGpuMeshBufferCount;
		private long _maximumEstimatedGpuMeshBytes;
		private int _maximumMeshBoundsCacheEntryCount;
		private int _maximumPendingGpuDisposalCount;
		private int _maximumPendingGpuBufferCount;
		private long _maximumPendingGpuDisposalBytes;
		private int _maximumMaterialCacheCount;
		private int _maximumTextureCacheCount;

		private RenderStatistics _lastFrame;
		private bool _hasFrame;
		private bool _saved;

		public PerformanceSession(
			WindowParameters parameters,
			Terrain terrain,
			WheatField wheatField)
		{
			_requestedWidth = parameters.Width;
			_requestedHeight = parameters.Height;
			_vSync = parameters.VSync;
			_fullscreen = parameters.Fullscreen;
			_terrain = terrain;
			_wheatField = wheatField;
		}

		public void Record(RenderStatistics statistics)
		{
			_terrainVisualChunkCount = _terrain.LoadedVisualChunkCount;
			_terrainCollisionChunkCount = _terrain.LoadedChunkCount;
			_maximumTerrainVisualChunkCount = Math.Max(
				_maximumTerrainVisualChunkCount,
				_terrainVisualChunkCount);
			_maximumTerrainCollisionChunkCount = Math.Max(
				_maximumTerrainCollisionChunkCount,
				_terrainCollisionChunkCount);

			_wheatPlantCount = _wheatField.PlantCount;
			_wheatRenderObjectCount = _wheatField.RenderObjectCount;
			_wheatLoadedChunkCount = _wheatField.LoadedChunkCount;

			_wheatLodPlantCounts =
				_wheatField.LodPlantCounts.ToArray();

			_wheatTriangles =
				_wheatField.EstimatedTotalTriangles;

			_wheatCpuBytes = _wheatField.EstimatedCpuGeometryBytes;
			_wheatGpuBytes = _wheatField.EstimatedGpuGeometryBytes;
			_maximumWheatCpuBytes = Math.Max(_maximumWheatCpuBytes, _wheatCpuBytes);

			_wheatReservedBuildBytes = _wheatField.ReservedBuildBytes;
			_wheatInFlightBuildBytes = _wheatField.InFlightBuildBytes;
			_wheatPendingBuildBytes = _wheatField.PendingBuildBytes;
			_wheatPendingReleaseBuildBytes = _wheatField.PendingReleaseBuildBytes;
			_wheatAccountedBuildBytes = _wheatField.AccountedBuildBytes;
			_wheatInFlightBuildCount = _wheatField.InFlightBuildCount;

			_maximumWheatReservedBuildBytes = Math.Max(
				_maximumWheatReservedBuildBytes,
				_wheatReservedBuildBytes);
			_maximumWheatInFlightBuildBytes = Math.Max(
				_maximumWheatInFlightBuildBytes,
				_wheatInFlightBuildBytes);
			_maximumWheatPendingBuildBytes = Math.Max(
				_maximumWheatPendingBuildBytes,
				_wheatPendingBuildBytes);
			_maximumWheatPendingReleaseBuildBytes = Math.Max(
				_maximumWheatPendingReleaseBuildBytes,
				_wheatPendingReleaseBuildBytes);
			_maximumWheatAccountedBuildBytes = Math.Max(
				_maximumWheatAccountedBuildBytes,
				_wheatAccountedBuildBytes);
			_maximumWheatInFlightBuildCount = Math.Max(
				_maximumWheatInFlightBuildCount,
				_wheatInFlightBuildCount);

			_wheatHasFarCover =
				_wheatField.HasFarCover;

			_frameCount++;
			_lastFrame = statistics;
			_hasFrame = true;

			_renderFrameCpuTimeSumMs += statistics.RenderFrameCpuTimeMs;
			_renderFrameCpuTimeMinMs = Math.Min(
				_renderFrameCpuTimeMinMs,
				statistics.RenderFrameCpuTimeMs);
			_renderFrameCpuTimeMaxMs = Math.Max(
				_renderFrameCpuTimeMaxMs,
				statistics.RenderFrameCpuTimeMs);

			_framePreparationSumMs += statistics.FramePreparationMs;
			_sceneCollectionSumMs += statistics.SceneCollectionMs;
			_transparentSortSumMs += statistics.TransparentSortMs;
			_instancePackingSumMs += statistics.InstancePackingMs;
			_uiPreparationSumMs += statistics.UiPreparationMs;
			_shaderPreparationSumMs += statistics.ShaderPreparationMs;
			_directionalLightSearchSumMs += statistics.DirectionalLightSearchMs;
			_shadowPreparationSumMs += statistics.ShadowPreparationMs;
			_bufferUploadSumMs += statistics.BufferUploadMs;
			_commandRecordingSumMs += statistics.CommandRecordingMs;
			_submitCommandsSumMs += statistics.SubmitCommandsMs;
			_swapBuffersSumMs += statistics.SwapBuffersMs;

			_visibleInstanceSum += statistics.VisibleInstanceCount;
			_opaqueInstanceSum += statistics.OpaqueInstanceCount;
			_transparentInstanceSum += statistics.TransparentInstanceCount;
			_shadowInstanceSum += statistics.ShadowInstanceCount;

			int drawCallCount =
				statistics.SkyDrawCalls +
				statistics.ShadowDrawCalls +
				statistics.OpaqueDrawCalls +
				statistics.TransparentDrawCalls;

			_drawCallSum += drawCallCount;
			_shadowDrawCallSum += statistics.ShadowDrawCalls;
			_opaqueDrawCallSum += statistics.OpaqueDrawCalls;
			_transparentDrawCallSum += statistics.TransparentDrawCalls;

			_opaqueBatchSum += statistics.OpaqueBatchCount;
			_transparentBatchSum += statistics.TransparentBatchCount;

			_maximumVisibleInstanceCount = Math.Max(
				_maximumVisibleInstanceCount,
				statistics.VisibleInstanceCount);
			_maximumDrawCallCount = Math.Max(
				_maximumDrawCallCount,
				drawCallCount);
			_maximumMeshCacheCount = Math.Max(
				_maximumMeshCacheCount,
				statistics.MeshCacheCount);
			_maximumLiveMeshResourceCount = Math.Max(
				_maximumLiveMeshResourceCount,
				statistics.LiveMeshResourceCount);
			_maximumLiveGpuMeshBufferCount = Math.Max(
				_maximumLiveGpuMeshBufferCount,
				statistics.LiveGpuMeshBufferCount);
			_maximumEstimatedGpuMeshBytes = Math.Max(
				_maximumEstimatedGpuMeshBytes,
				statistics.EstimatedAllocatedGpuMeshBytes);
			_maximumMeshBoundsCacheEntryCount = Math.Max(
				_maximumMeshBoundsCacheEntryCount,
				statistics.MeshBoundsCacheEntryCount);
			_maximumPendingGpuDisposalCount = Math.Max(
				_maximumPendingGpuDisposalCount,
				statistics.PendingGpuDisposalCount);
			_maximumPendingGpuBufferCount = Math.Max(
				_maximumPendingGpuBufferCount,
				statistics.PendingGpuBufferCount);
			_maximumPendingGpuDisposalBytes = Math.Max(
				_maximumPendingGpuDisposalBytes,
				statistics.PendingGpuDisposalBytes);
			_maximumMaterialCacheCount = Math.Max(
				_maximumMaterialCacheCount,
				statistics.MaterialCacheCount);
			_maximumTextureCacheCount = Math.Max(
				_maximumTextureCacheCount,
				statistics.TextureCacheCount);
		}

		public string FormatOverlay(RenderStatistics statistics)
		{
			return
				$"Terrain: visual {_terrainVisualChunkCount}, collision {_terrainCollisionChunkCount} " +
				$"(visual span {_terrain.VisualChunkSegmentSpan})\n" +
				$"CPU Frame: {statistics.RenderFrameCpuTimeMs:F2} ms | " +
				$"Prepare: {statistics.FramePreparationMs:F2} ms | " +
				$"Scene: {statistics.SceneCollectionMs:F2} ms | " +
				$"Upload: {statistics.BufferUploadMs:F2} ms | " +
				$"Record: {statistics.CommandRecordingMs:F2} ms\n" +
				$"Draws: {statistics.SkyDrawCalls + statistics.ShadowDrawCalls + statistics.OpaqueDrawCalls + statistics.TransparentDrawCalls} | " +
				$"Batches: {statistics.OpaqueBatchCount + statistics.TransparentBatchCount} | " +
				$"Instances: {statistics.VisibleInstanceCount} | " +
				$"Shadows: {(statistics.ShadowsUsed ? "On" : "Off")} | " +
				$"Hi-Z: {(statistics.OcclusionCullingUsed ? "On" : "Off")}\n" +
				$"Mesh GPU: live {statistics.LiveMeshResourceCount}, {statistics.LiveGpuMeshBufferCount} buffers, " +
				$"~{statistics.EstimatedAllocatedGpuMeshBytes / (1024.0 * 1024.0):F1} MiB | " +
				$"pending {statistics.PendingGpuDisposalCount}, " +
				$"~{statistics.PendingGpuDisposalBytes / (1024.0 * 1024.0):F1} MiB\n" +
				$"Mesh lifetime: acquire {statistics.MeshResourceAcquireCount}, " +
				$"release {statistics.MeshResourceReleaseCount} | " +
				$"bounds {statistics.MeshBoundsCacheEntryCount} (released {statistics.MeshBoundsCacheReleaseCount}) | " +
				$"cache hit/miss {statistics.MeshCacheHitCount}/{statistics.MeshCacheMissCount}";
		}

		public void Save()
		{
			if (_saved)
				return;

			_saved = true;
			_stopwatch.Stop();

			if (!_hasFrame || _frameCount == 0)
				return;

			double durationSeconds = _stopwatch.Elapsed.TotalSeconds;
			double averageRenderFrameCpuTimeMs = Average(_renderFrameCpuTimeSumMs);

			DateTimeOffset endedAt = DateTimeOffset.Now;

			var report = new
			{
				schemaVersion = 2,
				session = new
				{
					startedAt = _startedAt,
					endedAt,
					durationSeconds
				},
				environment = new
				{
					graphicsApi = "Vulkan",
					requestedResolution = $"{_requestedWidth}x{_requestedHeight}",
					vSync = _vSync,
					fullscreen = _fullscreen,

					terrainVisualChunkCount = _terrainVisualChunkCount,
					terrainCollisionChunkCount = _terrainCollisionChunkCount,
					terrainVisualChunkSegmentSpan = _terrain.VisualChunkSegmentSpan,

					wheatPlantCount = _wheatPlantCount,
					wheatRenderObjectCount = _wheatRenderObjectCount,
					wheatLoadedChunkCount = _wheatLoadedChunkCount,
					wheatLodPlantCounts = _wheatLodPlantCounts,

					wheatHasFarCover = _wheatHasFarCover,

					wheatEstimatedTotalTriangles = _wheatTriangles,
					wheatEstimatedCpuGeometryBytes = _wheatCpuBytes,
					wheatEstimatedGpuGeometryBytes = _wheatGpuBytes,
					wheatMaximumBackgroundBuildBytes = _wheatField.MaximumBackgroundBuildBytes,
					wheatReservedBuildBytes = _wheatReservedBuildBytes,
					wheatInFlightBuildCount = _wheatInFlightBuildCount,
					wheatInFlightBuildBytes = _wheatInFlightBuildBytes,
					wheatPendingBuildBytes = _wheatPendingBuildBytes,
					wheatPendingReleaseBuildBytes = _wheatPendingReleaseBuildBytes,
					wheatAccountedBuildBytes = _wheatAccountedBuildBytes
				},
				summary = new
				{
					frameCount = _frameCount,
					averageRendererFps = durationSeconds > 0.0
						? _frameCount / durationSeconds
						: 0.0,
					averageRenderFrameCpuTimeMs,
					minimumRenderFrameCpuTimeMs = _renderFrameCpuTimeMinMs,
					maximumRenderFrameCpuTimeMs = _renderFrameCpuTimeMaxMs
				},
				averageCpuTimingsMs = new
				{
					framePreparation = Average(_framePreparationSumMs),
					sceneCollection = Average(_sceneCollectionSumMs),
					transparentSort = Average(_transparentSortSumMs),
					instancePacking = Average(_instancePackingSumMs),
					uiPreparation = Average(_uiPreparationSumMs),
					shaderPreparation = Average(_shaderPreparationSumMs),
					directionalLightSearch = Average(_directionalLightSearchSumMs),
					shadowPreparation = Average(_shadowPreparationSumMs),
					bufferUpload = Average(_bufferUploadSumMs),
					commandRecording = Average(_commandRecordingSumMs),
					submitCommands = Average(_submitCommandsSumMs),
					swapBuffers = Average(_swapBuffersSumMs)
				},
				averageRendering = new
				{
					drawCalls = Average(_drawCallSum),
					shadowDrawCalls = Average(_shadowDrawCallSum),
					opaqueDrawCalls = Average(_opaqueDrawCallSum),
					transparentDrawCalls = Average(_transparentDrawCallSum),
					opaqueBatches = Average(_opaqueBatchSum),
					transparentBatches = Average(_transparentBatchSum),
					visibleInstances = Average(_visibleInstanceSum),
					opaqueInstances = Average(_opaqueInstanceSum),
					transparentInstances = Average(_transparentInstanceSum),
					shadowInstances = Average(_shadowInstanceSum)
				},
				observedMaximums = new
				{
					terrainVisualChunks = _maximumTerrainVisualChunkCount,
					terrainCollisionChunks = _maximumTerrainCollisionChunkCount,
					visibleInstances = _maximumVisibleInstanceCount,
					drawCalls = _maximumDrawCallCount,
					meshCacheEntries = _maximumMeshCacheCount,
					liveMeshResources = _maximumLiveMeshResourceCount,
					liveGpuMeshBuffers = _maximumLiveGpuMeshBufferCount,
					estimatedAllocatedGpuMeshBytes = _maximumEstimatedGpuMeshBytes,
					meshBoundsCacheEntries = _maximumMeshBoundsCacheEntryCount,
					pendingGpuDisposals = _maximumPendingGpuDisposalCount,
					pendingGpuBuffers = _maximumPendingGpuBufferCount,
					pendingGpuDisposalBytes = _maximumPendingGpuDisposalBytes,
					materialCacheEntries = _maximumMaterialCacheCount,
					textureCacheEntries = _maximumTextureCacheCount,
					wheatEstimatedCpuGeometryBytes = _maximumWheatCpuBytes,
					wheatReservedBuildBytes = _maximumWheatReservedBuildBytes,
					wheatInFlightBuildCount = _maximumWheatInFlightBuildCount,
					wheatInFlightBuildBytes = _maximumWheatInFlightBuildBytes,
					wheatPendingBuildBytes = _maximumWheatPendingBuildBytes,
					wheatPendingReleaseBuildBytes = _maximumWheatPendingReleaseBuildBytes,
					wheatAccountedBuildBytes = _maximumWheatAccountedBuildBytes
				},
				lastFrame = new
				{
					_lastFrame.RenderFrameCpuTimeMs,
					_lastFrame.FramePreparationMs,
					_lastFrame.SceneCollectionMs,
					_lastFrame.TransparentSortMs,
					_lastFrame.InstancePackingMs,
					_lastFrame.UiPreparationMs,
					_lastFrame.ShaderPreparationMs,
					_lastFrame.DirectionalLightSearchMs,
					_lastFrame.ShadowPreparationMs,
					_lastFrame.BufferUploadMs,
					_lastFrame.CommandRecordingMs,
					_lastFrame.SubmitCommandsMs,
					_lastFrame.SwapBuffersMs,
					_lastFrame.VisibleInstanceCount,
					_lastFrame.OpaqueInstanceCount,
					_lastFrame.TransparentInstanceCount,
					_lastFrame.ShadowInstanceCount,
					_lastFrame.OpaqueBatchCount,
					_lastFrame.TransparentBatchCount,
					_lastFrame.SkyDrawCalls,
					_lastFrame.ShadowDrawCalls,
					_lastFrame.OpaqueDrawCalls,
					_lastFrame.TransparentDrawCalls,
					_lastFrame.MeshCacheCount,
					_lastFrame.LiveMeshResourceCount,
					_lastFrame.LiveGpuMeshBufferCount,
					_lastFrame.EstimatedAllocatedGpuMeshBytes,
					_lastFrame.MeshBoundsCacheEntryCount,
					_lastFrame.MeshBoundsCacheReleaseCount,
					_lastFrame.PendingGpuDisposalCount,
					_lastFrame.PendingGpuBufferCount,
					_lastFrame.PendingGpuDisposalBytes,
					_lastFrame.MeshResourceAcquireCount,
					_lastFrame.MeshResourceReleaseCount,
					_lastFrame.MeshCacheHitCount,
					_lastFrame.MeshCacheMissCount,
					_lastFrame.MaterialCacheCount,
					_lastFrame.TextureCacheCount,
					_lastFrame.InstanceBufferCapacity,
					_lastFrame.ShadowInstanceBufferCapacity,
					_lastFrame.OcclusionCullingUsed,
					_lastFrame.ShadowsUsed
				},
				notes = new[]
				{
					"All timings are CPU-side measurements.",
					"SubmitCommands and SwapBuffers measure CPU call duration, not GPU execution time.",
					"Estimated GPU mesh bytes are the sum of requested buffer sizes, not physical driver memory usage.",
					"Pending GPU disposal metrics include resources awaiting completion of their last using submission.",
					"Wheat committed CPU geometry and transient build-memory reservations are reported separately; both are conservative CPU-side estimates.",
					"FramePreparation includes SceneCollection, TransparentSort and InstancePacking; these breakdown values must not be added to FramePreparation.",
					"Renderer FPS is calculated from recorded RenderFrame calls over the diagnostics session duration."
				}
			};

			string outputDirectory = Path.Combine(
				Environment.CurrentDirectory,
				"Logs",
				"Performance");

			Directory.CreateDirectory(outputDirectory);

			string fileName =
				$"Veonex_Performance_{_startedAt:yyyy-MM-dd_HH-mm-ss}.json";

			string outputPath = Path.Combine(
				outputDirectory,
				fileName);

			string json = System.Text.Json.JsonSerializer.Serialize(
				report,
				JsonOptions);

			File.WriteAllText(outputPath, json);

			Console.WriteLine(
				$"Performance session saved: {Path.GetFullPath(outputPath)} " +
				$"({_frameCount} frames, {averageRenderFrameCpuTimeMs:F2} ms average RenderFrame CPU time).");
		}

		private double Average(double sum) =>
			_frameCount > 0
				? sum / _frameCount
				: 0.0;

		private double Average(long sum) =>
			_frameCount > 0
				? (double)sum / _frameCount
				: 0.0;
	}
#endif
}
