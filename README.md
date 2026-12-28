# Tidewright

**Created by Revale & ToothlessOneX**

> [!WARNING]
> **First Draft / Early Public Release:** This is an initial public draft release. Expect rough edges, untested hardware or mod-list combinations, occasional bugs, and breaking config/API changes as the suite matures. Always back up your saves before testing, and please report issues with your `SpaceEngineers_*.log` and Pulsar `info.log`.

Tidewright **v0.2.29** is a standalone **Space Engineers 1** water plugin for **Pulsar** (client) and **Torch** (dedicated server). It brings GPU-accelerated planetary oceans, multi-elevation lakes, and flowing rivers into Space Engineers with physical hull buoyancy, vanilla submarines, survival gameplay rules, volumetric HDR underwater rendering, and full **`WaterModAPI` v22 (channel `50271`)** drop-in compatibility for third-party Workshop mods.

> **Workshop Water Mod (`2200451495`) planet packs:** Tidewright includes a toggleable script suppressor (on by default) that keeps `Data/WaterConfig.xml`, planet definitions, and mod assets mounted while skipping `2200451495`'s C# scripts to avoid double-water conflicts. When you join a multiplayer server, the scripts are skipped only if that server has already confirmed that it runs Tidewright; see [Multiplayer](#multiplayer--jakaria-water-mod-compatibility).

---

## Standalone or Paired?

**Recommended:** Install `Rev RenderBus` via `<DependencyIds>` for multi-plugin GPU composition. Tidewright includes a thin `RenderBus` client facade for standalone use, but the full shared render-pass pipeline requires the standalone `Rev RenderBus` plugin.

### Recommended Full-Suite Pairings
Tidewright automatically detects and composes with the rest of the **Rev** plugin suite via lock-free `AppDomain` contracts (zero hard assembly dependencies):

| Companion Plugin | What Pairing Adds |
|---|---|
| **Rev RenderBus** *(recommended when using multiple graphics plugins)* | Hosts the single shared `VRage.Render11` Harmony & render-pass pipeline so Tidewright, Rev RenderEngine, and Rev Weather compose cleanly in deterministic pass order with shared depth/scene copies. |
| **Rev RenderEngine** | Composes Tidewright's underwater atmosphere/light-dir/voxel shaders directly after Rev RenderEngine's orbital atmosphere and TAA/SSR/GTAO passes, and shares the `OpaqueDepthPyramid` (`prev = gen - 1` race-free sync) for 60 m Hi-Z water reflections. |
| **Rev Weather** | Exchanges real-time `WaterSurfaceMap`, `OceanShoreState` (including 20-bit swash phase), `SkyCloudOcta` (4-mip reflections), and underwater audio heartbeats — giving live rain rings on water, wave-matched wet shorelines, aurora/cloud water reflections, and unified underwater weather sound muffling. |
| **Rev Acoustics** | Coordinates underwater audio filtering so interior ship reverb and exterior underwater muffling hand off cleanly without fighting over XAudio2 voices. |
| **Rev EngineCore** | Cuts planet RAM usage and terrain stutter on large water-world saves and accelerates sealed-room (`DryRoom`) updates. |

---

## Key Features

