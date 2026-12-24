# Credits & Attribution

## Creators

**Tidewright** was jointly created by **Revale** & **ToothlessOneX**, encompassing:

- Core planetary ocean, manifest lake, and flowing river (`Hydro`) simulation architecture
- GPU Fourier wave spectrum, shoreline masking, and orbital coastline rendering pipeline
- Volumetric HDR underwater optics, god rays, chromatic caustics, and wave-distorted Snell's window refraction
- Underwater XAudio2 audio filtering & visual effects systems
- Physical hull buoyancy, displacement physics, and vanilla O2/H2 tank submarine ballast
- Full `WaterModAPI` v22 (`50271`) compatibility, survival gameplay suite, native Pulsar settings UI, and shipbuilder helpers
- `RevRenderBus` multi-plugin shader composition (`DependencyIds`) and Torch dedicated-server multiplayer synchronization

## API & Compatibility Acknowledgments

- **Jakaria** — Author of the original Space Engineers *Water Mod* (`2200451495`) whose `WaterModAPI` v22 channel (`50271`) and `Data/WaterConfig.xml` schema Tidewright implements for Workshop mod interoperability.

## Embedded Texture Licenses

- `WaterCore/assets/embedded/water/HopelessWorlds.assets.WaterDetailAtlas-LICENSE.txt` — MIT license notice (Copyright (c) 2020 Ludwig Pethrus Engström) for the embedded water detail atlas texture.
- `RevaleFoam.dds`, `Surf.dds`, `Methane.dds` — Original/procedural textures authored by Revale & ToothlessOneX, released under MIT with this repository.

## Embedded Audio Licenses (24/24 Verified CC0 1.0 Public Domain)

All 24 embedded runtime audio clips under `WaterCore/assets/embedded/hydro/` (`HopelessHydro.audio.*.pcm`) and `WaterCore/assets/embedded/water/` (`Revale.WaterAudio.*.pcm`) are headerless 24 kHz, 16-bit signed little-endian mono PCM clips derived exclusively from verified **CC0 1.0 Universal (Public Domain)** Freesound recordings (`https://creativecommons.org/publicdomain/zero/1.0/`):

| Hydro File (`WaterCore/assets/embedded/hydro/`) | Water File (`WaterCore/assets/embedded/water/`) | Size (B) | SHA-256 Prefix | Author & Source URL | License |
|---|---|---:|---|---|---|
| `HopelessHydro.audio.ocean.pcm` | `Revale.WaterAudio.ocean.pcm` | 1,344,000 | `AC4F82563D532DBB` | `craiggroshek` (*Seawash (calm)*) — https://freesound.org/people/craiggroshek/sounds/176617/ | CC0 1.0 |
| `HopelessHydro.audio.shore.pcm` | `Revale.WaterAudio.shore.pcm` | 1,056,000 | `D3F03FD3A7DB488E` | `davidgtr1` (*Ocean Waves Lapping Waves Sound.wav*) — https://freesound.org/people/davidgtr1/sounds/581488/ | CC0 1.0 |
| `HopelessHydro.audio.skim.pcm` | `Revale.WaterAudio.skim.pcm` | 288,000 | `7A5B026B85698CE2` | `davidgtr1` (*Ocean Waves Lapping Waves Sound.wav*) — https://freesound.org/people/davidgtr1/sounds/581488/ | CC0 1.0 |
| `HopelessHydro.audio.underwater.pcm` | `Revale.WaterAudio.underwater.pcm` | 1,536,000 | `9B2767D3D7095B6F` | `Fission9` (*Underwater Ambience*, 32.0 s crossfaded loop) — https://freesound.org/people/Fission9/sounds/504641/ | CC0 1.0 |
| `HopelessHydro.audio.entry0.pcm` | `Revale.WaterAudio.entry0.pcm` | 124,800 | `AD0CACDF142063CF` | `genel` (*Body hitting water / `splash_2.wav`*, 2.60 s) — https://freesound.org/people/genel/sounds/482952/ | CC0 1.0 |
| `HopelessHydro.audio.entry1.pcm` | `Revale.WaterAudio.entry1.pcm` | 124,800 | `CF85C7ACD0006A01` | `genel` (*Body hitting water / `splash_2.wav`*, +4.5% varispeed) — https://freesound.org/people/genel/sounds/482952/ | CC0 1.0 |
| `HopelessHydro.audio.splash0.pcm` | `Revale.WaterAudio.splash0.pcm` | 67,200 | `7B7F77021D69161F` | `speedygonzo` (*Water splash.wav*) — https://freesound.org/people/speedygonzo/sounds/235725/ | CC0 1.0 |
| `HopelessHydro.audio.splash1.pcm` | `Revale.WaterAudio.splash1.pcm` | 67,200 | `3934F2A7606E99E0` | `speedygonzo` (*Water splash.wav*) — https://freesound.org/people/speedygonzo/sounds/235725/ | CC0 1.0 |
| `HopelessHydro.audio.steps0.pcm` | `Revale.WaterAudio.steps0.pcm` | 38,400 | `85032B6C12591F18` | `ryansitz` (*Wading in Shallow Water.wav*) — https://freesound.org/people/ryansitz/sounds/342932/ | CC0 1.0 |
| `HopelessHydro.audio.steps1.pcm` | `Revale.WaterAudio.steps1.pcm` | 38,400 | `C5CE93F13DDCDC91` | `ryansitz` (*Wading in Shallow Water.wav*) — https://freesound.org/people/ryansitz/sounds/342932/ | CC0 1.0 |
| `HopelessHydro.audio.steps2.pcm` | `Revale.WaterAudio.steps2.pcm` | 38,400 | `AD385CF22E2109D2` | `ryansitz` (*Wading in Shallow Water.wav*) — https://freesound.org/people/ryansitz/sounds/342932/ | CC0 1.0 |
| `HopelessHydro.audio.steps3.pcm` | `Revale.WaterAudio.steps3.pcm` | 38,400 | `4B7A9EB3326789BA` | `ryansitz` (*Wading in Shallow Water.wav*) — https://freesound.org/people/ryansitz/sounds/342932/ | CC0 1.0 |
