using NeoVeldrid;

namespace Veonex.Render;

public sealed class MeshBuffer : IDisposable
{
    private bool _disposed;

    public DeviceBuffer PositionBuffer { get; }
    public DeviceBuffer? NormalBuffer { get; }
    public DeviceBuffer? UVBuffer { get; }
    public DeviceBuffer IndexBuffer { get; }

    public uint IndexCount { get; }

    /// <summary>
    /// Sum of the requested buffer sizes. This is an allocation estimate, not a
    /// measurement of the physical GPU memory committed by the driver.
    /// </summary>
    public long EstimatedAllocatedBytes { get; }

    public int BufferCount =>
        2 + (NormalBuffer is null ? 0 : 1) + (UVBuffer is null ? 0 : 1);

    public MeshBuffer(
        DeviceBuffer positionBuffer,
        DeviceBuffer indexBuffer,
        uint indexCount,
        DeviceBuffer? normalBuffer = null,
        DeviceBuffer? uvBuffer = null,
        long estimatedAllocatedBytes = 0)
    {
        PositionBuffer = positionBuffer ?? throw new ArgumentNullException(nameof(positionBuffer));
        IndexBuffer = indexBuffer ?? throw new ArgumentNullException(nameof(indexBuffer));
        IndexCount = indexCount;
        NormalBuffer = normalBuffer;
        UVBuffer = uvBuffer;
        EstimatedAllocatedBytes = estimatedAllocatedBytes;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        List<Exception>? failures = null;
        TryDispose(PositionBuffer, ref failures);
        TryDispose(NormalBuffer, ref failures);
        TryDispose(UVBuffer, ref failures);
        TryDispose(IndexBuffer, ref failures);

        if (failures is { Count: 1 })
            throw failures[0];

        if (failures is { Count: > 1 })
        {
            throw new AggregateException(
                "One or more mesh buffers failed to dispose.",
                failures);
        }
    }

    private static void TryDispose(
        DeviceBuffer? buffer,
        ref List<Exception>? failures)
    {
        if (buffer is null)
            return;

        try
        {
            buffer.Dispose();
        }
        catch (Exception exception)
        {
            (failures ??= []).Add(exception);
        }
    }
}
