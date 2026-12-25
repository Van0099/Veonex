using NeoVeldrid;
using Veonex.Assets;
using Veonex.Render.TextureCompression;

namespace Veonex.Render;

public static class TextureLoader
{
    public static Texture Load(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        string path)
    {
        return Load(
            factory,
            graphicsDevice,
            path,
            out _);
    }

    public static Texture Load(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        string path,
        out bool hasAlpha)
    {
        Texture texture = LoadCore(
            factory,
            graphicsDevice,
            path,
            null,
            out hasAlpha,
            out _);

        try
        {
            graphicsDevice.WaitForIdle();
            return texture;
        }
        catch (Exception waitException)
        {
            try
            {
                texture.Dispose();
            }
            catch (Exception disposalException)
            {
                throw new AggregateException(
                    $"Waiting for texture upload completion failed for '{path}', and the texture could not be disposed.",
                    waitException,
                    disposalException);
            }

            throw;
        }
    }

    public static Texture Load(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        CommandList commandList,
        string path)
    {
        return Load(
            factory,
            graphicsDevice,
            commandList,
            path,
            out _,
            out _);
    }

    public static Texture Load(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        CommandList commandList,
        string path,
        out bool hasAlpha)
    {
        return Load(
            factory,
            graphicsDevice,
            commandList,
            path,
            out hasAlpha,
            out _);
    }

    public static Texture Load(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        CommandList commandList,
        string path,
        out bool hasAlpha,
        out int mipLevels)
    {
        ArgumentNullException.ThrowIfNull(commandList);

        return LoadCore(
            factory,
            graphicsDevice,
            path,
            null,
            out hasAlpha,
            out mipLevels);
    }

    internal static Texture Load(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        CommandList commandList,
        string path,
        GpuTextureCompressor? gpuTextureCompressor,
        out bool hasAlpha,
        out int mipLevels)
    {
        ArgumentNullException.ThrowIfNull(commandList);

        return LoadCore(
            factory,
            graphicsDevice,
            path,
            gpuTextureCompressor,
            out hasAlpha,
            out mipLevels);
    }

    private static Texture LoadCore(
        ResourceFactory factory,
        GraphicsDevice graphicsDevice,
        string path,
        GpuTextureCompressor? gpuTextureCompressor,
        out bool hasAlpha,
        out int mipLevels)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(graphicsDevice);

        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Texture path cannot be empty.", nameof(path));

        DecodedImage image = ImageDecoder.Load(path);
        hasAlpha = image.HasAlpha;

        return TextureProcessor.CreateTexture(
            factory,
            graphicsDevice,
            image,
            path,
            gpuTextureCompressor,
            out mipLevels);
    }
}
