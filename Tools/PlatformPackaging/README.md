# Platform packaging

Headless player packaging for every platform the editor can build, with one report format that
CI can check. One project (`ReferenceGame/`) is built by one driver (`build_player.py`) into one
`package-report.json`; the verifier, the capture check and the summarizer all read that report.

```
dotnet build XEngine.Editor/XEngine.Editor.csproj -c Release

py Tools/PlatformPackaging/build_player.py --build-profile Windows --zip
py Tools/PlatformPackaging/verify_platform_package.py Build/PlatformPackaging/Windows/package-report.json
py Tools/PlatformPackaging/capture_player.py --report Build/PlatformPackaging/Windows/package-report.json
py Tools/PlatformPackaging/summarize.py --expect Windows
```

Each script exits non-zero on failure, so a CI job is just those lines. `capture_player.py` needs
Pillow (`pip install pillow`).

## Desktop frame streaming

For long captures the desktop player accepts `--capture-pipe-handle HANDLE` together
with `--headless --capture-dir PATH` and the usual frame, size and warmup options.
The parent supplies an inherited anonymous pipe's **write** handle (the OS handle
on Windows or file descriptor on Unix) as a decimal integer. Pass only that
handle through process creation. Read the other end concurrently, closing the
parent's duplicate of the write end immediately after spawning the player.

This mode sends tightly packed top-down RGBA8 at the requested resolution without
file headers. Each frame is exactly `width * height * 4` bytes. Read exactly that
many bytes per frame even if reads return smaller chunks. The player writes the
same `capture.json` frame hashes as PNG mode and adds `rawRgbaStream: true`.
Compare them with the raw stream before accepting the take. The stream omits
warmup frames. Output blocks when the reader is slow, so benchmark without
capture. Leave out the handle for the default PNG export.

Platform hosts can supply a writable `CaptureOptions.RawFrameStream` directly.
The host retains ownership of the stream. The engine flushes it before writing
the manifest.

## Layout

| Path | Purpose |
|---|---|
| `ReferenceGame/` | The project that gets packaged: a Standard 3D template project (`xengine-cli game-init --create-project`) without the seeded agent scaffolding, one scene, one script, ten build profiles. |
| `generate_reference_profiles.cs` | Rewrites `ReferenceGame/Assets/Settings/BuildProfiles/` from the engine's own profile classes; `--check` resolves what is committed. |
| `build_player.py` | Runs `dotnet XEngine.Editor.dll --buildmode <project> -o <out>` for one platform and inventories the player folder. |
| `verify_platform_package.py` | Checks that the artifacts the platform must produce exist. |
| `capture_player.py` | Runs a desktop player headlessly and measures the frames it writes. |
| `summarize.py` | One table over all reports; writes `$GITHUB_STEP_SUMMARY` inside Actions. |
| `plan_targets.py` | The workflow's matrix: which platform keys exist, which are available, the cheap subset for push/PR runs; `--github-output` writes `matrix` / `keys` / `upload` for the next jobs. |
| `toolchain_report.py` | Reads the editor's `--install-platform-tools` output: checks `success`, writes `toolchain-report-<key>.json`, exports the SDK / JDK / hdc paths for later steps. |
| `test_plan_targets.py` | Self-test of the matrix and of its `$GITHUB_OUTPUT` handoff: `py Tools/PlatformPackaging/test_plan_targets.py`. |

Outputs land in `Build/PlatformPackaging/<key>/` (`player/`, `package-report.json`,
`package-report.log`, optionally `<project>-<key>.zip`, `capture/`), where `<key>` is the
`--build-profile` name or the `--platform` id.

## Build profiles

`ReferenceGame/Assets/Settings/BuildProfiles/` pins every platform the editor can build. They are
generated, not hand-written: `dotnet run --file Tools/PlatformPackaging/generate_reference_profiles.cs --
Tools/PlatformPackaging/ReferenceGame` rewrites them from `BuildProfileRegistry.Create`, and
`-- --check` resolves the committed files the way a headless build does.

