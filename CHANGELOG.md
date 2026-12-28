# Changelog — Tidewright

- **Type:** Pulsar Client Plugin | Torch Server Plugin
- **Target:** Space Engineers 1.211 (Warfare 3)
- **Current Version:** `v0.2.29`
- **Slot / Bus Contract:** Client `RevRenderBus` owner `Waters`; shared resources `Tidewright/WaterSurfaceMap` and `Tidewright/OceanShoreState`. WaterModAPI v22 on channel `50271`; Water and Hydro multiplayer on `0x4857` and `0x4848`. No DiscoverseBus dependency.

---

## Complete Feature Inventory (as of v0.2.27)

### Core Systems
- Planetary oceans, multi-elevation lakes, underground water pockets, and Hydro rivers, streams, and waterfalls. Manifest lake and sea tiles read saved `.vx2` voxel edits before solving basin rims and wet masks (zero voxel reads on untouched procedural terrain), built off Thread 1 on a dedicated background worker (`ManifestTileWorker`). Live flood-connected shorelines track voxel edits; ice and fill lakes use 2 m shore detail.
- Fourier waves, sapphire and coastal optics, depth-validated refraction, volumetric underwater lighting and Snell’s window, dynamic wakes, foam, and spray. The client retains the supported fallback when the primary DX11 path is unavailable.
- Local coast-field disk cache with validity checks and automatic rebuild on a miss. A double-buffered background worker bakes the map used by companion fog, rain, and terrain effects.
- Swimming, hull displacement and flooding, gas-tank ballast, underwater block and weapon rules, collector ice, pressure and drowning, surface-entry damage, parachutes, and floating entities. The dedicated server owns gameplay state and sync; rendering and XAudio2 muffling stay on the client.
- Standalone Pulsar source and prebuilt loading, embedded RenderBus, headless Torch host, and full 35-delegate WaterModAPI v22 compatibility.

### Commands & Configuration
- `/water config`, `/water cob`, `/water depth`, `/water gameplay`, `/water wind`, `/water surf`, `/water ssr`, and `/water suppresswatermod`; `/water ocean`, lake edits, and `/hydro` world edits are host-authorized in multiplayer.
- Pulsar settings use `%AppData%\SpaceEngineers\Tidewright\config.xml`; Torch uses `<InstancePath>\Tidewright_Config.xml`. Existing world-storage, material, and shader names are preserved.

### Engine / Vanilla Bug Fixes
- The default-on Workshop Water Mod script suppressor prevents duplicate water simulation while keeping planet packs, assets, and `Data/WaterConfig.xml` available.
- Water-entry damage is evaluated before drag each simulation tick, so fast impacts are not missed when the grid slows on contact.
- Underwater atmosphere and depth-aware shader patches keep distant terrain from picking up sky haze while preserving dry interiors and the view through the surface.

---

## Version History

All notable features, improvements, and bug fixes for this plugin are recorded here in reverse-chronological order.

## [Unreleased] — 2026-12-28

### Changed
- **Pulsar v2.5.0 Interim (`.NET 10` / `CoreCLR`) support (`PluginHub/Tidewright.xml`, `README.md`):** Updated `<Runtimes>` from `CLR` to `CLR;CoreCLR` so PluginHub lists Tidewright on both Pulsar Legacy (`.NET Framework 4.8`) and Pulsar Interim (`.NET 10`). Verified live on both runtimes with Harmony `3.0.0-rc.11` (`0` errors).

## [0.2.29] — 2026-12-28

### Security
- **Spoofed server messages:** a client now accepts a session token only if it repeats the random nonce sent in its hello, which reaches the server alone. The server's version message is authenticated too, and a player's token is dropped when they leave.

