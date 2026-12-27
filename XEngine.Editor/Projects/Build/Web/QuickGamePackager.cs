// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

internal sealed record QuickGameSigningOptions(
    string? CertificatePemPath = null,
    string? PrivateKeyPemPath = null,
    bool AllowExternalEnvLookup = true);

/// <summary>
/// Clean-room OEM QuickGame RPK project generator for Xiaomi, OPPO, VIVO, Huawei, and Honor.
/// Emits vendor-compliant <c>manifest.json</c>, thin <c>main.js</c> entry, Xiaomi
/// <c>package.json</c> with <c>--include-file-ext</c> (preserving <c>.wasm</c>/<c>.br</c>/<c>.bin</c>),
/// and external certificate signing metadata without ever embedding private keys in the repository.
/// </summary>
internal static class QuickGamePackager
{
    internal const string CertificateEnvVar = "XENGINE_QUICKGAME_CERT_PEM";
    internal const string PrivateKeyEnvVar = "XENGINE_QUICKGAME_KEY_PEM";
    internal const string DefaultIncludeFileExtensions = ".wasm,.br,.bin,.json,.xshaderpack";

    private static readonly UTF8Encoding s_utf8NoBom = new(false);
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    internal static int ResolveMinPlatformVersion(WebSubTarget subTarget) => subTarget switch
    {
        WebSubTarget.XiaomiQuickGame => 1080,
        WebSubTarget.OppoQuickGame => 1076,
        WebSubTarget.VivoQuickGame => 1090,
        WebSubTarget.HuaweiQuickGame => 1078,
        WebSubTarget.HonorQuickGame => 1070,
        _ => 1070,
    };

    internal static void WriteInitialProjectFiles(
        string quickGameDirectory,
        MiniGamePlatformDescriptor descriptor,
        string applicationLabel,
        string packageId,
        string deviceOrientation,
        QuickGameSigningOptions? signing = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(quickGameDirectory);
        ArgumentNullException.ThrowIfNull(descriptor);

        Directory.CreateDirectory(quickGameDirectory);
        string orientation = string.IsNullOrWhiteSpace(deviceOrientation) ? "landscape" : deviceOrientation.Trim();
        string effectivePackage = string.IsNullOrWhiteSpace(packageId) ? descriptor.DefaultAppId : packageId.Trim();
        string effectiveName = string.IsNullOrWhiteSpace(applicationLabel) ? "XEngine" : applicationLabel.Trim();

        File.WriteAllText(
            Path.Combine(quickGameDirectory, "manifest.json"),
            CreateManifestJson(descriptor, effectiveName, effectivePackage, orientation, ["dotnet/", "cdn/"]),
            s_utf8NoBom);

        File.WriteAllText(
            Path.Combine(quickGameDirectory, "main.js"),
            CreateMainEntryJs(descriptor),
            s_utf8NoBom);

        if (descriptor.SubTarget == WebSubTarget.XiaomiQuickGame)
        {
            File.WriteAllText(
                Path.Combine(quickGameDirectory, "package.json"),
                CreateXiaomiPackageJson(effectiveName),
                s_utf8NoBom);
        }

        WriteSigningMetadata(quickGameDirectory, descriptor, signing);
    }

    internal static void RewriteManifestSubpackages(
        string quickGameDirectory,
        MiniGamePlatformDescriptor descriptor,
        IReadOnlyList<string> subpackageRoots,
        string deviceOrientation)
    {
        string path = Path.Combine(quickGameDirectory, "manifest.json");
        string orientation = string.IsNullOrWhiteSpace(deviceOrientation) ? "landscape" : deviceOrientation.Trim();
        JsonObject root;
        if (File.Exists(path))
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
        }
        else
        {
            root = JsonNode.Parse(CreateManifestJson(descriptor, "XEngine", descriptor.DefaultAppId, orientation, subpackageRoots)) as JsonObject
                ?? new JsonObject();
        }

