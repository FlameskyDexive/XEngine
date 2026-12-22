import { common } from '@kit.AbilityKit';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { inputMethod } from '@kit.IMEKit';
import { display, window } from '@kit.ArkUI';
import xengine from 'libxengine_host.so';

const DOMAIN: number = 0x3500;
const TAG: string = 'XEngine.Index';

// XEngine HarmonyOS Stage index page.
//
// Owns the XComponent whose native surface is rendered by libxengine_host.so.
// The native module (xengine_host, built from entry/src/main/cpp/xengine/
// xengine_host_napi.cpp) registers XComponent surface/lifecycle/input callbacks
// and a per-frame OnFrame callback from C++; it also exposes the ArkTS-callable
// exports below. This page:
//   1. Resolves the engine content root (the bundled rawfile xengine assets).
//   2. On aboutToAppear, asks the native module to configure the player. The
//      player attaches its Vulkan surface when the XComponent's
//      OnSurfaceCreated fires (handled in C++).
//   3. Forwards onShow/onHide to setResumed so the engine pauses/resumes its
//      frame thread with the page visibility.
//   4. Bridges screen orientation both ways: engine orientation requests
//      (Screen.Orientation / PlayerSettings defaults) are polled from the
//      native module and applied through window.setPreferredOrientation, and
//      display rotation changes are reported back so the engine resolves the
//      current physical orientation.
//   5. Bridges the soft keyboard (ABI v9): the engine draws its own text field
//      on the XComponent; a 1px transparent TextInput here only gives the
//      system IME an editor. Keyboard show/hide requests are polled like the
//      orientation request, the IME's text is pushed back through
//      xengine.setTextInput, and a user-dismissed keyboard is reported with
//      xengine.endTextInput.
//   6. On aboutToDisappear, destroys the player.

// Engine orientation request codes (xengine_player_abi.h).
const ORIENTATION_PORTRAIT: number = 1;
const ORIENTATION_PORTRAIT_UPSIDE_DOWN: number = 2;
const ORIENTATION_LANDSCAPE_LEFT: number = 3;
const ORIENTATION_LANDSCAPE_RIGHT: number = 4;
const ORIENTATION_AUTO_ROTATION: number = 5;

@Entry
@Component
struct Index {
  // The XComponent id MUST match the second argument to
  // OH_NativeXComponent_GetXComponentId expectations; libxengine_host registers
  // its callbacks against the component surfaced through the NAPI export named
  // OH_NATIVE_XCOMPONENT_OBJ, which hvigor wires from libraryname + id.
  private xComponentId: string = 'xengine_surface';
  private contentRoot: string = '';
  private configured: boolean = false;
  private orientationTimer: number = -1;
  private keepScreenOnRequested: boolean = false;
  private keepScreenOnApplied: boolean = false;
  private keepScreenOnPending: boolean = false;
  private pageVisible: boolean = true;
  private orientationBridgeBroken: boolean = false;
  private lastRequestedOrientation: number = -1;
  private lastAllowedMask: number = 0;
  private lastAppliedWindowOrientation: window.Orientation = window.Orientation.UNSPECIFIED;
  private lastReportedRotation: number = -1;
  private orientationForcedFixed: boolean = false;
  // Soft keyboard proxy editor (see the page comment). @State because the TextInput in build()
  // reads the text and keyboard type from it.
  @State private imeText: string = '';
  @State private imeType: InputType = InputType.Normal;
  private imeId: string = 'xengine_ime';
  // True while the engine wants text input and the proxy editor should own the keyboard.
  private imeWanted: boolean = false;

