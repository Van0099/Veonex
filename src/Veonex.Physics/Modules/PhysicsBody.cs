using Veonex.Core;

namespace Veonex.Physics;

/// <summary>
/// Makes an entity movable by the physics simulation.
/// An entity with a Collider but without PhysicsBody is stationary.
/// </summary>
public sealed class PhysicsBody : Module
{
    private double _mass = 1.0;
    private double _drag = 0.05;
    private double _angularDrag = 0.05;
    private bool _useGravity = true;
    private bool _freezeRotation;

    public double Mass
    {
        get
        {
            ThrowIfRemoved();
            return _mass;
        }
        set
        {
            ThrowIfRemoved();

            if (!double.IsFinite(value) ||
                value <= 0.0 ||
                value > float.MaxValue)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    "Mass must be finite, greater than zero, and representable as a float.");
            }

            _mass = value;
        }
    }

    /// <summary>
    /// Linear velocity damping. Zero means no drag.
    /// </summary>
    public double Drag
    {
        get
        {
            ThrowIfRemoved();
            return _drag;
        }
        set
        {
            ThrowIfRemoved();
            _drag = ValidateNonNegative(value, nameof(Drag));
        }
    }

    /// <summary>
    /// Angular velocity damping. Zero means no angular drag.
    /// </summary>
    public double AngularDrag
    {
        get
        {
            ThrowIfRemoved();
            return _angularDrag;
        }
        set
        {
            ThrowIfRemoved();
            _angularDrag = ValidateNonNegative(value, nameof(AngularDrag));
        }
    }

    public bool UseGravity
    {
        get
        {
            ThrowIfRemoved();
            return _useGravity;
        }
        set
        {
            ThrowIfRemoved();
            _useGravity = value;
        }
    }

    /// <summary>
    /// Prevents this body from rotating when it collides with other objects.
    /// Useful for upright players and other objects that should not tip over.
    /// </summary>
    public bool FreezeRotation
    {
        get
        {
            ThrowIfRemoved();
            return _freezeRotation;
        }
        set
        {
            ThrowIfRemoved();
            _freezeRotation = value;
        }
    }

    private static double ValidateNonNegative(
        double value,
        string propertyName)
    {
        if (!double.IsFinite(value) || value < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                propertyName,
                "Value must be finite and non-negative.");
        }

        return value;
    }
}