        root["orientation"] = orientation;
        var subpackages = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < subpackageRoots.Count; i++)
        {
            string name = subpackageRoots[i].TrimEnd('/', '\\');
            if (string.IsNullOrEmpty(name) || !seen.Add(name))
                continue;
            subpackages.Add(CreateSubpackageNode(descriptor, name));
        }
        if (seen.Add("cdn"))
            subpackages.Add(CreateSubpackageNode(descriptor, "cdn"));

        root["subpackages"] = subpackages;
        File.WriteAllText(path, root.ToJsonString(s_jsonOptions), s_utf8NoBom);
    }

    internal static string CreateManifestJson(
        MiniGamePlatformDescriptor descriptor,
        string applicationLabel,
        string packageId,
        string orientation,
        IReadOnlyList<string> subpackageRoots)
    {
        var subs = new List<object>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < subpackageRoots.Count; i++)
        {
            string name = subpackageRoots[i].TrimEnd('/', '\\');
            if (string.IsNullOrEmpty(name) || !seen.Add(name))
                continue;
            subs.Add(CreateSubpackageObject(descriptor, name));
        }
        if (seen.Add("cdn"))
            subs.Add(CreateSubpackageObject(descriptor, "cdn"));

        var manifest = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["package"] = packageId,
            ["name"] = applicationLabel,
            ["versionName"] = "1.0.0",
            ["versionCode"] = 1,
            ["minPlatformVersion"] = ResolveMinPlatformVersion(descriptor.SubTarget),
            ["icon"] = "icon.png",
            ["orientation"] = orientation,
            ["type"] = "game",
            ["config"] = new { logLevel = "warn" },
            ["subpackages"] = subs,
        };
        return JsonSerializer.Serialize(manifest, s_jsonOptions);
    }

    internal static string CreateMainEntryJs(MiniGamePlatformDescriptor descriptor) =>
        $$"""
        // {{descriptor.DisplayName}} QuickGame RPK main entry (delegates to shared PAL + boot game.js).
        module.exports = require('./game.js');
        """;

    internal static string CreateXiaomiPackageJson(string applicationLabel) =>
        JsonSerializer.Serialize(
            new
            {
                name = SanitizeNpmName(applicationLabel),
                version = "1.0.0",
                description = "XEngine Xiaomi QuickGame RPK project",
                main = "main.js",
                scripts = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["build"] = $"quickgame build --include-file-ext {DefaultIncludeFileExtensions}",
                    ["release"] = $"quickgame release --include-file-ext {DefaultIncludeFileExtensions}",
                },
            },
            s_jsonOptions);

    internal static void WriteSigningMetadata(
        string quickGameDirectory,
        MiniGamePlatformDescriptor descriptor,
        QuickGameSigningOptions? signing)
    {
        string certPath = ResolvePath(signing?.CertificatePemPath, signing?.AllowExternalEnvLookup ?? true ? CertificateEnvVar : null);
        string keyPath = ResolvePath(signing?.PrivateKeyPemPath, signing?.AllowExternalEnvLookup ?? true ? PrivateKeyEnvVar : null);
        bool externalCertConfigured = !string.IsNullOrEmpty(certPath) && !string.IsNullOrEmpty(keyPath);

        // Record ONLY external path pointers & mode; never emit or persist private key material inside exports/repo.
        File.WriteAllText(
            Path.Combine(quickGameDirectory, "rpk-signing.json"),
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    vendor = descriptor.Id,
                    mode = externalCertConfigured ? "external-pem" : "ephemeral-temp-debug",
                    certificateConfigured = externalCertConfigured,
                    certificateEnvVar = CertificateEnvVar,
                    privateKeyEnvVar = PrivateKeyEnvVar,
                    note = "Provide release certificate/key via external paths or environment variables; never commit private keys to source control.",
                },
                s_jsonOptions),
            s_utf8NoBom);
    }

    private static JsonObject CreateSubpackageNode(MiniGamePlatformDescriptor descriptor, string name)
    {
        var obj = new JsonObject
        {
            ["name"] = name,
            ["root"] = name + "/",
        };
        if (descriptor.SubTarget is WebSubTarget.OppoQuickGame or WebSubTarget.HuaweiQuickGame or WebSubTarget.HonorQuickGame)
            obj["resource"] = name + "/";
        return obj;
    }

    private static object CreateSubpackageObject(MiniGamePlatformDescriptor descriptor, string name)
    {
        if (descriptor.SubTarget is WebSubTarget.OppoQuickGame or WebSubTarget.HuaweiQuickGame or WebSubTarget.HonorQuickGame)
        {
            return new
            {
                name,
                root = name + "/",
                resource = name + "/",
            };
        }
        return new
        {
            name,
            root = name + "/",
        };
    }

    private static string ResolvePath(string? explicitPath, string? envVar)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath.Trim();
        if (!string.IsNullOrWhiteSpace(envVar))
        {
            string? fromEnv = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(fromEnv))
                return fromEnv.Trim();
        }
        return string.Empty;
    }

    private static string SanitizeNpmName(string label)
    {
        var sb = new StringBuilder(label.Length);
        for (int i = 0; i < label.Length; i++)
        {
            char c = char.ToLowerInvariant(label[i]);
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')
                sb.Append(c);
            else if (c == '_' || c == ' ')
                sb.Append('-');
        }
        return sb.Length > 0 ? sb.ToString() : "xengine-quickgame";
    }
}
