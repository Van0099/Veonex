
using NeoVeldrid;
using SDL;
using System.Numerics;
using System.Runtime.InteropServices;
using Veonex.Core;
using Veonex.Mathematics;
using UIDocument = Veonex.UI.UIDocument;
using Veonex.Core.Logging;
using Veonex.Render.TextureCompression;
#if VEONEX_RENDER_DIAGNOSTICS
using Veonex.Render.Diagnostics;
#endif

namespace Veonex.Render;

public sealed class WindowParameters
{
	public int Width { get; init; } = 1280;
	public int Height { get; init; } = 720;
	public string Title { get; init; } = "Veonex";
	public bool VSync { get; init; } = false;
	public bool Resizable { get; init; } = true;
	public bool Fullscreen { get; init; } = false;
}

public sealed unsafe class RenderBackend : IDisposable
{
	private readonly record struct SubmittedFrameFence(ulong Serial, Fence Fence);

	private readonly WindowParameters _parameters;
	private readonly SDL_Window* _window;

	private readonly GraphicsDevice _graphicsDevice;
	private readonly CommandList _commandList;
	private readonly CommandList _textureUploadCommandList;

	private readonly GpuTextureCompressor? _gpuTextureCompressor;

	private readonly SceneCollector _sceneCollector;
	private readonly RenderDiagnostics _diagnostics = new();

	private readonly Dictionary<string, ShaderProgramResources> _shaderCache =
		new(ShaderPathComparer);

	private readonly Dictionary<string, string> _resolvedShaderPaths =
		new(StringComparer.Ordinal);

	private readonly string _defaultShaderPath;

	private readonly Shader[] _skyShaders;
	private readonly Pipeline _skyPipeline;

	private readonly ResourceLayout _skyLayout;
	private readonly DeviceBuffer _skyBuffer;
	private readonly ResourceSet _skyResourceSet;

	private const int ShadowMapSize = 4096;
	private const float MaximumShadowDistance = 80f;

	private readonly Sampler _linearSampler;
	private readonly Sampler _textureSampler;
	private readonly Sampler _shadowSampler;

	private readonly Texture _whiteTexture;
	private readonly Texture? _shadowTexture;
	private readonly TextureView _shadowTextureView;
	private readonly Framebuffer? _shadowFramebuffer;

	private bool _shadowMapSupported;

	private Shader[]? _shadowShaders;
	private Pipeline? _shadowPipeline;

	private readonly ResourceLayout _cameraLayout;
	private readonly DeviceBuffer _cameraBuffer;
	private readonly ResourceSet _cameraResourceSet;

	private readonly DeviceBuffer _occlusionCameraBuffer;
	private readonly ResourceSet _occlusionCameraResourceSet;

	private readonly DeviceBuffer _shadowCameraBuffer;
	private readonly ResourceSet _shadowCameraResourceSet;

	private readonly DeviceBuffer _shadowMatrixBuffer;
	private readonly ResourceLayout _materialLayout;

	private readonly ResourceLayout _lightingLayout;
	private readonly DeviceBuffer _lightingBuffer;
	private readonly ResourceSet _lightingResourceSet;

	private readonly MeshResourceCache<MeshBuffer> _meshCache;
	private readonly Dictionary<Guid, MaterialResources> _materialCache = [];

	private readonly Queue<SubmittedFrameFence> _inFlightFrameFences = [];
	private readonly Dictionary<Guid, Mesh> _meshesUsedThisFrame = [];

	private ulong _submittedFrameSerial;
	private ulong _completedFrameSerial;
	private ulong _renderFrameSerial;

	private const int MaximumFramesInFlight = 3;

	private readonly Dictionary<string, Texture> _textureCache =
		new(ShaderPathComparer);

	private readonly Dictionary<string, bool> _textureAlphaCache =
		new(ShaderPathComparer);

	private DeviceBuffer? _shadowInstanceBuffer;
	private int _shadowInstanceBufferCapacity;

	private RenderInstanceData[] _shadowInstanceUploadData =
		new RenderInstanceData[1];

	private DeviceBuffer? _instanceBuffer;
	private int _instanceBufferCapacity;

	private RenderInstanceData[] _instanceUploadData =
		new RenderInstanceData[1];

	private RenderOcclusionInstanceData[] _occlusionUploadData =
		new RenderOcclusionInstanceData[1];

	private bool _occlusionCullingSupported;

	private Shader[]? _occlusionDepthShaders;
	private Shader? _hiZCopyShader;
	private Shader? _hiZDownsampleShader;
	private Shader? _occlusionCullShader;

	private Pipeline? _occlusionDepthPipeline;
	private Pipeline? _hiZCopyPipeline;
	private Pipeline? _hiZDownsamplePipeline;
	private Pipeline? _occlusionCullPipeline;

	private ResourceLayout? _occlusionBuildLayout;
	private ResourceLayout? _occlusionCullLayout;

	private DeviceBuffer? _occlusionCullParametersBuffer;
	private DeviceBuffer? _occlusionMetadataBuffer;
	private DeviceBuffer? _occlusionVisibleInstanceBuffer;
	private DeviceBuffer? _occlusionIndirectBuffer;

	private int _occlusionBufferCapacity;

	private IndirectDrawIndexedArguments[] _occlusionIndirectUploadData =
		new IndirectDrawIndexedArguments[1];

	private ResourceSet? _occlusionCullResourceSet;

	private Texture? _occlusionDepthTexture;
	private Texture? _hiZTexture;

	private TextureView? _occlusionDepthView;
	private TextureView? _hiZFullView;

	private TextureView[] _hiZMipViews = [];

	private Framebuffer? _occlusionFramebuffer;

	private ResourceSet? _hiZCopyResourceSet;
	private ResourceSet[] _hiZDownsampleResourceSets = [];

	private int _occlusionTextureWidth;
	private int _occlusionTextureHeight;

	private readonly UIRenderer _uiRenderer;

	private int _renderWidth;
	private int _renderHeight;

	private bool _fullscreen;

	public bool MouseCaptured { get; private set; }

	private bool _disposed;
	private long _lastDrawCallLogTime;

#if VEONEX_RENDER_DIAGNOSTICS
	/// <summary>
	/// Statistics for the most recently completed frame.
	/// Available only when VEONEX_RENDER_DIAGNOSTICS is enabled at build time.
	/// </summary>
	public RenderStatistics LastFrameStatistics =>
		_diagnostics.LastFrameStatistics;
#endif

	public ResourceFactory Factory =>
		_graphicsDevice.ResourceFactory;

	private sealed class FrameContext
	{
		public required Matrix4x4 ViewProjection;
		public required Matrix4x4 OcclusionViewProjection;
		public required Matrix4x4 InverseViewProjection;

		public required int TotalInstanceCount;
		public required int OpaqueInstanceCount;
		public required bool UseOcclusionCulling;

		public int SkyDrawCalls;
		public int ShadowDrawCalls;
		public int OpaqueDrawCalls;
		public int TransparentDrawCalls;

		public int ShadowInstanceCount;

		public bool ShadowsEnabled;

		public Matrix4x4 ShadowViewProjection = Matrix4x4.Identity;

		public bool HasVisibleInstances =>
			TotalInstanceCount > 0;
	}

	private static readonly int InstanceDataSize =
		Marshal.SizeOf<RenderInstanceData>();

	private static readonly int OcclusionInstanceDataSize =
		Marshal.SizeOf<RenderOcclusionInstanceData>();

	private static readonly int IndexedIndirectCommandSize =
		Marshal.SizeOf<IndirectDrawIndexedArguments>();

	[StructLayout(LayoutKind.Sequential)]
	private struct OcclusionCullParameters
	{
		public Matrix4x4 ViewProjection;

		public Vector4 HiZInfo;
		public Vector4 ClipInfo;

		public OcclusionCullParameters(
			Matrix4x4 viewProjection,
			int width,
			int height,
			int mipLevels,
			int instanceCount,
			bool clipSpaceYInverted)
		{
			ViewProjection = viewProjection;

			HiZInfo = new Vector4(
				width,
				height,
				mipLevels,
				instanceCount);

			ClipInfo = new Vector4(
				clipSpaceYInverted ? 1f : 0f,
				0f,
				0f,
				0f);
		}
	}

	private sealed class MaterialResources : IDisposable
	{
		public DeviceBuffer Buffer { get; }

		public ResourceSet ResourceSet { get; private set; }

		public string? TexturePath { get; private set; }

		public MaterialBuffer LastUploadedBuffer { get; set; }

		public bool HasUploadedBuffer { get; set; }

		public MaterialResources(
			DeviceBuffer buffer,
			ResourceSet resourceSet,
			string? texturePath)
		{
			Buffer = buffer;
			ResourceSet = resourceSet;
			TexturePath = texturePath;
		}

		public void ReplaceTextureResource(
			ResourceSet newResourceSet,
			string? texturePath)
		{
			ResourceSet oldResourceSet = ResourceSet;

			ResourceSet = newResourceSet;
			TexturePath = texturePath;

			oldResourceSet.Dispose();
		}

		public void Dispose()
		{
			List<Exception>? failures = null;
			TryDisposeResource(ResourceSet, ref failures);
			TryDisposeResource(Buffer, ref failures);
			ThrowCleanupFailures("Material resources failed to dispose.", failures);
		}
	}

	/// <summary>
	/// Owns the GPU shaders and the opaque/transparent pipelines for one .ves file.
	/// </summary>
	private sealed class ShaderProgramResources : IDisposable
	{
		public string Path { get; }

		public Shader[] Shaders { get; }

		public Pipeline OpaquePipeline { get; }
		public Pipeline TransparentPipeline { get; }

		public ShaderProgramResources(
			string path,
			Shader[] shaders,
			Pipeline opaquePipeline,
			Pipeline transparentPipeline)
		{
			Path = path;
			Shaders = shaders;

			OpaquePipeline = opaquePipeline;
			TransparentPipeline = transparentPipeline;
		}

		public void Dispose()
		{
			List<Exception>? failures = null;
			TryDisposeResource(TransparentPipeline, ref failures);
			TryDisposeResource(OpaquePipeline, ref failures);

			foreach (Shader shader in Shaders)
				TryDisposeResource(shader, ref failures);

			ThrowCleanupFailures("Shader program resources failed to dispose.", failures);
		}
	}

	private static void TryDisposeResource(
		IDisposable? resource,
		ref List<Exception>? failures)
	{
		if (resource is null)
			return;

		try
		{
			resource.Dispose();
		}
		catch (Exception exception)
		{
			(failures ??= []).Add(exception);
		}
	}

	private static void ThrowCleanupFailures(
		string message,
		List<Exception>? failures)
	{
		if (failures is { Count: 1 })
			throw failures[0];

		if (failures is { Count: > 1 })
			throw new AggregateException(message, failures);
	}

	private static readonly StringComparer ShaderPathComparer =
		OperatingSystem.IsWindows()
			? StringComparer.OrdinalIgnoreCase
			: StringComparer.Ordinal;

	[StructLayout(LayoutKind.Sequential)]
	private struct CameraBuffer
	{
		public Matrix4x4 ViewProjection;
		public Vector4 TimeData;

