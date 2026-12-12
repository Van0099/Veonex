using System.Collections.ObjectModel;

namespace Veonex.Core;

public sealed class Scene
{
	private readonly List<Entity> _entities = [];
	private readonly ReadOnlyCollection<Entity> _entitiesView;
	private readonly Dictionary<string, Entity> _entityMap = new(StringComparer.Ordinal);

	private Module[] _updateModules = Array.Empty<Module>();
	private int _updateModuleCount;

	private int _entityCounter;
	private int _structureVersion;

	private bool _updateModulesDirty = true;

	public Scene()
	{
		_entitiesView = _entities.AsReadOnly();
	}

	public ReadOnlyCollection<Entity> Entities => _entitiesView;


	public Entity Add(string? name = null)
	{
		name = CreateUniqueName(name);

		var entity = new Entity(this, name);

		_entities.Add(entity);
		_entityMap.Add(name, entity);

		NotifyStructureChanged();

		return entity;
	}


	public bool Remove(Entity entity)
	{
		if (!_entities.Remove(entity))
			return false;

		_entityMap.Remove(entity.Name);

		entity.DetachFromScene();

		NotifyStructureChanged();

		// Preserve fail-fast behavior when OnRemoved modifies this entity.
		int moduleVersion = entity.ModuleVersion;

		for (int i = 0; i < entity.ModuleCount; i++)
		{
			if (entity.ModuleVersion != moduleVersion)
				throw new InvalidOperationException(
					"Entity modules were modified during removal.");

			entity.GetModuleAt(i).OnRemoved();
		}

		if (entity.ModuleVersion != moduleVersion)
			throw new InvalidOperationException(
				"Entity modules were modified during removal.");

		return true;
	}


	public Entity? Find(string name)
	{
		return _entityMap.GetValueOrDefault(name);
	}


	public bool Contains(string name)
	{
		return _entityMap.ContainsKey(name);
	}


	internal void NotifyStructureChanged()
	{
		unchecked
		{
			_structureVersion++;
		}

		_updateModulesDirty = true;
	}


	internal void Rename(Entity entity, string newName)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(newName);

		if (entity.Name == newName)
			return;

		if (_entityMap.ContainsKey(newName))
			throw new InvalidOperationException(
				$"Entity \"{newName}\" already exists.");

		_entityMap.Remove(entity.Name);

		entity.SetName(newName);

		_entityMap.Add(newName, entity);
	}


	public void Update(double deltaTime)
	{
		if (_updateModulesDirty)
			RebuildUpdateModuleCache();

		int version = _structureVersion;

		for (int i = 0; i < _updateModuleCount; i++)
		{
			if (_structureVersion != version)
				throw new InvalidOperationException(
					"Scene structure was modified during update.");

			_updateModules[i].Update(deltaTime);
		}

		if (_structureVersion != version)
			throw new InvalidOperationException(
				"Scene structure was modified during update.");
	}


	private void RebuildUpdateModuleCache()
	{
		int requiredCount = 0;

		for (int i = 0; i < _entities.Count; i++)
			requiredCount += _entities[i].ModuleCount;

		if (requiredCount > _updateModules.Length)
		{
			int capacity = _updateModules.Length == 0
				? 4
				: _updateModules.Length;

			while (capacity < requiredCount)
			{
				capacity = capacity <= int.MaxValue / 2
					? capacity * 2
					: requiredCount;
			}

			Array.Resize(ref _updateModules, capacity);
		}

		int writeIndex = 0;

		// Preserve the original entity/module update order.
		for (int i = 0; i < _entities.Count; i++)
		{
			var entity = _entities[i];
			int moduleCount = entity.ModuleCount;

			for (int j = 0; j < moduleCount; j++)
				_updateModules[writeIndex++] = entity.GetModuleAt(j);
		}

		// Release references to modules that are no longer in the scene.
		if (_updateModuleCount > requiredCount)
		{
			Array.Clear(
				_updateModules,
				requiredCount,
				_updateModuleCount - requiredCount);
		}

		_updateModuleCount = requiredCount;
		_updateModulesDirty = false;
	}


	private string CreateUniqueName(string? name)
	{
		if (!string.IsNullOrWhiteSpace(name))
		{
			if (_entityMap.ContainsKey(name))
				throw new InvalidOperationException(
					$"Entity \"{name}\" already exists.");

			return name;
		}

		string generated;

		do
		{
			generated = _entityCounter == 0
				? "Entity"
				: $"Entity_{_entityCounter}";

			_entityCounter++;
		}
		while (_entityMap.ContainsKey(generated));

		return generated;
	}
}