using System.Numerics;

namespace Veonex.Core;

/// <summary>
/// Temporary high-throughput renderer module for entities that own many instances
/// of a small set of meshes. Instances are stored as local transforms and are
/// collected by Veonex.Render into its existing instanced draw batches.
/// </summary>
public sealed class MultiMeshRenderer : Module
{
	private readonly List<MultiMeshBatch> _batches = [];
	private readonly Dictionary<BatchKey, MultiMeshBatch> _lookup = [];
	private bool _visible = true;
	private bool _castShadows = true;

	/// <summary>Whether this module contributes instances to scene collection.</summary>
	public bool Visible
	{
		get
		{
			ThrowIfRemoved();
			return _visible;
		}
		set
		{
			ThrowIfRemoved();
			_visible = value;
		}
	}

	/// <summary>Whether instances in this module are included in directional shadow caster collection.</summary>
	public bool CastShadows
	{
		get
		{
			ThrowIfRemoved();
			return _castShadows;
		}
		set
		{
			ThrowIfRemoved();
			_castShadows = value;
		}
	}

	/// <summary>Number of mesh/material batches owned by this module.</summary>
	public int BatchCount
	{
		get
		{
			ThrowIfRemoved();
			return _batches.Count;
		}
	}

	/// <summary>Total number of instances across all batches.</summary>
	public int InstanceCount
	{
		get
		{
			ThrowIfRemoved();

			int total = 0;
			for (int i = 0; i < _batches.Count; i++)
				total = checked(total + _batches[i].Count);

			return total;
		}
	}

	/// <summary>
	/// Returns an existing batch for the mesh/material pair, or creates one.
	/// Use <see cref="CreateBatch"/> when two independent instance lists are
	/// intentionally required for the same mesh/material pair (for example,
	/// two LOD bands that are merged later by the scene collector).
	/// </summary>
	public MultiMeshBatch GetOrCreateBatch(
		Mesh mesh,
		Material material,
		int initialCapacity = 4)
	{
		ThrowIfRemoved();
		ArgumentNullException.ThrowIfNull(mesh);
		ArgumentNullException.ThrowIfNull(material);

		BatchKey key = new(mesh.Id, material.Id);
		if (_lookup.TryGetValue(key, out MultiMeshBatch? existing))
			return existing;

		MultiMeshBatch batch = CreateBatchCore(mesh, material, initialCapacity);
		try
		{
			_lookup.Add(key, batch);
			return batch;
		}
		catch
		{
			_batches.Remove(batch);
			batch.Dispose();
			throw;
		}
	}

	/// <summary>
	/// Creates an independent batch. Duplicate mesh/material pairs are allowed.
	/// </summary>
	public MultiMeshBatch CreateBatch(
		Mesh mesh,
		Material material,
		int initialCapacity = 4)
	{
		ThrowIfRemoved();
		ArgumentNullException.ThrowIfNull(mesh);
		ArgumentNullException.ThrowIfNull(material);

		return CreateBatchCore(mesh, material, initialCapacity);
	}

	public MultiMeshBatch GetBatch(int index)
	{
		ThrowIfRemoved();
		return _batches[index];
	}

	/// <summary>Removes and releases a batch owned by this module.</summary>
	public bool RemoveBatch(MultiMeshBatch batch)
	{
		ThrowIfRemoved();
		ArgumentNullException.ThrowIfNull(batch);

		int index = _batches.IndexOf(batch);
		if (index < 0)
			return false;

		_batches.RemoveAt(index);

		BatchKey key = new(batch.Mesh.Id, batch.Material.Id);
		if (_lookup.TryGetValue(key, out MultiMeshBatch? indexed) &&
			ReferenceEquals(indexed, batch))
		{
			_lookup.Remove(key);
			for (int i = 0; i < _batches.Count; i++)
			{
				MultiMeshBatch candidate = _batches[i];
				if (candidate.Mesh.Id != key.MeshId || candidate.Material.Id != key.MaterialId)
					continue;

				_lookup.Add(key, candidate);
				break;
			}
		}

		batch.Dispose();
		return true;
	}

