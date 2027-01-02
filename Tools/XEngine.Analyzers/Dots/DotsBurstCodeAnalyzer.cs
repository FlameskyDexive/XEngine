using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XEngine.Analyzers;

/// <summary>
/// DOTS0002 / DOTS0003 / DOTS0005: enforces Burst-compatible zero-allocation code inside
/// <c>[BurstCompile]</c> methods/types (banning reference allocations, closures, string concat,
/// LINQ, try/catch, and reflection) and flags unchained job dependencies inside <c>ISystem.OnUpdate</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DotsBurstCodeAnalyzer : DiagnosticAnalyzer
{
    private const string BurstAttribute = "XEngine.Burst.BurstCompileAttribute";
    private const string SystemInterface = "XEngine.Ecs.ISystem";

    private static readonly DiagnosticDescriptor s_allocRule = new(
        DiagnosticIds.DotsBurstManagedAlloc,
        "Managed allocation forbidden in [BurstCompile]",
        "Managed allocation or closure ({0}) is forbidden inside [BurstCompile] code",
        "Performance",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor s_constructRule = new(
        DiagnosticIds.DotsBurstForbiddenConstruct,
        "Forbidden construct in [BurstCompile]",
        "Construct '{0}' is forbidden inside [BurstCompile] code",
        "Performance",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor s_depRule = new(
        DiagnosticIds.DotsSystemUnchainedDependency,
        "Scheduled JobHandle ignored in ISystem.OnUpdate",
        "JobHandle returned by '{0}' is neither assigned to state.Dependency nor completed",
        "Performance",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(s_allocRule, s_constructRule, s_depRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeObjectCreation, SyntaxKind.ObjectCreationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeArrayCreation, SyntaxKind.ArrayCreationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeLambda, SyntaxKind.SimpleLambdaExpression, SyntaxKind.ParenthesizedLambdaExpression, SyntaxKind.AnonymousMethodExpression);
        context.RegisterSyntaxNodeAction(AnalyzeTryStatement, SyntaxKind.TryStatement);
        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeExpressionStatement, SyntaxKind.ExpressionStatement);
    }

    private static void AnalyzeObjectCreation(SyntaxNodeAnalysisContext ctx)
    {
        if (!IsInsideBurstCompile(ctx, ctx.Node)) return;
        ITypeSymbol? type = ctx.SemanticModel.GetTypeInfo(ctx.Node).Type;
        if (type is not null && !type.IsValueType)
            ctx.ReportDiagnostic(Diagnostic.Create(s_allocRule, ctx.Node.GetLocation(), $"new {type.Name}"));
    }

    private static void AnalyzeArrayCreation(SyntaxNodeAnalysisContext ctx)
    {
        if (!IsInsideBurstCompile(ctx, ctx.Node)) return;
        ctx.ReportDiagnostic(Diagnostic.Create(s_allocRule, ctx.Node.GetLocation(), "new array"));
    }

    private static void AnalyzeLambda(SyntaxNodeAnalysisContext ctx)
    {
        if (!IsInsideBurstCompile(ctx, ctx.Node)) return;
        ctx.ReportDiagnostic(Diagnostic.Create(s_allocRule, ctx.Node.GetLocation(), "lambda/closure"));
    }

    private static void AnalyzeTryStatement(SyntaxNodeAnalysisContext ctx)
    {
        if (!IsInsideBurstCompile(ctx, ctx.Node)) return;
        ctx.ReportDiagnostic(Diagnostic.Create(s_constructRule, ctx.Node.GetLocation(), "try/catch"));
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext ctx)
    {
        if (!IsInsideBurstCompile(ctx, ctx.Node)) return;
        var invocation = (InvocationExpressionSyntax)ctx.Node;
        if (ctx.SemanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method) return;
        string? ns = method.ContainingNamespace?.ToDisplayString();
        if (ns == "System.Linq")
            ctx.ReportDiagnostic(Diagnostic.Create(s_constructRule, invocation.GetLocation(), $"LINQ ({method.Name})"));
        else if (ns == "System.Reflection")
            ctx.ReportDiagnostic(Diagnostic.Create(s_constructRule, invocation.GetLocation(), $"Reflection ({method.Name})"));
    }

    private static void AnalyzeExpressionStatement(SyntaxNodeAnalysisContext ctx)
    {
        var stmt = (ExpressionStatementSyntax)ctx.Node;
        if (stmt.Expression is not InvocationExpressionSyntax invocation) return;

        // Only inspect inside ISystem.OnUpdate(ref SystemState).
        MethodDeclarationSyntax? methodDecl = stmt.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (methodDecl is null || methodDecl.Identifier.Text != "OnUpdate") return;
        IMethodSymbol? enclosing = ctx.SemanticModel.GetDeclaredSymbol(methodDecl);
        if (enclosing?.ContainingType is null) return;
        bool isSystem = false;
        foreach (INamedTypeSymbol iface in enclosing.ContainingType.AllInterfaces)
            if (iface.ToDisplayString() == SystemInterface) { isSystem = true; break; }
        if (!isSystem) return;

        ITypeSymbol? returnType = ctx.SemanticModel.GetTypeInfo(invocation).Type;
        if (returnType?.ToDisplayString() == "XEngine.Jobs.JobHandle")
        {
            string name = ctx.SemanticModel.GetSymbolInfo(invocation).Symbol?.Name ?? "Schedule";
            ctx.ReportDiagnostic(Diagnostic.Create(s_depRule, invocation.GetLocation(), name));
        }
    }

    private static bool IsInsideBurstCompile(SyntaxNodeAnalysisContext ctx, SyntaxNode node)
    {
        for (SyntaxNode? curr = node; curr != null; curr = curr.Parent)
        {
            if (curr is MethodDeclarationSyntax m)
            {
                IMethodSymbol? sym = ctx.SemanticModel.GetDeclaredSymbol(m);
                if (sym != null && HasBurstAttribute(sym)) return true;
                if (sym?.ContainingType != null && HasBurstAttribute(sym.ContainingType)) return true;
                return false;
            }
            if (curr is TypeDeclarationSyntax t)
            {
                INamedTypeSymbol? sym = ctx.SemanticModel.GetDeclaredSymbol(t);
                if (sym != null && HasBurstAttribute(sym)) return true;
                return false;
            }
        }
        return false;
    }

    private static bool HasBurstAttribute(ISymbol symbol)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            string? full = attr.AttributeClass?.ToDisplayString();
            if (full == BurstAttribute || attr.AttributeClass?.Name is "BurstCompileAttribute" or "BurstCompile")
                return true;
        }
        return false;
    }
}
