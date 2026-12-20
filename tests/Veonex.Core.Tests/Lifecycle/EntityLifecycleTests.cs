using Veonex.Core;
using Xunit;

namespace Veonex.Core.Tests;

public sealed class EntityLifecycleTests
{
    [Fact]
    public void Add_MakesModuleVisibleDuringOnAdded_AndCommitsOnSuccess()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");

        VisibilityProbeModule module = entity.Add<VisibilityProbeModule>();

        Assert.True(module.WasVisibleDuringOnAdded);
        Assert.Same(module, entity.Get<VisibilityProbeModule>());
        Assert.True(entity.Has<VisibilityProbeModule>());
    }

    [Fact]
    public void Add_RollsBackRegistrationAndOwnerWhenOnAddedThrows()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");
        ThrowingAddedModule.ShouldThrow = true;
        ThrowingAddedModule.LastInstance = null;

        try
        {
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => entity.Add<ThrowingAddedModule>());

            Assert.Equal("OnAdded failure", exception.Message);

            ThrowingAddedModule failedModule = Assert.IsType<ThrowingAddedModule>(
                ThrowingAddedModule.LastInstance);

            Assert.True(failedModule.WasVisibleDuringOnAdded);
            Assert.False(entity.Has<ThrowingAddedModule>());
            Assert.Throws<InvalidOperationException>(
                () => entity.Get<ThrowingAddedModule>());
            Assert.Throws<ObjectDisposedException>(() => _ = failedModule.Entity);

            ThrowingAddedModule.ShouldThrow = false;
            ThrowingAddedModule addedModule = entity.Add<ThrowingAddedModule>();

            Assert.NotSame(failedModule, addedModule);
            Assert.Same(addedModule, entity.Get<ThrowingAddedModule>());
        }
        finally
        {
            ThrowingAddedModule.ShouldThrow = false;
            ThrowingAddedModule.LastInstance = null;
        }
    }

    [Fact]
    public void Add_RejectsNestedStructuralMutationAndRollsBackOuterAdd()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => entity.Add<NestedAddModule>());

        Assert.Contains("Nested structural changes", exception.Message);
        Assert.False(entity.Has<NestedAddModule>());
        Assert.False(entity.Has<NestedInnerModule>());
    }

    [Fact]
    public void Remove_HidesModuleDuringOnRemoved_AndDetachesOwnerAfterCallback()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");
        RemovalProbeModule module = entity.Add<RemovalProbeModule>();

        Assert.True(entity.Remove<RemovalProbeModule>());

        Assert.True(module.OwnerWasAvailableDuringOnRemoved);
        Assert.False(module.WasRegisteredDuringOnRemoved);
        Assert.False(entity.Has<RemovalProbeModule>());
        Assert.Throws<ObjectDisposedException>(() => _ = module.Entity);
        Assert.False(entity.Remove<RemovalProbeModule>());
    }

    [Fact]
    public void Remove_DetachesModuleEvenWhenOnRemovedThrows()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");
        ThrowingRemovedModule module = entity.Add<ThrowingRemovedModule>();

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => entity.Remove<ThrowingRemovedModule>());

        Assert.Equal("OnRemoved failure", exception.Message);
        Assert.False(entity.Has<ThrowingRemovedModule>());
        Assert.Throws<ObjectDisposedException>(() => _ = module.Entity);

        // A callback failure does not make the removed module reusable or re-register it.
        Assert.False(entity.Remove<ThrowingRemovedModule>());
    }

    [Fact]
    public void SceneRemove_TearsDownModulesInReverseOrderAndContinuesAfterFailures()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");

        TeardownOrder.Calls.Clear();
        TeardownFailureModule.FirstFailure = new InvalidOperationException("Third failed");
        TeardownFailureModule.SecondFailure = new ArgumentException("Second failed");

        TeardownFirstModule first = entity.Add<TeardownFirstModule>();
        TeardownFailureModule second = entity.Add<TeardownFailureModule>();
        TeardownLastModule third = entity.Add<TeardownLastModule>();

        AggregateException exception = Assert.Throws<AggregateException>(
            () => scene.Remove(entity));

        Assert.Equal(
            new[] { "Last", "Second", "First" },
            TeardownOrder.Calls);
        Assert.Collection(
            exception.InnerExceptions,
            item => Assert.Same(TeardownFailureModule.SecondFailure, item),
            item => Assert.Same(TeardownFailureModule.FirstFailure, item));

        Assert.Empty(scene.Entities);
        Assert.Null(scene.Find("Entity"));

        Assert.Throws<ObjectDisposedException>(() => _ = entity.Id);
        Assert.Throws<ObjectDisposedException>(() => _ = entity.Name);
        Assert.Throws<ObjectDisposedException>(() => _ = entity.Scene);
        Assert.Throws<ObjectDisposedException>(() => entity.Has<TeardownFirstModule>());

        Assert.Throws<ObjectDisposedException>(() => _ = first.Entity);
        Assert.Throws<ObjectDisposedException>(() => _ = second.Entity);
        Assert.Throws<ObjectDisposedException>(() => _ = third.Entity);

        Assert.False(scene.Remove(entity));
    }

    [Fact]
    public void SceneRemove_PreservesSingleCallbackExceptionAndStillCompletesTeardown()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");
        ThrowingRemovedModule module = entity.Add<ThrowingRemovedModule>();

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => scene.Remove(entity));

        Assert.Equal("OnRemoved failure", exception.Message);
        Assert.Empty(scene.Entities);
        Assert.Throws<ObjectDisposedException>(() => _ = entity.Name);
        Assert.Throws<ObjectDisposedException>(() => _ = module.Entity);
    }

    [Fact]
    public void Update_RejectsStructuralMutationBeforeItChangesEntity()
    {
        Scene scene = new();
        Entity entity = scene.Add("Entity");
        UpdateMutationModule module = entity.Add<UpdateMutationModule>();

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => scene.Update(1.0 / 60.0));

        Assert.Contains("during Scene.Update", exception.Message);
        Assert.False(entity.Has<ModuleAddedDuringUpdate>());

        // The failed mutation did not corrupt the cache; the next update can proceed.
        module.TryMutation = false;
        scene.Update(1.0 / 60.0);
    }

	[Fact]
	public void Update_RejectsEntityRenameBeforeChangingNameIndex()
	{
		Scene scene = new();

		Entity target = scene.Add("Target");
		Entity updater = scene.Add("Updater");

		updater.Add<RenameTargetDuringUpdateModule>();

		InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
			() => scene.Update(1.0 / 60.0));

		Assert.Contains("during Scene.Update", exception.Message);

		Assert.Same(target, scene.Find("Target"));
		Assert.Null(scene.Find("Renamed"));
	}

	[Fact]
	public void OnAdded_RejectsEntityRenameWithoutChangingNameIndex()
	{
		Scene scene = new();

		Entity owner = scene.Add("Owner");
		Entity target = scene.Add("Target");

		InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
			() => owner.Add<RenameTargetOnAddedModule>());

		Assert.Contains("Nested structural changes", exception.Message);

		Assert.False(owner.Has<RenameTargetOnAddedModule>());
		Assert.Same(target, scene.Find("Target"));
		Assert.Null(scene.Find("Renamed"));
	}

	[Fact]
	public void OnRemoved_RejectsEntityRenameAndStillDetachesModule()
	{
		Scene scene = new();

		Entity owner = scene.Add("Owner");
		Entity target = scene.Add("Target");

		RenameTargetOnRemovedModule module =
			owner.Add<RenameTargetOnRemovedModule>();

		InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
			() => owner.Remove<RenameTargetOnRemovedModule>());

		Assert.Contains("Nested structural changes", exception.Message);

		Assert.False(owner.Has<RenameTargetOnRemovedModule>());
		Assert.Throws<ObjectDisposedException>(() => _ = module.Entity);

		Assert.Same(target, scene.Find("Target"));
		Assert.Null(scene.Find("Renamed"));
	}

	[Fact]
    public void SceneRename_CannotRemoveAnotherEntitiesNameMappingAfterRemoval()
    {
        Scene scene = new();
        Entity removed = scene.Add("SharedName");

        Assert.True(scene.Remove(removed));
        Entity replacement = scene.Add("SharedName");

        Assert.Throws<ObjectDisposedException>(() => removed.Rename("OtherName"));
        Assert.Same(replacement, scene.Find("SharedName"));
        Assert.Null(scene.Find("OtherName"));
    }

	public sealed class RenameTargetDuringUpdateModule : Module
	{
		public override void Update(double deltaTime)
		{
			Entity.Scene.Find("Target")!.Rename("Renamed");
		}
	}

	public sealed class RenameTargetOnAddedModule : Module
	{
		public override void OnAdded()
		{
			Entity.Scene.Find("Target")!.Rename("Renamed");
		}
	}

	public sealed class RenameTargetOnRemovedModule : Module
	{
		public override void OnRemoved()
		{
			Entity.Scene.Find("Target")!.Rename("Renamed");
		}
	}

	public sealed class VisibilityProbeModule : Module
    {
        public bool WasVisibleDuringOnAdded { get; private set; }

        public override void OnAdded()
        {
            WasVisibleDuringOnAdded = Entity.Has<VisibilityProbeModule>() &&
                                      ReferenceEquals(Entity.Get<VisibilityProbeModule>(), this);
        }
    }

    public sealed class ThrowingAddedModule : Module
    {
        public static bool ShouldThrow { get; set; }
        public static ThrowingAddedModule? LastInstance { get; set; }

        public bool WasVisibleDuringOnAdded { get; private set; }

        public ThrowingAddedModule()
        {
            LastInstance = this;
        }

        public override void OnAdded()
        {
            WasVisibleDuringOnAdded = Entity.Has<ThrowingAddedModule>() &&
                                      ReferenceEquals(Entity.Get<ThrowingAddedModule>(), this);

            if (ShouldThrow)
                throw new InvalidOperationException("OnAdded failure");
        }
    }

    public sealed class NestedAddModule : Module
    {
        public override void OnAdded()
        {
            Entity.Add<NestedInnerModule>();
        }
    }

    public sealed class NestedInnerModule : Module
    {
    }

    public sealed class RemovalProbeModule : Module
    {
        public bool OwnerWasAvailableDuringOnRemoved { get; private set; }
        public bool WasRegisteredDuringOnRemoved { get; private set; }

        public override void OnRemoved()
        {
            Entity owner = Entity;
            OwnerWasAvailableDuringOnRemoved = owner.Name == "Entity";
            WasRegisteredDuringOnRemoved = owner.Has<RemovalProbeModule>();
        }
    }

    public sealed class ThrowingRemovedModule : Module
    {
        public override void OnRemoved()
        {
            throw new InvalidOperationException("OnRemoved failure");
        }
    }

    public static class TeardownOrder
    {
        public static List<string> Calls { get; } = [];
    }

    public sealed class TeardownFirstModule : Module
    {
        public override void OnRemoved() => TeardownOrder.Calls.Add("First");
    }

    public sealed class TeardownFailureModule : Module
    {
        public static Exception FirstFailure { get; set; } = new InvalidOperationException();
        public static Exception SecondFailure { get; set; } = new InvalidOperationException();

        public override void OnRemoved()
        {
            TeardownOrder.Calls.Add("Second");
            throw FirstFailure;
        }
    }

    public sealed class TeardownLastModule : Module
    {
        public override void OnRemoved()
        {
            TeardownOrder.Calls.Add("Last");
            throw TeardownFailureModule.SecondFailure;
        }
    }

    public sealed class ModuleAddedDuringUpdate : Module
    {
    }

    public sealed class UpdateMutationModule : Module
    {
        public bool TryMutation { get; set; } = true;

        public override void Update(double deltaTime)
        {
            if (TryMutation)
                Entity.Add<ModuleAddedDuringUpdate>();
        }
    }
}