- **Oceans, Lakes & Flowing Rivers:** GPU Fourier wave spectrum with monotonically phase-locked 120+ Hz wave cadence across both oceans and inland lakes (JIT-spike-guarded EMA pacing, live FFT during initial tile build, sub-frame analytic lake wave phase advance, and `simSpeed`/pause stability), sapphire-blue pelagic surface optics, calm inland-lake wind & rain optics, volumetric HDR underwater god rays, chromatic caustics, wave-distorted Snell's window refraction, and XAudio2 underwater sound muffling.
- **Live Voxel-Conforming Shorelines & Multi-Elevation Basins:** Dedicated off-Thread-1 `ManifestTileWorker` builds sea and lake tiles reading saved `.vx2` edits (zero voxel reads on untouched procedural terrain), with 2 m fine shore detail, exact `ClosedBasin` open-spillway BFS, steep cliff-toe render tuck, highland-crater `KeepOpenCustomSea` filtering, and bedrock-clamped buoyancy (`BelowBedrock`).
- **Full `WaterModAPI` v22 Compatibility (Channel `50271`):** All 35 `WaterModAPI` v22 delegates implemented (`IsUnderwater`, `GetDepth`, `GetPhysicalData`, `EntityGet*`, `CreateSplash`, `SetWaterRadius`, `RunCommand`, etc.).
- **Vanilla Submarines:** Standard O2/H2 gas tanks act as dynamic ballast (`FilledRatio` smoothly controls buoyancy so empty tanks float and filled tanks dive).
- **Underwater Block & Weapon Rules:** Layers Workshop `Data/WaterConfig.xml` overrides on top of Jakaria's defaults — server-authoritatively disables non-waterproof blocks/weapons underwater (sparing pressurized `DryRoom` interiors) and restores prior states on surfacing.
- **Survival Gameplay:**
  - Submerged `Collector` blocks harvest `Ice` (or a liquid's configured `CollectedItem`).
  - Hydrostatic hull crush depth (exterior pressurized/air-adjacent hull blocks; spares interior bulkheads and stops on flooding) + character crush depth + 15 s open-helmet breath hold before single-source drowning.
  - 60 Hz pre-drag high-speed water-impact damage (`> 25 m/s` vertical slam) with splash plumes, parachute water-surface auto-deploy & splashdown close, floating items & positive-buoyancy death backpacks, meteor splashes, respawn-pod water/land placement, and underwater fire/explosion suppression.
- **Clickable Settings & Shipbuilder Helpers:**
  - Native in-game settings menu via Pulsar's **Configure** button or `/water config` (with MP server→client gameplay sync and admin updates).
  - `/water cob` (3D Center-of-Buoyancy / Center-of-Mass crosshair), `/water depth [on|off|alt <m>]` (zero-alloc Depth/Pressure/Buoyancy/Breath/Crush HUD), `/water wind`, `/water surf`, `/water ssr`, and `/water gameplay`.

---

## Local Files & Storage

- **Settings:** `<UserDataPath>\Tidewright\config.xml` (respects `-appdata` launch flag). Torch server: `<InstancePath>\Tidewright_Config.xml`.
- **Logs:** `<UserDataPath>\HopelessWater\HopelessWater.log` and `<UserDataPath>\HopelessHydro\HopelessHydro.log`.
- **Per-world state:** Uses `MyAPIGateway.Utilities` world storage for ocean levels, lakes, rivers, and suppressed underwater blocks. SE names that folder after the plugin's assembly, which changes with each Pulsar source build, so Tidewright also reads the newest matching file from any folder under the world's `Storage`.
- **Coast-field cache:** `<UserDataPath>\HopelessWater\coast_cache\` — 4 MiB half-float coast textures with validity checks.

---

## Multiplayer & Jakaria Water Mod Compatibility

- **EarthLike auto-ocean:** EarthLike planets automatically get a default ocean level + hydrostatic crush / block rules from the manifest.
- **Water Mod scripts are decided per server.** Mod scripts load before the client can ask the server whether it runs Tidewright, so the client uses what it learned on earlier joins:

  | Situation | Water Mod scripts | Water Mod assets |
  |---|---|---|
  | Single player, listen host, or Torch server with Tidewright | Skipped | Kept |
  | Joining a server that has not confirmed Tidewright | Run normally | Kept |
  | Joining a server that confirmed Tidewright before | Skipped | Kept |

  - **First join:** when the server confirms Tidewright, the client saves its Steam server ID in `Tidewright\config.xml` (`ConfirmedTidewrightServers`, newest 32). If Water Mod scripts are already running, a chat line asks you to reconnect once.
  - **Self-healing:** if the scripts were skipped but the server has not confirmed Tidewright after about 15 seconds, for example because it was uninstalled, the client forgets the server and a chat line asks you to reconnect.
  - A server whose Steam ID changes is treated as a new server.
- **Servers without Tidewright:** Tidewright's swimming, breath, buoyancy, and gameplay rules stay off on the client, so Water Mod or the unmodified game stays in control.
- **Server confirmation:** the client's hello goes only to the server and carries a random 128-bit nonce. The client accepts a session token only if the reply repeats that nonce, so another player cannot pose as the server.
- **Multiplayer Tidewright servers:** Server gameplay state (ocean levels, gameplay rules) syncs automatically to connected clients via authenticated per-client unicast.

---

## Architecture & Reviewer Guide (Pulsar PluginHub)

This section summarizes the codebase layout and runtime boundaries for human code reviewers:

- **Source layout:**
  - `ClientPlugin/TidewrightPlugin.cs` — Pulsar `IPlugin` entry point, `LoadAssets(string folder)` asset root wiring, `OpenConfigDialog()` settings button, and `Dispose()` teardown.
  - `ClientPlugin/RenderBus/` — Thin `RenderBus` client facade (automatically defers to standalone `Rev RenderBus` if also installed; no embedded host copy).
  - `WaterCore/src/Water/` — Ocean/lake rendering (`GpuWater`, `GpuData`, `GpuShader`, `FftSeaDrive`, `UnderwaterEnvironmentPass`, `WaterOptics`), manifest/voxel shoreline builders (`SheetLakes`, `SheetLakes.Manifest`, `SavedVoxelTerrain`, `VoxelShorePatch`), buoyancy (`GridBuoyancy`, `HullDisplacement`), gameplay rules (`WaterBlockGameplay`, `CharacterSurvival`, `EntityWaterPhysics`, `WaterRulesConfig`), `WaterModAPI` v22 (`AeroWater`), and UI (`TidewrightConfigScreen`).
  - `WaterCore/src/Hydro/` — Local flowing rivers, waterfalls, and basin simulation (`HydroSession`, `Stream1D`, `Falls`).
  - `WaterCore/src/Worlds/` — Shared shader patching (`Pixels`, `FogShader`), `DryRoom` airtight interior masking (`GridWaterMask`), XAudio2 underwater audio filter (`UnderwaterAudioFilter`), network authentication (`Net`), and optional `2200451495` script suppressor (`WaterModSuppressor`).
  - `WaterCore/shaders/` & `WaterCore/assets/` — Plain-text HLSL/HLSLI shaders and textures loaded via `LoadAssets(string folder)` (from-source PluginHub builds) with embedded-resource fallback (prebuilt DLL builds).
  - `TorchPlugin/` — Headless Torch dedicated-server wrapper (`TIDEWRIGHT_HEADLESS`, skips all DX11/audio/UI code).
- **Safety & Privacy Guarantees:**
  - **Zero network / HTTP calls:** No `HttpClient`, `WebClient`, sockets, or external telemetry anywhere. Multiplayer sync uses strictly Space Engineers' built-in `MyMultiplayer` / `MyAPIGateway.Multiplayer` packet channels (`0x4857`, `0x4848`, and ModAPI channel `50271`) with per-client 128-bit CSPRNG session tokens for authentication.
  - **Zero `Process.Start` or shell execution.**
  - **Zero obfuscation:** All strings, shaders, and attribution are plain readable source.
  - **Local disk access:**
    - Pulsar settings: `<UserDataPath>\Tidewright\config.xml` (Torch server: `<InstancePath>\Tidewright_Config.xml`). Compiled underwater shaders: `<UserDataPath>\Tidewright\ShaderCache\`.
    - Logs and patched shader files: `<UserDataPath>\HopelessWater\` and `<UserDataPath>\HopelessHydro\`.
    - Coast-field cache: `<UserDataPath>\HopelessWater\coast_cache\`. `CoastField.cs` stores a 4 MiB, 2048 × 1024 half-float coast texture with a versioned 44-byte header, terrain fingerprint, sea level, and payload checksum. Invalid entries are rebuilt; successful writes use a temporary `.part` file and prune old entries above 24. The `HopelessWater` directory is the preserved internal cache prefix, not a dependency on another plugin.
  - **Background workers:** `WaterSurfaceMap.cs` and `ManifestTileWorker` run off Thread 1, drop stale jobs on session clear, and shut down cleanly on plugin disposal.
  - **Use of `unsafe`:** Strictly confined to 3 files:
    - `GpuWater.cs` — writes directly to CPU-mapped DX11 constant buffers via SharpDX `DataBox.DataPointer`.
    - `GpuDiffuse.cs` — reads fixed-size counters from mapped DX11 staging readback buffers.
    - `WaterModel.cs` — reads game-owned planet material-map bytes while the caller holds a voxel storage pin.
    - (`SceneRefraction.cs` copies scene resources through SharpDX without any `unsafe` block.)
  - **Clean teardown:** All Harmony patches, RenderBus registrations, background workers, XAudio2 voice hooks, and DX11 GPU resources are explicitly stopped, unpatched, and disposed in `Dispose()`.

---

## Audio Assets

All 24 embedded PCM audio clips are verified **CC0 1.0** (Public Domain). See [CREDITS.md](CREDITS.md) for full attribution and license notices.

---

## Inactive / Removed Features

- **Voxel ice-freezing and `BergIce`:** Removed in v0.2.28. Zero `.vx2` save pollution and zero startup texture stall from inactive ice features.

---

## Installation

### Pulsar (Client)
1. Close Space Engineers.
2. Install **Tidewright** from Pulsar PluginHub **or** extract `Tidewright-Pulsar-v0.2.29.zip` into `%AppData%\Pulsar\Legacy\Local\Tidewright\` (`Tidewright.dll` + `Tidewright.xml`).
3. Enable **Tidewright** in Pulsar and launch Space Engineers.
4. Click **Configure** in Pulsar or type `/water config` in-game to adjust settings.

> **Runtime Note (`<Runtimes>CLR</Runtimes>`):** Tidewright currently targets Pulsar Legacy (`.NET Framework 4.8`) because both Tidewright and its required dependency `Rev RenderBus` hook Space Engineers 1's Direct3D 11 `VRage.Render11` / SharpDX pipeline on `net48`. Pulsar Interim (`.NET 10`) support will be evaluated once `Rev RenderBus` and SE1 Interim DX11 interop are validated on `.NET 10`.

### Torch (Dedicated Server)
1. Stop Torch and drop `Tidewright-Torch-v0.2.29.zip` directly into Torch's `Plugins/` folder.
2. Start Torch. Server gameplay rules persist in `<InstancePath>\Tidewright_Config.xml` and sync automatically to connected Pulsar clients.

---

## Building & Pre-Release Testing From Source

```powershell
# Optional: create gitignored Directory.Build.props.user setting <Bin64> and <TorchDir>
dotnet build ClientPlugin\Tidewright.csproj -c Release -p:Platform=x64
dotnet build TorchPlugin\TidewrightTorch.csproj -c Release -p:Platform=x64
.\scripts\package-release.ps1
```

Before opening a Pulsar PluginHub PR, verify from-source compilation inside Pulsar itself by launching Pulsar with `-sources`, adding this repo as a dev folder with `PluginHub/Tidewright.xml`, and testing a Release build in-game.

---

## Credits

**Tidewright** was jointly created by **Revale** & **ToothlessOneX**, encompassing:

- Core planetary ocean, manifest lake, and flowing river (`Hydro`) simulation architecture
- GPU Fourier wave spectrum, shoreline masking, and orbital coastline rendering pipeline
- Volumetric HDR underwater optics, god rays, chromatic caustics, and wave-distorted Snell's window refraction
- Underwater XAudio2 audio filtering & visual effects systems
- Physical hull buoyancy, displacement physics, vanilla O2/H2 tank submarine ballast, and voxel ice foundation
- Full `WaterModAPI` v22 (`50271`) compatibility, survival gameplay suite, native Pulsar settings UI, and shipbuilder helpers
- `RenderBus` multi-plugin shader composition and Torch dedicated-server multiplayer synchronization

**Acknowledgments & Asset Licenses:**
- **Jakaria** — Author of Space Engineers *Water Mod* (`2200451495`) whose `WaterModAPI` v22 (`50271`) and `Data/WaterConfig.xml` schema Tidewright supports for Workshop mod interoperability.
- See [CREDITS.md](CREDITS.md) for full notices and the MIT license for the embedded water detail atlas texture.
