using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>Conservative source inspection for copying a self-contained ASCII FBX. This parses
/// source structure only; it does not convert models, resolve files, or create runtime resources.</summary>
public static class FbxCopyInspection
{
    public static void RequireSelfContainedAscii(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!FbxAsciiReader.LooksLikeAscii(bytes)) throw new InvalidDataException("Binary FBX copy is not adapted yet.");
        _ = new UTF8Encoding(false, true).GetString(bytes);
        var reader = FbxAsciiReader.Create(bytes);
        var root = reader.ReadRoot();
        if (reader.Version is < 7000 or > 7700) throw new InvalidDataException("Unsupported ASCII FBX version for directory copy.");
        foreach (string required in new[] { "FBXHeaderExtension", "Objects", "Connections" })
        {
            int count = 0;
            foreach (var child in root.Children) if (child.Name == required) count++;
            if (count != 1) throw new InvalidDataException("Missing or duplicate FBX structural root: " + required);
        }
        var pending = new Stack<FbxNode>();
        pending.Push(root);
        while (pending.Count > 0)
            foreach (var node in pending.Pop().Children)
            {
                if (node.Name is "Texture" or "Video" or "FileName" or "Filename" or "RelativeFilename" or "Content")
                    throw new InvalidDataException("FBX file/texture payload references require a path adapter before copying.");
                pending.Push(node);
            }
        foreach (var node in root.FindChild("Objects")!.Children)
            if (node.Name is not ("Geometry" or "Model" or "Material" or "NodeAttribute" or "Deformer" or "Pose"
                or "AnimationStack" or "AnimationLayer" or "AnimationCurveNode" or "AnimationCurve"))
                throw new InvalidDataException("Unsupported FBX object for self-contained copy: " + node.Name);
    }
}
