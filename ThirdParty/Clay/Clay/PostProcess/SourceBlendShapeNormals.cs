using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;
using XEngine.Vector;

namespace XEngine.Clay.PostProcess;

/// <summary>Explicit FBX shape normals, before tangent generation and complete-stream
/// dedup. Working geometry is import-local and reused one frame at a time.</summary>
internal static class SourceBlendShapeNormals
{
    internal static void Run(IntermediateScene scene, ImportContext context,
        SourceBlendShapeNormalSettings settings)
    {
        if (context.Format != "fbx") throw new ImportException("Explicit blend-shape normals require FBX source topology.", context.SourcePath, context.Format);
        if (settings.Mode is < 0 or > 2 || settings.BaseMode is < 0 or > 2)
            throw new ImportException("Invalid blend-shape normal policy.", context.SourcePath, context.Format);
        var policy=context.Settings.SourceNormalGeneration
            ?? throw new ImportException("Explicit blend-shape normals require a source normal policy.", context.SourcePath, context.Format);
        int mode=settings.BaseMode==2?2:settings.Mode==0&&settings.BaseMode==1?1:settings.Mode;
        for(int m=0;m<scene.Meshes.Count;m++)if(scene.Meshes[m].BlendShapes.Count>0)Validate(scene.Meshes[m],mode==0);
        policy=policy with {Recalculate=settings.BaseMode==1,GenerateMissing=settings.BaseMode==0};
        SourceNormalGeneration.Run(scene,context,policy);
        var domains=new Dictionary<SourceNormalTopology,List<IntermediateMesh>>();
        for(int m=0;m<scene.Meshes.Count;m++)
        {
            var mesh=scene.Meshes[m];
            if(settings.BaseMode==2){mesh.Normals=null;mesh.Tangents=null;}
            if(mode==2){Clear(mesh);continue;}
            if(mesh.NormalTopology is not {} topology)
            {
                if(mesh.BlendShapes.Count==0)continue;
                throw new ImportException("Blend-shape normals require retained FBX source topology.",context.SourcePath,context.Format);
            }
            if(!domains.TryGetValue(topology,out var list))domains.Add(topology,list=new());
            list.Add(mesh);
        }
        foreach(var domain in domains)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            bool hasShapes=false;
            foreach(var part in domain.Value)hasShapes|=part.BlendShapes.Count>0;
            if(!hasShapes)continue;
            ValidateDomain(domain.Value,context,mode==0||settings.DeltaFromImportedNormals);
            if(mode==0)Import(domain.Key,domain.Value,context);
            else Calculate(domain.Value,context,policy,settings.DeltaFromImportedNormals);
        }
    }

    private static void ValidateDomain(List<IntermediateMesh> parts,ImportContext context,bool importedBasisRequired)
    {
        var reference=parts[0].BlendShapes;
        foreach(var mesh in parts)
        {
            if(mesh.BlendShapes.Count!=reference.Count)
                throw new ImportException("FBX material parts have inconsistent shape channels.",context.SourcePath,context.Format);
            if(importedBasisRequired)
            {
                if(mesh.Normals is not {} normals||normals.Count!=mesh.Positions.Count)
                    throw new ImportException("Shape normal policy requires a complete base normal stream.",context.SourcePath,context.Format);
                foreach(var n in normals)if(!float.IsFinite(n.X)||!float.IsFinite(n.Y)||!float.IsFinite(n.Z))
                    throw new ImportException("Shape normal policy requires finite base normals.",context.SourcePath,context.Format);
            }
            for(int s=0;s<reference.Count;s++)
            {
                var a=reference[s];var b=mesh.BlendShapes[s];
                if(a.Name!=b.Name||a.Frames.Count!=b.Frames.Count)
                    throw new ImportException("FBX material parts have inconsistent shape frames.",context.SourcePath,context.Format);
                for(int f=0;f<a.Frames.Count;f++)if(a.Frames[f].Weight!=b.Frames[f].Weight)
                    throw new ImportException("FBX material parts have inconsistent shape weights.",context.SourcePath,context.Format);
            }
        }
    }

    private static void Calculate(List<IntermediateMesh> parts,ImportContext context,
        SourceNormalGenerationSettings policy,bool deltaFromImported)
    {
        var scene=new IntermediateScene();
        var weights=new Dictionary<IntermediateMesh,List<Float3>>();
        for(int m=0;m<parts.Count;m++)
        {
            var original=parts[m];
            var work=new IntermediateMesh{NormalTopology=original.NormalTopology,SourceVertices=original.SourceVertices,
                PrimitiveKinds=original.PrimitiveKinds};
            work.Positions.AddRange(original.Positions);
            work.Faces.AddRange(original.Faces); // Evaluation never mutates these source indices.
            work.BlendShapes.AddRange(original.BlendShapes); // Every position frame constrains welding.
            scene.Meshes.Add(work);weights.Add(work,original.Positions);
        }
        var groups=SourceNormalGeneration.PrepareMorphDisplacementGroups(scene,context);
        var origins=deltaFromImported?null:SourceNormalGeneration.Evaluate(scene,context,policy,morphDisplacementGroups:groups);
        for(int s=0;s<parts[0].BlendShapes.Count;s++)
        for(int f=0;f<parts[0].BlendShapes[s].Frames.Count;f++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            for(int m=0;m<parts.Count;m++)
            {
                var original=parts[m];var work=scene.Meshes[m];var frame=original.BlendShapes[s].Frames[f];
                for(int v=0;v<work.Positions.Count;v++)work.Positions[v]=original.Positions[v]+frame.DeltaPositions[v];
            }
            var evaluated=SourceNormalGeneration.Evaluate(scene,context,policy,weights,groups);
            for(int m=0;m<parts.Count;m++)
            {
                var original=parts[m];var work=scene.Meshes[m];
                if(!evaluated.TryGetValue(work,out var normals))
                    throw new ImportException("Blend-shape normal calculation requires triangle surfaces.",context.SourcePath,context.Format);
                for(int v=0;v<normals.Length;v++)normals[v]-=deltaFromImported?original.Normals![v]:origins![work][v];
                Publish(original,s,f,normals);
            }
        }
    }

    private static void Import(SourceNormalTopology topology,List<IntermediateMesh> parts,ImportContext context)
    {
        var polygons=topology.FbxPolygons
            ?? throw new ImportException("Imported shape normals require original polygon corners.",context.SourcePath,context.Format);
        var controls=new Dictionary<int,(IntermediateMesh Mesh,int Vertex)>();
        var cornerNormals=new Dictionary<(int Polygon,int Control),Float3>();
        foreach(var mesh in parts)
        for(int v=0;v<mesh.Positions.Count;v++)
        {
            var source=mesh.SourceVertices![v];controls.TryAdd(source.ControlPoint,(mesh,v));
            var key=(source.Polygon,source.ControlPoint);var normal=mesh.Normals![v];
            if(cornerNormals.TryGetValue(key,out var existing)&&existing!=normal)
                throw new ImportException("Imported shape normals require unambiguous original polygon corners.",context.SourcePath,context.Format);
            cornerNormals[key]=normal;
        }
        for(int s=0;s<parts[0].BlendShapes.Count;s++)
        for(int f=0;f<parts[0].BlendShapes[s].Frames.Count;f++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            Dictionary<(int Control,Float3 Normal),Double3>? fallback=null;
            foreach(var mesh in parts)
            {
                var frame=mesh.BlendShapes[s].Frames[f];var deltas=new Float3[mesh.Positions.Count];
                for(int v=0;v<deltas.Length;v++)
                {
                    if(frame.NormalTargets is not { } targets||!targets[v])continue;
                    var basis=mesh.Normals![v];var authored=frame.DeltaNormals?[v]??Float3.Zero;
                    if(authored!=Float3.Zero)deltas[v]=Normalize(new Double3(basis+authored))-basis;
                    else
                    {
                        fallback??=Fallback();
                        fallback.TryGetValue((mesh.SourceVertices![v].ControlPoint,basis),out var sum);
                        deltas[v]=Normalize(sum)-basis;
                    }
                }
                Publish(mesh,s,f,deltas);
            }
            Dictionary<(int Control,Float3 Normal),Double3> Fallback()
            {
                var sums=new Dictionary<(int Control,Float3 Normal),Double3>();
                for(int polygonIndex=0;polygonIndex<polygons.Length;polygonIndex++)
                {
                    var polygon=polygons[polygonIndex];
                    if(polygon.Length<3)continue;
                    for(int c=0;c<polygon.Length;c++)
                    {
                        int point=polygon[c];var p=Position(point);
                        var cross=Double3.Cross(Position(polygon[(c+1)%polygon.Length])-p,Position(polygon[(c+polygon.Length-1)%polygon.Length])-p);
                        if(topology.FbxPolygonWindingFlipped)cross=-cross;
                        if(!cornerNormals.TryGetValue((polygonIndex,point),out var normal))continue;
                        var key=(point,normal);sums.TryGetValue(key,out var sum);sums[key]=sum+cross;
                    }
                }
                return sums;
            }
            Double3 Position(int control)
            {
                if(!controls.TryGetValue(control,out var source))
                    throw new ImportException("Shape normal fallback references an unavailable source control point.",context.SourcePath,context.Format);
                return new Double3(source.Mesh.Positions[source.Vertex]+source.Mesh.BlendShapes[s].Frames[f].DeltaPositions[source.Vertex]);
            }
        }
    }

    private static Float3 Normalize(Double3 value)
    {
        double length=Double3.Length(value);
        if(!double.IsFinite(length))throw new ArgumentException("Shape normals require finite values.");
        return length>0?new Float3((float)(value.X/length),(float)(value.Y/length),(float)(value.Z/length)):Float3.Zero;
    }

    private static void Validate(IntermediateMesh mesh,bool normalsRequired)
    {
        int n=mesh.Positions.Count;
        for(int v=0;v<n;v++)
        {
            var p=mesh.Positions[v];
            if(!float.IsFinite(p.X)||!float.IsFinite(p.Y)||!float.IsFinite(p.Z))
                throw new ArgumentException("Shape normals require finite base positions.");
        }
        for(int s=0;s<mesh.BlendShapes.Count;s++)
        for(int f=0;f<mesh.BlendShapes[s].Frames.Count;f++)
        {
            var frame=mesh.BlendShapes[s].Frames[f];
            if(!float.IsFinite(frame.Weight)||frame.DeltaPositions.Length!=n||frame.DeltaNormals is {} normals&&normals.Length!=n
                ||frame.NormalTargets is {} targets&&targets.Length!=n)
                throw new ArgumentException("Shape normal source stream length mismatch.");
            for(int v=0;v<n;v++)
            {
                var p=frame.DeltaPositions[v];
                if(!float.IsFinite(p.X)||!float.IsFinite(p.Y)||!float.IsFinite(p.Z))
                    throw new ArgumentException("Shape normals require finite position frames.");
                if(normalsRequired&&frame.DeltaNormals is {} values)
                {
                    var d=values[v];if(!float.IsFinite(d.X)||!float.IsFinite(d.Y)||!float.IsFinite(d.Z))
                        throw new ArgumentException("Shape normals require finite authored deltas.");
                }
            }
        }
    }

    private static void Clear(IntermediateMesh mesh)
    {
        for(int s=0;s<mesh.BlendShapes.Count;s++)for(int f=0;f<mesh.BlendShapes[s].Frames.Count;f++)Publish(mesh,s,f,null);
    }
    private static void Publish(IntermediateMesh mesh,int shape,int frame,Float3[]? normals)
    {
        var source=mesh.BlendShapes[shape].Frames[frame];
        mesh.BlendShapes[shape].Frames[frame]=new(){Weight=source.Weight,DeltaPositions=source.DeltaPositions,
            DeltaNormals=normals,DeltaTangents=source.DeltaTangents};
    }
}
