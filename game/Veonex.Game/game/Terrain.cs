using System.Runtime.ExceptionServices;
using Veonex.Core;
using Veonex.Mathematics;
using Veonex.Physics;

namespace Veonex.Game;

/// <summary>
/// Streams an endless rolling-hills terrain.
/// Visual meshes use stable, world-aligned groups of logical segments;
/// collision uses one smaller hidden mesh per logical segment.
/// </summary>
public sealed class Terrain : IDisposable
{
	private const double HillCellSize = 192.0;
	private const double MinimumHillRadius = 112.0;
	private const double MaximumHillRadius = 168.0;
	private const double MinimumHillHeight = 3.0;
	private const double MaximumHillHeight = 6.5;

	private const ulong HillRadiusSalt = 0xA24BAED4963EE407UL;
	private const ulong HillHeightSalt = 0x9FB21C651E98DF25UL;
	private const ulong HillPositionXSalt = 0xC13FA9A902A6328FUL;
	private const ulong HillPositionZSalt = 0x91E10DA5C79E7B1DUL;

	private const int MaximumVertexCount = 1_048_576;

	private readonly Scene _scene;
	private readonly Material _material;
	private readonly string _entityPrefix;
	private readonly double _textureRepeat;
	private readonly ulong _seed;
	private readonly Dictionary<VisualChunkCoordinate, Entity> _visualChunks = [];
	private readonly Dictionary<ChunkCoordinate, Entity> _collisionChunks = [];

	private ChunkCoordinate _lastCenter;
	private bool _hasCenter;
	private bool _disposed;

	/// <summary>World-space width and depth of one logical terrain segment.</summary>
	public double ChunkSize { get; }

	/// <summary>Visual mesh subdivisions per logical segment edge.</summary>
	public int Resolution { get; }

	/// <summary>Collision mesh subdivisions per collision chunk edge.</summary>
	public int CollisionResolution { get; }

	/// <summary>Logical segment radius around the target, in each direction.</summary>
	public int RenderDistance { get; }

	/// <summary>Number of logical segments covered by one visual mesh edge.</summary>
	public int VisualChunkSegmentSpan { get; }

	/// <summary>Vertical offset applied to the generated terrain.</summary>
	public double BaseHeight { get; }

	/// <summary>Triangle ratio used to simplify each small collision mesh.</summary>
	public double CollisionQuality { get; }

	/// <summary>Number of currently loaded collision chunks.</summary>
	public int LoadedChunkCount => _collisionChunks.Count;

	/// <summary>Number of currently loaded visual mesh chunks.</summary>
	public int LoadedVisualChunkCount => _visualChunks.Count;

	/// <summary>Number of visible terrain render entities.</summary>
	public int RenderObjectCount => _visualChunks.Count;

	/// <summary>Number of collision-only entities. Their renderers are hidden.</summary>
	public int CollisionObjectCount => _collisionChunks.Count;

	/// <summary>
	/// Creates the terrain streamer. Geometry is generated on the first Update call.
	/// </summary>
	public Terrain(
		Scene scene,
		Material material,
		double chunkSize = 64.0,
		int resolution = 32,
		int renderDistance = 2,
		double textureRepeat = 12.0,
		double baseHeight = 0.0,
		ulong seed = 0xD1B54A32D192ED03UL,
		double collisionQuality = 1.0,
		int collisionResolution = 8)
	{
		ArgumentNullException.ThrowIfNull(scene);
		ArgumentNullException.ThrowIfNull(material);

		if (!double.IsFinite(chunkSize) || chunkSize <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(chunkSize));

		if (resolution < 2 || resolution > 256)
			throw new ArgumentOutOfRangeException(nameof(resolution));

		if (collisionResolution < 2 || collisionResolution > 64)
			throw new ArgumentOutOfRangeException(nameof(collisionResolution));

		if (renderDistance < 0 || renderDistance > 32)
			throw new ArgumentOutOfRangeException(nameof(renderDistance));

		if (!double.IsFinite(textureRepeat) || textureRepeat <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(textureRepeat));

		if (!double.IsFinite(baseHeight))
			throw new ArgumentOutOfRangeException(nameof(baseHeight));

		if (!double.IsFinite(collisionQuality) || collisionQuality <= 0.0 || collisionQuality > 1.0)
			throw new ArgumentOutOfRangeException(nameof(collisionQuality));

		long diameter = checked(renderDistance * 2L + 1L);
		int visualChunkSegmentSpan = GetVisualChunkSegmentSpan(diameter);
		long maximumAlignedSegmentCount = checked(
			((diameter + 2L * visualChunkSegmentSpan - 2L) / visualChunkSegmentSpan) *
			visualChunkSegmentSpan);
		long totalCells = checked(maximumAlignedSegmentCount * resolution);
		long vertexSide = checked(totalCells + 1L);
		long vertexCount = checked(vertexSide * vertexSide);

		if (vertexCount > MaximumVertexCount)
		{
			throw new ArgumentOutOfRangeException(
				nameof(renderDistance),
				$"The selected terrain settings require up to {vertexCount:N0} visual vertices " +
				$"after visual chunk alignment. The current limit is {MaximumVertexCount:N0}.");
		}

		_scene = scene;
		_material = material;
		ChunkSize = chunkSize;
		Resolution = resolution;
		CollisionResolution = collisionResolution;
		RenderDistance = renderDistance;
		VisualChunkSegmentSpan = visualChunkSegmentSpan;
		_textureRepeat = textureRepeat;
		BaseHeight = baseHeight;
		_seed = seed;
		CollisionQuality = collisionQuality;
		_entityPrefix = $"Terrain_{Guid.NewGuid():N}";
	}

