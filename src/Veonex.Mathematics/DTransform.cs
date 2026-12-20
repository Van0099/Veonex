
namespace Veonex.Mathematics;

public sealed class DTransform
{
	private DQuaternion _rotation = DQuaternion.Identity;

	public DVector3 Position { get; set; }

	public DQuaternion Rotation
	{
		get => _rotation;
		set => _rotation = value.Normalized();
	}

	public DVector3 Scale { get; set; } = DVector3.One;

	public DTransform()
	{
	}

	public DTransform(
		DVector3 position,
		DQuaternion rotation,
		DVector3 scale)
	{
		Position = position;
		Rotation = rotation;
		Scale = scale;
	}

	public DMatrix4x4 ToMatrix()
		=> DMatrix4x4.CreateWorld(
			Position,
			Rotation,
			Scale);

	public DMatrix4x4 ToMatrixRelativeTo(in DVector3 origin)
		=> DMatrix4x4.CreateWorld(
			Position - origin,
			Rotation,
			Scale);

	public override string ToString()
		=> $"Position={Position}, Rotation={Rotation}, Scale={Scale}";
}