### Fixed
- **Non-Tidewright multiplayer servers (visual & simulation isolation):** multiplayer clients now wait for server confirmation (`Net.SimAllowed`) and server `OceanConfig` (`FromServer`) before loading-screen priming (`BeforeStartPostfix`), adopting workshop/EarthLike ocean radii, restoring lakes, ticking `SheetLakes`, playing water audio, or drawing Hydro far-water/rings/regions (`HydroSession.Draw` & `HydrationDriver`), so vanilla and pure Water Mod servers never show a local Tidewright ocean or overlapping water.
- **Failed Hydro restore safety:** `HydroSession.SaveData` now remembers when `Restore()` failed to read existing saved Hydro water, pauses automatic `HydrationDriver` region replacement while failed, and leaves the saved file untouched instead of overwriting it with an empty file on the next save.
- **`/water manifest [on|off|status]`:** wired the missing chat command handler to toggle `SheetLakes.ManifestOn` and reset it to `true` on session unload.
- **Torch release & manifest:** bumped `TorchPlugin/manifest.xml` and release packaging to `v0.2.29` (matching the nonce-verified client handshake), removed the template comment from `PluginHub/Tidewright.xml`, and documented `<Runtimes>CLR</Runtimes>` in `README.md`.
- **World data after a plugin update:** ocean levels, river water, and suppressed underwater blocks are now found again after Pulsar rebuilds the plugin under a new assembly name.
- **`/hydro` in multiplayer:** `pour`, `spring`, `stop`, `sea`, `fillall`, `region`, and `auto` now reach every player, and admins receive the server's replies to `/water` and `/hydro` commands.
- **Water Mod (`2200451495`) in multiplayer:** its scripts are skipped only on servers that have confirmed Tidewright, remembered per server and forgotten if the server stops confirming. Servers without Tidewright keep Water Mod untouched.
- **Swimming and breath** stay off on multiplayer clients until the server confirms Tidewright.
- **Performance:** the suppressed-block list is written once per grid update instead of once per block.
- Joining a server no longer creates world-storage folders in the local `Saves` folder.
- The release packaging script uses `PluginHub\Tidewright.xml`.

## [0.2.28] — 2026-12-26

### Added & Improved (Synced from Discoverse v0.2.28 rc2–rc7 + Independent Review)
- **Coastline, plunging breakers, and open-ocean look (`BillboardWater.hlsli`, `GpuShader.cs`, `ShoreWaveField.cs`, `FftSea.cs`, `GpuData.cs`, `WaveSpectrum.cs`, `RevaleWaterDetailAtlas.dds`):**
  - Timed shore waves by signed waterline arrival distance (`ShoreWaveField.BuildArrival`, disjoint `t113` alpha = `distance + 64`) on a unified 5.12 s shore clock (`GpuWave4.ShoreWaveOmega`), eliminating depth-step square waves and syncing water, cliff spray, and companion wet sand.
  - Added visual plunging/spilling breakers (`HW_BreakerState`, `HW_BreakerAt`, `HW_FoldShare`, `HW_UnfoldW`), cellular foam lace riding wave motion, low-sun amber translucency, cloud/shadow caustics retention (55% / 30%), real seabed depth out to 3.5–6 km, corrected mipmapped ripple atlases, and `UnderwaterEnvironment.hlsl` 2-pass gradient Voronoi (-1,100 ALU).
  - Hardened `HW_ShoreFieldAt` with per-corner validity checks (`min(a..d.w) < 0.25`) and `[branch]` open-ocean gating (`-smG < 10.0`, `cellM` / `dSm` cutoffs) so offshore vertices skip shore loads and breaker math.
  - Adjusted open-sea wind/swell spectrum (`SeaWind.cs`, `CalmWind.cs`, `WaveSpectrum.cs`) and fixed `SwimModel.JetpackAccel` (both `Water/Swim.cs` and `Hydro/Swim.cs`) so jetpacks with dampeners on no longer suffer double gravity when partially submerged while preserving dampeners-off buoyancy and underwater drag.
  - Retained all Wave 2 PluginHub remediations verbatim (`RevRenderBus` thin facade + `<DependencyIds>`, `Tidewright/WaterSurfaceMap`, `UserDataPath`, world storage, disabled voxel ice / `BergIce`, MP net auth/allowlist, Jakaria MP gate, Dwate/Paradise fix, and CC0 audio provenance).

