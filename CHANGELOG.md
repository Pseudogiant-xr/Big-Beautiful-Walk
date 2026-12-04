# Changelog

## 0.8.8 — alpha

### Added

- **Shadows → Near shadow tiles** draws the two nearest sun-shadow cascades on smaller tiles inside the same atlas: 8K / 8K / 8K / 8K (the previous layout), 4K / 4K / 8K / 8K (the new default) or 2K / 4K / 8K / 8K. Shadow distance, cascade splits, atlas size and culling are unchanged; each smaller tile is snapped to its own texel grid, as the engine does for the stock tile. Each size is a cap, so atlases below 16384 only shrink tiles that exceed it. The default is provisional until near-shadow sharpness has been judged by eye.
- **Shadows → Lamp shadows follow time of day** (on by default). URP uses one shadow distance for the sun and every lamp, so at Extreme every lamp within 2 km drew its own shadow maps, vegetation included, even in daylight. Lamps now cast shadows within the game's own highest-preset range (100 m, read from the game's quality assets) while the sun is up. After sunset the range grows smoothly to **Night lamp-shadow range** (default: the main shadow distance), reached at **Night range sun angle** (default −4°). Lamps beyond the range fade out over a band, and lit lamps regain their shadows gradually, nearest first. Switching the option off restores the previous behaviour, and the lamps' own values are put back when the feature stops.

### Verified in game (one PC, Extreme, 16384 atlas)

- Forest view at a 5° sun: frame time 42.2 ms with the previous behaviour, 17–19 ms with both changes (render thread 29.6 ms to 3.6–3.9 ms). Near tiles alone: 21.9 ms; lamp range alone: 38.9 ms.
- Lamps inside 100 m keep their own shadow type and strength by day. Lamps beyond the range are off. Approaching a lamp cluster restores its shadows. At night every lit lamp within 2 km casts its shadow; most of the 576 tracked lamps are switched off by the game at any time (30–50 were lit in the tested area).
- The game's light-quality changes did not rewrite lamp shadow values. Turning the option off restored every lamp.
- At night Enviro's moon uses the same directional light as the sun. Turning main-light shadows off at night made no measurable difference in the tested view (8.09 ms against 8.24 ms).
- The engine places each cascade's origin on the stock tile's texel grid (within 0.03 texel over 10,000 samples), which the smaller tiles' re-snapping relies on.
- The lamp search and sweep are spread across frames: about 0.6 ms in the largest frame for the search (every 30 s) and up to about 1.5 ms per frame for the sweep.

### Not verified

- Whether the softer near shadows are acceptable. Screenshots at 8K, 4K and 2K show shadows in the same places (differences within the repeat noise of moving foliage), and dappled leaf shadows a few metres away are visibly softer at 4K and 2K. Whether edges crawl while walking has not been judged.
- How the lamp fade looks up close and at 2 km. The fade was checked from logged values only.
- Other GPUs, atlas sizes, graphics presets, moon phases, weather and multiplayer sessions with other players.

## 0.8.7 — alpha

### Changed

- The optional Neural Rendering download is now RHI's community NR 310.9.16 build for RTX 20, 30, 40 and 50 series GPUs, the same DLL that 0.8.1 to 0.8.5 could only import. NVIDIA's signed 310.9.16 release contains GPU code for RTX 50 series only, so it is not used. Repair upgrades an SF-v2 model that Setup installed, and downloads a missing imported model again. The separate NR pack is no longer needed; local import stays for offline installs. Big Walk rendering with 310.9.16 is not yet verified.
- Update the pinned runtimes to DLSS SR 310.9.16, Streamline 2.14.16 (FG 310.9.16), OptiScaler-DLSS5 1.3.0 and AMD FSR SDK 2.4.0. Downloads and installer hash checks pass; in-game checks are pending.
- The native DLLs are built with Visual Studio 2026. Install or repair the latest Visual C++ x64 runtime if the plugin reports that a native DLL could not load.

### Fixed