	/// <summary>
	/// Updates the terrain when the target enters another logical segment.
	/// Newly required visual and collision geometry is created before obsolete chunks are removed.
	/// </summary>
	public void Update(DVector3 targetPosition)
	{
		ThrowIfDisposed();

		if (!double.IsFinite(targetPosition.X) || !double.IsFinite(targetPosition.Z))
		{
			throw new ArgumentOutOfRangeException(
				nameof(targetPosition),
				"Target position must contain finite X and Z coordinates.");
		}

		ChunkCoordinate center = new(
			ToChunkCoordinate(targetPosition.X),
			ToChunkCoordinate(targetPosition.Z));

		if (_hasCenter && center == _lastCenter)
			return;

		List<VisualChunkCoordinate> newlyCreatedVisualChunks = [];
		List<ChunkCoordinate> newlyCreatedCollisionChunks = [];

		try
		{
			CreateMissingVisualChunks(center, newlyCreatedVisualChunks);
			CreateMissingCollisionChunks(center, newlyCreatedCollisionChunks);
		}
		catch (Exception creationException)
		{
			List<Exception> failures = [creationException];
			RollbackVisualChunks(newlyCreatedVisualChunks, failures);
			RollbackCollisionChunks(newlyCreatedCollisionChunks, failures);

			if (failures.Count == 1)
				throw;

			ThrowFailures(
				"Terrain chunk creation failed and rollback encountered additional errors.",
				failures);
		}

		_lastCenter = center;
		_hasCenter = true;

		List<Exception> cleanupFailures = [];
		RemoveDistantVisualChunks(center, cleanupFailures);
		RemoveDistantCollisionChunks(center, cleanupFailures);

		ThrowFailures(
			"One or more obsolete terrain chunks failed during removal.",
			cleanupFailures);
	}

	/// <summary>Returns the deterministic world-space terrain height at the supplied X/Z.</summary>
	public double GetHeight(double worldX, double worldZ)
	{
		ThrowIfDisposed();

		if (!double.IsFinite(worldX))
			throw new ArgumentOutOfRangeException(nameof(worldX));

		if (!double.IsFinite(worldZ))
			throw new ArgumentOutOfRangeException(nameof(worldZ));

		return EvaluateHeight(worldX, worldZ, null);
	}

	/// <summary>Removes all visual and collision chunks owned by this instance.</summary>
	public void Dispose()
	{
		if (_disposed)
			return;

		List<Exception> failures = [];

		foreach ((VisualChunkCoordinate coordinate, Entity entity) in _visualChunks.ToArray())
		{
			TryRemoveEntity(entity, failures);
			if (!_scene.Entities.Contains(entity))
				_visualChunks.Remove(coordinate);
		}

		foreach ((ChunkCoordinate coordinate, Entity entity) in _collisionChunks.ToArray())
		{
			TryRemoveEntity(entity, failures);
			if (!_scene.Entities.Contains(entity))
				_collisionChunks.Remove(coordinate);
		}

		if (_visualChunks.Count == 0 && _collisionChunks.Count == 0)
			_disposed = true;

		ThrowFailures(
			"One or more terrain entities failed during disposal.",
			failures);
	}

