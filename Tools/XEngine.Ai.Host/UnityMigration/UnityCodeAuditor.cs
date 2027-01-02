using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Static code &amp; shader auditor for Unity source projects. Scans C# scripts and shader files,
/// classifies migration complexity, and maps detected APIs to XEngine namespaces and packages.
/// </summary>
internal static class UnityCodeAuditor
{
    private sealed record ApiProbe(
        string Id,
        Regex Pattern,
        string? SuggestedNamespace,
        string Note);

    private static readonly ApiProbe[] Probes =
    [
        new("UnityEngine.Core", new Regex(@"\busing\s+UnityEngine\s*;", RegexOptions.Compiled),
            "XEngine.Runtime", "Replace UnityEngine with XEngine.Runtime / XEngine.Vector (Vector3 -> Float3, Matrix4x4 -> Float4x4)."),
        new("UnityEditor", new Regex(@"\busing\s+UnityEditor\b|\bUNITY_EDITOR\b", RegexOptions.Compiled),
            "XEngine.Editor", "Editor-only script or directive; port only if needed in XEngine.Editor."),
        new("Coroutine", new Regex(@"\b(?:StartCoroutine|StopCoroutine|WaitForSeconds|WaitForEndOfFrame|WaitUntil|IEnumerator)\b", RegexOptions.Compiled),
            "XEngine.Async", "Convert IEnumerator coroutines to zero-allocation XTask (async XTask / XTask.Delay / XTask.Yield)."),
        new("UniTask", new Regex(@"\b(?:Cysharp\.Threading\.Tasks|UniTask)\b", RegexOptions.Compiled),
            "XEngine.Async", "Replace UniTask with built-in XEngine.Async.XTask."),
        new("UGUI", new Regex(@"\busing\s+UnityEngine\.UI\b|\b(?:RectTransform|CanvasGroup|ScrollRect|Button|Slider|Toggle)\b", RegexOptions.Compiled),
            "XEngine.Runtime.UI", "Map UGUI types to com.xengine.xgui (XEngine.Runtime.UI) or author screens in XUI."),
        new("TextMeshPro", new Regex(@"\busing\s+TMPro\b|\bTMP_(?:Text|InputField|Dropdown)\b", RegexOptions.Compiled),
            "XEngine.Runtime.UI", "Map TMP_Text/TMP_InputField to XGUI SDF Text/InputField."),
        new("InputSystem", new Regex(@"\bUnityEngine\.InputSystem\b|\b(?:InputAction|PlayerInput)\b", RegexOptions.Compiled),
            "XEngine.InputSystem", "Use com.xengine.inputsystem (compatible InputActionAsset / PlayerInput API)."),
        new("LegacyInput", new Regex(@"\bInput\.(?:GetKey|GetAxis|GetButton|GetMouseButton|mousePosition)\b", RegexOptions.Compiled),
            "XEngine.InputSystem", "Map legacy Input polling to XEngine.Runtime.Input or com.xengine.inputsystem."),
        new("Cinemachine", new Regex(@"\b(?:Cinemachine|Unity\.Cinemachine)\b", RegexOptions.Compiled),
            "XEngine.CameraRig", "Replace Cinemachine types with com.xengine.camerarig (CameraRigBrain/VirtualCamera/FreeLook)."),
        new("DOTween", new Regex(@"\b(?:DG\.Tweening|DO(?:Move|Scale|Fade|Rotate|Color))\b", RegexOptions.Compiled),
            "XEngine.Runtime.UI", "Replace UI DOTween calls with XGUI UITween or XTask interpolation helpers."),
        new("ResourcesLoad", new Regex(@"\bResources\.Load(?:All|Async)?\b", RegexOptions.Compiled),
            "XEngine.Runtime", "Keep assets under Resources/ or migrate to AssetRef<T> + AssetBundle collectors."),
        new("AssetBundlesOrAddressables", new Regex(@"\b(?:Addressables|AssetBundle\.Load)\b", RegexOptions.Compiled),
            "XEngine.Runtime", "Map to XEngine AssetBundles collector (ProjectSettings/AssetBundles.yaml) + AssetDatabase."),
        new("Physics3D", new Regex(@"\b(?:Physics\.Raycast|CharacterController|Rigidbody|BoxCollider|OnTrigger(?:Enter|Stay|Exit)|OnCollision(?:Enter|Stay|Exit))\b", RegexOptions.Compiled),
            "XEngine.Runtime", "Use Jitter physics (Rigidbody3D, CharacterController, Colliders, ContactEventDispatcher)."),
        new("Physics2D", new Regex(@"\b(?:Physics2D|Rigidbody2D|Collider2D|BoxCollider2D|CircleCollider2D)\b", RegexOptions.Compiled),
            "XEngine.Runtime", "Use Box2D 2D physics components."),
        new("Navigation", new Regex(@"\b(?:UnityEngine\.AI|NavMeshAgent|NavMeshSurface)\b", RegexOptions.Compiled),
            "XEngine.Runtime.Navigation", "Use com.xengine.ai.navigation (Recast/Detour)."),
        new("Spine", new Regex(@"\b(?:Spine\.Unity|SkeletonAnimation|SkeletonGraphic)\b", RegexOptions.Compiled),
            "XEngine.Spine", "Use com.xengine.spine (or com.xengine.spine38 for 3.8 assets)."),
        new("FairyGUI", new Regex(@"\bFairyGUI\b", RegexOptions.Compiled),
            "XEngine.FairyGUI", "Use com.xengine.fairygui (compatible UIPackage/GComponent API)."),
        new("PlayerPrefs", new Regex(@"\bPlayerPrefs\.", RegexOptions.Compiled),
            "XEngine.Runtime", "Replace PlayerPrefs with project JSON save storage or XEngine persistence."),
        new("Pool", new Regex(@"\busing\s+UnityEngine\.Pool\b|\b(?:ObjectPool|LinkedPool|CollectionPool|ListPool|DictionaryPool|HashSetPool|GenericPool|UnsafeGenericPool|IObjectPool|PooledObject)\s*<", RegexOptions.Compiled),
            "XEngine.Pool", "Map UnityEngine.Pool directly to built-in XEngine.Pool (1:1 API parity, zero-alloc steady state)."),
        new("SceneManager", new Regex(@"\bSceneManager\.LoadScene", RegexOptions.Compiled),
            "XEngine.Runtime", "Use XEngine SceneManager.LoadScene."),
    ];

