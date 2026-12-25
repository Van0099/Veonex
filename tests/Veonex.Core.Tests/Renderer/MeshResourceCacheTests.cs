using Veonex.Core;
using Veonex.Mathematics;
using Veonex.Render;

namespace Veonex.Core.Tests;

public sealed class MeshResourceCacheTests
{
    [Fact]
    public void Acquire_ReturnsCachedResourceForSameMesh()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity entity = CreateRendererEntity(scene, "Renderer", mesh);
        using MeshResourceCache<FakeResource> cache = CreateCache();

        FakeResource first = cache.Acquire(mesh);
        FakeResource second = cache.Acquire(mesh);

        Assert.Same(first, second);
        Assert.Equal(1, cache.LiveMeshResourceCount);
        Assert.Equal(1, cache.LiveGpuMeshBufferCount);
        Assert.Equal(1L, cache.ResourceAcquireCount);
        Assert.Equal(1L, cache.CacheMissCount);
        Assert.Equal(1L, cache.CacheHitCount);

        scene.Remove(entity);
        cache.ProcessPendingReleases(1);
        cache.RetireCompleted(0);
    }

    [Fact]
    public void SharedMesh_RemainsLiveUntilFinalReferenceAndSubmissionComplete()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity first = CreateRendererEntity(scene, "First", mesh);
        Entity second = CreateRendererEntity(scene, "Second", mesh);
        using MeshResourceCache<FakeResource> cache = CreateCache();

        FakeResource resource = cache.Acquire(mesh);
        cache.MarkUsed(mesh, 5);

        scene.Remove(first);
        cache.ProcessPendingReleases(1);

        Assert.Equal(1, mesh.ReferenceCount);
        Assert.Equal(1, cache.LiveMeshResourceCount);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
        Assert.Equal(0, resource.DisposeCount);

        scene.Remove(second);
        cache.ProcessPendingReleases(2);

        Assert.Equal(0, cache.LiveMeshResourceCount);
        Assert.Equal(1, cache.PendingGpuDisposalCount);
        Assert.Equal(1, cache.PendingGpuBufferCount);
        Assert.Equal(256L, cache.PendingGpuDisposalBytes);
        Assert.Equal(0, resource.DisposeCount);

        cache.RetireCompleted(4);

        Assert.Equal(1, cache.PendingGpuDisposalCount);
        Assert.Equal(0, resource.DisposeCount);

        cache.RetireCompleted(5);

        Assert.Equal(0, cache.PendingGpuDisposalCount);
        Assert.Equal(1, resource.DisposeCount);
        Assert.Equal(1L, cache.ResourceReleaseCount);
    }

    [Fact]
    public void ReacquiringPendingMesh_RestoresSameResourceWithoutDisposal()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity first = CreateRendererEntity(scene, "First", mesh);
        Entity second = CreateRendererEntity(scene, "Second", null);
        using MeshResourceCache<FakeResource> cache = CreateCache();

        FakeResource resource = cache.Acquire(mesh);

        first.Get<MeshRenderer>().Mesh = null;
        cache.ProcessPendingReleases(1);

        Assert.Equal(1, cache.PendingGpuDisposalCount);

        second.Get<MeshRenderer>().Mesh = mesh;
        FakeResource reacquired = cache.Acquire(mesh);

        Assert.Same(resource, reacquired);
        Assert.Equal(1, cache.LiveMeshResourceCount);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
        Assert.Equal(0, resource.DisposeCount);

        cache.RetireCompleted(ulong.MaxValue);

        Assert.Equal(0, resource.DisposeCount);
        Assert.Equal(1, cache.LiveMeshResourceCount);

        second.Get<MeshRenderer>().Mesh = null;
        cache.ProcessPendingReleases(2);
        cache.RetireCompleted(0);

        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void DuplicateRelease_DestroysResourceExactlyOnce()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity entity = CreateRendererEntity(scene, "Renderer", mesh);
        using MeshResourceCache<FakeResource> cache = CreateCache();
        FakeResource resource = cache.Acquire(mesh);

        MeshRenderer renderer = entity.Get<MeshRenderer>();
        renderer.Mesh = null;
        renderer.Mesh = null;

        cache.ProcessPendingReleases(1);
        cache.ProcessPendingReleases(2);
        cache.RetireCompleted(0);

        Assert.Equal(1, resource.DisposeCount);
        Assert.Equal(1L, cache.ResourceReleaseCount);
        Assert.Equal(0, cache.LiveMeshResourceCount);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
    }

    [Fact]
    public void RepeatedAcquireReleaseCycles_KeepCacheCountsBounded()
    {
        Scene scene = new();
        using MeshResourceCache<FakeResource> cache = CreateCache();

        for (int i = 0; i < 256; i++)
        {
            Mesh mesh = CreateMesh($"Mesh_{i}");
            Entity entity = CreateRendererEntity(scene, $"Renderer_{i}", mesh);

            _ = cache.Acquire(mesh);
            scene.Remove(entity);
            cache.ProcessPendingReleases((ulong)i + 1);
            cache.RetireCompleted(0);

            Assert.Equal(0, cache.LiveMeshResourceCount);
            Assert.Equal(0, cache.PendingGpuDisposalCount);
            Assert.Equal(0, cache.LiveGpuMeshBufferCount);
            Assert.Equal(0, cache.PendingGpuBufferCount);
            Assert.Equal(0, cache.EstimatedAllocatedGpuMeshBytes);
            Assert.Equal(0, cache.PendingGpuDisposalBytes);
        }

        Assert.Equal(256L, cache.ResourceAcquireCount);
        Assert.Equal(256L, cache.ResourceReleaseCount);
    }

    [Fact]
    public void PendingResourceAge_TriggersFenceWaitAfterRetentionWindow()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity entity = CreateRendererEntity(scene, "Renderer", mesh);
        using MeshResourceCache<FakeResource> cache = CreateCache();

        _ = cache.Acquire(mesh);
        cache.MarkUsed(mesh, 7);
        scene.Remove(entity);
        cache.ProcessPendingReleases(2);

        Assert.False(cache.ShouldWaitForPendingResources(121));
        Assert.True(cache.ShouldWaitForPendingResources(122));
        Assert.Equal(7UL, cache.RequiredSubmissionSerial);

        cache.RetireCompleted(7);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
    }

    [Fact]
    public void PendingResourceCount_TriggersFenceWaitAtThreshold()
    {
        Scene scene = new();
        using MeshResourceCache<FakeResource> cache = CreateCache();

        for (int i = 0; i < 16; i++)
        {
            Mesh mesh = CreateMesh($"Mesh_{i}");
            Entity entity = CreateRendererEntity(scene, $"Renderer_{i}", mesh);
            _ = cache.Acquire(mesh);
            scene.Remove(entity);
        }

        cache.ProcessPendingReleases(1);

        Assert.Equal(16, cache.PendingGpuDisposalCount);
        Assert.True(cache.ShouldWaitForPendingResources(1));
        cache.RetireCompleted(0);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
    }

    [Fact]
    public void PendingEstimatedBytes_TriggersFenceWaitAtThreshold()
    {
        Scene scene = new();
        using MeshResourceCache<FakeResource> cache = new(
            _ => new FakeResource(8L * 1024 * 1024, 1),
            resource => resource.EstimatedBytes,
            resource => resource.BufferCount);

        for (int i = 0; i < 9; i++)
        {
            Mesh mesh = CreateMesh($"Mesh_{i}");
            Entity entity = CreateRendererEntity(scene, $"Renderer_{i}", mesh);
            _ = cache.Acquire(mesh);
            scene.Remove(entity);
        }

        cache.ProcessPendingReleases(1);

        Assert.Equal(9, cache.PendingGpuDisposalCount);
        Assert.Equal(72L * 1024 * 1024, cache.PendingGpuDisposalBytes);
        Assert.True(cache.ShouldWaitForPendingResources(1));

        cache.RetireCompleted(0);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
        Assert.Equal(0L, cache.PendingGpuDisposalBytes);
    }

    [Fact]
    public void RetireCompleted_AttemptsEveryResourceAndReportsDisposalFailures()
    {
        Scene scene = new();
        using MeshResourceCache<FakeResource> cache = new(
            mesh => new FakeResource(256, 1, throwOnDispose: mesh.Name == "Broken"),
            resource => resource.EstimatedBytes,
            resource => resource.BufferCount);

        FakeResource[] resources = new FakeResource[3];

        for (int i = 0; i < resources.Length; i++)
        {
            string name = i == 1 ? "Broken" : $"Mesh_{i}";
            Mesh mesh = CreateMesh(name);
            Entity entity = CreateRendererEntity(scene, $"Renderer_{i}", mesh);
            resources[i] = cache.Acquire(mesh);
            scene.Remove(entity);
        }

        cache.ProcessPendingReleases(1);

        Assert.Throws<InvalidOperationException>(() => cache.RetireCompleted(0));

        Assert.All(resources, resource => Assert.Equal(1, resource.DisposeCount));
        Assert.Equal(2L, cache.ResourceReleaseCount);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
        Assert.Equal(0, cache.PendingGpuBufferCount);
    }

    [Fact]
    public void Dispose_ReleasesLiveAndPendingResources()
    {
        Scene scene = new();
        Mesh liveMesh = CreateMesh("Live");
        Mesh pendingMesh = CreateMesh("Pending");
        Entity liveEntity = CreateRendererEntity(scene, "LiveRenderer", liveMesh);
        Entity pendingEntity = CreateRendererEntity(scene, "PendingRenderer", pendingMesh);
        MeshResourceCache<FakeResource> cache = CreateCache();

        FakeResource liveResource = cache.Acquire(liveMesh);
        FakeResource pendingResource = cache.Acquire(pendingMesh);
        scene.Remove(pendingEntity);
        cache.ProcessPendingReleases(1);

        Assert.Equal(1, cache.LiveMeshResourceCount);
        Assert.Equal(1, cache.PendingGpuDisposalCount);

        cache.Dispose();

        Assert.Equal(1, liveResource.DisposeCount);
        Assert.Equal(1, pendingResource.DisposeCount);
        Assert.Equal(0, cache.LiveMeshResourceCount);
        Assert.Equal(0, cache.PendingGpuDisposalCount);
        Assert.Equal(0, cache.LiveGpuMeshBufferCount);
        Assert.Equal(0, cache.PendingGpuBufferCount);

        scene.Remove(liveEntity);
    }

    private static MeshResourceCache<FakeResource> CreateCache() =>
        new(
            _ => new FakeResource(256, 1),
            resource => resource.EstimatedBytes,
            resource => resource.BufferCount);

    private static Entity CreateRendererEntity(Scene scene, string name, Mesh? mesh)
    {
        Entity entity = scene.Add(name);
        entity.Add<Transform>();
        entity.Add<MeshRenderer>().Mesh = mesh;
        return entity;
    }

    private static Mesh CreateMesh(string name = "TestMesh") =>
        new(
            name,
            new MeshData(
                [
                    new DVector3(-0.5, -0.5, 0.5),
                    new DVector3(0.5, -0.5, 0.5),
                    new DVector3(0.0, 0.5, 0.5)
                ],
                [0u, 1u, 2u],
                [
                    new DVector3(0.0, 0.0, 1.0),
                    new DVector3(0.0, 0.0, 1.0),
                    new DVector3(0.0, 0.0, 1.0)
                ]));

    private sealed class FakeResource : IDisposable
    {
        public long EstimatedBytes { get; }
        public int BufferCount { get; }
        public int DisposeCount { get; private set; }
        private readonly bool _throwOnDispose;

        public FakeResource(long estimatedBytes, int bufferCount, bool throwOnDispose = false)
        {
            EstimatedBytes = estimatedBytes;
            BufferCount = bufferCount;
            _throwOnDispose = throwOnDispose;
        }

        public void Dispose()
        {
            DisposeCount++;
            if (_throwOnDispose)
                throw new InvalidOperationException("Simulated disposal failure.");
        }
    }
}
