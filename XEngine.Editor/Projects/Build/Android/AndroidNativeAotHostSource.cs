// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Editor.Build.Android;

/// <summary>
/// Materializes the native C++ JNI host and Java Activity shell embedded in the Editor distribution.
/// </summary>
internal static class AndroidNativeAotHostSource
{
    internal const string AbiHeaderFileName = "xengine_android_player_abi.h";
    internal const string HostJniFileName = "xengine_android_host_jni.cpp";
    internal const string BridgeJavaFileName = "XEngineNativeBridge.java";
    internal const string MainActivityJavaFileName = "MainActivity.java";

    private const string ApplicationIdToken = "__XENGINE_APPLICATION_ID__";
    private const string AbiHeaderResource = "XEngine.Android.Native." + AbiHeaderFileName;
    private const string HostJniResource = "XEngine.Android.Native." + HostJniFileName;
    private const string BridgeJavaResource = "XEngine.Android.Native." + BridgeJavaFileName;
    private const string MainActivityJavaResource = "XEngine.Android.Native." + MainActivityJavaFileName;

    internal static async Task WriteToAsync(
        string projectRoot,
        string applicationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);

        string root = Path.GetFullPath(projectRoot);
        string nativeDir = Path.Combine(root, "Native");
        string bridgeDir = Path.Combine(root, "Java", "com", "xengine", "android");
        string activityDir = Path.Combine(
            root,
            "Java",
            applicationId.Replace('.', Path.DirectorySeparatorChar));

        Directory.CreateDirectory(nativeDir);
        Directory.CreateDirectory(bridgeDir);
        Directory.CreateDirectory(activityDir);

        await WriteTextAsync(
                Path.Combine(nativeDir, AbiHeaderFileName),
                ReadEmbeddedText(AbiHeaderResource),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(nativeDir, HostJniFileName),
                ReadEmbeddedText(HostJniResource),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(bridgeDir, BridgeJavaFileName),
                ReadEmbeddedText(BridgeJavaResource),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(activityDir, MainActivityJavaFileName),
                ReadEmbeddedText(MainActivityJavaResource).Replace(ApplicationIdToken, applicationId, StringComparison.Ordinal),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static string ReadEmbeddedText(string resourceName)
    {
        Assembly assembly = typeof(AndroidNativeAotHostSource).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
            throw new InvalidOperationException($"Missing embedded Android NativeAOT host resource: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
    {
        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";
        return File.WriteAllTextAsync(path, normalized, new UTF8Encoding(false), cancellationToken);
    }
}
