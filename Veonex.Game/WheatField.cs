using Veonex.Core;
using Veonex.Mathematics;

namespace Veonex.Game;

/// <summary>Configuration for a finite, procedurally populated wheat field.</summary>
public sealed class WheatFieldSettings
{
	public double CenterX { get; init; } = 0.0;
	public double CenterZ { get; init; } = 0.0;
	public double Width { get; init; } = 32.0;
	public double Depth { get; init; } = 32.0;
	public double Spacing { get; init; } = 0.65;
	public double Jitter { get; init; } = 0.35;
	public double EmptyCellProbability { get; init; } = 0.04;
	public double MinimumScale { get; init; } = 0.9;
	public double MaximumScale { get; init; } = 1.1;
	public double MinimumYaw { get; init; } = 0.0;
	public double MaximumYaw { get; init; } = 360.0;
	public ulong Seed { get; init; } = 0xD1B54A32D192ED03UL;
	public int MaximumPlantCount { get; init; } = 16_384;
}

/// <summary>
/// Places visual wheat model instances over a Terrain surface.
/// Each instance reuses the imported meshes and material; no physics modules are created.
/// </summary>
public sealed class WheatField : IDisposable
{
	private const int HardMaximumPlantCount = 262_144;

	private const ulong PositionXSalt = 0xA24BAED4963EE407UL;
	private const ulong PositionZSalt = 0x9FB21C651E98DF25UL;
	private const ulong RotationSalt = 0xC13FA9A902A6328FUL;
	private const ulong ScaleSalt = 0x91E10DA5C79E7B1DUL;
	private const ulong EmptyCellSalt = 0xDB4F0B9175AE2165UL;

	private readonly Scene _scene;
	private readonly Terrain _terrain;
	private readonly Mesh[] _meshes;
	private readonly Material _material;
	private readonly WheatFieldSettings _settings;
	private readonly List<Entity> _entities = [];
	private readonly string _entityPrefix;
	private readonly double _minimumModelY;

	private bool _disposed;

	/// <summary>Number of wheat plants placed in the field.</summary>
	public int PlantCount { get; private set; }

	/// <summary>Number of scene entities used by the imported model parts.</summary>
	public int RenderObjectCount => _entities.Count;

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
		_material = material;
		_settings = settings ?? new WheatFieldSettings();
		_meshes = meshes.ToArray();
		_entityPrefix = $"WheatField_{Guid.NewGuid():N}";

		ValidateSettings(_settings);
		_minimumModelY = FindMinimumModelY(_meshes);

