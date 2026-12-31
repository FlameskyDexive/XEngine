using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XEngine.Analyzers;

/// <summary>
/// DOTS0001 / DOTS0004: enforces unmanaged (blittable) struct fields for ECS components
/// (<c>IComponentData</c>/<c>IBufferElementData</c>) and flags managed fields in DOTS jobs.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DotsComponentUnmanagedAnalyzer : DiagnosticAnalyzer
{
    private const string ComponentInterface = "XEngine.Ecs.IComponentData";
    private const string SharedComponentInterface = "XEngine.Ecs.ISharedComponentData";
    private const string JobInterface = "XEngine.Jobs.IJob";
    private const string JobForInterface = "XEngine.Jobs.IJobFor";
    private const string JobParallelForInterface = "XEngine.Jobs.IJobParallelFor";
    private const string JobParallelForBatchInterface = "XEngine.Jobs.IJobParallelForBatch";
    private const string JobChunkInterface = "XEngine.Ecs.IJobChunk";

    private static readonly DiagnosticDescriptor s_componentRule = new(
        DiagnosticIds.DotsComponentUnmanaged,
        "ECS component must be unmanaged",
        "ECS component '{0}' contains managed field '{1}' of type '{2}'. IComponentData and IBufferElementData must be unmanaged structs.",
        "Performance",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor s_jobFieldRule = new(
        DiagnosticIds.DotsJobManagedField,
        "DOTS job contains managed field",
        "DOTS job '{0}' contains managed field '{1}' of type '{2}', preventing the zero-allocation unmanaged inline payload fast path",
        "Performance",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(s_componentRule, s_jobFieldRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext ctx)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || type.TypeKind != TypeKind.Struct)
            return;

        bool isComponent = false;
        bool isShared = false;
        bool isJob = false;

        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            string name = iface.ToDisplayString();
            if (name == ComponentInterface) isComponent = true;
            else if (name == SharedComponentInterface) isShared = true;
            else if (name is JobInterface or JobForInterface or JobParallelForInterface or JobParallelForBatchInterface or JobChunkInterface)
                isJob = true;
        }

        if (!isComponent && !isJob)
            return;

        foreach (ISymbol member in type.GetMembers())
        {
            if (member is not IFieldSymbol field || field.IsStatic || field.IsImplicitlyDeclared)
                continue;

            if (field.Type.IsUnmanagedType)
                continue;

            Location loc = field.Locations.Length > 0 ? field.Locations[0] : type.Locations[0];
            string fieldTypeName = field.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

            if (isComponent && !isShared)
                ctx.ReportDiagnostic(Diagnostic.Create(s_componentRule, loc, type.Name, field.Name, fieldTypeName));
            else if (isJob)
                ctx.ReportDiagnostic(Diagnostic.Create(s_jobFieldRule, loc, type.Name, field.Name, fieldTypeName));
        }
    }
}
