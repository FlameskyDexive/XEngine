namespace XEngine.Clay.Importer;

/// <summary>Explicit FBX shape-normal policy. Null retains unmodified authored
/// delta streams. Values mirror installed Unity7's Import/Calculate/None API.</summary>
internal sealed record SourceBlendShapeNormalSettings(int Mode, int BaseMode,
    bool DeltaFromImportedNormals = false);
