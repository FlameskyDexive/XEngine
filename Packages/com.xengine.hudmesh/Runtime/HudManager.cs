using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Hudmesh;

/// <summary>
/// Owns every world-space HUD, combines them into one dynamic mesh per material, and submits
/// the meshes as <see cref="MeshRenderable"/>s during <see cref="OnRenderCollect"/>. Port of
/// UnityHUD's HUDManager; UnityHUD's vertex-shader billboard expansion is done on the CPU
/// here against the camera basis, which keeps frustum culling correct for free.
/// </summary>
[AddComponentMenu("Hudmesh/Hud Manager")]
public sealed class HudManager : MonoBehaviour
{
    /// <summary>World units one layout pixel spans at scale 1 (matches UnityHUD's PPU and TextMeshComponent's default).</summary>
    public const float DefaultPixelsPerUnit = 100f;

    public static HudManager? Instance { get; private set; }

    public HudSpriteTable Sprites { get; private set; } = new();

    /// <summary>Active configuration (hot-swappable via <see cref="ChangeConfig"/>).</summary>
    public HudmeshConfig Config { get; private set; } = new();

    public float PixelsPerUnit = DefaultPixelsPerUnit;

    /// <summary>
    /// Optional distance-compensated scaling (in meters). When &gt; 0, each HUD scales by
    /// clamp(cameraDistance / ReferenceDistance, MinDistanceScale, MaxDistanceScale) so
    /// overhead bars and floating numbers stay crisp and screen-proportioned across camera zoom.
    /// Zero preserves pure fixed-world-size scaling.
    /// </summary>
    public float ReferenceDistance = 0f;
    public float MinDistanceScale = 0.65f;
    public float MaxDistanceScale = 2.4f;

    /// <summary>Vertical gap each sprite slot contributes to the stack (kept in sync with the config).</summary>
    public float SpriteLineGap => Config.SpriteLineGap;

    /// <summary>Vertical gap each text slot contributes to the stack.</summary>
    public float TextLineGap => Config.TextLineGap;

    /// <summary>
    /// false (default) draws sprites with <c>Hudmesh/SpriteTop</c> (ZTest Off — always on top,
    /// the UnityHUD default); true uses <c>Hudmesh/SpriteOccluded</c> (ZTest LEqual). Text is
    /// always depth-tested (UnityHUD parity).
    /// </summary>
    public bool OccludeByScene;

    /// <summary>Global toggle — hides every HUD without destroying them (cutscenes).</summary>
    public bool Active = true;

    /// <summary>
    /// Number of render frames between HUD mesh rebuilds. The default is 1 (every frame). A busy
    /// battle scene may opt into 2 (30 Hz); cached renderable proxies are still submitted every
    /// frame, while simulation and actor updates remain frame-rate driven.
    /// </summary>
    public int RenderFrameInterval = 1;

    /// <summary>Floating-number styles indexable by <see cref="Hud.PopNumber"/> (UnityHUD config.NumberTypes).</summary>
    public IReadOnlyList<HudNumberStyle> NumberStyles => Config.NumberStyles;

    /// <summary>Hot-swaps the active configuration (UnityHUD ChangeConfig); existing HUDs restyle on their next update.</summary>
    public void ChangeConfig(HudmeshConfig config)
    {
        Config = config ?? new HudmeshConfig();
    }

    private Camera? _lastCamera; // most recent render camera; used for camera-space spawn offsets

    internal Camera? ResolveCamera() => _lastCamera;

    private readonly Dictionary<long, Hud> _huds = new();
    private readonly List<HudObject> _objects = new();
    private readonly List<HudObject> _sorted = new();
    private readonly List<HudMeshData?> _meshData = new(); // [0] = font (text milestone), [1..N] = textures
    // Mesh/Material/PropertyState are retained by HudMeshData for the manager lifetime. Reuse
    // the renderable proxy per material slot instead of allocating one on every camera collect;
    // the command encoder snapshots the property state after SealAndUpload, so this is safe for
    // the next frame and keeps HUD collection allocation-free in steady state.
    private readonly List<MeshRenderable?> _renderableCache = new();
    private readonly List<IRenderable> _cachedRenderables = new();
    private readonly Dictionary<Texture2D, int> _textureSlots = new();
    private int _renderFrameCounter;

    public static HudManager Init(HudSpriteTable? sprites = null)
    {
        if (Instance is not null)
        {
            if (sprites is not null)
                Instance.Sprites = sprites;
            return Instance;
        }

        HudManager manager = new GameObject("HudManager").AddComponent<HudManager>();
        if (sprites is not null)
            manager.Sprites = sprites;
        Instance = manager;
        return manager;
    }

