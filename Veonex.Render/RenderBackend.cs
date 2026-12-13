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
using System.Diagnostics;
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
	private readonly WindowParameters _parameters;
	private readonly SDL_Window* _window;

	private readonly GraphicsDevice _graphicsDevice;
	private readonly CommandList _commandList;
	private readonly CommandList _textureUploadCommandList;

	private readonly GpuTextureCompressor? _gpuTextureCompressor;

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

	private readonly Dictionary<Guid, MeshBuffer> _meshCache = [];
	private readonly Dictionary<Guid, MaterialResources> _materialCache = [];

	private readonly Dictionary<string, Texture> _textureCache =
		new(ShaderPathComparer);

	private readonly Dictionary<string, bool> _textureAlphaCache =
		new(ShaderPathComparer);

	private readonly Dictionary<Guid, MeshBounds> _meshBoundsCache = [];

	private readonly Dictionary<BatchKey, DrawBatch> _drawBatches = [];

	private readonly Dictionary<BatchKey, TransparentBatch> _transparentBatches = [];
	private readonly List<TransparentBatch> _sortedTransparentBatches = [];

	private readonly Dictionary<Guid, ShadowDrawBatch> _shadowBatches = [];

	private DeviceBuffer? _shadowInstanceBuffer;
	private int _shadowInstanceBufferCapacity;

	private InstanceData[] _shadowInstanceUploadData = new InstanceData[1];

	private DeviceBuffer? _instanceBuffer;
	private int _instanceBufferCapacity;

	private InstanceData[] _instanceUploadData = new InstanceData[1];
	private OcclusionInstanceData[] _occlusionUploadData = new OcclusionInstanceData[1];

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
	public RenderStatistics LastFrameStatistics { get; private set; }
