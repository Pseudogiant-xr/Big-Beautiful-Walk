# Community Neural Rendering runtime

## NR 310.9.16 download

Setup's separate **Download AI lighting model** option downloads RHI's community NR 310.9.16 build from [RankFTW's RHI runtime mirror](https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.9.16). The release is titled "DLSS NR 310.9.16" and was published on 2026-10-26 (UTC). This is an unsigned, community-modified build, not an official NVIDIA SDK download. Credit goes to RankFTW / ReShade HDR Installer (RHI) for hosting and the version catalogue. This project does not incorporate any RHI implementation code.

The downloaded archive and model are not in Big Beautiful Walk's repository or release ZIP. The download is optional and hash-pinned, and it leaves NR disabled at first. The core install and the upscaler/FG option do not select it. Existing files and settings keep the installer's usual ownership and conflict protections.

| Item | Recorded identity |
| --- | --- |
| Release | [`dlssnr-310.9.16`](https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.9.16), "DLSS NR 310.9.16" |
| Archive | `nvngx_dlssnr_310.9.16.zip`, 192,378,839 bytes |
| Archive SHA-256 | `DBEB1F2790B5C621887DB99B1A56AC8BD5CB35207E8C074CBB806710F7460CAB` |
| Sole member | `nvngx_dlssnr.dll`, 276,162,560 bytes |
| Model SHA-256 | `CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED` |
| File version | `310.9.16.0` |
| GPU code | CUDA code for sm_75, sm_86, sm_89 and sm_120 (RTX 20, 30, 40 and 50 series) |
| Windows signature check | `NotSigned` |
| Upstream licence | None. The archive has no licence or notice file, and the RHI runtime repository declares no licence. |
| Test status | Passed installer hash checks. Rendering and performance in Big Walk are not yet verified. |

The DLL is byte-identical to the compatibility build documented as reference output by [OpenNR at 57ca170](https://github.com/clshortfuse/openNR/tree/57ca170cb836f549f0e64544f282d535666b0f7d). Setup 0.8.1 to 0.8.5 accepted these bytes only through local import. OpenNR's source licence does not relicense the vendor runtime or model assets.

RHI also hosts NVIDIA's original signed 310.9.16 DLL as release [`dlssnr-310.9.16-nvidia`](https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.9.16-nvidia) (DLL SHA-256 `2BC19BC0…789F`). That DLL contains GPU code for sm_120 only, which means RTX 50 series GPUs. The project deliberately does not use it, because it would not run NR on RTX 20, 30 or 40 series GPUs.

NVIDIA and other rightsholders retain their rights. Neither this project's Apache licence nor RHI's GPL licence grants rights in this model. The mirror being available, and the hash matching, do not establish NVIDIA authorisation or a grant to redistribute the model. The hash identifies the supported bytes; it is not a vendor signature or approval. The project does not claim that this NR model is official, signed, the latest, or universally supported.

RHI's [pinned version catalogue](https://github.com/RankFTW/RHI/blob/5a14aa121cbb621020faf1941817ce6803767fd5/dlss_manifest.json) lists this download as "310.9.16 (20/30/40/50)". RHI's source is GPLv3. Using the download address it lists does not incorporate RHI's downloader implementation or relicense the model. OptiScaler's integration and forwarder stay under OptiScaler's own [GPLv3 licence](OptiScaler-LICENSE.txt).

## NR 310.9.16 local import

For offline installs, Setup also accepts a user-supplied copy of the same DLL: file version `310.9.16.0`, size 276,162,560 bytes and SHA-256 `CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED`. Use **Offline: use my NR 310.9.16 compatibility DLL...** in Setup, or `-NeuralModelPath` in headless mode. Other bytes are rejected. No model or generated DLL is shipped in this repository or ZIP.

This path copies the user's file after verifying it, includes the existing bridge and leaves saved settings unchanged. Fresh NR remains disabled. Rendering with this model in Big Walk is not yet verified. The same provenance and rights limits apply as for the download above.

## Earlier SF-v2 download (0.7.0 to 0.8.5)

Setup 0.7.0 to 0.8.5 downloaded RHI's community SF-v2 model from release [`dlssnr-310.8.SF-v2`](https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.8.SF-v2). This is the only model that has been seen rendering in Big Walk, on the tested RTX 4090. Install/Repair now upgrades an installer-owned SF-v2 model to 310.9.16. Edited or unowned files are not overwritten. Its recorded identity is kept here as history:

| Item | Recorded identity |
| --- | --- |
| Archive | `nvngx_dlssnr_310.8.SF-v2.zip`, 116,693,212 bytes |
| Archive SHA-256 | `1DA35941894994EB087E017577829E492454E9BAE3A6A9397027069CEB74955C` |
| Sole member | `nvngx_dlssnr.dll`, 165,830,144 bytes |
| Model SHA-256 | `6EB209E764F39872625DEBD6ABAF45E2BB6322F6F270F781F70C059AE30B3927` |
| File/product version | `310.8.SF.0` |
| Windows signature check | `NotSigned` |
| Test correspondence | Byte-identical to the model previously tested in Big Walk |

That archive also contained no licence or notice file, and the same rights limits applied. RHI's earlier [catalogue pin](https://github.com/RankFTW/RHI/blob/b0570336431bfce265e0f6dc19156ea751e404f7/dlss_manifest.json) recorded its endpoint.