		public CameraBuffer(
			Matrix4x4 viewProjection,
			float time = 0f)
		{
			ViewProjection = viewProjection;
			TimeData = new Vector4(time, 0f, 0f, 0f);
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct MaterialBuffer : IEquatable<MaterialBuffer>
	{
		public Vector4 AlbedoColor;
		public Vector4 EmissionColor;

		public Vector4 Parameters;
		public Vector4 TextureTransform;

		public MaterialBuffer(
			Vector4 albedoColor,
			float opacity,
			Vector4 emissionColor,
			float emissionStrength,
			bool textureTiling,
			Vector2 tiling,
			Vector2 offset)
		{
			AlbedoColor = albedoColor;
			EmissionColor = emissionColor;

			Parameters = new Vector4(
				opacity,
				emissionStrength,
				textureTiling ? 1f : 0f,
				0f);

			TextureTransform = new Vector4(
				tiling.X,
				tiling.Y,
				offset.X,
				offset.Y);
		}

		public bool Equals(MaterialBuffer other) =>
			AlbedoColor.Equals(other.AlbedoColor) &&
			EmissionColor.Equals(other.EmissionColor) &&
			Parameters.Equals(other.Parameters) &&
			TextureTransform.Equals(other.TextureTransform);

		public override bool Equals(object? obj) =>
			obj is MaterialBuffer other && Equals(other);

		public override int GetHashCode() =>
			HashCode.Combine(
				AlbedoColor,
				EmissionColor,
				Parameters,
				TextureTransform);
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct LightingBuffer
	{
		public Vector4 LightDirection;
		public Vector4 LightColorIntensity;
		public Vector4 ShadowParameters;

		public LightingBuffer(
			Vector3 direction,
			Vector3 color,
			float intensity,
			bool shadowsEnabled,
			bool flipShadowY)
		{
			LightDirection = new Vector4(direction, 0.0f);
			LightColorIntensity = new Vector4(color, intensity);

			ShadowParameters = new Vector4(
				shadowsEnabled ? 1f : 0f,
				flipShadowY ? 1f : 0f,
				0.0015f,
				0f);
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct SkyBuffer
	{
		public Matrix4x4 InverseViewProjection;
		public Vector4 Parameters;

		public SkyBuffer(
			Matrix4x4 inverseViewProjection,
			float time)
		{
			InverseViewProjection = inverseViewProjection;
			Parameters = new Vector4(time, 0f, 0f, 0f);
		}
	}

	public RenderBackend(WindowParameters parameters)
	{
		ArgumentNullException.ThrowIfNull(parameters);

		if (parameters.Width <= 0)
			throw new ArgumentOutOfRangeException(nameof(parameters.Width));

		if (parameters.Height <= 0)
			throw new ArgumentOutOfRangeException(nameof(parameters.Height));

		try
		{
			_parameters = parameters;

			_sceneCollector = new SceneCollector(TextureHasAlpha);
			_meshCache = new MeshResourceCache<MeshBuffer>(
				CreateMeshBuffer,
				buffer => buffer.EstimatedAllocatedBytes,
				buffer => buffer.BufferCount);

			_window = CreateWindow();

			(_renderWidth, _renderHeight) = GetWindowPixelSize();

			_fullscreen = _parameters.Fullscreen;

			_graphicsDevice = CreateGraphicsDevice();

			_linearSampler = Factory.CreateSampler(
				new SamplerDescription(
					SamplerAddressMode.Wrap,
					SamplerAddressMode.Wrap,
					SamplerAddressMode.Wrap,
					SamplerFilter.MinLinear_MagLinear_MipLinear,
					null,
					1,
					0,
					uint.MaxValue,
					0,
					SamplerBorderColor.TransparentBlack));

			bool supportsAnisotropy =
				_graphicsDevice.Features.SamplerAnisotropy;

			_textureSampler = Factory.CreateSampler(
				new SamplerDescription(
					SamplerAddressMode.Wrap,
					SamplerAddressMode.Wrap,
					SamplerAddressMode.Wrap,
					supportsAnisotropy
						? SamplerFilter.Anisotropic
						: SamplerFilter.MinLinear_MagLinear_MipLinear,
					null,
					supportsAnisotropy ? 16u : 1u,
					0,
					uint.MaxValue,
					0,
					SamplerBorderColor.TransparentBlack));

			Logger.Info(
				"Textures",
				supportsAnisotropy
					? "Anisotropic filtering enabled (up to 16x)."
					: "Anisotropic filtering unavailable; using trilinear filtering.");

			_shadowSampler = Factory.CreateSampler(
				new SamplerDescription(
					SamplerAddressMode.Clamp,
					SamplerAddressMode.Clamp,
					SamplerAddressMode.Clamp,
					SamplerFilter.MinPoint_MagPoint_MipPoint,
					null,
					1,
					0,
					0,
					0,
					SamplerBorderColor.TransparentBlack));

			_whiteTexture = Factory.CreateTexture(
				TextureDescription.Texture2D(
					1,
					1,
					1,
					1,
					PixelFormat.R8_G8_B8_A8_UNorm,
					TextureUsage.Sampled));

			byte[] whitePixel = [255, 255, 255, 255];

			_graphicsDevice.UpdateTexture(
				_whiteTexture,
				whitePixel,
				0,
				0,
				0,
				1,
				1,
				1,
				0,
				0);

			(Texture? texture, Framebuffer? framebuffer, bool supported) =
				CreateShadowTarget();

			_shadowTexture = texture;
			_shadowFramebuffer = framebuffer;

			_shadowTextureView = Factory.CreateTextureView(
				_shadowTexture ?? _whiteTexture);

			_shadowMapSupported = supported;

			_commandList = Factory.CreateCommandList();
			_textureUploadCommandList = Factory.CreateCommandList();

			_gpuTextureCompressor = null;

			bool supportsCompute =
				_graphicsDevice.Features.ComputeShader;

			bool supportsStructured =
				_graphicsDevice.Features.StructuredBuffer;

			bool supportsBc7 =
				_graphicsDevice.GetPixelFormatSupport(
					PixelFormat.BC7_UNorm,
					TextureType.Texture2D,
					TextureUsage.Sampled);

			Logger.Info(
				"Textures",
				$"GPU BC7 capabilities: Compute={supportsCompute}, " +
				$"StructuredBuffer={supportsStructured}, BC7={supportsBc7}");

			if (supportsCompute && supportsStructured && supportsBc7)
			{
				try
				{
					string bc7shaderPath = Path.Combine(
						AppContext.BaseDirectory,
						"Shaders",
						"BC7Encode.comp");

					_gpuTextureCompressor = new GpuTextureCompressor(
						Factory,
						_graphicsDevice,
						bc7shaderPath);

					Logger.Info(
						"Textures",
						"GPU BC7 Mode 6 compression initialized.");
				}
				catch (Exception ex)
				{
					Logger.Warning(
						"Textures",
						$"GPU BC7 initialization failed: {ex.Message}",
						ex);
				}
			}
			else
			{
				Logger.Warning(
					"Textures",
					"GPU BC7 is unavailable. Check device capabilities.");
			}

			_cameraLayout = Factory.CreateResourceLayout(
				new ResourceLayoutDescription(
					new ResourceLayoutElementDescription(
						"ViewProjection",
						ResourceKind.UniformBuffer,
						ShaderStages.Vertex)));

			_cameraBuffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<CameraBuffer>(),
					BufferUsage.UniformBuffer));

			_cameraResourceSet = Factory.CreateResourceSet(
				new ResourceSetDescription(
					_cameraLayout,
					_cameraBuffer));

			_occlusionCameraBuffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<CameraBuffer>(),
					BufferUsage.UniformBuffer));

			_occlusionCameraResourceSet = Factory.CreateResourceSet(
				new ResourceSetDescription(
					_cameraLayout,
					_occlusionCameraBuffer));

			_shadowCameraBuffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<CameraBuffer>(),
					BufferUsage.UniformBuffer));

			_shadowCameraResourceSet = Factory.CreateResourceSet(
				new ResourceSetDescription(
					_cameraLayout,
					_shadowCameraBuffer));

