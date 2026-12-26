// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;

using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Compiles and dispatches a single-source Unified Ray Tracing shader (<c>.urtshader</c> / HLSL)
/// against either <see cref="RayTracingBackend.Hardware"/> (<c>XENGINE_RT_HARDWARE</c>) or
/// <see cref="RayTracingBackend.Compute"/> (<c>XENGINE_RT_COMPUTE</c>).
/// </summary>
internal sealed class UnifiedRayTracingShader : IRayTracingShader
{
    private readonly ShaderVariant _variant;
    private readonly bool _ownsVariant;
    private bool _disposed;

    public RayTracingBackend Backend { get; }
    public string ShaderName { get; }
    public (uint X, uint Y, uint Z) ThreadGroupSize { get; }

    private UnifiedRayTracingShader(
        string shaderName,
        RayTracingBackend backend,
        ShaderVariant variant,
        bool ownsVariant)
    {
        ShaderName = shaderName;
        Backend = backend;
        _variant = variant;
        _ownsVariant = ownsVariant;
        CompiledShaderBytecode? bc = variant.Bytecode;
        ThreadGroupSize = bc != null
            ? (Math.Max(1u, bc.ComputeThreadsX), Math.Max(1u, bc.ComputeThreadsY), Math.Max(1u, bc.ComputeThreadsZ))
            : (8u, 8u, 1u);
    }

    internal static UnifiedRayTracingShader CompileFromSource(
        IGraphicsDevice device,
        RayTracingBackend backend,
        string name,
        string hlslSource,
        string entryPoint = "main",
        IReadOnlyDictionary<string, string>? extraDefines = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrWhiteSpace(hlslSource);

        string expandedSource = ExpandEmbeddedIncludes(hlslSource);
        var defines = new List<string>(extraDefines != null ? extraDefines.Count + 1 : 1);
        if (extraDefines != null)
        {
            foreach (KeyValuePair<string, string> kvp in extraDefines)
                defines.Add(string.IsNullOrEmpty(kvp.Value) ? kvp.Key : $"{kvp.Key}={kvp.Value}");
        }
        defines.Add(backend == RayTracingBackend.Hardware ? "XENGINE_RT_HARDWARE" : "XENGINE_RT_COMPUTE");

#if !XENGINE_MOBILE && !XENGINE_OFFLINE_SHADERS_ONLY
        IShaderCompiler compiler = new RuntimeSlangShaderCompiler();
        ShaderCompileResult compile = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = device.Backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = expandedSource,
            ComputeEntryPoint = string.IsNullOrWhiteSpace(entryPoint) ? "main" : entryPoint,
            ExtraDefines = defines,
            RequiresRayQuery = backend == RayTracingBackend.Hardware,
            ShaderName = name,
            PassName = "UnifiedRayTracing",
        });
        if (!compile.Success || compile.ComputeBytecode == null || compile.ComputeBytecode.Length == 0)
        {
            throw new InvalidOperationException(
                $"Failed to compile UnifiedRayTracing shader '{name}' for {device.Backend}/{backend}: {compile.ErrorMessage}");
        }
        var compiledBytecode = new CompiledShaderBytecode(
            ShaderLanguage.Hlsl,
            compile.Format,
            Array.Empty<byte>(),
            Array.Empty<byte>(),
            compile.BindingLayout,
            computeBytecode: compile.ComputeBytecode,
            computeThreadsX: compile.ComputeThreadsX,
            computeThreadsY: compile.ComputeThreadsY,
            computeThreadsZ: compile.ComputeThreadsZ);
        return new UnifiedRayTracingShader(name, backend, new ShaderVariant(compiledBytecode), ownsVariant: true);
#else
        throw new PlatformNotSupportedException(
            $"Runtime UnifiedRayTracing shader compilation from source ('{name}') is unavailable in offline-shaders-only builds.");
