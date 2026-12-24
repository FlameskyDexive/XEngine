// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Echo;

namespace XEngine.Runtime.Resources;

/// <summary>
/// Builds the embedded default models (Cube, Sphere, ...) as prefabs.
/// A model file is imported into a <see cref="PrefabAsset"/> like any other, so these are too; this
/// exists only because the defaults come from embedded resources rather than the asset database.
/// </summary>
public static class DefaultModels
{
    /// <summary>Loads a default embedded model (Cube, Sphere, etc.) as a prefab.</summary>
    public static PrefabAsset Load(DefaultModel model)
    {
        string fileName = model switch
        {
            DefaultModel.Cube => "Cube.obj",
            DefaultModel.Sphere => "Sphere.obj",
            DefaultModel.Cylinder => "Cylinder.obj",
            DefaultModel.Plane => "Plane.obj",
            DefaultModel.SkyDome => "SkyDome.obj",
            _ => throw new ArgumentException($"Unknown default model: {model}")
        };

        string resourcePath = $"Assets/Defaults/{fileName}";
        using Stream stream = EmbeddedResources.GetStream(resourcePath);
        var result = new PrefabAsset { Name = model.ToString(), InstanceType = PrefabInstanceType.Model };

        // Load via the lightweight built-in OBJ loader so default primitives never force Players
        // to link Clay/Unwrapper. Embedded defaults have no companion .mtl, so the resulting GO
        // has a MeshRenderer pointing at the built-in mesh with an empty Materials list.
        Mesh mesh = SimpleObjMeshLoader.Load(
            stream,
            model.ToString(),
            recalculateNormals: true,
            calculateTangents: true);
        mesh.AssetID = BuiltInAssets.GuidForMesh(model);
        mesh.AssetPath = $"$Default:Mesh/{model}";
        var rootGo = new GameObject(model.ToString());
        var renderer = rootGo.AddComponent<MeshRenderer>();
        renderer.Mesh = new AssetRef<Mesh>(mesh);
        result.GameObjectData = Serializer.Serialize(typeof(object), rootGo);

        result.AssetPath = $"$Default:{model}";
        result.AssetID = BuiltInAssets.GuidFor(model);
        return result;
    }
}
