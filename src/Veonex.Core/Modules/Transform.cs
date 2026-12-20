using Veonex.Mathematics;

namespace Veonex.Core;

public sealed class Transform : Module
{
    private DVector3 _position = DVector3.Zero;
    private DQuaternion _rotation = DQuaternion.Identity;
    private DVector3 _scale = DVector3.One;

    private DMatrix4x4 _localMatrix;

    public Transform()
    {
        UpdateMatrix();
    }

    public DVector3 Position
    {
        get
        {
            ThrowIfRemoved();
            return _position;
        }
        set
        {
            ThrowIfRemoved();
            _position = value;
            UpdateMatrix();
        }
    }

    public DVector3 Rotation
    {
        get
        {
            ThrowIfRemoved();
            return _rotation.ToEulerDegrees();
        }
        set
        {
            ThrowIfRemoved();
            _rotation = DQuaternion.CreateFromEulerDegrees(value);
            UpdateMatrix();
        }
    }

    public DQuaternion Quaternion
    {
        get
        {
            ThrowIfRemoved();
            return _rotation;
        }
        set
        {
            ThrowIfRemoved();
            _rotation = value.Normalized();
            UpdateMatrix();
        }
    }

    public DVector3 Scale
    {
        get
        {
            ThrowIfRemoved();
            return _scale;
        }
        set
        {
            ThrowIfRemoved();
            _scale = value;
            UpdateMatrix();
        }
    }

    public DMatrix4x4 LocalMatrix
    {
        get
        {
            ThrowIfRemoved();
            return _localMatrix;
        }
    }

    private void UpdateMatrix()
    {
        _localMatrix = DMatrix4x4.CreateWorld(
            _position,
            _rotation,
            _scale);
    }
}