	private void CreateMissingVisualChunks(
		ChunkCoordinate center,
		List<VisualChunkCoordinate> newlyCreated)
	{
		(long minX, long maxX, long minZ, long maxZ) = GetVisualChunkRange(center);

		for (long chunkZ = minZ; ; chunkZ++)
		{
			for (long chunkX = minX; ; chunkX++)
			{
				VisualChunkCoordinate coordinate = new(chunkX, chunkZ);
				if (!_visualChunks.ContainsKey(coordinate))
				{
					Entity entity = CreateVisualChunk(coordinate);
					bool tracked = false;

					try
					{
						_visualChunks.Add(coordinate, entity);
						tracked = true;
						newlyCreated.Add(coordinate);
					}
					catch (Exception exception)
					{
						if (tracked)
							_visualChunks.Remove(coordinate);

						try
						{
							_scene.Remove(entity);
						}
						catch (Exception cleanupException)
						{
							throw new AggregateException(
								$"Failed to track visual terrain chunk {coordinate} and then remove its Entity.",
								exception,
								cleanupException);
						}

						throw;
					}
				}

				if (chunkX == maxX)
					break;
			}

			if (chunkZ == maxZ)
				break;
		}
	}

	private void CreateMissingCollisionChunks(
		ChunkCoordinate center,
		List<ChunkCoordinate> newlyCreated)
	{
		long minX = checked(center.X - RenderDistance);
		long maxX = checked(center.X + RenderDistance);
		long minZ = checked(center.Z - RenderDistance);
		long maxZ = checked(center.Z + RenderDistance);

		for (long chunkZ = minZ; ; chunkZ++)
		{
			for (long chunkX = minX; ; chunkX++)
			{
				ChunkCoordinate coordinate = new(chunkX, chunkZ);
				if (!_collisionChunks.ContainsKey(coordinate))
				{
					Entity entity = CreateCollisionChunk(coordinate);
					bool tracked = false;

					try
					{
						_collisionChunks.Add(coordinate, entity);
						tracked = true;
						newlyCreated.Add(coordinate);
					}
					catch (Exception exception)
					{
						if (tracked)
							_collisionChunks.Remove(coordinate);

						try
						{
							_scene.Remove(entity);
						}
						catch (Exception cleanupException)
						{
							throw new AggregateException(
								$"Failed to track collision terrain chunk {coordinate} and then remove its Entity.",
								exception,
								cleanupException);
						}

						throw;
					}
				}

				if (chunkX == maxX)
					break;
			}

			if (chunkZ == maxZ)
				break;
		}
	}

	private Entity CreateVisualChunk(VisualChunkCoordinate coordinate)
	{
		long firstSegmentX = checked(coordinate.X * VisualChunkSegmentSpan);
		long firstSegmentZ = checked(coordinate.Z * VisualChunkSegmentSpan);
		double originX = firstSegmentX * ChunkSize;
		double originZ = firstSegmentZ * ChunkSize;
		int cellsPerEdge = checked(VisualChunkSegmentSpan * Resolution);

		Mesh mesh = BuildGridMesh(
			originX,
			originZ,
			cellsPerEdge,
			Resolution,
			$"TerrainVisual_{coordinate.X}_{coordinate.Z}");

		return CreateMeshEntity(
			mesh,
			$"{_entityPrefix}_Visual_{coordinate.X}_{coordinate.Z}",
			originX,
			originZ,
			visible: true,
			createCollider: false);
	}

	private Entity CreateCollisionChunk(ChunkCoordinate coordinate)
	{
		double originX = coordinate.X * ChunkSize;
		double originZ = coordinate.Z * ChunkSize;

		Mesh collisionMesh = BuildGridMesh(
			originX,
			originZ,
			CollisionResolution,
			CollisionResolution,
			$"TerrainCollision_{coordinate.X}_{coordinate.Z}");

		return CreateMeshEntity(
			collisionMesh,
			$"{_entityPrefix}_Collision_{coordinate.X}_{coordinate.Z}",
			originX,
			originZ,
			visible: false,
			createCollider: true);
	}

