using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ProgressOnderwijsUtils.Analyzers;

/// <summary>
/// A method marked [RunsInRolledBackTransaction] tells the UnmarkedTransactionErrorAnalyzer that the function given to it is never committed.
/// Analyzers can't see method bodies across assemblies, so the mark carries that knowledge along; this analyzer checks it where the method is defined.
/// A method is rightly marked when it hands its function that takes a PDbTransactionWriter only to marked methods, or when it starts the transaction itself and never commits it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RunsInRolledBackTransactionAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Rule = new(
#pragma warning disable RS2008 // Enable analyzer release tracking - why would we care?
        "POU1007",
#pragma warning restore RS2008 // Enable analyzer release tracking
        "RunsInRolledBackTransaction must match what the method does",
        "'{0}' {1}",
        "Functional",
        DiagnosticSeverity.Warning,
        true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => [Rule,];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationBlockAction(AnalyzeMethod);
    }

    public static bool IsMarked(IMethodSymbol method)
        => method.OriginalDefinition.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "RunsInRolledBackTransactionAttribute")
            || method.ReducedFrom is { } extensionMethod && IsMarked(extensionMethod);

    static void AnalyzeMethod(OperationBlockAnalysisContext context)
    {
        if (context.OwningSymbol is not IMethodSymbol method || method.Locations.FirstOrDefault() is not { } location) {
            return;
        }
        var operations = context.OperationBlocks.SelectMany(block => block.DescendantsAndSelf()).ToArray();
        var handsOnItsFunction = method.Parameters.Any(parameter => TakesATransaction(parameter.Type) && IsOnlyHandedToMarkedMethods(parameter, operations));
        if (IsMarked(method)) {
            if (!handsOnItsFunction && !StartsATransactionItNeverCommits(operations)) {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rule,
                        location,
                        method.Name,
                        "is marked [RunsInRolledBackTransaction], but neither hands its function only to methods marked so, nor starts a transaction it never commits"
                    )
                );
            }
        } else if (handsOnItsFunction) {
            context.ReportDiagnostic(
                Diagnostic.Create(Rule, location, method.Name, "hands its function only to methods that run it in a rolled back transaction: mark it [RunsInRolledBackTransaction]")
            );
        }
    }

    static bool TakesATransaction(ITypeSymbol type)
        => type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke, } && invoke.Parameters.Any(parameter => parameter.Type.Name == "PDbTransactionWriter");

    static bool IsOnlyHandedToMarkedMethods(IParameterSymbol parameter, IOperation[] operations)
    {
        var references = operations.OfType<IParameterReferenceOperation>().Where(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter)).ToArray();
        return references.Any() && references.All(IsWithinArgumentOfMarkedMethod);
    }

    static bool IsWithinArgumentOfMarkedMethod(IOperation operation)
    {
        for (var current = operation.Parent; current != null; current = current.Parent) {
            if (current is IArgumentOperation { Parent: IInvocationOperation invocation, } && IsMarked(invocation.TargetMethod)) {
                return true;
            }
        }
        return false;
    }

    static bool StartsATransactionItNeverCommits(IOperation[] operations)
    {
        var invoked = operations.OfType<IInvocationOperation>().Select(invocation => invocation.TargetMethod.Name).ToArray();
        return invoked.Contains("StartTransaction") && !invoked.Contains("CommitAndDispose");
    }
}
