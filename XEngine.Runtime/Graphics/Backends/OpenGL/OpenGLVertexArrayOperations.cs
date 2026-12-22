// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Silk.NET.OpenGL;

using static XEngine.Runtime.VertexFormat;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>OpenGL vertex-array creation and attribute binding kept behind the backend boundary.</summary>
internal static unsafe class OpenGLVertexArrayOperations
{
    public static uint Create(GL gl, GraphicsVertexArray vertexArray)
    {
        uint handle = 0;
        bool complete = false;
        try
        {
            handle = gl.GenVertexArray();
            if (handle == 0) throw new InvalidOperationException("OpenGL failed to generate a vertex array.");
            gl.BindVertexArray(handle);
            VertexFormat format = vertexArray.Format;
            for (int i = 0; i < format.Streams.Length; i++)
            {
                VertexFormat.VertexStream stream = format.Streams[i];
                gl.BindBuffer(BufferTargetARB.ArrayBuffer, vertexArray.VertexBuffers[i].Handle);
                BindFormat(gl, format, stream.SourceStream);
            }
            if (vertexArray.InstanceFormat != null && vertexArray.InstanceBuffer != null)
            {
                gl.BindBuffer(BufferTargetARB.ArrayBuffer, vertexArray.InstanceBuffer.Handle);
                if (vertexArray.InstanceFormat.Streams.Length != 1)
                    throw new NotSupportedException("OpenGL instance input currently supports one vertex-buffer stream.");
                BindFormat(gl, vertexArray.InstanceFormat, vertexArray.InstanceFormat.Streams[0].SourceStream);
            }
            if (vertexArray.Indices != null)
                gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, vertexArray.Indices.Handle);
            complete = true;
            return handle;
        }
        finally
        {
            gl.BindVertexArray(0);
            if (!complete && handle != 0) gl.DeleteVertexArray(handle);
        }
    }

    private static void BindFormat(GL gl, VertexFormat format, byte sourceStream)
    {
        uint stride = checked((uint)format.GetStreamStride(sourceStream));
        for (int i = 0; i < format.Elements.Length; i++)
        {
            Element element = format.Elements[i];
            if (element.Stream != sourceStream) continue;
            uint index = element.Semantic;
            gl.EnableVertexAttribArray(index);
            void* offset = (void*)element.Offset;
            if (element.Type == VertexType.Float || element.Normalized)
            {
                gl.VertexAttribPointer(
                    index,
                    element.Count,
                    (GLEnum)element.Type,
                    element.Normalized,
                    stride,
                    offset);
            }
            else
            {
                gl.VertexAttribIPointer(
                    index,
                    element.Count,
                    (GLEnum)element.Type,
                    stride,
                    offset);
            }

            if (element.Divisor > 0)
                gl.VertexAttribDivisor(index, (uint)element.Divisor);
        }
    }
}
