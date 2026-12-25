# Veonex

**Veonex** is an open-source game engine written in C# and built on .NET 11. It provides a foundation for creating 3D games and interactive applications, with a custom rendering backend, physics integration, and a modular scene architecture.

Veonex is actively developed and can already be used to create small playable projects. Its APIs and features are still evolving, so it is not yet intended for production-critical projects.

## Features

### Rendering
- Vulkan-based rendering backend.
- Hi-Z occlusion culling.
- Directional shadows.
- GPU instancing and batching.
- Reverse-Z and forward-Z depth configurations.
- Frustum culling.
- Mesh resource caching and deferred GPU resource disposal.
- Custom `.ves` shader format.

### Engine
- Entity and Module architecture.
- Scene management.
- Double-precision world mathematics.
- Transform and camera systems.
- Mesh and material management.
- Runtime diagnostics and performance statistics.

### Physics
- BepuPhysics v2 integration.
- Collision detection.
- Rigid-body simulation.
- Trigger system.

### Other
- SDL3 windowing and input.
- UI system.
- Model and texture loading.
- Runtime performance diagnostics.

## Tech Stack

| Component | Technology |
|---|---|
| Language | C# |
| Runtime | .NET 11 |
| Rendering | NeoVeldrid |
| Windowing & Input | SDL3 |
| Physics | BepuPhysics v2 |

## Quick Start

### Requirements

- .NET SDK 11.0 or newer.
- Git.
- A supported graphics device and Vulkan driver.

### Clone the repository

```bash
git clone https://github.com/Van0099/Veonex.git
cd Veonex
```

### Build

```bash
dotnet restore
dotnet build --no-restore
```

### Run tests

```bash
dotnet test
```

### Run the demo

```bash
dotnet run --project Veonex.Game
```

The demo requires a working graphics environment and a compatible Vulkan driver.

## Compatibility

Veonex is primarily developed and tested on **Windows**. Windows is currently the main supported development and runtime platform, and stable operation is guaranteed only on Windows configurations that meet the engine's requirements.

Linux support is planned for and considered during development. However, Linux builds and runtime behavior may vary depending on the distribution, graphics drivers, Vulkan implementation, and SDL3 environment. Stable operation on Linux is not currently guaranteed.

| Platform | Status |
|---|---|
| Windows | Primary development and testing platform |
| Linux | Supported as a development target; stability not guaranteed |

## Project Status

Veonex is actively developed and is already capable of running small playable game projects.

Core engine systems, rendering, physics, and resource management are being developed and improved continuously. Some features and APIs may change between versions.

The engine is suitable for experimentation, learning, and small game projects, but is not yet recommended for production-critical applications.

## License

See [LICENSE](LICENSE.txt) for licensing information.