// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Silk.NET.OpenGL;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>OpenGL framebuffer creation and attachment binding kept behind the backend boundary.</summary>
internal static class OpenGLFramebufferOperations
{
    private static readonly GLEnum[] s_drawBuffers =
    [
        GLEnum.ColorAttachment0,  GLEnum.ColorAttachment1,  GLEnum.ColorAttachment2,
        GLEnum.ColorAttachment3,  GLEnum.ColorAttachment4,  GLEnum.ColorAttachment5,
        GLEnum.ColorAttachment6,  GLEnum.ColorAttachment7,  GLEnum.ColorAttachment8,
        GLEnum.ColorAttachment9,  GLEnum.ColorAttachment10, GLEnum.ColorAttachment11,
        GLEnum.ColorAttachment12, GLEnum.ColorAttachment13, GLEnum.ColorAttachment14,
        GLEnum.ColorAttachment15, GLEnum.ColorAttachment16, GLEnum.ColorAttachment17,
        GLEnum.ColorAttachment18, GLEnum.ColorAttachment19, GLEnum.ColorAttachment20,
        GLEnum.ColorAttachment21, GLEnum.ColorAttachment22, GLEnum.ColorAttachment23,
        GLEnum.ColorAttachment24, GLEnum.ColorAttachment25, GLEnum.ColorAttachment26,
        GLEnum.ColorAttachment27, GLEnum.ColorAttachment28, GLEnum.ColorAttachment29,
        GLEnum.ColorAttachment30, GLEnum.ColorAttachment31,
    ];

    private static readonly GLEnum[] s_drawBufferNone = [GLEnum.None];

    public static uint Create(GL gl, GraphicsFrameBuffer framebuffer, bool isWebGL2 = false)
    {
        uint handle = 0;
        bool complete = false;
        try
        {
            handle = gl.GenFramebuffer();
            if (handle == 0)
                throw new InvalidOperationException("OpenGL failed to generate a framebuffer.");
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, handle);

            GraphicsFrameBuffer.Attachment[] attachments = framebuffer.Attachments;
            int colorAttachmentCount = 0;
            for (int i = 0; i < attachments.Length; i++)
            {
                ref readonly GraphicsFrameBuffer.Attachment attachment = ref attachments[i];
                if (attachment.IsDepth)
                {
                    FramebufferAttachment depthAttachment = attachment.Texture.ImageFormat == TextureImageFormat.Depth24Stencil8
                        ? FramebufferAttachment.DepthStencilAttachment
                        : FramebufferAttachment.DepthAttachment;
                    TextureTarget depthTarget = !isWebGL2 && attachment.Texture.SampleCount > 1
                        ? TextureTarget.Texture2DMultisample
                        : TextureTarget.Texture2D;
                    gl.FramebufferTexture2D(FramebufferTarget.Framebuffer,
                        depthAttachment, depthTarget,
                        attachment.Texture.Handle, attachment.MipLevel);
                    continue;
                }
                TextureTarget textureTarget = attachment.IsCubeFace
                    ? TextureTarget.TextureCubeMapPositiveX + attachment.CubeFace
                    : OpenGLTextureOperations.GetTarget(attachment.Texture.Type);
                gl.FramebufferTexture2D(FramebufferTarget.Framebuffer,
                    FramebufferAttachment.ColorAttachment0 + colorAttachmentCount, textureTarget,
                    attachment.Texture.Handle, attachment.MipLevel);
                colorAttachmentCount++;
            }
            if (colorAttachmentCount > 0)
                gl.DrawBuffers((uint)colorAttachmentCount, s_drawBuffers);
            else if (attachments.Length > 0)
                gl.DrawBuffers(1, s_drawBufferNone);
            GLEnum status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if (status != GLEnum.FramebufferComplete)
                throw new InvalidOperationException($"OpenGL framebuffer {handle} is incomplete: {status}.");
            complete = true;
            return handle;
        }
        finally
        {
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            if (!complete && handle != 0) gl.DeleteFramebuffer(handle);
        }
    }
}
