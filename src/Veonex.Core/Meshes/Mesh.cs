namespace Veonex.Core;

public sealed class Mesh
{
    private int _referenceCount;

    public Guid Id { get; }

    public string Name { get; set; }

    /// <summary>
    /// CPU geometry owned by this Mesh object. The managed data remains alive while
    /// the Mesh itself is reachable; renderer references only control GPU residency.
    /// </summary>
    public MeshData Data { get; }

    internal int ReferenceCount => Volatile.Read(ref _referenceCount);

    internal event Action<Mesh>? LastReferenceReleased;

    public Mesh(
        string name,
        MeshData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        Id = Guid.NewGuid();

        Name = string.IsNullOrWhiteSpace(name)
            ? $"Mesh_{Id}"
            : name;

        Data = data;
    }

    internal void AcquireReference()
    {
        int newCount = Interlocked.Increment(ref _referenceCount);
        if (newCount <= 0)
        {
            Interlocked.Decrement(ref _referenceCount);
            throw new InvalidOperationException(
                $"Mesh {Id} reference count overflowed.");
        }
    }

    internal void ReleaseReference()
    {
        int newCount = Interlocked.Decrement(ref _referenceCount);
        if (newCount < 0)
        {
            Interlocked.Increment(ref _referenceCount);
            throw new InvalidOperationException(
                $"Mesh {Id} was released without a matching reference acquisition.");
        }

        if (newCount == 0)
            LastReferenceReleased?.Invoke(this);
    }

    public override string ToString()
        => $"{Name} ({Id})";
}