| Profile | Pipeline | Setting | Extra toolchain on the build host |
|---|---|---|---|
| `Windows` | `xengine.desktop` | `Platform = Windows`, CoreCLR | none |
| `Linux` | `xengine.desktop` | `Platform = Linux` | none |
| `macOS` | `xengine.desktop` | `Platform = macOS` (`.app`) | none; producing the `.app` needs macOS |
| `Web` | `xengine.web` | `SubTarget = Browser`, BuildAndPreview | `wasm-tools` workload, Node |
| `WeChat`, `Douyin` | `xengine.web` | `SubTarget = WeChat / Douyin`; the workflow builds them with `--output-mode export` (relocatable player project + mini-game folder, no `dotnet publish`) | Node only for the export; the full publish needs the `wasm-tools` workload like Web; the IDE CLI only for uploads |
| `Android` | `xengine.android` | `OutputMode = Apk`, CoreCLR | `XEngine.Editor --install-platform-tools android --accept-sdk-licenses`; Windows or macOS host |
| `Android-Aab` | `xengine.android` | `OutputMode = Aab` | same as Android |
| `iOSSimulator` | `xengine.ios` | `UseSimulator = true` (unsigned) | macOS with Xcode |
| `HarmonyOS` | `xengine.harmonyos` | `OutputMode = ExportProject` | `XEngine.Editor --install-platform-tools harmonyos`; Windows host. HAP/APP additionally need the OpenHarmony SDK bundle |

Application and mini-game ids are the engine defaults (`com.xengine.game`, the WeChat and Douyin
test ids). Nothing here is signed; debug signing and simulator builds are the only variants.

## The reference scene

`Assets/Scenes/SampleScene.scene` has a camera on a three-quarter view, a directional light and a
global volume. `Assets/Scripts/ReferenceSceneBootstrap.cs` spawns the subject when the player
starts: a grey ground slab, an orange cube that spins, and a teal sphere, each with its own flat
colour so shading and shadows are visible.

That makes a capture prove two things a plain "build succeeded" cannot: the scene was packaged
with the build settings, and the game assembly (`ReferenceGame.Game.dll`) compiled, shipped and
ran. The script logs `[ReferenceGame] READY objects=3` once it has spawned everything.

## Reports

`package-report.json` (schema 1):

| Field | Content |
|---|---|
| `target` | Effective target read from the profile: `pipeline`, `profileName`, and `Platform` / `SubTarget` / `OutputMode` / `RuntimeBackend` when the profile sets them; a `--output-mode export` (web) / `export|hap|app` (HarmonyOS) override replaces `OutputMode` and is named in `outputModeOverride` |
| `command`, `exitCode`, `timedOut`, `durationSeconds` | The editor invocation and how it ended |
| `logTail` | Last 8 KB of the editor's progress stream (`package-report.log` has all of it) |
| `engineLog` | `<project>/Logs/Editor.log` of the run: `lineCount`, `errorCount`, first 20 error lines — the reason behind a failed build is here, not in the progress stream |
| `editorMessages` | The editor's base64 build-status records from stdout, decoded: `recordCount`, `errorCount`, and `lastError` — the pipeline's own failure message (which project file failed to compile, which tool was missing); on a non-zero exit its first line is appended to `error` |
| `player` | `executableHint`, `fileCount`, `totalBytes`, `topLevel`, `largestFiles` |
| `archive` | With `--zip`: `name`, `bytes`, `sha256` |
| `editor`, `editorWrittenUtc` | Which editor build ran, and when it was written |

The editor DLL is picked in this order: `--editor`, `$XENGINE_EDITOR_DLL`, the newest
`Build/Editor/*/net*/XEngine.Editor.dll`, then the lookup `Tools/MiniGameSmokeTest` uses. Set
`XENGINE_EDITOR_DLL` in CI so a stale local build can never be picked.

`capture-report.json` holds the player's `capture.json`, the frame count, and two measurements
over every frame after the first (frame 0 is written before the first render):

- `subjectFractionMin` — the smallest share of a frame that differs from its most common colour.
  A scene that failed to load still renders sky, so a build "succeeds" with 0 % subject; the
  default threshold is 5 %.
- `motionFraction` — the share of pixels that differ between the first measured and the last
  frame. The cube spins, so a frozen frame loop shows up as 0; the default threshold is 0.2 %.