#endif
    }

    internal static UnifiedRayTracingShader FromShaderPass(
        RayTracingBackend backend,
        Shader shader,
        string passName = "RayTracing")
    {
        ArgumentNullException.ThrowIfNull(shader);
        ShaderPass pass = shader.GetPass(passName);
        if (!pass.HasCompute)
            throw new InvalidOperationException($"Shader '{shader.Name}' pass '{passName}' has no compute/raytracing stage.");

        var keywords = new Dictionary<string, bool>(1, StringComparer.Ordinal)
        {
            [backend == RayTracingBackend.Hardware ? "XENGINE_RT_HARDWARE" : "XENGINE_RT_COMPUTE"] = true,
        };
        if (!pass.TryGetVariant(keywords, out ShaderVariant variant) || variant == null)
            throw new InvalidOperationException($"Failed to resolve UnifiedRayTracing variant for '{shader.Name}/{passName}' ({backend}).");

        return new UnifiedRayTracingShader($"{shader.Name}/{passName}", backend, variant, ownsVariant: false);
    }

    public void SetBuffer(CommandBuffer cmd, string name, GraphicsBuffer buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetBuffer(name, buffer);
    }

    public void SetTexture(CommandBuffer cmd, string name, GraphicsTexture texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetTexture(name, texture);
    }

    public void SetStorageTexture(CommandBuffer cmd, string name, GraphicsTexture texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetStorageTexture(name, texture);
    }

    public void SetInt(CommandBuffer cmd, string name, int value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetInt(name, value);
    }

    public void SetFloat(CommandBuffer cmd, string name, float value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetFloat(name, value);
    }

    public void SetVector(CommandBuffer cmd, string name, Float4 value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetVector(name, value);
    }

    public void SetMatrix(CommandBuffer cmd, string name, Float4x4 value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetMatrix(name, value);
    }

    public void Dispatch(CommandBuffer cmd, IRayTracingAccelStruct accelStruct, uint width, uint height, uint depth = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(accelStruct);
        if (accelStruct.Backend != Backend)
        {
            throw new InvalidOperationException(
                $"RayTracingBackend mismatch: shader '{ShaderName}' was compiled for {Backend} but accelStruct uses {accelStruct.Backend}.");
        }
        if (width == 0 || height == 0 || depth == 0)
            return;

        cmd.SetComputeShader(_variant);
        accelStruct.Bind(cmd);

        uint groupsX = (width + ThreadGroupSize.X - 1u) / ThreadGroupSize.X;
        uint groupsY = (height + ThreadGroupSize.Y - 1u) / ThreadGroupSize.Y;
        uint groupsZ = (depth + ThreadGroupSize.Z - 1u) / ThreadGroupSize.Z;
        cmd.DispatchCompute(groupsX, groupsY, groupsZ);
    }

    internal static string ExpandEmbeddedIncludes(string source)
    {
        if (!source.Contains("#include", StringComparison.Ordinal))
            return source;

        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ExpandIncludesRecursive(source, included, depth: 0);
    }

    private static string ExpandIncludesRecursive(string source, HashSet<string> included, int depth)
    {
        if (depth > 8 || !source.Contains("#include", StringComparison.Ordinal))
            return source;

        var sb = new StringBuilder(source.Length + 4096);
        int pos = 0;
        while (pos < source.Length)
        {
            int lineEnd = source.IndexOf('\n', pos);
            int nextPos = lineEnd < 0 ? source.Length : lineEnd + 1;
            ReadOnlySpan<char> line = source.AsSpan(pos, nextPos - pos);
            ReadOnlySpan<char> trimmed = line.TrimStart();

            if (trimmed.StartsWith("#include", StringComparison.Ordinal))
            {
                int firstQuote = trimmed.IndexOf('"');
                int secondQuote = firstQuote >= 0 ? trimmed.Slice(firstQuote + 1).IndexOf('"') : -1;
                if (firstQuote >= 0 && secondQuote > 0)
                {
                    string incName = trimmed.Slice(firstQuote + 1, secondQuote).ToString();
                    string? resolved = TryReadEmbeddedInclude(incName);
                    if (resolved != null)
                    {
                        if (included.Add(incName))
                        {
                            sb.Append("// begin include ").AppendLine(incName);
                            sb.Append(ExpandIncludesRecursive(resolved, included, depth + 1));
                            sb.AppendLine();
                            sb.Append("// end include ").AppendLine(incName);
                        }
                        pos = nextPos;
                        continue;
                    }
                }
            }

            sb.Append(line);
            pos = nextPos;
        }
        return sb.ToString();
    }

    private static string? TryReadEmbeddedInclude(string includeName)
    {
        string normalized = includeName.Replace('\\', '/');
        bool hasExt = normalized.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".slang", StringComparison.OrdinalIgnoreCase);
        string withExt = hasExt ? normalized : normalized + ".hlsl";

        string[] candidates =
        [
            $"Assets/Defaults/{withExt}",
            withExt,
            $"Assets/Defaults/{normalized}",
            normalized,
        ];
        for (int i = 0; i < candidates.Length; i++)
        {
            try
            {
                return EmbeddedResources.ReadAllText(candidates[i]);
            }
            catch
            {
                // Try next embedded path candidate.
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsVariant)
            _variant.Dispose();
    }
}
