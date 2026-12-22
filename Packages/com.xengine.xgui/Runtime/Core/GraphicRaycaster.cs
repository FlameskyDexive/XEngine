using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Package-owned UGUI-compatible GraphicRaycaster attached to a <see cref="GameCanvas"/>.
/// Controls back-face culling (<see cref="IgnoreReversedGraphics"/>), blocking objects, and
/// per-canvas raycast participation via the host <see cref="IUICanvasRaycaster"/> contract.
/// </summary>
[AddComponentMenu("UI/Graphic Raycaster")]
[RequireComponent(typeof(GameCanvas))]
public class GraphicRaycaster : MonoBehaviour, IUICanvasRaycaster
{
    [SerializeField] private bool _ignoreReversedGraphics = true;
    [SerializeField] private GraphicBlockingObjects _blockingObjects = GraphicBlockingObjects.None;
    [SerializeField] private int _blockingMask = -1;

    public bool IgnoreReversedGraphics
    {
        get => _ignoreReversedGraphics;
        set => _ignoreReversedGraphics = value;
    }

    public GraphicBlockingObjects BlockingObjects
    {
        get => _blockingObjects;
        set => _blockingObjects = value;
    }

    public int BlockingMask
    {
        get => _blockingMask;
        set => _blockingMask = value;
    }

    /// <summary>Owning GameCanvas on this GameObject.</summary>
    public GameCanvas? Canvas => GetComponent<GameCanvas>();

    /// <summary>
    /// Performs a hit-test against this raycaster's scene using <see cref="UIRaycaster"/> and
    /// appends matching hits belonging to this canvas into <paramref name="results"/>.
    /// </summary>
    public void Raycast(PointerEventData eventData, List<UIRaycaster.Hit> results)
    {
        if (!EnabledInHierarchy || eventData == null || results == null) return;
        GameCanvas? canvas = Canvas;
        if (canvas == null || !canvas.EnabledInHierarchy) return;

        Float2 winSize = EventSystem.LastWindowSize;
        if (winSize.X <= 0f || winSize.Y <= 0f)
            winSize = GameCanvas.ScreenSizeOverride ?? canvas.ReferenceResolution;

        if (UIRaycaster.TryPick(GameObject.Scene, eventData.Position, winSize, out UIRaycaster.Hit hit)
            && ReferenceEquals(hit.Canvas, canvas))
        {
            results.Add(hit);
        }
    }
}
