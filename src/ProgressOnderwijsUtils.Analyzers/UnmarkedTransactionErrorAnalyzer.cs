using System;
using System.Collections.Generic;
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
/// Returning just the error, as a nullable or in a collection, is fine too, except to whatever runs the transaction, which then commits.
/// CommitDespiteError only settles an error that is consumed where it is called: a Maybe returned after it still rolls the transaction back.
/// Known limits, as the analyzer follows the code without data or control flow analysis: a local is only followed from its initializer, not from a later
/// assignment, nor into a copy in another local; and a throw or mark after an inspection such as IsOk counts, even when it runs only for an ok result.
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
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor CommitDespiteErrorRule = new(
#pragma warning disable RS2008 // Enable analyzer release tracking - why would we care?
        "POU1006",
#pragma warning restore RS2008 // Enable analyzer release tracking
        "CommitDespiteError has no effect on a returned Maybe",
        "'CommitDespiteError' has no effect on a Maybe that is returned: whatever runs the transaction still rolls back on its error, so consume the error here",
        "Functional",
        DiagnosticSeverity.Error,
        true
    );

    const string markTransactionAsFailed = "MarkTransactionAsFailed";

    static readonly ImmutableHashSet<string> settlesTransaction = ImmutableHashSet.Create("MarkTransactionAsFailedWhenError", "CommitDespiteError");

    static readonly ImmutableHashSet<string> consumersWithErrorHandler = ImmutableHashSet.Create(
        "If", "IfAsync", "IfError", "IfErrorAsync", "IfOk", "IfOkAsync", "Extract", "ExtractAsync", "WhenErrorTry", "WhenErrorTryAsync"
    );

    static readonly ImmutableHashSet<string> consumersToInspectResultOf = ImmutableHashSet.Create(
        "IsOk", "IsError", "TryGet", "Deconstruct", "AssertError", "ErrorOrNull", "ErrorOrNullable", "ValueOrNull", "ValueOrNullable", "Contains", "ContainsError"
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => [Rule, CommitDespiteErrorRule,];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(AnalyzeDiscard, OperationKind.SimpleAssignment);
        context.RegisterOperationAction(AnalyzeUnreadLocal, OperationKind.VariableDeclarator);
    }

    static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var name = invocation.TargetMethod.Name;
        if (name == "CommitDespiteError" && Receiver(invocation) is { } committed && IsMaybeOrTaskOfMaybe(committed.Type) && MaybeIsReturned(invocation)) {
            context.ReportDiagnostic(Diagnostic.Create(CommitDespiteErrorRule, NameLocation(invocation)));
            return;
        }
        var hasErrorHandler = consumersWithErrorHandler.Contains(name);
        if (!hasErrorHandler && !consumersToInspectResultOf.Contains(name)
            || Receiver(invocation) is not { } receiver
            || !IsMaybeOrTaskOfMaybe(receiver.Type)
            || hasErrorHandler && HandlerSettlesTransaction(invocation)
            || !MayHoldUnmarkedError(receiver, receiver)
            || ErrorIsReturned(invocation)
            || !hasErrorHandler && ErrorIsDealtWithAfter(invocation)
            || name == "AssertError" && ErrorWasInspectedBefore(invocation, receiver)) {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Rule, NameLocation(invocation), name));
    }

    static Location NameLocation(IInvocationOperation invocation)
        => invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: var nameSyntax, }, }
            ? nameSyntax.GetLocation()
            : invocation.Syntax.GetLocation();

    static void AnalyzeDiscard(OperationAnalysisContext context)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is IDiscardOperation && IsMaybeOrTaskOfMaybe(assignment.Value.Type) && MayHoldUnmarkedError(assignment.Value, assignment.Value)) {
            context.ReportDiagnostic(Diagnostic.Create(Rule, assignment.Syntax.GetLocation(), "_ ="));
        }
    }

    static void AnalyzeUnreadLocal(OperationAnalysisContext context)
    {
        var declarator = (IVariableDeclaratorOperation)context.Operation;
        var local = declarator.Symbol;
        if (declarator.GetVariableInitializer()?.Value is not { } value || !IsMaybeOrTaskOfMaybe(local.Type) || !MayHoldUnmarkedError(value, value)) {
            return;
        }
        var isRead = Root(declarator).DescendantsAndSelf().OfType<ILocalReferenceOperation>().Any(reference => SymbolEqualityComparer.Default.Equals(reference.Local, local));
        if (!isRead) {
            context.ReportDiagnostic(Diagnostic.Create(Rule, declarator.Syntax.GetLocation(), $"var {local.Name}"));
        }
    }

    /// <summary>Whether the Maybe, after any further steps that keep it a Maybe without consuming its error, is returned.</summary>
    static bool MaybeIsReturned(IOperation maybe)
    {
        var current = maybe;
        while (true) {
            switch (current.Parent) {
                case IReturnOperation:
                    return true;
                case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol: var local, }, }:
                    return Root(maybe).DescendantsAndSelf().OfType<ILocalReferenceOperation>()
                        .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Local, local) && MaybeIsReturned(reference));
                case IConversionOperation or IParenthesizedOperation or IAwaitOperation:
                    current = current.Parent;
                    break;
                case IArgumentOperation { Parent: IInvocationOperation invocation, } argument
                    when IsReceiverArgument(invocation, argument) && IsMaybeOrTaskOfMaybe(invocation.Type) && !consumersWithErrorHandler.Contains(invocation.TargetMethod.Name):
                    current = invocation;
                    break;
                case IInvocationOperation invocation
                    when invocation.Instance == current && IsMaybeOrTaskOfMaybe(invocation.Type) && !consumersWithErrorHandler.Contains(invocation.TargetMethod.Name):
                    current = invocation;
                    break;
                default:
                    return false;
            }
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
                    if (invocation.Arguments.Any(argument => argument.Value != receiver && StepMayAddUnmarkedError(argument, chain))) {
                        return true;
                    }
                    current = receiver;
                    break;
                default:
                    return PassesOuterWriter(current, chain);
            }
        }
    }

    /// <summary>
    /// A function given to a step adds to the chain only the Maybe it returns: when every write in it is part of what it returns, that Maybe decides,
    /// so a write that the function marks itself adds no unmarked error.
    /// </summary>
    static bool StepMayAddUnmarkedError(IArgumentOperation argument, IOperation chain)
    {
        if (WithoutConversions(argument.Value) is not IAnonymousFunctionOperation function) {
            return PassesOuterWriter(argument, chain);
        }
        var returned = ReturnedValues(function);
        return function.Body.Descendants().OfType<IArgumentOperation>()
                .Any(write => PassesOuterWriter(write, chain) && !returned.Any(value => value.DescendantsAndSelf().Contains(write)))
            || returned.Any(value => MayHoldUnmarkedError(value, chain));
    }

    static IOperation[] ReturnedValues(IAnonymousFunctionOperation function)
        => function.Body.Descendants()
            .OfType<IReturnOperation>()
            .Where(returnOperation => EnclosingFunction(returnOperation) == function)
            .Select(returnOperation => returnOperation.ReturnedValue)
            .OfType<IOperation>()
            .ToArray();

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
    /// An error that is inspected instead of handled by a lambda counts as dealt with when, after it, the statement that inspects it, or a statement
    /// that uses a local the inspection fills, marks the transaction, throws, or returns an error itself.
    /// </summary>
    static bool ErrorIsDealtWithAfter(IInvocationOperation invocation)
    {
        var root = Root(invocation);
        var localsFilled = LocalsFilledBy(invocation).ToImmutableHashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var statementsUsingThem = root.DescendantsAndSelf()
            .OfType<ILocalReferenceOperation>()
            .Where(reference => localsFilled.Contains(reference.Local))
            .Select(Statement);
        return statementsUsingThem.Prepend(Statement(invocation))
            .SelectMany(statement => statement.DescendantsAndSelf())
            .Where(o => o.Syntax.SpanStart > invocation.Syntax.SpanStart)
            .Any(
                o => Throws(o)
                    || o is IInvocationOperation later
                    && (later.TargetMethod.Name == markTransactionAsFailed
                        || later.TargetMethod is { Name: "Error", ContainingType.Name: "Maybe", })
            );
    }

    static IEnumerable<ILocalSymbol> LocalsFilledBy(IInvocationOperation invocation)
    {
        var outArguments = invocation.Arguments
            .Select(argument => (argument.Value as IDeclarationExpressionOperation)?.Expression ?? argument.Value)
            .OfType<ILocalReferenceOperation>()
            .Select(reference => reference.Local);
        IOperation current = invocation;
        while (current.Parent is IConversionOperation or IParenthesizedOperation) {
            current = current.Parent;
        }
        var assigned = current.Parent switch {
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol: var local, }, } => local,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation { Local: var local, }, } => local,
            _ => null,
        };
        return assigned == null ? outArguments : outArguments.Append(assigned);
    }

    /// <summary>
    /// An AssertError typically follows a check such as IsError on the same local: that check already decides whether the error is dealt with, and carries any report.
    /// </summary>
    static bool ErrorWasInspectedBefore(IInvocationOperation assertError, IOperation receiver)
        => receiver is ILocalReferenceOperation { Local: var local, }
            && Root(assertError).DescendantsAndSelf().OfType<IInvocationOperation>().Any(
                earlier => earlier.Syntax.SpanStart < assertError.Syntax.SpanStart
                    && consumersToInspectResultOf.Contains(earlier.TargetMethod.Name)
                    && Receiver(earlier) is ILocalReferenceOperation earlierReceiver
                    && SymbolEqualityComparer.Default.Equals(earlierReceiver.Local, local)
            );

    static IOperation Statement(IOperation operation)
    {
        var current = operation;
        while (current.Parent is { } parent and not IBlockOperation) {
            current = parent;
        }
        return current;
    }

    /// <summary>
    /// An error that is returned as a nullable, or within a collection of errors, is passed on just like a returned Maybe: the caller can still
    /// tell that there is an error. An error that is turned into something else, such as a response or a message, is not.
    /// </summary>
    static bool ErrorIsReturned(IInvocationOperation consumer)
        => consumer.TargetMethod.Name switch {
            "ErrorOrNull" or "ErrorOrNullable" or "AssertError" => IsReturnedAsIs(consumer),
            "Extract" => ErrorType(consumer) is { } errorType && IsCollectionOf(consumer.Type, errorType) && ErrorHandlers(consumer).All(ReturnsItsError) && IsReturnedAsIs(consumer),
            "TryGet" or "IsError" or "Deconstruct" => consumer.Arguments
                .Where(argument => argument.Parameter?.Name == "errorValueIfError")
                .Select(argument => (argument.Value as IDeclarationExpressionOperation)?.Expression ?? argument.Value)
                .OfType<ILocalReferenceOperation>()
                .Any(o => LocalIsReturnedAsIs(o, o.Local)),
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
                case IReturnOperation returnOperation:
                    return !ReturnsToTransactionRunner(returnOperation);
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
        => ErrorHandlers(invocation).Any(AlwaysSettles);

    /// <summary>Only the handler that receives the error can settle it: a handler of the ok value never runs on an error.</summary>
    static IEnumerable<IOperation> ErrorHandlers(IInvocationOperation invocation)
        => invocation.Arguments
            .Where(argument => argument.Parameter?.Name == "ifError" || invocation.TargetMethod.Name.StartsWith("WhenError", StringComparison.Ordinal) && !IsReceiverArgument(invocation, argument))
            .Select(argument => WithoutConversions(argument.Value));

    /// <summary>A handler settles the error when, on every path through it, it marks the transaction or throws: so only a statement at its top level counts.</summary>
    static bool AlwaysSettles(IOperation handler)
        => handler switch {
            IAnonymousFunctionOperation function => function.Body.Operations
                .TakeWhile(statement => statement is IReturnOperation || !ReturnsEarlier(statement, function))
                .Any(statement => Unwrap(statement) is { } unconditional && (Throws(unconditional) || unconditional is IInvocationOperation { TargetMethod.Name: markTransactionAsFailed, })),
            IMethodReferenceOperation { Method: var method, } => DoesNotReturn(method) || method.Name == markTransactionAsFailed,
            _ => false,
        };

    /// <summary>A statement that may return from the handler, such as an if with a return in it, keeps the statements after it from running on every path.</summary>
    static bool ReturnsEarlier(IOperation statement, IAnonymousFunctionOperation function)
        => statement.DescendantsAndSelf().OfType<IReturnOperation>().Any(returnOperation => EnclosingFunction(returnOperation) == function);

    /// <summary>Whether what the handler returns carries the error along: an error that is only logged, say, is not passed on.</summary>
    static bool ReturnsItsError(IOperation handler)
        => handler switch {
            IAnonymousFunctionOperation { Symbol.Parameters: var parameters, } function => ReturnedValues(function).All(value => CarriesOneOf(value, parameters)),
            _ => true,
        };

    /// <summary>Every branch of what is returned must carry the error: an error used only to choose a branch, is not passed on.</summary>
    static bool CarriesOneOf(IOperation value, ImmutableArray<IParameterSymbol> parameters)
        => value switch {
            IConversionOperation { Operand: var operand, } => CarriesOneOf(operand, parameters),
            IConditionalOperation { WhenFalse: { } whenFalse, } conditional => CarriesOneOf(conditional.WhenTrue, parameters) && CarriesOneOf(whenFalse, parameters),
            ISwitchExpressionOperation { Arms: var arms, } => arms.All(arm => CarriesOneOf(arm.Value, parameters)),
            _ => value.DescendantsAndSelf().OfType<IParameterReferenceOperation>().Any(reference => parameters.Contains(reference.Parameter, SymbolEqualityComparer.Default)),
        };

    static IOperation WithoutConversions(IOperation operation)
        => operation switch {
            IConversionOperation { Operand: var operand, } => WithoutConversions(operand),
            IDelegateCreationOperation { Target: var target, } => WithoutConversions(target),
            _ => operation,
        };

    /// <summary>A call to a method marked [DoesNotReturn] always throws, just like a throw itself.</summary>
    static bool Throws(IOperation operation)
        => operation is IThrowOperation
            || operation is IInvocationOperation { TargetMethod: var method, } && DoesNotReturn(method);

    static bool DoesNotReturn(IMethodSymbol method)
        => method.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "DoesNotReturnAttribute");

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
        => InvocationRunning(function)?.TargetMethod is { } method && RunsInRolledBackTransactionAnalyzer.IsMarked(method);

    /// <summary>
    /// A function given to a transaction runner returns to code that commits, so an error it returns as a nullable or a collection rolls nothing back.
    /// A runner is recognised by what it does, not by its name: it gives the function a transaction, without having been given one itself.
    /// </summary>
    static bool ReturnsToTransactionRunner(IReturnOperation returnOperation)
        => EnclosingFunction(returnOperation) is IAnonymousFunctionOperation function
            && function.Symbol.Parameters.Any(parameter => SymbolMatcher.IsPDbTransactionWriter.IsSymbolOfType(parameter.Type))
            && InvocationRunning(function) is { } runner
            && !SymbolMatcher.IsPDbTransactionWriter.IsSymbolOfType(runner.Instance?.Type)
            && !runner.Arguments.Any(argument => SymbolMatcher.IsPDbTransactionWriter.IsSymbolOfType(WithoutConversions(argument.Value).Type))
            && !IsAlwaysRolledBack(function);

    static IInvocationOperation? InvocationRunning(IAnonymousFunctionOperation function)
    {
        IOperation? current = function;
        while (current is IAnonymousFunctionOperation or IDelegateCreationOperation or IConversionOperation or IArgumentOperation) {
            current = current.Parent;
        }
        return current as IInvocationOperation;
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