    public static UnityCodeAuditResult Audit(
        string unityProjectRoot,
        string? includeGlobs,
        string? excludeGlobs,
        string? outputPath)
    {
        string root = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        string assetsDir = Path.Combine(root, "Assets");

        var scriptItems = new List<UnityScriptAuditItem>();
        var shaderItems = new List<UnityShaderAuditItem>();
        var categoryCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var apiHitCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int runtimeScripts = 0, editorScripts = 0;

        foreach (string file in Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".meta") continue;
            string rel = Path.GetRelativePath(assetsDir, file).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(rel, includeGlobs, excludeGlobs)) continue;

            if (ext == ".cs")
            {
                UnityScriptAuditItem item = AuditScript(file, rel, apiHitCounts);
                scriptItems.Add(item);
                if (item.IsEditorScript) editorScripts++;
                else runtimeScripts++;
                categoryCounts[item.Category] = categoryCounts.GetValueOrDefault(item.Category) + 1;
            }
            else if (ext is ".shader" or ".hlsl" or ".cginc" or ".shadergraph")
            {
                shaderItems.Add(AuditShader(file, rel, ext));
            }
        }

        // Order scripts so highest-priority runtime porting items appear first.
        scriptItems.Sort((a, b) =>
        {
            int editorCmp = a.IsEditorScript.CompareTo(b.IsEditorScript);
            if (editorCmp != 0) return editorCmp;
            int catCmp = CategoryPriority(a.Category).CompareTo(CategoryPriority(b.Category));
            return catCmp != 0 ? catCmp : string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
        });

        var result = new UnityCodeAuditResult(
            root,
            scriptItems.Count,
            runtimeScripts,
            editorScripts,
            shaderItems.Count,
            categoryCounts,
            apiHitCounts,
            scriptItems,
            shaderItems,
            outputPath);

        if (!string.IsNullOrWhiteSpace(outputPath))
            UnityMigrationLedger.WriteJsonAtomic(Path.GetFullPath(outputPath), result);

        return result;
    }

    private static UnityScriptAuditItem AuditScript(string file, string rel, Dictionary<string, int> apiHitCounts)
    {
        string text = File.ReadAllText(file);
        int lines = text.Count(c => c == '\n') + 1;
        bool isEditor = rel.Split('/').Any(seg => string.Equals(seg, "Editor", StringComparison.OrdinalIgnoreCase));

        var apis = new List<string>();
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        var notes = new List<string>();

        foreach (ApiProbe probe in Probes)
        {
            if (!probe.Pattern.IsMatch(text)) continue;
            apis.Add(probe.Id);
            apiHitCounts[probe.Id] = apiHitCounts.GetValueOrDefault(probe.Id) + 1;
            if (!string.IsNullOrEmpty(probe.SuggestedNamespace))
                namespaces.Add(probe.SuggestedNamespace!);
            notes.Add(probe.Note);
        }

        if (apis.Contains("UnityEditor") && !apis.Contains("UnityEngine.Core"))
            isEditor = true;

        string category;
        if (isEditor)
            category = "editor-only-skip";
        else if (apis.Count == 0)
            category = "trivial";
        else if (apis.Contains("AssetBundlesOrAddressables") || apis.Contains("DOTween"))
            category = "manual-rewrite";
        else if (apis.Contains("Coroutine") || apis.Contains("UniTask"))
            category = "coroutine-to-xtask";
        else if (apis.Contains("UGUI") || apis.Contains("TextMeshPro") || apis.Contains("FairyGUI"))
            category = "ui-port";
        else
            category = "api-remap";

        return new UnityScriptAuditItem(
            rel, category, lines, isEditor, apis,
            namespaces.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            notes);
    }

    private static UnityShaderAuditItem AuditShader(string file, string rel, string ext)
    {
        string text = File.ReadAllText(file);
        string guid = UnityMigrationLedger.ReadUnityMetaGuid(file + ".meta") ?? "";
        var notes = new List<string>();
        string style;

        if (ext == ".shadergraph")
        {
            style = "ShaderGraph";
            notes.Add("Inspect graph properties/nodes and author equivalent XEngine .shadergraph (shadergraph-compile) or dual-source GLSL+Slang .shader.");
        }
        else if (text.Contains("com.unity.render-pipelines.universal", StringComparison.OrdinalIgnoreCase)
            || text.Contains("UniversalPipeline", StringComparison.OrdinalIgnoreCase)
            || text.Contains("HLSLPROGRAM", StringComparison.OrdinalIgnoreCase))
        {
            style = "URP-HLSL";
            notes.Add("Port HLSL passes to XEngine dual-source Shader DSL (GLSL + Slang) referencing ShaderLibrary/Core & StandardLighting.");
        }
        else if (text.Contains("CGPROGRAM", StringComparison.OrdinalIgnoreCase) || text.Contains("#pragma surface", StringComparison.OrdinalIgnoreCase))
        {
            style = "BuiltIn-CG";
            notes.Add("Convert CG/Surface shader into explicit XEngine dual-source GLSL+Slang vertex/fragment passes.");
        }
        else
        {
            style = "Include-HLSL";
            notes.Add("Shared shader include; translate helper functions for XEngine Shader DSL.");
        }

        if (text.Contains("GrabPass", StringComparison.OrdinalIgnoreCase) || text.Contains("_CameraOpaqueTexture", StringComparison.Ordinal))
            notes.Add("Uses opaque scene color; tag pass with \"RequireOpaqueTexture\" = \"True\" in XEngine.");
        if (text.Contains("_CameraDepthTexture", StringComparison.Ordinal))
            notes.Add("Samples camera depth texture; bind _CameraDepthTexture in XEngine.");

        return new UnityShaderAuditItem(rel, ext.TrimStart('.'), guid, style, notes);
    }

    private static int CategoryPriority(string category) => category switch
    {
        "trivial" => 0,
        "api-remap" => 1,
        "coroutine-to-xtask" => 2,
        "ui-port" => 3,
        "manual-rewrite" => 4,
        "editor-only-skip" => 5,
        _ => 6,
    };
}
