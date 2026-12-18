namespace Veonex.Core;

public sealed class Entity
{
	private Module[] _modules = Array.Empty<Module>();

	private int _moduleCount;
	private int _moduleVersion;

	private bool _isInScene = true;

	public Guid Id { get; } = Guid.NewGuid();


	internal Entity(Scene scene, string name)
	{
		Scene = scene;
		Name = name;
	}


	public Scene Scene { get; }


	public string Name { get; private set; }


	internal int ModuleCount => _moduleCount;

	internal int ModuleVersion => _moduleVersion;


	internal Module GetModuleAt(int index)
	{
		return _modules[index];
	}


	internal void SetName(string name)
	{
		Name = name;
	}


	internal void DetachFromScene()
	{
		_isInScene = false;
	}


	public void Rename(string name)
	{
		Scene.Rename(this, name);
	}


	public T Add<T>()
		where T : Module, new()
	{
		var type = typeof(T);

		if (FindModuleIndex(type) >= 0)
			throw new InvalidOperationException(
				$"Entity already contains module {type.Name}.");

		EnsureModuleCapacity(_moduleCount + 1);

		var module = new T
		{
			Entity = this
		};

		_modules[_moduleCount++] = module;

		OnModuleStructureChanged();

		module.OnAdded();

		return module;
	}


	public bool Has<T>()
		where T : Module
	{
		return FindModuleIndex(typeof(T)) >= 0;
	}


	public T Get<T>()
		where T : Module
	{
		int index = FindModuleIndex(typeof(T));

		if (index >= 0)
			return (T)_modules[index];

		throw new InvalidOperationException(
			$"Entity does not contain module {typeof(T).Name}.");
	}


	public bool Remove<T>()
		where T : Module
	{
		int index = FindModuleIndex(typeof(T));

		if (index < 0)
			return false;

		var module = _modules[index];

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

		module.OnRemoved();

		return true;
	}


	// Retained for other internal consumers; the Scene hot path uses indexed access.
	internal IEnumerable<Module> Modules => EnumerateModules();


	private IEnumerable<Module> EnumerateModules()
	{
		int version = _moduleVersion;

		for (int i = 0; i < _moduleCount; i++)
		{
			if (_moduleVersion != version)
				throw new InvalidOperationException(
					"Entity modules were modified during enumeration.");

			yield return _modules[i];
		}

		if (_moduleVersion != version)
			throw new InvalidOperationException(
				"Entity modules were modified during enumeration.");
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
		unchecked
		{
			_moduleVersion++;
		}

		if (_isInScene)
			Scene.NotifyStructureChanged();
	}
}