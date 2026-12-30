using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ProgressOnderwijsUtils.Analyzers;

/// <summary>
/// A method marked [RunsInRolledBackTransaction] tells the UnmarkedTransactionErrorAnalyzer that the function given to it is never committed.
/// Analyzers can't see method bodies across assemblies, so the mark carries that knowledge along; this analyzer checks it where the method is defined.
/// A method is rightly marked when it runs every function it takes that takes a PDbTransactionWriter in a rolled back transaction: by handing it only to marked methods,
/// or by calling it with a transaction it starts itself with using and never commits.
/// Known limits: what a method does with a transaction that it gives to another method isn't followed, so a helper that commits it isn't seen;
/// and a CommitAndDispose anywhere in the method counts against every transaction it starts, also when it commits another one.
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
        DiagnosticSeverity.Error,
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
        if (context.OwningSymbol is not IMethodSymbol { Locations: { Length: > 0, } locations, } method || locations[0] is not { } location) {
            return;
        }
        var operations = context.OperationBlocks.SelectMany(block => block.DescendantsAndSelf()).ToArray();
        var functions = method.Parameters.Where(parameter => TakesATransaction(parameter.Type)).ToArray();
        if (IsMarked(method)) {
            var isRightlyMarked = functions.Any()
                ? functions.All(function => IsOnlyRunInRolledBackTransactions(function, operations))
                : StartsATransactionItNeverCommits(operations).Any();
            if (!isRightlyMarked) {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rule,
                        location,
                        method.Name,
                        "is marked [RunsInRolledBackTransaction], but doesn't run every function it takes in a rolled back transaction: hand each only to methods marked so, or run it in a transaction you start with using and never commit"
                    )
                );
            }
        } else if (functions.Any() && functions.All(function => IsOnlyHandedToMarkedMethods(function, operations))) {
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, method.Name, "hands its function only to methods that run it in a rolled back transaction: mark it [RunsInRolledBackTransaction]"));
        }
    }

    static bool TakesATransaction(ITypeSymbol type)
        => type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke, } && invoke.Parameters.Any(parameter => parameter.Type.Name == "PDbTransactionWriter");

    static IParameterReferenceOperation[] References(IParameterSymbol parameter, IOperation[] operations)
        => operations.OfType<IParameterReferenceOperation>().Where(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter)).ToArray();

    static bool IsOnlyHandedToMarkedMethods(IParameterSymbol function, IOperation[] operations)
        => References(function, operations) is { Length: > 0, } references && references.All(IsHandedToMarkedMethod);

    static bool IsOnlyRunInRolledBackTransactions(IParameterSymbol function, IOperation[] operations)
    {
        var started = StartsATransactionItNeverCommits(operations).ToImmutableHashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        return References(function, operations) is { Length: > 0, } references
            && references.All(reference => IsHandedToMarkedMethod(reference) || IsCalledWithOneOf(reference, started));
    }

    /// <summary>
    /// The nearest method that receives the function to run it in a transaction decides: a marked method further out doesn't help when one nearer commits.
    /// A method that returns a delegate only wraps the function, so the search goes on past it.
    /// The function itself must be run or handed on: one that is only returned from a function given to a marked method, leaves it without having run.
    /// </summary>
    static bool IsHandedToMarkedMethod(IOperation reference)
    {
        var call = reference.Parent is IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke, } invoked && invoked.Instance == reference ? invoked : null;
        if (call == null && !IsGivenAsArgument(reference)) {
            return false;
        }
        var writersCalledWith = call?.Arguments.Select(argument => WithoutConversions(argument.Value)).Where(value => value?.Type?.Name == "PDbTransactionWriter").ToArray() ?? [];
        for (var current = reference; current.Parent is { } parent; current = parent) {
            if (parent is IArgumentOperation { Parent: IInvocationOperation invocation, Parameter.Type: var parameterType, }) {
                if (IsMarked(invocation.TargetMethod)) {
                    return writersCalledWith.All(writer => IsGivenBy(writer, parent));
                }
                if (TakesATransaction(parameterType) && invocation.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate, }) {
                    return false;
                }
            }
        }
        return false;
    }

    static bool IsGivenAsArgument(IOperation reference)
    {
        var current = reference;
        while (current.Parent is IConversionOperation or IDelegateCreationOperation or IParenthesizedOperation) {
            current = current.Parent;
        }
        return current.Parent is IArgumentOperation { Parent: IInvocationOperation, };
    }

    /// <summary>
    /// A function that is called within a function given to a marked method must be called with the transaction that method gives, not with another one:
    /// so with the parameter of the very function that is given, not of one that is made within it and can run later.
    /// </summary>
    static bool IsGivenBy(IOperation? writer, IOperation argumentOfMarkedMethod)
        => writer is IParameterReferenceOperation { Parameter.ContainingSymbol: var function, }
            && argumentOfMarkedMethod is IArgumentOperation { Value: var given, }
            && FunctionOf(given) is { } givenFunction
            && SymbolEqualityComparer.Default.Equals(givenFunction.Symbol, function);

    static IAnonymousFunctionOperation? FunctionOf(IOperation? operation)
        => operation switch {
            IAnonymousFunctionOperation function => function,
            IConversionOperation { Operand: var operand, } => FunctionOf(operand),
            IDelegateCreationOperation { Target: var target, } => FunctionOf(target),
            IParenthesizedOperation { Operand: var operand, } => FunctionOf(operand),
            _ => null,
        };

    static bool IsCalledWithOneOf(IOperation reference, ImmutableHashSet<ILocalSymbol> started)
        => reference.Parent is IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke, } invocation
            && invocation.Instance == reference
            && invocation.Arguments.Select(argument => WithoutConversions(argument.Value)).Where(value => value?.Type?.Name == "PDbTransactionWriter").ToArray() is { Length: > 0, } writers
            && writers.All(writer => writer is ILocalReferenceOperation { Local: var local, } && started.Contains(local));

    static ILocalSymbol[] StartsATransactionItNeverCommits(IOperation[] operations)
        => operations.OfType<IInvocationOperation>().Any(invocation => invocation.TargetMethod.Name == "CommitAndDispose")
            ? []
            : operations.OfType<IVariableDeclaratorOperation>()
                .Where(declarator => IsDeclaredWithUsing(declarator) && WithoutConversions(declarator.GetVariableInitializer()?.Value) is IInvocationOperation { TargetMethod.Name: "StartTransaction", })
                .Select(declarator => declarator.Symbol)
                .ToArray();

    /// <summary>A transaction that is declared with using is disposed here, so it can't be committed by whoever it would be returned to; and it can't be replaced by another one.</summary>
    static bool IsDeclaredWithUsing(IVariableDeclaratorOperation declarator)
        => declarator.Parent is IVariableDeclarationOperation { Parent: IVariableDeclarationGroupOperation { Parent: IUsingDeclarationOperation or IUsingOperation, }, };

    static IOperation? WithoutConversions(IOperation? operation)
        => operation is IConversionOperation { Operand: var operand, } ? WithoutConversions(operand) : operation;
}