	private Entity CreateMeshEntity(
		Mesh mesh,
		string entityName,
		double originX,
		double originZ,
		bool visible,
		bool createCollider)
	{
		Entity entity = _scene.Add(entityName);

		try
		{
			Transform transform = entity.Add<Transform>();
			transform.Position = new DVector3(originX, 0.0, originZ);

			MeshRenderer renderer = entity.Add<MeshRenderer>();
			renderer.Mesh = mesh;
			renderer.Material = _material;
			renderer.Visible = visible;

			if (createCollider)
			{
				Collider collider = entity.Add<Collider>();
				collider.SimpleGeometry = false;
				collider.CollisionQuality = CollisionQuality;
			}

			return entity;
		}
		catch (Exception creationException)
		{
			try
			{
				_scene.Remove(entity);
			}
			catch (Exception cleanupException)
			{
				throw new AggregateException(
					$"Terrain Entity '{entityName}' creation failed and partial cleanup also failed.",
					creationException,
					cleanupException);
			}

			throw;
		}
	}

	private void RollbackVisualChunks(
		List<VisualChunkCoordinate> newlyCreated,
		List<Exception> failures)
	{
		for (int i = newlyCreated.Count - 1; i >= 0; i--)
		{
			VisualChunkCoordinate coordinate = newlyCreated[i];
			if (_visualChunks.Remove(coordinate, out Entity? entity))
				TryRemoveEntity(entity, failures);
		}
	}

	private void RollbackCollisionChunks(
		List<ChunkCoordinate> newlyCreated,
		List<Exception> failures)
	{
		for (int i = newlyCreated.Count - 1; i >= 0; i--)
		{
			ChunkCoordinate coordinate = newlyCreated[i];
			if (_collisionChunks.Remove(coordinate, out Entity? entity))
				TryRemoveEntity(entity, failures);
		}
	}

	private void RemoveDistantVisualChunks(
		ChunkCoordinate center,
		List<Exception> failures)
	{
		(long minX, long maxX, long minZ, long maxZ) = GetVisualChunkRange(center);
		List<VisualChunkCoordinate> obsolete = [];

		foreach (VisualChunkCoordinate coordinate in _visualChunks.Keys)
		{
			if (coordinate.X < minX || coordinate.X > maxX ||
				coordinate.Z < minZ || coordinate.Z > maxZ)
			{
				obsolete.Add(coordinate);
			}
		}

		foreach (VisualChunkCoordinate coordinate in obsolete)
		{
			if (_visualChunks.Remove(coordinate, out Entity? entity))
				TryRemoveEntity(entity, failures);
		}
	}

	private void RemoveDistantCollisionChunks(
		ChunkCoordinate center,
		List<Exception> failures)
	{
		long minX = checked(center.X - RenderDistance);
		long maxX = checked(center.X + RenderDistance);
		long minZ = checked(center.Z - RenderDistance);
		long maxZ = checked(center.Z + RenderDistance);
		List<ChunkCoordinate> obsolete = [];

		foreach (ChunkCoordinate coordinate in _collisionChunks.Keys)
		{
			if (coordinate.X < minX || coordinate.X > maxX ||
				coordinate.Z < minZ || coordinate.Z > maxZ)
			{
				obsolete.Add(coordinate);
			}
		}

		foreach (ChunkCoordinate coordinate in obsolete)
		{
			if (_collisionChunks.Remove(coordinate, out Entity? entity))
				TryRemoveEntity(entity, failures);
		}
	}

	private void TryRemoveEntity(Entity entity, List<Exception> failures)
	{
		try
		{
			_scene.Remove(entity);
		}
		catch (Exception exception)
		{
			failures.Add(exception);
		}
	}

	private static void ThrowFailures(string message, List<Exception> failures)
	{
		if (failures.Count == 0)
			return;

		if (failures.Count == 1)
			ExceptionDispatchInfo.Capture(failures[0]).Throw();

		throw new AggregateException(message, failures);
	}

	private (long MinX, long MaxX, long MinZ, long MaxZ) GetVisualChunkRange(
		ChunkCoordinate center)
	{
		long minSegmentX = checked(center.X - RenderDistance);
		long maxSegmentX = checked(center.X + RenderDistance);
		long minSegmentZ = checked(center.Z - RenderDistance);
		long maxSegmentZ = checked(center.Z + RenderDistance);

		return (
			FloorDivide(minSegmentX, VisualChunkSegmentSpan),
			FloorDivide(maxSegmentX, VisualChunkSegmentSpan),
			FloorDivide(minSegmentZ, VisualChunkSegmentSpan),
			FloorDivide(maxSegmentZ, VisualChunkSegmentSpan));
	}

