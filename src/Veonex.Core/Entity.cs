namespace Veonex.Core;

public sealed class Entity
{
    private Module[] _modules = Array.Empty<Module>();

    private int _moduleCount;
    private int _moduleVersion;

    private readonly Guid _id = Guid.NewGuid();
    private Scene? _scene;
    private string _name;
    private EntityState _state = EntityState.Active;

    public Guid Id
    {
        get
        {
            ThrowIfRemoved();
            return _id;
        }
    }

    public Scene Scene
    {
        get
        {
            ThrowIfRemoved();

            return _scene ?? throw new InvalidOperationException(
                "The Entity is not attached to a Scene.");
        }
    }

    public string Name
    {
        get
        {
            ThrowIfRemoved();
            return _name;
        }
    }

    internal Guid Identity => _id;

    internal string DiagnosticName => _name;

    internal int ModuleCount
    {
        get
        {
            ThrowIfRemoved();
            return _moduleCount;
        }
    }

    internal int ModuleVersion
    {
        get
        {
            ThrowIfRemoved();
            return _moduleVersion;
        }
    }

    internal Entity(Scene scene, string name)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _name = name ?? throw new ArgumentNullException(nameof(name));
    }

    internal Module GetModuleAt(int index)
    {
        ThrowIfRemoved();
        return _modules[index];
    }

    internal bool IsRemoved => _state == EntityState.Removed;

    internal bool IsAttachedTo(Scene scene)
    {
        return _state == EntityState.Active && ReferenceEquals(_scene, scene);
    }

    internal void SetName(string name)
    {
        EnsureActive();
        _name = name;
    }

    internal void BeginSceneRemoval(Scene scene)
    {
        EnsureActive();

        if (!ReferenceEquals(_scene, scene))
        {
            throw new InvalidOperationException(
                "The Entity does not belong to the Scene attempting to remove it.");
        }

        _state = EntityState.Removing;
    }

	internal void RemoveAllModulesForSceneRemoval(List<Exception> failures)
	{
		ArgumentNullException.ThrowIfNull(failures);

		if (_state != EntityState.Removing)
		{
			throw new InvalidOperationException(
				"Entity teardown can only run while the Entity is being removed.");
		}

		// Remove in reverse attachment order so modules added later are torn down first.
		while (_moduleCount > 0)
		{
			int index = _moduleCount - 1;
			Module module = _modules[index];

			module.BeginRemoval();

			_modules[index] = null!;
			_moduleCount--;
			IncrementModuleVersion();

			try
			{
				module.OnRemoved();
			}
			catch (Exception exception)
			{
				failures.Add(exception);
			}
			finally
			{
				module.CompleteRemoval();
			}
		}
	}

	internal void CompleteSceneRemoval()
    {
        if (_moduleCount > 0)
        {
            // Defensive cleanup: a terminal Entity must not retain module references.
            for (int i = 0; i < _moduleCount; i++)
                _modules[i].CompleteRemoval();

            Array.Clear(_modules, 0, _moduleCount);
            _moduleCount = 0;
            IncrementModuleVersion();
        }

        _scene = null;
        _state = EntityState.Removed;
    }

    public void Rename(string name)
    {
        EnsureActive();
        Scene.Rename(this, name);
    }

	public T Add<T>()
	where T : Module, new()
	{
		EnsureActive();

		Scene scene = _scene!;
		scene.EnsureStructuralMutationAllowed();

		Type type = typeof(T);

		if (FindModuleIndex(type) >= 0)
		{
			throw new InvalidOperationException(
				$"Entity already contains module {type.Name}.");
		}

		EnsureModuleCapacity(_moduleCount + 1);

		scene.BeginLifecycleOperation();

		try
		{
			var module = new T();

			module.Attach(this);
			_modules[_moduleCount++] = module;

			try
			{
				// The module is intentionally visible through Get/Has during OnAdded.
				module.OnAdded();
			}
			catch
			{
				_modules[--_moduleCount] = null!;
				module.CompleteRemoval();
				throw;
			}

			OnModuleStructureChanged();
			return module;
		}
		finally
		{
			scene.EndLifecycleOperation();
		}
	}

	public bool Has<T>()
        where T : Module
    {
        ThrowIfRemoved();
        return FindModuleIndex(typeof(T)) >= 0;
    }

    public T Get<T>()
        where T : Module
    {
        ThrowIfRemoved();

        int index = FindModuleIndex(typeof(T));

        if (index >= 0)
            return (T)_modules[index];

        throw new InvalidOperationException(
            $"Entity does not contain module {typeof(T).Name}.");
    }

    public bool Remove<T>()
        where T : Module
    {
        EnsureActive();

        Scene scene = _scene!;
        scene.EnsureStructuralMutationAllowed();

        int index = FindModuleIndex(typeof(T));

        if (index < 0)
            return false;

        scene.BeginLifecycleOperation();

        try
        {
            Module module = RemoveModuleAt(index);

            try
            {
                module.OnRemoved();
            }
            finally
            {
                module.CompleteRemoval();
            }

            return true;
        }
        finally
        {
            scene.EndLifecycleOperation();
        }
    }

    // Retained for internal consumers; Scene uses indexed access on its hot path.
    internal IEnumerable<Module> Modules
    {
        get
        {
            ThrowIfRemoved();
            return EnumerateModules();
        }
    }

    private IEnumerable<Module> EnumerateModules()
    {
        int version = _moduleVersion;

        for (int i = 0; i < _moduleCount; i++)
        {
            ThrowIfRemoved();

            if (_moduleVersion != version)
            {
                throw new InvalidOperationException(
                    "Entity modules were modified during enumeration.");
            }

            yield return _modules[i];
        }

        ThrowIfRemoved();

        if (_moduleVersion != version)
        {
            throw new InvalidOperationException(
                "Entity modules were modified during enumeration.");
        }
    }

	private Module RemoveModuleAt(int index)
	{
		Module module = _modules[index];

		module.BeginRemoval();

		int moveCount = _moduleCount - index - 1;

		if (moveCount > 0)
		{
			Array.Copy(
				_modules,
				index + 1,
				_modules,
				index,
				moveCount);
		}

		_modules[--_moduleCount] = null!;

		OnModuleStructureChanged();

		return module;
	}

	private int FindModuleIndex(Type type)
    {
        for (int i = 0; i < _moduleCount; i++)
        {
            if (_modules[i].GetType() == type)
                return i;
        }

        return -1;
    }

    private void EnsureModuleCapacity(int required)
    {
        if (_modules.Length >= required)
            return;

        int capacity = _modules.Length == 0
            ? 4
            : _modules.Length * 2;

        if (capacity < required)
            capacity = required;

        Array.Resize(ref _modules, capacity);
    }

    private void OnModuleStructureChanged()
    {
        IncrementModuleVersion();

        if (_state == EntityState.Active)
            _scene!.NotifyStructureChanged();
    }

    private void IncrementModuleVersion()
    {
        unchecked
        {
            _moduleVersion++;
        }
    }

    private void EnsureActive()
    {
        ThrowIfRemoved();

        if (_state != EntityState.Active)
        {
            throw new InvalidOperationException(
                $"Entity '{_name}' is being removed and cannot be structurally modified.");
        }
    }

    private void ThrowIfRemoved()
    {
        if (_state != EntityState.Removed)
            return;

        throw new ObjectDisposedException(
            $"Entity '{_name}' ({_id})",
            $"Entity '{_name}' has been removed from its Scene. Its lifecycle has ended, and it can no longer be accessed.");
    }

    private enum EntityState
    {
        Active,
        Removing,
        Removed
    }
}
