using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using XEngine.Ai.Protocol;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Maps Unity YAML component documents (built-in 3D/2D/physics/audio/lighting/particles/animation
/// as well as ecosystem MonoBehaviours: UGUI/TMP → XGUI, Cinemachine → CameraRig, URP Volume →
/// Volume, InputSystem → PlayerInput, Spine, BoneCloth, GeometryBuilder, Navigation) into native
/// XEngine Echo component nodes. Unmapped custom MonoBehaviours are captured in
/// <see cref="SceneScriptBindingEntry"/> records for post-script-port rebinding.
/// </summary>
internal sealed class UnityComponentMapper
{
    private readonly string _unityAssetsDir;
    private readonly ProjectDescriptor _targetProject;
    private readonly Dictionary<string, UnityGuidMapEntry> _guidMap;
    private readonly Dictionary<string, string> _srcGuidIndex;
    private readonly Dictionary<string, SubAssetList?> _modelSubCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<long, string>> _recycleNameCache = new(StringComparer.OrdinalIgnoreCase);

    // Well-known Unity built-in primitive mesh fileIDs (guid 0000000000000000e000000000000000).
    private static readonly Dictionary<long, string> UnityBuiltInPrimitiveMeshes = new()
    {
        [10202] = "Cube",
        [10207] = "Sphere",
        [10206] = "Cylinder",
        [10208] = "Cylinder", // Capsule -> Cylinder fallback
        [10209] = "Plane",
        [10210] = "Plane",    // Quad -> Plane
    };

    // Well-known Unity ecosystem MonoBehaviour script GUIDs (UGUI / TMP / Cinemachine / URP / InputSystem).
    private static readonly Dictionary<string, string> KnownMonoBehaviourGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        // UGUI (UnityEngine.UI.dll / com.unity.ugui)
        ["0cd44c1031e13a943bb63640046fad76"] = "CanvasScaler",
        ["dc42784cf147c0c48a680349fa168899"] = "GraphicRaycaster",
        ["fe87c0e1cc204ed48ad3b37840f39efc"] = "Image",
        ["1344c3c82d62a2a41a3576d8abb8e3ea"] = "RawImage",
        ["5f7201a12d95ffc409449d95f23cf332"] = "Text",
        ["4e29b1a8efbd4b44bb3f3716e73f07ff"] = "Button",
        ["9085046f02f69544eb97fd06b6048fe2"] = "Toggle",
        ["67db9e8f0e2ae9c40bc1e2b64352a6b4"] = "Slider",
        ["2a4db7a114972834c8e4117be1d82ba3"] = "Scrollbar",
        ["1aa08ab6e0800fa44ae55d278d1423e3"] = "ScrollRect",
        ["0d0b652f32a2cc243917e4028fa0f046"] = "Dropdown",
        ["d199490a83bb2b844b9695cbf13b01ef"] = "InputField",
        ["31a19414c41e5ae4aae2af33fee712f6"] = "Mask",
        ["3312d7739989d2b4e91e6319e9a96d76"] = "RectMask2D",
        ["30649d3a9faa99c48a7b1166b86bf2a0"] = "HorizontalLayoutGroup",
        ["59f8146938fff824cb5fd77236b75775"] = "VerticalLayoutGroup",
        ["8a8695521f0d02e499659fee002a26c2"] = "GridLayoutGroup",
        ["306cc8c2b49d7114eaa3623786fc2126"] = "LayoutElement",
        ["3245ec927659c414abac4f8427a92c68"] = "ContentSizeFitter",
        ["86710e43de46f6f4bac7c8e50813a599"] = "AspectRatioFitter",
        ["e19747de3f5aca642ab2be37e372fb86"] = "Outline",
        ["cfabb0440166ab443bba8876756fdfa9"] = "Shadow",
        ["76c392e42b5098c458856cdf6ecaaaa1"] = "EventSystem",
        ["4f231c4fb786f3946a6b90b886c48677"] = "StandaloneInputModule",
        ["01614664b831546d2ae94a42149d80ac"] = "InputSystemUIInputModule",
        ["d0b148fe25e99eb48b9724523833bab1"] = "EventTrigger",
        // TextMeshPro -> XGUI Text / InputField / Dropdown
        ["f4688fdb7df04437aeb418b961361dc5"] = "Text",       // TextMeshProUGUI
        ["9541d86e2fd84c1d9990edf0852d74ab"] = "Text",       // TextMeshPro (world)
        ["2da0c512f12947e489f739169773d7ca"] = "InputField", // TMP_InputField
        ["7b743370ac3e4ec2a1668f5455a8ef8a"] = "Dropdown",   // TMP_Dropdown
        // URP Volume
        ["172515602e62fb746b5d573b38a5fe58"] = "Volume",
        // Cinemachine v2 & v3 -> CameraRig
        ["72ece51f2901e7445ab60da3685d6b5f"] = "CameraRigBrain",
        ["45e653bab7fb20e499bda25e1b646fea"] = "CameraRigVirtualCamera",
        ["f9dfa5b682dcd46bda6128250e975f58"] = "CameraRigVirtualCamera", // CinemachineCamera v3
        ["fa7155796051b734daa718462081dc5f"] = "CameraRigTransposer",
        ["b617507da6d07e749b7efdb34e1173e1"] = "CameraRigTransposer",    // CinemachineFollow v3
        ["f4044717213e31446939f7bd49c896ea"] = "CameraRigComposer",
        ["f38bda98361e1de48a4ca2bd86ea3c17"] = "CameraRigComposer",      // CinemachineRotationComposer v3
        ["319d2fe34a804e245819465c9505ea59"] = "CameraRigFreeLook",
        ["e501d18bb52cf8c40b1853ca4904654f"] = "CameraRigCollider",
        ["180ecf9b41d478f468eb3e9083753217"] = "CameraRigImpulseSource",
        ["00b2d199b96b516448144ab30fb26aed"] = "CameraRigImpulseListener",
        ["68bb026fafb42b14791938953eaace77"] = "CameraRigNoise",
        ["e5eb80d8e62d9d145bb50fb783c0f731"] = "CameraRigTargetGroup",
        // InputSystem
        ["62899f850307741f2a39c98a8b639597"] = "PlayerInput",
        // Navigation Components
        ["7a5ac11cc976e418e8d13136b07e1f52"] = "NavMeshSurface",
        ["3df27b9289d1e8c4fb82e0df4f4973ba"] = "NavMeshModifier",
        ["6eeb5dc026fdf4b488bc7ae0138ab719"] = "NavMeshLink",
        // ProBuilder -> GeometryBuilder
        ["8233d90336aea43098b19bd62602784f"] = "GeometryBuilderMesh",
    };

    // Fallback script-filename / class-name → XEngine component short name (covers package versions whose GUID varies).
    private static readonly Dictionary<string, string> KnownScriptClassNameToXEngine = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CanvasScaler"] = "CanvasScaler",
        ["GraphicRaycaster"] = "GraphicRaycaster",
        ["Image"] = "Image",
        ["RawImage"] = "RawImage",
        ["Text"] = "Text",
        ["TextMeshProUGUI"] = "Text",
        ["TextMeshPro"] = "Text",
        ["TMP_Text"] = "Text",
        ["Button"] = "Button",
        ["Toggle"] = "Toggle",
        ["Slider"] = "Slider",
        ["Scrollbar"] = "Scrollbar",
        ["ScrollRect"] = "ScrollRect",
        ["Dropdown"] = "Dropdown",
        ["TMP_Dropdown"] = "Dropdown",
        ["InputField"] = "InputField",
        ["TMP_InputField"] = "InputField",
        ["Mask"] = "Mask",
        ["RectMask2D"] = "RectMask2D",
        ["HorizontalLayoutGroup"] = "HorizontalLayoutGroup",
        ["VerticalLayoutGroup"] = "VerticalLayoutGroup",
        ["GridLayoutGroup"] = "GridLayoutGroup",
        ["LayoutElement"] = "LayoutElement",
        ["ContentSizeFitter"] = "ContentSizeFitter",
        ["AspectRatioFitter"] = "AspectRatioFitter",
        ["Outline"] = "Outline",
        ["Shadow"] = "Shadow",
        ["EventSystem"] = "EventSystem",
        ["StandaloneInputModule"] = "StandaloneInputModule",
        ["InputSystemUIInputModule"] = "InputSystemUIInputModule",
        ["EventTrigger"] = "EventTrigger",
        ["Volume"] = "Volume",
        ["PostProcessVolume"] = "PostProcessVolume",
        ["PostProcessLayer"] = "PostProcessLayer",
        ["CinemachineBrain"] = "CameraRigBrain",
        ["CinemachineVirtualCamera"] = "CameraRigVirtualCamera",
        ["CinemachineCamera"] = "CameraRigVirtualCamera",
        ["CinemachineTransposer"] = "CameraRigTransposer",
        ["CinemachineFollow"] = "CameraRigTransposer",
        ["CinemachineComposer"] = "CameraRigComposer",
        ["CinemachineRotationComposer"] = "CameraRigComposer",
        ["CinemachineFreeLook"] = "CameraRigFreeLook",
        ["CinemachineCollider"] = "CameraRigCollider",
        ["CinemachineImpulseSource"] = "CameraRigImpulseSource",
        ["CinemachineImpulseListener"] = "CameraRigImpulseListener",
        ["CinemachineBasicMultiChannelPerlin"] = "CameraRigNoise",
        ["CinemachineTargetGroup"] = "CameraRigTargetGroup",
        ["PlayerInput"] = "PlayerInput",
        ["SkeletonAnimation"] = "SkeletonAnimation",
        ["SkeletonRenderer"] = "SkeletonRenderer",
        ["MagicaCloth"] = "BoneClothComponent",
        ["DynamicBone"] = "BoneClothComponent",
        ["SpringBone"] = "BoneClothComponent",
        ["ProBuilderMesh"] = "GeometryBuilderMesh",
        ["NavMeshSurface"] = "NavMeshSurface",
        ["NavMeshModifier"] = "NavMeshModifier",
        ["NavMeshModifierVolume"] = "NavMeshModifierVolume",
        ["NavMeshLink"] = "NavMeshLink",
    };

    public UnityComponentMapper(
        string unityAssetsDir,
        ProjectDescriptor targetProject,
        Dictionary<string, UnityGuidMapEntry> guidMap,
        Dictionary<string, string> srcGuidIndex)
    {
        _unityAssetsDir = unityAssetsDir;
        _targetProject = targetProject;
        _guidMap = guidMap;
        _srcGuidIndex = srcGuidIndex;
    }

    public bool TryMapComponent(
        UnityYamlDocument doc,
        IReadOnlyList<UnityYamlDocument> siblingDocsOnSameGo,
        string targetAssetRelPath,
        string goIdentifier,
        string goName,
        List<SceneScriptBindingEntry> scriptBindings,
        out EchoObject? componentNode)
    {
        componentNode = null;
        UnityYamlNode r = doc.Root;
        bool enabled = ParseBool(r.ScalarOf("m_Enabled"), true);

        switch (doc.ClassId)
        {
            case 224: // RectTransform -> attach XEngine RectTransform component
            {
                componentNode = MakeComp("RectTransform", enabled);
                SetFloat2(componentNode, "_anchorMin", r["m_AnchorMin"], 0.5f, 0.5f);
                SetFloat2(componentNode, "_anchorMax", r["m_AnchorMax"], 0.5f, 0.5f);
                SetFloat2(componentNode, "_pivot", r["m_Pivot"], 0.5f, 0.5f);
                SetFloat2(componentNode, "_sizeDelta", r["m_SizeDelta"], 100f, 100f);
                SetFloat2(componentNode, "_anchoredPosition", r["m_AnchoredPosition"], 0f, 0f);
                return true;
            }
            case 23: // MeshRenderer (paired with sibling Class 33 MeshFilter)
            {
                componentNode = MakeComp("MeshRenderer", enabled);
                UnityYamlDocument? mf = siblingDocsOnSameGo.FirstOrDefault(d => d.ClassId == 33);
                if (mf is not null)
                {
                    string? meshGuid = ResolveMeshRef(mf.Root["m_Mesh"]);
                    if (!string.IsNullOrEmpty(meshGuid))
                        componentNode["Mesh"] = MakeAssetRef(meshGuid!);
                }
                componentNode["Materials"] = BuildMaterialList(r["m_Materials"]);
                return true;
            }
            case 212: // SpriteRenderer
            {
                componentNode = MakeComp("SpriteRenderer", enabled);
                if (TryResolveGuid(r["m_Sprite"]?.ScalarOf("guid"), out string? spGuid))
                    componentNode["Sprite"] = MakeAssetRef(spGuid!);
                if (r["m_Color"] is not null)
                    componentNode["Color"] = MakeColor(r["m_Color"]!);
                componentNode["FlipX"] = new EchoObject(ParseBool(r.ScalarOf("m_FlipX"), false));
                componentNode["FlipY"] = new EchoObject(ParseBool(r.ScalarOf("m_FlipY"), false));
                componentNode["SortingOrder"] = new EchoObject(ParseInt(r.ScalarOf("m_SortingOrder"), 0));
                if (r["m_Materials"]?.List is { Count: > 0 } mats
                    && TryResolveGuid(mats[0].ScalarOf("guid"), out string? matGuid))
                    componentNode["Material"] = MakeAssetRef(matGuid!);
                return true;
            }
            case 20: // Camera
            {
                componentNode = MakeComp("Camera", enabled);
                componentNode["FieldOfView"] = new EchoObject(ParseFloat(r.ScalarOf("field of view"), 60f));
                componentNode["NearClipPlane"] = new EchoObject(ParseFloat(r.ScalarOf("near clip plane"), 0.1f));
                componentNode["FarClipPlane"] = new EchoObject(ParseFloat(r.ScalarOf("far clip plane"), 1000f));
                componentNode["Depth"] = new EchoObject((int)MathF.Round(ParseFloat(r.ScalarOf("m_Depth"), -1f)));
                componentNode["HDR"] = new EchoObject(ParseBool(r.ScalarOf("m_HDR"), false));
                if (r["m_BackGroundColor"] is not null)
                    componentNode["ClearColor"] = MakeColor(r["m_BackGroundColor"]!);
                bool ortho = ParseBool(r.ScalarOf("orthographic"), false);
                componentNode["ProjectionMode"] = new EchoObject(ortho ? 1 : 0);
                componentNode["OrthographicSize"] = new EchoObject(ParseFloat(r.ScalarOf("orthographic size"), 5f));
                return true;
            }
            case 108: // Light (0=Spot, 1=Directional, 2=Point)
            {
                int lType = ParseInt(r.ScalarOf("m_Type"), 1);
                string shortName = lType switch { 0 => "SpotLight", 2 => "PointLight", _ => "DirectionalLight" };
                componentNode = MakeComp(shortName, enabled);
                if (r["m_Color"] is not null)
                    componentNode["Color"] = MakeColor(r["m_Color"]!);
                componentNode["Intensity"] = new EchoObject(ParseFloat(r.ScalarOf("m_Intensity"), 1f));
                if (lType is 0 or 2)
                    componentNode["Range"] = new EchoObject(ParseFloat(r.ScalarOf("m_Range"), 10f));
                if (lType == 0)
                {
                    componentNode["SpotAngle"] = new EchoObject(ParseFloat(r.ScalarOf("m_SpotAngle"), 45f));
                    componentNode["InnerSpotAngle"] = new EchoObject(ParseFloat(r.ScalarOf("m_InnerSpotAngle"), 30f));
                }
                return true;
            }
            case 65: // BoxCollider
            {
                componentNode = MakeComp("BoxCollider", enabled);
                SetFloat3(componentNode, "size", r["m_Size"], 1f, 1f, 1f);
                SetFloat3(componentNode, "Center", r["m_Center"], 0f, 0f, 0f);
                componentNode["isTrigger"] = new EchoObject(ParseBool(r.ScalarOf("m_IsTrigger"), false));
                return true;
            }
            case 135: // SphereCollider
            {
                componentNode = MakeComp("SphereCollider", enabled);
                componentNode["radius"] = new EchoObject(ParseFloat(r.ScalarOf("m_Radius"), 0.5f));
                SetFloat3(componentNode, "Center", r["m_Center"], 0f, 0f, 0f);
                componentNode["isTrigger"] = new EchoObject(ParseBool(r.ScalarOf("m_IsTrigger"), false));
                return true;
            }
            case 136: // CapsuleCollider
            {
                componentNode = MakeComp("CapsuleCollider", enabled);
                componentNode["radius"] = new EchoObject(ParseFloat(r.ScalarOf("m_Radius"), 0.5f));
                componentNode["height"] = new EchoObject(ParseFloat(r.ScalarOf("m_Height"), 2f));
                SetFloat3(componentNode, "Center", r["m_Center"], 0f, 0f, 0f);
                componentNode["isTrigger"] = new EchoObject(ParseBool(r.ScalarOf("m_IsTrigger"), false));
                return true;
            }
            case 64: // MeshCollider
            {
                componentNode = MakeComp("MeshCollider", enabled);
                string? meshGuid = ResolveMeshRef(r["m_Mesh"]);
                if (!string.IsNullOrEmpty(meshGuid))
                    componentNode["mesh"] = MakeAssetRef(meshGuid!);
                componentNode["convex"] = new EchoObject(ParseBool(r.ScalarOf("m_Convex"), false));
                componentNode["isTrigger"] = new EchoObject(ParseBool(r.ScalarOf("m_IsTrigger"), false));
                return true;
            }
            case 143: // CharacterController
            {
                componentNode = MakeComp("CharacterController", enabled);
                SetFloat3(componentNode, "Center", r["m_Center"], 0f, 0f, 0f);
                componentNode["Radius"] = new EchoObject(ParseFloat(r.ScalarOf("m_Radius"), 0.5f));
                componentNode["Height"] = new EchoObject(ParseFloat(r.ScalarOf("m_Height"), 2f));
                componentNode["SkinWidth"] = new EchoObject(ParseFloat(r.ScalarOf("m_SkinWidth"), 0.08f));
                componentNode["MaxSlopeAngle"] = new EchoObject(ParseFloat(r.ScalarOf("m_SlopeLimit"), 45f));
                componentNode["StepSize"] = new EchoObject(ParseFloat(r.ScalarOf("m_StepOffset"), 0.3f));
                return true;
            }
            case 54: // Rigidbody -> Rigidbody3D
            {
                componentNode = MakeComp("Rigidbody3D", enabled);
                componentNode["Mass"] = new EchoObject(ParseFloat(r.ScalarOf("m_Mass"), 1f));
                componentNode["LinearDamping"] = new EchoObject(ParseFloat(r.ScalarOf("m_Drag"), 0f));
                componentNode["AngularDamping"] = new EchoObject(ParseFloat(r.ScalarOf("m_AngularDrag"), 0.05f));
                componentNode["UseGravity"] = new EchoObject(ParseBool(r.ScalarOf("m_UseGravity"), true));
                componentNode["IsKinematic"] = new EchoObject(ParseBool(r.ScalarOf("m_IsKinematic"), false));
                return true;
            }
            case 82: // AudioSource
            {
                componentNode = MakeComp("AudioSource", enabled);
                if (TryResolveGuid(r["m_audioClip"]?.ScalarOf("guid"), out string? clipGuid))
                    componentNode["_clip"] = MakeAssetRef(clipGuid!);
                componentNode["_playOnStart"] = new EchoObject(ParseBool(r.ScalarOf("m_PlayOnAwake"), true));
                componentNode["_loop"] = new EchoObject(ParseBool(r.ScalarOf("Loop"), false));
                componentNode["_volume"] = new EchoObject(ParseFloat(r.ScalarOf("m_Volume"), 1f));
                componentNode["_pitch"] = new EchoObject(ParseFloat(r.ScalarOf("m_Pitch"), 1f));
                componentNode["_minDistance"] = new EchoObject(ParseFloat(r.ScalarOf("MinDistance"), 1f));
                componentNode["_maxDistance"] = new EchoObject(ParseFloat(r.ScalarOf("MaxDistance"), 500f));
                return true;
            }
            case 81: // AudioListener
                componentNode = MakeComp("AudioListener", enabled);
                return true;
            case 95: // Animator
            {
                componentNode = MakeComp("Animator", enabled);
                if (TryResolveGuid(r["m_Controller"]?.ScalarOf("guid"), out string? ctrlGuid))
                    componentNode["Controller"] = MakeAssetRef(ctrlGuid!);
                componentNode["ApplyRootMotion"] = new EchoObject(ParseBool(r.ScalarOf("m_ApplyRootMotion"), false));
                return true;
            }
            case 120: // LineRenderer
            {
                componentNode = MakeComp("LineRenderer", enabled);
                if (r["m_Materials"]?.List is { Count: > 0 } mats
                    && TryResolveGuid(mats[0].ScalarOf("guid"), out string? matGuid))
                    componentNode["Material"] = MakeAssetRef(matGuid!);
                componentNode["Loop"] = new EchoObject(ParseBool(r.ScalarOf("m_Loop"), false));
                UnityYamlNode? p = r["m_Parameters"];
                float widthMult = ParseFloat(p?.ScalarOf("widthMultiplier"), 0.1f);
                componentNode["StartWidth"] = new EchoObject(widthMult);
                componentNode["EndWidth"] = new EchoObject(widthMult);
                return true;
            }
            case 96: // TrailRenderer
            {
                componentNode = MakeComp("TrailRenderer", enabled);
                if (r["m_Materials"]?.List is { Count: > 0 } mats
                    && TryResolveGuid(mats[0].ScalarOf("guid"), out string? matGuid))
                    componentNode["Material"] = MakeAssetRef(matGuid!);
                componentNode["Time"] = new EchoObject(ParseFloat(r.ScalarOf("m_Time"), 5f));
                return true;
            }
            case 198: // ParticleSystem (paired with Class 199 ParticleSystemRenderer)
            {
                componentNode = MakeComp("ParticleSystem", enabled);
                componentNode["Duration"] = new EchoObject(ParseFloat(r.ScalarOf("lengthInSec"), 5f));
                componentNode["Looping"] = new EchoObject(ParseBool(r.ScalarOf("looping"), true));
                componentNode["PlayOnAwake"] = new EchoObject(ParseBool(r.ScalarOf("playOnAwake"), true));
                componentNode["SimulationSpeed"] = new EchoObject(ParseFloat(r.ScalarOf("simulationSpeed"), 1f));
                UnityYamlNode? init = r["InitialModule"];
                if (init is not null)
                {
                    componentNode["StartLifetime"] = new EchoObject(ParseFloat(init["startLifetime"]?.ScalarOf("scalar"), 5f));
                    componentNode["StartSpeed"] = new EchoObject(ParseFloat(init["startSpeed"]?.ScalarOf("scalar"), 5f));
                    componentNode["StartSize"] = new EchoObject(ParseFloat(init["startSize"]?.ScalarOf("scalar"), 1f));
                    componentNode["MaxParticles"] = new EchoObject(ParseInt(init.ScalarOf("maxNumParticles"), 1000));
                }
                UnityYamlNode? em = r["EmissionModule"];
                if (em is not null)
                    componentNode["EmissionRate"] = new EchoObject(ParseFloat(em["rateOverTime"]?.ScalarOf("scalar"), 10f));
                UnityYamlDocument? psr = siblingDocsOnSameGo.FirstOrDefault(d => d.ClassId == 199);
                if (psr?.Root["m_Materials"]?.List is { Count: > 0 } mats
                    && TryResolveGuid(mats[0].ScalarOf("guid"), out string? matGuid))
                    componentNode["Material"] = MakeAssetRef(matGuid!);
                return true;
            }
            case 205: // LODGroup
                componentNode = MakeComp("LODGroup", enabled);
                return true;
            case 223: // Canvas -> GameCanvas
            {
                componentNode = MakeComp("GameCanvas", enabled);
                componentNode["_renderMode"] = new EchoObject(ParseInt(r.ScalarOf("m_RenderMode"), 0));
                componentNode["_pixelPerfect"] = new EchoObject(ParseBool(r.ScalarOf("m_PixelPerfect"), false));
                componentNode["_planeDistance"] = new EchoObject(ParseFloat(r.ScalarOf("m_PlaneDistance"), 100f));
                componentNode["_overrideSorting"] = new EchoObject(ParseBool(r.ScalarOf("m_OverrideSorting"), false));
                componentNode["_sortOrder"] = new EchoObject(ParseInt(r.ScalarOf("m_SortingOrder"), 0));
                return true;
            }
            case 195: // NavMeshAgent
            {
                componentNode = MakeComp("NavMeshAgent", enabled);
                componentNode["Radius"] = new EchoObject(ParseFloat(r.ScalarOf("m_Radius"), 0.5f));
                componentNode["Height"] = new EchoObject(ParseFloat(r.ScalarOf("m_Height"), 2f));
                componentNode["Speed"] = new EchoObject(ParseFloat(r.ScalarOf("m_Speed"), 3.5f));
                return true;
            }
            case 208: // NavMeshObstacle
                componentNode = MakeComp("NavMeshObstacle", enabled);
                return true;
            case 191: // OffMeshLink
                componentNode = MakeComp("OffMeshLink", enabled);
                return true;
            case 320: // PlayableDirector
                componentNode = MakeComp("PlayableDirector", enabled);
                return true;
            case 114: // MonoBehaviour -> ecosystem mapping OR custom script binding
                return TryMapMonoBehaviour(r, enabled, targetAssetRelPath, goIdentifier, goName, scriptBindings, out componentNode);
            default:
                return false;
        }
    }

    private bool TryMapMonoBehaviour(
        UnityYamlNode r,
        bool enabled,
        string targetAssetRelPath,
        string goIdentifier,
        string goName,
        List<SceneScriptBindingEntry> scriptBindings,
        out EchoObject? componentNode)
    {
        componentNode = null;
        string? scriptGuid = r["m_Script"]?.ScalarOf("guid")?.ToLowerInvariant();
        string? srcScriptPath = scriptGuid is not null && _srcGuidIndex.TryGetValue(scriptGuid, out string? sp) ? sp : null;
        string? className = srcScriptPath is not null ? Path.GetFileNameWithoutExtension(srcScriptPath) : null;

        string? xShortName = null;
        if (scriptGuid is not null && KnownMonoBehaviourGuids.TryGetValue(scriptGuid, out string? byGuid))
            xShortName = byGuid;
        else if (className is not null && KnownScriptClassNameToXEngine.TryGetValue(className, out string? byName))
            xShortName = byName;
        else
            xShortName = InferEcosystemComponentByFields(r);

        if (xShortName is not null)
        {
            componentNode = MakeComp(xShortName, enabled);
            PopulateEcosystemFields(xShortName, r, componentNode);
            return true;
        }

        // Custom game MonoBehaviour -> record into scene-script-bindings.json for post-port rebinding.
        if (!string.IsNullOrEmpty(scriptGuid))
        {
            var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
            var assetRefs = new Dictionary<string, string>(StringComparer.Ordinal);
            ExtractCustomFields(r, scalars, assetRefs);
            scriptBindings.Add(new SceneScriptBindingEntry(
                targetAssetRelPath, goIdentifier, goName, scriptGuid!, srcScriptPath, className, scalars, assetRefs));
        }
        return false;
    }

    private void PopulateEcosystemFields(string xShortName, UnityYamlNode r, EchoObject comp)
    {
        switch (xShortName)
        {
            case "CanvasScaler":
                comp["_uiScaleMode"] = new EchoObject(ParseInt(r.ScalarOf("m_UiScaleMode"), 0));
                comp["_scaleFactor"] = new EchoObject(ParseFloat(r.ScalarOf("m_ScaleFactor"), 1f));
                SetFloat2(comp, "_referenceResolution", r["m_ReferenceResolution"], 1920f, 1080f);
                comp["_screenMatchMode"] = new EchoObject(ParseInt(r.ScalarOf("m_ScreenMatchMode"), 0));
                comp["_matchWidthOrHeight"] = new EchoObject(ParseFloat(r.ScalarOf("m_MatchWidthOrHeight"), 0.5f));
                comp["_referencePixelsPerUnit"] = new EchoObject(ParseFloat(r.ScalarOf("m_ReferencePixelsPerUnit"), 100f));
                break;

            case "Image":
                if (TryResolveGuid(r["m_Sprite"]?.ScalarOf("guid"), out string? spGuid))
                    comp["_sprite"] = MakeAssetRef(spGuid!);
                if (r["m_Color"] is not null) comp["color"] = MakeColor(r["m_Color"]!);
                comp["_type"] = new EchoObject(ParseInt(r.ScalarOf("m_Type"), 0));
                comp["_preserveAspect"] = new EchoObject(ParseBool(r.ScalarOf("m_PreserveAspect"), false));
                comp["_fillAmount"] = new EchoObject(ParseFloat(r.ScalarOf("m_FillAmount"), 1f));
                break;

            case "RawImage":
                if (TryResolveGuid(r["m_Texture"]?.ScalarOf("guid"), out string? txGuid))
                    comp["_texture"] = MakeAssetRef(txGuid!);
                if (r["m_Color"] is not null) comp["color"] = MakeColor(r["m_Color"]!);
                break;

            case "Text":
            {
                string txt = r.ScalarOf("m_Text") ?? r.ScalarOf("m_text") ?? "";
                comp["_text"] = new EchoObject(txt);
                float fontSize = ParseFloat(r["m_FontData"]?.ScalarOf("m_FontSize") ?? r.ScalarOf("m_fontSize"), 24f);
                comp["_fontSize"] = new EchoObject(fontSize);
                UnityYamlNode? col = r["m_Color"] ?? r["m_fontColor"];
                if (col is not null) comp["color"] = MakeColor(col);
                break;
            }

            case "Volume":
                comp["IsGlobal"] = new EchoObject(ParseBool(r.ScalarOf("m_IsGlobal"), true));
                comp["Weight"] = new EchoObject(ParseFloat(r.ScalarOf("weight"), 1f));
                comp["BlendDistance"] = new EchoObject(ParseFloat(r.ScalarOf("blendDistance"), 0f));
                comp["Priority"] = new EchoObject((int)MathF.Round(ParseFloat(r.ScalarOf("priority"), 0f)));
                if (TryResolveGuid(r["sharedProfile"]?.ScalarOf("guid"), out string? profGuid))
                    comp["Profile"] = MakeAssetRef(profGuid!);
                break;

            case "CameraRigBrain":
                comp["Time"] = new EchoObject(ParseFloat(r["m_DefaultBlend"]?.ScalarOf("m_Time"), 2f));
                break;

            case "CameraRigVirtualCamera":
                comp["_priority"] = new EchoObject(ParseInt(r.ScalarOf("m_Priority"), 10));
                float fov = ParseFloat(r["m_Lens"]?.ScalarOf("FieldOfView"), 40f);
                comp["_fieldOfView"] = new EchoObject(fov);
                break;

            case "CameraRigTransposer":
                SetFloat3(comp, "FollowOffset", r["m_FollowOffset"] ?? r["FollowOffset"], 0f, 1.5f, -4f);
                comp["XDamping"] = new EchoObject(ParseFloat(r.ScalarOf("m_XDamping"), 1f));
                comp["YDamping"] = new EchoObject(ParseFloat(r.ScalarOf("m_YDamping"), 1f));
                comp["ZDamping"] = new EchoObject(ParseFloat(r.ScalarOf("m_ZDamping"), 1f));
                break;

            case "CameraRigComposer":
                SetFloat3(comp, "TrackedObjectOffset", r["m_TrackedObjectOffset"] ?? r["TargetOffset"], 0f, 0f, 0f);
                break;

            case "PlayerInput":
                if (TryResolveGuid(r["m_Actions"]?.ScalarOf("guid"), out string? actGuid))
                    comp["Actions"] = MakeAssetRef(actGuid!);
                break;
        }
    }

    private static string? InferEcosystemComponentByFields(UnityYamlNode r)
    {
        if (r.Map is null) return null;
        if (r.Map.ContainsKey("m_ReferenceResolution") && r.Map.ContainsKey("m_UiScaleMode")) return "CanvasScaler";
        if (r.Map.ContainsKey("m_IgnoreReversedGraphics") && r.Map.ContainsKey("m_BlockingObjects")) return "GraphicRaycaster";
        if (r.Map.ContainsKey("sharedProfile") && r.Map.ContainsKey("m_IsGlobal")) return "Volume";
        if (r.Map.ContainsKey("m_DefaultBlend") && r.Map.ContainsKey("m_UpdateMethod")) return "CameraRigBrain";
        if (r.Map.ContainsKey("m_Lens") && r.Map.ContainsKey("m_Priority") && r.Map.ContainsKey("m_Follow")) return "CameraRigVirtualCamera";
        if (r.Map.ContainsKey("m_Sprite") && r.Map.ContainsKey("m_PreserveAspect") && r.Map.ContainsKey("m_FillAmount")) return "Image";
        if (r.Map.ContainsKey("m_text") && r.Map.ContainsKey("m_fontSize")) return "Text";
        if (r.Map.ContainsKey("m_Text") && r.Map.ContainsKey("m_FontData")) return "Text";
        if (r.Map.ContainsKey("m_OnClick") && r.Map.ContainsKey("m_Interactable")) return "Button";
        return null;
    }

    private void ExtractCustomFields(
        UnityYamlNode r,
        Dictionary<string, string> scalars,
        Dictionary<string, string> assetRefs)
    {
        if (r.Map is null) return;
        foreach (KeyValuePair<string, UnityYamlNode> kv in r.Map)
        {
            if (IsUnityInternalMonoField(kv.Key)) continue;
            UnityYamlNode v = kv.Value;
            if (v.Scalar is not null)
            {
                scalars[kv.Key] = v.Scalar;
            }
            else if (v.Map is not null && v.Map.TryGetValue("guid", out UnityYamlNode? g) && !string.IsNullOrEmpty(g.Scalar))
            {
                string uGuid = g.Scalar!.ToLowerInvariant();
                assetRefs[kv.Key] = _guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped)
                    ? mapped.XEngineGuid
                    : "unity:" + uGuid;
            }
        }
    }

    private static bool IsUnityInternalMonoField(string key) => key is
        "m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or "m_PrefabAsset"
        or "m_GameObject" or "m_Enabled" or "m_EditorHideFlags" or "m_Script" or "m_Name" or "m_EditorClassIdentifier";

    public string? ResolveMeshRef(UnityYamlNode? meshNode)
    {
        if (meshNode is null) return null;
        string? uGuid = meshNode.ScalarOf("guid")?.ToLowerInvariant();
        long fileId = meshNode.LongOf("fileID");

        if (string.Equals(uGuid, "0000000000000000e000000000000000", StringComparison.OrdinalIgnoreCase)
            && UnityBuiltInPrimitiveMeshes.TryGetValue(fileId, out string? prim))
        {
            return BuiltInShaderCatalog.GuidForModelMesh(prim).ToString();
        }

        if (string.IsNullOrEmpty(uGuid) || !_guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped))
            return null;

        if (mapped.Kind != "Model")
            return mapped.XEngineGuid;

        SubAssetList? subs = GetModelSubAssets(mapped.DestRelPath);
        if (subs is null) return null;
        List<SubAssetInfo> meshes = subs.SubAssets.Where(s => s.Kind == "Mesh").ToList();
        if (meshes.Count == 0) return null;

        string? hint = TryLookupRecycleName(mapped.SourceRelPath, fileId);
        if (!string.IsNullOrEmpty(hint))
        {
            SubAssetInfo? match = meshes.FirstOrDefault(m =>
                string.Equals(m.DisplayName, hint, StringComparison.OrdinalIgnoreCase)
                || m.DisplayName.StartsWith(hint + "/", StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Guid;
        }
        return meshes[0].Guid;
    }

    public bool TryResolveGuid(string? unityGuid, out string? xEngineGuid)
    {
        xEngineGuid = null;
        if (string.IsNullOrWhiteSpace(unityGuid)) return false;
        if (_guidMap.TryGetValue(unityGuid.ToLowerInvariant(), out UnityGuidMapEntry? entry))
        {
            xEngineGuid = entry.XEngineGuid;
            return true;
        }
        return false;
    }

    public EchoObject BuildMaterialList(UnityYamlNode? matsNode)
    {
        EchoObject list = EchoObject.NewList();
        if (matsNode?.List is null) return list;
        foreach (UnityYamlNode item in matsNode.List)
        {
            string? uGuid = item.ScalarOf("guid")?.ToLowerInvariant();
            string resolved = uGuid is not null && _guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped)
                ? mapped.XEngineGuid
                : BuiltInShaderCatalog.GuidForMaterial("Standard").ToString();
            list.ListAdd(MakeAssetRef(resolved));
        }
        return list;
    }

    private SubAssetList? GetModelSubAssets(string destRelPath)
    {
        if (_modelSubCache.TryGetValue(destRelPath, out SubAssetList? cached))
            return cached;
        string abs = _targetProject.ResolveAssetPath(destRelPath);
        SubAssetList? resolved = null;
        if (File.Exists(abs) && File.Exists(abs + ".meta"))
        {
            try { resolved = SubAssetResolver.Resolve(abs, destRelPath); }
            catch { /* ignore unreadable model */ }
        }
        _modelSubCache[destRelPath] = resolved;
        return resolved;
    }

    private string? TryLookupRecycleName(string srcModelRelPath, long fileId)
    {
        if (fileId == 0) return null;
        if (!_recycleNameCache.TryGetValue(srcModelRelPath, out Dictionary<long, string>? map))
        {
            map = new Dictionary<long, string>();
            string metaPath = Path.Combine(_unityAssetsDir, srcModelRelPath) + ".meta";
            if (File.Exists(metaPath))
            {
                try
                {
                    UnityYamlNode root = UnityYaml.ParsePlainFile(metaPath);
                    UnityYamlNode? recycle = root["ModelImporter"]?["fileIDToRecycleName"];
                    if (recycle?.Map is not null)
                    {
                        foreach (KeyValuePair<string, UnityYamlNode> kv in recycle.Map)
                        {
                            if (long.TryParse(kv.Key, out long id) && !string.IsNullOrWhiteSpace(kv.Value.Scalar))
                                map[id] = kv.Value.Scalar!;
                        }
                    }
                }
                catch { /* ignore */ }
            }
            _recycleNameCache[srcModelRelPath] = map;
        }
        return map.TryGetValue(fileId, out string? name) ? name : null;
    }

    public static EchoObject MakeComp(string shortName, bool enabled)
    {
        string fullType = ComponentRegistry.ResolveTypeString(shortName)
            ?? throw new InvalidOperationException($"Component '{shortName}' not registered in ComponentRegistry.");
        EchoObject node = ComponentRegistry.MakeMinimalNode(fullType);
        node["_enabled"] = new EchoObject(enabled);
        node["_enabledInHierarchy"] = new EchoObject(enabled);
        return node;
    }

    public static EchoObject MakeAssetRef(string guid)
    {
        EchoObject c = EchoObject.NewCompound();
        c["AssetID"] = new EchoObject(guid);
        return c;
    }

    public static EchoObject MakeColor(UnityYamlNode c)
    {
        EchoObject o = EchoObject.NewCompound();
        o["R"] = new EchoObject(ParseFloat(c.ScalarOf("r"), 1f));
        o["G"] = new EchoObject(ParseFloat(c.ScalarOf("g"), 1f));
        o["B"] = new EchoObject(ParseFloat(c.ScalarOf("b"), 1f));
        o["A"] = new EchoObject(ParseFloat(c.ScalarOf("a"), 1f));
        return o;
    }

    public static void SetFloat2(EchoObject target, string field, UnityYamlNode? node, float dx, float dy)
    {
        EchoObject v = EchoObject.NewCompound();
        v["X"] = new EchoObject(ParseFloat(node?.ScalarOf("x"), dx));
        v["Y"] = new EchoObject(ParseFloat(node?.ScalarOf("y"), dy));
        target[field] = v;
    }

    public static void SetFloat3(EchoObject target, string field, UnityYamlNode? node, float dx, float dy, float dz)
    {
        EchoObject v = EchoObject.NewCompound();
        v["X"] = new EchoObject(ParseFloat(node?.ScalarOf("x"), dx));
        v["Y"] = new EchoObject(ParseFloat(node?.ScalarOf("y"), dy));
        v["Z"] = new EchoObject(ParseFloat(node?.ScalarOf("z"), dz));
        target[field] = v;
    }

    public static float ParseFloat(string? s, float def) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

    public static int ParseInt(string? s, int def) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

    public static bool ParseBool(string? s, bool def)
    {
        if (string.IsNullOrWhiteSpace(s)) return def;
        if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        return def;
    }
}