    public Hud CreateHud(long id)
    {
        if (_huds.TryGetValue(id, out Hud? existing))
        {
            Debug.LogWarning($"[hudmesh] HUD id {id} already exists; returning the existing handle.");
            return existing;
        }

        Hud hud = new(id) { Manager = this };
        _huds.Add(id, hud);
        return hud;
    }

    public bool DeleteHud(long id)
    {
        if (!_huds.Remove(id, out Hud? hud))
            return false;
        if (hud.Object is not null)
        {
            hud.Object.Release();
            HudPool<HudObject>.Push(hud.Object);
            _objects.Remove(hud.Object);
            hud.Object = null;
        }
        hud.Manager = null;
        return true;
    }

    internal void Attach(Hud hud, Transform target, Float3 worldOffset, Float2 pixelOffset)
    {
        HudObject obj = hud.Object ?? HudPool<HudObject>.Pop();
        obj.Init(this, hud.Id, target, worldOffset, pixelOffset);
        if (hud.Object is null)
        {
            hud.Object = obj;
            _objects.Add(obj);
        }
    }

    internal void AttachAtPosition(Hud hud, Float3 worldPosition, Float3 worldOffset, Float2 pixelOffset)
    {
        HudObject obj = hud.Object ?? HudPool<HudObject>.Pop();
        obj.InitAtPosition(this, hud.Id, worldPosition, worldOffset, pixelOffset);
        if (hud.Object is null)
        {
            hud.Object = obj;
            _objects.Add(obj);
        }
    }

    private Hud? _worldNumberHost;

    /// <summary>
    /// Pops a floating damage number at an arbitrary world position (for GPU-crowd units or AoE
    /// hits that do not carry a persistent <see cref="Hud"/> handle).
    /// </summary>
    public void PopWorldNumber(int styleIndex, int number, Float3 worldPosition, Float3 cameraOffset = default)
    {
        if (styleIndex < 0 || styleIndex >= Config.NumberStyles.Count)
            return;
        if (_worldNumberHost is null || _worldNumberHost.Object is null)
        {
            _worldNumberHost = CreateHud(long.MinValue + 1).InitAtPosition(worldPosition, Float3.Zero);
        }
        else
        {
            _worldNumberHost.SetWorldPosition(worldPosition);
        }
        _worldNumberHost.PopNumber(styleIndex, number, cameraOffset);
    }

    /// <summary>Assigns (lazily) the combined-mesh slot for a sprite's texture. Slot 0 stays reserved for the font.</summary>
    internal int ResolveMaterialSlot(HudSpriteInfo sprite)
    {
        if (sprite.Texture is null)
            return -1;
        if (_textureSlots.TryGetValue(sprite.Texture, out int slot))
            return slot;

        slot = _meshData.Count;
        if (slot == 0)
        {
            _meshData.Add(null); // reserve slot 0 for the SDF font material
            slot = 1;
        }
        _meshData.Add(CreateMeshData(sprite.Texture));
        _textureSlots[sprite.Texture] = slot;
        return slot;
    }

    private Material? _fontMaterial;

    /// <summary>Creates the slot-0 combined mesh (shared SDF font material) on first text use.</summary>
    internal void EnsureFontSlot()
    {
        if (_meshData.Count == 0)
            _meshData.Add(null);
        if (_meshData[0] is not null)
            return;

        _fontMaterial ??= new Material(Shader.LoadDefault(DefaultShader.DefaultTextMesh));
        _meshData[0] = new HudMeshData { Texture = null, Material = _fontMaterial };
    }

    private HudMeshData CreateMeshData(Texture2D texture)
    {
        Shader shader = OccludeByScene
            ? HudmeshAssetLibrary.LoadSpriteOccludedShader()
            : HudmeshAssetLibrary.LoadSpriteTopShader();
        return new HudMeshData
        {
            Texture = texture,
            Material = new Material(shader),
        };
    }

