using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SimCore.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HotPathStringAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Interpolation = new(
        "SKY001", "String interpolation", "Format interpolated strings outside SimCore",
        "Performance", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor Concatenation = new(
        "SKY002", "String concatenation", "Concatenate strings outside SimCore",
        "Performance", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Interpolation, Concatenation);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(
            node => node.ReportDiagnostic(Diagnostic.Create(Interpolation, node.Node.GetLocation())),
            SyntaxKind.InterpolatedStringExpression);
        context.RegisterSyntaxNodeAction(AnalyzeConcatenation, SyntaxKind.AddExpression, SyntaxKind.AddAssignmentExpression);
    }

    private static void AnalyzeConcatenation(SyntaxNodeAnalysisContext context)
    {
        if (context.SemanticModel.GetTypeInfo(context.Node, context.CancellationToken).Type?.SpecialType == SpecialType.System_String)
        {
            context.ReportDiagnostic(Diagnostic.Create(Concatenation, context.Node.GetLocation()));
        }
    }
}