#endif

	public ResourceFactory Factory =>
		_graphicsDevice.ResourceFactory;

	private readonly record struct BatchKey(
		Guid MeshId,
		Guid MaterialId);

	private sealed class FrameContext
	{
		public required Matrix4x4 ViewProjection;
		public required Matrix4x4 OcclusionViewProjection;
		public required Matrix4x4 InverseViewProjection;
		public required FrustumPlane[] FrustumPlanes;

		public required int TotalInstanceCount;
		public required int OpaqueInstanceCount;
		public required bool UseOcclusionCulling;

		public int SkyDrawCalls;
		public int ShadowDrawCalls;
		public int OpaqueDrawCalls;
		public int TransparentDrawCalls;

		public int ShadowInstanceCount;

		public bool ShadowsEnabled;

#if VEONEX_RENDER_DIAGNOSTICS
		public double SceneCollectionMs;
		public double TransparentSortMs;
		public double InstancePackingMs;
#endif

		public Matrix4x4 ShadowViewProjection = Matrix4x4.Identity;

		public bool HasVisibleInstances =>
			TotalInstanceCount > 0;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct InstanceData
	{
		public Matrix4x4 Model;

		public Vector4 NormalRow0;
		public Vector4 NormalRow1;
		public Vector4 NormalRow2;
	}

	private static readonly int InstanceDataSize =
		Marshal.SizeOf<InstanceData>();

	[StructLayout(LayoutKind.Sequential)]
	private struct OcclusionInstanceData
	{
		public Vector4 CenterRadius;

		public uint BatchIndex;
		public uint OutputStart;

		public uint Padding0;
		public uint Padding1;
	}

	private static readonly int OcclusionInstanceDataSize =
		Marshal.SizeOf<OcclusionInstanceData>();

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

	private sealed class DrawBatch
	{
		public Mesh Mesh { get; }
		public Material Material { get; }

		private InstanceData[] _instances = new InstanceData[4];

		private OcclusionInstanceData[] _occlusionInstances =
			new OcclusionInstanceData[4];

		public int InstanceCount { get; private set; }

		public int InstanceStart { get; set; }
		public int BatchIndex { get; set; }

		public DrawBatch(Mesh mesh, Material material)
		{
			Mesh = mesh;
			Material = material;
		}

		public void Reset()
		{
			InstanceCount = 0;
			InstanceStart = 0;
			BatchIndex = 0;
		}

		public void AddInstance(
			InstanceData instance,
			Vector3 relativeCenter,
			float worldRadius)
		{
			if (InstanceCount == _instances.Length)
			{
				int newLength = checked(_instances.Length * 2);

				Array.Resize(ref _instances, newLength);
				Array.Resize(ref _occlusionInstances, newLength);
			}

			_instances[InstanceCount] = instance;

			_occlusionInstances[InstanceCount] = new OcclusionInstanceData
			{
				CenterRadius = new Vector4(
					relativeCenter,
					worldRadius)
			};

			InstanceCount++;
		}

		public void CopyInstancesTo(
			InstanceData[] destination,
			int destinationStart)
		{
			Array.Copy(
				_instances,
				0,
				destination,
				destinationStart,
				InstanceCount);
		}

		public void CopyOcclusionInstancesTo(
			OcclusionInstanceData[] destination,
			int destinationStart)
		{
			for (int i = 0; i < InstanceCount; i++)
			{
				OcclusionInstanceData data = _occlusionInstances[i];

				data.BatchIndex = (uint)BatchIndex;
				data.OutputStart = (uint)InstanceStart;

				destination[destinationStart + i] = data;
			}
		}
	}

	private sealed class ShadowDrawBatch
	{
		public Mesh Mesh { get; }

		private InstanceData[] _instances = new InstanceData[4];

		public int InstanceCount { get; private set; }
		public int InstanceStart { get; set; }

		public ShadowDrawBatch(Mesh mesh)
		{
			Mesh = mesh;
		}

		public void Reset()
		{
			InstanceCount = 0;
			InstanceStart = 0;
		}

		public void AddInstance(InstanceData instance)
		{
			if (InstanceCount == _instances.Length)
			{
				Array.Resize(
					ref _instances,
					checked(_instances.Length * 2));
			}

			_instances[InstanceCount++] = instance;
		}

		public void CopyInstancesTo(
			InstanceData[] destination,
			int destinationStart)
		{
			Array.Copy(
				_instances,
				0,
				destination,
				destinationStart,
				InstanceCount);
		}
	}

	private readonly record struct DirectionalLightData(
		bool Enabled,
		Vector3 Direction,
		Vector3 Color,
		float Intensity);

	private sealed class TransparentDepthComparer : IComparer<float>
	{
		public static readonly TransparentDepthComparer Instance = new();

		public int Compare(float left, float right) =>
			right.CompareTo(left);
	}

	private sealed class TransparentBatchComparer : IComparer<TransparentBatch>
	{
		public static readonly TransparentBatchComparer Instance = new();

		public int Compare(TransparentBatch left, TransparentBatch right)
		{
			int depthComparison =
				right.AverageViewDepth.CompareTo(left.AverageViewDepth);

			if (depthComparison != 0)
				return depthComparison;

			int meshComparison = left.Mesh.Id.CompareTo(right.Mesh.Id);

			if (meshComparison != 0)
				return meshComparison;

			return left.Material.Id.CompareTo(right.Material.Id);
		}
	}

	private sealed class TransparentBatch
	{
		public Mesh Mesh { get; }
		public Material Material { get; }

		private InstanceData[] _instances = new InstanceData[4];
		private float[] _viewDepths = new float[4];
		private double _viewDepthSum;

		public int InstanceCount { get; private set; }
		public int InstanceStart { get; set; }

		public double AverageViewDepth =>
			InstanceCount == 0
				? double.NegativeInfinity
				: _viewDepthSum / InstanceCount;

		public TransparentBatch(Mesh mesh, Material material)
		{
			Mesh = mesh;
			Material = material;
		}

		public void Reset()
		{
			InstanceCount = 0;
			InstanceStart = 0;
			_viewDepthSum = 0.0;
		}

		public void AddInstance(InstanceData instance, float viewDepth)
		{
			if (InstanceCount == _instances.Length)
			{
				int newLength = checked(_instances.Length * 2);

				Array.Resize(ref _instances, newLength);
				Array.Resize(ref _viewDepths, newLength);
			}

			_instances[InstanceCount] = instance;
			_viewDepths[InstanceCount] = viewDepth;
			_viewDepthSum += viewDepth;
			InstanceCount++;
		}

		public void SortInstances()
		{
			if (InstanceCount <= 1)
				return;

			Array.Sort(
				_viewDepths,
				_instances,
				0,
				InstanceCount,
				TransparentDepthComparer.Instance);
		}

		public void CopyInstancesTo(
			InstanceData[] destination,
			int destinationStart)
		{
			Array.Copy(
				_instances,
				0,
				destination,
				destinationStart,
				InstanceCount);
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
			ResourceSet.Dispose();
			Buffer.Dispose();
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
			TransparentPipeline.Dispose();
			OpaquePipeline.Dispose();

			foreach (Shader shader in Shaders)
				shader.Dispose();
		}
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

	private readonly struct MeshBounds
	{
		public Vector3 Center { get; }
		public float Radius { get; }

		public MeshBounds(
			Vector3 center,
			float radius)
		{
			Center = center;
			Radius = radius;
		}
	}

	private readonly struct FrustumPlane
	{
		public Vector3 Normal { get; }
		public float Distance { get; }

		public FrustumPlane(
			Vector3 normal,
			float distance)
		{
			float length = normal.Length();

			if (length > 0.000001f)
			{
				Normal = normal / length;
				Distance = distance / length;
			}
			else
			{
				Normal = normal;
				Distance = distance;
			}
		}
	}

	public RenderBackend(WindowParameters parameters)
	{
		ArgumentNullException.ThrowIfNull(parameters);

		if (parameters.Width <= 0)
			throw new ArgumentOutOfRangeException(nameof(parameters.Width));

		if (parameters.Height <= 0)
			throw new ArgumentOutOfRangeException(nameof(parameters.Height));

		_parameters = parameters;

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
			debug: true,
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
			framebuffer?.Dispose();
			texture?.Dispose();

			Logger.Warning(
				"Shadows",
				$"Shadow target unavailable: {ex.Message}",
				ex);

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
		catch
		{
			transparentPipeline?.Dispose();
			opaquePipeline?.Dispose();

			foreach (Shader shaderObject in shaders)
				shaderObject.Dispose();

			throw;
		}
	}

	/// <summary>
	/// Creates shader programs before command recording so pipeline creation never occurs inside a render pass.
	/// </summary>
	private void PrepareShaderProgramsForFrame()
	{
		foreach (DrawBatch batch in _drawBatches.Values)
		{
			if (batch.InstanceCount > 0)
				_ = GetOrCreateShaderProgram(batch.Material.Shader);
		}

		foreach (TransparentBatch batch in _sortedTransparentBatches)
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
		foreach (DrawBatch batch in _drawBatches.Values)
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
		if (_renderWidth <= 0 || _renderHeight <= 0)
			return;

#if VEONEX_RENDER_DIAGNOSTICS
		long cpuFrameStart = Stopwatch.GetTimestamp();
		long stageStart;
#endif

		FrameContext frame = PrepareFrameContext(
			scene,
			camera,
			time);

#if VEONEX_RENDER_DIAGNOSTICS
		double framePreparationMs =
			Stopwatch.GetElapsedTime(cpuFrameStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		bool hasUI =
			uiDocument is not null &&
			_uiRenderer.Prepare(
				uiDocument,
				_renderWidth,
				_renderHeight);
#if VEONEX_RENDER_DIAGNOSTICS
		double uiPreparationMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		PrepareShaderProgramsForFrame();
#if VEONEX_RENDER_DIAGNOSTICS
		double shaderPreparationMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		DirectionalLightData light = FindDirectionalLight(scene);
#if VEONEX_RENDER_DIAGNOSTICS
		double directionalLightSearchMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		frame.ShadowsEnabled =
			_shadowMapSupported &&
			frame.HasVisibleInstances &&
			light.Enabled &&
			light.Intensity > 0f;

		frame.ShadowViewProjection = Matrix4x4.Identity;
		frame.ShadowInstanceCount = 0;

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
			ResetShadowBatches();
		}
#if VEONEX_RENDER_DIAGNOSTICS
		double shadowPreparationMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		UploadFrameBuffers(frame, time);

		UpdateLighting(
			light,
			frame.ShadowsEnabled,
			frame.ShadowViewProjection);
#if VEONEX_RENDER_DIAGNOSTICS
		double bufferUploadMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		_commandList.Begin();

		if (frame.ShadowsEnabled)
			RecordShadowPass(frame);

		if (frame.UseOcclusionCulling)
			RecordOcclusionCullingPass(frame);

		RecordMainPass(
			frame,
			hasUI);

		_commandList.End();
#if VEONEX_RENDER_DIAGNOSTICS
		double commandRecordingMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		_graphicsDevice.SubmitCommands(_commandList);
#if VEONEX_RENDER_DIAGNOSTICS
		double submitCommandsMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		_graphicsDevice.SwapBuffers();
#if VEONEX_RENDER_DIAGNOSTICS
		double swapBuffersMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		LastFrameStatistics = new RenderStatistics
		{
			RenderFrameCpuTimeMs = Stopwatch.GetElapsedTime(cpuFrameStart).TotalMilliseconds,
			FramePreparationMs = framePreparationMs,
			SceneCollectionMs = frame.SceneCollectionMs,
			TransparentSortMs = frame.TransparentSortMs,
			InstancePackingMs = frame.InstancePackingMs,
			UiPreparationMs = uiPreparationMs,
			ShaderPreparationMs = shaderPreparationMs,
			DirectionalLightSearchMs = directionalLightSearchMs,
			ShadowPreparationMs = shadowPreparationMs,
			BufferUploadMs = bufferUploadMs,
			CommandRecordingMs = commandRecordingMs,
			SubmitCommandsMs = submitCommandsMs,
			SwapBuffersMs = swapBuffersMs,

			VisibleInstanceCount = frame.TotalInstanceCount,
			OpaqueInstanceCount = frame.OpaqueInstanceCount,
			TransparentInstanceCount =
				frame.TotalInstanceCount - frame.OpaqueInstanceCount,
			ShadowInstanceCount = frame.ShadowInstanceCount,

			OpaqueBatchCount = frame.OpaqueDrawCalls,
			TransparentBatchCount = _sortedTransparentBatches.Count,

			SkyDrawCalls = frame.SkyDrawCalls,
			ShadowDrawCalls = frame.ShadowDrawCalls,
			OpaqueDrawCalls = frame.OpaqueDrawCalls,
			TransparentDrawCalls = frame.TransparentDrawCalls,

			MeshCacheCount = _meshCache.Count,
			MaterialCacheCount = _materialCache.Count,
			TextureCacheCount = _textureCache.Count,

			InstanceBufferCapacity = _instanceBufferCapacity,
			ShadowInstanceBufferCapacity = _shadowInstanceBufferCapacity,

			OcclusionCullingUsed = frame.UseOcclusionCulling,
			ShadowsUsed = frame.ShadowsEnabled
		};
#endif

		LogDrawCalls(frame);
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
			cameraTransform.Quaternion * new DVector3(0.0, 0.0, 1.0);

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
			return EmptyFrameContext();
		}

		FrustumPlane[] frustumPlanes =
			CreateFrustumPlanes(viewProjection);

		ResetBatchCaches();

#if VEONEX_RENDER_DIAGNOSTICS
		long stageStart = Stopwatch.GetTimestamp();
#endif
		CollectVisibleInstances(
			scene,
			cameraX,
			cameraY,
			cameraZ,
			cameraForward,
			frustumPlanes);
#if VEONEX_RENDER_DIAGNOSTICS
		double sceneCollectionMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

		stageStart = Stopwatch.GetTimestamp();
#endif
		SortTransparentBatches();
#if VEONEX_RENDER_DIAGNOSTICS
		double transparentSortMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
#endif
		int totalInstanceCount =
			CountVisibleInstances();

#if VEONEX_RENDER_DIAGNOSTICS
		stageStart = Stopwatch.GetTimestamp();
#endif
		int opaqueInstanceCount =
			PackInstanceData(totalInstanceCount);
#if VEONEX_RENDER_DIAGNOSTICS
		double instancePackingMs =
			Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
#endif

		bool useOcclusionCulling =
			_occlusionCullingSupported &&
			opaqueInstanceCount >= 64;

		return new FrameContext
		{
			ViewProjection = viewProjection,
			OcclusionViewProjection = occlusionViewProjection,
			InverseViewProjection = inverseViewProjection,
			FrustumPlanes = frustumPlanes,

			TotalInstanceCount = totalInstanceCount,
			OpaqueInstanceCount = opaqueInstanceCount,

			UseOcclusionCulling = useOcclusionCulling,
#if VEONEX_RENDER_DIAGNOSTICS
			SceneCollectionMs = sceneCollectionMs,
			TransparentSortMs = transparentSortMs,
			InstancePackingMs = instancePackingMs
#endif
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

	private DirectionalLightData FindDirectionalLight(Scene scene)
	{
		foreach (Entity entity in scene.Entities)
		{
			if (!entity.Has<Light>() ||
				!entity.Has<Transform>())
			{
				continue;
			}

			Light light = entity.Get<Light>();

			if (!light.Enabled ||
				light.Type != LightType.Directional)
			{
				continue;
			}

			DVector3 directionD = light.Direction;

			Vector3 direction = new(
				(float)directionD.X,
				(float)directionD.Y,
				(float)directionD.Z);

			if (direction.LengthSquared() <= 0.000001f)
			{
				direction = Vector3.UnitZ;
			}
			else
			{
				direction = Vector3.Normalize(direction);
			}

			Vector3 color = new(
				(float)light.Color.X,
				(float)light.Color.Y,
				(float)light.Color.Z);

			return new DirectionalLightData(
				true,
				direction,
				color,
				(float)light.Intensity);
		}

		return new DirectionalLightData(
			false,
			Vector3.UnitZ,
			Vector3.One,
			0f);
	}

	private void UpdateLighting(
		DirectionalLightData light,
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

	private void CollectVisibleInstances(
		Scene scene,
		double cameraX,
		double cameraY,
		double cameraZ,
		Vector3 cameraForward,
		FrustumPlane[] frustumPlanes)
	{
		foreach (Entity entity in scene.Entities)
		{
			if (!TryGetRenderable(
				entity,
				out Mesh mesh,
				out Material material,
				out Transform transform))
			{
				continue;
			}

			BatchKey key = new(
				mesh.Id,
				material.Id);

			InstanceData instance = CreateInstanceData(
				transform,
				cameraX,
				cameraY,
				cameraZ);

			MeshBounds bounds =
				GetOrCreateMeshBounds(mesh);

			Vector3 relativeCenter =
				Vector3.Transform(
					bounds.Center,
					instance.Model);

			float worldRadius =
				ComputeWorldRadius(
					bounds,
					transform);

			if (!IsSphereVisible(
				relativeCenter,
				worldRadius,
				frustumPlanes))
			{
				continue;
			}

			AddInstanceToBatch(
				key,
				mesh,
				material,
				instance,
				relativeCenter,
				worldRadius,
				Vector3.Dot(relativeCenter, cameraForward));
		}
	}

	private int CollectShadowCasters(
		Scene scene,
		double cameraX,
		double cameraY,
		double cameraZ,
		Matrix4x4 shadowViewProjection)
	{
		ResetShadowBatches();

		FrustumPlane[] shadowPlanes =
			CreateFrustumPlanes(shadowViewProjection);

		foreach (Entity entity in scene.Entities)
		{
			if (!TryGetRenderable(
				entity,
				out Mesh mesh,
				out Material material,
				out Transform transform))
			{
				continue;
			}

			if (IsTransparent(material))
				continue;

			InstanceData instance = CreateInstanceData(
				transform,
				cameraX,
				cameraY,
				cameraZ);

			MeshBounds bounds =
				GetOrCreateMeshBounds(mesh);

			Vector3 relativeCenter =
				Vector3.Transform(
					bounds.Center,
					instance.Model);

			float worldRadius =
				ComputeWorldRadius(
					bounds,
					transform);

			if (!IsSphereVisible(
				relativeCenter,
				worldRadius,
				shadowPlanes))
			{
				continue;
			}

			if (!_shadowBatches.TryGetValue(
				mesh.Id,
				out ShadowDrawBatch? batch))
			{
				batch = new ShadowDrawBatch(mesh);
				_shadowBatches.Add(mesh.Id, batch);
			}

			batch.AddInstance(instance);
		}

		int total = 0;

		foreach (ShadowDrawBatch batch in _shadowBatches.Values)
			total = checked(total + batch.InstanceCount);

		if (total == 0)
			return 0;

		EnsureShadowUploadCapacity(total);

		int offset = 0;

		foreach (ShadowDrawBatch batch in _shadowBatches.Values)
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

	private void ResetShadowBatches()
	{
		foreach (ShadowDrawBatch batch in _shadowBatches.Values)
			batch.Reset();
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

	private static bool TryGetRenderable(
		Entity entity,
		out Mesh mesh,
		out Material material,
		out Transform transform)
	{
		mesh = null!;
		material = null!;
		transform = default!;

		if (!entity.Has<MeshRenderer>())
			return false;

		MeshRenderer renderer =
			entity.Get<MeshRenderer>();

		if (!renderer.Visible ||
			renderer.Mesh == null ||
			renderer.Material == null ||
			!entity.Has<Transform>())
		{
			return false;
		}

		MeshData data = renderer.Mesh.Data;

		if (data.VertexCount <= 0 ||
			data.IndexCount <= 0 ||
			!data.HasNormals)
		{
			return false;
		}

		if (renderer.Material.Opacity <= 0.0 ||
			renderer.Material.AlbedoColor.W <= 0.0)
		{
			return false;
		}

		mesh = renderer.Mesh;
		material = renderer.Material;
		transform = entity.Get<Transform>();

		return true;
	}

	private void ResetBatchCaches()
	{
		foreach (DrawBatch batch in _drawBatches.Values)
			batch.Reset();

		foreach (TransparentBatch batch in _transparentBatches.Values)
			batch.Reset();

		_sortedTransparentBatches.Clear();
	}

	private void SortTransparentBatches()
	{
		_sortedTransparentBatches.Clear();

		foreach (TransparentBatch batch in _transparentBatches.Values)
		{
			if (batch.InstanceCount == 0)
				continue;

			batch.SortInstances();
			_sortedTransparentBatches.Add(batch);
		}

		_sortedTransparentBatches.Sort(
			TransparentBatchComparer.Instance);
	}

	private int CountVisibleInstances()
	{
		int total = 0;

		foreach (DrawBatch batch in _drawBatches.Values)
		{
			total = checked(
				total + batch.InstanceCount);
		}

		foreach (TransparentBatch batch in _sortedTransparentBatches)
		{
			total = checked(
				total + batch.InstanceCount);
		}

		return total;
	}

	private int PackInstanceData(int totalInstanceCount)
	{
		if (totalInstanceCount == 0)
			return 0;

		EnsureInstanceUploadCapacity(
			totalInstanceCount);

		int instanceOffset = 0;
		int batchIndex = 0;

		foreach (DrawBatch batch in _drawBatches.Values)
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

		int opaqueInstanceCount =
			instanceOffset;

		foreach (TransparentBatch batch in _sortedTransparentBatches)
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
				CountOpaqueBatches();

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

	private int CountOpaqueBatches()
	{
		int count = 0;

		foreach (DrawBatch batch in _drawBatches.Values)
		{
			if (batch.InstanceCount > 0)
				count++;
		}

		return count;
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

		foreach (DrawBatch batch in _drawBatches.Values)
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

		foreach (ShadowDrawBatch batch in _shadowBatches.Values)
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

		foreach (DrawBatch batch in _drawBatches.Values)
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
		if (_sortedTransparentBatches.Count == 0)
			return;

		Pipeline? boundPipeline = null;
		Guid boundMaterialId = Guid.Empty;
		bool hasBoundMaterial = false;

		foreach (TransparentBatch batch in _sortedTransparentBatches)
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

	private static float ComputeWorldRadius(
		MeshBounds bounds,
		Transform transform)
	{
		Vector3 scale = new(
			(float)transform.Scale.X,
			(float)transform.Scale.Y,
			(float)transform.Scale.Z);

		float maxScale = MathF.Max(
			MathF.Abs(scale.X),
			MathF.Max(
				MathF.Abs(scale.Y),
				MathF.Abs(scale.Z)));

		return bounds.Radius * maxScale;
	}

	private void AddInstanceToBatch(
		BatchKey key,
		Mesh mesh,
		Material material,
		InstanceData instance,
		Vector3 relativeCenter,
		float worldRadius,
		float viewDepth)
	{
		if (IsTransparent(material))
		{
			if (!_transparentBatches.TryGetValue(
				key,
				out TransparentBatch? batch))
			{
				batch = new TransparentBatch(mesh, material);
				_transparentBatches.Add(key, batch);
			}

			batch.AddInstance(instance, viewDepth);
		}
		else
		{
			if (!_drawBatches.TryGetValue(
				key,
				out DrawBatch? batch))
			{
				batch = new DrawBatch(
					mesh,
					material);

				_drawBatches.Add(
					key,
					batch);
			}

			batch.AddInstance(
				instance,
				relativeCenter,
				worldRadius);
		}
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

		FrustumPlanes = [],

		TotalInstanceCount = 0,
		OpaqueInstanceCount = 0,

		UseOcclusionCulling = false,

		ShadowsEnabled = false,
		ShadowViewProjection = Matrix4x4.Identity,
		ShadowInstanceCount = 0
	};

	private bool IsTransparent(Material material) =>
		material.Opacity < 1.0 ||
		material.AlbedoColor.W < 1.0 ||
		material.UseAlphaBlending ||
		TextureHasAlpha(material.Albedo);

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
		catch
		{
			resourceSet?.Dispose();
			buffer?.Dispose();

			throw;
		}
	}

	private MeshBuffer GetOrCreateMeshBuffer(Mesh mesh)
	{
		if (_meshCache.TryGetValue(
			mesh.Id,
			out MeshBuffer? existing))
		{
			return existing;
		}

		MeshBuffer created =
			CreateMeshBuffer(mesh);

		_meshCache.Add(
			mesh.Id,
			created);

		return created;
	}

	private MeshBounds GetOrCreateMeshBounds(Mesh mesh)
	{
		if (_meshBoundsCache.TryGetValue(
			mesh.Id,
			out MeshBounds existing))
		{
			return existing;
		}

		MeshData data = mesh.Data;

		if (data.VertexCount == 0)
		{
			MeshBounds emptyBounds = new(
				Vector3.Zero,
				0f);

			_meshBoundsCache.Add(
				mesh.Id,
				emptyBounds);

			return emptyBounds;
		}

		Vector3 firstPosition = new(
			(float)data.Positions[0].X,
			(float)data.Positions[0].Y,
			(float)data.Positions[0].Z);

		Vector3 min = firstPosition;
		Vector3 max = firstPosition;

		for (int i = 1; i < data.VertexCount; i++)
		{
			Vector3 position = new(
				(float)data.Positions[i].X,
				(float)data.Positions[i].Y,
				(float)data.Positions[i].Z);

			min = Vector3.Min(min, position);
			max = Vector3.Max(max, position);
		}

		Vector3 center =
			(min + max) * 0.5f;

		float radiusSquared = 0f;

		for (int i = 0; i < data.VertexCount; i++)
		{
			Vector3 position = new(
				(float)data.Positions[i].X,
				(float)data.Positions[i].Y,
				(float)data.Positions[i].Z);

			radiusSquared = MathF.Max(
				radiusSquared,
				Vector3.DistanceSquared(
					center,
					position));
		}

		MeshBounds bounds = new(
			center,
			MathF.Sqrt(radiusSquared));

		_meshBoundsCache.Add(
			mesh.Id,
			bounds);

		return bounds;
	}

	private static FrustumPlane[] CreateFrustumPlanes(
		Matrix4x4 matrix)
	{
		return
		[
			new FrustumPlane(
				new Vector3(
					matrix.M11 + matrix.M14,
					matrix.M21 + matrix.M24,
					matrix.M31 + matrix.M34),
				matrix.M41 + matrix.M44),

			new FrustumPlane(
				new Vector3(
					matrix.M14 - matrix.M11,
					matrix.M24 - matrix.M21,
					matrix.M34 - matrix.M31),
				matrix.M44 - matrix.M41),

			new FrustumPlane(
				new Vector3(
					matrix.M12 + matrix.M14,
					matrix.M22 + matrix.M24,
					matrix.M32 + matrix.M34),
				matrix.M42 + matrix.M44),

			new FrustumPlane(
				new Vector3(
					matrix.M14 - matrix.M12,
					matrix.M24 - matrix.M22,
					matrix.M34 - matrix.M32),
				matrix.M44 - matrix.M42),

			new FrustumPlane(
				new Vector3(
					matrix.M13,
					matrix.M23,
					matrix.M33),
				matrix.M43),

			new FrustumPlane(
				new Vector3(
					matrix.M14 - matrix.M13,
					matrix.M24 - matrix.M23,
					matrix.M34 - matrix.M33),
				matrix.M44 - matrix.M43)
		];
	}

	private static bool IsSphereVisible(
		Vector3 center,
		float radius,
		FrustumPlane[] planes)
	{
		foreach (FrustumPlane plane in planes)
		{
			float distance =
				Vector3.Dot(
					plane.Normal,
					center) +
				plane.Distance;

			if (distance < -radius)
				return false;
		}

		return true;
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

			MeshBuffer result = new(
				positionBuffer,
				indexBuffer,
				(uint)data.IndexCount,
				normalBuffer,
				uvBuffer);

			positionBuffer = null;
			normalBuffer = null;
			uvBuffer = null;
			indexBuffer = null;

			return result;
		}
		catch
		{
			positionBuffer?.Dispose();
			normalBuffer?.Dispose();
			uvBuffer?.Dispose();
			indexBuffer?.Dispose();

			throw;
		}
	}

	private static InstanceData CreateInstanceData(
		Transform transform,
		double cameraX,
		double cameraY,
		double cameraZ)
	{
		// Subtract absolute positions in double precision before converting to float.
		Vector3 position = new(
			(float)(transform.Position.X - cameraX),
			(float)(transform.Position.Y - cameraY),
			(float)(transform.Position.Z - cameraZ));

		Vector3 scale = new(
			(float)transform.Scale.X,
			(float)transform.Scale.Y,
			(float)transform.Scale.Z);

		Vector3 rotation = new(
			(float)transform.Rotation.X,
			(float)transform.Rotation.Y,
			(float)transform.Rotation.Z);

		float radiansX =
			rotation.X * (MathF.PI / 180.0f);

		float radiansY =
			rotation.Y * (MathF.PI / 180.0f);

		float radiansZ =
			rotation.Z * (MathF.PI / 180.0f);

		Quaternion quaternion =
			Quaternion.CreateFromYawPitchRoll(
				radiansY,
				radiansX,
				radiansZ);

		Matrix4x4 rotationMatrix =
			Matrix4x4.CreateFromQuaternion(quaternion);

		Matrix4x4 model =
			Matrix4x4.CreateScale(scale) *
			rotationMatrix *
			Matrix4x4.CreateTranslation(position);

		Matrix4x4 normalMatrix =
			Matrix4x4.Identity;

		if (MathF.Abs(scale.X) > 0.00000001f &&
			MathF.Abs(scale.Y) > 0.00000001f &&
			MathF.Abs(scale.Z) > 0.00000001f)
		{
			// For a pure TRS transform, inverse-transpose(M) is S^-1 * R.
			// This avoids a general 4x4 matrix inversion per instance.
			normalMatrix =
				Matrix4x4.CreateScale(
					1f / scale.X,
					1f / scale.Y,
					1f / scale.Z) *
				rotationMatrix;
		}

		return new InstanceData
		{
			Model = model,

			NormalRow0 = new Vector4(
				normalMatrix.M11,
				normalMatrix.M12,
				normalMatrix.M13,
				normalMatrix.M14),

			NormalRow1 = new Vector4(
				normalMatrix.M21,
				normalMatrix.M22,
				normalMatrix.M23,
				normalMatrix.M24),

			NormalRow2 = new Vector4(
				normalMatrix.M31,
				normalMatrix.M32,
				normalMatrix.M33,
				normalMatrix.M34)
		};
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

		try
		{
			_graphicsDevice.WaitForIdle();
		}
		catch (Exception ex)
		{
			Logger.Warning(
				"Renderer",
				$"Waiting for GPU idle during disposal failed: {ex.Message}",
				ex);
		}

		_commandList.Dispose();
		_textureUploadCommandList.Dispose();

		_lightingResourceSet.Dispose();

		foreach (ShaderProgramResources program in _shaderCache.Values)
			program.Dispose();

		_shaderCache.Clear();
		_resolvedShaderPaths.Clear();

		_skyPipeline.Dispose();

		_shadowPipeline?.Dispose();

		if (_shadowShaders != null)
		{
			foreach (Shader shader in _shadowShaders)
				shader.Dispose();
		}

		_shadowFramebuffer?.Dispose();

		_shadowTextureView.Dispose();
		_shadowTexture?.Dispose();

		_shadowInstanceBuffer?.Dispose();
		_shadowInstanceBuffer = null;

		_shadowInstanceUploadData =
			Array.Empty<InstanceData>();

		_shadowBatches.Clear();

		DisposeOcclusionResources();

		foreach (Shader shader in _skyShaders)
			shader.Dispose();

		foreach (MaterialResources resources in _materialCache.Values)
			resources.Dispose();

		_materialCache.Clear();

		foreach (Texture texture in _textureCache.Values)
			texture.Dispose();

		_textureCache.Clear();
		_textureAlphaCache.Clear();

		foreach (MeshBuffer meshBuffer in _meshCache.Values)
			meshBuffer.Dispose();

		_meshCache.Clear();
		_meshBoundsCache.Clear();

		_drawBatches.Clear();

		_transparentBatches.Clear();
		_sortedTransparentBatches.Clear();

		_instanceBuffer?.Dispose();
		_instanceBuffer = null;

		_instanceBufferCapacity = 0;

		_instanceUploadData =
			Array.Empty<InstanceData>();

		_occlusionUploadData =
			Array.Empty<OcclusionInstanceData>();

		_occlusionIndirectUploadData =
			Array.Empty<IndirectDrawIndexedArguments>();

		_cameraResourceSet.Dispose();
		_cameraBuffer.Dispose();

		_occlusionCameraResourceSet.Dispose();
		_occlusionCameraBuffer.Dispose();

		_shadowCameraResourceSet.Dispose();
		_shadowCameraBuffer.Dispose();

		_shadowMatrixBuffer.Dispose();

		_cameraLayout.Dispose();
		_materialLayout.Dispose();

		_lightingBuffer.Dispose();
		_lightingLayout.Dispose();

		_whiteTexture.Dispose();

		_textureSampler.Dispose();
		_linearSampler.Dispose();
		_shadowSampler.Dispose();

		_skyResourceSet.Dispose();
		_skyBuffer.Dispose();
		_skyLayout.Dispose();

		_uiRenderer.Dispose();

		_gpuTextureCompressor?.Dispose();

		_graphicsDevice.Dispose();

		if (_window != null)
			SDL3.SDL_DestroyWindow(_window);
	}
}