		Generate();
	}

	/// <summary>Removes all wheat entities owned by this field.</summary>
	public void Dispose()
	{
		if (_disposed)
			return;

		for (int i = _entities.Count - 1; i >= 0; i--)
			_scene.Remove(_entities[i]);

		_entities.Clear();
		PlantCount = 0;
		_disposed = true;
	}

	private void Generate()
	{
		int columns = checked((int)Math.Ceiling(_settings.Width / _settings.Spacing));
		int rows = checked((int)Math.Ceiling(_settings.Depth / _settings.Spacing));
		long candidateCount = checked((long)columns * rows);

		if (candidateCount > _settings.MaximumPlantCount)
		{
			throw new ArgumentOutOfRangeException(
				nameof(_settings),
				$"The field requires up to {candidateCount:N0} placement cells, " +
				$"but MaximumPlantCount is {_settings.MaximumPlantCount:N0}. " +
				"Increase the limit or use a wider plant spacing.");
		}

		double cellWidth = _settings.Width / columns;
		double cellDepth = _settings.Depth / rows;
		double startX = _settings.CenterX - _settings.Width * 0.5;
		double startZ = _settings.CenterZ - _settings.Depth * 0.5;

		List<Entity> createdEntities = [];
		int plantIndex = 0;

		try
		{
			for (int z = 0; z < rows; z++)
			{
				for (int x = 0; x < columns; x++)
				{
					if (Hash01(x, z, EmptyCellSalt) < _settings.EmptyCellProbability)
						continue;

					double jitterX = (Hash01(x, z, PositionXSalt) - 0.5) * _settings.Jitter;
					double jitterZ = (Hash01(x, z, PositionZSalt) - 0.5) * _settings.Jitter;

					double worldX = startX + (x + 0.5 + jitterX) * cellWidth;
					double worldZ = startZ + (z + 0.5 + jitterZ) * cellDepth;
					double groundY = _terrain.GetHeight(worldX, worldZ);

					double scale = Lerp(
						_settings.MinimumScale,
						_settings.MaximumScale,
						Hash01(x, z, ScaleSalt));

					double yaw = Lerp(
						_settings.MinimumYaw,
						_settings.MaximumYaw,
						Hash01(x, z, RotationSalt));

					CreatePlant(
						createdEntities,
						plantIndex,
						worldX,
						groundY,
						worldZ,
						yaw,
						scale);

					plantIndex++;
				}
			}
		}
		catch
		{
			for (int i = createdEntities.Count - 1; i >= 0; i--)
				_scene.Remove(createdEntities[i]);

			throw;
		}

		_entities.AddRange(createdEntities);
		PlantCount = plantIndex;
	}

	private void CreatePlant(
		List<Entity> createdEntities,
		int plantIndex,
		double worldX,
		double groundY,
		double worldZ,
		double yaw,
		double scale)
	{
		double modelY = groundY - _minimumModelY * scale;

		for (int meshIndex = 0; meshIndex < _meshes.Length; meshIndex++)
		{
			Entity entity = _scene.Add(
				$"{_entityPrefix}_{plantIndex:D6}_Part_{meshIndex:D2}");

			createdEntities.Add(entity);

			Transform transform = entity.Add<Transform>();
			transform.Position = new DVector3(worldX, modelY, worldZ);
			transform.Rotation = new DVector3(0.0, yaw, 0.0);
			transform.Scale = new DVector3(scale, scale, scale);

			MeshRenderer renderer = entity.Add<MeshRenderer>();
			renderer.Mesh = _meshes[meshIndex];
			renderer.Material = _material;
			renderer.Visible = true;
		}
	}

	private static double FindMinimumModelY(IReadOnlyList<Mesh> meshes)
	{
		double minimumY = double.PositiveInfinity;

		foreach (Mesh mesh in meshes)
		{
			ArgumentNullException.ThrowIfNull(mesh);

			foreach (DVector3 position in mesh.Data.Positions)
			{
				if (double.IsFinite(position.Y))
					minimumY = Math.Min(minimumY, position.Y);
			}
		}

		if (!double.IsFinite(minimumY))
		{
			throw new ArgumentException(
				"The wheat model does not contain any finite vertex positions.",
				nameof(meshes));
		}

		return minimumY;
	}

	private static void ValidateSettings(WheatFieldSettings settings)
	{
		ValidateFinite(settings.CenterX, nameof(settings.CenterX));
		ValidateFinite(settings.CenterZ, nameof(settings.CenterZ));
		ValidatePositiveFinite(settings.Width, nameof(settings.Width));
		ValidatePositiveFinite(settings.Depth, nameof(settings.Depth));
		ValidatePositiveFinite(settings.Spacing, nameof(settings.Spacing));

		if (!double.IsFinite(settings.Jitter) || settings.Jitter < 0.0 || settings.Jitter > 0.95)
			throw new ArgumentOutOfRangeException(nameof(settings.Jitter));

		if (!double.IsFinite(settings.EmptyCellProbability) ||
			settings.EmptyCellProbability < 0.0 || settings.EmptyCellProbability >= 1.0)
		{
			throw new ArgumentOutOfRangeException(nameof(settings.EmptyCellProbability));
		}

		ValidatePositiveFinite(settings.MinimumScale, nameof(settings.MinimumScale));
		ValidatePositiveFinite(settings.MaximumScale, nameof(settings.MaximumScale));

		if (settings.MaximumScale < settings.MinimumScale)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumScale));

		ValidateFinite(settings.MinimumYaw, nameof(settings.MinimumYaw));
		ValidateFinite(settings.MaximumYaw, nameof(settings.MaximumYaw));

		if (settings.MaximumYaw < settings.MinimumYaw)
			throw new ArgumentOutOfRangeException(nameof(settings.MaximumYaw));

		if (settings.MaximumPlantCount < 1 || settings.MaximumPlantCount > HardMaximumPlantCount)
		{
			throw new ArgumentOutOfRangeException(
				nameof(settings.MaximumPlantCount),
				$"MaximumPlantCount must be between 1 and {HardMaximumPlantCount:N0}.");
		}

		double columns = Math.Ceiling(settings.Width / settings.Spacing);
		double rows = Math.Ceiling(settings.Depth / settings.Spacing);

		if (!double.IsFinite(columns) || !double.IsFinite(rows) ||
			columns > int.MaxValue || rows > int.MaxValue)
		{
			throw new ArgumentOutOfRangeException(
				nameof(settings.Spacing),
				"The selected field dimensions and spacing exceed the supported range.");
		}
	}

	private double Hash01(int x, int z, ulong salt)
	{
		unchecked
		{
			ulong value = (ulong)(uint)x * 0x9E3779B185EBCA87UL;
			value ^= (ulong)(uint)z * 0xC2B2AE3D27D4EB4FUL;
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

	private static double Lerp(double minimum, double maximum, double amount)
	{
		return minimum + (maximum - minimum) * amount;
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
}
