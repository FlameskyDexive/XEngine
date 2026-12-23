using XEngine.Runtime;
using XEngine.Runtime.RHI;
using XEngine.Vector.Spatial;

namespace XEngine.Editor.GUI;

/// <summary>Maps a rendered camera target into Paper's top-down screen coordinates.</summary>
internal static class RenderTargetPreview
{
    // Both the Paper brush and thumbnail readback consume the camera target in row order.
    // Metal's Y-reflected camera projection leaves offscreen targets bottom-first.
    // Imported textures and direct drawable presentation do not use this path.
    internal static bool RequiresYFlip => IsBottomFirst(Graphics.Device?.Backend);
    private static bool IsBottomFirst(GraphicsBackend? backend) =>
        backend is GraphicsBackend.Direct3D12 or GraphicsBackend.OpenGL or GraphicsBackend.Metal;

    internal static Transform2D Transform(float x, float y, float width, float height) =>
        Transform(x, y, width, height, Graphics.Device?.Backend ?? GraphicsBackend.OpenGL);

    internal static Transform2D Transform(float x, float y, float width, float height, GraphicsBackend backend)
    {
        bool flip = IsBottomFirst(backend);
        return Transform2D.CreateTranslation(x, flip ? y + height : y)
            * Transform2D.CreateScale(width, flip ? -height : height);
    }
}
