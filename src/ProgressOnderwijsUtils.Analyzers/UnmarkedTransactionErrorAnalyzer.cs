using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ProgressOnderwijsUtils.Analyzers;

/// <summary>
/// A Maybe that may have written within a transaction must not have its error consumed without marking that transaction as failed, because the
/// transaction would then be committed. Returning the Maybe is fine: the caller, and finally whatever runs the transaction, is then responsible.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnmarkedTransactionErrorAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Rule = new(
#pragma warning disable RS2008 // Enable analyzer release tracking - why would we care?
        "POU1005",
#pragma warning restore RS2008 // Enable analyzer release tracking
        "Transaction must be marked as failed",
        "'{0}' consumes the error of a Maybe that may have written in a transaction, without marking that transaction as failed",
        "Functional",
        DiagnosticSeverity.Warning,
        true
    );

    const string markTransactionAsFailed = "MarkTransactionAsFailed";

    static readonly ImmutableHashSet<string> settlesTransaction = ImmutableHashSet.Create("MarkTransactionAsFailedWhenError", "CommitDespiteError");

    static readonly ImmutableHashSet<string> consumersWithErrorHandler = ImmutableHashSet.Create(
        "If", "IfAsync", "IfError", "IfErrorAsync", "IfOk", "IfOkAsync", "Extract", "ExtractAsync", "WhenErrorTry", "WhenErrorTryAsync"
    );

    static readonly ImmutableHashSet<string> consumersToInspectResultOf = ImmutableHashSet.Create(
        "IsOk", "IsError", "TryGet", "Deconstruct", "ErrorOrNull", "ErrorOrNullable", "ValueOrNull", "ValueOrNullable", "Contains", "ContainsError"
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(AnalyzeDiscard, OperationKind.SimpleAssignment);
    }

    static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var name = invocation.TargetMethod.Name;
        var hasErrorHandler = consumersWithErrorHandler.Contains(name);
        if (!hasErrorHandler && !consumersToInspectResultOf.Contains(name)
            || Receiver(invocation) is not { } receiver
            || !IsMaybeOrTaskOfMaybe(receiver.Type)
            || hasErrorHandler && HandlerSettlesTransaction(invocation)
            || !MayHoldUnmarkedError(receiver, receiver)
            || ErrorIsReturned(invocation)
            || !hasErrorHandler && ErrorIsDealtWithAfter(invocation)) {
            return;
        }
        var location = invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: var nameSyntax, }, }
            ? nameSyntax.GetLocation()
            : invocation.Syntax.GetLocation();
        context.ReportDiagnostic(Diagnostic.Create(Rule, location, name));
    }

    static void AnalyzeDiscard(OperationAnalysisContext context)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is IDiscardOperation && IsMaybeOrTaskOfMaybe(assignment.Value.Type) && MayHoldUnmarkedError(assignment.Value, assignment.Value)) {
            context.ReportDiagnostic(Diagnostic.Create(Rule, assignment.Syntax.GetLocation(), "_ ="));
        }
    }

    /// <summary>
    /// Walks a chain from its end to its start: whichever comes first decides, a step that marks the transaction or a step that may have written.
    /// </summary>
    static bool MayHoldUnmarkedError(IOperation maybe, IOperation chain)
    {
        var current = maybe;
        while (true) {
            switch (current) {
                case IConversionOperation conversion:
                    current = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    current = parenthesized.Operand;
                    break;
                case IAwaitOperation await:
                    current = await.Operation;
                    break;
                case ITranslatedQueryOperation query:
                    current = query.Operation;
                    break;
                case IPropertyReferenceOperation { Instance: { } instance, }:
                    current = instance;
                    break;
                case IConditionalOperation { WhenFalse: { } whenFalse, } conditional:
                    return MayHoldUnmarkedError(conditional.WhenTrue, chain) || MayHoldUnmarkedError(whenFalse, chain);
                case ILocalReferenceOperation localReference:
                    return LocalMayHoldUnmarkedError(localReference);
                case IInvocationOperation invocation when Receiver(invocation) is { } receiver && IsMaybeOrTaskOfMaybe(receiver.Type):
                    if (settlesTransaction.Contains(invocation.TargetMethod.Name)
                        || invocation.TargetMethod.Name is "WhenError" or "WhenErrorAsync" or "WhenErrorTry" or "WhenErrorTryAsync" && HandlerSettlesTransaction(invocation)) {
                        return false;
                    }
                    if (invocation.Arguments.Any(argument => argument.Value != receiver && PassesOuterWriter(argument, chain))) {
                        return true;
                    }
                    current = receiver;
                    break;
                default:
                    return PassesOuterWriter(current, chain);
            }
        }
    }

    static bool LocalMayHoldUnmarkedError(ILocalReferenceOperation localReference)
    {
        var root = Root(localReference);
        var declarator = root.DescendantsAndSelf().OfType<IVariableDeclaratorOperation>().FirstOrDefault(o => SymbolEqualityComparer.Default.Equals(o.Symbol, localReference.Local));
        var value = declarator?.GetVariableInitializer()?.Value;
        if (value == null || !MayHoldUnmarkedError(value, value)) {
            return false;
        }
        var errorIsPassedOnOrSettled = root.DescendantsAndSelf().OfType<ILocalReferenceOperation>()
            .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Local, localReference.Local) && ErrorIsPassedOnOrSettled(reference));
        return !errorIsPassedOnOrSettled;
    }

    /// <summary>Whether this use of the Maybe returns it, gives it to other code, asserts that it is ok, or marks the transaction.</summary>
    static bool ErrorIsPassedOnOrSettled(IOperation reference)
    {
        var current = reference;
        while (true) {
            switch (current.Parent) {
                case IConversionOperation or IParenthesizedOperation or IAwaitOperation or IPropertyReferenceOperation or ITranslatedQueryOperation:
                    current = current.Parent;
                    break;
                case IArgumentOperation { Parent: IInvocationOperation invocation, } when Receiver(invocation) == current || IsReceiverArgument(invocation, current.Parent):
                    if (ErrorIsReturned(invocation)) {
                        return true;
                    }
                    if (StepSettles(invocation) is { } settles) {
                        return settles;
                    }
                    current = invocation;
                    break;
                case IInvocationOperation invocation when invocation.Instance == current:
                    if (StepSettles(invocation) is { } settlesInstance) {
                        return settlesInstance;
                    }
                    current = invocation;
                    break;
                case IExpressionStatementOperation or IConditionalOperation or IUnaryOperation or IBinaryOperation or null:
                    return false;
                default:
                    return true;
            }
        }
    }

    static bool? StepSettles(IInvocationOperation invocation)
    {
        var name = invocation.TargetMethod.Name;
        return name == "AssertOk" || settlesTransaction.Contains(name) ? true
            : consumersWithErrorHandler.Contains(name) || name is "WhenError" or "WhenErrorAsync" ? HandlerSettlesTransaction(invocation) ? true : IsMaybeOrTaskOfMaybe(invocation.Type) ? null : false
            : IsMaybeOrTaskOfMaybe(invocation.Type) ? null
            : false;
    }

    static bool IsReceiverArgument(IInvocationOperation invocation, IOperation argument)
        => invocation is { Instance: null, TargetMethod.IsExtensionMethod: true, Arguments.Length: > 0, } && invocation.Arguments[0] == argument;

    /// <summary>
    /// An error that is inspected instead of handled by a lambda counts as dealt with when the rest of the function marks the transaction, throws, or
    /// returns an error itself. That is deliberately lenient: it doesn't check that this happens on the path of this specific error.
    /// </summary>
    static bool ErrorIsDealtWithAfter(IInvocationOperation invocation)
    {
        var function = EnclosingFunction(invocation);
        return function.DescendantsAndSelf()
            .Where(o => o.Syntax.SpanStart > invocation.Syntax.SpanStart)
            .Any(
                o => o is IThrowOperation
                    || o is IInvocationOperation later
                    && (later.TargetMethod.Name == markTransactionAsFailed
                        || later.TargetMethod is { Name: "Error", ContainingType.Name: "Maybe", })
            );
    }

    /// <summary>
    /// An error that is returned as a nullable, or within a collection of errors, is passed on just like a returned Maybe: the caller can still
    /// tell that there is an error. An error that is turned into something else, such as a response or a message, is not.
    /// </summary>
    static bool ErrorIsReturned(IInvocationOperation consumer)
        => consumer.TargetMethod.Name switch {
            "ErrorOrNull" or "ErrorOrNullable" or "AssertError" => IsReturnedAsIs(consumer),
            "Extract" => ErrorType(consumer) is { } errorType && IsCollectionOf(consumer.Type, errorType) && IsReturnedAsIs(consumer),
            "TryGet" or "IsError" or "Deconstruct" => consumer.Arguments
                .Select(argument => (argument.Value as IDeclarationExpressionOperation)?.Expression ?? argument.Value)
                .OfType<ILocalReferenceOperation>()
                .Any(o => SymbolEqualityComparer.Default.Equals(o.Local.Type.WithNullableAnnotation(NullableAnnotation.None), ErrorType(consumer)?.WithNullableAnnotation(NullableAnnotation.None)) && LocalIsReturnedAsIs(o, o.Local)),
            _ => false,
        };

    static ITypeSymbol? ErrorType(IInvocationOperation consumer)
        => Receiver(consumer)?.Type switch {
            INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments.Length: 1, } task => (task.TypeArguments[0] as INamedTypeSymbol)?.TypeArguments.LastOrDefault(),
            INamedTypeSymbol maybe => maybe.TypeArguments.LastOrDefault(),
            _ => null,
        };

    static bool IsCollectionOf(ITypeSymbol? type, ITypeSymbol element)
        => type is IArrayTypeSymbol array && SymbolEqualityComparer.Default.Equals(array.ElementType, element)
            || type is INamedTypeSymbol { TypeArguments.Length: 1, } named && SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], element);

    static bool LocalIsReturnedAsIs(IOperation within, ILocalSymbol local)
        => Root(within).DescendantsAndSelf().OfType<ILocalReferenceOperation>()
            .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Local, local) && reference.Parent is not IDeclarationExpressionOperation && IsReturnedAsIs(reference));

    static bool IsReturnedAsIs(IOperation error)
    {
        for (var current = error; current.Parent is { } parent; current = parent) {
            switch (parent) {
                case IReturnOperation:
                    return true;
                case IIsPatternOperation { Pattern: var pattern, }:
                    return pattern.DescendantsAndSelf()
                        .Select(o => (o as IRecursivePatternOperation)?.DeclaredSymbol ?? (o as IDeclarationPatternOperation)?.DeclaredSymbol)
                        .OfType<ILocalSymbol>()
                        .Any(local => LocalIsReturnedAsIs(error, local));
                case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol: var local, }, }:
                    return LocalIsReturnedAsIs(error, local);
                case IConversionOperation or IParenthesizedOperation or IAwaitOperation or ICoalesceOperation or ICollectionExpressionOperation
                    or IArrayInitializerOperation or IArrayCreationOperation:
                case IConditionalOperation conditional when conditional.Condition != current:
                case IConditionalAccessOperation conditionalAccess when conditionalAccess.Operation == current:
                    break;
                default:
                    return false;
            }
        }
        return false;
    }

    static bool HandlerSettlesTransaction(IInvocationOperation invocation)
        => invocation.Arguments
            .SelectMany(argument => argument.Value.DescendantsAndSelf().OfType<IAnonymousFunctionOperation>().Take(1))
            .Any(
                handler => handler.Body.Descendants().OfType<IInvocationOperation>().Any(o => o.TargetMethod.Name == markTransactionAsFailed)
                    || Unwrap(handler.Body.Operations.LastOrDefault()) is IThrowOperation
            );

    static IOperation? Unwrap(IOperation? operation)
        => operation switch {
            IReturnOperation { ReturnedValue: var value, } => Unwrap(value),
            IExpressionStatementOperation { Operation: var inner, } => Unwrap(inner),
            IConversionOperation { Operand: var inner, } => Unwrap(inner),
            _ => operation,
        };

    /// <summary>
    /// Whether a transaction that was started outside the chain is passed to something as a writer. A transaction started within the chain is
    /// completed there as well, so whatever runs it is responsible; a writer that is only passed as a reader cannot write.
    /// </summary>
    static bool PassesOuterWriter(IOperation operation, IOperation chain)
        => operation.DescendantsAndSelf()
            .OfType<IArgumentOperation>()
            .Any(
                argument => SymbolMatcher.IsPDbTransactionWriter.IsSymbolOfType(argument.Parameter?.Type)
                    && argument.Parent is not IInvocationOperation { TargetMethod.Name: "MarkTransactionAsFailedWhenError", }
                    && !IsOwnedElsewhere(argument.Value, chain)
            );

    static bool IsOwnedElsewhere(IOperation writer, IOperation chain)
    {
        if (writer is not IParameterReferenceOperation { Parameter: var parameter, }) {
            return false;
        }
        var isWithinChain = true;
        for (var current = writer; current != null; current = current.Parent) {
            if (current is IAnonymousFunctionOperation function && SymbolEqualityComparer.Default.Equals(function.Symbol, parameter.ContainingSymbol)) {
                return isWithinChain || IsAlwaysRolledBack(function);
            }
            if (current == chain) {
                isWithinChain = false;
            }
        }
        return false;
    }

    static bool IsAlwaysRolledBack(IAnonymousFunctionOperation function)
    {
        IOperation? current = function;
        while (current is IAnonymousFunctionOperation or IDelegateCreationOperation or IConversionOperation or IArgumentOperation) {
            current = current.Parent;
        }
        return current is IInvocationOperation { TargetMethod.Name: "RunExperimentInRollbackedTransaction" or "RunExperimentInRollbackedTransactionAsync", };
    }

    static IOperation? Receiver(IInvocationOperation invocation)
        => invocation.Instance ?? (invocation is { TargetMethod.IsExtensionMethod: true, Arguments.Length: > 0, } ? invocation.Arguments[0].Value : null);

    static IOperation EnclosingFunction(IOperation operation)
    {
        var current = operation;
        while (current.Parent is { } parent && current is not (IAnonymousFunctionOperation or ILocalFunctionOperation)) {
            current = parent;
        }
        return current;
    }

    static IOperation Root(IOperation operation)
    {
        var current = operation;
        while (current.Parent is { } parent) {
            current = parent;
        }
        return current;
    }

    static bool IsMaybeOrTaskOfMaybe(ITypeSymbol? type)
        => SymbolMatcher.IsMaybe.IsSymbolOfType(type)
            || type is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments.Length: 1, } task && SymbolMatcher.IsMaybe.IsSymbolOfType(task.TypeArguments[0]);
}
