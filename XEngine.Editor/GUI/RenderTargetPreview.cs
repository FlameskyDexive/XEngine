using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;
using XEngine.Vector.Spatial;

namespace XEngine.Editor.GUI;

/// <summary>Maps a rendered camera target into Paper's top-down screen coordinates.</summary>
internal static class RenderTargetPreview
{
    // Keep camera output and screen-space overlays on the same linear blending path.
    // On Metal the attachment encodes on write and decodes when Paper samples it.
    internal static TextureImageFormat CameraColorFormat =>
        Graphics.Device?.Backend == GraphicsBackend.Metal && QualitySettings.ColorSpace == ColorSpace.Linear
            ? TextureImageFormat.Color4bSrgb
            : TextureImageFormat.Color4b;

    // Both the Paper brush and thumbnail readback consume the camera target in row order.
    // OpenGL/WebGL2 render targets store row 0 at the bottom. Metal's Y-reflected camera
    // projection leaves offscreen targets bottom-first. Vulkan, Direct3D 12, and WebGPU
    // camera targets store row 0 at the top. Imported textures and direct drawable
    // presentation do not use this path.
    internal static bool RequiresYFlip => IsBottomFirst(Graphics.Device?.Backend);
    private static bool IsBottomFirst(GraphicsBackend? backend) =>
        backend is GraphicsBackend.OpenGL or GraphicsBackend.WebGL2 or GraphicsBackend.Metal;

    internal static Transform2D Transform(float x, float y, float width, float height) =>
        Transform(x, y, width, height, Graphics.Device?.Backend ?? GraphicsBackend.OpenGL);

    internal static Transform2D Transform(float x, float y, float width, float height, GraphicsBackend backend)
    {
        bool flip = IsBottomFirst(backend);
        return Transform2D.CreateTranslation(x, flip ? y + height : y)
            * Transform2D.CreateScale(width, flip ? -height : height);
    }
}