	private static int GetVisualChunkSegmentSpan(long visibleSegmentDiameter)
	{
		if (visibleSegmentDiameter >= 12)
			return 4;

		if (visibleSegmentDiameter >= 5)
			return 2;

		return 1;
	}

	private static long FloorDivide(long value, int divisor)
	{
		long quotient = value / divisor;
		long remainder = value % divisor;
		return remainder < 0 ? checked(quotient - 1L) : quotient;
	}

	private Mesh BuildGridMesh(
		double originX,
		double originZ,
		int cellsPerEdge,
		int subdivisionsPerSegment,
		string meshName)
	{
		int vertexSide = checked(cellsPerEdge + 1);
		int vertexCount = checked(vertexSide * vertexSide);
		int indexCount = checked(cellsPerEdge * cellsPerEdge * 6);
		double vertexStep = ChunkSize / subdivisionsPerSegment;
		double totalWidth = cellsPerEdge * vertexStep;

		if (!double.IsFinite(originX) || !double.IsFinite(originZ) || !double.IsFinite(totalWidth))
		{
			throw new ArgumentOutOfRangeException(
				nameof(originX),
				"The requested terrain coordinates exceed the supported world range.");
		}

		DVector3[] positions = new DVector3[vertexCount];
		DVector3[] normals = new DVector3[vertexCount];
		DVector2[] uvs = new DVector2[vertexCount];
		uint[] indices = new uint[indexCount];

		int paddedSide = checked(cellsPerEdge + 3);
		double[] paddedHeights = new double[checked(paddedSide * paddedSide)];

		HillGrid hillGrid = BuildHillGrid(
			originX - vertexStep,
			originZ - vertexStep,
			originX + totalWidth + vertexStep,
			originZ + totalWidth + vertexStep);

		for (int z = -1; z <= cellsPerEdge + 1; z++)
		{
			double worldZ = originZ + z * vertexStep;
			int row = (z + 1) * paddedSide;

			for (int x = -1; x <= cellsPerEdge + 1; x++)
			{
				double worldX = originX + x * vertexStep;
				paddedHeights[row + x + 1] = EvaluateHeight(worldX, worldZ, hillGrid);
			}
		}

		for (int z = 0; z <= cellsPerEdge; z++)
		{
			double localZ = z * vertexStep;
			double worldZ = originZ + localZ;
			int paddedRow = (z + 1) * paddedSide;
			int vertexRow = z * vertexSide;

			for (int x = 0; x <= cellsPerEdge; x++)
			{
				double localX = x * vertexStep;
				double worldX = originX + localX;
				int vertexIndex = vertexRow + x;
				int paddedIndex = paddedRow + x + 1;

				positions[vertexIndex] = new DVector3(
					localX,
					paddedHeights[paddedIndex],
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
				uvs[vertexIndex] = new DVector2(
					worldX / _textureRepeat,
					worldZ / _textureRepeat);
			}
		}

		int index = 0;

		for (int z = 0; z < cellsPerEdge; z++)
		{
			int row = z * vertexSide;
			int nextRow = (z + 1) * vertexSide;

			for (int x = 0; x < cellsPerEdge; x++)
			{
				uint a = (uint)(row + x);
				uint b = (uint)(row + x + 1);
				uint c = (uint)(nextRow + x);
				uint d = (uint)(nextRow + x + 1);

				// Preserve the winding convention used by CubeMeshTemplate.
				indices[index++] = a;
				indices[index++] = b;
				indices[index++] = d;
				indices[index++] = a;
				indices[index++] = d;
				indices[index++] = c;
			}
		}

		MeshData data = new(positions, indices, normals, uvs);
		return new Mesh(meshName, data);
	}

	private HillGrid BuildHillGrid(
		double minimumX,
		double minimumZ,
		double maximumX,
		double maximumZ)
	{
		long startX = checked(FloorToLong(minimumX / HillCellSize) - 1L);
		long startZ = checked(FloorToLong(minimumZ / HillCellSize) - 1L);
		long endX = checked(FloorToLong(maximumX / HillCellSize) + 1L);
		long endZ = checked(FloorToLong(maximumZ / HillCellSize) + 1L);

		int width = checked((int)(endX - startX + 1L));
		int height = checked((int)(endZ - startZ + 1L));
		Hill[] hills = new Hill[checked(width * height)];

		for (int z = 0; z < height; z++)
		{
			long cellZ = checked(startZ + z);
			int row = z * width;

			for (int x = 0; x < width; x++)
			{
				long cellX = checked(startX + x);
				hills[row + x] = CreateHill(cellX, cellZ);
			}
		}

		return new HillGrid(startX, startZ, width, height, hills);
	}

	private double EvaluateHeight(double worldX, double worldZ, HillGrid? hillGrid)
	{
		long cellX = FloorToLong(worldX / HillCellSize);
		long cellZ = FloorToLong(worldZ / HillCellSize);

		double height = BaseHeight;
		height += Math.Sin(
			worldX * 0.0065 + Math.Sin(worldZ * 0.0041) * 0.7) * 0.75;
		height += Math.Cos(
			worldZ * 0.0071 - Math.Sin(worldX * 0.0037) * 0.6) * 0.55;

		for (long offsetZ = -1; offsetZ <= 1; offsetZ++)
		{
			long candidateZ = checked(cellZ + offsetZ);

			for (long offsetX = -1; offsetX <= 1; offsetX++)
			{
				long candidateX = checked(cellX + offsetX);
				Hill hill = hillGrid is null
					? CreateHill(candidateX, candidateZ)
					: hillGrid.Get(candidateX, candidateZ);

				double dx = worldX - hill.CenterX;
				double dz = worldZ - hill.CenterZ;
				double normalizedDistanceSquared =
					(dx * dx + dz * dz) / (hill.Radius * hill.Radius);

				if (normalizedDistanceSquared >= 1.0)
					continue;

				double remaining = 1.0 - normalizedDistanceSquared;
				double smoothProfile = remaining * remaining * (3.0 - 2.0 * remaining);
				height += hill.Height * smoothProfile;
			}
		}

		return height;
	}

	private Hill CreateHill(long cellX, long cellZ)
	{
		double positionX = Hash01(cellX, cellZ, HillPositionXSalt);
		double positionZ = Hash01(cellX, cellZ, HillPositionZSalt);

		double centerX = (
			(double)cellX + 0.5 + (positionX - 0.5) * 0.56) * HillCellSize;
		double centerZ = (
			(double)cellZ + 0.5 + (positionZ - 0.5) * 0.56) * HillCellSize;

		double radius = MinimumHillRadius +
			Hash01(cellX, cellZ, HillRadiusSalt) * (MaximumHillRadius - MinimumHillRadius);
		double hillHeight = MinimumHillHeight +
			Hash01(cellX, cellZ, HillHeightSalt) * (MaximumHillHeight - MinimumHillHeight);

		return new Hill(centerX, centerZ, radius, hillHeight);
	}

	private double Hash01(long x, long z, ulong salt)
	{
		unchecked
		{
			ulong value = (ulong)x * 0x9E3779B185EBCA87UL;
			value ^= (ulong)z * 0xC2B2AE3D27D4EB4FUL;
			value ^= _seed;
			value ^= salt;
			value ^= value >> 30;
			value *= 0xBF58476D1CE4E5B9UL;
			value ^= value >> 27;
			value *= 0x94D049BB133111EBUL;
			value ^= value >> 31;
			return (value >> 11) * (1.0 / 9007199254740992.0);
		}
	}

	private long ToChunkCoordinate(double worldCoordinate)
	{
		return FloorToLong(worldCoordinate / ChunkSize);
	}

	private static long FloorToLong(double value)
	{
		return checked((long)Math.Floor(value));
	}

	private void ThrowIfDisposed()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
	}

	private readonly record struct ChunkCoordinate(long X, long Z);
	private readonly record struct VisualChunkCoordinate(long X, long Z);
	private readonly record struct Hill(double CenterX, double CenterZ, double Radius, double Height);

	private sealed class HillGrid
	{
		private readonly long _startX;
		private readonly long _startZ;
		private readonly int _width;
		private readonly int _height;
		private readonly Hill[] _hills;

		public HillGrid(long startX, long startZ, int width, int height, Hill[] hills)
		{
			_startX = startX;
			_startZ = startZ;
			_width = width;
			_height = height;
			_hills = hills;
		}

		public Hill Get(long cellX, long cellZ)
		{
			int x = checked((int)(cellX - _startX));
			int z = checked((int)(cellZ - _startZ));

			if ((uint)x >= (uint)_width || (uint)z >= (uint)_height)
				throw new InvalidOperationException("Hill cache bounds were calculated incorrectly.");

			return _hills[z * _width + x];
		}
	}
}