  aboutToAppear(): void {
    this.contentRoot = this.resolveContentRoot();
    try {
      let ok: boolean = xengine.configurePlayer(this.contentRoot);
      this.configured = ok;
      hilog.info(DOMAIN, TAG, 'configurePlayer(%{public}s) -> %{public}s', this.contentRoot, ok.toString());
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'configurePlayer threw: %{public}s', (e as Error)?.message ?? String(e));
    }
    this.startOrientationBridge();
  }

  aboutToDisappear(): void {
    this.pageVisible = false;
    this.releaseIme();
    this.applyKeepScreenOn();
    this.stopOrientationBridge();
    try {
      xengine.destroyPlayer();
      hilog.info(DOMAIN, TAG, '%{public}s', 'destroyPlayer returned');
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'destroyPlayer threw: %{public}s', (e as Error)?.message ?? String(e));
    }
    this.configured = false;
  }

  onPageShow(): void {
    this.pageVisible = true;
    this.applyKeepScreenOn();
    if (!this.configured) return;
    try {
      xengine.setResumed(true);
      hilog.info(DOMAIN, TAG, '%{public}s', 'setResumed(true)');
      // The keyboard does not survive the page being hidden; raise it again if the engine
      // is still editing.
      if (this.imeWanted) this.focusIme();
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'setResumed(true) threw: %{public}s', (e as Error)?.message ?? String(e));
    }
  }

  onPageHide(): void {
    this.pageVisible = false;
    this.blurIme();
    this.applyKeepScreenOn();
    if (!this.configured) return;
    try {
      xengine.setResumed(false);
      hilog.info(DOMAIN, TAG, '%{public}s', 'setResumed(false)');
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'setResumed(false) threw: %{public}s', (e as Error)?.message ?? String(e));
    }
  }

  // The engine reads assets from the HAP's resfile tree. OHOS unpacks the
  // entry/src/main/resources/resfile/ directory into the app sandbox at install
  // time and exposes its absolute on-device path through ctx.resourceDir. Unlike
  // rawfile (which is only reachable via the ResourceManager NDK API), resfile
  // contents are real files on disk that System.IO.File/Directory can read.
  private resolveContentRoot(): string {
    let ctx = getContext(this) as common.UIAbilityContext;
    return ctx.resourceDir;
  }

  // --- Screen orientation bridge ------------------------------------------------------
  //
  // Engine -> OS: the native module stores packed requests; poll and apply them.
  // OS -> engine: display rotation changes map to the engine's physical
  // orientation codes and are pushed through setDisplayOrientation.

  private startOrientationBridge(): void {
    try {
      display.on('change', () => this.applyDisplayOrientation());
      this.applyDisplayOrientation();
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'orientation watcher failed: %{public}s', (e as Error)?.message ?? String(e));
    }
    this.orientationTimer = setInterval(() => this.pollOrientationRequest(), 150);
  }

  private stopOrientationBridge(): void {
    if (this.orientationTimer >= 0) {
      clearInterval(this.orientationTimer);
      this.orientationTimer = -1;
    }
    try {
      display.off('change');
    } catch (e) {
      // The watcher is gone with the window; nothing to detach.
    }
  }

  private pollOrientationRequest(): void {
    if (this.configured) {
      let awake: number = xengine.takeKeepScreenOn();
      if (awake >= 0) this.keepScreenOnRequested = awake !== 0;
      this.applyKeepScreenOn();
      let keyboard: number = xengine.takeSoftKeyboardRequest();
      if (keyboard >= 0) this.applySoftKeyboard(keyboard !== 0);
    }
    if (this.orientationBridgeBroken || !this.configured) return;
    let packed: number = -1;
    try {
      packed = xengine.takePreferredOrientation();
    } catch (e) {
      // Native host predates the orientation bridge; stop polling for good.
      this.orientationBridgeBroken = true;
      return;
    }
    if (packed < 0) return;
    this.lastRequestedOrientation = packed & 0xFF;
    this.lastAllowedMask = (packed >> 8) & 0xF;
    this.orientationForcedFixed = false;
    hilog.info(
      DOMAIN, TAG,
      'orientation request=%{public}s allowedMask=0x%{public}s',
      this.lastRequestedOrientation.toString(),
      this.lastAllowedMask.toString(16));
    this.applyEngineOrientationRequest();
  }

  private applyKeepScreenOn(): void {
    let desired: boolean = this.pageVisible && this.keepScreenOnRequested;
    if (this.keepScreenOnPending || desired === this.keepScreenOnApplied) return;
    this.keepScreenOnPending = true;
    let ctx = getContext(this) as common.UIAbilityContext;
    window.getLastWindow(ctx).then(w => w.setWindowKeepScreenOn(desired))
      .then(() => {
        this.keepScreenOnApplied = desired;
        this.keepScreenOnPending = false;
        hilog.info(DOMAIN, TAG, 'keepScreenOn=%{public}s', desired.toString());
        this.applyKeepScreenOn();
      })
      .catch((e: Error) => {
        this.keepScreenOnPending = false;
        hilog.error(DOMAIN, TAG, 'keepScreenOn failed: %{public}s', e.message);
      });
  }

  private applyEngineOrientationRequest(): void {
    let orientation = this.resolvePreferredOrientation(this.lastRequestedOrientation, this.lastAllowedMask);
    if (orientation === window.Orientation.UNSPECIFIED) return;
    this.setWindowOrientation(orientation);
  }

  // --- Soft keyboard bridge ------------------------------------------------------------
  //
  // Engine -> OS: show/hide requests arrive through takeSoftKeyboardRequest; showing seeds the
  // proxy editor with the engine field's text and focuses it, which raises the system keyboard.
  // OS -> engine: every change of the proxy editor's content is pushed back as a whole with the
  // caret at its end.

  private applySoftKeyboard(show: boolean): void {
    this.imeWanted = show;
    if (!this.pageVisible) return;
    try {
      if (show) {
        this.imeType = this.imeInputType(xengine.textInputType());
        this.imeText = xengine.textInputText();
        this.focusIme();
        hilog.info(DOMAIN, TAG, 'soft keyboard show type=%{public}d', this.imeType);
      } else {
        this.releaseIme();
        hilog.info(DOMAIN, TAG, '%{public}s', 'soft keyboard hide');
      }
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'soft keyboard request failed: %{public}s', (e as Error)?.message ?? String(e));
    }
  }

  private focusIme(): void {
    this.getUIContext().getFocusController().requestFocus(this.imeId);
  }

  // Closes the keyboard because the engine ended text input (it will ask again when needed).
  private releaseIme(): void {
    this.imeWanted = false;
    this.blurIme();
  }

  // Drops the proxy editor's focus without changing what the engine expects.
  private blurIme(): void {
    try {
      inputMethod.getController().hideTextInput().catch(() => {
        // No IME session is open.
      });
    } catch (e) {
      // No IME session is open.
    }
    try {
      this.getUIContext().getFocusController().clearFocus();
    } catch (e) {
      // The editor is gone with the page.
    }
  }

  private pushImeText(value: string): void {
    this.imeText = value;
    // Seeding and clearing the proxy editor echo back through onChange; only user edits count.
    if (!this.imeWanted) return;
    try {
      xengine.setTextInput(value, value.length, 0);
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'setTextInput failed: %{public}s', (e as Error)?.message ?? String(e));
    }
  }

  // The user closed the keyboard with the system back gesture while the engine was still editing:
  // tell the engine so its field stops expecting text, and the next tap raises the keyboard again.
  private onImeBlur(): void {
    if (!this.imeWanted) return;
    this.imeWanted = false;
    try {
      xengine.endTextInput();
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'endTextInput failed: %{public}s', (e as Error)?.message ?? String(e));
    }
  }

  // Engine keyboard type (InputFieldContent.HarmonyOSInputType) -> ArkUI InputType.
  private imeInputType(engineType: number): InputType {
    switch (engineType) {
      case 2: return InputType.Number;
      case 3: return InputType.PhoneNumber;
      case 5: return InputType.Email;
      case 6: return InputType.URL;
      case 7: return InputType.Password;
      case 8: return InputType.NUMBER_PASSWORD;
      case 10: return InputType.USER_NAME;
      case 11: return InputType.NEW_PASSWORD;
      case 12: return InputType.NUMBER_DECIMAL;
      default: return InputType.Normal;
    }
  }

  private resolvePreferredOrientation(requested: number, allowedMask: number): window.Orientation {
    switch (requested) {
      case ORIENTATION_PORTRAIT:
        return window.Orientation.PORTRAIT;
      case ORIENTATION_PORTRAIT_UPSIDE_DOWN:
        return window.Orientation.PORTRAIT_INVERTED;
      case ORIENTATION_LANDSCAPE_LEFT:
        return window.Orientation.LANDSCAPE;
      case ORIENTATION_LANDSCAPE_RIGHT:
        return window.Orientation.LANDSCAPE_INVERTED;
      case ORIENTATION_AUTO_ROTATION: {
        // AUTO_ROTATION follows the sensor like Unity's
        // AutoRotation. A single allowed orientation locks directly; restricted
        // sets that keep more than one orientation cannot be expressed as one OS
        // mode (HarmonyOS has no sensor-within-a-subset orientation), so
        // disallowed poses are bounced back in applyDisplayOrientation.
        let portraitBits = (allowedMask & 0x3);
        let landscapeBits = (allowedMask & 0xC);
        let allowedCount = this.bitCount(portraitBits) + this.bitCount(landscapeBits);
        if (allowedCount === 0) {
          return window.Orientation.UNSPECIFIED;
        }
        if (allowedCount === 1) {
          return this.fallbackOrientationForMask(allowedMask);
        }
        return window.Orientation.AUTO_ROTATION;
      }
      default:
        return window.Orientation.UNSPECIFIED;
    }
  }

  private bitCount(value: number): number {
    let count: number = 0;
    if ((value & 0x1) !== 0) count++;
    if ((value & 0x2) !== 0) count++;
    return count;
  }

  private fallbackOrientationForMask(allowedMask: number): window.Orientation {
    if ((allowedMask & 0x1) !== 0) return window.Orientation.PORTRAIT;
    if ((allowedMask & 0x2) !== 0) return window.Orientation.PORTRAIT_INVERTED;
    if ((allowedMask & 0x4) !== 0) return window.Orientation.LANDSCAPE;
    if ((allowedMask & 0x8) !== 0) return window.Orientation.LANDSCAPE_INVERTED;
    return window.Orientation.UNSPECIFIED;
  }

  private setWindowOrientation(orientation: window.Orientation): void {
    if (orientation === this.lastAppliedWindowOrientation) return;
    this.lastAppliedWindowOrientation = orientation;
    let ctx = getContext(this) as common.UIAbilityContext;
    window.getLastWindow(ctx)
      .then(w => w.setPreferredOrientation(orientation))
      .then(() => hilog.info(
        DOMAIN, TAG, 'setPreferredOrientation success=%{public}s', orientation.toString()))
      .catch((e: Error) => {
        this.lastAppliedWindowOrientation = window.Orientation.UNSPECIFIED;
        hilog.error(
          DOMAIN, TAG, 'setPreferredOrientation failed: %{public}s', e?.message ?? String(e));
      });
  }

  private applyDisplayOrientation(): void {
    if (!this.configured) return;
    let physical: number = 0;
    try {
      let screen = display.getDefaultDisplaySync();
      // Display.rotation is a quarter-turn index (0..3), not an angle in degrees.
      let rotation: number = screen.rotation * 90;
      if (rotation === this.lastReportedRotation) return;
      this.lastReportedRotation = rotation;
      let naturalPortrait = rotation === 90 || rotation === 270
        ? screen.width > screen.height
        : screen.height >= screen.width;
      physical = this.physicalOrientation(naturalPortrait, rotation);
      if (physical < ORIENTATION_PORTRAIT || physical > ORIENTATION_LANDSCAPE_RIGHT) return;
      hilog.info(
        DOMAIN, TAG,
        'display rotation=%{public}s size=%{public}sx%{public}s naturalPortrait=%{public}s physical=%{public}s',
        rotation.toString(),
        screen.width.toString(),
        screen.height.toString(),
        naturalPortrait.toString(),
        physical.toString());
      xengine.setDisplayOrientation(physical);
    } catch (e) {
      hilog.error(DOMAIN, TAG, 'display orientation report failed: %{public}s', (e as Error)?.message ?? String(e));
      return;
    }
    this.enforceAutoRotationMask(physical);
  }

  // While auto-rotating with a restricted set, bounce the window back when the
  // device settles in a disallowed pose, and re-arm rotation once it is allowed.
  private enforceAutoRotationMask(physical: number): void {
    if (this.lastRequestedOrientation !== ORIENTATION_AUTO_ROTATION) return;
    if (this.lastAllowedMask === 0xF || this.lastAllowedMask === 0) return;
    let allowed = (this.lastAllowedMask & (1 << (physical - 1))) !== 0;
    if (allowed) {
      if (this.orientationForcedFixed) {
        this.orientationForcedFixed = false;
        this.applyEngineOrientationRequest();
      }
      return;
    }
    let fallback = this.fallbackOrientationForMask(this.lastAllowedMask);
    if (fallback === window.Orientation.UNSPECIFIED) return;
    this.orientationForcedFixed = true;
    this.setWindowOrientation(fallback);
  }

  private physicalOrientation(naturalPortrait: boolean, rotation: number): number {
    if (naturalPortrait) {
      if (rotation === 90) return ORIENTATION_LANDSCAPE_LEFT;
      if (rotation === 180) return ORIENTATION_PORTRAIT_UPSIDE_DOWN;
      if (rotation === 270) return ORIENTATION_LANDSCAPE_RIGHT;
      return ORIENTATION_PORTRAIT;
    }
    if (rotation === 90) return ORIENTATION_PORTRAIT_UPSIDE_DOWN;
    if (rotation === 180) return ORIENTATION_LANDSCAPE_RIGHT;
    if (rotation === 270) return ORIENTATION_PORTRAIT;
    return ORIENTATION_LANDSCAPE_LEFT;
  }

  build() {
    Column() {
      XComponent({
        id: this.xComponentId,
        type: XComponentType.SURFACE,
        libraryname: 'xengine_host'
      })
        .onLoad(() => {
          hilog.info(DOMAIN, TAG, '%{public}s', 'XComponent onLoad (native surface ready)');
        })
        .width('100%')
        .height('100%')
      // Soft keyboard proxy editor: 1px, transparent, positioned over the surface's corner so it
      // stays in the visible area (ArkUI only focuses laid-out, visible nodes) and never takes a
      // touch. It only exists so the system IME has an editor to type into.
      TextInput({ text: this.imeText })
        .id(this.imeId)
        .type(this.imeType)
        .width(1)
        .height(1)
        .position({ x: 0, y: 0 })
        .opacity(0)
        .focusable(true)
        .hitTestBehavior(HitTestMode.None)
        .caretColor(Color.Transparent)
        .backgroundColor(Color.Transparent)
        .borderWidth(0)
        .padding(0)
        .margin(0)
        .onChange((value: string) => this.pushImeText(value))
        .onBlur(() => this.onImeBlur())
    }
    .width('100%')
    .height('100%')
  }
}
