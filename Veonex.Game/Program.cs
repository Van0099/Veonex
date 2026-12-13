using SDL;
using Veonex.Assets;
using Veonex.Core;
using Veonex.Core.Logging;
using Veonex.Game;
using Veonex.Input;
using Veonex.Mathematics;
using Veonex.Physics;
using Veonex.Render;
using Veonex.UI;
#if VEONEX_RENDER_DIAGNOSTICS
using System.Text.Json;
using Veonex.Render.Diagnostics;
#endif

/// <summary>
/// test sandbox project
/// </summary>
WindowParameters parameters = new()
{
	Width = 1920,
	Height = 1080,
	Title = "Veonex Game",
	VSync = false,
	Resizable = true,
	Fullscreen = true
};

#if VEONEX_RENDER_DIAGNOSTICS
PerformanceSession? performanceSession = null;
#endif

if (!SDL3.SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO))
{
	throw new InvalidOperationException(
		$"Failed to initialize SDL3: {SDL3.SDL_GetError()}");
}

try
{
	using RenderBackend renderer = new(parameters);
	using var physics = new Physics();

	InputManager input = new();

	const string fontPath = "assets/fonts/Roboto-Regular.ttf";

	UIDocument uiDocument = new()
	{
		Name = "HUD"
	};

	Element counter = TextPrefab.Create(
		name: "Counter",
		content: "60 FPS",
		fontPath: fontPath,
		fontSize: 12.0,
		position: new DVector2(6.0, 6.0),
		size: new DVector2(296.0, 24.0));

	Element renderStatsLabel = TextPrefab.Create(
		name: "RenderStats",
		content: string.Empty,
		fontPath: fontPath,
		fontSize: 12.0,
		position: new DVector2(6.0, 36.0),
		size: new DVector2(900.0, 48.0));

	Element positionLabel = TextPrefab.Create(
		name: "PositionStats",
		content: string.Empty,
		fontPath: fontPath,
		fontSize: 12.0,
		position: new DVector2(6.0, 72.0),
		size: new DVector2(196.0, 48.0));

	Element consoleLabel = TextPrefab.Create(
		name: "Console",
		content: "Veonex Console",
		fontPath: fontPath,
		fontSize: 12.0,
		position: DVector2.Zero,
		size: new DVector2(600.0, 300.0),
		layout: new Layout
		{
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(6.0)
		});

	uiDocument.Root.AddChild(counter);
	uiDocument.Root.AddChild(renderStatsLabel);
	uiDocument.Root.AddChild(positionLabel);
	uiDocument.Root.AddChild(consoleLabel);

	Scene scene = new();

	Entity lightEntity = scene.Add("DirectionalLight");

	Transform lightTransform = lightEntity.Add<Transform>();
	lightTransform.Rotation = new DVector3(45.0, 30.0, 0.0);

	Light light = lightEntity.Add<Light>();
	light.Type = LightType.Directional;
	light.Color = new DVector3(1.0, 1.0, 1.0);
	light.Intensity = 1.0;

	physics.Gravity = new DVector3(0.0, -9.81, 0.0);

	Mesh cubeMesh = CubeMeshTemplate.Create();
	var loadedMeshes = ModelLoader.Load("assets/models/object.glb")
		.Concat(ModelLoader.Load("assets/models/suzanne.glb"))
		.ToList();
	Mesh modelMesh = loadedMeshes[0];

	const string texBasic = "assets/textures/ground.png";

	Material basicMat = new("Basic", "Basic",
		new DVector4(1, 1, 1, 1),
		texBasic,
		textureTiling: true,
		tiling: new DVector2(10.0, 10.0));

	using Terrain terrain = new(
		scene,
		basicMat,
		chunkSize: 64.0,
		resolution: 32,
		renderDistance: 6,
		textureRepeat: 12.0);

	const string wheatHighModelPath =
	"assets/models/wheat_a.glb";

	const string wheatMediumModelPath =
		"assets/models/lods/wheat_lod1.glb";

	const string wheatLowModelPath =
		"assets/models/lods/wheat_lod2.glb";

	IReadOnlyList<Mesh> wheatHighMeshes =
		ModelLoader.Load(wheatHighModelPath);

	IReadOnlyList<Mesh> wheatMediumMeshes =
		ModelLoader.Load(wheatMediumModelPath);

	IReadOnlyList<Mesh> wheatLowMeshes =
		ModelLoader.Load(wheatLowModelPath);

	Material wheatMaterial = new(
		"WheatMaterial",
		"Wheat",
		new DVector4(0.96, 0.87, 0.70, 1.0));

	using WheatField wheatField = new(
		scene,
		terrain,
		wheatHighMeshes,
		wheatMaterial,
		new WheatFieldSettings
		{
			CenterX = 0.0,
			CenterZ = 0.0,

			ChunkSize = 32.0,

			Spacing = 0.55,
			Jitter = 0.35,
			EmptyCellProbability = 0.04,

			MinimumScale = 0.9,
			MaximumScale = 1.1,

			MinimumYaw = 0.0,
			MaximumYaw = 360.0,

			LoadDistance = 192.0,
			UnloadDistance = 224.0,

			MaximumChunkBuildsPerFrame = 1,
			MaximumLoadedChunkCount = 160,
			MaximumPlantsPerChunk = 4_096,

			MaximumVerticesPerChunk = 3_000_000,
			MaximumTotalVertexCount = 8_000_000,
			MaximumTotalTriangleCount = 40_000_000,

			TransitionHysteresis = 3.0,

			EnableFarCover = true,
			FarCoverResolution = 16,
			FarCoverStartDistance = 128.0,
			FarPlaneYOffset = 0.06,

			FarColor = new DVector4(
				0.68,
				0.55,
				0.23,
				1.0),

			Lods =
			[
				new WheatFieldLodSettings
			{
				Name = "LOD1",
				StartDistance = 25.0,
				Density = 0.55,
				Meshes = wheatMediumMeshes,
				MaximumVerticesPerChunk = 250_000
			},

			new WheatFieldLodSettings
			{
				Name = "LOD2",
				StartDistance = 96.0,
				Density = 0.20,
				Meshes = wheatLowMeshes,
				MaximumVerticesPerChunk = 150_000
			}
			],

			Seed = 0xD1B54A32D192ED03UL
		});

	Console.WriteLine(
		$"Wheat field generated: {wheatField.PlantCount} plants, " +
		$"{wheatField.RenderObjectCount} render objects.");

	Material[] texturedMats = [basicMat];

	Material[] brickMaterials =
	[
		new("BrickRed",    "Basic", new DVector4(1.0, 0.2, 0.2, 1.0), "assets/textures/brick.png"),
		new("BrickGreen",  "Basic", new DVector4(0.2, 1.0, 0.2, 1.0), "assets/textures/brick.png"),
		new("BrickBlue",   "Basic", new DVector4(0.2, 0.2, 1.0, 1.0), "assets/textures/brick.png"),
		new("BrickYellow", "Basic", new DVector4(1.0, 1.0, 0.2, 1.0), "assets/textures/brick.png")
	];

	const int boxesPerCorner = 0;
	const int randomBoxCount = 0;
	const double cornerDistance = 30.0;
	const double cornerHeight = 10.0;
	const double spawnRadius = 20.0;
	const double boxSize = 1.0;
	const double stackGap = 0.02;

	var rng = new Random();

	Material PickMaterial() => brickMaterials[rng.Next(brickMaterials.Length)];

	double diag = cornerDistance / Math.Sqrt(2.0);

	DVector3[] corners =
	[
		new( diag, 0,  diag),
		new(-diag, 0,  diag),
		new( diag, 0, -diag),
		new(-diag, 0, -diag),
	];

	for (int ci = 0; ci < corners.Length; ci++)
	{
		DVector3 basePos = corners[ci];

		for (int i = 0; i < boxesPerCorner; i++)
		{
			double y = cornerHeight + boxSize / 2.0 + i * (boxSize + stackGap);
			SpawnBox($"CornerBox_{ci}_{i}", new DVector3(basePos.X, y, basePos.Z), PickMaterial());
		}
	}

	for (int i = 0; i < randomBoxCount; i++)
	{
		double angle = rng.NextDouble() * Math.PI * 2.0;
		double r = spawnRadius * Math.Sqrt(rng.NextDouble());

		double x = Math.Cos(angle) * r;
		double z = Math.Sin(angle) * r;
		double y = 0.5 + boxSize / 2.0;

		SpawnBox($"RandomBox_{i}", new DVector3(x, y, z), PickMaterial());
	}

	// Player
	Entity playerEntity = scene.Add("Player");

	Transform playerTransform = playerEntity.Add<Transform>();
	playerTransform.Position = new DVector3(
		0.0,
		terrain.GetHeight(0.0, 0.0) + 2.0,
		0.0);
	playerTransform.Scale = new DVector3(0.7, 0.9, 0.7);

	Mesh capsuleMesh = CapsuleMeshTemplate.Create(
		radius: 0.5,
		height: 2.0,
		segments: 24,
		ringsPerHemisphere: 8,
		cylinderSegments: 1);

	Material playerMaterial = new(
		"WhiteMat",
		"Basic",
		new DVector4(1, 1, 1, 1));

	MeshRenderer playerRenderer = playerEntity.Add<MeshRenderer>();
	playerRenderer.Mesh = capsuleMesh;
	playerRenderer.Material = playerMaterial;
	playerRenderer.Visible = true;

	Collider playerCollider = playerEntity.Add<Collider>();
	playerCollider.SimpleGeometry = true;

	PhysicsBody playerBody = playerEntity.Add<PhysicsBody>();
	playerBody.Mass = 75.0;
	playerBody.Drag = 0.05;
	playerBody.AngularDrag = 5.0;
	playerBody.UseGravity = true;
	playerBody.FreezeRotation = true;

	// Camera
	Entity cameraEntity = scene.Add("Camera");
	cameraEntity.Add<Transform>();

	Camera camera = cameraEntity.Add<Camera>();
	camera.AspectRatio = (double)parameters.Width / parameters.Height;

	terrain.Update(playerTransform.Position);

	physics.Update(scene, 0.0);

	wheatField.UpdateStreaming(playerTransform.Position);

	PhysicsPlayerController playerController = new(
		playerEntity,
		camera,
		input,
		renderer,
		physics,
		lookTarget: new DVector3(0.0, 2.0, -100.0),
		moveSpeed: 6.0,
		jumpSpeed: 7.0,
		mouseSensitivity: 0.15,
		eyeHeight: 0.62);

	System.Diagnostics.Stopwatch stopwatch =
		System.Diagnostics.Stopwatch.StartNew();

#if VEONEX_RENDER_DIAGNOSTICS
	performanceSession = new PerformanceSession(
		parameters,
		wheatField);
#endif

	double previousTime = stopwatch.Elapsed.TotalSeconds;

	const double maxDeltaTime = 0.05;

	double fpsTimer = 0.0;
	int fpsFrames = 0;

	List<string> consoleLines = [];
	const int MaxConsoleLines = 32;

	void SpawnBox(string name, DVector3 position, Material material)
	{
		Entity box = scene.Add(name);

		Transform t = box.Add<Transform>();
		t.Position = position;
		t.Scale = new DVector3(boxSize, boxSize, boxSize);

		MeshRenderer r = box.Add<MeshRenderer>();
		r.Mesh = loadedMeshes[1];
		r.Material = material;
		r.Visible = true;

		Collider c = box.Add<Collider>();
		c.SimpleGeometry = false;

		PhysicsBody body = box.Add<PhysicsBody>();
		body.Mass = 10.0;
		body.Drag = 0.05;
		body.AngularDrag = 8.0;
		body.UseGravity = true;
		body.FreezeRotation = false;
	}

	while (!input.QuitRequested)
	{
		double currentTime = stopwatch.Elapsed.TotalSeconds;
		double realDeltaTime = currentTime - previousTime;
		previousTime = currentTime;

		double deltaTime = Math.Min(realDeltaTime, maxDeltaTime);

		fpsTimer += realDeltaTime;
		fpsFrames++;

		if (fpsTimer >= 1.0)
		{
			int currentFps = (int)Math.Round(fpsFrames / fpsTimer);

			counter.Get<Text>().Content = $"{currentFps} FPS";

#if VEONEX_RENDER_DIAGNOSTICS
			renderStatsLabel.Get<Text>().Content =
				performanceSession!.FormatOverlay(renderer.LastFrameStatistics);
#endif

			fpsTimer = 0.0;
			fpsFrames = 0;
		}

		foreach (LogEntry entry in Logger.DrainPending())
		{
			if (entry.Category == "RenderStats")
			{
#if !VEONEX_RENDER_DIAGNOSTICS
				renderStatsLabel.Get<Text>().Content = entry.Message;
#endif
				continue;
			}

			string line =
				$"[{entry.Timestamp:HH:mm:ss}] " +
				$"[{entry.Level}] " +
				$"[{entry.Category}] " +
				entry.Message;

			if (entry.Exception is not null)
				line += $"\n{entry.Exception}";

			consoleLines.Add(line);

			if (consoleLines.Count > MaxConsoleLines)
				consoleLines.RemoveAt(0);
		}

		positionLabel.Get<Text>().Content = playerTransform.Position.ToString();

		consoleLabel.Get<Text>().Content = consoleLines.Count == 0
			? "Veonex Console"
			: string.Join("\n", consoleLines);

		input.Update();

		if (input.QuitRequested)
			break;

		uiDocument.Update(deltaTime);

		playerController.UpdateInput(deltaTime);

		if (input.WindowSizeChanged)
		{
			renderer.ResizeRenderTarget(
				input.WindowWidth,
				input.WindowHeight);

			if (input.WindowHeight > 0)
			{
				camera.AspectRatio =
					(double)input.WindowWidth / input.WindowHeight;
			}
		}

		if (input.IsKeyPressed(SDL_Scancode.SDL_SCANCODE_F11))
			renderer.ToggleFullscreen();

		scene.Update(deltaTime);

		physics.Update(scene, deltaTime);

		terrain.Update(playerTransform.Position);

		wheatField.UpdateStreaming(playerTransform.Position);

		playerController.UpdateCamera();

		renderer.RenderFrame(
			scene,
			camera,
			currentTime,
			uiDocument);

#if VEONEX_RENDER_DIAGNOSTICS
		performanceSession!.Record(renderer.LastFrameStatistics);
#endif
	}

	stopwatch.Stop();
}
finally
{
#if VEONEX_RENDER_DIAGNOSTICS
	try
	{
		performanceSession?.Save();
	}
	catch (Exception ex)
	{
		Console.Error.WriteLine(
			$"Failed to save the performance session: {ex}");
	}
#endif

	SDL3.SDL_Quit();
}

