using System.Collections.Concurrent;
using Veonex.Core;

namespace Veonex.Render;

/// <summary>
/// Owns renderer resources for meshes while at least one MeshRenderer references them.
/// Resources move to a pending state after the final release and are destroyed only
/// after the submission that last used them has completed.
/// </summary>
internal sealed class MeshResourceCache<TResource> : IDisposable
	where TResource : class, IDisposable
{
	private const int PendingResourceLimit = 16;
	private const long PendingByteLimit = 64L * 1024 * 1024;
	private const ulong PendingAgeLimitFrames = 120;

	private sealed class Entry
	{
		public Mesh Mesh { get; }
		public TResource Resource { get; }
		public ulong LastUsedSubmission { get; set; }
		public ulong RetiredAtFrame { get; set; }

		public Entry(Mesh mesh, TResource resource)
		{
			Mesh = mesh;
			Resource = resource;
		}
	}

	private readonly Func<Mesh, TResource> _resourceFactory;
	private readonly Func<TResource, long> _getEstimatedBytes;
	private readonly Func<TResource, int> _getBufferCount;

	private readonly Dictionary<Guid, Entry> _liveResources = [];
	private readonly Dictionary<Guid, Entry> _pendingResources = [];
	private readonly ConcurrentQueue<Mesh> _releasedMeshes = new();
	private readonly List<Guid> _iterationKeys = [];

	private bool _disposed;

	public int LiveMeshResourceCount => _liveResources.Count;
	public int LiveGpuMeshBufferCount { get; private set; }
	public long EstimatedAllocatedGpuMeshBytes { get; private set; }

	public int PendingGpuDisposalCount => _pendingResources.Count;
	public int PendingGpuBufferCount { get; private set; }
	public long PendingGpuDisposalBytes { get; private set; }

	public long ResourceAcquireCount { get; private set; }
	public long ResourceReleaseCount { get; private set; }
	public long CacheHitCount { get; private set; }
	public long CacheMissCount { get; private set; }

	public MeshResourceCache(
		Func<Mesh, TResource> resourceFactory,
		Func<TResource, long> getEstimatedBytes,
		Func<TResource, int> getBufferCount)
	{
		ArgumentNullException.ThrowIfNull(resourceFactory);
		ArgumentNullException.ThrowIfNull(getEstimatedBytes);
		ArgumentNullException.ThrowIfNull(getBufferCount);

		_resourceFactory = resourceFactory;
		_getEstimatedBytes = getEstimatedBytes;
		_getBufferCount = getBufferCount;
	}

	public TResource Acquire(Mesh mesh)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(mesh);

		if (mesh.ReferenceCount <= 0)
		{
			throw new InvalidOperationException(
				$"Mesh {mesh.Id} cannot be acquired without an active MeshRenderer reference.");
		}

		if (_liveResources.TryGetValue(mesh.Id, out Entry? liveEntry))
		{
			CacheHitCount++;
			return liveEntry.Resource;
		}

		if (_pendingResources.Remove(mesh.Id, out Entry? pendingEntry))
		{
			RemovePendingAccounting(pendingEntry);
			_liveResources.Add(mesh.Id, pendingEntry);
			AddLiveAccounting(pendingEntry);
			Subscribe(pendingEntry.Mesh);

			// The mesh may have lost its final reference after the initial check
			// but before this cache entry was subscribed again.
			if (mesh.ReferenceCount == 0)
				_releasedMeshes.Enqueue(mesh);

			ResourceAcquireCount++;
			CacheHitCount++;
			return pendingEntry.Resource;
		}

		CacheMissCount++;

		TResource resource = _resourceFactory(mesh);
		if (resource is null)
		{
			throw new InvalidOperationException(
				$"The resource factory returned null for mesh {mesh.Id}.");
		}

		var entry = new Entry(mesh, resource);
		bool addedToLive = false;
		bool liveAccountingAdded = false;
		bool subscribed = false;

		try
		{
			_liveResources.Add(mesh.Id, entry);
			addedToLive = true;

			AddLiveAccounting(entry);
			liveAccountingAdded = true;

			Subscribe(mesh);
			subscribed = true;

			// A release may race resource creation. Queue a second check after
			// subscribing so the zero-reference transition cannot be lost.
			if (mesh.ReferenceCount == 0)
				_releasedMeshes.Enqueue(mesh);
		}
		catch (Exception creationException)
		{
			if (subscribed)
				Unsubscribe(mesh);

			if (liveAccountingAdded)
				RemoveLiveAccounting(entry);

			if (addedToLive)
				_liveResources.Remove(mesh.Id);

			try
			{
				resource.Dispose();
			}
			catch (Exception disposalException)
			{
				throw new AggregateException(
					$"Mesh resource creation failed for mesh {mesh.Id}, and its partial resource could not be disposed.",
					creationException,
					disposalException);
			}

			throw;
		}

		ResourceAcquireCount++;
		return resource;
	}

	public void MarkUsed(Mesh mesh, ulong submissionSerial)
	{
		ArgumentNullException.ThrowIfNull(mesh);

		if (_liveResources.TryGetValue(mesh.Id, out Entry? entry) &&
			submissionSerial > entry.LastUsedSubmission)
		{
			entry.LastUsedSubmission = submissionSerial;
		}
	}

	/// <summary>
	/// Moves resources whose mesh lost its final renderer reference into the pending
	/// set. This method must run on the renderer thread; event callbacks only enqueue.
	/// </summary>
	public void ProcessPendingReleases(ulong currentFrame)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		while (_releasedMeshes.TryDequeue(out Mesh? mesh))
		{
			if (mesh is null || mesh.ReferenceCount != 0)
				continue;

			if (!_liveResources.Remove(mesh.Id, out Entry? entry))
				continue;

			Unsubscribe(mesh);
			RemoveLiveAccounting(entry);

			entry.RetiredAtFrame = currentFrame;
			_pendingResources.Add(mesh.Id, entry);
			AddPendingAccounting(entry);
		}
	}

	/// <summary>
	/// Restores resources that were reacquired and destroys resources whose final
	/// using submission has completed.
	/// </summary>
	public void RetireCompleted(ulong completedSubmissionSerial)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		_iterationKeys.Clear();

		foreach ((Guid id, Entry entry) in _pendingResources)
		{
			if (entry.Mesh.ReferenceCount > 0 ||
				entry.LastUsedSubmission <= completedSubmissionSerial)
			{
				_iterationKeys.Add(id);
			}
		}

		List<Exception>? disposalFailures = null;

		foreach (Guid id in _iterationKeys)
		{
			if (!_pendingResources.Remove(id, out Entry? entry))
				continue;

			RemovePendingAccounting(entry);

			if (entry.Mesh.ReferenceCount > 0)
			{
				_liveResources.Add(id, entry);
				AddLiveAccounting(entry);
				Subscribe(entry.Mesh);

				// The final renderer may release the mesh between the reference
				// check above and subscription restoration.
				if (entry.Mesh.ReferenceCount == 0)
					_releasedMeshes.Enqueue(entry.Mesh);

				ResourceAcquireCount++;
				continue;
			}

			try
			{
				entry.Resource.Dispose();
				ResourceReleaseCount++;
			}
			catch (Exception exception)
			{
				(disposalFailures ??= []).Add(exception);
			}
		}

		if (disposalFailures is { Count: 1 })
			throw disposalFailures[0];

		if (disposalFailures is { Count: > 1 })
		{
			throw new AggregateException(
				"One or more retired mesh GPU resources failed to dispose.",
				disposalFailures);
		}
	}

	public bool ShouldWaitForPendingResources(ulong currentFrame)
	{
		if (_pendingResources.Count == 0)
			return false;

		if (_pendingResources.Count >= PendingResourceLimit ||
			PendingGpuDisposalBytes >= PendingByteLimit)
		{
			return true;
		}

		foreach (Entry entry in _pendingResources.Values)
		{
			if (currentFrame >= entry.RetiredAtFrame &&
				currentFrame - entry.RetiredAtFrame >= PendingAgeLimitFrames)
			{
				return true;
			}
		}

		return false;
	}

	public ulong RequiredSubmissionSerial
	{
		get
		{
			ulong requiredSerial = 0;

			foreach (Entry entry in _pendingResources.Values)
			{
				if (entry.Mesh.ReferenceCount == 0 &&
					entry.LastUsedSubmission > requiredSerial)
				{
					requiredSerial = entry.LastUsedSubmission;
				}
			}

			return requiredSerial;
		}
	}

	public void Dispose()
	{
		if (_disposed)
			return;

		_disposed = true;

		List<Exception>? failures = null;

		foreach (Entry entry in _liveResources.Values)
		{
			Unsubscribe(entry.Mesh);
			TryDispose(entry.Resource, ref failures);
		}

		foreach (Entry entry in _pendingResources.Values)
		{
			Unsubscribe(entry.Mesh);
			TryDispose(entry.Resource, ref failures);
		}

		_liveResources.Clear();
		_pendingResources.Clear();
		_releasedMeshes.Clear();
		_iterationKeys.Clear();

		LiveGpuMeshBufferCount = 0;
		EstimatedAllocatedGpuMeshBytes = 0;
		PendingGpuBufferCount = 0;
		PendingGpuDisposalBytes = 0;

		if (failures is { Count: 1 })
			throw failures[0];

		if (failures is { Count: > 1 })
		{
			throw new AggregateException(
				"One or more mesh GPU resources failed to dispose.",
				failures);
		}
	}

	private void OnMeshLastReferenceReleased(Mesh mesh) =>
		_releasedMeshes.Enqueue(mesh);

	private void Subscribe(Mesh mesh) =>
		mesh.LastReferenceReleased += OnMeshLastReferenceReleased;

	private void Unsubscribe(Mesh mesh) =>
		mesh.LastReferenceReleased -= OnMeshLastReferenceReleased;

	private void AddLiveAccounting(Entry entry)
	{
		int bufferCount = _getBufferCount(entry.Resource);
		long estimatedBytes = _getEstimatedBytes(entry.Resource);

		if (bufferCount < 0 || estimatedBytes < 0)
		{
			throw new InvalidOperationException(
				"Mesh resource diagnostics cannot contain negative counts or byte estimates.");
		}

		int nextBufferCount = checked(LiveGpuMeshBufferCount + bufferCount);
		long nextEstimatedBytes = checked(EstimatedAllocatedGpuMeshBytes + estimatedBytes);

		LiveGpuMeshBufferCount = nextBufferCount;
		EstimatedAllocatedGpuMeshBytes = nextEstimatedBytes;
	}

	private void RemoveLiveAccounting(Entry entry)
	{
		LiveGpuMeshBufferCount -= _getBufferCount(entry.Resource);
		EstimatedAllocatedGpuMeshBytes -= _getEstimatedBytes(entry.Resource);
	}

	private void AddPendingAccounting(Entry entry)
	{
		int bufferCount = _getBufferCount(entry.Resource);
		long estimatedBytes = _getEstimatedBytes(entry.Resource);

		if (bufferCount < 0 || estimatedBytes < 0)
		{
			throw new InvalidOperationException(
				"Mesh resource diagnostics cannot contain negative counts or byte estimates.");
		}

		int nextBufferCount = checked(PendingGpuBufferCount + bufferCount);
		long nextEstimatedBytes = checked(PendingGpuDisposalBytes + estimatedBytes);

		PendingGpuBufferCount = nextBufferCount;
		PendingGpuDisposalBytes = nextEstimatedBytes;
	}

	private void RemovePendingAccounting(Entry entry)
	{
		PendingGpuBufferCount -= _getBufferCount(entry.Resource);
		PendingGpuDisposalBytes -= _getEstimatedBytes(entry.Resource);
	}

	private static void TryDispose(
		TResource resource,
		ref List<Exception>? failures)
	{
		try
		{
			resource.Dispose();
		}
		catch (Exception exception)
		{
			(failures ??= []).Add(exception);
		}
	}
}
