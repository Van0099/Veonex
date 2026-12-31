using Veonex.Core;
using PhysicsWorld = Veonex.Physics.Physics;

namespace Veonex.Physics.Tests;

public sealed class PhysicsSmokeTests
{
	[Fact]
	public void Update_EmptyScene_LeavesColliderAndBodyCountsAtZero()
	{
		using PhysicsWorld physics = new();
		Scene scene = new();

		physics.Update(scene, 1.0 / 60.0);

		Assert.Equal(0, physics.ColliderCount);
		Assert.Equal(0, physics.BodyCount);
	}
}