#if VEONEX_RENDER_DIAGNOSTICS
internal sealed class PerformanceSession
{
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase
	};

	private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
	private readonly System.Diagnostics.Stopwatch _stopwatch =
		System.Diagnostics.Stopwatch.StartNew();

	private readonly int _requestedWidth;
	private readonly int _requestedHeight;
	private readonly bool _vSync;
	private readonly bool _fullscreen;
	private readonly WheatField _wheatField;

	private int _wheatPlantCount;
	private int _wheatRenderObjectCount;
	private int _wheatLoadedChunkCount;

	private int[] _wheatLodPlantCounts = [];

	private long _wheatTriangles;
	private long _wheatGpuBytes;

	private bool _wheatHasFarCover;

	private long _frameCount;

	private double _renderFrameCpuTimeSumMs;
	private double _renderFrameCpuTimeMinMs = double.PositiveInfinity;
	private double _renderFrameCpuTimeMaxMs;

	private double _framePreparationSumMs;
	private double _sceneCollectionSumMs;
	private double _transparentSortSumMs;
	private double _instancePackingSumMs;
	private double _uiPreparationSumMs;
	private double _shaderPreparationSumMs;
	private double _directionalLightSearchSumMs;
	private double _shadowPreparationSumMs;
	private double _bufferUploadSumMs;
	private double _commandRecordingSumMs;
	private double _submitCommandsSumMs;
	private double _swapBuffersSumMs;

	private long _visibleInstanceSum;
	private long _opaqueInstanceSum;
	private long _transparentInstanceSum;
	private long _shadowInstanceSum;

	private long _drawCallSum;
	private long _shadowDrawCallSum;
	private long _opaqueDrawCallSum;
	private long _transparentDrawCallSum;

	private long _opaqueBatchSum;
	private long _transparentBatchSum;

	private int _maximumVisibleInstanceCount;
	private int _maximumDrawCallCount;
	private int _maximumMeshCacheCount;
	private int _maximumMaterialCacheCount;
	private int _maximumTextureCacheCount;

	private RenderStatistics _lastFrame;
	private bool _hasFrame;
	private bool _saved;

	public PerformanceSession(
		WindowParameters parameters,
		WheatField wheatField)
	{
		_requestedWidth = parameters.Width;
		_requestedHeight = parameters.Height;
		_vSync = parameters.VSync;
		_fullscreen = parameters.Fullscreen;
		_wheatField = wheatField;
	}

	public void Record(RenderStatistics statistics)
	{
		_wheatPlantCount = _wheatField.PlantCount;
		_wheatRenderObjectCount = _wheatField.RenderObjectCount;
		_wheatLoadedChunkCount = _wheatField.LoadedChunkCount;

		_wheatLodPlantCounts =
			_wheatField.LodPlantCounts.ToArray();

		_wheatTriangles =
			_wheatField.EstimatedTotalTriangles;

		_wheatGpuBytes =
			_wheatField.EstimatedGpuGeometryBytes;

		_wheatHasFarCover =
			_wheatField.HasFarCover;

		_frameCount++;
		_lastFrame = statistics;
		_hasFrame = true;

		_renderFrameCpuTimeSumMs += statistics.RenderFrameCpuTimeMs;
		_renderFrameCpuTimeMinMs = Math.Min(
			_renderFrameCpuTimeMinMs,
			statistics.RenderFrameCpuTimeMs);
		_renderFrameCpuTimeMaxMs = Math.Max(
			_renderFrameCpuTimeMaxMs,
			statistics.RenderFrameCpuTimeMs);

		_framePreparationSumMs += statistics.FramePreparationMs;
		_sceneCollectionSumMs += statistics.SceneCollectionMs;
		_transparentSortSumMs += statistics.TransparentSortMs;
		_instancePackingSumMs += statistics.InstancePackingMs;
		_uiPreparationSumMs += statistics.UiPreparationMs;
		_shaderPreparationSumMs += statistics.ShaderPreparationMs;
		_directionalLightSearchSumMs += statistics.DirectionalLightSearchMs;
		_shadowPreparationSumMs += statistics.ShadowPreparationMs;
		_bufferUploadSumMs += statistics.BufferUploadMs;
		_commandRecordingSumMs += statistics.CommandRecordingMs;
		_submitCommandsSumMs += statistics.SubmitCommandsMs;
		_swapBuffersSumMs += statistics.SwapBuffersMs;

		_visibleInstanceSum += statistics.VisibleInstanceCount;
		_opaqueInstanceSum += statistics.OpaqueInstanceCount;
		_transparentInstanceSum += statistics.TransparentInstanceCount;
		_shadowInstanceSum += statistics.ShadowInstanceCount;

		int drawCallCount =
			statistics.SkyDrawCalls +
			statistics.ShadowDrawCalls +
			statistics.OpaqueDrawCalls +
			statistics.TransparentDrawCalls;

		_drawCallSum += drawCallCount;
		_shadowDrawCallSum += statistics.ShadowDrawCalls;
		_opaqueDrawCallSum += statistics.OpaqueDrawCalls;
		_transparentDrawCallSum += statistics.TransparentDrawCalls;

		_opaqueBatchSum += statistics.OpaqueBatchCount;
		_transparentBatchSum += statistics.TransparentBatchCount;

		_maximumVisibleInstanceCount = Math.Max(
			_maximumVisibleInstanceCount,
			statistics.VisibleInstanceCount);
		_maximumDrawCallCount = Math.Max(
			_maximumDrawCallCount,
			drawCallCount);
		_maximumMeshCacheCount = Math.Max(
			_maximumMeshCacheCount,
			statistics.MeshCacheCount);
		_maximumMaterialCacheCount = Math.Max(
			_maximumMaterialCacheCount,
			statistics.MaterialCacheCount);
		_maximumTextureCacheCount = Math.Max(
			_maximumTextureCacheCount,
			statistics.TextureCacheCount);
	}

	public string FormatOverlay(RenderStatistics statistics)
	{
		return
			$"CPU Frame: {statistics.RenderFrameCpuTimeMs:F2} ms | " +
			$"Prepare: {statistics.FramePreparationMs:F2} ms | " +
			$"Scene: {statistics.SceneCollectionMs:F2} ms | " +
			$"Upload: {statistics.BufferUploadMs:F2} ms | " +
			$"Record: {statistics.CommandRecordingMs:F2} ms\n" +
			$"Draws: {statistics.SkyDrawCalls + statistics.ShadowDrawCalls + statistics.OpaqueDrawCalls + statistics.TransparentDrawCalls} | " +
			$"Batches: {statistics.OpaqueBatchCount + statistics.TransparentBatchCount} | " +
			$"Instances: {statistics.VisibleInstanceCount} | " +
			$"Shadows: {(statistics.ShadowsUsed ? "On" : "Off")} | " +
			$"Hi-Z: {(statistics.OcclusionCullingUsed ? "On" : "Off")}";
	}

	public void Save()
	{
		if (_saved)
			return;

		_saved = true;
		_stopwatch.Stop();

		if (!_hasFrame || _frameCount == 0)
			return;

		double durationSeconds = _stopwatch.Elapsed.TotalSeconds;
		double averageRenderFrameCpuTimeMs = Average(_renderFrameCpuTimeSumMs);

		DateTimeOffset endedAt = DateTimeOffset.Now;

		var report = new
		{
			schemaVersion = 1,
			session = new
			{
				startedAt = _startedAt,
				endedAt,
				durationSeconds
			},
			environment = new
			{
				graphicsApi = "Vulkan",
				requestedResolution = $"{_requestedWidth}x{_requestedHeight}",
				vSync = _vSync,
				fullscreen = _fullscreen,

				wheatPlantCount = _wheatPlantCount,
				wheatRenderObjectCount = _wheatRenderObjectCount,
				wheatLoadedChunkCount = _wheatLoadedChunkCount,
				wheatLodPlantCounts = _wheatLodPlantCounts,

				wheatHasFarCover = _wheatHasFarCover,

				wheatEstimatedTotalTriangles = _wheatTriangles,
				wheatEstimatedGpuGeometryBytes = _wheatGpuBytes
			},
			summary = new
			{
				frameCount = _frameCount,
				averageRendererFps = durationSeconds > 0.0
					? _frameCount / durationSeconds
					: 0.0,
				averageRenderFrameCpuTimeMs,
				minimumRenderFrameCpuTimeMs = _renderFrameCpuTimeMinMs,
				maximumRenderFrameCpuTimeMs = _renderFrameCpuTimeMaxMs
			},
			averageCpuTimingsMs = new
			{
				framePreparation = Average(_framePreparationSumMs),
				sceneCollection = Average(_sceneCollectionSumMs),
				transparentSort = Average(_transparentSortSumMs),
				instancePacking = Average(_instancePackingSumMs),
				uiPreparation = Average(_uiPreparationSumMs),
				shaderPreparation = Average(_shaderPreparationSumMs),
				directionalLightSearch = Average(_directionalLightSearchSumMs),
				shadowPreparation = Average(_shadowPreparationSumMs),
				bufferUpload = Average(_bufferUploadSumMs),
				commandRecording = Average(_commandRecordingSumMs),
				submitCommands = Average(_submitCommandsSumMs),
				swapBuffers = Average(_swapBuffersSumMs)
			},
			averageRendering = new
			{
				drawCalls = Average(_drawCallSum),
				shadowDrawCalls = Average(_shadowDrawCallSum),
				opaqueDrawCalls = Average(_opaqueDrawCallSum),
				transparentDrawCalls = Average(_transparentDrawCallSum),
				opaqueBatches = Average(_opaqueBatchSum),
				transparentBatches = Average(_transparentBatchSum),
				visibleInstances = Average(_visibleInstanceSum),
				opaqueInstances = Average(_opaqueInstanceSum),
				transparentInstances = Average(_transparentInstanceSum),
				shadowInstances = Average(_shadowInstanceSum)
			},
			observedMaximums = new
			{
				visibleInstances = _maximumVisibleInstanceCount,
				drawCalls = _maximumDrawCallCount,
				meshCacheEntries = _maximumMeshCacheCount,
				materialCacheEntries = _maximumMaterialCacheCount,
				textureCacheEntries = _maximumTextureCacheCount
			},
			lastFrame = new
			{
				_lastFrame.RenderFrameCpuTimeMs,
				_lastFrame.FramePreparationMs,
				_lastFrame.SceneCollectionMs,
				_lastFrame.TransparentSortMs,
				_lastFrame.InstancePackingMs,
				_lastFrame.UiPreparationMs,
				_lastFrame.ShaderPreparationMs,
				_lastFrame.DirectionalLightSearchMs,
				_lastFrame.ShadowPreparationMs,
				_lastFrame.BufferUploadMs,
				_lastFrame.CommandRecordingMs,
				_lastFrame.SubmitCommandsMs,
				_lastFrame.SwapBuffersMs,
				_lastFrame.VisibleInstanceCount,
				_lastFrame.OpaqueInstanceCount,
				_lastFrame.TransparentInstanceCount,
				_lastFrame.ShadowInstanceCount,
				_lastFrame.OpaqueBatchCount,
				_lastFrame.TransparentBatchCount,
				_lastFrame.SkyDrawCalls,
				_lastFrame.ShadowDrawCalls,
				_lastFrame.OpaqueDrawCalls,
				_lastFrame.TransparentDrawCalls,
				_lastFrame.MeshCacheCount,
				_lastFrame.MaterialCacheCount,
				_lastFrame.TextureCacheCount,
				_lastFrame.InstanceBufferCapacity,
				_lastFrame.ShadowInstanceBufferCapacity,
				_lastFrame.OcclusionCullingUsed,
				_lastFrame.ShadowsUsed
			},
			notes = new[]
			{
				"All timings are CPU-side measurements.",
				"SubmitCommands and SwapBuffers measure CPU call duration, not GPU execution time.",
				"FramePreparation includes SceneCollection, TransparentSort and InstancePacking; these breakdown values must not be added to FramePreparation.",
				"Renderer FPS is calculated from recorded RenderFrame calls over the diagnostics session duration."
			}
		};

		string outputDirectory = Path.Combine(
			Environment.CurrentDirectory,
			"Logs",
			"Performance");

		Directory.CreateDirectory(outputDirectory);

		string fileName =
			$"Veonex_Performance_{_startedAt:yyyy-MM-dd_HH-mm-ss}.json";

		string outputPath = Path.Combine(
			outputDirectory,
			fileName);

		string json = JsonSerializer.Serialize(
			report,
			JsonOptions);

		File.WriteAllText(outputPath, json);

		Console.WriteLine(
			$"Performance session saved: {Path.GetFullPath(outputPath)} " +
			$"({_frameCount} frames, {averageRenderFrameCpuTimeMs:F2} ms average RenderFrame CPU time).");
	}

	private double Average(double sum) =>
		_frameCount > 0
			? sum / _frameCount
			: 0.0;

	private double Average(long sum) =>
		_frameCount > 0
			? (double)sum / _frameCount
			: 0.0;
}
#endif