- Setup deletes its transaction backups once an install, repair or uninstall finishes, and removes ones left by earlier versions. Before, uninstall could leave hundreds of MB in `.big-beautiful-walk`.
- Setup runs from OneDrive-synced folders such as Desktop and Documents.
- The plugin accepts a Steam library behind a junction or mounted folder, as Setup already did. On AMD/Intel it no longer calls a correct OptiScaler `version.dll` unrecognised there.
- A failing menu, profile save, performance capture or plant-shadow update no longer stops upscaling. Each part logs its own error and is switched off for the session only if it keeps failing. A read-only profile shows a notice; changes still apply for the session.
- Changing the far clip no longer silently restarts a stopped upscaler.
- The native plugin recovers by itself after the graphics device is lost or replaced, for example after a driver reset, once Unity provides a working device, up to three times per session. It logs the reason the device was lost.
- `native.log` is kept from one launch to the next as `native.log.old`, starts with a session header, and no longer gains a line every frame while F9 bypasses reconstruction.
- Proton: uninstalling and then installing again works after the game has been played. Kept settings and the shared loader are recorded and reused.

### Added — experimental Proton installer

- Add a separate Python/Steam Proton installer for the existing Windows payload, with explicit NVIDIA DLSS and AMD/Intel FSR 3.1/XeSS paths. It verifies pinned downloads and release checksums, refuses conflicting files, and records ownership before publishing files for interrupted-install recovery.
- Preserve reused files, edited configurations and other plugins' shared loader during removal. Keep Linux and Windows installer ownership separate; no native Linux renderer or tested Proton rendering is claimed.
- Leave Frame Generation and Neural Rendering out of this initial Linux installation. Add Linux filesystem/recovery checks and a CachyOS testing guide; existing managed/native rendering binaries are unchanged.

## 0.8.5 — alpha

- Add a manual 30-second performance capture on Overview. It records game-frame timings, available native counters, sun/view context and requested settings without changing graphics quality; unsupported GPU counters stay blank.
- Add a separate, off-by-default startup request for supported grass/shrub prefab casters. It changes only disabled mesh-renderer flags before Flora registration, keeps existing caster modes and ranges, and restores owned flags on shutdown. Native visible results remain unverified.
- Clarify that experimental shadow culling applies live and stock may already be On. Comparing Enabled/Disabled requires keeping the row’s override enabled.
- Document the main-light shadow investigation and same-view capture workflow. No atlas, range, cascade or LOD reduction is applied to Extreme; no measured dawn/dusk performance fix is claimed.

## 0.8.4 — alpha

- Bypass Unity 6's generated `LoadImage` span wrapper, which failed with `MissingMethodException` for both artwork files. Pass pinned PNG bytes to the generated injected decoder binding instead.
- Log successful image loads and dimensions as well as failures. Keep embedded images, caching, cleanup and uniform scaling.
- Exercise the reported missing-method failure in the artwork harness, and add a CPU-only JIT check against locally generated Unity interop assemblies. Actual in-game acceptance remains unverified.

## 0.8.3 — alpha

- Bundle the serpent border and landscape in the mod DLL so Home does not depend on separately installed PNG files. Report failed image decoding and retain the plain fallback.
- Replace the unconditional FSR 4 notice with a neutral introduction. Keep selected-provider help current, identify the running provider for live quality changes, and keep unavailable-tool help in the read-only guide.
- Give each DLSS model preset, frame-generation provider, NR style and NR model preset its own explanation. Show AMD/Intel requirements on their own FG choices, and distinguish NR model intensity from the final blend.
- Clarify experimental shadow culling and shadow-atlas requests. Show the mod version on Home.

## 0.8.2 — alpha

- Add short, plain-English explanations of graphics settings, upscaling, frame generation and AI lighting, including picture/performance trade-offs.
- Add a read-only tool guide that explains unavailable upscalers and their requirements without selecting or enabling them.
- Refresh Home and Setup with a landscape-inspired earth-and-ochre palette, clearer selected tabs and grouped settings. In-game text is larger and the panel scales to the available screen size.
- Add original generated dot-and-line landscape artwork to Home and Setup headers, with the source prompt included.
- Frame both windows with an original generated dot-art serpent border. The thicker border uses uniform scaling to keep circles round and artwork clear of the controls; source prompts are included.
- Add a default-off experimental shadow-culling option that preserves shadow range and resolution; it is not yet a verified dawn/dusk performance fix.
- Add visible descriptions of installer extras and hover explanations for installation, removal and file checks.

## 0.8.1 — alpha

### Added

