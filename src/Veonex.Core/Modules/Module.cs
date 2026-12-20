namespace Veonex.Core;

public abstract class Module
{
    private Entity? _entity;
    private ModuleState _state;
    private Guid _ownerId;
    private string _ownerName = "Unknown";

    public Entity Entity
    {
        get
        {
            ThrowIfRemoved();

            return _entity ?? throw new InvalidOperationException(
                $"Module {GetType().Name} is not attached to an Entity.");
        }
    }

    public virtual void OnAdded() { }

    public virtual void Update(double deltaTime) { }

    public virtual void OnRemoved() { }

    /// <summary>
    /// Throws when this module's lifecycle has ended.
    /// Derived module properties and methods should call this before accessing state.
    /// </summary>
    protected void ThrowIfRemoved()
    {
        if (_state != ModuleState.Removed)
            return;

        throw new ObjectDisposedException(
            $"{GetType().Name} on Entity '{_ownerName}' ({_ownerId})",
            $"The module has been removed from Entity '{_ownerName}' and can no longer be accessed.");
    }

    internal void Attach(Entity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        if (_state != ModuleState.Unattached || _entity is not null)
        {
            throw new InvalidOperationException(
                $"Module {GetType().Name} has already participated in an Entity lifecycle and cannot be attached again.");
        }

        _entity = entity;
        _ownerId = entity.Identity;
        _ownerName = entity.DiagnosticName;
        _state = ModuleState.Attached;
    }

    internal void BeginRemoval()
    {
        if (_state != ModuleState.Attached || _entity is null)
        {
            throw new InvalidOperationException(
                $"Module {GetType().Name} is not attached and cannot be removed.");
        }

        _state = ModuleState.Removing;
    }

    internal void CompleteRemoval()
    {
        _entity = null;
        _state = ModuleState.Removed;
    }

    private enum ModuleState
    {
        Unattached,
        Attached,
        Removing,
        Removed
    }
}