	/// <summary>Removes all batches and releases their mesh references.</summary>
	public void Clear()
	{
		ThrowIfRemoved();

		for (int i = 0; i < _batches.Count; i++)
			_batches[i].Dispose();

		_batches.Clear();
		_lookup.Clear();
	}

	public override void OnAdded()
	{
		if (!Entity.Has<Transform>())
		{
			throw new InvalidOperationException(
				"MultiMeshRenderer requires Transform module.");
		}
	}

	public override void OnRemoved()
	{
		for (int i = 0; i < _batches.Count; i++)
			_batches[i].Dispose();

		_batches.Clear();
		_lookup.Clear();
	}

	private MultiMeshBatch CreateBatchCore(
		Mesh mesh,
		Material material,
		int initialCapacity)
	{
		if (initialCapacity < 0)
			throw new ArgumentOutOfRangeException(nameof(initialCapacity));

		MultiMeshBatch batch = new(mesh, material, initialCapacity);
		try
		{
			_batches.Add(batch);
			return batch;
		}
		catch
		{
			batch.Dispose();
			throw;
		}
	}

	private readonly record struct BatchKey(Guid MeshId, Guid MaterialId);
}

/// <summary>
/// Mutable instance storage for one mesh/material pair. The backing array grows
/// geometrically and remains allocated across frames; removing an item uses
/// swap-back so large batches do not pay for array shifting.
/// </summary>
public sealed class MultiMeshBatch
{
	private MultiMeshInstance[] _instances;
	private readonly List<int> _dirtyIndices = new(64);
	private bool _disposed;

	public Mesh Mesh
	{
		get
		{
			ThrowIfDisposed();
			return _mesh;
		}
	}

	public Material Material
	{
		get
		{
			ThrowIfDisposed();
			return _material;
		}
	}

	public int Count
	{
		get
		{
			ThrowIfDisposed();
			return _count;
		}
	}

	public int Capacity
	{
		get
		{
			ThrowIfDisposed();
			return _instances.Length;
		}
	}

	/// <summary>Changes whenever instance storage or contents are modified.</summary>
	public int Version
	{
		get
		{
			ThrowIfDisposed();
			return _version;
		}
	}

	internal bool IsDisposed => _disposed;

	/// <summary>Indices modified since the last SceneCollector synchronization.</summary>
	internal List<int> DirtyIndices => _dirtyIndices;

	internal void ClearDirtyIndices() => _dirtyIndices.Clear();

	/// <summary>Read-only view of the active instance range.</summary>
	public ReadOnlySpan<MultiMeshInstance> Instances
	{
		get
		{
			ThrowIfDisposed();
			return _instances.AsSpan(0, _count);
		}
	}

	private readonly Mesh _mesh;
	private readonly Material _material;
	private int _count;
	private int _version;

	internal MultiMeshBatch(Mesh mesh, Material material, int initialCapacity)
	{
		_mesh = mesh;
		_material = material;
		_instances = initialCapacity == 0
			? Array.Empty<MultiMeshInstance>()
			: new MultiMeshInstance[initialCapacity];

		_mesh.AcquireReference();
	}

	/// <summary>Adds one instance and returns its index in this batch.</summary>
	public int Add(in MultiMeshInstance instance)
	{
		ThrowIfDisposed();
		EnsureCapacity(_count + 1);

		EnsureDirtyCapacity(1);
		int index = _count++;
		_instances[index] = instance;
		_dirtyIndices.Add(index);
		_version++;
		return index;
	}

	public void Set(int index, in MultiMeshInstance instance)
	{
		ThrowIfDisposed();

		if ((uint)index >= (uint)_count)
			throw new ArgumentOutOfRangeException(nameof(index));

		EnsureDirtyCapacity(1);
		_instances[index] = instance;
		_dirtyIndices.Add(index);
		_version++;
	}

