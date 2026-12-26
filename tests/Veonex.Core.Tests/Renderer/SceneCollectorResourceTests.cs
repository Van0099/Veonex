using System.Numerics;
using Veonex.Core;
using Veonex.Mathematics;
using Veonex.Render;

namespace Veonex.Core.Tests;

public sealed class SceneCollectorResourceTests
{
    [Fact]
    public void BoundsAndBatches_AreReleasedAfterFinalMeshReference()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity entity = CreateRendererEntity(scene, "Renderer", mesh);
        SceneCollector collector = new(_ => false);

        Collect(collector, scene);
        collector.CollectShadowCasters(
            scene,
            0.0,
            0.0,
            0.0,
            Matrix4x4.Identity);

        Assert.Equal(1, collector.MeshBoundsCacheEntryCount);
        Assert.Single(collector.OpaqueBatches);
        Assert.Single(collector.ShadowBatches);

        scene.Remove(entity);
        collector.ProcessPendingMeshReleases();

        Assert.Equal(0, collector.MeshBoundsCacheEntryCount);
        Assert.Equal(1L, collector.MeshBoundsCacheReleaseCount);
        Assert.Empty(collector.OpaqueBatches);
        Assert.Empty(collector.ShadowBatches);
    }

    [Fact]
    public void SharedMeshBounds_RemainCachedUntilLastRendererIsRemoved()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity first = CreateRendererEntity(scene, "First", mesh);
        Entity second = CreateRendererEntity(scene, "Second", mesh);
        SceneCollector collector = new(_ => false);

        Collect(collector, scene);
        Assert.Equal(1, collector.MeshBoundsCacheEntryCount);

        scene.Remove(first);
        collector.ProcessPendingMeshReleases();

        Assert.Equal(1, collector.MeshBoundsCacheEntryCount);
        Assert.Equal(0L, collector.MeshBoundsCacheReleaseCount);

        scene.Remove(second);
        collector.ProcessPendingMeshReleases();

        Assert.Equal(0, collector.MeshBoundsCacheEntryCount);
        Assert.Equal(1L, collector.MeshBoundsCacheReleaseCount);
    }

    [Fact]
    public void TransparentBatches_AreReleasedAfterFinalMeshReference()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        Entity entity = scene.Add("TransparentRenderer");
        entity.Add<Transform>();

        MeshRenderer renderer = entity.Add<MeshRenderer>();
        renderer.Mesh = mesh;
        renderer.Material = new Material(
            "TransparentMaterial",
            "Basic",
            new DVector4(1.0, 1.0, 1.0, 1.0),
            useAlphaBlending: true);

        SceneCollector collector = new(_ => false);
        Collect(collector, scene);

        Assert.Single(collector.SortedTransparentBatches);

        scene.Remove(entity);
        collector.ProcessPendingMeshReleases();

        Assert.Empty(collector.SortedTransparentBatches);
        Assert.Equal(0, collector.MeshBoundsCacheEntryCount);
    }

    [Fact]
    public void RepeatedCreateRemoveCycles_DoNotGrowBoundsCache()
    {
        Scene scene = new();
        SceneCollector collector = new(_ => false);

        for (int i = 0; i < 256; i++)
        {
            Mesh mesh = CreateMesh($"Mesh_{i}");
            Entity entity = CreateRendererEntity(scene, $"Renderer_{i}", mesh);

            Collect(collector, scene);
            Assert.Equal(1, collector.MeshBoundsCacheEntryCount);

            scene.Remove(entity);
            collector.ProcessPendingMeshReleases();

            Assert.Equal(0, collector.MeshBoundsCacheEntryCount);
            Assert.Empty(collector.OpaqueBatches);
        }

        Assert.Equal(256L, collector.MeshBoundsCacheReleaseCount);
    }

    [Fact]
    public void MultiMeshSpatialChunks_CullOffscreenChunksAndKeepVisibleInstances()
    {
        Scene scene = new();
        Entity entity = scene.Add("MultiMeshRenderer");
        Transform transform = entity.Add<Transform>();
        transform.Position = new DVector3(64.0, 0.0, 0.0);

        MultiMeshRenderer renderer = entity.Add<MultiMeshRenderer>();
        Mesh mesh = CreateMesh();
        Material material = new(
            "MultiMeshMaterial",
            "Basic",
            new DVector4(1.0, 1.0, 1.0, 1.0));
        MultiMeshBatch batch = renderer.CreateBatch(mesh, material, 512);

        batch.Add(new MultiMeshInstance(
            new Vector3(-64.0f, 0.0f, 0.0f),
            Quaternion.Identity,
            Vector3.One));

        for (int i = 0; i < 511; i++)
        {
            batch.Add(new MultiMeshInstance(
                new Vector3(64.0f + i * 16.0f, 0.0f, 0.0f),
                Quaternion.Identity,
                Vector3.One));
        }

        SceneCollector collector = new(_ => false);
        Collect(collector, scene);

        Assert.Equal(1, collector.VisibleInstanceCount);
        Assert.Equal(1, collector.OpaqueInstanceCount);

        batch.Set(
            0,
            new MultiMeshInstance(
                new Vector3(10_000.0f, 0.0f, 0.0f),
                Quaternion.Identity,
                Vector3.One));
        batch.Set(
            1,
            new MultiMeshInstance(
                new Vector3(-64.0f, 0.0f, 0.0f),
                Quaternion.Identity,
                Vector3.One));

        Collect(collector, scene);
        Assert.Equal(1, collector.VisibleInstanceCount);
        Assert.Equal(1, collector.OpaqueInstanceCount);
        Assert.Equal(
            1,
            collector.CollectShadowCasters(
                scene,
                0.0,
                0.0,
                0.0,
                Matrix4x4.Identity));

        Collect(collector, scene);
        Assert.Equal(1, collector.VisibleInstanceCount);

        scene.Remove(entity);
        collector.ProcessPendingMeshReleases();
    }

    private static void Collect(SceneCollector collector, Scene scene)
    {
        collector.CollectVisibleInstances(
            scene,
            0.0,
            0.0,
            0.0,
            Vector3.UnitZ,
            Matrix4x4.Identity);
        collector.SortTransparentBatches();
    }

    private static Entity CreateRendererEntity(Scene scene, string name, Mesh mesh)
    {
        Entity entity = scene.Add(name);
        entity.Add<Transform>();
        MeshRenderer renderer = entity.Add<MeshRenderer>();
        renderer.Mesh = mesh;
        renderer.Material = new Material(
            "TestMaterial",
            "Basic",
            new DVector4(1.0, 1.0, 1.0, 1.0));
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
}
