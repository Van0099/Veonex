namespace Veonex.Core;

public sealed class MeshRenderer : Module
{
    private Mesh? _mesh;
    private Material? _material;
    private bool _visible = true;

    public Mesh? Mesh
    {
        get
        {
            ThrowIfRemoved();
            return _mesh;
        }
        set
        {
            ThrowIfRemoved();

            if (ReferenceEquals(_mesh, value))
                return;

            value?.AcquireReference();

            Mesh? previous = _mesh;
            _mesh = value;
            previous?.ReleaseReference();
        }
    }

    public Material? Material
    {
        get
        {
            ThrowIfRemoved();
            return _material;
        }
        set
        {
            ThrowIfRemoved();
            _material = value;
        }
    }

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

    public override void OnAdded()
    {
        if (!Entity.Has<Transform>())
        {
            throw new InvalidOperationException(
                "MeshRenderer requires Transform module.");
        }
    }

    public override void OnRemoved()
    {
        Mesh? mesh = _mesh;
        _mesh = null;
        _material = null;
        mesh?.ReleaseReference();
    }
}