- Import the NR 310.9.16 compatibility DLL through Setup's file picker or `-NeuralModelPath`. The exact OpenNR reference hash is checked before installation; the runtime is never bundled. The existing SF-v2 download remains available.
- Home names NR preset A (Standard) and preset B (Lightweight FP8) for 310.9.16. Auto keeps the runtime's default; existing settings are preserved.
- Repair retains an owned imported model without downloading or downgrading it. A missing imported model requires selecting its DLL again. Installer checks cover upgrades, repair, removal, invalid hashes and ownership conflicts. Big Walk rendering and performance with 310.9.16 are not yet verified.

## 0.8.0 — alpha

### Added

- Experimental AMD and Intel GPU support. A separate native plugin with no NVIDIA SDK code hands frames to OptiScaler, so FSR 3.1 or XeSS upscales and AMD or Intel frame generation can run. Setup detects the GPU, installs the bridge automatically and skips NVIDIA-only downloads. Home greys out DLSS, its model presets, NVIDIA frame generation and Neural Rendering on these GPUs. Not yet tested on AMD or Intel hardware.
- The real GPU vendor is read from Windows, so OptiScaler's GPU spoofing can no longer unlock NVIDIA-only options. Spoofing is turned off in the shipped OptiScaler settings.

### Fixed

- A single post-processing error no longer switches the game's post effects off permanently.
- Setup accepts a Steam library behind a junction, allows slow downloads to finish, and returns failures correctly from `Setup.cmd`.
- `Setup.cmd` and `Setup.exe` work when started from a PowerShell 7 terminal.

## 0.7.0 — alpha

### Added

- Home profiles for NVIDIA, AMD and Intel frame generation. Each checks its dependencies and shows its status at startup and for the next launch.
- Neural Rendering settings and the forwarder that connects them. No proprietary Neural Rendering model is included.
- Optional download of the Neural Rendering model from the RHI community mirror, pinned to the exact SF-v2 model tested in Big Walk. It is separate from the release ZIP and off by default.
- The optional bridge now installs pinned AMD FG and Intel FG / XeLL runtimes.
- Setup.exe, a small graphical launcher that opens the installer without a terminal window. Setup.cmd stays for console diagnostics and command-line use.
- An in-game credits page. The full attribution and licence collection is now installed with the mod.
- Notices for Detours and nlohmann JSON, specific attribution for Anti-Lag 2 and LatencyFleX, and the correct feature name for NVIDIA Reflex Low Latency.
- Documentation for first-launch checks, the Visual C++ prerequisite and recovering from a failed startup. Setup now links to the feature guide and the licences.

### Changed

- Provider settings are saved together in one INI edit that keeps every other setting and backs up the previous file.
- Original project code is now licensed under Apache 2.0. Unity and vendor-specific terms still apply to their parts, and the earlier MIT permissions still stand.
- Vegetation material values are now restored at the point where the override is written, instead of being guessed back from the quality table. Later changes made by the game are kept.
- The default Install / Repair also repairs optional bridge components that were installed before, without touching edited settings.

### Fixed

- The background installer now loads PowerShell's built-in modules explicitly, so a freshly started GUI worker can hash files and read JSON without relying on module autoloading.

### Testing

Tested on one RTX 4090:

- NVIDIA FG and Neural Rendering with the Default style were checked in-world and looked right.
- AMD FG worked, with worse results.
- Intel FG produced interpolated frames but lowered the measured frame rate.
- Cycling presets, distant tree shadows on Extreme, and nearby foliage returning to normal on Game defaults all worked after the vegetation fixes.
- The final build generated BepInEx interop files from a fresh install and launched again cleanly. The picture and the Home and F10 menus worked in-world, and Setup.exe opened without an empty terminal window.

Other hardware has not been tested. Component licence terms are in `docs/LICENSING.md`.

## 0.6.0 — public alpha candidate

- Renamed the project Big Beautiful Walk and added an Overview tab with DLSS status and graphics presets.
- A first install keeps the game's own graphics settings. Shadow and LOD presets apply only when you select them.
- Added a Windows setup window with Steam discovery, verified dependency downloads, diagnostics, and removal that only touches files Setup installed.
- Editable profiles and BepInEx files shared with other mods are kept.
- Renderer changes are disabled on untested game builds, unsupported graphics APIs and XR.
- Diagnostic screenshots and pixel readbacks are off by default.
- Kept the native DLSS reconstruction, stock post effects, vegetation controls and the experimental 16K atlas option.

Tested on one RTX 4090 system. The documentation covers the optional FG / NR integration and third-party licence obligations.
