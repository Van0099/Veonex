using Veonex.Mathematics;

namespace Veonex.Core;

public enum LightType
{
    Directional
}

public sealed class Light : Module
{
    private LightType _type = LightType.Directional;
    private DVector3 _color = new(1.0, 1.0, 1.0);
    private double _intensity = 1.0;
    private bool _enabled = true;

    public LightType Type
    {
        get
        {
            ThrowIfRemoved();
            return _type;
        }
        set
        {
            ThrowIfRemoved();
            _type = value;
        }
    }

    public DVector3 Color
    {
        get
        {
            ThrowIfRemoved();
            return _color;
        }
        set
        {
            ThrowIfRemoved();
            _color = value;
        }
    }

    public double Intensity
    {
        get
        {
            ThrowIfRemoved();
            return _intensity;
        }
        set
        {
            ThrowIfRemoved();
            _intensity = double.IsFinite(value)
                ? Math.Max(0.0, value)
                : 0.0;
        }
    }

    public bool Enabled
    {
        get
        {
            ThrowIfRemoved();
            return _enabled;
        }
        set
        {
            ThrowIfRemoved();
            _enabled = value;
        }
    }

    public DVector3 Direction
    {
        get
        {
            ThrowIfRemoved();
            return Entity.Get<Transform>().Quaternion *
                   new DVector3(0.0, 0.0, 1.0);
        }
    }

    public override void OnAdded()
    {
        if (!Entity.Has<Transform>())
        {
            throw new InvalidOperationException(
                "Light module requires Transform module.");
        }
    }
}
