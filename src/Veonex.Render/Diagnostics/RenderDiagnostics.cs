
#if VEONEX_RENDER_DIAGNOSTICS
using System.Diagnostics;
using Veonex.Render.Diagnostics;
#endif

namespace Veonex.Render;

internal enum RenderDiagnosticStage
{
	FramePreparation,
	SceneCollection,
	TransparentSort,
	InstancePacking,
	UiPreparation,
	ShaderPreparation,
	DirectionalLightSearch,
	ShadowPreparation,
	BufferUpload,
	CommandRecording,
	SubmitCommands,
	SwapBuffers,
	Count
}

internal readonly struct RenderDiagnosticsFrame
{
	public int VisibleInstanceCount { get; init; }
	public int OpaqueInstanceCount { get; init; }
	public int TransparentInstanceCount { get; init; }
	public int ShadowInstanceCount { get; init; }

	public int OpaqueBatchCount { get; init; }
	public int TransparentBatchCount { get; init; }

	public int SkyDrawCalls { get; init; }
	public int ShadowDrawCalls { get; init; }
	public int OpaqueDrawCalls { get; init; }
	public int TransparentDrawCalls { get; init; }

	public int MeshCacheCount { get; init; }
	public int LiveMeshResourceCount { get; init; }
	public int LiveGpuMeshBufferCount { get; init; }
	public long EstimatedAllocatedGpuMeshBytes { get; init; }
	public int MeshBoundsCacheEntryCount { get; init; }
	public long MeshBoundsCacheReleaseCount { get; init; }
	public int PendingGpuDisposalCount { get; init; }
	public int PendingGpuBufferCount { get; init; }
	public long PendingGpuDisposalBytes { get; init; }
	public long MeshResourceAcquireCount { get; init; }
	public long MeshResourceReleaseCount { get; init; }
	public long MeshCacheHitCount { get; init; }
	public long MeshCacheMissCount { get; init; }

	public int MaterialCacheCount { get; init; }
	public int TextureCacheCount { get; init; }

	public int InstanceBufferCapacity { get; init; }
	public int ShadowInstanceBufferCapacity { get; init; }

	public bool OcclusionCullingUsed { get; init; }
	public bool ShadowsUsed { get; init; }
}

internal sealed class RenderDiagnostics
{
#if VEONEX_RENDER_DIAGNOSTICS
	private readonly double[] _stageDurations =
		new double[(int)RenderDiagnosticStage.Count];

	private long _frameStart;

	public RenderStatistics LastFrameStatistics { get; private set; }
#endif

	public void BeginFrame()
	{
#if VEONEX_RENDER_DIAGNOSTICS
		_frameStart = Stopwatch.GetTimestamp();

		Array.Clear(
			_stageDurations,
			0,
			_stageDurations.Length);
#endif
	}

	public Scope Measure(RenderDiagnosticStage stage)
	{
#if VEONEX_RENDER_DIAGNOSTICS
		return new Scope(
			this,
			stage,
			Stopwatch.GetTimestamp());
#else
		return default;
#endif
	}

