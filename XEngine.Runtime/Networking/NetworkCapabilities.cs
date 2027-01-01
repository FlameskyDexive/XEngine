// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.Networking;

/// <summary>Public game-script transport protocols exposed by <c>XEngine.Runtime.Networking</c>.</summary>
public enum NetworkProtocol : byte
{
    WebSocket = 0,
    Tcp = 1,
    Udp = 2,
}

/// <summary>Runtime platform buckets reported by <see cref="NetworkCapabilities"/>.</summary>
public enum NetworkPlatform : byte
{
    Windows = 0,
    Linux = 1,
    MacOS = 2,
    Android = 3,
    iOS = 4,
    HarmonyOS = 5,
    Web = 6,
    Unknown = 255,
}

/// <summary>Describes whether a transport protocol is available on a given runtime platform and any constraints.</summary>
public readonly record struct NetworkProtocolSupport(
    NetworkPlatform Platform,
    NetworkProtocol Protocol,
    bool IsSupported,
    bool SupportsCustomHeaders,
    bool SupportsTls,
    string Notes);

/// <summary>
/// Runtime capability queries and platform support matrix for game networking protocols.
/// Call <see cref="IsSupported"/> before opening a connection on constrained targets (such as Web).
/// </summary>
public static class NetworkCapabilities
{
    private static readonly NetworkProtocolSupport[] s_matrix =
    [
        // Desktop
        new(NetworkPlatform.Windows, NetworkProtocol.WebSocket, true, true, true, "Full ClientWebSocket (ws/wss) support."),
        new(NetworkPlatform.Windows, NetworkProtocol.Tcp, true, false, false, "Full async TCP stream sockets."),
        new(NetworkPlatform.Windows, NetworkProtocol.Udp, true, false, false, "Full UDP datagram sockets (unicast/broadcast)."),

        new(NetworkPlatform.Linux, NetworkProtocol.WebSocket, true, true, true, "Full ClientWebSocket (ws/wss) support."),
        new(NetworkPlatform.Linux, NetworkProtocol.Tcp, true, false, false, "Full async TCP stream sockets."),
        new(NetworkPlatform.Linux, NetworkProtocol.Udp, true, false, false, "Full UDP datagram sockets (unicast/broadcast)."),

        new(NetworkPlatform.MacOS, NetworkProtocol.WebSocket, true, true, true, "Full ClientWebSocket (ws/wss) support."),
        new(NetworkPlatform.MacOS, NetworkProtocol.Tcp, true, false, false, "Full async TCP stream sockets."),
        new(NetworkPlatform.MacOS, NetworkProtocol.Udp, true, false, false, "Full UDP datagram sockets (unicast/broadcast)."),

        // Mobile
        new(NetworkPlatform.Android, NetworkProtocol.WebSocket, true, true, true, "Requires android.permission.INTERNET; cleartext ws:// may require networkSecurityConfig."),
        new(NetworkPlatform.Android, NetworkProtocol.Tcp, true, false, false, "Requires android.permission.INTERNET."),
        new(NetworkPlatform.Android, NetworkProtocol.Udp, true, false, false, "Requires android.permission.INTERNET."),

        new(NetworkPlatform.iOS, NetworkProtocol.WebSocket, true, true, true, "App Transport Security restricts non-TLS ws:// unless configured in Info.plist."),
        new(NetworkPlatform.iOS, NetworkProtocol.Tcp, true, false, false, "Supported; local-network access may require NSLocalNetworkUsageDescription."),
        new(NetworkPlatform.iOS, NetworkProtocol.Udp, true, false, false, "Supported; multicast/local-network access may require entitlements/Info.plist."),

        new(NetworkPlatform.HarmonyOS, NetworkProtocol.WebSocket, true, true, true, "Requires ohos.permission.INTERNET."),
        new(NetworkPlatform.HarmonyOS, NetworkProtocol.Tcp, true, false, false, "Requires ohos.permission.INTERNET."),
        new(NetworkPlatform.HarmonyOS, NetworkProtocol.Udp, true, false, false, "Requires ohos.permission.INTERNET."),

        // Web / WASM
        new(NetworkPlatform.Web, NetworkProtocol.WebSocket, true, false, true, "Backed by browser WebSocket; custom headers are disallowed by browsers and wss:// is required on HTTPS pages."),
        new(NetworkPlatform.Web, NetworkProtocol.Tcp, false, false, false, "Raw TCP sockets are blocked by browser/WASM sandboxes. Use WebSocket instead."),
        new(NetworkPlatform.Web, NetworkProtocol.Udp, false, false, false, "Raw UDP sockets are blocked by browser/WASM sandboxes. Use WebSocket instead."),
    ];

    /// <summary>Returns the current runtime platform classification.</summary>
    public static NetworkPlatform CurrentPlatform
    {
        get
        {
#if XENGINE_WEB
            return NetworkPlatform.Web;
#elif XENGINE_ANDROID
            return NetworkPlatform.Android;
#elif XENGINE_IOS
            return NetworkPlatform.iOS;
#elif XENGINE_HARMONYOS
            return NetworkPlatform.HarmonyOS;
#else
            if (OperatingSystem.IsBrowser()) return NetworkPlatform.Web;
            if (OperatingSystem.IsAndroid()) return NetworkPlatform.Android;
            if (OperatingSystem.IsIOS()) return NetworkPlatform.iOS;
            if (OperatingSystem.IsWindows()) return NetworkPlatform.Windows;
            if (OperatingSystem.IsMacOS()) return NetworkPlatform.MacOS;
            if (OperatingSystem.IsLinux()) return NetworkPlatform.Linux;
            return NetworkPlatform.Unknown;
#endif
        }
    }

    /// <summary>Returns the full static platform support table.</summary>
    public static ReadOnlySpan<NetworkProtocolSupport> GetSupportMatrix() => s_matrix;

    /// <summary>Returns capability details for <paramref name="protocol"/> on the current (or specified) platform.</summary>
    public static NetworkProtocolSupport GetSupportInfo(NetworkProtocol protocol, NetworkPlatform? platform = null)
    {
        NetworkPlatform target = platform ?? CurrentPlatform;
        for (int i = 0; i < s_matrix.Length; i++)
        {
            if (s_matrix[i].Platform == target && s_matrix[i].Protocol == protocol)
                return s_matrix[i];
        }

        return new NetworkProtocolSupport(
            target,
            protocol,
            IsSupported: protocol == NetworkProtocol.WebSocket || target != NetworkPlatform.Web,
            SupportsCustomHeaders: target != NetworkPlatform.Web,
            SupportsTls: protocol == NetworkProtocol.WebSocket,
            Notes: "Default platform entry.");
    }

    /// <summary>True if <paramref name="protocol"/> can be used on the current (or specified) platform.</summary>
    public static bool IsSupported(NetworkProtocol protocol, NetworkPlatform? platform = null)
        => GetSupportInfo(protocol, platform).IsSupported;

    /// <summary>Throws <see cref="PlatformNotSupportedException"/> if <paramref name="protocol"/> is unavailable on the current platform.</summary>
    public static void ThrowIfUnsupported(NetworkProtocol protocol)
    {
        NetworkProtocolSupport info = GetSupportInfo(protocol);
        if (!info.IsSupported)
            throw new PlatformNotSupportedException($"{protocol} is not supported on {info.Platform}: {info.Notes}");
    }
}