### Security
- **Client network authentication & strict bounds validation (Viktor #531 Finding #5):**
  - **Per-client 128-bit CSPRNG session token:** Server generates a 16-byte cryptographic token per client on Hello (via `System.Security.Cryptography.RNGCryptoServiceProvider`), sends it via unicast, and all subsequent server→client messages include the client's token prefix. Clients validate tokens in constant-time before accepting any packet, preventing SE relay spoofing where a malicious client could call `SendMessageToOthers` on channels `0x4857` / `0x4848`.
  - **Per-client unicast instead of broadcast:** All server→client sync messages (Clock, Holes, Break, Lakes, Config, GameplayConfig, Exec, Reply) now use authenticated per-client unicast instead of unauthenticated `SendMessageToOthers` broadcast.
  - **Strict bounds validation on Break packets:** `ReadBreak` now validates size axes (1–64 each), total cells (≤65536), expected bits length matches, and finite position values before any allocation.
  - **Exec verb allowlist:** `HydroNet.Exec` enforces a strict case-insensitive allowlist of world-state-mutating sync verbs (`fill`, `clear`, `flow`, `dam`, `undam`, `drain`, `flood`, `level`, `remove`, `add`, `source`, `sink`) and explicitly rejects dangerous verbs (`map`, `dump`, `save`, `export`, `import`, `load`, `exec`, `run`, `script`, `debug`, `diag`).
  - **Reply sanitization:** Incoming `Reply` messages are clamped to 512 chars with control characters stripped.
  - **Finite value validation:** All incoming ocean/lake/gameplay settings packets validate `!double.IsNaN && !double.IsInfinity` with sane range clamps.

### Fixed
- **Multiplayer Jakaria Water Mod compatibility (Viktor #531 Non-blocking Note):** On multiplayer clients, `WaterModSuppressor` now defers Water Mod script suppression until `Net.ServerConfirmed` is true (after receiving a valid server Hello/token). Joining a pure Water Mod server without Tidewright keeps Water Mod scripts active and functional.
- **Client-only sim gating:** Swimming, buoyancy, and gameplay updates on multiplayer clients are now gated until `Net.ServerConfirmed` is true, preventing mismatched client physics when joining non-Tidewright servers.
- **Dwate/Paradise `Still` underwater rendering:** Fixed underwater rendering issues reported for Still liquid types.

### Changed
- **README updated:** Reflects `Rev RenderBus` via `<DependencyIds>` recommendation (thin client facade only), `<UserDataPath>\Tidewright\` local files respecting `-appdata`, EarthLike auto-ocean notice, MP Jakaria Water Mod compatibility notes, and CC0 1.0 audio asset verification.
- **Voxel ice-freezing and `BergIce` removed:** Inactive voxel ice features neutered into safe no-ops (zero `.vx2` save pollution, zero startup texture stall).

## [0.2.27] — 2026-12-21

### Fixed
- **Startup ocean hitching & ocean/inland-lake wave-cadence parity (`FftSeaDrive.cs`, `GpuWater.cs`, `GpuData.cs`, `GpuShader.cs`):** Added NaN-guarded `_paceMs` EMA pacing ignoring `Builds <= 2` JIT outliers for cadence while keeping first-field telemetry, removed `SeaTileRebuilding()` from `genuineHold` so live FFT no longer freezes during initial tile build, unified multi-body `SelectDrawPair`/`PairOwned`/`holdOk` across ocean + FFT-sharing lakes, advanced analytic-only lake wave phases by `-omega * dtPresent` in `GpuData.FillCb` for 120+ Hz smoothness, and wrapped `HW_Bd2.w` into `[0, 4096)` for sub-millisecond float32 time precision. Zero water-edge files modified.
- **Calm inland-lake `RainLight` large stripes & dark cloud-finger blobs (`BillboardWater.hlsli`):** Damped long-wavelength fixed `HW_DETAIL` waves (`lambda > 1.8..5.0 m`) on calm inland lakes, raised calm-lake rain capillary roughness, added a smooth `SkyCloudOcta` mip floor + softened `octaW` blend on calm/rainy inland lakes, and damped `lakeFar` low-frequency slope perturbation under rain. Ocean shading (`HW_BodyIdIn <= 0.5`) stays 100% bit-exact untouched.

## [0.2.26] — 2026-12-20

### Fixed
- **Ocean & lake FFT wave hitching under `simSpeed < 1.0` (`FftSeaDrive.cs`, `GpuWater.cs`, `GpuData.cs`):** Phase-locked `FftSeaDrive.Loop` directly to `GpuData.PresentT` (`baseNow >= max(prevTime, curTime - buildLead)` with `1–5 ms` defer sleeps and `LastMs` spike clamping) so unconsumed `[Prev, Cur]` pairs are never overwritten ahead of rollover, restoring smooth `~30 Hz * simSpeed` wave cadence with zero periodic snaps and zero pause freezes; upgraded `GpuFrame.Time` from `float` to `double` for long-running saves. Zero water-edge files modified.

## [0.2.25] — 2026-12-20

### Fixed
- **Periodic hitches and permanent freeze of water waves & decals (`FftSeaDrive.cs`, `GpuData.cs`):** Replaced raw wall-clock drift in `GpuData.TickPresent` with a `Volatile`-synchronized monotonic phase-locked loop (PLL) tracking `WaterBody.Time` smoothly across `simSpeed < 1.0` and Esc-menu pauses, added `FftSeaDrive.ShouldDeferOrResync` so the Fourier worker pauses/resyncs cleanly instead of racing ahead of a paused or slow sim clock, and added `behindStall` (`t0 - cur > 0.5`) recovery in `GpuData.SelectDrawPair` so pair rollover can never deadlock.
- **Remaining inland-lake `4 m` rocky-ridge and carved-cove shoreline cutouts (`SheetLakes.Manifest.cs`, `VoxelShorePatch.cs`):** Replaced the `refusedSpill` rim heuristic with an exact `ReachesOpenSpillway` BFS so edited rim-height shoreline cells on rim-lowered lakes stay sealed while genuine open spillways remain `0UL`; expanded steep `cls == 1` cliff-toe render-only `FineTuck` probes to per-sub-cell 3-point edge+corner sampling (`< fineLevel + 2.5`) without physics leaks; enabled `cls == 2` for edited closed-basin cells with cardinal `FineWet` seeding for 2-cell carved coves; and aligned live `VoxelShorePatch` wet-adjacent `FineTuck` threshold to `< 2.5f`.

## [0.2.24] — 2026-12-20

### Fixed
- **Inland-lake water's-edge parity (`SheetLakes.Manifest.cs`, `VoxelShorePatch.cs`):** Eliminated remaining `4 m × 4 m` shoreline cutouts on steep rocky and carved inland-lake banks by classifying fine shoreline voxels at the solved `ClosedBasin` water plane via `HeightAtLevel` (matching the main ocean), keeping `cls == 1` closed-basin shore cells and edited banks unclipped by the coarse manifest mask, allowing dry-centered `cls == 1` cells with all-submerged fine samples to set `Cross = true`, adding render-only steep cliff-toe `FineTuck` edge probes (`0.02` cell inset `< fineLevel + 0.5`), and maintaining/pruning `FineTuck` and `Cross` during live `VoxelShorePatch` edits without promoting unedited cells.

## [0.2.23] — 2026-12-20

### Fixed
- **Inland lake disappearing near the waterline (`GpuData.cs`, `GpuWater.cs`):** Added `GpuData.DiscMinHeight = 16.0` so grazing and third-person cameras approaching `D -> level+` keep `>= ~1.4–1.5 km` horizon reach instead of collapsing `rOut -> 0` / `NaN`, packed topside `-1000f` in `GpuData.FillCb` for off-body cameras above `b.Level` (zero grazing underside shading or meniscus), and added a `tileCentreR + 512 m` nearby-lake `LakeInFrustum` bypass against 60 Hz / 120 Hz camera-pan lag.
- **Phantom lower ocean inside landlocked highland craters (`SheetLakes.cs`, `SheetLakes.Manifest.cs`):** Added `KeepOpenCustomSea` connectivity filtering (seeded from `m.Ocean` + non-highland-lake border cells on both preview and full custom `/water ocean` tiles) and skipped dropped cells in `BuildOceanTile`'s fine shoreline pass, eliminating lower-elevation ocean surfaces beneath higher highland lakes while preserving flooded coastal bays and player-dug voxel canals.
- **Core-trapped distant grid buoyancy (`PlanetWater.cs`, `SheetLakes.Manifest.cs`, `WaterBody.cs`):** Added `PlanetWater.BelowBedrock` (`BedrockMargin = 500 m` below `MinimumRadius` or overhang-clamped tile seabed) across `PlanetWater.StillOn`, `SheetLakes.Still`, and `WaterBody.Sheet`, stopping buoyancy sweeps from waking or launching grids trapped inside distant planet cores while preserving sunken ships on real ocean floors and submarine caves.

## [0.2.22] — 2026-12-20

### Fixed
- **Periodic 1-frame ocean Hi-Z SSR flickering:** Updated `GpuWave4` (`BindSea`, `BindBillboards`, `PackShoreCoat`) to acquire `OpaqueDepthPyramid` and `ShoreCoatStateKey` at `prev = gen - 1`, eliminating the CPU worker-thread race between SE 1.211 `MyGBufferResolver.DoWork` (`FinalizeEnvProbes` → `DepthPyramidPass`) and concurrent `MyTransparentRendering.DoWork` (`Waters.Sea`) while keeping `SameDevice`, live-SRV, and immediate resize/unload revocation guarantees intact.
- **Inland-lake shoreline gaps & slow builds:** Enabled single-read `verifyShallowFill: true` on basin `nominal + 3` probes and deepened collapsed-cut probes (`nominal - 4` / `nominal - 3`) in `SavedVoxelTerrain.cs`; replaced the blanket dry-centered basin fine-sample drop in `SheetLakes.Manifest.cs` with `ClosedBasin` `spill`-backed open-spillway refusal plus 4-connected fine-grid BFS from wet neighbors so edited lake shorelines seal cleanly at 2 m while disconnected pits and breached spillways stay dry; restored a depth-bounded interior-only `> 250 m` lake clipmap bridge (`0 m` lift at dry banks).
- **Inland-lake zebra stripes & carved-cove wave flattening:** Replaced `v0.2.21`'s regular 21 m `sin()` grating in `BillboardWater.hlsli` with non-periodic finite-difference `HW_Noise` wind bands seamlessly overlapping `HW_ScrollNormals` (`0.08..0.48`), and wired `shoreEdgeG` / `HW_FineGroundAtEx` into `HW_TileBed` and vertex `bed`/`waterDepth` so steep carved cliffs stop zeroing out carved-cove wave detail.

## [0.2.21] — 2026-12-20

### Fixed
- **Carved cliff-edge scalloped gaps & flicker:** Added `HW_FineGroundAtEx` to tuck steep cliff coverage behind real per-pixel Z-depth (`rawE >= depthOut`) when a 2×2 fine quad straddles water and a steep rock wall while leaving gentle beaches and dry terrain untouched; damped `shoreRunup` swash oscillation on steep cliffs and tightened `HW_SoftEdge` grazing cliff contact (`edgeSpan = lerp(0.20, 0.04, cliffF)`).
- **Inland-lake hitching & per-tick GC churn:** Replaced per-tick `GpuFrame` / `GpuBody` / wave-array allocations (~22 KB/tick) with an 8-slot lock-free ring-buffered pool (race-free teardown swap + hoisted `FarBodies.Ground` delegate), and added staggered round-robin per-lake weather checks capped at 1 non-nearest `WaveSpectrum.Build` per tick.
- **Distant inland-lake quality (`200 m – 3 km`):** Restricted `> 250 m` clipmap `cover`/`tooth` lift to sea bodies (`id < 0.5`) so distant lakes no longer smear over mountain banks, disabled the sea-only `farBlue` 40–80 m depth override on inland lakes (`HW_BodyIdIn > 0.5`), and added Nyquist-safe wind-streaked cat's-paw ripples + capillary micro-roughness continuity past `120 m` (close-up unchanged).

## [0.2.20] — 2026-12-20

### Fixed
- Eliminated the `135+ s` full `500 × 500` (`16 km`) sea-tile build stall that left the `256 m` provisional preview tile stuck on screen (where the outer `64 m` `coastW` tile-edge fade made carved-cove water progressively transparent approaching the cliff):
  - Restricted sea-tile `AffectsForMode` to a tight `±80 m` radial band around `levelRadius` (eliminating `227 km` storage-cube frustum widening and inland installation false hits) and bounded basin `_outer` to planet outer radius `+ 256 m`.
  - Upgraded `Surface.ContentChunks` to `8³` (`512` voxels, 8× faster per `ReadRange` miss) × `512` slots, skipped 64-voxel downward scans on untouched shallow ocean inside `HeightAtLevel`, narrowed shallow-fill `Read` verification to cell centers in `HasCollapsedCell`, and added preview worker timing logs.

## [0.2.19] — 2026-12-20

### Fixed
- Prevented untouched shallow ocean (`< 60 m` deep, where SE 1.211 `MyPlanetShapeProvider.IntersectBoundingBoxInternal` subtracts `m_detailScale` and returns `Intersects`) from tripping collapsed-octree block gates across a `500 × 500` (`16 km`) ocean tile (`SavedVoxelTerrain.cs`), restoring fast ~1–2 s full sea tile builds so the `256 m` provisional preview tile is immediately replaced.
- Capped the procedural `CoastField` tile-edge blend (`coastW`) in `GpuShader.cs` to `min(500.0, max(1.0, tileE * 0.25))` so carved coves on `256 m` provisional preview tiles render at `100%` opacity instead of fading to `10–16%` along the old procedural shoreline.

## [0.2.18] — 2026-12-20

### Fixed
- Eliminated residual sawtooth shoreline cutouts, 90° `16³` octree-boundary seams, and shallow-seabed dots inside carved coves (`SavedVoxelTerrain.cs`, `SheetLakes.Manifest.cs`).
- Replaced the 9-voxel `max + 1` box query and `±1.5 m` deadband with exact 0-size single-voxel `[p, p]` `MyOctreeStorage.Intersect` probes matching SE 1.211's inclusive `IsInsideInclusiveEnd` contract and `ContainmentType.Intersects` return for collapsed uniform-255 solid fills.
- Added `3 × 3` sub-cell probing in `AffectsCell`, center+corner `HasCollapsedRegion` tile/block gates, and fine sampling for edited steep-cliff cells (`>= 16 m`) within 2 cells of water.

## [0.2.17] — 2026-12-20

### Fixed
- **Jagged 2 m / 4 m dry cutouts along carved cliff shorelines (`SavedVoxelTerrain.cs`, `Surface.cs`, `SheetLakes.cs`, `SheetLakes.Manifest.cs`):** Switched fixed-level sea sampling (`BuildOceanTile` and non-basin `BuildBodyTile`) to `HeightAtLevel` classifying LOD-0 voxel content directly at the sea plane (open air descends to seabed, solid rock ascends to rock top — immune to cliff overhangs and procedural-vs-voxel cliff offsets), added `storage.Intersect(ref box, true)` fallback to detect Keen's collapsed uniform-`0` / uniform-`255` octree blocks where `IsRangeModified` returns `false`, and preserved connected edited steep-cliff fine shore cells in `BuildOceanTile` / `FineCandidates` while keeping isolated inland pits dry.

### Verification
- `0` errors across Pulsar & Torch x64 Release builds; `Wave15Check --v0216` **17/17 PASS** (including overhang, carved cliff ribbon, collapsed uniform-`0` carved block, isolated pit, underground cave, floating platform, and `0 B` warm-path alloc checks); `OpticsCheck` **133/133 PASS**; `LookPassCheck` **69/69 PASS**; `PUL-73` clean (`WaterCore/obj` absent).

## [0.2.16] — 2026-12-20

### Added
- **Saved `.vx2` Voxel-Edit Terrain Overlay (`SavedVoxelTerrain.cs`, `SheetLakes.Manifest.cs`, `Surface.cs`):** Manifest lakes and sea tiles query Keen's `IsRangeModified` on pinned planet storage to prune untouched terrain at zero voxel-read cost, then batch LOD-0 `ReadRange` reads over modified ranges to update coarse & fine ground heights before `ClosedBasin` rim solving and wet-mask publication.
- **Off-Thread `ManifestTileWorker` (`ManifestTileWorker.cs`, `SheetLakes.cs`, `SheetLakes.Manifest.cs`):** Moves provisional sea and manifest lake tile construction off Thread 1 onto a dedicated background worker with `_sessionGen` cancellation and bounded `Stop()` teardown, keeping Thread-1 sim speed responsive during session load and reloads.

### Changed
- Reduced steady-state `TidewrightPlugin.Update` managed allocations via pooled/zero-alloc Hydro sample conversion (`HydroLink.FromHydro`), warm voxel-overlay reuse, and unchanged-refresh no-ops (`0 B` across 2,048 calls).
- Tightened `ClosedBasin` flood threshold (`L.Ground[j] < level - 0.02f && spill[j] >= level - 0.02f`) so millimetre-scale curved-sphere voxel quantization along a breached spillway cannot leak water onto the carved hillside, and switched `VoxelShorePatch` to read its cloned `Ground` array.

### Fixed
- **Floating water sheets over older `.vx2` voxel edits:** Manifest lakes now re-solve rim spill levels and recede cleanly off carved hillsides/breached basins on load.
- **Low sim speed (`~0.52`) on session restart/reload:** Eliminated 25–87 ms sequential Thread-1 manifest-lake build stalls and reduced steady-state GC pressure.

### Verification
- `0` errors across Pulsar & Torch x64 Release builds; `OpticsCheck`, `LookPassCheck`, `Wave15Check --v0216` (9/9), and `Wave15Warp` (10/10 FXC + WARP) PASS; `PUL-73` clean (`WaterCore/obj` absent).

## [0.2.15] — 2026-12-20

### Added
- Persistent 4 MiB coast-field cache under `%AppData%\SpaceEngineers\HopelessWater\coast_cache\`. The cache checks terrain, sea level, format, and payload; missing, stale, or corrupt entries are rebuilt. The cache retains up to 24 entries during normal operation.

### Changed
- Two-cascade water-surface map baking now runs on a single background worker with latest-wins scheduling and double-buffered publication. Session changes discard stale work; standalone RenderBus keys are unchanged.

### Fixed
- Hydro-only water frames retain their planet identity for companion map sampling and feed the shared wake field when wakes are enabled.

### Verification
- The offline regression runner covers bit-exact warm coast loads, cache rejection, worker parity, and stale-session rejection. PluginHub in-game validation is separate from offline verification.

## [0.2.14] — 2026-12-18

### Changed
- Thruster plumes disperse faster and overlapping downwash swirls around crater rims.

### Fixed
- Thruster and hull-entry drops launch above the foam capture band. Re-entering spray retires instead of freezing into foam discs across the surface and Snell’s window.

## [0.2.13] — 2026-12-17

### Added
- Live voxel-conforming shores, 2 m fine detail on ice and filled lakes, a still-lake calm/breeze cycle, and `/water wind`.

### Changed
- Extended sapphire and coastal shading across water types: rough Fresnel, four-mip sky reflections, refracted seabed caustics, backlit crests, cellular foam and swash, 60 m Hi-Z reflections, bow spray and open-water thruster spray. `/water surf on` enables the optional open-ocean near-shore solver.

### Fixed
- Inland `/water ocean <ratio>` overrides draw a full ocean. Drowned lakes no longer render secondary sky reflections underwater. Shore foam no longer makes a secondary shelf ring; foam and lace advect, and hover outwash fades instead of leaving static circles.

## [0.2.10] — 2026-12-16

### Added
- Standalone Pulsar and Torch hosts, PluginHub source loading via `LoadAssets(string folder)`, embedded assets and RenderBus, and release packaging.
- Included the 35-delegate WaterModAPI, vanilla tank ballast, Workshop water rules, collector ice, hull and character crush depth, open-helmet breath hold, parachutes, floating items, death backpacks, respawn placement, underwater fire suppression, settings UI, buoyancy tools, and hull-groan audio.

### Changed
- Recalibrated open and coastal surface colour to sapphire and blue-led turquoise without changing river, humic, eutrophic, methane, or bloom optics.

### Fixed
- 60 Hz pre-drag impact detection catches fast grid entry while preserving gentle splashdowns. Serious impacts damage exposed blocks, throw a plume, and are counted in `/water gameplay`.
