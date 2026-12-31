
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SDL;
using Veonex.Assets;
using Veonex.Core;
using Veonex.Core.Logging;
using Veonex.Game;
using Veonex.Input;
using Veonex.Mathematics;
using Veonex.Physics;
using Veonex.Render;

// (temp) for dotnet run
Directory.SetCurrentDirectory(AppContext.BaseDirectory);

/// <summary>
/// Test sandbox project.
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

	Hud hud = new(fontPath);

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

	Material basicMat = new(
		"Basic",
		"Basic",
		new DVector4(0.35, 0.35, 0.35, 1.0),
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

	const string wheatHighModelPath = "assets/models/wheat_a.glb";
	const string wheatLod1ModelPath = "assets/models/lods/wheat_lod1.glb";
	const string wheatLod2ModelPath = "assets/models/lods/wheat_lod2.glb";
	const string wheatLod3ModelPath = "assets/models/lods/wheat_lod3.glb";

	IReadOnlyList<Mesh> wheatHighMeshes = ModelLoader.Load(wheatHighModelPath);
	IReadOnlyList<Mesh> wheatLod1Meshes = ModelLoader.Load(wheatLod1ModelPath);
	IReadOnlyList<Mesh> wheatLod2Meshes = ModelLoader.Load(wheatLod2ModelPath);
	IReadOnlyList<Mesh> wheatLod3Meshes = ModelLoader.Load(wheatLod3ModelPath);

	Material wheatMaterial = new(
		"WheatMaterial",
		"Wheat",
		new DVector4(0.96, 0.87, 0.70, 1.0),
		"assets/textures/wheat.png");

	using WheatField wheatField = new(
		scene,
		terrain,
		wheatHighMeshes,
		wheatMaterial,
		new WheatFieldSettings
		{
			CenterX = 0.0,
			CenterZ = 0.0,

			Spacing = 0.3,
			Jitter = 0.25,
			EmptyCellProbability = 0.04,

			MinimumScale = 0.9,
			MaximumScale = 1.1,

			MinimumYaw = 0.0,
			MaximumYaw = 360.0,

			LoadDistance = 192.0,
			UnloadDistance = 224.0,

			// Streaming is incremental: only newly entered radial coverage is generated.
			StreamingUpdateDistance = 8.0,
			LodUpdateDistance = 2.0,
			MaximumPlantAddsPerFrame = 8_192,
			MaximumPlantCount = 180_000,
			MaximumBackgroundBuildBytes = 256L * 1024L * 1024L,

			// Keep vegetation out of the shadow pass on the target low-end hardware.
			CastShadows = false,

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
					StartDistance = 12.0,
					Density = 0.55,
					Meshes = wheatLod1Meshes
				},

				new WheatFieldLodSettings
				{
					Name = "LOD2",
					StartDistance = 40.0,
					Density = 0.4,
					Meshes = wheatLod2Meshes
				},

				new WheatFieldLodSettings
				{
					Name = "LOD3",
					StartDistance = 96.0,
					Density = 0.2,
					Meshes = wheatLod3Meshes
				}
			],

			Seed = 0xD1B54A32D192ED03UL
		});

	Diagnostics activeDiagnostics = new(parameters, terrain, wheatField);
	diagnostics = activeDiagnostics;

	Material[] texturedMats = [basicMat];

	Material[] brickMaterials =
	[
		new("BrickRed", "Basic", new DVector4(1.0, 0.2, 0.2, 1.0), "assets/textures/brick.png"),
		new("BrickGreen", "Basic", new DVector4(0.2, 1.0, 0.2, 1.0), "assets/textures/brick.png"),
		new("BrickBlue", "Basic", new DVector4(0.2, 0.2, 1.0, 1.0), "assets/textures/brick.png"),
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
		new(diag, 0, diag),
		new(-diag, 0, diag),
		new(diag, 0, -diag),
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

	Console.WriteLine(
		$"Wheat field streaming started: {wheatField.PlantCount} plants committed, " +
		$"{wheatField.RenderObjectCount} render objects, {wheatField.LodCount} LOD levels.");

	PhysicsPlayerController playerController = new(
		playerEntity,
		camera,
		input,
		renderer,
		physics,
		lookTarget: new DVector3(0.0, 2.0, -100.0),
		moveSpeed: 6.0,
		jumpSpeed: 4.0,
		mouseSensitivity: 0.15,
		eyeHeight: 0.62);

	System.Diagnostics.Stopwatch stopwatch =
		System.Diagnostics.Stopwatch.StartNew();

	double previousTime = stopwatch.Elapsed.TotalSeconds;

	const double maxDeltaTime = 0.05;

	double fpsTimer = 0.0;
	int fpsFrames = 0;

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
			hud.SetFPS(currentFps);

			if (activeDiagnostics.TryFormatOverlay(renderer, out string renderStats))
			{
				hud.SetDrawCalls(renderStats);
				hud.SetInstances(renderStats);
			}

			fpsTimer = 0.0;
			fpsFrames = 0;
		}

		foreach (LogEntry entry in Logger.DrainPending())
		{
			if (entry.Category == "RenderStats" && !activeDiagnostics.IsEnabled)
			{
				hud.SetDrawCalls(entry.Message);
				hud.SetInstances(entry.Message);
			}
		}

		input.Update();
		if (input.QuitRequested)
			break;

		hud.Update(deltaTime);
		playerController.UpdateInput(deltaTime);

		if (input.WindowSizeChanged)
		{
			renderer.ResizeRenderTarget(input.WindowWidth, input.WindowHeight);

			if (input.WindowHeight > 0)
				camera.AspectRatio = (double)input.WindowWidth / input.WindowHeight;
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
			hud.Document);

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