	/// <summary>
	/// Removes an item without shifting the remaining array. When <paramref name="moved"/>
	/// is true, <paramref name="movedInstance"/> now occupies the removed index.
	/// </summary>
	public void RemoveAtSwapBack(
		int index,
		out bool moved,
		out MultiMeshInstance movedInstance)
	{
		ThrowIfDisposed();

		if ((uint)index >= (uint)_count)
			throw new ArgumentOutOfRangeException(nameof(index));

		int lastIndex = _count - 1;
		moved = index != lastIndex;
		EnsureDirtyCapacity(moved ? 2 : 1);
		movedInstance = moved ? _instances[lastIndex] : default;

		if (moved)
		{
			_instances[index] = movedInstance;
			_dirtyIndices.Add(index);
		}

		_dirtyIndices.Add(lastIndex);
		_instances[lastIndex] = default;
		_count = lastIndex;
		_version++;
	}

	public void ClearInstances()
	{
		ThrowIfDisposed();

		if (_count == 0)
			return;

		EnsureDirtyCapacity(_count);
		for (int i = 0; i < _count; i++)
			_dirtyIndices.Add(i);

		Array.Clear(_instances, 0, _count);
		_count = 0;
		_version++;
	}

	/// <summary>Ensures storage capacity without changing the active instance count.</summary>
	public void EnsureCapacity(int requiredCapacity)
	{
		ThrowIfDisposed();

		if (requiredCapacity < 0)
			throw new ArgumentOutOfRangeException(nameof(requiredCapacity));

		_dirtyIndices.EnsureCapacity(requiredCapacity);
		if (requiredCapacity <= _instances.Length)
			return;

		int capacity = Math.Max(4, _instances.Length);
		while (capacity < requiredCapacity)
		{
			if (capacity > int.MaxValue / 2)
			{
				capacity = requiredCapacity;
				break;
			}

			capacity *= 2;
		}

		Array.Resize(ref _instances, capacity);
		_version++;
	}

	internal void Dispose()
	{
		if (_disposed)
			return;

		_disposed = true;
		_count = 0;
		_instances = Array.Empty<MultiMeshInstance>();
		_dirtyIndices.Clear();
		_mesh.ReleaseReference();
	}

	private void EnsureDirtyCapacity(int additionalCount)
	{
		_dirtyIndices.EnsureCapacity(checked(_dirtyIndices.Count + additionalCount));
	}

	private void ThrowIfDisposed()
	{
		if (_disposed)
			throw new ObjectDisposedException(nameof(MultiMeshBatch));
	}
}

/// <summary>
/// Per-instance local transform relative to the owning Entity's Transform.
/// Position and scale are single precision because large-world precision is
/// provided by the owning Entity's double-precision Transform origin.
/// </summary>
public readonly struct MultiMeshInstance
{
	public Vector3 Position { get; }
	public Quaternion Rotation { get; }
	public Vector3 Scale { get; }

	public static MultiMeshInstance Identity => new(
		Vector3.Zero,
		Quaternion.Identity,
		Vector3.One);

	public MultiMeshInstance(
		Vector3 position,
		Quaternion rotation,
		Vector3 scale)
	{
		if (!IsFinite(position))
			throw new ArgumentOutOfRangeException(nameof(position));
		if (!IsFinite(rotation))
			throw new ArgumentOutOfRangeException(nameof(rotation));
		if (!IsFinite(scale))
			throw new ArgumentOutOfRangeException(nameof(scale));

		float lengthSquared = rotation.LengthSquared();
		if (!float.IsFinite(lengthSquared))
			throw new ArgumentOutOfRangeException(nameof(rotation));

		Rotation = lengthSquared > 0.00000001f
			? Quaternion.Normalize(rotation)
			: Quaternion.Identity;

		Position = position;
		Scale = scale;
	}

	private static bool IsFinite(Vector3 value) =>
		float.IsFinite(value.X) &&
		float.IsFinite(value.Y) &&
		float.IsFinite(value.Z);

	private static bool IsFinite(Quaternion value) =>
		float.IsFinite(value.X) &&
		float.IsFinite(value.Y) &&
		float.IsFinite(value.Z) &&
		float.IsFinite(value.W);
}