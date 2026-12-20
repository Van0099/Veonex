using Veonex.Mathematics;

namespace Veonex.Core;

public sealed class Camera : Module
{
    private double _fieldOfView = 60.0;
    private double _nearClip = 0.01;
    private double _farClip = 1000.0;
    private double _aspectRatio = 16.0 / 9.0;

    public double FieldOfView
    {
        get
        {
            ThrowIfRemoved();
            return _fieldOfView;
        }
        set
        {
            ThrowIfRemoved();
            _fieldOfView = value;
        }
    }

    public double NearClip
    {
        get
        {
            ThrowIfRemoved();
            return _nearClip;
        }
        set
        {
            ThrowIfRemoved();
            _nearClip = value;
        }
    }

    public double FarClip
    {
        get
        {
            ThrowIfRemoved();
            return _farClip;
        }
        set
        {
            ThrowIfRemoved();
            _farClip = value;
        }
    }

    public double AspectRatio
    {
        get
        {
            ThrowIfRemoved();
            return _aspectRatio;
        }
        set
        {
            ThrowIfRemoved();
            _aspectRatio = value;
        }
    }

    public DMatrix4x4 GetViewMatrix()
    {
        ThrowIfRemoved();

        Transform transform = Entity.Get<Transform>();

        DVector3 position = transform.Position;
        DQuaternion rotation = transform.Quaternion;

        DVector3 forward = rotation * DVector3.Forward;
        DVector3 up = rotation * DVector3.Up;

        return DMatrix4x4.CreateLookTo(
            position,
            forward,
            up);
    }

    public DMatrix4x4 GetProjectionMatrix()
    {
        ThrowIfRemoved();

        return DMatrix4x4.CreatePerspectiveFieldOfView(
            FieldOfView * Math.PI / 180.0,
            AspectRatio,
            NearClip,
            FarClip);
    }
}
