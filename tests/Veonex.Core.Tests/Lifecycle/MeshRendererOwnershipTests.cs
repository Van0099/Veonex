using Veonex.Core;
using Veonex.Mathematics;

namespace Veonex.Core.Tests;

public sealed class MeshRendererOwnershipTests
{
    [Fact]
    public void MeshAssignment_AcquiresOneReference_AndSameAssignmentIsNoOp()
    {
        Scene scene = new();
        Entity entity = scene.Add("Renderer");
        entity.Add<Transform>();
        MeshRenderer renderer = entity.Add<MeshRenderer>();
        Mesh mesh = CreateMesh();

        renderer.Mesh = mesh;
        renderer.Mesh = mesh;

        Assert.Equal(1, mesh.ReferenceCount);

        renderer.Mesh = null;

        Assert.Equal(0, mesh.ReferenceCount);
    }

    [Fact]
    public void ReplacingMesh_ReleasesPreviousAndAcquiresNext()
    {
        Scene scene = new();
        Entity entity = scene.Add("Renderer");
        entity.Add<Transform>();
        MeshRenderer renderer = entity.Add<MeshRenderer>();
        Mesh previous = CreateMesh("Previous");
        Mesh replacement = CreateMesh("Replacement");

        renderer.Mesh = previous;
        renderer.Mesh = replacement;

        Assert.Equal(0, previous.ReferenceCount);
        Assert.Equal(1, replacement.ReferenceCount);

        scene.Remove(entity);

        Assert.Equal(0, replacement.ReferenceCount);
    }

    [Fact]
    public void SharedMesh_IsReleasedOnlyAfterLastRendererIsRemoved()
    {
        Scene scene = new();
        Mesh mesh = CreateMesh();
        int finalReleaseCount = 0;
        mesh.LastReferenceReleased += _ => finalReleaseCount++;

        Entity first = CreateRendererEntity(scene, "First", mesh);
        Entity second = CreateRendererEntity(scene, "Second", mesh);

        Assert.Equal(2, mesh.ReferenceCount);

        scene.Remove(first);

        Assert.Equal(1, mesh.ReferenceCount);
        Assert.Equal(0, finalReleaseCount);

        scene.Remove(second);

        Assert.Equal(0, mesh.ReferenceCount);
        Assert.Equal(1, finalReleaseCount);
    }

    [Fact]
    public void RemovingMeshRenderer_ReleasesItsReference_AndRepeatedNullAssignmentDoesNotReleaseAgain()
    {
        Scene scene = new();
        Entity entity = scene.Add("Renderer");
        entity.Add<Transform>();
        MeshRenderer renderer = entity.Add<MeshRenderer>();
        Mesh mesh = CreateMesh();
        int finalReleaseCount = 0;
        mesh.LastReferenceReleased += _ => finalReleaseCount++;

        renderer.Mesh = mesh;
        renderer.Mesh = null;
        renderer.Mesh = null;

        Assert.Equal(0, mesh.ReferenceCount);
        Assert.Equal(1, finalReleaseCount);

        Assert.True(entity.Remove<MeshRenderer>());
        Assert.Equal(1, finalReleaseCount);
    }

    private static Entity CreateRendererEntity(Scene scene, string name, Mesh mesh)
    {
        Entity entity = scene.Add(name);
        entity.Add<Transform>();
        entity.Add<MeshRenderer>().Mesh = mesh;
        return entity;
    }

    private static Mesh CreateMesh(string name = "TestMesh")
    {
        return new Mesh(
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
}