			_shadowMatrixBuffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<CameraBuffer>(),
					BufferUsage.UniformBuffer));

			_materialLayout = Factory.CreateResourceLayout(
				new ResourceLayoutDescription(
					new ResourceLayoutElementDescription(
						"MaterialColor",
						ResourceKind.UniformBuffer,
						ShaderStages.Fragment),
					new ResourceLayoutElementDescription(
						"AlbedoTexture",
						ResourceKind.TextureReadOnly,
						ShaderStages.Fragment),
					new ResourceLayoutElementDescription(
						"AlbedoSampler",
						ResourceKind.Sampler,
						ShaderStages.Fragment)));

			_lightingLayout = Factory.CreateResourceLayout(
				new ResourceLayoutDescription(
					new ResourceLayoutElementDescription(
						"LightingBuffer",
						ResourceKind.UniformBuffer,
						ShaderStages.Fragment),
					new ResourceLayoutElementDescription(
						"ShadowMap",
						ResourceKind.TextureReadOnly,
						ShaderStages.Fragment),
					new ResourceLayoutElementDescription(
						"ShadowSampler",
						ResourceKind.Sampler,
						ShaderStages.Fragment),
					new ResourceLayoutElementDescription(
						"ShadowMatrixBuffer",
						ResourceKind.UniformBuffer,
						ShaderStages.Vertex)));

			_lightingBuffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<LightingBuffer>(),
					BufferUsage.UniformBuffer));

			_lightingResourceSet = Factory.CreateResourceSet(
				new ResourceSetDescription(
					_lightingLayout,
					_lightingBuffer,
					_shadowTextureView,
					_shadowSampler,
					_shadowMatrixBuffer));

			_skyLayout = Factory.CreateResourceLayout(
				new ResourceLayoutDescription(
					new ResourceLayoutElementDescription(
						"SkyBuffer",
						ResourceKind.UniformBuffer,
						ShaderStages.Fragment)));

			_skyBuffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<SkyBuffer>(),
					BufferUsage.UniformBuffer));

			_skyResourceSet = Factory.CreateResourceSet(
				new ResourceSetDescription(
					_skyLayout,
					_skyBuffer));

			_defaultShaderPath = ResolveShaderPath("Basic");

			_ = GetOrCreateShaderProgram(_defaultShaderPath);

			string skyShaderPath = Path.Combine(
				AppContext.BaseDirectory,
				"Shaders",
				"Sky.ves");

			_skyShaders = ShaderLoader.Load(
				Factory,
				skyShaderPath);

			_skyPipeline = CreateSkyPipeline();

			Logger.Info(
				"Renderer",
				"Reverse-Z enabled for the main depth buffer (Hi-Z and shadows use forward-Z).");

			_uiRenderer = new UIRenderer(
				Factory,
				_graphicsDevice,
				_graphicsDevice.SwapchainFramebuffer.OutputDescription);

			if (_shadowMapSupported)
			{
				try
				{
					string shadowShaderPath = Path.Combine(
						AppContext.BaseDirectory,
						"Shaders",
						"ShadowDepth.ves");

					_shadowShaders = ShaderLoader.Load(
						Factory,
						shadowShaderPath);

					_shadowPipeline = CreateShadowPipeline();

					Logger.Info(
						"Shadows",
						$"Directional shadow mapping enabled ({ShadowMapSize}x{ShadowMapSize}).");
				}
				catch (Exception ex)
				{
					_shadowMapSupported = false;

					_shadowPipeline?.Dispose();
					_shadowPipeline = null;

					if (_shadowShaders != null)
					{
						foreach (Shader shader in _shadowShaders)
							shader.Dispose();

						_shadowShaders = null;
					}

					Logger.Warning(
						"Shadows",
						$"Shadows disabled: {ex.Message}",
						ex);
				}
			}

			_occlusionCullingSupported =
				_graphicsDevice.Features.ComputeShader &&
				_graphicsDevice.Features.StructuredBuffer &&
				_graphicsDevice.Features.DrawIndirect &&
				_graphicsDevice.Features.SubsetTextureView &&
				_graphicsDevice.IsDepthRangeZeroToOne &&
				_graphicsDevice.GetPixelFormatSupport(
					PixelFormat.R32_Float,
					TextureType.Texture2D,
					TextureUsage.Sampled | TextureUsage.Storage) &&
				_graphicsDevice.GetPixelFormatSupport(
					PixelFormat.D32_Float_S8_UInt,
					TextureType.Texture2D,
					TextureUsage.DepthStencil | TextureUsage.Sampled);

			if (_occlusionCullingSupported)
			{
				try
				{
					InitializeOcclusionCulling();

					Logger.Info(
						"Occlusion",
						"GPU Hi-Z occlusion culling enabled (64+ opaque instances).");
				}
				catch (Exception ex)
				{
					DisposeOcclusionResources();

					_occlusionCullingSupported = false;

					Logger.Warning(
						"Occlusion",
						$"Hi-Z occlusion culling disabled: {ex.Message}",
						ex);
				}
			}
		}
		catch
		{
			DisposeAfterInitializationFailure();
			throw;
		}
	}


	private void DisposeAfterInitializationFailure()
	{
		List<Exception>? cleanupFailures = null;

		void Try(Action action)
		{
			try
			{
				action();
			}
			catch (Exception exception)
			{
				(cleanupFailures ??= []).Add(exception);
			}
		}

		void TryDispose(IDisposable? resource)
		{
			if (resource is not null)
				Try(resource.Dispose);
		}

		void TryDisposeEach<TResource>(IEnumerable<TResource>? resources)
			where TResource : class, IDisposable
		{
			if (resources is null)
				return;

			foreach (TResource resource in resources)
				TryDispose(resource);
		}

		// A failed constructor must release every child resource before the device.
		// Waiting first also makes any partially submitted work safe to tear down.
		Try(() => _graphicsDevice?.WaitForIdle());

		while (_inFlightFrameFences.Count > 0)
			TryDispose(_inFlightFrameFences.Dequeue().Fence);

		TryDispose(_commandList);
		TryDispose(_textureUploadCommandList);
		TryDispose(_lightingResourceSet);

		TryDisposeEach(_shaderCache.Values);
		_shaderCache.Clear();
		_resolvedShaderPaths.Clear();

		TryDispose(_skyPipeline);
		TryDispose(_shadowPipeline);
		TryDisposeEach(_shadowShaders);
		TryDispose(_shadowFramebuffer);
		TryDispose(_shadowTextureView);
		TryDispose(_shadowTexture);
		TryDispose(_shadowInstanceBuffer);
		_shadowInstanceBuffer = null;

		Try(() => _sceneCollector?.Clear());

		TryDispose(_occlusionCullResourceSet);
		TryDispose(_hiZCopyResourceSet);
		TryDisposeEach(_hiZDownsampleResourceSets);
		TryDispose(_occlusionFramebuffer);
		TryDisposeEach(_hiZMipViews);
		TryDispose(_occlusionDepthView);
		TryDispose(_hiZFullView);
		TryDispose(_occlusionDepthTexture);
		TryDispose(_hiZTexture);
		TryDispose(_occlusionDepthPipeline);
		TryDispose(_hiZCopyPipeline);
		TryDispose(_hiZDownsamplePipeline);
		TryDispose(_occlusionCullPipeline);
		TryDisposeEach(_occlusionDepthShaders);
		TryDispose(_hiZCopyShader);
		TryDispose(_hiZDownsampleShader);
		TryDispose(_occlusionCullShader);
		TryDispose(_occlusionCullParametersBuffer);
		TryDispose(_occlusionMetadataBuffer);
		TryDispose(_occlusionVisibleInstanceBuffer);
		TryDispose(_occlusionIndirectBuffer);
		TryDispose(_occlusionBuildLayout);
		TryDispose(_occlusionCullLayout);

		TryDisposeEach(_skyShaders);

		TryDisposeEach(_materialCache.Values);
		_materialCache.Clear();
		TryDisposeEach(_textureCache.Values);
		_textureCache.Clear();
		_textureAlphaCache.Clear();

		TryDispose(_meshCache);
		_meshesUsedThisFrame.Clear();
		TryDispose(_instanceBuffer);
		_instanceBuffer = null;
		TryDispose(_cameraResourceSet);
		TryDispose(_cameraBuffer);
		TryDispose(_occlusionCameraResourceSet);
		TryDispose(_occlusionCameraBuffer);
		TryDispose(_shadowCameraResourceSet);
		TryDispose(_shadowCameraBuffer);
		TryDispose(_shadowMatrixBuffer);
		TryDispose(_cameraLayout);
		TryDispose(_materialLayout);
		TryDispose(_lightingBuffer);
		TryDispose(_lightingLayout);
		TryDispose(_whiteTexture);
		TryDispose(_textureSampler);
		TryDispose(_linearSampler);
		TryDispose(_shadowSampler);
		TryDispose(_skyResourceSet);
		TryDispose(_skyBuffer);
		TryDispose(_skyLayout);
		TryDispose(_uiRenderer);
		TryDispose(_gpuTextureCompressor);

		// GraphicsDevice.Dispose requires all child resources to be disposed first.
		TryDispose(_graphicsDevice);

		if (_window != null)
			Try(() => SDL3.SDL_DestroyWindow(_window));

		if (cleanupFailures is { Count: > 0 })
		{
			Logger.Warning(
				"Renderer",
				$"Renderer initialization cleanup encountered {cleanupFailures.Count} error(s).",
				new AggregateException(cleanupFailures));
		}
	}

	private void InitializeOcclusionCulling()
	{
		_occlusionBuildLayout = Factory.CreateResourceLayout(
			new ResourceLayoutDescription(
				new ResourceLayoutElementDescription(
					"SourceTexture",
					ResourceKind.TextureReadOnly,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"SourceSampler",
					ResourceKind.Sampler,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"DestinationImage",
					ResourceKind.TextureReadWrite,
					ShaderStages.Compute)));

		_occlusionCullLayout = Factory.CreateResourceLayout(
			new ResourceLayoutDescription(
				new ResourceLayoutElementDescription(
					"SourceInstances",
					ResourceKind.StructuredBufferReadOnly,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"OcclusionInstances",
					ResourceKind.StructuredBufferReadOnly,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"VisibleInstances",
					ResourceKind.StructuredBufferReadWrite,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"IndirectCommands",
					ResourceKind.StructuredBufferReadWrite,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"HiZTexture",
					ResourceKind.TextureReadOnly,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"HiZSampler",
					ResourceKind.Sampler,
					ShaderStages.Compute),
				new ResourceLayoutElementDescription(
					"CullParameters",
					ResourceKind.UniformBuffer,
					ShaderStages.Compute)));

		_occlusionCullParametersBuffer = Factory.CreateBuffer(
			new BufferDescription(
				(uint)Marshal.SizeOf<OcclusionCullParameters>(),
				BufferUsage.UniformBuffer));

		string shaderDirectory = Path.Combine(
			AppContext.BaseDirectory,
			"Shaders");

		_occlusionDepthShaders = ShaderLoader.Load(
			Factory,
			Path.Combine(shaderDirectory, "OcclusionDepth.ves"));

		_hiZCopyShader = ShaderLoader.LoadCompute(
			Factory,
			Path.Combine(shaderDirectory, "HiZCopy.comp"));

		_hiZDownsampleShader = ShaderLoader.LoadCompute(
			Factory,
			Path.Combine(shaderDirectory, "HiZDownsample.comp"));

		_occlusionCullShader = ShaderLoader.LoadCompute(
			Factory,
			Path.Combine(shaderDirectory, "OcclusionCull.comp"));

		CreateOcclusionTextures(
			_renderWidth,
			_renderHeight);

		_occlusionDepthPipeline = CreateOcclusionDepthPipeline();

		_hiZCopyPipeline = Factory.CreateComputePipeline(
			new ComputePipelineDescription(
				_hiZCopyShader,
				_occlusionBuildLayout,
				8,
				8,
				1));

		_hiZDownsamplePipeline = Factory.CreateComputePipeline(
			new ComputePipelineDescription(
				_hiZDownsampleShader,
				_occlusionBuildLayout,
				8,
				8,
				1));

		_occlusionCullPipeline = Factory.CreateComputePipeline(
			new ComputePipelineDescription(
				_occlusionCullShader,
				_occlusionCullLayout,
				64,
				1,
				1));
	}

	private Pipeline CreateOcclusionDepthPipeline()
	{
		VertexLayoutDescription positionLayout = new(
			new VertexElementDescription(
				"Position",
				VertexElementSemantic.Position,
				VertexElementFormat.Float3));

		VertexLayoutDescription normalLayout = new(
			new VertexElementDescription(
				"Normal",
				VertexElementSemantic.Normal,
				VertexElementFormat.Float3));

		VertexLayoutDescription uvLayout = new(
			new VertexElementDescription(
				"UV",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float2));

		VertexLayoutDescription instanceLayout = new(
			(uint)InstanceDataSize,
			1,
			new VertexElementDescription(
				"InstanceRow0",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				0),
			new VertexElementDescription(
				"InstanceRow1",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				16),
			new VertexElementDescription(
				"InstanceRow2",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				32),
			new VertexElementDescription(
				"InstanceRow3",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				48),
			new VertexElementDescription(
				"InstanceNormalRow0",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				64),
			new VertexElementDescription(
				"InstanceNormalRow1",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				80),
			new VertexElementDescription(
				"InstanceNormalRow2",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				96));

		ShaderSetDescription shaderSet = new(
			[
				positionLayout,
				normalLayout,
				uvLayout,
				instanceLayout
			],
			_occlusionDepthShaders!);

		RasterizerStateDescription rasterizer = new(
			FaceCullMode.Back,
			PolygonFillMode.Solid,
			FrontFace.Clockwise,
			true,
			false);

		DepthStencilStateDescription depthState = new(
			true,
			true,
			ComparisonKind.LessEqual);

		GraphicsPipelineDescription description = new(
			BlendStateDescription.Empty,
			depthState,
			rasterizer,
			PrimitiveTopology.TriangleList,
			shaderSet,
			[_cameraLayout],
			_occlusionFramebuffer!.OutputDescription);

		return Factory.CreateGraphicsPipeline(description);
	}

	private void CreateOcclusionTextures(
		int width,
		int height)
	{
		if (_occlusionDepthTexture != null || _hiZTexture != null)
			_graphicsDevice.WaitForIdle();

		DisposeOcclusionTextures();

		if (width <= 0 || height <= 0)
			return;

		_occlusionTextureWidth = width;
		_occlusionTextureHeight = height;

		_occlusionDepthTexture = Factory.CreateTexture(
			TextureDescription.Texture2D(
				(uint)width,
				(uint)height,
				1,
				1,
				PixelFormat.D32_Float_S8_UInt,
				TextureUsage.DepthStencil | TextureUsage.Sampled));

		_occlusionFramebuffer = Factory.CreateFramebuffer(
			new FramebufferDescription(
				_occlusionDepthTexture));

		_occlusionDepthView = Factory.CreateTextureView(
			_occlusionDepthTexture);

		int mipLevels =
			1 + (int)MathF.Floor(
				MathF.Log2(Math.Max(width, height)));

		_hiZTexture = Factory.CreateTexture(
			TextureDescription.Texture2D(
				(uint)width,
				(uint)height,
				(uint)mipLevels,
				1,
				PixelFormat.R32_Float,
				TextureUsage.Sampled | TextureUsage.Storage));

		_hiZFullView = Factory.CreateTextureView(
			new TextureViewDescription(
				_hiZTexture,
				PixelFormat.R32_Float,
				0,
				(uint)mipLevels,
				0,
				1));

		_hiZMipViews = new TextureView[mipLevels];

		for (int mip = 0; mip < mipLevels; mip++)
		{
			_hiZMipViews[mip] = Factory.CreateTextureView(
				new TextureViewDescription(
					_hiZTexture,
					PixelFormat.R32_Float,
					(uint)mip,
					1,
					0,
					1));
		}

		_hiZCopyResourceSet = Factory.CreateResourceSet(
			new ResourceSetDescription(
				_occlusionBuildLayout!,
				_occlusionDepthView,
				_linearSampler,
				_hiZMipViews[0]));

		_hiZDownsampleResourceSets =
			new ResourceSet[Math.Max(0, mipLevels - 1)];

		for (int mip = 1; mip < mipLevels; mip++)
		{
			_hiZDownsampleResourceSets[mip - 1] =
				Factory.CreateResourceSet(
					new ResourceSetDescription(
						_occlusionBuildLayout!,
						_hiZMipViews[mip - 1],
						_linearSampler,
						_hiZMipViews[mip]));
		}

		RecreateOcclusionCullResourceSet();
	}

	private void DisposeOcclusionTextures()
	{
		_hiZCopyResourceSet?.Dispose();
		_hiZCopyResourceSet = null;

		foreach (ResourceSet set in _hiZDownsampleResourceSets)
			set.Dispose();

		_hiZDownsampleResourceSets = [];

		_occlusionCullResourceSet?.Dispose();
		_occlusionCullResourceSet = null;

		_occlusionFramebuffer?.Dispose();
		_occlusionFramebuffer = null;

		_occlusionDepthView?.Dispose();
		_occlusionDepthView = null;

		_hiZFullView?.Dispose();
		_hiZFullView = null;

		foreach (TextureView view in _hiZMipViews)
			view.Dispose();

		_hiZMipViews = [];

		_occlusionDepthTexture?.Dispose();
		_occlusionDepthTexture = null;

		_hiZTexture?.Dispose();
		_hiZTexture = null;

		_occlusionTextureWidth = 0;
		_occlusionTextureHeight = 0;
	}

	private void EnsureOcclusionTextures()
	{
		if (!_occlusionCullingSupported)
			return;

		if (_occlusionTextureWidth == _renderWidth &&
			_occlusionTextureHeight == _renderHeight)
		{
			return;
		}

		CreateOcclusionTextures(
			_renderWidth,
			_renderHeight);
	}

	private void EnsureOcclusionBuffersCapacity(int requiredCapacity)
	{
		if (_occlusionMetadataBuffer != null &&
			_occlusionVisibleInstanceBuffer != null &&
			_occlusionIndirectBuffer != null &&
			_occlusionBufferCapacity >= requiredCapacity)
		{
			return;
		}

		int capacity = Math.Max(
			4096,
			_occlusionBufferCapacity);

		while (capacity < requiredCapacity)
		{
			if (capacity > int.MaxValue / 2)
			{
				capacity = requiredCapacity;
				break;
			}

			capacity *= 2;
		}

		_occlusionCullResourceSet?.Dispose();
		_occlusionCullResourceSet = null;

		_occlusionMetadataBuffer?.Dispose();
		_occlusionVisibleInstanceBuffer?.Dispose();
		_occlusionIndirectBuffer?.Dispose();

		_occlusionMetadataBuffer = Factory.CreateBuffer(
			new BufferDescription(
				checked((uint)(capacity * OcclusionInstanceDataSize)),
				BufferUsage.StructuredBufferReadOnly,
				(uint)OcclusionInstanceDataSize));

		_occlusionVisibleInstanceBuffer = Factory.CreateBuffer(
			new BufferDescription(
				checked((uint)(capacity * InstanceDataSize)),
				BufferUsage.VertexBuffer |
				BufferUsage.StructuredBufferReadWrite,
				(uint)InstanceDataSize));

		_occlusionIndirectBuffer = Factory.CreateBuffer(
			new BufferDescription(
				checked((uint)(capacity * IndexedIndirectCommandSize)),
				BufferUsage.StructuredBufferReadWrite |
				BufferUsage.IndirectBuffer,
				(uint)IndexedIndirectCommandSize));

		_occlusionBufferCapacity = capacity;

		RecreateOcclusionCullResourceSet();
	}

	private void RecreateOcclusionCullResourceSet()
	{
		_occlusionCullResourceSet?.Dispose();
		_occlusionCullResourceSet = null;

		if (_occlusionCullLayout == null ||
			_instanceBuffer == null ||
			_occlusionMetadataBuffer == null ||
			_occlusionVisibleInstanceBuffer == null ||
			_occlusionIndirectBuffer == null ||
			_hiZFullView == null ||
			_occlusionCullParametersBuffer == null)
		{
			return;
		}

		_occlusionCullResourceSet = Factory.CreateResourceSet(
			new ResourceSetDescription(
				_occlusionCullLayout,
				_instanceBuffer,
				_occlusionMetadataBuffer,
				_occlusionVisibleInstanceBuffer,
				_occlusionIndirectBuffer,
				_hiZFullView,
				_linearSampler,
				_occlusionCullParametersBuffer));
	}

	private SDL_Window* CreateWindow()
	{
		SDL_WindowFlags flags = SDL_WindowFlags.SDL_WINDOW_VULKAN;

		if (_parameters.Fullscreen)
			flags |= SDL_WindowFlags.SDL_WINDOW_FULLSCREEN;

		if (_parameters.Resizable)
			flags |= SDL_WindowFlags.SDL_WINDOW_RESIZABLE;

		byte[] title = System.Text.Encoding.UTF8.GetBytes(
			_parameters.Title + '\0');

		fixed (byte* titlePtr = title)
		{
			SDL_Window* window = SDL3.SDL_CreateWindow(
				titlePtr,
				_parameters.Width,
				_parameters.Height,
				flags);

			if (window == null)
			{
				string? error = SDL3.SDL_GetError();

				throw new InvalidOperationException(
					$"Failed to create SDL3 window: {error ?? "unknown error"}");
			}

			return window;
		}
	}

	private (int Width, int Height) GetWindowPixelSize()
	{
		int width = 0;
		int height = 0;

		if (!SDL3.SDL_GetWindowSizeInPixels(
			_window,
			&width,
			&height))
		{
			throw new InvalidOperationException(
				$"Failed to get window pixel size: {SDL3.SDL_GetError()}");
		}

		return (width, height);
	}

	private GraphicsDevice CreateGraphicsDevice()
	{
		(int width, int height) = GetWindowPixelSize();

		if (width <= 0 || height <= 0)
		{
			throw new InvalidOperationException(
				$"Invalid initial window size: {width}x{height}.");
		}

		GraphicsDeviceOptions options = new(
			debug: false,
			swapchainDepthFormat: PixelFormat.D32_Float_S8_UInt,
			syncToVerticalBlank: _parameters.VSync,
			resourceBindingModel: ResourceBindingModel.Improved,
			preferDepthRangeZeroToOne: true,
			preferStandardClipSpaceYDirection: true);

		_renderWidth = width;
		_renderHeight = height;

		SwapchainSource swapchainSource;

		if (OperatingSystem.IsWindows())
		{
			swapchainSource = CreateWin32SwapchainSource();
		}
		else if (OperatingSystem.IsLinux())
		{
			swapchainSource = CreateLinuxSwapchainSource();
		}
		else
		{
			throw new PlatformNotSupportedException(
				$"Veonex renderer does not support {RuntimeInformation.OSDescription} yet.");
		}

		SwapchainDescription swapchainDescription = new(
			swapchainSource,
			(uint)width,
			(uint)height,
			PixelFormat.D32_Float_S8_UInt,
			_parameters.VSync);

		return GraphicsDevice.CreateVulkan(
			options,
			swapchainDescription);
	}

	private SwapchainSource CreateWin32SwapchainSource()
	{
		SDL_PropertiesID properties =
			SDL3.SDL_GetWindowProperties(_window);

		void* hwnd;
		void* hinstance;

		fixed (byte* hwndProperty =
			SDL3.SDL_PROP_WINDOW_WIN32_HWND_POINTER)
		fixed (byte* hinstanceProperty =
			SDL3.SDL_PROP_WINDOW_WIN32_INSTANCE_POINTER)
		{
			hwnd = (void*)SDL3.SDL_GetPointerProperty(
				properties,
				hwndProperty,
				0);

			hinstance = (void*)SDL3.SDL_GetPointerProperty(
				properties,
				hinstanceProperty,
				0);
		}

		if (hwnd == null)
		{
			throw new InvalidOperationException(
				"SDL3 did not provide a Win32 HWND.");
		}

		if (hinstance == null)
		{
			throw new InvalidOperationException(
				"SDL3 did not provide a Win32 HINSTANCE.");
		}

		return SwapchainSource.CreateWin32(
			(nint)hwnd,
			(nint)hinstance);
	}

	private SwapchainSource CreateLinuxSwapchainSource()
	{
		SDL_PropertiesID properties =
			SDL3.SDL_GetWindowProperties(_window);

		string? videoDriver = SDL3.SDL_GetCurrentVideoDriver();

		if (videoDriver == "wayland")
		{
			void* display;
			void* surface;

			fixed (byte* displayProp =
				SDL3.SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER)
			fixed (byte* surfaceProp =
				SDL3.SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER)
			{
				display = (void*)SDL3.SDL_GetPointerProperty(
					properties,
					displayProp,
					0);

				surface = (void*)SDL3.SDL_GetPointerProperty(
					properties,
					surfaceProp,
					0);
			}

			if (display == null)
			{
				throw new InvalidOperationException(
					"SDL3 did not provide a Wayland wl_display.");
			}

			if (surface == null)
			{
				throw new InvalidOperationException(
					"SDL3 did not provide a Wayland wl_surface.");
			}

			return SwapchainSource.CreateWayland(
				(nint)display,
				(nint)surface);
		}

		if (videoDriver == "x11")
		{
			void* display;
			long window;

			fixed (byte* displayProp =
				SDL3.SDL_PROP_WINDOW_X11_DISPLAY_POINTER)
			fixed (byte* windowProp =
				SDL3.SDL_PROP_WINDOW_X11_WINDOW_NUMBER)
			{
				display = (void*)SDL3.SDL_GetPointerProperty(
					properties,
					displayProp,
					0);

				window = SDL3.SDL_GetNumberProperty(
					properties,
					windowProp,
					0);
			}

			if (display == null)
			{
				throw new InvalidOperationException(
					"SDL3 did not provide an X11 Display.");
			}

			if (window == 0)
			{
				throw new InvalidOperationException(
					"SDL3 did not provide an X11 window.");
			}

			return SwapchainSource.CreateXlib(
				(nint)display,
				(nint)window);
		}

		throw new PlatformNotSupportedException(
			$"Veonex renderer does not support the SDL3 video driver '{videoDriver}' on Linux. " +
			"Only 'x11' and 'wayland' are supported.");
	}

	private (Texture? Texture, Framebuffer? Framebuffer, bool Supported)
		CreateShadowTarget()
	{
		bool supported =
			_graphicsDevice.IsDepthRangeZeroToOne &&
			_graphicsDevice.GetPixelFormatSupport(
				PixelFormat.D32_Float_S8_UInt,
				TextureType.Texture2D,
				TextureUsage.DepthStencil | TextureUsage.Sampled);

		if (!supported)
			return (null, null, false);

		Texture? texture = null;
		Framebuffer? framebuffer = null;

		try
		{
			Texture createdTexture = Factory.CreateTexture(
				TextureDescription.Texture2D(
					(uint)ShadowMapSize,
					(uint)ShadowMapSize,
					1,
					1,
					PixelFormat.D32_Float_S8_UInt,
					TextureUsage.DepthStencil | TextureUsage.Sampled));

			texture = createdTexture;

			framebuffer = Factory.CreateFramebuffer(
				new FramebufferDescription(createdTexture));

			return (texture, framebuffer, true);
		}
		catch (Exception ex)
		{
			List<Exception>? cleanupFailures = null;
			TryDisposeResource(framebuffer, ref cleanupFailures);
			TryDisposeResource(texture, ref cleanupFailures);

			Exception warningException = cleanupFailures is { Count: > 0 }
				? new AggregateException(
					"Shadow target creation failed and partial resource cleanup also reported errors.",
					new[] { ex }.Concat(cleanupFailures))
				: ex;

			Logger.Warning(
				"Shadows",
				$"Shadow target unavailable: {ex.Message}",
				warningException);

			return (null, null, false);
		}
	}

	private Pipeline CreateShadowPipeline()
	{
		VertexLayoutDescription positionLayout = new(
			new VertexElementDescription(
				"Position",
				VertexElementSemantic.Position,
				VertexElementFormat.Float3));

		VertexLayoutDescription instanceLayout = new(
			(uint)InstanceDataSize,
			1,
			new VertexElementDescription(
				"InstanceRow0",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				0),
			new VertexElementDescription(
				"InstanceRow1",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				16),
			new VertexElementDescription(
				"InstanceRow2",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				32),
			new VertexElementDescription(
				"InstanceRow3",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				48),
			new VertexElementDescription(
				"InstanceNormalRow0",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				64),
			new VertexElementDescription(
				"InstanceNormalRow1",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				80),
			new VertexElementDescription(
				"InstanceNormalRow2",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				96));

		ShaderSetDescription shaderSet = new(
			[positionLayout, instanceLayout],
			_shadowShaders!);

		RasterizerStateDescription rasterizer = new(
			FaceCullMode.Back,
			PolygonFillMode.Solid,
			FrontFace.Clockwise,
			depthClipEnabled: true,
			scissorTestEnabled: false);

		DepthStencilStateDescription depthState = new(
			depthTestEnabled: true,
			depthWriteEnabled: true,
			comparisonKind: ComparisonKind.LessEqual);

		GraphicsPipelineDescription description = new(
			BlendStateDescription.Empty,
			depthState,
			rasterizer,
			PrimitiveTopology.TriangleList,
			shaderSet,
			[_cameraLayout],
			_shadowFramebuffer!.OutputDescription);

		return Factory.CreateGraphicsPipeline(description);
	}

	/// <summary>
	/// Resolves shader names and relative paths against the output Shaders directory.
	/// </summary>
	private static string ResolveShaderPath(string shader)
	{
		if (string.IsNullOrWhiteSpace(shader))
		{
			throw new ArgumentException(
				"Material shader cannot be empty.",
				nameof(shader));
		}

		string value = shader.Trim();

		List<string> candidates = new(6);

		if (Path.IsPathRooted(value))
		{
			AddShaderPathCandidate(candidates, value);
		}
		else
		{
			string baseDirectory = AppContext.BaseDirectory;

			AddShaderPathCandidate(
				candidates,
				Path.Combine(baseDirectory, "Shaders", value));

			AddShaderPathCandidate(
				candidates,
				Path.Combine(baseDirectory, value));

			AddShaderPathCandidate(
				candidates,
				value);
		}

		foreach (string candidate in candidates)
		{
			if (File.Exists(candidate))
				return Path.GetFullPath(candidate);
		}

		throw new FileNotFoundException(
			$"Material shader '{shader}' was not found. " +
			$"Searched: {string.Join("; ", candidates)}",
			candidates.Count > 0 ? candidates[0] : value);
	}

	private static void AddShaderPathCandidate(
		List<string> candidates,
		string path)
	{
		string fullPath = Path.GetFullPath(path);

		if (!candidates.Contains(
			fullPath,
			ShaderPathComparer))
		{
			candidates.Add(fullPath);
		}

		if (string.IsNullOrEmpty(Path.GetExtension(path)))
		{
			string withExtension =
				Path.GetFullPath(path + ".ves");

			if (!candidates.Contains(
				withExtension,
				ShaderPathComparer))
			{
				candidates.Add(withExtension);
			}
		}
	}

	private string ResolveMaterialShaderPath(string shader)
	{
		if (_resolvedShaderPaths.TryGetValue(
			shader,
			out string? cachedPath))
		{
			return cachedPath;
		}

		string resolvedPath = ResolveShaderPath(shader);

		_resolvedShaderPaths.Add(
			shader,
			resolvedPath);

		return resolvedPath;
	}

	/// <summary>
	/// Loads a .ves file once and keeps both pipeline variants alive until renderer disposal.
	/// </summary>
	private ShaderProgramResources GetOrCreateShaderProgram(string shader)
	{
		string path = ResolveMaterialShaderPath(shader);

		if (_shaderCache.TryGetValue(
			path,
			out ShaderProgramResources? existing))
		{
			return existing;
		}

		Shader[] shaders = ShaderLoader.Load(
			Factory,
			path);

		Pipeline? opaquePipeline = null;
		Pipeline? transparentPipeline = null;

		try
		{
			opaquePipeline = CreatePipeline(
				shaders,
				transparent: false);

			transparentPipeline = CreatePipeline(
				shaders,
				transparent: true);

			ShaderProgramResources resources = new(
				path,
				shaders,
				opaquePipeline,
				transparentPipeline);

			_shaderCache.Add(path, resources);

			Logger.Info(
				"Shaders",
				$"Loaded material shader: {path}");

			return resources;
		}
		catch (Exception creationException)
		{
			List<Exception>? cleanupFailures = null;
			TryDisposeResource(transparentPipeline, ref cleanupFailures);
			TryDisposeResource(opaquePipeline, ref cleanupFailures);

			foreach (Shader shaderObject in shaders)
				TryDisposeResource(shaderObject, ref cleanupFailures);

			if (cleanupFailures is { Count: > 0 })
			{
				cleanupFailures.Insert(0, creationException);
				throw new AggregateException(
					$"Shader program creation failed for '{path}' and one or more partial resources could not be disposed.",
					cleanupFailures);
			}

			throw;
		}
	}

	/// <summary>
	/// Creates shader programs before command recording so pipeline creation never occurs inside a render pass.
	/// </summary>
	private void PrepareShaderProgramsForFrame()
	{
		foreach (SceneDrawBatch batch in _sceneCollector.OpaqueBatches)
		{
			if (batch.InstanceCount > 0)
				_ = GetOrCreateShaderProgram(batch.Material.Shader);
		}

		foreach (SceneTransparentBatch batch in
			_sceneCollector.SortedTransparentBatches)
		{
			if (batch.InstanceCount > 0)
				_ = GetOrCreateShaderProgram(batch.Material.Shader);
		}
	}

	/// <summary>
	/// Uses the legacy Hi-Z depth pass only when its undeformed geometry matches the active shader geometry.
	/// </summary>
	private bool AreOpaqueBatchesUsingDefaultShader()
	{
		foreach (SceneDrawBatch batch in _sceneCollector.OpaqueBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			string batchShaderPath =
				ResolveMaterialShaderPath(batch.Material.Shader);

			if (!ShaderPathComparer.Equals(
				batchShaderPath,
				_defaultShaderPath))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Creates a pipeline variant using the common camera, material, lighting and instance layouts.
	/// </summary>
	private Pipeline CreatePipeline(
		Shader[] shaders,
		bool transparent)
	{
		VertexLayoutDescription positionLayout = new(
			new VertexElementDescription(
				"Position",
				VertexElementSemantic.Position,
				VertexElementFormat.Float3));

		VertexLayoutDescription normalLayout = new(
			new VertexElementDescription(
				"Normal",
				VertexElementSemantic.Normal,
				VertexElementFormat.Float3));

		VertexLayoutDescription uvLayout = new(
			new VertexElementDescription(
				"UV",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float2));

		VertexLayoutDescription instanceLayout = new(
			(uint)InstanceDataSize,
			1,
			new VertexElementDescription(
				"InstanceRow0",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				0),
			new VertexElementDescription(
				"InstanceRow1",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				16),
			new VertexElementDescription(
				"InstanceRow2",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				32),
			new VertexElementDescription(
				"InstanceRow3",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				48),
			new VertexElementDescription(
				"InstanceNormalRow0",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				64),
			new VertexElementDescription(
				"InstanceNormalRow1",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				80),
			new VertexElementDescription(
				"InstanceNormalRow2",
				VertexElementSemantic.TextureCoordinate,
				VertexElementFormat.Float4,
				96));

		ShaderSetDescription shaderSet = new(
			[
				positionLayout,
				normalLayout,
				uvLayout,
				instanceLayout
			],
			shaders);

		RasterizerStateDescription rasterizer = new(
			FaceCullMode.Back,
			PolygonFillMode.Solid,
			FrontFace.Clockwise,
			depthClipEnabled: true,
			scissorTestEnabled: false);

		DepthStencilStateDescription depthState = new(
			depthTestEnabled: true,
			depthWriteEnabled: !transparent,
			comparisonKind: ComparisonKind.GreaterEqual);

		BlendStateDescription blendState = transparent
			? BlendStateDescription.SingleAlphaBlend
			: BlendStateDescription.SingleOverrideBlend;

		GraphicsPipelineDescription description = new(
			blendState,
			depthState,
			rasterizer,
			PrimitiveTopology.TriangleList,
			shaderSet,
			[
				_cameraLayout,
				_materialLayout,
				_lightingLayout
			],
			_graphicsDevice.SwapchainFramebuffer.OutputDescription);

		return Factory.CreateGraphicsPipeline(description);
	}

	private Pipeline CreateSkyPipeline()
	{
		ShaderSetDescription shaderSet = new(
			[],
			_skyShaders);

		RasterizerStateDescription rasterizer = new(
			FaceCullMode.None,
			PolygonFillMode.Solid,
			FrontFace.Clockwise,
			depthClipEnabled: false,
			scissorTestEnabled: false);

		DepthStencilStateDescription depthState = new(
			depthTestEnabled: false,
			depthWriteEnabled: false,
			comparisonKind: ComparisonKind.Always);

		GraphicsPipelineDescription description = new(
			BlendStateDescription.SingleOverrideBlend,
			depthState,
			rasterizer,
			PrimitiveTopology.TriangleList,
			shaderSet,
			[_skyLayout],
			_graphicsDevice.SwapchainFramebuffer.OutputDescription);

		return Factory.CreateGraphicsPipeline(description);
	}

	public void RenderFrame(
		Scene scene,
		Camera camera,
		double time,
		UIDocument? uiDocument = null)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		_renderFrameSerial++;
		PollCompletedFrameFences();
		_meshCache.ProcessPendingReleases(_renderFrameSerial);
		_sceneCollector.ProcessPendingMeshReleases();
		RetirePendingMeshResources();

		if (_renderWidth <= 0 || _renderHeight <= 0)
			return;

		_diagnostics.BeginFrame();
		_meshesUsedThisFrame.Clear();

		FrameContext frame;

		using (_diagnostics.Measure(
			RenderDiagnosticStage.FramePreparation))
		{
			frame = PrepareFrameContext(
				scene,
				camera,
				time);
		}

		bool hasUI;

		using (_diagnostics.Measure(
			RenderDiagnosticStage.UiPreparation))
		{
			hasUI =
				uiDocument is not null &&
				_uiRenderer.Prepare(
					uiDocument,
					_renderWidth,
					_renderHeight);
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.ShaderPreparation))
		{
			PrepareShaderProgramsForFrame();
		}

		SceneDirectionalLightData light;

		using (_diagnostics.Measure(
			RenderDiagnosticStage.DirectionalLightSearch))
		{
			light = _sceneCollector.FindDirectionalLight(scene);
		}

		frame.ShadowsEnabled =
			_shadowMapSupported &&
			frame.HasVisibleInstances &&
			light.Enabled &&
			light.Intensity > 0f;

		frame.ShadowViewProjection = Matrix4x4.Identity;
		frame.ShadowInstanceCount = 0;

		using (_diagnostics.Measure(
			RenderDiagnosticStage.ShadowPreparation))
		{
			if (frame.ShadowsEnabled)
			{
				frame.ShadowViewProjection =
					CreateDirectionalShadowViewProjection(
						camera,
						(float)_renderWidth / _renderHeight,
						light.Direction);

				Transform cameraTransform =
					camera.Entity.Get<Transform>();

				frame.ShadowInstanceCount = CollectShadowCasters(
					scene,
					cameraTransform.Position.X,
					cameraTransform.Position.Y,
					cameraTransform.Position.Z,
					frame.ShadowViewProjection);
			}
			else
			{
				_sceneCollector.ResetShadowCasters();
			}
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.BufferUpload))
		{
			UploadFrameBuffers(frame, time);

			UpdateLighting(
				light,
				frame.ShadowsEnabled,
				frame.ShadowViewProjection);
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.CommandRecording))
		{
			_commandList.Begin();

			if (frame.ShadowsEnabled)
				RecordShadowPass(frame);

			if (frame.UseOcclusionCulling)
				RecordOcclusionCullingPass(frame);

			RecordMainPass(
				frame,
				hasUI);

			_commandList.End();
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.SubmitCommands))
		{
			SubmitFrameCommands();
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.SwapBuffers))
		{
			_graphicsDevice.SwapBuffers();
		}

		PollCompletedFrameFences();
		_meshCache.ProcessPendingReleases(_renderFrameSerial);
		RetirePendingMeshResources();

		_diagnostics.CompleteFrame(
			new RenderDiagnosticsFrame
			{
				VisibleInstanceCount = frame.TotalInstanceCount,
				OpaqueInstanceCount = frame.OpaqueInstanceCount,
				TransparentInstanceCount =
					_sceneCollector.TransparentInstanceCount,
				ShadowInstanceCount = frame.ShadowInstanceCount,

				OpaqueBatchCount = _sceneCollector.OpaqueBatchCount,
				TransparentBatchCount =
					_sceneCollector.SortedTransparentBatches.Count,

				SkyDrawCalls = frame.SkyDrawCalls,
				ShadowDrawCalls = frame.ShadowDrawCalls,
				OpaqueDrawCalls = frame.OpaqueDrawCalls,
				TransparentDrawCalls = frame.TransparentDrawCalls,

				MeshCacheCount = _meshCache.LiveMeshResourceCount,
				LiveMeshResourceCount = _meshCache.LiveMeshResourceCount,
				LiveGpuMeshBufferCount = _meshCache.LiveGpuMeshBufferCount,
				EstimatedAllocatedGpuMeshBytes = _meshCache.EstimatedAllocatedGpuMeshBytes,
				MeshBoundsCacheEntryCount = _sceneCollector.MeshBoundsCacheEntryCount,
				MeshBoundsCacheReleaseCount = _sceneCollector.MeshBoundsCacheReleaseCount,
				PendingGpuDisposalCount = _meshCache.PendingGpuDisposalCount,
				PendingGpuBufferCount = _meshCache.PendingGpuBufferCount,
				PendingGpuDisposalBytes = _meshCache.PendingGpuDisposalBytes,
				MeshResourceAcquireCount = _meshCache.ResourceAcquireCount,
				MeshResourceReleaseCount = _meshCache.ResourceReleaseCount,
				MeshCacheHitCount = _meshCache.CacheHitCount,
				MeshCacheMissCount = _meshCache.CacheMissCount,
				MaterialCacheCount = _materialCache.Count,
				TextureCacheCount = _textureCache.Count,

				InstanceBufferCapacity = _instanceBufferCapacity,
				ShadowInstanceBufferCapacity =
					_shadowInstanceBufferCapacity,

				OcclusionCullingUsed = frame.UseOcclusionCulling,
				ShadowsUsed = frame.ShadowsEnabled
			});

		LogDrawCalls(frame);
	}


	private void SubmitFrameCommands()
	{
		PollCompletedFrameFences();

		while (_inFlightFrameFences.Count >= MaximumFramesInFlight)
			WaitForOldestFrameFence();

		Fence fence = Factory.CreateFence(false);
		ulong serial = checked(_submittedFrameSerial + 1);

		try
		{
			_graphicsDevice.SubmitCommands(_commandList, fence);
		}
		catch
		{
			fence.Dispose();
			throw;
		}

		_submittedFrameSerial = serial;
		_inFlightFrameFences.Enqueue(new SubmittedFrameFence(serial, fence));

		foreach (Mesh mesh in _meshesUsedThisFrame.Values)
			_meshCache.MarkUsed(mesh, serial);

		_meshesUsedThisFrame.Clear();
	}

	private void PollCompletedFrameFences()
	{
		while (_inFlightFrameFences.Count > 0)
		{
			SubmittedFrameFence submitted = _inFlightFrameFences.Peek();
			if (!_graphicsDevice.WaitForFence(submitted.Fence, TimeSpan.Zero))
				break;

			CompleteOldestFrameFence();
		}
	}

	private void WaitForOldestFrameFence()
	{
		if (_inFlightFrameFences.Count == 0)
			return;

		SubmittedFrameFence submitted = _inFlightFrameFences.Peek();
		_graphicsDevice.WaitForFence(submitted.Fence);
		CompleteOldestFrameFence();
	}

	private void CompleteOldestFrameFence()
	{
		SubmittedFrameFence submitted = _inFlightFrameFences.Dequeue();
		submitted.Fence.Dispose();
		_completedFrameSerial = Math.Max(
			_completedFrameSerial,
			submitted.Serial);
	}

	private void WaitForSubmission(ulong requiredSerial)
	{
		while (_completedFrameSerial < requiredSerial &&
			_inFlightFrameFences.Count > 0)
		{
			WaitForOldestFrameFence();
		}

		if (_completedFrameSerial < requiredSerial)
		{
			// Defensive fallback: every submitted frame normally has a fence in
			// the queue until it is completed. WaitForIdle keeps the release safe
			// if that invariant is ever broken by a backend failure.
			_graphicsDevice.WaitForIdle();
			_completedFrameSerial = _submittedFrameSerial;
		}
	}

	private void RetirePendingMeshResources()
	{
		_meshCache.RetireCompleted(_completedFrameSerial);

		if (!_meshCache.ShouldWaitForPendingResources(_renderFrameSerial))
			return;

		WaitForSubmission(_meshCache.RequiredSubmissionSerial);
		_meshCache.RetireCompleted(_completedFrameSerial);
	}

	private FrameContext PrepareFrameContext(
		Scene scene,
		Camera camera,
		double time)
	{
		Transform cameraTransform =
			camera.Entity.Get<Transform>();

		double cameraX = cameraTransform.Position.X;
		double cameraY = cameraTransform.Position.Y;
		double cameraZ = cameraTransform.Position.Z;

		DVector3 cameraForwardD =
			cameraTransform.Quaternion *
			new DVector3(0.0, 0.0, 1.0);

		Vector3 cameraForward = new(
			(float)cameraForwardD.X,
			(float)cameraForwardD.Y,
			(float)cameraForwardD.Z);

		if (cameraForward.LengthSquared() <= 0.000001f)
			cameraForward = Vector3.UnitZ;
		else
			cameraForward = Vector3.Normalize(cameraForward);

		float aspect =
			(float)_renderWidth / _renderHeight;

		camera.AspectRatio = aspect;

		Matrix4x4 view = CreateViewMatrix(camera);

		float fieldOfView =
			(float)(camera.FieldOfView * Math.PI / 180.0);

		float nearClip = (float)camera.NearClip;
		float farClip = (float)camera.FarClip;

		Matrix4x4 projection = CreateReverseZPerspective(
			fieldOfView,
			aspect,
			nearClip,
			farClip);

		Matrix4x4 occlusionProjection =
			Matrix4x4.CreatePerspectiveFieldOfView(
				fieldOfView,
				aspect,
				nearClip,
				farClip);

		Matrix4x4 viewProjection =
			view * projection;

		Matrix4x4 occlusionViewProjection =
			view * occlusionProjection;

		if (!Matrix4x4.Invert(
			occlusionViewProjection,
			out Matrix4x4 inverseViewProjection))
		{
			_sceneCollector.Clear();

			return EmptyFrameContext();
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.SceneCollection))
		{
			_sceneCollector.CollectVisibleInstances(
				scene,
				cameraX,
				cameraY,
				cameraZ,
				cameraForward,
				viewProjection);
		}

		using (_diagnostics.Measure(
			RenderDiagnosticStage.TransparentSort))
		{
			_sceneCollector.SortTransparentBatches();
		}

		int totalInstanceCount =
			_sceneCollector.VisibleInstanceCount;

		int opaqueInstanceCount;

		using (_diagnostics.Measure(
			RenderDiagnosticStage.InstancePacking))
		{
			opaqueInstanceCount = PackInstanceData(
				totalInstanceCount);
		}

		bool useOcclusionCulling =
			_occlusionCullingSupported &&
			opaqueInstanceCount >= 64;

		return new FrameContext
		{
			ViewProjection = viewProjection,
			OcclusionViewProjection = occlusionViewProjection,
			InverseViewProjection = inverseViewProjection,

			TotalInstanceCount = totalInstanceCount,
			OpaqueInstanceCount = opaqueInstanceCount,

			UseOcclusionCulling = useOcclusionCulling
		};
	}

	private static Matrix4x4 CreateReverseZPerspective(
		float verticalFieldOfView,
		float aspectRatio,
		float nearPlane,
		float farPlane)
	{
		if (nearPlane <= 0f)
		{
			throw new ArgumentOutOfRangeException(
				nameof(nearPlane));
		}

		if (farPlane <= nearPlane)
		{
			throw new ArgumentOutOfRangeException(
				nameof(farPlane));
		}

		float yScale =
			1f / MathF.Tan(verticalFieldOfView * 0.5f);

		float xScale =
			yScale / aspectRatio;

		float range =
			farPlane - nearPlane;

		return new Matrix4x4(
			xScale, 0f, 0f, 0f,
			0f, yScale, 0f, 0f,
			0f, 0f, nearPlane / range, -1f,
			0f, 0f, nearPlane * farPlane / range, 0f);
	}

	private void UpdateLighting(
		SceneDirectionalLightData light,
		bool shadowsEnabled,
		Matrix4x4 shadowViewProjection)
	{
		_graphicsDevice.UpdateBuffer(
			_lightingBuffer,
			0,
			new LightingBuffer(
				light.Direction,
				light.Color,
				light.Intensity,
				shadowsEnabled,
				_graphicsDevice.IsClipSpaceYInverted !=
				_graphicsDevice.IsUvOriginTopLeft));

		_graphicsDevice.UpdateBuffer(
			_shadowMatrixBuffer,
			0,
			new CameraBuffer(shadowViewProjection));

		_graphicsDevice.UpdateBuffer(
			_shadowCameraBuffer,
			0,
			new CameraBuffer(shadowViewProjection));
	}

	private int CollectShadowCasters(
		Scene scene,
		double cameraX,
		double cameraY,
		double cameraZ,
		Matrix4x4 shadowViewProjection)
	{
		int total = _sceneCollector.CollectShadowCasters(
			scene,
			cameraX,
			cameraY,
			cameraZ,
			shadowViewProjection);

		if (total == 0)
			return 0;

		EnsureShadowUploadCapacity(total);

		int offset = 0;

		foreach (SceneShadowDrawBatch batch in
			_sceneCollector.ShadowBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			batch.InstanceStart = offset;

			batch.CopyInstancesTo(
				_shadowInstanceUploadData,
				offset);

			offset += batch.InstanceCount;
		}

		EnsureShadowInstanceBufferCapacity(total);

		_graphicsDevice.UpdateBuffer(
			_shadowInstanceBuffer!,
			0,
			ref _shadowInstanceUploadData[0],
			checked((uint)(total * InstanceDataSize)));

		return total;
	}

	private void EnsureShadowUploadCapacity(int requiredCount)
	{
		if (_shadowInstanceUploadData.Length >= requiredCount)
			return;

		int capacity = Math.Max(
			1,
			_shadowInstanceUploadData.Length);

		while (capacity < requiredCount)
		{
			if (capacity > int.MaxValue / 2)
			{
				capacity = requiredCount;
				break;
			}

			capacity *= 2;
		}

		Array.Resize(
			ref _shadowInstanceUploadData,
			capacity);
	}

	private void EnsureShadowInstanceBufferCapacity(int requiredCount)
	{
		if (_shadowInstanceBuffer != null &&
			_shadowInstanceBufferCapacity >= requiredCount)
		{
			return;
		}

		int capacity =
			_shadowInstanceBufferCapacity == 0
				? 4096
				: _shadowInstanceBufferCapacity;

		while (capacity < requiredCount)
		{
			if (capacity > int.MaxValue / 2)
			{
				capacity = requiredCount;
				break;
			}

			capacity *= 2;
		}

		DeviceBuffer newBuffer = Factory.CreateBuffer(
			new BufferDescription(
				checked((uint)(capacity * InstanceDataSize)),
				BufferUsage.VertexBuffer));

		_shadowInstanceBuffer?.Dispose();

		_shadowInstanceBuffer = newBuffer;
		_shadowInstanceBufferCapacity = capacity;
	}

	private static Matrix4x4 CreateDirectionalShadowViewProjection(
		Camera camera,
		float aspectRatio,
		Vector3 lightDirection)
	{
		Transform cameraTransform =
			camera.Entity.Get<Transform>();

		DQuaternion rotation =
			cameraTransform.Quaternion;

		Vector3 forward = ToVector3(
			rotation * new DVector3(0.0, 0.0, 1.0));

		Vector3 right = ToVector3(
			rotation * new DVector3(1.0, 0.0, 0.0));

		Vector3 up = ToVector3(
			rotation * new DVector3(0.0, 1.0, 0.0));

		float nearDistance =
			MathF.Max(0.1f, (float)camera.NearClip);

		float shadowDistance = MathF.Max(
			nearDistance + 1f,
			MathF.Min(
				(float)camera.FarClip,
				MaximumShadowDistance));

		float tanHalfFov =
			MathF.Tan(
				(float)(camera.FieldOfView * Math.PI / 360.0));

		Span<Vector3> corners =
			stackalloc Vector3[8];

		int index = 0;

		for (int slice = 0; slice < 2; slice++)
		{
			float distance =
				slice == 0
					? nearDistance
					: shadowDistance;

			float halfHeight =
				tanHalfFov * distance;

			float halfWidth =
				halfHeight * aspectRatio;

			Vector3 center =
				forward * distance;

			corners[index++] =
				center - right * halfWidth - up * halfHeight;

			corners[index++] =
				center - right * halfWidth + up * halfHeight;

			corners[index++] =
				center + right * halfWidth - up * halfHeight;

			corners[index++] =
				center + right * halfWidth + up * halfHeight;
		}

		Vector3 centerPoint = Vector3.Zero;

		foreach (Vector3 corner in corners)
			centerPoint += corner;

		centerPoint /= corners.Length;

		float radiusSquared = 0f;

		foreach (Vector3 corner in corners)
		{
			radiusSquared = MathF.Max(
				radiusSquared,
				Vector3.DistanceSquared(
					centerPoint,
					corner));
		}

		float radius =
			MathF.Sqrt(radiusSquared);

		lightDirection =
			lightDirection.LengthSquared() > 0.000001f
				? Vector3.Normalize(lightDirection)
				: Vector3.UnitZ;

		Vector3 lightUp =
			MathF.Abs(
				Vector3.Dot(
					lightDirection,
					Vector3.UnitY)) > 0.95f
				? Vector3.UnitZ
				: Vector3.UnitY;

		const float projectionPadding = 2f;

		float halfExtent =
			MathF.Max(1f, radius + projectionPadding);

		float lightEyeDistance =
			radius +
			MaximumShadowDistance +
			projectionPadding;

		Matrix4x4 referenceView =
			Matrix4x4.CreateLookAt(
				centerPoint - lightDirection * lightEyeDistance,
				centerPoint,
				lightUp);

		Vector3 lightRight = Vector3.Normalize(
			new Vector3(
				referenceView.M11,
				referenceView.M21,
				referenceView.M31));

		Vector3 lightViewUp = Vector3.Normalize(
			new Vector3(
				referenceView.M12,
				referenceView.M22,
				referenceView.M32));

		double centerWorldX =
			cameraTransform.Position.X + centerPoint.X;

		double centerWorldY =
			cameraTransform.Position.Y + centerPoint.Y;

		double centerWorldZ =
			cameraTransform.Position.Z + centerPoint.Z;

		double lightCenterX =
			centerWorldX * lightRight.X +
			centerWorldY * lightRight.Y +
			centerWorldZ * lightRight.Z;

		double lightCenterY =
			centerWorldX * lightViewUp.X +
			centerWorldY * lightViewUp.Y +
			centerWorldZ * lightViewUp.Z;

		double texelWorldSize =
			(halfExtent * 2.0) / ShadowMapSize;

		double snappedCenterX =
			Math.Round(
				lightCenterX / texelWorldSize,
				MidpointRounding.AwayFromZero) *
			texelWorldSize;

		double snappedCenterY =
			Math.Round(
				lightCenterY / texelWorldSize,
				MidpointRounding.AwayFromZero) *
			texelWorldSize;

		float offsetX =
			(float)(snappedCenterX - lightCenterX);

		float offsetY =
			(float)(snappedCenterY - lightCenterY);

		Vector3 snappedCenter =
			centerPoint +
			lightRight * offsetX +
			lightViewUp * offsetY;

		Vector3 lightPosition =
			snappedCenter -
			lightDirection * lightEyeDistance;

		Matrix4x4 lightView =
			Matrix4x4.CreateLookAt(
				lightPosition,
				snappedCenter,
				lightUp);

		float minDepth = float.PositiveInfinity;
		float maxDepth = float.NegativeInfinity;

		foreach (Vector3 corner in corners)
		{
			Vector3 lightSpace =
				Vector3.Transform(
					corner,
					lightView);

			float depth = -lightSpace.Z;

			minDepth = MathF.Min(minDepth, depth);
			maxDepth = MathF.Max(maxDepth, depth);
		}

		float depthPadding = 2f;

		float nearPlane = MathF.Max(
			0.1f,
			minDepth -
			MaximumShadowDistance -
			depthPadding);

		float farPlane = MathF.Max(
			nearPlane + 1f,
			maxDepth + depthPadding);

		Matrix4x4 lightProjection =
			Matrix4x4.CreateOrthographicOffCenter(
				-halfExtent,
				halfExtent,
				-halfExtent,
				halfExtent,
				nearPlane,
				farPlane);

		return lightView * lightProjection;
	}

	private static Vector3 ToVector3(DVector3 value) =>
		new(
			(float)value.X,
			(float)value.Y,
			(float)value.Z);

	private int PackInstanceData(int totalInstanceCount)
	{
		if (totalInstanceCount == 0)
			return 0;

		EnsureInstanceUploadCapacity(totalInstanceCount);

		int instanceOffset = 0;
		int batchIndex = 0;

		foreach (SceneDrawBatch batch in _sceneCollector.OpaqueBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			batch.InstanceStart = instanceOffset;
			batch.BatchIndex = batchIndex;

			batch.CopyInstancesTo(
				_instanceUploadData,
				instanceOffset);

			batch.CopyOcclusionInstancesTo(
				_occlusionUploadData,
				instanceOffset);

			_occlusionIndirectUploadData[batchIndex] =
				new IndirectDrawIndexedArguments
				{
					IndexCount = checked(
						(uint)batch.Mesh.Data.IndexCount),

					InstanceCount = 0,

					FirstIndex = 0,
					VertexOffset = 0,
					FirstInstance = 0
				};

			batchIndex++;
			instanceOffset += batch.InstanceCount;
		}

		int opaqueInstanceCount = instanceOffset;

		foreach (SceneTransparentBatch batch in
			_sceneCollector.SortedTransparentBatches)
		{
			batch.InstanceStart = instanceOffset;

			batch.CopyInstancesTo(
				_instanceUploadData,
				instanceOffset);

			instanceOffset += batch.InstanceCount;
		}

		return opaqueInstanceCount;
	}

	private void UploadFrameBuffers(
		FrameContext frame,
		double time)
	{
		if (frame.TotalInstanceCount > 0)
		{
			EnsureInstanceBufferCapacity(
				frame.TotalInstanceCount);

			_graphicsDevice.UpdateBuffer(
				_instanceBuffer!,
				0,
				ref _instanceUploadData[0],
				checked((uint)(
					frame.TotalInstanceCount * InstanceDataSize)));
		}

		if (frame.UseOcclusionCulling)
		{
			EnsureOcclusionBuffersCapacity(
				frame.TotalInstanceCount);

			_graphicsDevice.UpdateBuffer(
				_occlusionMetadataBuffer!,
				0,
				ref _occlusionUploadData[0],
				checked((uint)(
					frame.OpaqueInstanceCount *
					OcclusionInstanceDataSize)));

			int opaqueBatchCount =
				_sceneCollector.OpaqueBatchCount;

			if (opaqueBatchCount > 0)
			{
				_graphicsDevice.UpdateBuffer(
					_occlusionIndirectBuffer!,
					0,
					ref _occlusionIndirectUploadData[0],
					checked((uint)(
						opaqueBatchCount *
						IndexedIndirectCommandSize)));
			}

			EnsureOcclusionTextures();

			_graphicsDevice.UpdateBuffer(
				_occlusionCullParametersBuffer!,
				0,
				new OcclusionCullParameters(
					frame.OcclusionViewProjection,
					_renderWidth,
					_renderHeight,
					_hiZMipViews.Length,
					frame.OpaqueInstanceCount,
					_graphicsDevice.IsClipSpaceYInverted));
		}

		_graphicsDevice.UpdateBuffer(
			_cameraBuffer,
			0,
			new CameraBuffer(
				frame.ViewProjection,
				(float)time));

		_graphicsDevice.UpdateBuffer(
			_occlusionCameraBuffer,
			0,
			new CameraBuffer(
				frame.OcclusionViewProjection));

		_graphicsDevice.UpdateBuffer(
			_skyBuffer,
			0,
			new SkyBuffer(
				frame.InverseViewProjection,
				(float)time));
	}

	private void EnsureInstanceUploadCapacity(int requiredCount)
	{
		if (_instanceUploadData.Length >= requiredCount &&
			_occlusionUploadData.Length >= requiredCount &&
			_occlusionIndirectUploadData.Length >= requiredCount)
		{
			return;
		}

		int capacity = Math.Max(
			1,
			Math.Max(
				Math.Max(
					_instanceUploadData.Length,
					_occlusionUploadData.Length),
				_occlusionIndirectUploadData.Length));

		while (capacity < requiredCount)
		{
			if (capacity > int.MaxValue / 2)
			{
				capacity = requiredCount;
				break;
			}

			capacity *= 2;
		}

		Array.Resize(
			ref _instanceUploadData,
			capacity);

		Array.Resize(
			ref _occlusionUploadData,
			capacity);

		Array.Resize(
			ref _occlusionIndirectUploadData,
			capacity);
	}

	private void EnsureInstanceBufferCapacity(int requiredCapacity)
	{
		if (_instanceBuffer != null &&
			_instanceBufferCapacity >= requiredCapacity)
		{
			return;
		}

		int capacity =
			_instanceBufferCapacity == 0
				? 4096
				: _instanceBufferCapacity;

		while (capacity < requiredCapacity)
		{
			if (capacity > int.MaxValue / 2)
			{
				capacity = requiredCapacity;
				break;
			}

			capacity *= 2;
		}

		uint bufferSize =
			checked((uint)(capacity * InstanceDataSize));

		BufferUsage instanceBufferUsage =
			BufferUsage.VertexBuffer;

		uint instanceStride = 0;

		if (_occlusionCullingSupported)
		{
			instanceBufferUsage |=
				BufferUsage.StructuredBufferReadOnly;

			instanceStride =
				(uint)InstanceDataSize;
		}

		DeviceBuffer newBuffer = Factory.CreateBuffer(
			new BufferDescription(
				bufferSize,
				instanceBufferUsage,
				instanceStride));

		if (_occlusionCullingSupported)
		{
			_occlusionCullResourceSet?.Dispose();
			_occlusionCullResourceSet = null;
		}

		_instanceBuffer?.Dispose();

		_instanceBuffer = newBuffer;
		_instanceBufferCapacity = capacity;

		if (_occlusionCullingSupported)
			RecreateOcclusionCullResourceSet();
	}

	private void RecordOcclusionCullingPass(FrameContext frame)
	{
		_commandList.SetFramebuffer(
			_occlusionFramebuffer!);

		_commandList.SetFullViewports();

		_commandList.ClearDepthStencil(1.0f);

		_commandList.SetPipeline(
			_occlusionDepthPipeline!);

		_commandList.SetGraphicsResourceSet(
			0,
			_occlusionCameraResourceSet);

		foreach (SceneDrawBatch batch in _sceneCollector.OpaqueBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			MeshBuffer meshBuffer =
				GetOrCreateMeshBuffer(batch.Mesh);

			_commandList.SetVertexBuffer(
				0,
				meshBuffer.PositionBuffer);

			if (meshBuffer.NormalBuffer != null)
			{
				_commandList.SetVertexBuffer(
					1,
					meshBuffer.NormalBuffer);
			}

			if (meshBuffer.UVBuffer != null)
			{
				_commandList.SetVertexBuffer(
					2,
					meshBuffer.UVBuffer);
			}

			_commandList.SetVertexBuffer(
				3,
				_instanceBuffer!,
				checked((uint)(
					batch.InstanceStart *
					InstanceDataSize)));

			_commandList.SetIndexBuffer(
				meshBuffer.IndexBuffer,
				IndexFormat.UInt32);

			_commandList.DrawIndexed(
				meshBuffer.IndexCount,
				(uint)batch.InstanceCount,
				0,
				0,
				0);
		}

		BuildHiZMipChain();

		DispatchOcclusionCull(frame);
	}

	private void BuildHiZMipChain()
	{
		_commandList.SetPipeline(
			_hiZCopyPipeline!);

		_commandList.SetComputeResourceSet(
			0,
			_hiZCopyResourceSet!);

		_commandList.Dispatch(
			(uint)((_renderWidth + 7) / 8),
			(uint)((_renderHeight + 7) / 8),
			1);

		_commandList.SetPipeline(
			_hiZDownsamplePipeline!);

		for (int mip = 1; mip < _hiZMipViews.Length; mip++)
		{
			_commandList.SetComputeResourceSet(
				0,
				_hiZDownsampleResourceSets[mip - 1]);

			int mipWidth =
				Math.Max(1, _renderWidth >> mip);

			int mipHeight =
				Math.Max(1, _renderHeight >> mip);

			_commandList.Dispatch(
				(uint)((mipWidth + 7) / 8),
				(uint)((mipHeight + 7) / 8),
				1);
		}
	}

	private void DispatchOcclusionCull(FrameContext frame)
	{
		_commandList.SetPipeline(
			_occlusionCullPipeline!);

		_commandList.SetComputeResourceSet(
			0,
			_occlusionCullResourceSet!);

		_commandList.Dispatch(
			(uint)((frame.OpaqueInstanceCount + 63) / 64),
			1,
			1);
	}

	private void RecordShadowPass(FrameContext frame)
	{
		if (!_shadowMapSupported ||
			_shadowFramebuffer == null ||
			_shadowPipeline == null)
		{
			return;
		}

		_commandList.SetFramebuffer(
			_shadowFramebuffer);

		_commandList.SetFullViewports();

		_commandList.ClearDepthStencil(1.0f);

		_commandList.SetPipeline(
			_shadowPipeline);

		_commandList.SetGraphicsResourceSet(
			0,
			_shadowCameraResourceSet);

		foreach (SceneShadowDrawBatch batch in
			_sceneCollector.ShadowBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			MeshBuffer meshBuffer =
				GetOrCreateMeshBuffer(batch.Mesh);

			_commandList.SetVertexBuffer(
				0,
				meshBuffer.PositionBuffer);

			_commandList.SetVertexBuffer(
				1,
				_shadowInstanceBuffer!,
				checked((uint)(
					batch.InstanceStart *
					InstanceDataSize)));

			_commandList.SetIndexBuffer(
				meshBuffer.IndexBuffer,
				IndexFormat.UInt32);

			_commandList.DrawIndexed(
				meshBuffer.IndexCount,
				(uint)batch.InstanceCount,
				0,
				0,
				0);

			frame.ShadowDrawCalls++;
		}
	}

	private void RecordMainPass(
		FrameContext frame,
		bool renderUI)
	{
		_commandList.SetFramebuffer(
			_graphicsDevice.SwapchainFramebuffer);

		_commandList.SetFullViewports();

		_commandList.ClearColorTarget(
			0,
			RgbaFloat.Black);

		_commandList.ClearDepthStencil(0.0f);

		RecordSkyPass(frame);
		RecordOpaquePass(frame);
		RecordTransparentPass(frame);

		if (renderUI)
			_uiRenderer.Record(_commandList);
	}

	private void RecordSkyPass(FrameContext frame)
	{
		_commandList.SetPipeline(
			_skyPipeline);

		_commandList.SetGraphicsResourceSet(
			0,
			_skyResourceSet);

		_commandList.Draw(3);

		frame.SkyDrawCalls++;
	}

	private void RecordOpaquePass(FrameContext frame)
	{
		Pipeline? boundPipeline = null;
		Guid boundMaterialId = Guid.Empty;
		bool hasBoundMaterial = false;

		foreach (SceneDrawBatch batch in _sceneCollector.OpaqueBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			ShaderProgramResources program =
				GetOrCreateShaderProgram(batch.Material.Shader);

			if (!ReferenceEquals(
				boundPipeline,
				program.OpaquePipeline))
			{
				_commandList.SetPipeline(
					program.OpaquePipeline);

				_commandList.SetGraphicsResourceSet(
					0,
					_cameraResourceSet);

				_commandList.SetGraphicsResourceSet(
					2,
					_lightingResourceSet);

				boundPipeline = program.OpaquePipeline;

				hasBoundMaterial = false;
			}

			if (!hasBoundMaterial ||
				boundMaterialId != batch.Material.Id)
			{
				BindMaterial(batch.Material);

				boundMaterialId = batch.Material.Id;
				hasBoundMaterial = true;
			}

			MeshBuffer meshBuffer =
				GetOrCreateMeshBuffer(batch.Mesh);

			BindMeshVertices(
				meshBuffer,
				batch.InstanceStart);

			if (frame.UseOcclusionCulling)
			{
				_commandList.SetVertexBuffer(
					3,
					_occlusionVisibleInstanceBuffer!,
					checked((uint)(
						batch.InstanceStart *
						InstanceDataSize)));

				_commandList.DrawIndexedIndirect(
					_occlusionIndirectBuffer!,
					checked((uint)(
						batch.BatchIndex *
						IndexedIndirectCommandSize)),
					1,
					(uint)IndexedIndirectCommandSize);
			}
			else
			{
				_commandList.SetVertexBuffer(
					3,
					_instanceBuffer!,
					checked((uint)(
						batch.InstanceStart *
						InstanceDataSize)));

				_commandList.DrawIndexed(
					meshBuffer.IndexCount,
					(uint)batch.InstanceCount,
					0,
					0,
					0);
			}

			frame.OpaqueDrawCalls++;
		}
	}

	private void RecordTransparentPass(FrameContext frame)
	{
		if (_sceneCollector.SortedTransparentBatches.Count == 0)
			return;

		Pipeline? boundPipeline = null;
		Guid boundMaterialId = Guid.Empty;
		bool hasBoundMaterial = false;

		foreach (SceneTransparentBatch batch in
			_sceneCollector.SortedTransparentBatches)
		{
			if (batch.InstanceCount == 0)
				continue;

			ShaderProgramResources program =
				GetOrCreateShaderProgram(batch.Material.Shader);

			if (!ReferenceEquals(
				boundPipeline,
				program.TransparentPipeline))
			{
				_commandList.SetPipeline(
					program.TransparentPipeline);

				_commandList.SetGraphicsResourceSet(
					0,
					_cameraResourceSet);

				_commandList.SetGraphicsResourceSet(
					2,
					_lightingResourceSet);

				boundPipeline = program.TransparentPipeline;

				hasBoundMaterial = false;
			}

			if (!hasBoundMaterial ||
				boundMaterialId != batch.Material.Id)
			{
				BindMaterial(batch.Material);

				boundMaterialId = batch.Material.Id;
				hasBoundMaterial = true;
			}

			MeshBuffer meshBuffer =
				GetOrCreateMeshBuffer(batch.Mesh);

			BindMeshVertices(
				meshBuffer,
				batch.InstanceStart);

			_commandList.SetVertexBuffer(
				3,
				_instanceBuffer!,
				checked((uint)(
					batch.InstanceStart *
					InstanceDataSize)));

			_commandList.DrawIndexed(
				meshBuffer.IndexCount,
				(uint)batch.InstanceCount,
				0,
				0,
				0);

			frame.TransparentDrawCalls++;
		}
	}

	/// <summary>
	/// Updates a material GPU buffer only when its parameters have actually changed.
	/// </summary>
	private void BindMaterial(Material material)
	{
		MaterialResources resources =
			GetOrCreateMaterialResources(material);

		Vector4 albedoColor = new(
			(float)material.AlbedoColor.X,
			(float)material.AlbedoColor.Y,
			(float)material.AlbedoColor.Z,
			(float)material.AlbedoColor.W);

		Vector4 emissionColor = new(
			(float)material.EmissionColor.X,
			(float)material.EmissionColor.Y,
			(float)material.EmissionColor.Z,
			(float)material.EmissionColor.W);

		Vector2 tiling = new(
			(float)material.Tiling.X,
			(float)material.Tiling.Y);

		Vector2 offset = new(
			(float)material.Offset.X,
			(float)material.Offset.Y);

		MaterialBuffer materialBuffer = new(
			albedoColor,
			(float)material.Opacity,
			emissionColor,
			(float)material.EmissionStrength,
			material.TextureTiling,
			tiling,
			offset);

		if (!resources.HasUploadedBuffer ||
			!resources.LastUploadedBuffer.Equals(materialBuffer))
		{
			_graphicsDevice.UpdateBuffer(
				resources.Buffer,
				0,
				materialBuffer);

			resources.LastUploadedBuffer =
				materialBuffer;

			resources.HasUploadedBuffer = true;
		}

		_commandList.SetGraphicsResourceSet(
			1,
			resources.ResourceSet);
	}

	private void BindMeshVertices(
		MeshBuffer meshBuffer,
		int instanceStart)
	{
		_commandList.SetVertexBuffer(
			0,
			meshBuffer.PositionBuffer);

		if (meshBuffer.NormalBuffer != null)
		{
			_commandList.SetVertexBuffer(
				1,
				meshBuffer.NormalBuffer);
		}

		if (meshBuffer.UVBuffer != null)
		{
			_commandList.SetVertexBuffer(
				2,
				meshBuffer.UVBuffer);
		}

		_commandList.SetIndexBuffer(
			meshBuffer.IndexBuffer,
			IndexFormat.UInt32);
	}

	private void LogDrawCalls(FrameContext frame)
	{
		long currentTime =
			Environment.TickCount64;

		if (currentTime - _lastDrawCallLogTime < 1000)
			return;

		_lastDrawCallLogTime = currentTime;

		int totalDrawCalls =
			frame.SkyDrawCalls +
			frame.ShadowDrawCalls +
			frame.OpaqueDrawCalls +
			frame.TransparentDrawCalls;

		Logger.Debug(
			"RenderStats",
			$"Draw calls: {totalDrawCalls} " +
			$"(Sky: {frame.SkyDrawCalls}, Shadows: {frame.ShadowDrawCalls}, " +
			$"Opaque: {frame.OpaqueDrawCalls}, Transparent: {frame.TransparentDrawCalls}) | " +
			$"Instances: {frame.TotalInstanceCount}, Shadow instances: {frame.ShadowInstanceCount}");
	}

	private static FrameContext EmptyFrameContext() => new()
	{
		ViewProjection = Matrix4x4.Identity,
		OcclusionViewProjection = Matrix4x4.Identity,
		InverseViewProjection = Matrix4x4.Identity,

		TotalInstanceCount = 0,
		OpaqueInstanceCount = 0,

		UseOcclusionCulling = false,

		ShadowsEnabled = false,
		ShadowViewProjection = Matrix4x4.Identity,
		ShadowInstanceCount = 0
	};

	private static string? NormalizeTexturePath(string? path)
	{
		return string.IsNullOrWhiteSpace(path)
			? null
			: Path.GetFullPath(path);
	}

	private bool TextureHasAlpha(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return false;

		string fullPath = Path.GetFullPath(path);

		if (_textureAlphaCache.TryGetValue(
			fullPath,
			out bool cached))
		{
			return cached;
		}

		_ = GetOrCreateTexture(fullPath);

		return _textureAlphaCache.TryGetValue(
			fullPath,
			out cached) && cached;
	}

	private Texture GetOrCreateTexture(string path)
	{
		string fullPath =
			Path.GetFullPath(path);

		if (_textureCache.TryGetValue(
			fullPath,
			out Texture? existing))
		{
			return existing;
		}

		Texture texture = TextureLoader.Load(
			Factory,
			_graphicsDevice,
			_textureUploadCommandList,
			fullPath,
			_gpuTextureCompressor,
			out bool hasAlpha,
			out int mipLevels);

		_textureCache.Add(
			fullPath,
			texture);

		_textureAlphaCache[fullPath] =
			hasAlpha;

		return texture;
	}

	private MaterialResources GetOrCreateMaterialResources(
		Material material)
	{
		string? texturePath =
			NormalizeTexturePath(material.Albedo);

		if (_materialCache.TryGetValue(
			material.Id,
			out MaterialResources? existing))
		{
			if (!ShaderPathComparer.Equals(
				existing.TexturePath ?? string.Empty,
				texturePath ?? string.Empty))
			{
				Texture replacementTexture =
					texturePath == null
						? _whiteTexture
						: GetOrCreateTexture(texturePath);

				ResourceSet replacementResourceSet =
					Factory.CreateResourceSet(
						new ResourceSetDescription(
							_materialLayout,
							existing.Buffer,
							replacementTexture,
							_textureSampler));

				existing.ReplaceTextureResource(
					replacementResourceSet,
					texturePath);
			}

			return existing;
		}

		Texture texture =
			texturePath == null
				? _whiteTexture
				: GetOrCreateTexture(texturePath);

		DeviceBuffer? buffer = null;
		ResourceSet? resourceSet = null;

		try
		{
			buffer = Factory.CreateBuffer(
				new BufferDescription(
					(uint)Marshal.SizeOf<MaterialBuffer>(),
					BufferUsage.UniformBuffer));

			resourceSet = Factory.CreateResourceSet(
				new ResourceSetDescription(
					_materialLayout,
					buffer,
					texture,
					_textureSampler));

			MaterialResources resources = new(
				buffer,
				resourceSet,
				texturePath);

			_materialCache.Add(
				material.Id,
				resources);

			return resources;
		}
		catch (Exception creationException)
		{
			List<Exception>? cleanupFailures = null;
			TryDisposeResource(resourceSet, ref cleanupFailures);
			TryDisposeResource(buffer, ref cleanupFailures);

			if (cleanupFailures is { Count: > 0 })
			{
				cleanupFailures.Insert(0, creationException);
				throw new AggregateException(
					$"Material resource creation failed for material {material.Id} and one or more partial resources could not be disposed.",
					cleanupFailures);
			}

			throw;
		}
	}

	private MeshBuffer GetOrCreateMeshBuffer(Mesh mesh)
	{
		MeshBuffer buffer = _meshCache.Acquire(mesh);
		_meshesUsedThisFrame[mesh.Id] = mesh;
		return buffer;
	}

	private MeshBuffer CreateMeshBuffer(Mesh mesh)
	{
		MeshData data = mesh.Data;

		if (data.VertexCount <= 0)
		{
			throw new InvalidOperationException(
				$"Mesh {mesh.Id} has no vertices.");
		}

		if (data.IndexCount <= 0)
		{
			throw new InvalidOperationException(
				$"Mesh {mesh.Id} has no indices.");
		}

		Vector3[] positions =
			new Vector3[data.VertexCount];

		for (int i = 0; i < data.VertexCount; i++)
		{
			positions[i] = new Vector3(
				(float)data.Positions[i].X,
				(float)data.Positions[i].Y,
				(float)data.Positions[i].Z);
		}

		if (!data.HasNormals)
		{
			throw new InvalidOperationException(
				$"Mesh {mesh.Id} has no normals. " +
				"Veonex material pipelines require a normal vertex stream.");
		}

		Vector3[] normals =
			new Vector3[data.VertexCount];

		for (int i = 0; i < data.VertexCount; i++)
		{
			normals[i] = new Vector3(
				(float)data.Normals[i].X,
				(float)data.Normals[i].Y,
				(float)data.Normals[i].Z);
		}

		Vector2[] uvs =
			new Vector2[data.VertexCount];

		if (data.HasUVs)
		{
			for (int i = 0; i < data.VertexCount; i++)
			{
				uvs[i] = new Vector2(
					(float)data.UVs[i].X,
					(float)data.UVs[i].Y);
			}
		}

		DeviceBuffer? positionBuffer = null;
		DeviceBuffer? normalBuffer = null;
		DeviceBuffer? uvBuffer = null;
		DeviceBuffer? indexBuffer = null;

		try
		{
			positionBuffer = Factory.CreateBuffer(
				new BufferDescription(
					checked((uint)(
						data.VertexCount *
						sizeof(float) *
						3)),
					BufferUsage.VertexBuffer));

			_graphicsDevice.UpdateBuffer(
				positionBuffer,
				0,
				positions);

			normalBuffer = Factory.CreateBuffer(
				new BufferDescription(
					checked((uint)(
						data.VertexCount *
						sizeof(float) *
						3)),
					BufferUsage.VertexBuffer));

			_graphicsDevice.UpdateBuffer(
				normalBuffer,
				0,
				normals);

			// Meshes without UVs receive a zero-filled UV stream.
			uvBuffer = Factory.CreateBuffer(
				new BufferDescription(
					checked((uint)(
						data.VertexCount *
						sizeof(float) *
						2)),
					BufferUsage.VertexBuffer));

			_graphicsDevice.UpdateBuffer(
				uvBuffer,
				0,
				uvs);

			indexBuffer = Factory.CreateBuffer(
				new BufferDescription(
					checked((uint)(
						data.IndexCount *
						sizeof(uint))),
					BufferUsage.IndexBuffer));

			_graphicsDevice.UpdateBuffer(
				indexBuffer,
				0,
				data.Indices);

			long estimatedAllocatedBytes = checked(
				(long)data.VertexCount * sizeof(float) * 8L +
				(long)data.IndexCount * sizeof(uint));

			MeshBuffer result = new(
				positionBuffer,
				indexBuffer,
				(uint)data.IndexCount,
				normalBuffer,
				uvBuffer,
				estimatedAllocatedBytes);

			positionBuffer = null;
			normalBuffer = null;
			uvBuffer = null;
			indexBuffer = null;

			return result;
		}
		catch (Exception creationException)
		{
			List<Exception>? cleanupFailures = null;
			TryDisposePartialBuffer(positionBuffer, ref cleanupFailures);
			TryDisposePartialBuffer(normalBuffer, ref cleanupFailures);
			TryDisposePartialBuffer(uvBuffer, ref cleanupFailures);
			TryDisposePartialBuffer(indexBuffer, ref cleanupFailures);

			if (cleanupFailures is { Count: > 0 })
			{
				cleanupFailures.Insert(0, creationException);
				throw new AggregateException(
					$"Mesh buffer creation failed for mesh {mesh.Id}, and one or more partial buffers could not be disposed.",
					cleanupFailures);
			}

			throw;
		}
	}

	private static void TryDisposePartialBuffer(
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

	private static Matrix4x4 CreateViewMatrix(Camera camera)
	{
		Transform transform =
			camera.Entity.Get<Transform>();

		DQuaternion rotation =
			transform.Quaternion;

		DVector3 forwardD =
			rotation * new DVector3(0.0, 0.0, 1.0);

		DVector3 upD =
			rotation * new DVector3(0.0, 1.0, 0.0);

		Vector3 forward = new(
			(float)forwardD.X,
			(float)forwardD.Y,
			(float)forwardD.Z);

		Vector3 up = new(
			(float)upD.X,
			(float)upD.Y,
			(float)upD.Z);

		// The camera is positioned at the origin of the camera-relative coordinate system.
		return Matrix4x4.CreateLookAt(
			Vector3.Zero,
			forward,
			up);
	}

	public void ResizeRenderTarget(
		int width,
		int height)
	{
		if (width <= 0 || height <= 0)
			return;

		if (_renderWidth == width &&
			_renderHeight == height)
		{
			return;
		}

		_graphicsDevice.ResizeMainWindow(
			(uint)width,
			(uint)height);

		_renderWidth = width;
		_renderHeight = height;
	}

	public void ToggleFullscreen()
	{
		SetFullscreen(!_fullscreen);
	}

	public void SetFullscreen(bool fullscreen)
	{
		if (_fullscreen == fullscreen)
			return;

		if (!SDL3.SDL_SetWindowFullscreen(
			_window,
			fullscreen))
		{
			throw new InvalidOperationException(
				$"Failed to change fullscreen mode: {SDL3.SDL_GetError()}");
		}

		_fullscreen = fullscreen;
	}

	public void SetMouseCapture(bool captured)
	{
		if (MouseCaptured == captured)
			return;

		if (!SDL3.SDL_SetWindowRelativeMouseMode(
			_window,
			captured))
		{
			throw new InvalidOperationException(
				$"Failed to change mouse capture mode: {SDL3.SDL_GetError()}");
		}

		MouseCaptured = captured;
	}

	private void DisposeOcclusionResources()
	{
		_occlusionCullResourceSet?.Dispose();
		_occlusionCullResourceSet = null;

		DisposeOcclusionTextures();

		_occlusionDepthPipeline?.Dispose();
		_occlusionDepthPipeline = null;

		_hiZCopyPipeline?.Dispose();
		_hiZCopyPipeline = null;

		_hiZDownsamplePipeline?.Dispose();
		_hiZDownsamplePipeline = null;

		_occlusionCullPipeline?.Dispose();
		_occlusionCullPipeline = null;

		if (_occlusionDepthShaders != null)
		{
			foreach (Shader shader in _occlusionDepthShaders)
				shader.Dispose();

			_occlusionDepthShaders = null;
		}

		_hiZCopyShader?.Dispose();
		_hiZCopyShader = null;

		_hiZDownsampleShader?.Dispose();
		_hiZDownsampleShader = null;

		_occlusionCullShader?.Dispose();
		_occlusionCullShader = null;

		_occlusionMetadataBuffer?.Dispose();
		_occlusionMetadataBuffer = null;

		_occlusionVisibleInstanceBuffer?.Dispose();
		_occlusionVisibleInstanceBuffer = null;

		_occlusionIndirectBuffer?.Dispose();
		_occlusionIndirectBuffer = null;

		_occlusionBufferCapacity = 0;

		_occlusionCullParametersBuffer?.Dispose();
		_occlusionCullParametersBuffer = null;

		_occlusionBuildLayout?.Dispose();
		_occlusionBuildLayout = null;

		_occlusionCullLayout?.Dispose();
		_occlusionCullLayout = null;
	}

	public void Dispose()
	{
		if (_disposed)
			return;

		_disposed = true;
		List<Exception>? failures = null;

		void Try(Action action)
		{
			try
			{
				action();
			}
			catch (Exception exception)
			{
				(failures ??= []).Add(exception);
			}
		}

		void TryDispose(IDisposable? resource)
			=> TryDisposeResource(resource, ref failures);

		void TryDisposeEach<TResource>(IEnumerable<TResource>? resources)
			where TResource : class, IDisposable
		{
			if (resources is null)
				return;

			foreach (TResource resource in resources)
				TryDispose(resource);
		}

		Try(() => _graphicsDevice.WaitForIdle());

		while (_inFlightFrameFences.Count > 0)
		{
			SubmittedFrameFence submitted = _inFlightFrameFences.Dequeue();
			TryDispose(submitted.Fence);
			_completedFrameSerial = Math.Max(
				_completedFrameSerial,
				submitted.Serial);
		}

		TryDispose(_commandList);
		TryDispose(_textureUploadCommandList);
		TryDispose(_lightingResourceSet);

		TryDisposeEach(_shaderCache.Values);
		_shaderCache.Clear();
		_resolvedShaderPaths.Clear();

		TryDispose(_skyPipeline);
		TryDispose(_shadowPipeline);
		TryDisposeEach(_shadowShaders);
		TryDispose(_shadowFramebuffer);
		TryDispose(_shadowTextureView);
		TryDispose(_shadowTexture);
		TryDispose(_shadowInstanceBuffer);
		_shadowInstanceBuffer = null;
		_shadowInstanceUploadData = Array.Empty<RenderInstanceData>();

		Try(() => _sceneCollector.Clear());

		TryDispose(_occlusionCullResourceSet);
		TryDispose(_hiZCopyResourceSet);
		TryDisposeEach(_hiZDownsampleResourceSets);
		TryDispose(_occlusionFramebuffer);
		TryDisposeEach(_hiZMipViews);
		TryDispose(_occlusionDepthView);
		TryDispose(_hiZFullView);
		TryDispose(_occlusionDepthTexture);
		TryDispose(_hiZTexture);
		TryDispose(_occlusionDepthPipeline);
		TryDispose(_hiZCopyPipeline);
		TryDispose(_hiZDownsamplePipeline);
		TryDispose(_occlusionCullPipeline);
		TryDisposeEach(_occlusionDepthShaders);
		TryDispose(_hiZCopyShader);
		TryDispose(_hiZDownsampleShader);
		TryDispose(_occlusionCullShader);
		TryDispose(_occlusionCullParametersBuffer);
		TryDispose(_occlusionMetadataBuffer);
		TryDispose(_occlusionVisibleInstanceBuffer);
		TryDispose(_occlusionIndirectBuffer);
		TryDispose(_occlusionBuildLayout);
		TryDispose(_occlusionCullLayout);
		_occlusionBufferCapacity = 0;

		TryDisposeEach(_skyShaders);
		TryDisposeEach(_materialCache.Values);
		_materialCache.Clear();
		TryDisposeEach(_textureCache.Values);
		_textureCache.Clear();
		_textureAlphaCache.Clear();

		TryDispose(_meshCache);
		TryDispose(_instanceBuffer);
		_instanceBuffer = null;
		_instanceBufferCapacity = 0;
		_instanceUploadData = Array.Empty<RenderInstanceData>();
		_occlusionUploadData = Array.Empty<RenderOcclusionInstanceData>();
		_occlusionIndirectUploadData = Array.Empty<IndirectDrawIndexedArguments>();

		TryDispose(_cameraResourceSet);
		TryDispose(_cameraBuffer);
		TryDispose(_occlusionCameraResourceSet);
		TryDispose(_occlusionCameraBuffer);
		TryDispose(_shadowCameraResourceSet);
		TryDispose(_shadowCameraBuffer);
		TryDispose(_shadowMatrixBuffer);
		TryDispose(_cameraLayout);
		TryDispose(_materialLayout);
		TryDispose(_lightingBuffer);
		TryDispose(_lightingLayout);
		TryDispose(_whiteTexture);
		TryDispose(_textureSampler);
		TryDispose(_linearSampler);
		TryDispose(_shadowSampler);
		TryDispose(_skyResourceSet);
		TryDispose(_skyBuffer);
		TryDispose(_skyLayout);
		TryDispose(_uiRenderer);
		TryDispose(_gpuTextureCompressor);

		// GraphicsDevice is the final owner boundary: all child resources must be
		// disposed even when one of the earlier cleanup operations failed.
		TryDispose(_graphicsDevice);

		if (_window != null)
			Try(() => SDL3.SDL_DestroyWindow(_window));

		ThrowCleanupFailures(
			"One or more renderer resources failed to dispose.",
			failures);
	}
}