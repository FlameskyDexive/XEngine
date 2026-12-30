using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace ReferenceGame;

/// <summary>
/// Gives the packaging reference scene a visible subject on every platform: a slowly spinning
/// cube and a sphere resting on a ground slab, each in its own flat colour so a capture shows
/// shading and shadows rather than three white silhouettes. A player capture that shows none of
/// them means the scene or the game assembly did not load.
/// </summary>
public sealed class ReferenceSceneBootstrap : MonoBehaviour
{
    private const float SpinRadiansPerSecond = 0.6f;

    private Transform? _cube;
    private float _spin;

    public override void Start()
    {
        Spawn("Ground", new Float3(0f, -0.55f, 0f), Mesh.CreateCube(new Float3(12f, 0.1f, 12f)), new Color(0.35f, 0.36f, 0.38f, 1f));
        _cube = Spawn("Cube", new Float3(-1.1f, 0.5f, 0f), Mesh.CreateCube(Float3.One), new Color(0.85f, 0.3f, 0.15f, 1f)).Transform;
        Spawn("Sphere", new Float3(1.1f, 0.5f, 0f), Mesh.CreateSphere(0.5f, 32, 32), new Color(0.15f, 0.6f, 0.7f, 1f));

        Debug.Log("[ReferenceGame] READY objects=3");
    }

    public override void Update()
    {
        if (_cube is null)
            return;
        _spin += Time.DeltaTime * SpinRadiansPerSecond;
        _cube.Rotation = Quaternion.AxisAngle(Float3.UnitY, _spin);
    }

    // Instance method on purpose: inside a MonoBehaviour, `GameObject` is this component's owner,
    // so the spawned objects join the scene the host lives in.
    private GameObject Spawn(string name, Float3 position, Mesh geometry, Color color)
    {
        var gameObject = new GameObject(name);
        gameObject.Transform.Position = position;
        var renderer = gameObject.AddComponent<MeshRenderer>();
        renderer.Mesh = geometry;
        var material = Material.DefaultMaterial;
        material.SetColor("_MainColor", color);
        renderer.Material = material;
        GameObject.Scene?.Add(gameObject);
        return gameObject;
    }
}
