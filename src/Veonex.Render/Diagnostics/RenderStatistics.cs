#if VEONEX_RENDER_DIAGNOSTICS
namespace Veonex.Render.Diagnostics;

/// <summary>
/// Immutable-to-consumers snapshot of CPU-side rendering diagnostics for one completed frame.
/// Values are collected only when VEONEX_RENDER_DIAGNOSTICS is enabled at build time.
/// </summary>
public struct RenderStatistics
{
	/// <summary>Total CPU time spent inside RenderFrame, excluding the existing periodic Logger call.</summary>
	public double RenderFrameCpuTimeMs { get; internal set; }

	/// <summary>Camera setup, frustum setup, scene collection, transparent sorting and instance packing.</summary>
	public double FramePreparationMs { get; internal set; }

	/// <summary>Time spent collecting renderable entities and building visible batches.</summary>
	public double SceneCollectionMs { get; internal set; }

	/// <summary>Time spent sorting transparent instances and grouping them into batches.</summary>
	public double TransparentSortMs { get; internal set; }

	/// <summary>Time spent packing visible instance data into CPU upload arrays.</summary>
	public double InstancePackingMs { get; internal set; }

	public double UiPreparationMs { get; internal set; }
	public double ShaderPreparationMs { get; internal set; }
	public double DirectionalLightSearchMs { get; internal set; }
	public double ShadowPreparationMs { get; internal set; }
	public double BufferUploadMs { get; internal set; }
	public double CommandRecordingMs { get; internal set; }
	public double SubmitCommandsMs { get; internal set; }
	public double SwapBuffersMs { get; internal set; }

	public int VisibleInstanceCount { get; internal set; }
	public int OpaqueInstanceCount { get; internal set; }
	public int TransparentInstanceCount { get; internal set; }
	public int ShadowInstanceCount { get; internal set; }

	public int OpaqueBatchCount { get; internal set; }
	public int TransparentBatchCount { get; internal set; }

	public int SkyDrawCalls { get; internal set; }
	public int ShadowDrawCalls { get; internal set; }
	public int OpaqueDrawCalls { get; internal set; }
	public int TransparentDrawCalls { get; internal set; }

	public int MeshCacheCount { get; internal set; }
	public int LiveMeshResourceCount { get; internal set; }
	public int LiveGpuMeshBufferCount { get; internal set; }
	/// <summary>Sum of requested GPU buffer sizes; this is an allocation estimate.</summary>
	public long EstimatedAllocatedGpuMeshBytes { get; internal set; }
	public int MeshBoundsCacheEntryCount { get; internal set; }
	public long MeshBoundsCacheReleaseCount { get; internal set; }
	public int PendingGpuDisposalCount { get; internal set; }
	public int PendingGpuBufferCount { get; internal set; }
	/// <summary>Estimated bytes belonging to resources waiting for safe disposal.</summary>
	public long PendingGpuDisposalBytes { get; internal set; }
	public long MeshResourceAcquireCount { get; internal set; }
	public long MeshResourceReleaseCount { get; internal set; }
	public long MeshCacheHitCount { get; internal set; }
	public long MeshCacheMissCount { get; internal set; }
	public int MaterialCacheCount { get; internal set; }
	public int TextureCacheCount { get; internal set; }

	/// <summary>Allocated capacity in instances, not the number of instances uploaded this frame.</summary>
	public int InstanceBufferCapacity { get; internal set; }

	/// <summary>Allocated capacity in instances, not the number of instances uploaded this frame.</summary>
	public int ShadowInstanceBufferCapacity { get; internal set; }

	public bool OcclusionCullingUsed { get; internal set; }
	public bool ShadowsUsed { get; internal set; }
}
#endif
