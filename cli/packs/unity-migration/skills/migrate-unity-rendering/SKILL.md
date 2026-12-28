---
name: migrate-unity-rendering
description: Stage 2 of Unity-to-XEngine migration — migrate ProjectSettings, convert URP/Built-in render pipeline & VolumeProfiles into XEngine Standard Render Pipeline, and convert materials with shader-map.json.
---

# migrate-unity-rendering

Use this skill to align project settings, convert render pipeline and post-processing assets into native **Standard Render Pipeline** assets, and translate Unity `.mat` files into native Echo `.mat` files.

## Step 1: Migrate project settings (`unity_migrate_settings`)

Converts Unity `ProjectSettings/*.asset` (TagManager, DynamicsManager, TimeManager, EditorBuildSettings, ProjectSettings) into native `ProjectSettings/*.yaml`:

```sh
xengine unity-migrate-settings --unity-project "<SrcUnityDir>" --dry-run
xengine unity-migrate-settings --unity-project "<SrcUnityDir>"
```

Check results with `project-settings-inspect` (`"Tags & Layers.yaml"`, `"Physics.yaml"`, `"Time.yaml"`, `"Build.yaml"`).

## Step 2: Convert pipeline & VolumeProfiles (`unity_convert_pipeline`)

Converts source URP or Built-in render settings + Quality shadow/AA settings + VolumeProfile `.asset` files into native:
- `Assets/Settings/Pipeline/StandardPipeline.pipeline` (`StandardRenderPipelineAsset`)
- `Assets/Settings/Pipeline/StandardRenderer.renderer` (`StandardRenderData`)
- Native `.volumeprofile` assets (Bloom, Tonemap, ColorAdjustments, Vignette)
- Binds `ActivePipeline` in `ProjectSettings/Graphics.yaml`

```sh
xengine unity-convert-pipeline --unity-project "<SrcUnityDir>" --destination-folder "Assets/Settings/Pipeline"
```

Review `.xengine/migration/pipeline-report.json` for detected custom RendererFeatures and applied parameter conversions (e.g. HDR, RenderScale, ShadowAtlasSize, ShadowDistance, MaxShadowCascades, Antialiasing/MSAA). Fine-tune with `asset-data-patch` or `volume-patch` (see `edit-pipeline` and `edit-volume`).

## Step 3: Author `shader-map.json` and convert materials (`unity_convert_materials`)

Ensure raw textures were imported first (`unity-import-raw`) so `.xengine/migration/unity-guid-map.json` contains texture GUIDs.

Built-in URP and Built-in shaders map automatically (`Default/Standard`, `Default/StandardTransparent`, `Default/Unlit`, `Default/Particle`, `Default/Sprite`, `Default/SpriteLit`, `Default/DefaultUI`, `Default/DefaultText`, `Default/ProceduralSkybox`, `Default/CubemapSkybox`). Note that XEngine's `Default/Standard` enables alpha clipping by default, so the converter explicitly sets `_AlphaClip = 0` for opaque Unity materials.

For project-specific custom shaders, edit `.xengine/migration/shader-map.json`:

```json
{
  "rules": [
    {
      "match": { "unityShaderGuid": "<32-hex-guid>", "shaderName": "Game/Toon" },
      "targetShader": "Assets/Shaders/GameToon.shader",
      "textures": { "_BaseMap": "_MainTex", "_BumpMap": "_NormalTex" },
      "colors": { "_BaseColor": { "target": "_MainColor", "srgbToLinear": true } },
      "floats": { "_Cutoff": "_AlphaCutoff" },
      "defaults": { "_floats/_AlphaClip": "0" }
    }
  ]
}
```

Run material conversion:
```sh
xengine unity-convert-materials --unity-project "<SrcUnityDir>" --destination "Assets/Migrated"
```

Check `.xengine/migration/unmapped-shaders.json`. For every remaining custom shader:
1. Port the shader as an XEngine `.shader` or `.shadergraph` (see `edit-shader-graph`).
2. Add its rule to `.xengine/migration/shader-map.json`.
3. Re-run `unity-convert-materials` (existing `.mat.meta` GUIDs are preserved so scenes/prefabs stay linked).
