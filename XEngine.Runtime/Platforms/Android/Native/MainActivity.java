// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

package __XENGINE_APPLICATION_ID__;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.graphics.Insets;
import android.hardware.input.InputManager;
import android.media.AudioAttributes;
import android.media.AudioDeviceCallback;
import android.media.AudioDeviceInfo;
import android.media.AudioFocusRequest;
import android.media.AudioManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.os.Trace;
import android.text.InputType;
import android.util.Log;
import android.view.Choreographer;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.WindowInsets;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.view.inputmethod.InputMethodManager;

import com.xengine.android.XEngineNativeBridge;

import java.io.File;

/** Minimal Java Activity shell hosting the Android NativeAOT XEngine player via JNI. */
public final class MainActivity extends Activity implements
    SurfaceHolder.Callback,
    Choreographer.FrameCallback,
    AudioManager.OnAudioFocusChangeListener,
    InputManager.InputDeviceListener,
    XEngineNativeBridge.HostUiCallbacks {

    private static final String LOG_TAG = "XEngine";
    private static final String BUILD_ID_INTENT_EXTRA = "xengine.build-id";

    private static final int TOUCH_BEGIN = 0;
    private static final int TOUCH_MOVE = 1;
    private static final int TOUCH_END = 2;
    private static final int TOUCH_CANCEL = 3;

    private XEngineSurfaceView surfaceView;
    private Surface activeSurface;
    private volatile int currentAndroidInputType = InputType.TYPE_CLASS_TEXT;
    private int lastRequestedFrameRate;
    private boolean playerCreated;
    private boolean resumed;
    private boolean framePosted;

    private AudioManager audioManager;
    private AudioFocusRequest audioFocusRequest;
    private AudioDeviceCallback audioDeviceCallback;
    private Handler mainHandler;
    private boolean hasAudioFocus;

    private InputManager inputManager;
    private Object backInvokedCallback;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        Trace.beginSection("XEngine.onCreate");
        long onCreateStartMs = SystemClock.uptimeMillis();
        try {
            super.onCreate(savedInstanceState);
            logDeploymentBuildId(getIntent());

            mainHandler = new Handler(Looper.getMainLooper());
            File filesDir = getFilesDir();
            File cacheDir = getCacheDir();
            File noBackupDir = getNoBackupFilesDir();
            String filesPath = filesDir != null ? filesDir.getAbsolutePath() : "";
            String cachePath = cacheDir != null ? cacheDir.getAbsolutePath() : "";
            String noBackupPath = noBackupDir != null ? noBackupDir.getAbsolutePath() : filesPath;

            XEngineNativeBridge.setHostUiCallbacks(this);
            Trace.beginSection("XEngine.nativeCreate");
            long createStartMs = SystemClock.uptimeMillis();
            playerCreated = XEngineNativeBridge.nativeCreate(
                this, getAssets(), filesPath, cachePath, noBackupPath);
            long createElapsedMs = SystemClock.uptimeMillis() - createStartMs;
            Trace.endSection();
            if (!playerCreated) {
                Log.e(LOG_TAG, "NativeAOT Android player creation failed.");
            }

            configureEdgeToEdge();
            surfaceView = new XEngineSurfaceView(this);
            surfaceView.getHolder().addCallback(this);
            setContentView(surfaceView);
            registerBackCallback();

            configureAudioHost();
            configureGamepadHost();
            long onCreateElapsedMs = SystemClock.uptimeMillis() - onCreateStartMs;
            Log.i(LOG_TAG, "[AndroidStartup] onCreateMs=" + onCreateElapsedMs + " nativeCreateMs=" + createElapsedMs);
        } finally {
            Trace.endSection();
        }
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        logDeploymentBuildId(intent);
    }

    @Override
    protected void onResume() {
        super.onResume();
        resumed = true;
        requestAudioFocus();
        if (playerCreated) {
            XEngineNativeBridge.nativeSetResumed(true);
        }
        scheduleFrame();
    }

    @Override
    protected void onPause() {
        stopFrames();
        resumed = false;
        if (playerCreated) {
            XEngineNativeBridge.nativeSetResumed(false);
        }
        abandonAudioFocus();
        super.onPause();
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (playerCreated) {
            XEngineNativeBridge.nativeFocusChanged(hasFocus);
        }
    }

    @Override
    protected void onDestroy() {
        stopFrames();
        unregisterBackCallback();
        disposeGamepadHost();
        disposeAudioHost();
        if (surfaceView != null) {
            surfaceView.getHolder().removeCallback(this);
        }
        if (playerCreated) {
            XEngineNativeBridge.nativeDetachSurface();
            XEngineNativeBridge.nativeDestroy();
            playerCreated = false;
        }
        XEngineNativeBridge.setHostUiCallbacks(null);
        activeSurface = null;
        super.onDestroy();
    }

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        if (!playerCreated || holder == null || holder.getSurface() == null) {
            return;
        }
        Trace.beginSection("XEngine.surfaceCreated");
        long attachStartMs = SystemClock.uptimeMillis();
        try {
            activeSurface = holder.getSurface();
            int width = surfaceView != null ? Math.max(1, surfaceView.getWidth()) : 1;
            int height = surfaceView != null ? Math.max(1, surfaceView.getHeight()) : 1;
            XEngineNativeBridge.nativeUpdateInputViewSize(width, height);
            XEngineNativeBridge.nativeAttachSurface(activeSurface, width, height);
            Log.i(LOG_TAG, "[AndroidStartup] attachSurfaceMs=" + (SystemClock.uptimeMillis() - attachStartMs));
            if (lastRequestedFrameRate > 0) {
                applyTargetFrameRateToSurface(activeSurface, lastRequestedFrameRate);
            }
            if (resumed) {
                scheduleFrame();
            }
        } finally {
            Trace.endSection();
        }
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        if (!playerCreated) {
            return;
        }
        int safeWidth = Math.max(1, width);
        int safeHeight = Math.max(1, height);
        XEngineNativeBridge.nativeUpdateInputViewSize(safeWidth, safeHeight);
        XEngineNativeBridge.nativeResizeSurface(safeWidth, safeHeight);
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        stopFrames();
        activeSurface = null;
        if (playerCreated) {
            XEngineNativeBridge.nativeDetachSurface();
        }
    }

    @Override
    public void doFrame(long frameTimeNanos) {
        framePosted = false;
        if (!resumed || !playerCreated) {
            return;
        }
        XEngineNativeBridge.nativeTick(frameTimeNanos);
        scheduleFrame();
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent event) {
        if (event != null && event.getKeyCode() == KeyEvent.KEYCODE_BACK) {
            if (event.getAction() == KeyEvent.ACTION_UP) {
                handleSystemBack();
            }
            return true;
        }
        if (playerCreated && event != null) {
            int action = event.getAction();
            if (action == KeyEvent.ACTION_DOWN || action == KeyEvent.ACTION_UP) {
                boolean pressed = action == KeyEvent.ACTION_DOWN;
                int unicodeChar = event.getUnicodeChar();
                if (unicodeChar > 0 && XEngineNativeBridge.nativeHardwareChar(unicodeChar, pressed)) {
                    return true;
                }
                if (isGamepadSource(event.getSource()) &&
                    XEngineNativeBridge.nativeGamepadButton(event.getDeviceId(), event.getKeyCode(), pressed)) {
                    return true;
                }
                if (XEngineNativeBridge.nativeKey(event.getKeyCode(), pressed)) {
                    return true;
                }
            }
        }
        return super.dispatchKeyEvent(event);
    }

    @Override
    public boolean dispatchGenericMotionEvent(MotionEvent event) {
        if (playerCreated && event != null &&
            event.getActionMasked() == MotionEvent.ACTION_MOVE &&
            isGamepadSource(event.getSource())) {
            float lx = event.getAxisValue(MotionEvent.AXIS_X);
            float ly = event.getAxisValue(MotionEvent.AXIS_Y);
            float rx = preferAxis(event.getAxisValue(MotionEvent.AXIS_Z), event.getAxisValue(MotionEvent.AXIS_RX));
            float ry = preferAxis(event.getAxisValue(MotionEvent.AXIS_RZ), event.getAxisValue(MotionEvent.AXIS_RY));
            float lt = Math.max(event.getAxisValue(MotionEvent.AXIS_LTRIGGER), event.getAxisValue(MotionEvent.AXIS_BRAKE));
            float rt = Math.max(event.getAxisValue(MotionEvent.AXIS_RTRIGGER), event.getAxisValue(MotionEvent.AXIS_GAS));
            float hx = event.getAxisValue(MotionEvent.AXIS_HAT_X);
            float hy = event.getAxisValue(MotionEvent.AXIS_HAT_Y);
            if (XEngineNativeBridge.nativeGamepadMotion(event.getDeviceId(), lx, ly, rx, ry, lt, rt, hx, hy)) {
                return true;
            }
        }
        return super.dispatchGenericMotionEvent(event);
    }

    @Override
    public void onAudioFocusChange(int focusChange) {
        hasAudioFocus = focusChange == AudioManager.AUDIOFOCUS_GAIN;
        if (playerCreated) {
            XEngineNativeBridge.nativeAudioFocusChanged(focusChange);
        }
    }

    @Override
    public void onInputDeviceAdded(int deviceId) {
        if (playerCreated && isGamepadDevice(deviceId)) {
            XEngineNativeBridge.nativeGamepadConnected(deviceId, true);
        }
    }

    @Override
    public void onInputDeviceRemoved(int deviceId) {
        if (playerCreated) {
            XEngineNativeBridge.nativeGamepadConnected(deviceId, false);
        }
    }

    @Override
    public void onInputDeviceChanged(int deviceId) {
        if (playerCreated && isGamepadDevice(deviceId)) {
            XEngineNativeBridge.nativeGamepadConnected(deviceId, true);
        }
    }

    @Override
    public void applySoftKeyboard(boolean visible, int androidInputType) {
        currentAndroidInputType = androidInputType != 0 ? androidInputType : InputType.TYPE_CLASS_TEXT;
        if (surfaceView == null) {
            return;
        }
        InputMethodManager manager = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
        if (manager == null) {
            return;
        }
        if (visible) {
            surfaceView.requestFocus();
            manager.restartInput(surfaceView);
            manager.showSoftInput(surfaceView, InputMethodManager.SHOW_IMPLICIT);
        } else if (surfaceView.getWindowToken() != null) {
            manager.hideSoftInputFromWindow(surfaceView.getWindowToken(), 0);
        }
    }

    @Override
    public void applyTargetFrameRate(int targetFps) {
        lastRequestedFrameRate = Math.max(0, targetFps);
        applyTargetFrameRateToSurface(activeSurface, lastRequestedFrameRate);
    }

    private static void applyTargetFrameRateToSurface(Surface surface, int targetFps) {
        if (Build.VERSION.SDK_INT < 30 || surface == null || !surface.isValid()) {
            return;
        }
        Api30SurfaceFrameRate.apply(surface, targetFps);
    }

    /** Isolated API 30+ helper so ART on API 24-29 never verifies Surface.setFrameRate on MainActivity. */
    private static final class Api30SurfaceFrameRate {
        static void apply(Surface surface, int targetFps) {
            try {
                float rate = targetFps > 0 ? (float) targetFps : 0f;
                surface.setFrameRate(rate, Surface.FRAME_RATE_COMPATIBILITY_DEFAULT);
            } catch (Throwable ignored) {
            }
        }
    }

    private void scheduleFrame() {
        if (framePosted || !resumed || !playerCreated) {
            return;
        }
        framePosted = true;
        Choreographer.getInstance().postFrameCallback(this);
    }

    private void stopFrames() {
        if (!framePosted) {
            return;
        }
        Choreographer.getInstance().removeFrameCallback(this);
        framePosted = false;
    }

    private void handleSystemBack() {
        if (!playerCreated || !XEngineNativeBridge.nativeBack()) {
            finish();
        }
    }

    private void logDeploymentBuildId(Intent intent) {
        if (intent == null) {
            return;
        }
        String buildId = intent.getStringExtra(BUILD_ID_INTENT_EXTRA);
        if (buildId != null && !buildId.trim().isEmpty()) {
            Log.i(LOG_TAG, "build-id=" + buildId);
        }
    }

    private void registerBackCallback() {
        if (Build.VERSION.SDK_INT < 33) {
            return;
        }
        backInvokedCallback = Api33BackSupport.register(this);
    }

    private void unregisterBackCallback() {
        if (Build.VERSION.SDK_INT < 33 || backInvokedCallback == null) {
            return;
        }
        Api33BackSupport.unregister(this, backInvokedCallback);
        backInvokedCallback = null;
    }

    /** Isolated API 33+ helper so ART on API 24-32 never verifies OnBackInvokedCallback on MainActivity. */
    private static final class Api33BackSupport {
        static Object register(final MainActivity activity) {
            android.window.OnBackInvokedCallback callback = new android.window.OnBackInvokedCallback() {
                @Override
                public void onBackInvoked() {
                    activity.handleSystemBack();
                }
            };
            activity.getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT,
                callback);
            return callback;
        }

        static void unregister(MainActivity activity, Object callback) {
            activity.getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback(
                (android.window.OnBackInvokedCallback) callback);
        }
    }

    private void configureEdgeToEdge() {
        if (getWindow() == null) {
            return;
        }
        View decor = getWindow().getDecorView();
        if (decor == null) {
            return;
        }
        decor.setOnApplyWindowInsetsListener(new View.OnApplyWindowInsetsListener() {
            @Override
            public WindowInsets onApplyWindowInsets(View v, WindowInsets insets) {
                if (playerCreated && insets != null) {
                    int left = 0;
                    int top = 0;
                    int right = 0;
                    int bottom = 0;
                    if (Build.VERSION.SDK_INT >= 30) {
                        Insets safe = insets.getInsets(
                            WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                        left = safe.left;
                        top = safe.top;
                        right = safe.right;
                        bottom = safe.bottom;
                    } else {
                        left = insets.getSystemWindowInsetLeft();
                        top = insets.getSystemWindowInsetTop();
                        right = insets.getSystemWindowInsetRight();
                        bottom = insets.getSystemWindowInsetBottom();
                    }
                    int vw = Math.max(1, v.getWidth());
                    int vh = Math.max(1, v.getHeight());
                    XEngineNativeBridge.nativeUpdateWindowInsets(left, top, right, bottom, vw, vh);
                }
                return v.onApplyWindowInsets(insets);
            }
        });
    }

    private void configureAudioHost() {
        audioManager = (AudioManager) getSystemService(Context.AUDIO_SERVICE);
        if (audioManager == null || !playerCreated) {
            return;
        }
        int sampleRate = readAudioProperty(AudioManager.PROPERTY_OUTPUT_SAMPLE_RATE, 48000);
        int framesPerBuffer = readAudioProperty(AudioManager.PROPERTY_OUTPUT_FRAMES_PER_BUFFER, 192);
        boolean nativeReady = XEngineNativeBridge.nativeInitializeAudio(sampleRate, framesPerBuffer);

        audioDeviceCallback = new AudioDeviceCallback() {
            @Override
            public void onAudioDevicesAdded(AudioDeviceInfo[] addedDevices) {
                reportAudioRoute();
            }

            @Override
            public void onAudioDevicesRemoved(AudioDeviceInfo[] removedDevices) {
                reportAudioRoute();
            }
        };
        audioManager.registerAudioDeviceCallback(audioDeviceCallback, mainHandler);
        reportAudioRoute();

        if (Build.VERSION.SDK_INT >= 26) {
            AudioAttributes attributes = new AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_GAME)
                .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                .build();
            audioFocusRequest = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
                .setAudioAttributes(attributes)
                .setOnAudioFocusChangeListener(this, mainHandler)
                .setWillPauseWhenDucked(true)
                .build();
        }
        Log.i(LOG_TAG, "audio configured native=" + nativeReady + " sampleRate=" + sampleRate + " frames=" + framesPerBuffer);
    }

    @SuppressWarnings("deprecation")
    private void requestAudioFocus() {
        if (audioManager == null || !playerCreated) {
            return;
        }
        int result;
        if (Build.VERSION.SDK_INT >= 26 && audioFocusRequest != null) {
            result = audioManager.requestAudioFocus(audioFocusRequest);
        } else {
            result = audioManager.requestAudioFocus(this, AudioManager.STREAM_MUSIC, AudioManager.AUDIOFOCUS_GAIN);
        }
        hasAudioFocus = result == AudioManager.AUDIOFOCUS_REQUEST_GRANTED;
        XEngineNativeBridge.nativeAudioFocusChanged(
            hasAudioFocus ? AudioManager.AUDIOFOCUS_GAIN : AudioManager.AUDIOFOCUS_LOSS_TRANSIENT);
    }

    @SuppressWarnings("deprecation")
    private void abandonAudioFocus() {
        if (!hasAudioFocus || audioManager == null) {
            return;
        }
        if (Build.VERSION.SDK_INT >= 26 && audioFocusRequest != null) {
            audioManager.abandonAudioFocusRequest(audioFocusRequest);
        } else {
            audioManager.abandonAudioFocus(this);
        }
        hasAudioFocus = false;
        if (playerCreated) {
            XEngineNativeBridge.nativeAudioFocusChanged(AudioManager.AUDIOFOCUS_LOSS_TRANSIENT);
        }
    }

    private void reportAudioRoute() {
        if (audioManager == null || !playerCreated) {
            return;
        }
        AudioDeviceInfo output = null;
        AudioDeviceInfo[] devices = audioManager.getDevices(AudioManager.GET_DEVICES_OUTPUTS);
        if (devices != null) {
            for (AudioDeviceInfo device : devices) {
                if (device.isSink()) {
                    output = device;
                    break;
                }
            }
        }
        int sampleRate = readAudioProperty(AudioManager.PROPERTY_OUTPUT_SAMPLE_RATE, 48000);
        int framesPerBuffer = readAudioProperty(AudioManager.PROPERTY_OUTPUT_FRAMES_PER_BUFFER, 192);
        int deviceType = output != null ? output.getType() : 0;
        XEngineNativeBridge.nativeAudioRouteChanged(deviceType, sampleRate, framesPerBuffer);
    }

    private void disposeAudioHost() {
        abandonAudioFocus();
        if (audioManager != null && audioDeviceCallback != null) {
            audioManager.unregisterAudioDeviceCallback(audioDeviceCallback);
        }
        audioDeviceCallback = null;
        audioFocusRequest = null;
        audioManager = null;
    }

    private int readAudioProperty(String key, int fallback) {
        if (audioManager == null) {
            return fallback;
        }
        try {
            String raw = audioManager.getProperty(key);
            if (raw != null && !raw.isEmpty()) {
                int parsed = Integer.parseInt(raw);
                if (parsed > 0) {
                    return parsed;
                }
            }
        } catch (Throwable ignored) {
        }
        return fallback;
    }

    private void configureGamepadHost() {
        inputManager = (InputManager) getSystemService(Context.INPUT_SERVICE);
        if (inputManager == null || !playerCreated) {
            return;
        }
        inputManager.registerInputDeviceListener(this, mainHandler);
        int[] ids = inputManager.getInputDeviceIds();
        if (ids != null) {
            for (int id : ids) {
                if (isGamepadDevice(id)) {
                    XEngineNativeBridge.nativeGamepadConnected(id, true);
                }
            }
        }
    }

    private void disposeGamepadHost() {
        if (inputManager != null) {
            inputManager.unregisterInputDeviceListener(this);
            inputManager = null;
        }
    }

    private static boolean isGamepadSource(int source) {
        return (source & InputDevice.SOURCE_GAMEPAD) == InputDevice.SOURCE_GAMEPAD ||
            (source & InputDevice.SOURCE_JOYSTICK) == InputDevice.SOURCE_JOYSTICK;
    }

    private static boolean isGamepadDevice(int deviceId) {
        InputDevice device = InputDevice.getDevice(deviceId);
        return device != null && isGamepadSource(device.getSources());
    }

    private static float preferAxis(float primary, float fallback) {
        return Math.abs(primary) >= 0.001f ? primary : fallback;
    }

    private final class XEngineSurfaceView extends SurfaceView {
        XEngineSurfaceView(Context context) {
            super(context);
            setFocusableInTouchMode(true);
            requestFocus();
        }

        @Override
        public boolean onCheckIsTextEditor() {
            return true;
        }

        @Override
        public InputConnection onCreateInputConnection(EditorInfo outAttrs) {
            if (outAttrs == null) {
                return null;
            }
            int inputType = currentAndroidInputType;
            if (inputType == 0) {
                inputType = InputType.TYPE_CLASS_TEXT;
            }
            outAttrs.inputType = inputType;
            outAttrs.imeOptions = EditorInfo.IME_ACTION_DONE;
            return new XEngineInputConnection(this);
        }

        @Override
        public boolean onTouchEvent(MotionEvent e) {
            if (!playerCreated || e == null) {
                return false;
            }
            int action = e.getActionMasked();
            int actionIndex = e.getActionIndex();
            switch (action) {
                case MotionEvent.ACTION_DOWN:
                case MotionEvent.ACTION_POINTER_DOWN:
                    XEngineNativeBridge.nativeTouch(
                        e.getPointerId(actionIndex),
                        TOUCH_BEGIN,
                        e.getX(actionIndex),
                        e.getY(actionIndex),
                        e.getPressure(actionIndex));
                    return true;
                case MotionEvent.ACTION_MOVE:
                    int historySize = e.getHistorySize();
                    int pointerCount = e.getPointerCount();
                    for (int i = 0; i < pointerCount; i++) {
                        int pointerId = e.getPointerId(i);
                        for (int h = 0; h < historySize; h++) {
                            XEngineNativeBridge.nativeTouchHistory(
                                pointerId,
                                e.getHistoricalX(i, h),
                                e.getHistoricalY(i, h),
                                e.getHistoricalPressure(i, h),
                                e.getHistoricalEventTime(h));
                        }
                        XEngineNativeBridge.nativeTouch(
                            pointerId,
                            TOUCH_MOVE,
                            e.getX(i),
                            e.getY(i),
                            e.getPressure(i));
                    }
                    return true;
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_POINTER_UP:
                    XEngineNativeBridge.nativeTouch(
                        e.getPointerId(actionIndex),
                        TOUCH_END,
                        e.getX(actionIndex),
                        e.getY(actionIndex),
                        e.getPressure(actionIndex));
                    return true;
                case MotionEvent.ACTION_CANCEL:
                    for (int i = 0; i < e.getPointerCount(); i++) {
                        XEngineNativeBridge.nativeTouch(
                            e.getPointerId(i),
                            TOUCH_CANCEL,
                            e.getX(i),
                            e.getY(i),
                            e.getPressure(i));
                    }
                    return true;
                default:
                    return super.onTouchEvent(e);
            }
        }
    }

    private final class XEngineInputConnection extends BaseInputConnection {
        XEngineInputConnection(View targetView) {
            super(targetView, true);
        }

        @Override
        public boolean commitText(CharSequence text, int newCursorPosition) {
            if (playerCreated) {
                XEngineNativeBridge.nativeTextCommit(text != null ? text.toString() : "");
            }
            return true;
        }

        @Override
        public boolean setComposingText(CharSequence text, int newCursorPosition) {
            if (playerCreated) {
                XEngineNativeBridge.nativeTextComposing(text != null ? text.toString() : "", newCursorPosition);
            }
            return true;
        }

        @Override
        public boolean deleteSurroundingText(int beforeLength, int afterLength) {
            if (playerCreated) {
                XEngineNativeBridge.nativeTextDelete(beforeLength, afterLength);
            }
            return true;
        }

        @Override
        public boolean setSelection(int start, int end) {
            if (playerCreated) {
                XEngineNativeBridge.nativeTextSelection(start, end - start);
            }
            return true;
        }
    }
}
