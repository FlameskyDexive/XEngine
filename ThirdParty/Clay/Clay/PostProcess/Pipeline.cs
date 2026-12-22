// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;

namespace XEngine.Clay.PostProcess;

/// <summary>
/// Runs all registered post-process steps in canonical order, executing each whose
/// <see cref="IPostProcess.Flag"/> appears in <see cref="ImportContext.Settings"/>.
/// </summary>
internal sealed class Pipeline
{
    private readonly ImportContext _context;
    private readonly List<IPostProcess> _orderedSteps;

    public Pipeline(ImportContext context)
    {
        _context = context;
        _orderedSteps = BuildCanonicalOrder();
    }

    public void Run(IntermediateScene scene)
    {
        var flags = _context.Settings.PostProcess;
        foreach (var step in _orderedSteps)
        {
            if (step is GenerateSmoothNormalsStep)
            {
                if (_context.Settings.SourceBlendShapeNormals is { } shapes)
                {
                    SourceBlendShapeNormals.Run(scene, _context, shapes);
                    continue; // The explicit policy owns base and shape normals.
                }
                else if (_context.Settings.SourceNormalGeneration is { } policy)
                    SourceNormalGeneration.Run(scene, _context, policy);
            }
            if (step is GenerateNormalsStep && _context.Settings.SourceBlendShapeNormals is not null) continue;
            // Source identity is meaningful only before vertex remapping/optimization.
            // Release at this phase boundary even when tangent generation is disabled.
            if (step is CalcTangentSpaceStep) ReleaseNormalTopology(scene);
            if ((flags & step.Flag) == 0)
                continue;

            _context.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                step.Execute(scene, _context);
            }
            catch (ImportException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ImportException(
                    $"Post-process step '{step.Name}' threw: {ex.Message}",
                    _context.SourcePath,
                    _context.Format,
                    ex);
            }
        }
    }

    private static void ReleaseNormalTopology(IntermediateScene scene)
    {
        for (int m = 0; m < scene.Meshes.Count; m++)
        {
            scene.Meshes[m].NormalTopology = null;
            scene.Meshes[m].SourceVertices = null;
            scene.Meshes[m].SourceControlPoints = null;
            scene.Meshes[m].SourcePolygons = null;
        }
    }

    /// <summary>
    /// Canonical execution order. Earlier steps massage raw topology, then geometry transforms run,
    /// then dedup, then skin/weight work, then graph + mesh optimizers, then validation.
    /// </summary>
    private static List<IPostProcess> BuildCanonicalOrder() => new()
    {
        // Topology cleanup first so later steps see only valid faces.
        new TriangulateStep(),
        new RemoveDegeneratesStep(),
        new FindInvalidDataStep(),
        new SortByPrimitiveTypeStep(),

        // Geometry transforms.
        new GlobalScaleStep(),
        new FlipUVsStep(),
        new FlipWindingOrderStep(),
        new ConvertCoordinateSystemStep(),

        // Normals come after every step that can change winding or handedness, since a face normal
        // is derived from it. Smooth runs before flat so that if both flags are set the smooth
        // result wins and the flat step finds the normals already present.
        new GenerateSmoothNormalsStep(),
        new GenerateNormalsStep(),

        // Per-vertex computations + dedup.
        new CalcTangentSpaceStep(),
        new JoinIdenticalVerticesStep(),

        // Skin / animation finalize.
        new LimitBoneWeightsStep(),
        new DeboneStep(),
        new PopulateSkeletonsStep(),
        new BindPoseConsistencyStep(),

        // Graph / mesh optimizers.
        new OptimizeMeshesStep(),
        new OptimizeGraphStep(),
        new SplitLargeMeshesStep(),
        new ImproveCacheLocalityStep(),
        new OptimizeVertexOrderStep(),

        // Bookkeeping.
        new EmbedTexturesStep(),
        new ValidateDataStructureStep(),
    };
}
