# Veonex Development Baseline

**Baseline date:** 2026-12-19  
**Target framework:** `net11.0`  
**.NET SDK:** `11.0.100`

## 1. Purpose

This document records the verified development baseline before the Mathematics correctness work (M1) begins. It captures the current build and test infrastructure, package inventory, game startup, and renderer diagnostics. It is a snapshot of observed behavior, not a claim of engine correctness or meaningful test coverage.

## 2. Development Environment

- .NET SDK: `11.0.100`.
- Target framework: `net11.0`.
- Runtime observed during game execution: .NET `11.0.0`, CoreCLR `11.0.26.53018`.
- Test runner: Microsoft Testing Platform through `xunit.v3.mtp-v2` `4.0.4`.
- Repository-level `global.json` selects Microsoft Testing Platform:

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

## 3. Test Project Structure

The solution contains three separate test projects under `tests/`:

- `Veonex.Mathematics.Tests`
- `Veonex.Core.Tests`
- `Veonex.Physics.Tests`

Each test project references its corresponding production project. All target `net11.0` and use `xunit.v3.mtp-v2` `4.0.4`.

### Test execution

Command:

```powershell
dotnet test
```

The recorded run discovered and executed all three test projects successfully:

| Test project | Passed | Failed | Skipped |
|---|---:|---:|---:|
| `Veonex.Core.Tests` | 1 | 0 | 0 |
| `Veonex.Physics.Tests` | 1 | 0 | 0 |
| `Veonex.Mathematics.Tests` | 1 | 0 | 0 |
| **Total** | **3** | **0** | **0** |

The run completed in approximately 24.0 seconds.

**Important limitation:** the test classes did not yet contain meaningful behavioral checks. These results confirm test-project discovery and execution through the configured runner; they do not establish correctness or regression coverage for Mathematics, Core, or Physics.

## 4. Restore and Build

Commands:

```powershell
dotnet restore
dotnet build --no-restore
```

Recorded results after the latest test-package update:

- `dotnet restore` completed successfully in approximately 14.1 seconds.
- `dotnet build --no-restore` completed successfully in approximately 52.0 seconds.
- All listed production and test projects built successfully in Debug.
- No compiler errors were reported.
- A reliable warning count was not retained in the captured output.

A Release build was not included in the command output recorded for this baseline.

## 5. Package Inventory

The following versions are copied from the recorded `dotnet list package` output after the package update. They describe the versions actually resolved in that run; they are not a claim that every dependency is on the latest available version.

| Project | Package | Resolved version |
|---|---|---:|
| `Veonex.Assets` | `AssimpNetter` | `6.0.5` |
| `Veonex.Assets` | `StbImageSharp` | `2.30.16` |
| `Veonex.Input` | `ppy.SDL3-CS` | `2026.722.0` |
| `Veonex.Physics` | `BepuPhysics` | `2.4.0` |
| `Veonex.Render` | `BCnEncoder.Net` | `2.3.0` |
| `Veonex.Render` | `NeoVeldrid` | `1.3.1` |
| `Veonex.Render` | `NeoVeldrid.SPIRV` | `1.3.1` |
| `Veonex.Render` | `ppy.SDL3-CS` | `2026.1002.1` |
| `Veonex.Render` | `StbImageSharp` | `2.30.16` |
| `Veonex.Render` | `StbTrueTypeSharp` | `1.26.13` |
| Each of the three test projects | `xunit.v3.mtp-v2` | `4.0.4` |

`Veonex.Game`, `Veonex.Core`, `Veonex.Mathematics`, and `Veonex.UI` showed no direct package references in the recorded output.

### Dependency observations

- `ppy.SDL3-CS` is still on different versions in Input (`2026.722.0`) and Render (`2026.1002.1`).
- `AssimpNetter` resolved as `6.0.5` in the recorded output. An earlier `dotnet list package --outdated` run reported `6.0.6` as the latest version available from the configured sources at that time.
- `xunit.v3.mtp-v2` is consistently resolved as `4.0.4` across the three test projects.
- Package-version centralization and remaining dependency drift are repository-consistency work tracked separately; no central package-management policy is claimed by this baseline.

## 6. Vulnerability Check

Command:

```powershell
dotnet list package --vulnerable --include-transitive
```

The recorded command reported no vulnerable packages for any of the listed projects, including the transitive dependency check, using the configured NuGet sources.

This is the result of that scan at the time it was run; it is not a permanent guarantee that future package versions contain no vulnerabilities.

## 7. Game Runtime Verification

Launch command:

```powershell
dotnet run --project game/Veonex.Game/Veonex.Game.csproj
```

The game was confirmed to launch, run, and close normally after a content-path issue was fixed.

An earlier launch from the repository root failed because a relative model path (`assets/models/object.glb`) was resolved against the wrong working directory. The issue was corrected and the runtime check then succeeded. The exact implementation of the final content-root resolution is not recorded here.

The recorded command output for the package-update verification did not include a second game launch after the package changes. The successful runtime check therefore documents the previously verified game state, not a separately captured post-update runtime test.

## 8. Renderer Diagnostics

The game project enables `VEONEX_RENDER_DIAGNOSTICS` in Debug builds and also supports enabling it through the `VeonexRenderDiagnostics` MSBuild property.

The following behavior was confirmed during the runtime check:

- Renderer statistics are displayed in the in-game HUD.
- Vulkan validation/debug messages are present in the output.
- Performance diagnostic JSON files are saved under `Logs/Performance/` after the game exits normally.

The diagnostics output directory is resolved relative to `Environment.CurrentDirectory`. The presence of Vulkan messages was confirmed, but their individual contents and severity were not classified as part of this baseline. The available evidence does not establish that `VEONEX_RENDER_DIAGNOSTICS` itself enables Vulkan validation; it is recorded as the renderer-statistics diagnostics switch.

## 9. Known Observations and Limitations

- The three test projects are wired into the solution and execute, but meaningful unit tests have not yet been implemented.
- The successful test run confirms test infrastructure, not behavioral coverage.
- Package versions are recorded exactly as resolved in the captured output. SDL3-CS version drift remains between Input and Render; `AssimpNetter` was still `6.0.5` in that output.
- No vulnerable packages were reported by the captured scan.
- The warning count from the successful Debug build was not retained.
- A Release build and a game launch after the most recent dependency changes were not present in the captured verification output.
- Vulkan message presence was confirmed, but individual messages and severity were not classified.

## 10. Baseline Result

The recorded M0 verification establishes that restore and Debug build complete successfully, all three test projects are discovered and execute through the configured runner, the vulnerability scan reported no vulnerable packages, the game had previously launched and shut down normally after the content-path fix, and renderer diagnostics were visible and saved.

This baseline does not establish engine correctness. It provides the reproducible starting point for M1 — Mathematics correctness — where meaningful regression tests and the identified Mathematics issues will be addressed.