    public override void LateUpdate()
    {
        float now = Time.TimeSinceStartup;
        for (int i = 0; i < _objects.Count; i++)
            _objects[i].Tick(now);
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        _lastCamera = camera;
        if (!Active || _objects.Count == 0)
        {
            _cachedRenderables.Clear();
            _renderFrameCounter = 0;
            return;
        }

        int interval = Math.Max(1, RenderFrameInterval);
        if (interval > 1 && _cachedRenderables.Count > 0
            && (++_renderFrameCounter % interval) != 0)
        {
            for (int i = 0; i < _cachedRenderables.Count; i++)
                renderables.Add(_cachedRenderables[i]);
            return;
        }
        _renderFrameCounter = 0;

        _lastCamera = camera;

        // Painter's sort, far → near, so overlapping quads inside one combined mesh layer correctly.
        Float3 cameraPosition = camera.Transform.Position;
        Frustum cameraFrustum = Frustum.FromMatrix(camera.ProjectionMatrix * camera.ViewMatrix);
        _sorted.Clear();
        for (int i = 0; i < _objects.Count; i++)
        {
            HudObject obj = _objects[i];
            Float3 rolePosition = obj.RolePos;
            AABB hudBounds = new(rolePosition - new Float3(1f, 2f, 1f),
                rolePosition + new Float3(1f, 2f, 1f));
            if (!cameraFrustum.Intersects(hudBounds))
                continue;
            Float3 delta = obj.RolePos - cameraPosition;
            obj.SortKey = delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z;
            if (obj.HasVisibleContent)
                _sorted.Add(obj);
        }
        if (_sorted.Count == 0)
        {
            _cachedRenderables.Clear();
            return;
        }
        _sorted.Sort(static (a, b) => b.SortKey.CompareTo(a.SortKey));

        float unit = 1f / float.Max(0.0001f, PixelsPerUnit);
        Float3 camRight = camera.Transform.Right;
        Float3 camUp = camera.Transform.Up;
        HudFillContext baseContext = new()
        {
            RightStep = camRight * unit,
            UpStep = camUp * unit,
        };

        int outputStart = renderables.Count;
        for (int i = 0; i < _meshData.Count; i++)
            _meshData[i]?.BeginFrame();

        bool useDistanceScale = ReferenceDistance > 0.001f;
        for (int i = 0; i < _sorted.Count; i++)
        {
            HudObject obj = _sorted[i];
            if (useDistanceScale)
            {
                float dist = MathF.Sqrt((float)obj.SortKey);
                float scale = float.Clamp(dist / ReferenceDistance, MinDistanceScale, MaxDistanceScale);
                float scaledUnit = unit * scale;
                HudFillContext scaledContext = new()
                {
                    RightStep = camRight * scaledUnit,
                    UpStep = camUp * scaledUnit,
                };
                obj.Fill(_meshData, scaledContext);
            }
            else
            {
                obj.Fill(_meshData, baseContext);
            }
        }

        for (int i = 0; i < _meshData.Count; i++)
        {
            HudMeshData? data = _meshData[i];
            if (data is null || !data.HasContent)
                continue;

            data.Props.Clear();
            // Sprite slots carry their own texture; the font slot (Texture null) draws the
            // shared SDF glyph atlas, which may be reallocated when it grows.
            Texture2D? tex = data.Texture ?? UIFontSystem.Default.Atlas;
            data.Props.SetTexture("_MainTex", tex ?? Texture2D.LoadDefault(DefaultTexture.White));
            data.Props.SetColor("_MainColor", Color.White);
            data.Props.SetInt("_ObjectID", 0);
            data.SealAndUpload();

            while (_renderableCache.Count <= i)
                _renderableCache.Add(null);
            MeshRenderable renderable = _renderableCache[i] ??= CreateCachedRenderable(data);
            renderables.Add(renderable);
        }

        _cachedRenderables.Clear();
        for (int i = outputStart; i < renderables.Count; i++)
            _cachedRenderables.Add(renderables[i]);
    }

    private MeshRenderable CreateCachedRenderable(HudMeshData data)
    {
        MeshRenderable renderable = new(data.Mesh, data.Material!, Float4x4.Identity,
            GameObject.LayerIndex, data.Props);
        renderable.SetOwner(GameObject);
        return renderable;
    }

    public override void OnDispose()
    {
        for (int i = 0; i < _objects.Count; i++)
        {
            _objects[i].Release();
            HudPool<HudObject>.Push(_objects[i]);
        }
        _objects.Clear();
        _huds.Clear();
        _sorted.Clear();
        _worldNumberHost = null;

        for (int i = 0; i < _meshData.Count; i++)
            _meshData[i]?.Dispose();
        _meshData.Clear();
        _renderableCache.Clear();
        _cachedRenderables.Clear();
        _textureSlots.Clear();

        if (Instance == this)
            Instance = null;
    }
}
