using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;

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
    private bool _isUpdating;
    private bool _isInLifecycleOperation;

    public Scene()
    {
        _entitiesView = _entities.AsReadOnly();
    }

    public ReadOnlyCollection<Entity> Entities => _entitiesView;

    public Entity Add(string? name = null)
    {
        EnsureStructuralMutationAllowed();

        name = CreateUniqueName(name);

        var entity = new Entity(this, name);

        _entities.Add(entity);
        _entityMap.Add(name, entity);

        NotifyStructureChanged();

        return entity;
    }

    public bool Remove(Entity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        BeginLifecycleOperation();

        try
        {
            if (!entity.IsAttachedTo(this))
                return false;

            int index = _entities.IndexOf(entity);

            if (index < 0)
            {
                throw new InvalidOperationException(
                    "Scene contains an Entity ownership mismatch.");
            }

            string oldName = entity.DiagnosticName;
            entity.BeginSceneRemoval(this);

            _entities.RemoveAt(index);

            if (_entityMap.TryGetValue(oldName, out Entity? mapped) &&
                ReferenceEquals(mapped, entity))
            {
                _entityMap.Remove(oldName);
            }

            NotifyStructureChanged();

            List<Exception> failures = [];

            try
            {
                entity.RemoveAllModulesForSceneRemoval(failures);
            }
            finally
            {
                entity.CompleteSceneRemoval();
            }

            ThrowTeardownFailures(failures);
            return true;
        }
        finally
        {
            EndLifecycleOperation();
        }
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

        // Release stale module references immediately instead of retaining them
        // until the next Scene.Update call rebuilds the cache.
        if (_updateModuleCount > 0)
        {
            Array.Clear(_updateModules, 0, _updateModuleCount);
            _updateModuleCount = 0;
        }

        _updateModulesDirty = true;
    }

	internal void Rename(Entity entity, string newName)
	{
		EnsureStructuralMutationAllowed();

		ArgumentException.ThrowIfNullOrWhiteSpace(newName);

		if (!entity.IsAttachedTo(this) || !_entities.Contains(entity))
		{
			throw new InvalidOperationException(
				"Only an active Entity belonging to this Scene can be renamed.");
		}

		string oldName = entity.DiagnosticName;

		if (oldName == newName)
			return;

		if (_entityMap.ContainsKey(newName))
		{
			throw new InvalidOperationException(
				$"Entity \"{newName}\" already exists.");
		}

		if (!_entityMap.TryGetValue(oldName, out Entity? mapped) ||
			!ReferenceEquals(mapped, entity))
		{
			throw new InvalidOperationException(
				"Scene entity-name index is inconsistent.");
		}

		_entityMap.Remove(oldName);
		entity.SetName(newName);
		_entityMap.Add(newName, entity);
	}

	internal void EnsureStructuralMutationAllowed()
    {
        if (_isUpdating)
        {
            throw new InvalidOperationException(
                "Scene structure cannot be modified during Scene.Update.");
        }

        if (_isInLifecycleOperation)
        {
            throw new InvalidOperationException(
                "Nested structural changes are not allowed from lifecycle callbacks.");
        }
    }

    internal void BeginLifecycleOperation()
    {
        EnsureStructuralMutationAllowed();
        _isInLifecycleOperation = true;
    }

    internal void EndLifecycleOperation()
    {
        if (!_isInLifecycleOperation)
        {
            throw new InvalidOperationException(
                "No Scene lifecycle operation is active.");
        }

        _isInLifecycleOperation = false;
    }

    public void Update(double deltaTime)
    {
        if (_isUpdating)
        {
            throw new InvalidOperationException(
                "Scene.Update cannot be called recursively.");
        }

        if (_isInLifecycleOperation)
        {
            throw new InvalidOperationException(
                "Scene.Update cannot run during a lifecycle callback.");
        }

        _isUpdating = true;

        try
        {
            if (_updateModulesDirty)
                RebuildUpdateModuleCache();

            int version = _structureVersion;

            for (int i = 0; i < _updateModuleCount; i++)
            {
                if (_structureVersion != version)
                {
                    throw new InvalidOperationException(
                        "Scene structure was modified during update.");
                }

                _updateModules[i].Update(deltaTime);
            }

            if (_structureVersion != version)
            {
                throw new InvalidOperationException(
                    "Scene structure was modified during update.");
            }
        }
        finally
        {
            _isUpdating = false;
        }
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
            Entity entity = _entities[i];
            int moduleCount = entity.ModuleCount;

            for (int j = 0; j < moduleCount; j++)
                _updateModules[writeIndex++] = entity.GetModuleAt(j);
        }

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
            {
                throw new InvalidOperationException(
                    $"Entity \"{name}\" already exists.");
            }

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

    private static void ThrowTeardownFailures(List<Exception> failures)
    {
        if (failures.Count == 1)
            ExceptionDispatchInfo.Capture(failures[0]).Throw();

        if (failures.Count > 1)
        {
            throw new AggregateException(
                "One or more module OnRemoved callbacks failed during Entity teardown.",
                failures);
        }
    }
}
