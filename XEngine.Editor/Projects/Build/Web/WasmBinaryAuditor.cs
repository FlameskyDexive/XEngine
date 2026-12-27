// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

internal sealed record WasmBinaryAuditReport(
    string FilePath,
    bool IsBrotli,
    long CompressedBytes,
    long UncompressedBytes,
    bool HasValidMagic,
    bool HasExceptionSection,
    bool HasSimdFeature,
    IReadOnlyList<int> SectionIds,
    IReadOnlyList<string> TargetFeatures)
{
    internal void Enforce(WebSubTarget subTarget, string reportPath)
    {
        MiniGamePlatformDescriptor descriptor = MiniGamePlatformRegistry.Get(subTarget);
        var failures = new List<string>();
        if (!HasValidMagic)
            failures.Add("WASM magic header (\\0asm v1) is invalid");

        if (!descriptor.AllowWasmExceptionHandling && HasExceptionSection)
        {
            failures.Add(
                $"WASM binary contains Exception Handling Tag section (id=13), which {descriptor.DisplayName} rejects");
        }

        if (!descriptor.AllowSimd && HasSimdFeature)
        {
            failures.Add(
                $"{descriptor.DisplayName} WASM binary contains SIMD128 feature/opcodes, which {descriptor.DisplayName} containers reject");
        }

        if (failures.Count > 0)
        {
            throw new InvalidDataException(
                $"WASM binary audit failed for {subTarget}: {string.Join("; ", failures)}. Report: {reportPath}");
        }
    }
}

/// <summary>
/// Audits packaged <c>dotnet.native.wasm</c> / <c>.wasm.br</c> binaries for mini-game container
/// compatibility (valid magic, no Wasm Exception section 13, no SIMD on Douyin).
/// </summary>
internal static class WasmBinaryAuditor
{
    internal const string AuditReportFileName = "web-wasm-audit.json";

    internal static WasmBinaryAuditReport AuditFile(string wasmFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wasmFilePath);
        if (!File.Exists(wasmFilePath))
            throw new FileNotFoundException("WASM binary not found for audit.", wasmFilePath);

        byte[] raw = File.ReadAllBytes(wasmFilePath);
        bool isBrotli = wasmFilePath.EndsWith(".br", StringComparison.OrdinalIgnoreCase);
        byte[] wasmBytes = isBrotli ? DecompressBrotli(raw) : raw;
        return AuditBytes(wasmFilePath, isBrotli, raw.LongLength, wasmBytes);
    }

    internal static WasmBinaryAuditReport AuditBytes(
        string filePath,
        bool isBrotli,
        long compressedBytes,
        ReadOnlySpan<byte> wasm)
    {
        bool validMagic = wasm.Length >= 8
            && wasm[0] == 0x00 && wasm[1] == 0x61 && wasm[2] == 0x73 && wasm[3] == 0x6D
            && wasm[4] == 0x01 && wasm[5] == 0x00 && wasm[6] == 0x00 && wasm[7] == 0x00;

        var sectionIds = new List<int>();
        var targetFeatures = new List<string>();
        bool hasExceptionSection = false;
        bool hasSimdFeature = false;

        if (validMagic)
        {
            int pos = 8;
            while (pos < wasm.Length)
            {
                int sectionId = wasm[pos++];
                if (!TryReadVarUInt32(wasm, ref pos, out uint sectionSize))
                    break;
                int sectionEnd = pos + (int)sectionSize;
                if (sectionEnd < pos || sectionEnd > wasm.Length)
                    break;

                sectionIds.Add(sectionId);
                if (sectionId == 13) // Tag / Exception Handling section
                    hasExceptionSection = true;

                if (sectionId == 0) // Custom section
                {
                    InspectCustomSection(wasm.Slice(pos, (int)sectionSize), targetFeatures, ref hasSimdFeature);
                }

                pos = sectionEnd;
            }
        }

        return new WasmBinaryAuditReport(
            filePath,
            isBrotli,
            compressedBytes,
            wasm.Length,
            validMagic,
            hasExceptionSection,
            hasSimdFeature,
            sectionIds,
            targetFeatures);
    }

    internal static WasmBinaryAuditReport? AuditMiniGameAndWrite(
        string exportRoot,
        string miniGameDirectory,
        WebSubTarget subTarget)
    {
        string brPath = Path.Combine(miniGameDirectory, "wasm", "dotnet.native.wasm.br");
        string rawPath = Path.Combine(miniGameDirectory, "wasm", "dotnet.native.wasm");
        string? target = File.Exists(brPath) ? brPath : (File.Exists(rawPath) ? rawPath : null);
        if (target == null)
            return null;

        WasmBinaryAuditReport report = AuditFile(target);
        string verificationDir = Path.Combine(exportRoot, "verification");
        Directory.CreateDirectory(verificationDir);
        string reportPath = Path.Combine(verificationDir, AuditReportFileName);
        File.WriteAllText(
            reportPath,
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    subTarget = subTarget.ToString(),
                    filePath = Path.GetRelativePath(exportRoot, target).Replace('\\', '/'),
                    isBrotli = report.IsBrotli,
                    compressedBytes = report.CompressedBytes,
                    uncompressedBytes = report.UncompressedBytes,
                    hasValidMagic = report.HasValidMagic,
                    hasExceptionSection = report.HasExceptionSection,
                    hasSimdFeature = report.HasSimdFeature,
                    sectionIds = report.SectionIds,
                    targetFeatures = report.TargetFeatures,
                },
                new JsonSerializerOptions { WriteIndented = true }));

        report.Enforce(subTarget, reportPath);
        return report;
    }

    private static void InspectCustomSection(
        ReadOnlySpan<byte> payload,
        List<string> targetFeatures,
        ref bool hasSimdFeature)
    {
        int pos = 0;
        if (!TryReadVarUInt32(payload, ref pos, out uint nameLen))
            return;
        if (pos + (int)nameLen > payload.Length)
            return;

        string sectionName = Encoding.UTF8.GetString(payload.Slice(pos, (int)nameLen));
        pos += (int)nameLen;

        if (!string.Equals(sectionName, "target_features", StringComparison.Ordinal))
            return;

        if (!TryReadVarUInt32(payload, ref pos, out uint count))
            return;

        for (uint i = 0; i < count && pos < payload.Length; i++)
        {
            byte prefix = payload[pos++]; // '+' = 0x2B (used), '-' = 0x2D (disallowed), '=' = 0x3D (required)
            if (!TryReadVarUInt32(payload, ref pos, out uint featLen))
                break;
            if (pos + (int)featLen > payload.Length)
                break;

            string feat = Encoding.UTF8.GetString(payload.Slice(pos, (int)featLen));
            pos += (int)featLen;
            string entry = ((char)prefix) + feat;
            targetFeatures.Add(entry);
            if ((prefix == (byte)'+' || prefix == (byte)'=') &&
                feat.Contains("simd", StringComparison.OrdinalIgnoreCase))
            {
                hasSimdFeature = true;
            }
        }
    }

    private static byte[] DecompressBrotli(byte[] compressed)
    {
        using var input = new MemoryStream(compressed, writable: false);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private static bool TryReadVarUInt32(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        value = 0;
        int shift = 0;
        while (pos < data.Length && shift < 35)
        {
            byte b = data[pos++];
            value |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return true;
            shift += 7;
        }
        return false;
    }
}
