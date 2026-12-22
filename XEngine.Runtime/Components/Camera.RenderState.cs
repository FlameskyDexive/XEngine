using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

public partial class Camera
{
    internal void SetPreviousRenderMatrix(Float4x4 matrix, bool valid)
    {
        _previousViewProjectionMatrix = matrix;
        _hasPreviousViewProjectionMatrix = valid;
    }

    // Explicit render-derived state, not a copy of authored camera settings or component identity.
    // Restoring backing fields preserves the distinction between automatic and custom projection.
    internal readonly struct RenderState
    {
        private readonly RenderTexture? _target;
        private readonly Rect _viewrect;
        private readonly float _aspect;
        private readonly bool _customAspect;
        private readonly Float4x4 _projection;
        private readonly bool _customProjection;
        private readonly Float4x4 _nonJittered;
        private readonly bool _customNonJittered;
        private readonly Float4x4 _view;
        private readonly Float4x4 _previous;
        private readonly bool _hasPrevious;
        private readonly uint _width, _height, _rectWidth, _rectHeight;
        private readonly int _rectX, _rectY;

        internal RenderState(Camera camera)
        {
            _target = camera.Target;
            _viewrect = camera.Viewrect;
            _aspect = camera._aspect;
            _customAspect = camera._customAspect;
            _projection = camera._projectionMatrix;
            _customProjection = camera._customProjectionMatrix;
            _nonJittered = camera._nonJitteredProjectionMatrix;
            _customNonJittered = camera._customNonJitteredProjectionMatrix;
            _view = camera.ViewMatrix;
            _previous = camera._previousViewProjectionMatrix;
            _hasPrevious = camera._hasPreviousViewProjectionMatrix;
            _width = camera.PixelWidth;
            _height = camera.PixelHeight;
            _rectX = camera.PixelRectX;
            _rectY = camera.PixelRectY;
            _rectWidth = camera.PixelRectWidth;
            _rectHeight = camera.PixelRectHeight;
        }

        internal void Restore(Camera camera)
        {
            camera.Target = _target;
            camera.Viewrect = _viewrect;
            camera._aspect = _aspect;
            camera._customAspect = _customAspect;
            camera._projectionMatrix = _projection;
            camera._customProjectionMatrix = _customProjection;
            camera._nonJitteredProjectionMatrix = _nonJittered;
            camera._customNonJitteredProjectionMatrix = _customNonJittered;
            camera.ViewMatrix = _view;
            camera.PixelWidth = _width;
            camera.PixelHeight = _height;
            camera.PixelRectX = _rectX;
            camera.PixelRectY = _rectY;
            camera.PixelRectWidth = _rectWidth;
            camera.PixelRectHeight = _rectHeight;
            camera.SetPreviousRenderMatrix(_previous, _hasPrevious);
        }
    }
}
