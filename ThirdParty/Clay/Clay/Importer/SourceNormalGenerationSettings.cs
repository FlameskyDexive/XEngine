namespace XEngine.Clay.Importer;

/// <summary>Import-local opt-in policy. Values follow the installed Unity7 API.
/// Kept internal until all format adapters carry their own source topology.</summary>
internal sealed record SourceNormalGenerationSettings(int Source, float Angle, int Weighting,
    bool Recalculate, bool GenerateMissing);
