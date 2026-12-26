# Build & publish

XEngine builds are organized around **build profiles** (`.buildprofile` assets): each profile
carries the target platform, platform settings, Player settings overrides, and asset import
downgrades. A platform can have any number of profiles (for example "Windows debug" and
"Windows store"). Platform details: [Windows](windows.md) · [Android](android.md) ·
[HarmonyOS](harmonyos.md) · [iOS](ios.md) · [Web & mini-games](web.md).

## Building inside the editor

The **Build window** (Build Settings panel) lists profile cards by platform: pick a profile →
**Build** (produces the player) or **Build & Run** (builds and deploys to the target device —
adb / hdc / devicectl is selected automatically per platform). The window is also the entry
point for each platform's toolchain: one-click platform toolchain installs, the Xcode health
check, license consent, and more.

Click **Cancel build** beside the progress bar to stop packaging. While **Canceling build**
is shown, the editor waits for the current step to stop and cleans up temporary files.
You can retry when **Build canceled** appears. Desktop builds keep the previous player intact,
and **Build & Run** skips launch. Cancellation closes when final installation or launch begins.

### Player name and scenes

Desktop and Android profiles default **Player Name** to the project name. Clear the field
to restore the default. On Android, select the `Apk` or `Aab` output mode to edit the name.
Enter `MyGame` to produce `MyGame.app` on macOS, `MyGame.exe` on Windows, `MyGame` on Linux,
or `artifacts/MyGame.apk` or `artifacts/MyGame.aab` on Android.

Desktop builds can use an existing folder. For example, you can build `GameTest.app` beside
`Game.app` and keep the other files in that folder. If `package-size-report.json` is taken,
the new report includes the player name. The editor asks before replacing an existing player.
Windows and Linux players can share paths for runtime libraries or assets. If a new player
would replace an existing file, the build log identifies the conflict and the file stays intact.

Enter the name without an extension. The editor strips any trailing `.app`, `.exe`, `.apk`
or `.aab` and applies the target extension once. Version numbers stay intact, so
`MyGame.v1.2.APK` produces `MyGame.v1.2.apk`. The project name, product name and Android
application ID stay unchanged.

In **Scenes in Build**, use **Choose Scene** to pick a `.scene` file without opening it, or drag
one or more scenes from the Project panel. **Add Open** adds the current scene. Drag the handles
to reorder scenes. The first enabled scene starts the player.

Switching profiles restores each profile's scene list, order and enabled states. New profiles
copy the shared project list. Older profiles that inherit the shared list copy it on the first
edit. With no profile selected, edits apply to the shared list.

## Headless builds

```bash
xengine-cli build --project <project root> \
  --editor <absolute path to XEngine.Editor.exe> \
  --output <absolute output directory> \
  [--build-profile "Android Store"] [--platform android]
```

Three ways to choose what to build:

- `--build-profile` takes a profile **name**, a project-relative path, or an asset GUID. Name
  matching is case-insensitive and must be unambiguous; on a typo the error lists the profiles
  that actually exist. The platform is derived from the profile, so `--platform` is not needed.
- `--platform` (`desktop` / `android` / `ios` / `harmonyos` /
  `web`·`browser`·`wechat`·`douyin`) selects the pipeline directly without a profile. If the
  project's currently active profile targets a different platform, that build discards it to
  avoid settings bleeding across.
- Passing neither builds the project's **active** profile. Passing both is allowed only when
  they agree.

The choice applies only to that invocation: headless builds **never rewrite** the project's
persisted active profile, so a CI job can build several profiles in a row without polluting
project state.

## Headless runs and acceptance

```bash
xengine-cli run-headless --project <project root> \
  --player <built player.exe> [--scene <scene path>] \
  [--max-frames 60] [--max-seconds 0] \
  [--fixed-delta 0.0166667] [--input-script <path>] [--seed <n>] [--stop-on-error]
```

Both build and run return structured results (`succeeded` / `exitCode` / `durationMs` /
`outputPath` plus truncated tail output), convenient for CI assertions. Combined with
`game-capture` it produces deterministic PNG frame evidence (optional MP4 encoding).

## The game pipeline (AI/automated acceptance)

The high-level acceptance chain: `game-init` (writes the game-brief checklist;
`--create-project` also creates the project) → `game-assemble` (generates placeholder assets,
replay scripts, and a deterministic scene scaffold) → `game-inspect` / `game-verify`
(structured acceptance report: logs, the operation journal, and performance gates) →
`game-package` (packages the brief and evidence, `--output <zip>`).

Packaging uses sorted entries and stable timestamps: packaging the same project state twice
yields the same SHA-256, so reproducibility can be verified by direct comparison.

## Player assemblies and defines

The engine-side project generated by player builds defines platform macros (such as
`XENGINE_ANDROID`), **but those macros apply only to the engine's own code**; game script
assemblies always carry only `XENGINE` and the version define. Platform differences in game
code must use runtime checks (`Application.RuntimePlatform`; every platform page has an
example), and assembly-level platform stripping uses `.asmdef`'s `IncludePlatforms` /
`ExcludePlatforms` — see [C# scripting & hot reload](../scripting/csharp.md).

## Release checklist

- Build outputs ship with per-platform receipt/manifest files (toolchain versions, input
  hashes, etc.); keep them under version control for traceability.
- Make reproducible-packaging SHA-256 comparison a release gate (run `game-package` twice and
  compare).
- For on-device acceptance, pin `--fixed-delta` and `--seed` when running `run-headless` +
  `game-capture` so frame evidence stays comparable across builds.
- Hot-update content ([XTS](../scripting/xts.md)'s signed JS /
  [IL Interpreter](../scripting/ilinterpreter.md)'s interpreted modules) is packaged and
  verified together with player content; a build-time validation failure aborts the build.
