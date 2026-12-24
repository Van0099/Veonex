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

// (temp) for dotnet run
Directory.SetCurrentDirectory(AppContext.BaseDirectory);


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

Diagnostics? diagnostics = null;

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
	lightTransform.Rotation = new DVector3(25.0, 145.0, 0.0);

	Light light = lightEntity.Add<Light>();
	light.Type = LightType.Directional;
	light.Color = new DVector3(1.0, 0.82, 0.65);
	light.Intensity = 1.25;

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
			MaximumConcurrentChunkBuilds = 1,
			MaximumChunkCommitsPerFrame = 1,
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

	Diagnostics activeDiagnostics = new(parameters, wheatField);
	diagnostics = activeDiagnostics;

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

			if (activeDiagnostics.TryFormatOverlay(renderer, out string renderStats))
			{
				renderStatsLabel.Get<Text>().Content = renderStats;
			}

			fpsTimer = 0.0;
			fpsFrames = 0;
		}

		foreach (LogEntry entry in Logger.DrainPending())
		{
			if (entry.Category == "RenderStats")
			{
				if (!activeDiagnostics.IsEnabled)
				{
					renderStatsLabel.Get<Text>().Content = entry.Message;
				}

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

		activeDiagnostics.Record(renderer);
	}

	stopwatch.Stop();
}
finally
{
	try
	{
		diagnostics?.Save();
	}
	catch (Exception ex)
	{
		Console.Error.WriteLine(
			$"Failed to save the performance session: {ex}");
	}

	SDL3.SDL_Quit();
}