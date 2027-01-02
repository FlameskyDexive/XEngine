// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

package com.xengine.android;

import android.app.Activity;
import android.content.pm.ActivityInfo;
import android.content.res.AssetFileDescriptor;
import android.content.res.AssetManager;
import android.content.res.Resources;
import android.view.Surface;
import android.view.WindowManager;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;

/** Fixed-package JNI bridge consumed by libxengine_host.so regardless of ApplicationId. */
public final class XEngineNativeBridge {
    /** Callbacks implemented by the host Activity to handle UI-thread IME and frame-rate hints. */
    public interface HostUiCallbacks {
        void applySoftKeyboard(boolean visible, int androidInputType);
        void applyTargetFrameRate(int targetFps);
    }

    private static volatile HostUiCallbacks hostUiCallbacks;

    static {
        System.loadLibrary("xengine_player");
        System.loadLibrary("xengine_host");
    }

    private XEngineNativeBridge() {}

    public static void setHostUiCallbacks(HostUiCallbacks callbacks) {
        hostUiCallbacks = callbacks;
    }

    public static native boolean nativeCreate(
        Activity activity,
        AssetManager assetManager,
        String filesDir,
        String cacheDir,
        String noBackupDir);

    public static native boolean nativeAttachSurface(Surface surface, int width, int height);
    public static native void nativeResizeSurface(int width, int height);
    public static native void nativeDetachSurface();
    public static native void nativeSetResumed(boolean resumed);
    public static native void nativeTick(long frameTimeNanos);
    public static native void nativeUpdateInputViewSize(int width, int height);
    public static native void nativeUpdateWindowInsets(
        int left, int top, int right, int bottom, int viewWidth, int viewHeight);
    public static native void nativeFocusChanged(boolean focused);
    public static native void nativeTouch(int pointerId, int action, float x, float y, float pressure);
    public static native void nativeTouchHistory(
        int pointerId, float x, float y, float pressure, long eventTimeMs);
    public static native boolean nativeKey(int keyCode, boolean pressed);
    public static native boolean nativeHardwareChar(int unicodeChar, boolean pressed);
    public static native void nativeTextCommit(String text);
    public static native void nativeTextComposing(String text, int cursorPosition);
    public static native void nativeTextDelete(int beforeLength, int afterLength);
    public static native void nativeTextSelection(int start, int length);
    public static native boolean nativeBack();
    public static native boolean nativeGamepadConnected(int deviceId, boolean connected);
    public static native boolean nativeGamepadButton(int deviceId, int keyCode, boolean pressed);
    public static native boolean nativeGamepadMotion(
        int deviceId,
        float leftX,
        float leftY,
        float rightX,
        float rightY,
        float leftTrigger,
        float rightTrigger,
        float hatX,
        float hatY);
    public static native boolean nativeInitializeAudio(int sampleRate, int framesPerBuffer);
    public static native void nativeAudioFocusChanged(int focusChange);
    public static native void nativeAudioRouteChanged(int deviceType, int sampleRate, int framesPerBuffer);
    public static native void nativeDestroy();

    /**
     * Invoked from libxengine_host.so to open res/raw/android_vulkan.xshaderpack as a zero-copy
     * detached POSIX file descriptor slice { fd, startOffset, length }. Returns null when the raw
     * resource is missing or compressed, in which case the host falls back to readShaderPackage.
     */
    public static long[] openShaderPackageFd(Activity activity) {
        if (activity == null) {
            return null;
        }
        Resources resources = activity.getResources();
        int resId = resources.getIdentifier("android_vulkan", "raw", activity.getPackageName());
        if (resId == 0) {
            return null;
        }
        AssetFileDescriptor afd = null;
        try {
            afd = resources.openRawResourceFd(resId);
            if (afd == null || afd.getParcelFileDescriptor() == null) {
                return null;
            }
            long startOffset = afd.getStartOffset();
            long length = afd.getLength();
            if (startOffset < 0 || length <= 0) {
                return null;
            }
            int fd = afd.getParcelFileDescriptor().detachFd();
            return new long[] { (long) fd, startOffset, length };
        } catch (Throwable ignored) {
            return null;
        } finally {
            if (afd != null) {
                try {
                    afd.close();
                } catch (Throwable ignored) {
                }
            }
        }
    }

