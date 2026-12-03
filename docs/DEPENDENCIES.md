# Dependency sources and policy

The installer reads `packaging/dependencies.lock.json` (`SchemaVersion: 1`). For each dependency it accepts only the pinned HTTPS URL and SHA-256. A matching hash confirms the downloaded bytes. It does not confirm legal permission or compatibility. `Files` maps each archive member explicitly to a path relative to the game folder. The release ZIP contains none of these runtime downloads.

Setup's optional Neural Rendering (NR) download is now RHI's community NR 310.9.16 build for RTX 20 to 50 series GPUs. It is not bundled in the release ZIP, and its Big Walk rendering is unverified. Offline installs can import the same hash-verified DLL instead. See [local import](FRAME-GENERATION.md#nr-310916-local-import) and [provenance](licenses/RHI-Neural-Rendering-NOTICE.md).

## Core downloads

| ID | Version / source | SHA-256 |
| --- | --- | --- |
| `bepinex` | BepInEx Unity IL2CPP Windows x64, 6.0.0-be.755+3fab71a; official build service | `3616D6A67F5F595973EC4AA7BD7EDAF7F799D5BB9926F7146A6DCC7B4ABF478F` |
| `nvngx_dlss` | NVIDIA official SDK 310.9.16; immutable commit `9981c6350dc58c0ce21f024fd65e31e851c31689` | `D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E` |

The [lock file](../packaging/dependencies.lock.json) has the exact download URLs and the source and licence links. The SR file reports version `310,9,16,0`. When the lock was updated on 2026-12-03, Windows signature verification reported a valid NVIDIA Corporation signature. It is the same file that Streamline 2.14.16 ships as `bin/x64/nvngx_dlss.dll`. The previous pin was SDK 310.9.1 (commit `374959484e79a640feaba44c93ac8cfb0a03f5b5`, SHA-256 `3975567B8943C53ACCE397F2B72380092F84F162D00B0D2C7D08A1025C563983`), and the in-game results in these docs were recorded with that version. The 227 explicit BepInEx file mappings come from inspecting the downloaded archive.

## Optional FG and NR

Setup's optional upscaler/FG checkbox downloads:

- the pinned OptiScaler proxy
- production Streamline/FG files
- AMD FidelityFX loader and FG
- Intel XeSS SR/FG and XeLL runtimes

The direct core install stays DLSS-only. A fresh optional configuration leaves FG and NR off, selects DLSS as the initial renderer and lets Home provide model-preset requests. Version 0.7 adds saved Home FG/NR profiles. [The FG / NR guide](FRAME-GENERATION.md) has the individual RTX 4090 observations and performance limits. Those observations do not validate every backend combination or a fresh loader bootstrap.

In 0.6, the official NVIDIA optional FG set produced generated-frame presents in-world on the tested setup. FSR 3.1 initialised, sustained reconstruction and was visually confirmed. Setup supplies the NR forwarder from the pinned OptiScaler archive. The separate NR option can also download a model from RHI's community mirror; see below. If another injector stack conflicts, you may need to remove it before this install can proceed.

The known prototype used Skynizz OptiScaler-DLSS5 v1.2.1, Streamline 2.14.16, FG 310.9.16 and an NR 310.8.SF-v2 model. These version numbers identify that experiment. They are not a recommendation to download arbitrary copies. When the lock was first prepared, the public NVIDIA Streamline release was 2.14.1 and the official public DLSS SDK was 310.9.1. The lock now pins the official Streamline 2.14.16 and DLSS SDK 310.9.16 releases. These have the same version numbers as the experiment, but the cached prototype files were never compared byte for byte with these downloads.

Skynizz's [official v1.3.0 release](https://github.com/Skynizz/optiscaler-dlss5/releases/tag/v1.3.0) provides its own binary and source archives and checksums. Its binary ZIP SHA-256 is `2F0EE88AC00848602C1422DB19C29B3C992D3E0039675AA900A3CDE9CF05DD8A`, which matches the release's own `.sha256` file. The contained `OptiScaler.dll` SHA-256 is `90B813108F8AEA5A0A9335C6B0CD6A8927BDCE438D512C07435F2071209045E9`. The NR forwarder `nvngx.dll_dlssnr.dll` SHA-256 is `903D1B39889DDB4893A45825783D1B5D79387BA0645872D7DBE6938E9B37B9EC`. The 1.3.0 `OptiScaler.dll` reports the same file version (`10.0.0.1`) and product-version string as 1.2.1, so only its hash identifies the release. Upstream explicitly excludes NVIDIA's NR model. The previous pin was v1.2.1: ZIP `0D5B24887EA2C622754DA68EFC76EF55AE42B5D3BE350A8D43CAFBABB6747EC6`, `OptiScaler.dll` `AD143C5BD6E5FAB4D1ABD8B048C424E9DDCEABF1A864E0E0695C01A0DC82B4C9`.

The separate `nr` feature uses [RankFTW/RHI's NR 310.9.16 archive](https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.9.16), `nvngx_dlssnr_310.9.16.zip` (192,378,839 bytes). Selecting `nr` also selects the bridge's `fg` dependencies. Selecting `fg` does not select NR. The archive SHA-256 is `DBEB1F2790B5C621887DB99B1A56AC8BD5CB35207E8C074CBB806710F7460CAB`. Its only member, `nvngx_dlssnr.dll` (file version 310.9.16.0, 276,162,560 bytes), maps to `OptiScaler/nvngx_dlssnr.dll`, SHA-256 `CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED`. It is an unsigned, community-modified build with GPU code for RTX 20, 30, 40 and 50 series GPUs. Neither its archive nor the RHI runtime repository has a licence. It has not been tested in Big Walk. [The accompanying notice](licenses/RHI-Neural-Rendering-NOTICE.md) records that distinction and does not claim vendor authorisation. Runtime and model binaries are not in this project's release ZIP.

RHI also hosts NVIDIA's original signed 310.9.16 DLL (release `dlssnr-310.9.16-nvidia`). It only contains GPU code for RTX 50 series GPUs, so the lock does not use it. The local-import option accepts only the same `CDFA6C…` DLL, for offline installs. Setup 0.7.0 to 0.8.5 pinned RHI's SF-v2 310.8 archive instead (SHA-256 `1DA35941894994EB087E017577829E492454E9BAE3A6A9397027069CEB74955C`, model `6EB209E764F39872625DEBD6ABAF45E2BB6322F6F270F781F70C059AE30B3927`), the model previously tested in Big Walk. Install/Repair upgrades an installer-owned SF-v2 model to the current pin; edited or unowned files are not overwritten.

RHI's [pinned catalogue](https://github.com/RankFTW/RHI/blob/5a14aa121cbb621020faf1941817ce6803767fd5/dlss_manifest.json) uses its maintainer's mirrors for NVIDIA versions. Big Beautiful Walk keeps its pinned official NVIDIA SR/Streamline URLs and the upstream OptiScaler archive. It uses RHI's endpoint only for the separate NR option. It does not copy RHI code or move automatically to an untested latest version. Updates need a new lock and new verification. Existing files and settings are kept. **F10** opens the supplied bridge's menu.

## Updating a lock

1. Retrieve the exact upstream version. Pin immutable commits where available.
2. Compute its SHA-256.
3. Inspect the archive member paths and licences.
4. Test installation and removal in a disposable fixture.
5. Test rendering in the real game.

The 2026-12-03 update (DLSS SR 310.9.16, Streamline 2.14.16, OptiScaler-DLSS5 1.3.0, AMD FSR SDK 2.4.0) completed steps 1 to 4. Every changed URL, hash and archive mapping was checked against the downloaded bytes. `tests/Dependencies.Tests.ps1` then installed, repaired and removed the `fg` and `nr` selections in a disposable fixture. All archive member paths were unchanged. The NR pin moved from RHI's SF-v2 310.8 archive to its community NR 310.9.16 build on the same update. Its archive and member hashes were checked against the downloaded bytes on 2026-12-04. Step 5 has not been done: none of these new pins has been tested in game.

A new hash or a passing fixture test does not prove real-game compatibility. Do not substitute cached user files, game assets or unlicensed models for a verified upstream download.

## Additional upscaler sources

The optional bridge's XeSS dependency (`xess` in the lock) is Intel SDK 3.0.2. This is exactly the submodule commit that OptiScaler 1.3.0 references, unchanged from 1.2.1: `8fe81bdbbaf00b3c1b733fd0d830c333dc84e6f0`. Its [official release ZIP](https://github.com/intel/xess/releases/download/v3.0.2/XeSS_SDK_3.0.2.zip) has SHA-256 `88B8A373F30E33F3558A77A93E634F11B8132FC3047EA1A8EDEEAD32B8471990`. The required SR binary is `bin/libxess.dll`, mapped to `OptiScaler/libxess.dll`, with SHA-256 `251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7`. The SR DLL in SDK 3.0.2 reports version 2.0.2.68, so do not swap one version label for the other. A valid Intel signature was found when the lock was prepared. Include the SDK's `LICENSE.txt` and `third-party-programs.txt` with any installation.

The same archive provides `bin/libxess_fg.dll` (1.3.1.78) and `bin/libxell.dll` (1.3.2.10), both mapped into `OptiScaler/`. AMD FG uses the signed `amd_fidelityfx_framegeneration_dx12.dll` from the SDK commit below (file version 4.0.2.4555, SHA-256 `E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6`), with its loader. The previous pin was 4.0.1.2740 from FSR SDK 2.3.0. The optional lock also downloads AMD's licence and third-party notice. This FG runtime is separate from the AMD upscaler DLL and does not enable FSR 4 on unsupported hardware.

Setup also installs this project's `LICENSE`, `NOTICE`, full `THIRD_PARTY_NOTICES.md`, `docs/LICENSING.md`, `docs/RELEASE-CHECKLIST.md`, `docs/UPSCALERS.md` and the `docs/licenses` collection under `BepInEx/BigWalkDLSS/notices`. If another mod still needs the shared BepInEx loader after this mod is removed, the notices stay.

OptiScaler statically includes FSR 3.1.2's native DX11 implementation. The FSR API bridge is separate. The [official AMD SDK commit](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/tree/7539ae8b6568ad29ed78a753404351daf3b5cca7) ("AMD FSR SDK 2.4.0") contains `Kits/FidelityFX/signedbin/amd_fidelityfx_loader_dx12.dll` (file version 2.3.0.4555, SHA-256 `E2191D3C0828BE45EB8AFFD4E3EC0378F2293ADC345B772A7170EDCF3B021ECB`) and `amd_fidelityfx_upscaler_dx12.dll` (4.1.2.4555, SHA-256 `AAD4FCCCCB29084A655F9A4F9F613BD22C8C03FB4A0F8840148CC6543B4CCACE`). Both signatures were valid when the lock was updated on 2026-12-03. The signedbin paths are the same as in SDK 2.3.0; 2.4.0 adds Vulkan variants that Setup does not use. OptiScaler 1.3.0 still references the older [SDK 2.3.0 submodule](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/tree/60f4ea81909200d8542eca14dccb2628b763a9a3), so the pinned 2.4.0 runtime is newer than the one the bridge was built against. FSR 4 is not supported on the tested RTX 4090. The optional bridge downloads the loader (`amd_fsr_loader` in the lock). The upscaler DLL is a researched candidate only: Setup does not download it, and it is not claimed to work. The shipped dependency lock is the authoritative list of what Setup downloads.
