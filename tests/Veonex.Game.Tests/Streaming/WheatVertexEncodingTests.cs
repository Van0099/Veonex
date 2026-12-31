using Veonex.Game;
using Veonex.Mathematics;

namespace Veonex.Game.Tests.Streaming;

public sealed class WheatVertexEncodingTests
{
	[Fact]
	public void EncodeNormal_PreservesDirectionAndStoresBladeHeightInMagnitude()
	{
		DVector3 sourceNormal = new(0.0, 3.0, 4.0);

		DVector3 baseVertex = WheatVertexEncoding.EncodeNormal(sourceNormal, -0.5);
		DVector3 middleVertex = WheatVertexEncoding.EncodeNormal(sourceNormal, 0.0);
		DVector3 tipVertex = WheatVertexEncoding.EncodeNormal(sourceNormal, 0.5);

		Assert.InRange(Math.Abs(Length(baseVertex) - 1.0), 0.0, 1e-12);
		Assert.InRange(Math.Abs(Length(middleVertex) - 1.5), 0.0, 1e-12);
		Assert.InRange(Math.Abs(Length(tipVertex) - 2.0), 0.0, 1e-12);

		Assert.InRange(Math.Abs(baseVertex.X - middleVertex.X / 1.5), 0.0, 1e-12);
		Assert.InRange(Math.Abs(baseVertex.Y - middleVertex.Y / 1.5), 0.0, 1e-12);
		Assert.InRange(Math.Abs(baseVertex.Z - middleVertex.Z / 1.5), 0.0, 1e-12);
	}

	[Fact]
	public void EncodeNormal_ClampsHeightWeightToTheSupportedRange()
	{
		DVector3 normal = new(0.0, 1.0, 0.0);

		Assert.InRange(Math.Abs(Length(WheatVertexEncoding.EncodeNormal(normal, -10.0)) - 1.0), 0.0, 1e-12);
		Assert.InRange(Math.Abs(Length(WheatVertexEncoding.EncodeNormal(normal, 10.0)) - 2.0), 0.0, 1e-12);
	}

	[Fact]
	public void EncodeNormal_RejectsInvalidVertexData()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() =>
			WheatVertexEncoding.EncodeNormal(DVector3.Zero, 0.0));
		Assert.Throws<ArgumentOutOfRangeException>(() =>
			WheatVertexEncoding.EncodeNormal(new DVector3(0.0, 1.0, 0.0), double.NaN));
	}

	private static double Length(DVector3 value) =>
		Math.Sqrt(value.X * value.X + value.Y * value.Y + value.Z * value.Z);
}