    /** Invoked from libxengine_host.so to read res/raw/android_vulkan.xshaderpack without R.java. */
    public static byte[] readShaderPackage(Activity activity) {
        if (activity == null) {
            return null;
        }
        Resources resources = activity.getResources();
        int resId = resources.getIdentifier("android_vulkan", "raw", activity.getPackageName());
        if (resId == 0) {
            return null;
        }
        try (InputStream stream = resources.openRawResource(resId)) {
            ByteArrayOutputStream buffer = new ByteArrayOutputStream(64 * 1024);
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = stream.read(chunk)) != -1) {
                buffer.write(chunk, 0, read);
            }
            return buffer.toByteArray();
        } catch (Throwable ignored) {
            return null;
        }
    }

    /** Invoked from libxengine_host.so to toggle FLAG_KEEP_SCREEN_ON on the UI thread. */
    public static void applyKeepScreenOn(final Activity activity, final boolean enabled) {
        if (activity == null) {
            return;
        }
        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                if (enabled) {
                    activity.getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                } else {
                    activity.getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                }
            }
        });
    }

    /** Invoked from libxengine_host.so to apply XEngine ScreenOrientation + auto-rotate policy. */
    public static void applyPreferredOrientation(final Activity activity, final int packed) {
        if (activity == null) {
            return;
        }
        final int requested = packed & 0xFF;
        final boolean allowPortrait = (packed & (1 << 8)) != 0;
        final boolean allowPortraitUpsideDown = (packed & (1 << 9)) != 0;
        final boolean allowLandscapeLeft = (packed & (1 << 10)) != 0;
        final boolean allowLandscapeRight = (packed & (1 << 11)) != 0;

        final int androidOrientation;
        switch (requested) {
            case 1: // Portrait
                androidOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT;
                break;
            case 2: // PortraitUpsideDown
                androidOrientation = ActivityInfo.SCREEN_ORIENTATION_REVERSE_PORTRAIT;
                break;
            case 3: // LandscapeLeft
                androidOrientation = ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE;
                break;
            case 4: // LandscapeRight
                androidOrientation = ActivityInfo.SCREEN_ORIENTATION_REVERSE_LANDSCAPE;
                break;
            case 5: // AutoRotation
                boolean anyPortrait = allowPortrait || allowPortraitUpsideDown;
                boolean anyLandscape = allowLandscapeLeft || allowLandscapeRight;
                if (anyPortrait && anyLandscape) {
                    androidOrientation = ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR;
                } else if (anyLandscape) {
                    androidOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE;
                } else if (anyPortrait) {
                    androidOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT;
                } else {
                    androidOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED;
                }
                break;
            default:
                androidOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED;
                break;
        }

        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                activity.setRequestedOrientation(androidOrientation);
            }
        });
    }

    /** Invoked from libxengine_host.so to show or hide the Android soft keyboard on the UI thread. */
    public static void applySoftKeyboard(final Activity activity, final boolean visible, final int androidInputType) {
        final HostUiCallbacks callbacks = hostUiCallbacks;
        if (activity == null || callbacks == null) {
            return;
        }
        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                callbacks.applySoftKeyboard(visible, androidInputType);
            }
        });
    }

    /** Invoked from libxengine_host.so to apply an API 30+ Surface.setFrameRate hint on the UI thread. */
    public static void applyTargetFrameRate(final Activity activity, final int targetFps) {
        final HostUiCallbacks callbacks = hostUiCallbacks;
        if (activity == null || callbacks == null) {
            return;
        }
        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                callbacks.applyTargetFrameRate(targetFps);
            }
        });
    }
}