`summarize.py` finds every `package-report.json` / `package-report-*.json` under
`--reports-dir` (default `Build/PlatformPackaging`), shows the capture measurements when a
`capture-report.json` sits next to the package report, and fails when `--expect` names a platform
without a successful report.

## Checking artifacts

`verify_platform_package.py` resolves the target from the report and requires, per pipeline:

- desktop: the player executable for the platform (`<name>.exe`, `<name>`, `<name>.app/Contents/MacOS/<name>`) and, for a CoreCLR player, a `*.runtimeconfig.json`;
- web: the relocatable player project (`xengine-web-project.json`, `Player/wwwroot/index.html`); in export mode also the mini-game folder (`wechat/` or `douyin/` with `game.json` and `project.config.json`), in publish mode `wwwroot/index.html`, a managed `.wasm` under `wwwroot/_framework/`, and for a mini-game sub-target its `game.json` and `wasm/dotnet.native.wasm*`;
- android: an APK with `AndroidManifest.xml` and `classes.dex` inside, an AAB, or a Gradle project (`build.gradle*`) for the export mode;
- ios: `<name>.app/Info.plist`;
- harmonyos: a HAP, an `.app` package, or the Stage project (`build-profile.json5` and `entry/src/main/module.json5`).

## Adding a platform

1. Add an `Emit(...)` line to `generate_reference_profiles.cs`, regenerate, commit the profile and its `.meta`.
2. Teach `verify_platform_package.py` what the player folder must contain for it.
3. Run `build_player.py` with the new profile on a host that has the toolchain, then the verifier and the summarizer.

## GitHub Actions

`.github/workflows/packaging.yml` (name `Packaging`) runs these scripts per platform. Each job
checks out, calls the composite `.github/actions/setup-editor` (the .NET SDK pinned by
`global.json`, the platform's .NET workloads, a Release build of `XEngine.Editor`,
`XENGINE_EDITOR_DLL` exported), builds with `build_player.py`, verifies, on desktop also captures,
on the mini-game keys also runs the exported runtime through the Node.js smoke test in
`Tools/MiniGameSmokeTest` when that harness is present in the checkout (otherwise the export is
verified by its artifact checks alone), and installs the platform toolchain before the build where
one is needed:

| Key | Toolchain before the build |
|---|---|
| `web`, `wechat`, `douyin` | `wasm-tools` workload (Web only, installed by the setup action); Node 22 |
| `android`, `android-aab` | `android` workload (setup action); `XEngine.Editor --install-platform-tools android --accept-sdk-licenses` into the managed SDK root, cached by the manifest hash; `--resolve-android-toolchain` writes the lock the build validates (the installer alone does not, and a fresh runner has none); `apksigner verify` on the APK |
| `ios` | `ios` workload (installed by the setup action); `--install-platform-tools ios` locates the runner's Xcode |
| `harmonyos` | `--install-platform-tools harmonyos --harmonyos-skip-bundle`: the official OpenHarmony SDK only, no player package (the SDK Bundle that HarmonyOS builds need is not hosted) — the job writes a toolchain report instead |

| Event | Platforms | Packages uploaded |
|---|---|---|
| `push` / `pull_request` on `main`, path-filtered | the cheap subset `desktop-linux`, `desktop-windows`, `web` | no |
| `workflow_dispatch` with `targets` (comma list or `all`) and `upload` | the requested ones | when `upload` is true |
| `schedule` (daily) | every available platform, on the public repository only | yes, kept one day |

`plan_targets.py` decides the matrix and fails the run when a key is unknown or not available.
Reports are always uploaded as `package-report-<key>` artifacts and merged by the `summary` job,
which writes the table to the job summary and fails when an expected platform is missing;
`toolchain_report.py` turns the editor's install output into a `toolchain-report-<key>.json` the
summary shows for keys without a package.

The desktop capture is informational in the workflow: hosted runners have no GPU, so a player
that cannot open a graphics device there fails the capture step without failing the job; the
`capture` column of the summary shows the outcome.

## Not covered yet

- HarmonyOS player packages: the SDK Bundle is not hosted, so the `harmonyos` key stops at the
  official SDK.
- Signing beyond debug / simulator builds.
- Release packages of the editor itself (the `Release` workflow).
