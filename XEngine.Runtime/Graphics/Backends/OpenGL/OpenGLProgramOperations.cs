// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Silk.NET.OpenGL;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>OpenGL shader compilation, linking, binding, and deletion kept behind the backend boundary.</summary>
internal static class OpenGLProgramOperations
{
    public static void Compile(GL gl, GraphicsProgram program)
    {
        program.Handle = gl.CreateProgram();

        string? fragment = program.PendingFragmentSource;
        if (fragment != null && fragment.Contains(FragmentBudget, StringComparison.Ordinal))
            fragment = ApplyFragmentBudget(fragment, gl.GetInteger(GLEnum.MaxTextureImageUnits));
        CompileAndAttach(gl, program, fragment, ShaderType.FragmentShader, "Fragment");
        CompileAndAttach(gl, program, program.PendingVertexSource, ShaderType.VertexShader, "Vertex");
        CompileAndAttach(gl, program, program.PendingGeometrySource, ShaderType.GeometryShader, "Geometry");

        gl.LinkProgram(program.Handle);
        string info = ReadProgramInfoLog(gl, program.Handle);
        gl.GetProgram(program.Handle, ProgramPropertyARB.LinkStatus, out int statusCode);
        if (statusCode != 1)
        {
            program.MarkCompilationFailed();
            gl.DeleteProgram(program.Handle);
            program.Handle = 0;
            throw new InvalidOperationException("Failed to Link Shader Program.\n" +
                info + "\n\nStatus Code: " + statusCode.ToString());
        }

        gl.Flush();
        gl.GetProgram(program.Handle, ProgramPropertyARB.ActiveUniforms, out int uniformCount);
        var samplingUniforms = new System.Collections.Generic.List<(string Uniform, string Texture)>();
        for (uint i = 0; i < uniformCount; i++)
        {
            string name = gl.GetActiveUniform(program.Handle, i, out int size, out UniformType type);
            if (size == 1 && type == UniformType.Float &&
                Rendering.TextureSamplingMetadata.TryGetTextureName(name, out string textureName))
                samplingUniforms.Add((name, textureName));
        }
        program.textureSamplingUniforms = samplingUniforms.ToArray();
        program.ClearPendingSources();
    }

    // Opt in at the shader's own directive, keeping #version and extension declarations first.
    // Some GL linkers count samplers even inside a constant-false GLSL branch.
    private const string FragmentBudget = "#ifndef XENGINE_FRAGMENT_TEXTURE_UNITS";

    internal static string ApplyFragmentBudget(string source, int units)
        => source.Replace(FragmentBudget,
            $"#define XENGINE_FRAGMENT_TEXTURE_UNITS {units}\n{FragmentBudget}", StringComparison.Ordinal);

    public static void Use(GL gl, GraphicsProgram? program)
    {
        if (program == null)
        {
            gl.UseProgram(0);
            GraphicsProgram.currentProgram = null;
            return;
        }

        if (GraphicsProgram.currentProgram != null && GraphicsProgram.currentProgram.Handle == program.Handle)
            return;

        gl.UseProgram(program.Handle);
        GraphicsProgram.currentProgram = program;
    }

    public static void Delete(GL gl, GraphicsProgram program)
    {
        if (program.Handle == 0)
            return;

        if (GraphicsProgram.currentProgram != null && GraphicsProgram.currentProgram.Handle == program.Handle)
            GraphicsProgram.currentProgram = null;
        gl.DeleteProgram(program.Handle);
        program.Handle = 0;
    }

    private static void CompileAndAttach(
        GL gl,
        GraphicsProgram program,
        string? source,
        ShaderType shaderType,
        string stageName)
    {
        if (string.IsNullOrEmpty(source))
            return;

        uint shader = gl.CreateShader(shaderType);
        gl.ShaderSource(shader, source);
        gl.CompileShader(shader);

        string info = ReadShaderInfoLog(gl, shader);
        gl.GetShader(shader, ShaderParameterName.CompileStatus, out int statusCode);
        if (statusCode != 1)
        {
            program.MarkCompilationFailed();
            gl.DeleteShader(shader);
            gl.DeleteProgram(program.Handle);
            program.Handle = 0;
            throw new InvalidOperationException($"Failed to Compile {stageName} Shader Source.\n" +
                info + "\n\nStatus Code: " + statusCode.ToString());
        }

        gl.AttachShader(program.Handle, shader);
        gl.DeleteShader(shader);
    }

    private static unsafe string ReadProgramInfoLog(GL gl, uint program)
    {
        try
        {
            gl.GetProgramInfoLog(program, out string log);
            if (!string.IsNullOrEmpty(log))
                return log;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Fall through to manual buffer read below.
        }

        try
        {
            gl.GetProgram(program, ProgramPropertyARB.InfoLogLength, out int len);
            if (len <= 0)
                return string.Empty;
            int cap = Math.Min(len + 1, 8192);
            byte[] buf = new byte[cap];
            fixed (byte* ptr = buf)
            {
                gl.GetProgramInfoLog(program, (uint)cap, out uint written, ptr);
                return written == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(buf, 0, (int)Math.Min(written, (uint)cap));
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    private static unsafe string ReadShaderInfoLog(GL gl, uint shader)
    {
        try
        {
            gl.GetShaderInfoLog(shader, out string log);
            if (!string.IsNullOrEmpty(log))
                return log;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Fall through to manual buffer read below.
        }

        try
        {
            gl.GetShader(shader, ShaderParameterName.InfoLogLength, out int len);
            if (len <= 0)
                return string.Empty;
            int cap = Math.Min(len + 1, 8192);
            byte[] buf = new byte[cap];
            fixed (byte* ptr = buf)
            {
                gl.GetShaderInfoLog(shader, (uint)cap, out uint written, ptr);
                return written == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(buf, 0, (int)Math.Min(written, (uint)cap));
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Silk.NET <c>GetShaderInfoLog</c> / <c>GetProgramInfoLog</c> call
    /// <c>string.Substring</c> with <c>length-1</c>. On WebGL2/wasm a zero-length
    /// log becomes <c>Substring(0, -1)</c> and throws. Empty log is success.
    /// </summary>
    private static string ReadInfoLog(Func<string> read)
    {
        try
        {
            return read() ?? string.Empty;
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }
}