	public void CompleteFrame(in RenderDiagnosticsFrame frame)
	{
#if VEONEX_RENDER_DIAGNOSTICS
		LastFrameStatistics = new RenderStatistics
		{
			RenderFrameCpuTimeMs =
				Stopwatch.GetElapsedTime(_frameStart).TotalMilliseconds,

			FramePreparationMs = GetDuration(
				RenderDiagnosticStage.FramePreparation),

			SceneCollectionMs = GetDuration(
				RenderDiagnosticStage.SceneCollection),

			TransparentSortMs = GetDuration(
				RenderDiagnosticStage.TransparentSort),

			InstancePackingMs = GetDuration(
				RenderDiagnosticStage.InstancePacking),

			UiPreparationMs = GetDuration(
				RenderDiagnosticStage.UiPreparation),

			ShaderPreparationMs = GetDuration(
				RenderDiagnosticStage.ShaderPreparation),

			DirectionalLightSearchMs = GetDuration(
				RenderDiagnosticStage.DirectionalLightSearch),

			ShadowPreparationMs = GetDuration(
				RenderDiagnosticStage.ShadowPreparation),

			BufferUploadMs = GetDuration(
				RenderDiagnosticStage.BufferUpload),

			CommandRecordingMs = GetDuration(
				RenderDiagnosticStage.CommandRecording),

			SubmitCommandsMs = GetDuration(
				RenderDiagnosticStage.SubmitCommands),

			SwapBuffersMs = GetDuration(
				RenderDiagnosticStage.SwapBuffers),

			VisibleInstanceCount = frame.VisibleInstanceCount,
			OpaqueInstanceCount = frame.OpaqueInstanceCount,
			TransparentInstanceCount = frame.TransparentInstanceCount,
			ShadowInstanceCount = frame.ShadowInstanceCount,

			OpaqueBatchCount = frame.OpaqueBatchCount,
			TransparentBatchCount = frame.TransparentBatchCount,

			SkyDrawCalls = frame.SkyDrawCalls,
			ShadowDrawCalls = frame.ShadowDrawCalls,
			OpaqueDrawCalls = frame.OpaqueDrawCalls,
			TransparentDrawCalls = frame.TransparentDrawCalls,

			MeshCacheCount = frame.MeshCacheCount,
			LiveMeshResourceCount = frame.LiveMeshResourceCount,
			LiveGpuMeshBufferCount = frame.LiveGpuMeshBufferCount,
			EstimatedAllocatedGpuMeshBytes = frame.EstimatedAllocatedGpuMeshBytes,
			MeshBoundsCacheEntryCount = frame.MeshBoundsCacheEntryCount,
			MeshBoundsCacheReleaseCount = frame.MeshBoundsCacheReleaseCount,
			PendingGpuDisposalCount = frame.PendingGpuDisposalCount,
			PendingGpuBufferCount = frame.PendingGpuBufferCount,
			PendingGpuDisposalBytes = frame.PendingGpuDisposalBytes,
			MeshResourceAcquireCount = frame.MeshResourceAcquireCount,
			MeshResourceReleaseCount = frame.MeshResourceReleaseCount,
			MeshCacheHitCount = frame.MeshCacheHitCount,
			MeshCacheMissCount = frame.MeshCacheMissCount,
			MaterialCacheCount = frame.MaterialCacheCount,
			TextureCacheCount = frame.TextureCacheCount,

			InstanceBufferCapacity = frame.InstanceBufferCapacity,
			ShadowInstanceBufferCapacity =
				frame.ShadowInstanceBufferCapacity,

			OcclusionCullingUsed = frame.OcclusionCullingUsed,
			ShadowsUsed = frame.ShadowsUsed
		};
#endif
	}

#if VEONEX_RENDER_DIAGNOSTICS
	private void EndMeasure(
		RenderDiagnosticStage stage,
		long startTimestamp)
	{
		_stageDurations[(int)stage] =
			Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
	}

	private double GetDuration(RenderDiagnosticStage stage) =>
		_stageDurations[(int)stage];
#endif

	internal readonly struct Scope : IDisposable
	{
#if VEONEX_RENDER_DIAGNOSTICS
		private readonly RenderDiagnostics? _owner;
		private readonly RenderDiagnosticStage _stage;
		private readonly long _startTimestamp;

		internal Scope(
			RenderDiagnostics owner,
			RenderDiagnosticStage stage,
			long startTimestamp)
		{
			_owner = owner;
			_stage = stage;
			_startTimestamp = startTimestamp;
		}
#endif

		public void Dispose()
		{
#if VEONEX_RENDER_DIAGNOSTICS
			_owner?.EndMeasure(_stage, _startTimestamp);
#endif
		}
	}
}