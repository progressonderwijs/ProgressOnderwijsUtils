using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ProgressOnderwijsUtils.Analyzers;

/// <summary>
/// The error of a write in a transaction must not get lost, because the transaction would then be committed.
/// Such an error is held by a carrier: a Maybe, anything else that implements ICanBeInErrorState, or a nullable, task, array or sequence of those.
/// A carrier that results from a call that was given a transaction it doesn't own can only be:
/// - marked, with MarkTransactionAsFailedWhenError or CommitDespiteError, after which anything goes;
/// - passed on: returned, yielded, kept in a local (also by a pattern such as 'is { } error'), iterated with foreach, given to a call that results in a carrier again,
///   or given to a local function, whose parameter then holds it like a local;
///   a function passes it on by returning it when it is given its transaction, or else when it is given to a call that results in a carrier;
/// - asserted, with AssertOk.
/// An error that is no carrier itself can be made into one where it is taken out: maybe.ErrorOrNull()?.ToCarrier().
/// A function that is run where it stands, as in F(() => ...)(), passes on to that run.
/// A transaction that is copied to another local is no longer recognised as the one a runner gave: use the runner's own parameter.
/// Which transaction a mark names isn't compared with the one that wrote: code has one transaction at hand, and a second one alongside it is not followed.
/// AssertOk on a task counts as asserting: that the task is awaited is left to the compiler and the threading analyzers (CS4014, VSTHRD110).
/// Asking a local IsError() or IsOk() is accepted when the local has other uses and each of them marks or passes on; which path those are on isn't followed.
/// And an error that TryGet or IsError puts in a local stays the error of the write: that local can only be passed on, or made into a carrier as Maybe.Error(error) does.
/// Every other use is reported, whatever follows it: also a handler that marks the transaction itself, or a check that is followed by a throw.
/// CommitDespiteError only settles an error that is consumed where it is called: a Maybe returned after it still rolls the transaction back.
/// Known limits: a call that takes a carrier and results in a carrier is trusted to pass the error on, except for those that turn an error into
/// something else by design, such as Extract and WhenErrorTry; a local holds a write when any value assigned to it does, and counts as passed on
/// when every use of it passes it on, also when no use is reached on some path; a write is recognised
/// by the PDbTransactionWriter it is given as an argument; and a Maybe that a statement ignores is left to POU1001, while any other carrier that a statement ignores is reported here.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnmarkedTransactionErrorAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Rule = new(
#pragma warning disable RS2008 // Enable analyzer release tracking - why would we care?
        "POU1005",
#pragma warning restore RS2008 // Enable analyzer release tracking
        "Transaction must be marked as failed",
        "{0} can loose the error of a write in a transaction: first mark that transaction as failed with MarkTransactionAsFailedWhenError, or pass the value on as a Maybe or another type that can be in an error state",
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

    const string commitDespiteError = "CommitDespiteError";
    const string thisUse = "This use";
    static readonly ImmutableHashSet<string> settlesTransaction = ImmutableHashSet.Create("MarkTransactionAsFailedWhenError", commitDespiteError);
    static readonly ImmutableHashSet<string> turnsErrorIntoSomethingElse = ImmutableHashSet.Create("Extract", "ExtractAsync", "WhenErrorTry", "WhenErrorTryAsync", "ValueOrNull", "ValueOrNullable");
    static readonly ImmutableHashSet<string> wrappersOfOneCarrier = ImmutableHashSet.Create("Nullable", "Task", "ValueTask", "ConfiguredTaskAwaitable", "ConfiguredValueTaskAwaitable", "TaskAwaiter", "ValueTaskAwaiter", "ConfiguredTaskAwaiter", "ConfiguredValueTaskAwaiter");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => [Rule, CommitDespiteErrorRule,];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeCommitDespiteError, OperationKind.Invocation);
        context.RegisterCompilationStartAction(
            compilation => {
                var carriers = new CarrierTypes();
                compilation.RegisterOperationBlockAction(block => new WritesInBlock(block, carriers).ReportLostErrors());
            }
        );
    }

    static void AnalyzeCommitDespiteError(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.Name == commitDespiteError && Receiver(invocation) is { } committed && IsMaybeOrTaskOfMaybe(committed.Type) && MaybeIsReturned(invocation)) {
            context.ReportDiagnostic(Diagnostic.Create(CommitDespiteErrorRule, NameLocation(invocation)));
        }
    }

    static Location NameLocation(IInvocationOperation invocation)
        => invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: var nameSyntax, }, }
            ? nameSyntax.GetLocation()
            : invocation.Syntax.GetLocation();

    /// <summary>
    /// Whether the Maybe, after any further steps that keep it a Maybe without turning its error into something else, is returned.
    /// A Maybe that a function returns to a step of a chain isn't returned yet: it goes on in the result of that step.
    /// </summary>
    static bool MaybeIsReturned(IOperation maybe)
    {
        var current = maybe;
        while (true) {
            switch (current.Parent) {
                case IReturnOperation returnOperation:
                    if (EnclosingFunction(returnOperation) is IAnonymousFunctionOperation function
                        && function.Symbol.Parameters.All(parameter => !IsWriter(parameter.Type))
                        && InvocationRunning(function) is { } step
                        && IsMaybeOrTaskOfMaybe(step.Type)
                        && !turnsErrorIntoSomethingElse.Contains(step.TargetMethod.Name)) {
                        current = step;
                        break;
                    }
                    return true;
                case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol: var local, }, }:
                    return Root(maybe).DescendantsAndSelf().OfType<ILocalReferenceOperation>()
                        .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Local, local) && MaybeIsReturned(reference));
                case IConversionOperation or IParenthesizedOperation or IAwaitOperation or ICoalesceOperation:
                    current = current.Parent;
                    break;
                case IConditionalOperation conditional when conditional.Condition != current:
                    current = conditional;
                    break;
                case ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation switchExpression, } arm when arm.Value == current:
                    current = switchExpression;
                    break;
                case IArgumentOperation { Parent: IInvocationOperation invocation, } argument
                    when IsReceiverArgument(invocation, argument) && IsMaybeOrTaskOfMaybe(invocation.Type) && !turnsErrorIntoSomethingElse.Contains(invocation.TargetMethod.Name):
                    current = invocation;
                    break;
                case IInvocationOperation invocation
                    when invocation.Instance == current && IsMaybeOrTaskOfMaybe(invocation.Type) && !turnsErrorIntoSomethingElse.Contains(invocation.TargetMethod.Name):
                    current = invocation;
                    break;
                case IArgumentOperation { Parent: IInvocationOperation { TargetMethod: { Name: "FromResult", ContainingType.Name: "Task" or "ValueTask", }, } wrapped, }:
                    current = wrapped;
                    break;
                case IInvocationOperation { TargetMethod.Name: "ConfigureAwait", } configured when configured.Instance == current:
                    current = configured;
                    break;
                default:
                    return false;
            }
        }
    }

    sealed class CarrierTypes
    {
        const int deepestNesting = 3;
        readonly ConcurrentDictionary<ITypeSymbol, bool> known = new(SymbolEqualityComparer.Default);

        public bool Contains(ITypeSymbol? type)
            => type != null && known.GetOrAdd(type, static type => IsCarrier(type, 0));

        /// <summary>A transaction runner rolls back on a result that is in an error state itself, not on one that is hidden in a collection.</summary>
        public static bool IsInErrorStateItself(ITypeSymbol? type)
            => type != null
                && (CanBeInErrorState(type) || type is INamedTypeSymbol { Name: "Task" or "ValueTask" or "Nullable", TypeArguments.Length: 1, } wrapper && CanBeInErrorState(wrapper.TypeArguments[0]));

        static bool IsCarrier(ITypeSymbol type, int nesting)
            => nesting <= deepestNesting
                && type switch {
                    IArrayTypeSymbol array => IsCarrier(array.ElementType, nesting + 1),
                    ITypeParameterSymbol typeParameter => typeParameter.ConstraintTypes.Any(constraint => IsCarrier(constraint, nesting + 1)),
                    INamedTypeSymbol named => CanBeInErrorState(named)
                        || named.TypeArguments.Length == 1 && wrappersOfOneCarrier.Contains(named.Name) && IsCarrier(named.TypeArguments[0], nesting + 1)
                        || named.SpecialType != SpecialType.System_String && ElementTypes(named).Any(element => IsCarrier(element, nesting + 1)),
                    _ => false,
                };

        static bool CanBeInErrorState(ITypeSymbol type)
            => type switch {
                INamedTypeSymbol named => SymbolMatcher.IsCanBeInErrorState.IsSymbolOfType(named) || named.AllInterfaces.Any(SymbolMatcher.IsCanBeInErrorState.IsSymbolOfType),
                ITypeParameterSymbol typeParameter => typeParameter.ConstraintTypes.Any(CanBeInErrorState),
                _ => false,
            };

        static IEnumerable<ITypeSymbol> ElementTypes(INamedTypeSymbol type)
            => type.AllInterfaces.Prepend(type)
                .Where(sequence => sequence.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                .Select(sequence => sequence.TypeArguments[0]);
    }

    sealed class WritesInBlock
    {
        readonly OperationBlockAnalysisContext context;
        readonly CarrierTypes carriers;
        readonly IOperation[] operations;
        readonly Dictionary<ISymbol, List<IOperation>> valuesAssignedTo = new(SymbolEqualityComparer.Default);
        readonly HashSet<ISymbol> localsRead = new(SymbolEqualityComparer.Default);
        readonly HashSet<ISymbol> errorsTakenOut = new(SymbolEqualityComparer.Default);
        readonly Dictionary<ISymbol, bool> mayHoldWrite = new(SymbolEqualityComparer.Default);

        public WritesInBlock(OperationBlockAnalysisContext context, CarrierTypes carriers)
        {
            this.context = context;
            this.carriers = carriers;
            operations = context.OperationBlocks.SelectMany(block => block.DescendantsAndSelf()).ToArray();
        }

        public void ReportLostErrors()
        {
            if (operations.OfType<IArgumentOperation>().None(argument => IsWriter(argument.Parameter?.Type) || FunctionGivenByName(argument) != null)) {
                return;
            }
            foreach (var operation in operations) {
                switch (operation) {
                    case IVariableDeclaratorOperation declarator when declarator.GetVariableInitializer()?.Value is { } value:
                        AssignedTo(declarator.Symbol).Add(value);
                        break;
                    case ISimpleAssignmentOperation { Target: ILocalReferenceOperation { Local: var local, }, Value: var value, }:
                        AssignedTo(local).Add(value);
                        break;
                    case IForEachLoopOperation { Locals.Length: 1, Collection: var collection, } loop:
                        AssignedTo(loop.Locals[0]).Add(collection);
                        break;
                    case IIsPatternOperation { Value: var value, Pattern: var pattern, } when LocalThatCaptures(pattern) is { } captured:
                        AssignedTo(captured).Add(value);
                        break;
                    case IInvocationOperation { TargetMethod.MethodKind: MethodKind.LocalFunction, } invocation:
                        foreach (var argument in invocation.Arguments) {
                            if (argument.Parameter is { } parameter) {
                                AssignedTo(parameter.OriginalDefinition).Add(argument.Value);
                            }
                        }
                        break;
                    case IInvocationOperation invocation when LocalThatTakesTheErrorOut(invocation) is { } error && Receiver(invocation) is { } maybe:
                        AssignedTo(error).Add(maybe);
                        _ = errorsTakenOut.Add(error);
                        break;
                    case ILocalReferenceOperation reference when !IsNoUseOfItsValue(reference):
                        _ = localsRead.Add(reference.Local);
                        break;
                    case IParameterReferenceOperation reference when !IsNoUseOfItsValue(reference):
                        _ = localsRead.Add(reference.Parameter.OriginalDefinition);
                        break;
                }
            }
            foreach (var operation in operations) {
                if (operation is IVariableDeclaratorOperation { Symbol: var local, } declarator) {
                    ReportWhenNeverRead(local, declarator);
                } else if (operation is IIsPatternOperation { Pattern: var pattern, } && LocalThatCaptures(pattern) is { } captured) {
                    ReportWhenNeverRead(captured, pattern);
                } else if (operation is IArgumentOperation { Parent: IInvocationOperation runner, } given
                           && FunctionGivenByName(given) is { } named
                           && IsTransactionRunner(named, runner)
                           && carriers.Contains(runner.Type)
                           && carriers.Contains(named.ReturnType)
                           && !CarrierTypes.IsInErrorStateItself(named.ReturnType)) {
                    context.ReportDiagnostic(
                        Diagnostic.Create(Rule, given.Syntax.GetLocation(), $"Returning it in a collection to '{runner.TargetMethod.Name}', which runs the transaction and commits it,")
                    );
                } else if (operation is IInvocationOperation takingOut && LocalThatTakesTheErrorOut(takingOut) is { } error) {
                    if (!localsRead.Contains(error) && LocalMayHoldWrite(error)) {
                        context.ReportDiagnostic(Diagnostic.Create(Rule, NameLocation(takingOut), $"'{takingOut.TargetMethod.Name}', whose error '{error.Name}' is never read,"));
                    }
                } else if (operation.Parent is { } parent
                    && (carriers.Contains(operation.Type) || IsBareErrorTakenOut(operation))
                    && !IsNoUseOfItsValue(operation)
                    && UseThatLosesTheError(operation) is { } use
                    && MayHoldWrite(operation, operation)) {
                    var location = parent switch {
                        IInvocationOperation invocation => NameLocation(invocation),
                        IArgumentOperation { Parent: IInvocationOperation invocation, } => NameLocation(invocation),
                        _ => parent.Syntax.GetLocation(),
                    };
                    context.ReportDiagnostic(Diagnostic.Create(Rule, location, use));
                }
            }
        }

        void ReportWhenNeverRead(ILocalSymbol local, IOperation declaration)
        {
            if (carriers.Contains(local.Type) && !localsRead.Contains(local) && LocalMayHoldWrite(local)) {
                context.ReportDiagnostic(Diagnostic.Create(Rule, declaration.Syntax.GetLocation(), $"The local '{local.Name}', which is never read,"));
            }
        }

        List<IOperation> AssignedTo(ISymbol local)
        {
            if (!valuesAssignedTo.TryGetValue(local, out var values)) {
                valuesAssignedTo[local] = values = [];
            }
            return values;
        }

        /// <summary>A reference that is assigned to, or that only names the variable as nameof does, doesn't use what the variable holds.</summary>
        static bool IsNoUseOfItsValue(IOperation operation)
            => operation.Parent is IDeclarationExpressionOperation or IArgumentOperation { Parameter.RefKind: RefKind.Out, }
                || operation.Parent is ISimpleAssignmentOperation assignment && assignment.Target == operation
                || IsWithinNameOf(operation);

        static bool IsWithinNameOf(IOperation operation)
        {
            var current = operation.Parent;
            while (current is IMemberReferenceOperation) {
                current = current.Parent;
            }
            return current is INameOfOperation;
        }

        /// <summary>Describes what is done with the carrier when that neither marks the transaction nor passes the carrier on; null when it does.</summary>
        string? UseThatLosesTheError(IOperation carrier)
            => !carriers.Contains(carrier.Type)
                ? UseOfBareErrorThatLosesIt(carrier)
                : UseOfCarrierThatLosesTheError(carrier) is not { } use
                    ? null
                    : carrier.Syntax is LetClauseSyntax
                        ? null
                        : carrier.Syntax.Parent is LetClauseSyntax let
                            ? $"Binding it with 'let {let.Identifier.ValueText} =' in a query, which keeps the error out of the query's result (bind it with 'from {let.Identifier.ValueText} in' instead),"
                            : use;

        string? UseOfCarrierThatLosesTheError(IOperation carrier)
        {
            switch (carrier.Parent) {
                case IExpressionStatementOperation:
                    return carrier is IAssignmentOperation || SymbolMatcher.IsMaybe.IsSymbolOfType(carrier.Type) ? null : "Ignoring it";
                case null or IParenthesizedOperation or IAwaitOperation or ITranslatedQueryOperation or INameOfOperation:
                case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation, }:
                case IForEachLoopOperation { Locals.Length: 1, } loop when loop.Collection == carrier:
                case IIsPatternOperation isPattern when isPattern.Value == carrier && LocalThatCaptures(isPattern.Pattern) != null:
                case IConversionOperation { Parent: IForEachLoopOperation { Locals.Length: 1, } loopOverConverted, } converted when loopOverConverted.Collection == converted:
                    return null;
                case IConversionOperation { Parent: IBinaryOperation, }:
                    return "This comparison";
                case IConversionOperation conversion:
                    return UnlessCarrier(conversion.Type, $"The conversion to '{conversion.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'");
                case IConditionalOperation conditional when conditional.Condition != carrier:
                    return UnlessCarrier(conditional.Type, thisUse);
                case ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation switchExpression, } arm when arm.Value == carrier:
                    return UnlessCarrier(switchExpression.Type, thisUse);
                case ICoalesceOperation coalesce:
                    return UnlessCarrier(coalesce.Type, thisUse);
                case IConditionalAccessOperation conditionalAccess:
                    return conditionalAccess.Operation == carrier ? null : UnlessCarrier(conditionalAccess.Type, thisUse);
                case IArrayInitializerOperation { Parent: IArrayCreationOperation array, }:
                    return UnlessCarrier(array.Type, thisUse);
                case ICollectionExpressionOperation collection:
                    return UnlessCarrier(collection.Type, thisUse);
                case ISpreadOperation { Parent: ICollectionExpressionOperation collection, }:
                    return UnlessCarrier(collection.Type, thisUse);
                case IMemberReferenceOperation member when member.Instance == carrier:
                    return UnlessCarrier(member.Type, $"'{member.Member.Name}'");
                case IArrayElementReferenceOperation element when element.ArrayReference == carrier:
                    return UnlessCarrier(element.Type, thisUse);
                case IReturnOperation returnOperation:
                    return ReturnThatLosesTheError(returnOperation, carrier);
                case ISimpleAssignmentOperation assignment when assignment.Value == carrier:
                    return assignment.Target switch {
                        ILocalReferenceOperation => null,
                        IDiscardOperation => "'_ ='",
                        _ => "Storing it outside a local",
                    };
                case IInvocationOperation { TargetMethod.Name: "IsError" or "IsOk", Arguments.Length: 0, } check when check.Instance == carrier && LocalReferredToBy(carrier) is { } local:
                    return OtherUsesPassItOn(local) ? null : $"'{check.TargetMethod.Name}', when not every other use of '{local.Name}' marks the transaction or passes it on,";
                case IInvocationOperation invocation when invocation.Instance == carrier:
                    return CallThatLosesTheError(invocation, true);
                case IArgumentOperation { Parent: IInvocationOperation { TargetMethod: { MethodKind: MethodKind.LocalFunction, } localFunction, }, Parameter: { } parameter, }:
                    return localsRead.Contains(parameter.OriginalDefinition) ? null : $"'{localFunction.Name}', which never reads it,";
                case IArgumentOperation { Parent: IInvocationOperation invocation, } argument:
                    return CallThatLosesTheError(invocation, IsReceiverArgument(invocation, argument));
                case IArgumentOperation { Parent: IObjectCreationOperation creation, }:
                    return UnlessCarrier(creation.Type, $"'new {creation.Type?.Name}'");
                default:
                    return thisUse;
            }
        }

        /// <summary>
        /// Only asking a local whether it is an error loses nothing, as long as the local is used for something else as well, and each of those uses marks the transaction or passes it on.
        /// Which of those uses is reached after the check isn't followed.
        /// </summary>
        bool OtherUsesPassItOn(ISymbol local)
        {
            var otherUses = operations
                .Where(operation => SymbolEqualityComparer.Default.Equals(LocalReferredToBy(operation), local) && !IsNoUseOfItsValue(operation) && !IsCheckWithoutResult(operation))
                .ToArray();
            return otherUses.Any() && otherUses.All(use => UseThatLosesTheError(use) == null);
        }

        static bool IsCheckWithoutResult(IOperation reference)
            => reference.Parent is IInvocationOperation { TargetMethod.Name: "IsError" or "IsOk", Arguments.Length: 0, } check && check.Instance == reference;

        static ISymbol? LocalReferredToBy(IOperation operation)
            => operation switch {
                ILocalReferenceOperation reference => reference.Local,
                IParameterReferenceOperation { Parameter.ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.LocalFunction, }, } reference => reference.Parameter.OriginalDefinition,
                _ => null,
            };

        bool IsBareErrorTakenOut(IOperation operation)
            => operation is ILocalReferenceOperation { Local: var local, } && errorsTakenOut.Contains(local) && !carriers.Contains(local.Type);

        /// <summary>
        /// An error that is taken out of a Maybe into a local, as TryGet(out var ok, out var error) does, is no carrier itself when its type isn't one:
        /// it stays the error of the write, and can only be made into a carrier again, as Maybe.Error(error) does.
        /// </summary>
        string? UseOfBareErrorThatLosesIt(IOperation error)
        {
            var current = error;
            while (current.Parent is IConversionOperation or IParenthesizedOperation && !carriers.Contains(current.Parent.Type)) {
                current = current.Parent;
            }
            return current.Parent switch {
                IConversionOperation or INameOfOperation => null,
                IArgumentOperation { Parent: IInvocationOperation invocation, } => UnlessCarrier(invocation.Type, $"'{invocation.TargetMethod.Name}'"),
                IArgumentOperation { Parent: IObjectCreationOperation creation, } => UnlessCarrier(creation.Type, $"'new {creation.Type?.Name}'"),
                IInvocationOperation invocation when invocation.Instance == current => UnlessCarrier(invocation.Type, $"'{invocation.TargetMethod.Name}'"),
                IConditionalAccessOperation conditionalAccess when conditionalAccess.Operation == current => UnlessCarrier(conditionalAccess.Type, thisUse),
                _ => "This use of the error that was taken out",
            };
        }

        string? UnlessCarrier(ITypeSymbol? result, string use)
            => carriers.Contains(result) ? null : use;

        string? CallThatLosesTheError(IInvocationOperation invocation, bool isCalledOnCarrier)
        {
            var name = invocation.TargetMethod.Name;
            return isCalledOnCarrier && (settlesTransaction.Contains(name) || name == "AssertOk" || IsErrorThatBecomesCarrier(invocation) || LocalThatTakesTheErrorOut(invocation) != null)
                ? null
                : isCalledOnCarrier && turnsErrorIntoSomethingElse.Contains(name)
                    ? $"'{name}'"
                    : UnlessCarrier(invocation.Type, $"'{name}'");
        }

        /// <summary>
        /// In maybe.ErrorOrNull()?.ToCarrier() the error itself is no carrier, but what is made of it is: and ?. makes nothing of an ok result, which stays null.
        /// </summary>
        bool IsErrorThatBecomesCarrier(IInvocationOperation invocation)
            => invocation.TargetMethod.Name is "ErrorOrNull" or "ErrorOrNullable"
                && invocation.Parent is IConditionalAccessOperation conditionalAccess
                && conditionalAccess.Operation == invocation
                && carriers.Contains(conditionalAccess.Type);

        /// <summary>
        /// A method passes the carrier on to its caller, and so does a function that is given its transaction: whoever calls it passes that transaction,
        /// and is checked there. A function that uses a transaction from around it must be given to a call that results in a carrier itself.
        /// And a transaction runner commits unless its result is in an error state itself.
        /// </summary>
        string? ReturnThatLosesTheError(IReturnOperation returnOperation, IOperation carrier)
        {
            if (EnclosingFunction(returnOperation) is not IAnonymousFunctionOperation function) {
                return null;
            }
            var runner = InvocationRunning(function) is { } given ? RunOfReturnedFunction(function, given) ?? given : null;
            return runner != null && IsTransactionRunner(function, runner) && carriers.Contains(runner.Type) && !CarrierTypes.IsInErrorStateItself(carrier.Type)
                ? $"Returning it in a collection to '{runner.TargetMethod.Name}', which runs the transaction and commits it,"
                : function.Symbol.Parameters.Any(parameter => IsWriter(parameter.Type))
                    ? null
                    : runner == null
                        ? "Returning it from a function that isn't run here"
                        : UnlessCarrier(runner.Type, $"Returning it from a function given to '{runner.TargetMethod.Name}'");
        }

        /// <summary>A parameter of a local function is like a local: it holds what the calls in this block give it.</summary>
        bool LocalMayHoldWrite(ISymbol local)
            => Remembered(local, () => valuesAssignedTo.TryGetValue(local, out var values) && values.Any(value => MayHoldWrite(value, value)));

        bool LocalFunctionMayReturnWrite(IMethodSymbol localFunction)
            => Remembered(
                localFunction.OriginalDefinition,
                () => DeclarationOf(localFunction) is { } declaration && ReturnedValues(declaration).Any(value => MayHoldWrite(value, value))
            );

        /// <summary>A local function that is given by its name, as in Select(Next), is like a lambda: its body is here to look into.</summary>
        ILocalFunctionOperation? LocalFunctionGivenByName(IArgumentOperation argument)
            => WithoutConversions(argument.Value) is IMethodReferenceOperation { Method: { MethodKind: MethodKind.LocalFunction, } localFunction, } ? DeclarationOf(localFunction) : null;

        ILocalFunctionOperation? DeclarationOf(IMethodSymbol localFunction)
            => operations.OfType<ILocalFunctionOperation>().FirstOrDefault(o => SymbolEqualityComparer.Default.Equals(o.Symbol, localFunction.OriginalDefinition));

        /// <summary>A symbol that is asked about while it is being worked out, refers to itself: that adds no write.</summary>
        bool Remembered(ISymbol symbol, System.Func<bool> compute)
        {
            if (mayHoldWrite.TryGetValue(symbol, out var known)) {
                return known;
            }
            mayHoldWrite[symbol] = false;
            return mayHoldWrite[symbol] = compute();
        }

        /// <summary>
        /// Walks a chain from its end to its start: whichever comes first decides, a step that marks the transaction or a step that may have written.
        /// </summary>
        bool MayHoldWrite(IOperation carrier, IOperation chain)
        {
            var current = carrier;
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
                    case ISimpleAssignmentOperation assignment:
                        current = assignment.Value;
                        break;
                    case IMemberReferenceOperation { Instance: { } instance, }:
                        current = instance;
                        break;
                    case IConditionalAccessOperation conditionalAccess when carriers.Contains(conditionalAccess.Operation.Type):
                        current = conditionalAccess.WhenNotNull;
                        break;
                    case IConditionalAccessOperation conditionalAccess:
                        return MayHoldWrite(conditionalAccess.WhenNotNull, chain) || MayHoldWrite(conditionalAccess.Operation, chain);
                    case IConditionalAccessInstanceOperation when ConditionalAccessOf(current) is { } conditionalAccess:
                        current = conditionalAccess.Operation;
                        break;
                    case IArrayElementReferenceOperation element:
                        current = element.ArrayReference;
                        break;
                    case IConditionalOperation { WhenFalse: { } whenFalse, } conditional:
                        return MayHoldWrite(conditional.WhenTrue, chain) || MayHoldWrite(whenFalse, chain);
                    case ISwitchExpressionOperation switchExpression:
                        return switchExpression.Arms.Any(arm => MayHoldWrite(arm.Value, chain));
                    case ICoalesceOperation coalesce:
                        return MayHoldWrite(coalesce.Value, chain) || MayHoldWrite(coalesce.WhenNull, chain);
                    case IArrayCreationOperation { Initializer: { } initializer, }:
                        return initializer.ElementValues.Any(element => MayHoldWrite(element, chain));
                    case ICollectionExpressionOperation collection:
                        return collection.Elements.Any(element => MayHoldWrite(element is ISpreadOperation spread ? spread.Operand : element, chain));
                    case ILocalReferenceOperation localReference:
                        return LocalMayHoldWrite(localReference.Local);
                    case IParameterReferenceOperation { Parameter.ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.LocalFunction, }, } parameterReference:
                        return LocalMayHoldWrite(parameterReference.Parameter.OriginalDefinition);
                    case IInvocationOperation invocation when Receiver(invocation) is { } receiver && carriers.Contains(receiver.Type):
                        if (settlesTransaction.Contains(invocation.TargetMethod.Name)) {
                            return false;
                        }
                        if (invocation.Arguments.Any(argument => argument.Value != receiver && StepMayAddWrite(argument, chain))) {
                            return true;
                        }
                        current = receiver;
                        break;
                    case IInvocationOperation invocation:
                        return invocation.TargetMethod.MethodKind == MethodKind.LocalFunction && LocalFunctionMayReturnWrite(invocation.TargetMethod)
                            || invocation.Instance is { } calledOn && (PassesOuterWriter(calledOn, chain) || IsCarrierThatMayHoldWrite(calledOn, chain))
                            || invocation.Arguments.Any(argument => StepMayAddWrite(argument, chain));
                    case IObjectCreationOperation creation:
                        return PassesOuterWriter(creation, chain) || creation.Arguments.Any(argument => IsCarrierThatMayHoldWrite(argument.Value, chain));
                    default:
                        return PassesOuterWriter(current, chain);
                }
            }
        }

        bool IsCarrierThatMayHoldWrite(IOperation value, IOperation chain)
            => (carriers.Contains(WithoutConversions(value).Type) || IsBareErrorTakenOut(WithoutConversions(value))) && MayHoldWrite(value, chain);

        /// <summary>
        /// A function given to a step, as a lambda or as the name of a local function, adds to the chain the carrier it returns, and every write in it that is not part of what it returns:
        /// so a write that the function marks itself in what it returns, adds nothing.
        /// </summary>
        bool StepMayAddWrite(IArgumentOperation argument, IOperation chain)
        {
            var function = WithoutConversions(argument.Value) as IAnonymousFunctionOperation ?? (IOperation?)LocalFunctionGivenByName(argument);
            if (function == null) {
                return PassesOuterWriter(argument, chain) || IsCarrierThatMayHoldWrite(argument.Value, chain);
            }
            var returned = ReturnedValues(function);
            return function.Descendants().OfType<IArgumentOperation>()
                    .Any(write => IsOuterWriter(write, chain) && returned.None(value => value.DescendantsAndSelf().Contains(write)))
                || returned.Any(value => MayHoldWrite(value, chain));
        }
    }

    /// <summary>In a?.b?.c the instance that .b is read from sits in the operation of the inner access, yet belongs to the outer one: the one it is in the WhenNotNull of.</summary>
    static IConditionalAccessOperation? ConditionalAccessOf(IOperation instance)
    {
        for (var current = instance; current.Parent is { } parent; current = parent) {
            if (parent is IConditionalAccessOperation conditionalAccess && conditionalAccess.WhenNotNull == current) {
                return conditionalAccess;
            }
        }
        return null;
    }

    /// <summary>
    /// A pattern that only captures the whole value in a local, such as 'is { } error', 'is var result' or 'is not { } error', keeps the carrier in that local:
    /// what matters is what happens to the local. A pattern that only tests, such as 'is null', captures nothing.
    /// </summary>
    static ILocalSymbol? LocalThatCaptures(IPatternOperation pattern)
        => pattern switch {
            INegatedPatternOperation { Pattern: var negated, } => LocalThatCaptures(negated),
            IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol local, } => local,
            IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol local, DeconstructionSubpatterns.Length: 0, PropertySubpatterns.Length: 0, } => local,
            _ => null,
        };

    /// <summary>The local that a call such as TryGet(out var ok, out var error) or IsError(out var error) on a Maybe puts the error in; none when the error is discarded.</summary>
    static ILocalSymbol? LocalThatTakesTheErrorOut(IInvocationOperation invocation)
        => IsMaybeOrTaskOfMaybe(Receiver(invocation)?.Type)
            && invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == "errorValueIfError")?.Value is { } error
            && ((error as IDeclarationExpressionOperation)?.Expression ?? error) is ILocalReferenceOperation { Local: var local, }
                ? local
                : null;

    static IOperation[] ReturnedValues(IOperation function)
        => function.Descendants()
            .OfType<IReturnOperation>()
            .Where(returnOperation => EnclosingFunction(returnOperation) == function)
            .Select(returnOperation => returnOperation.ReturnedValue)
            .OfType<IOperation>()
            .ToArray();

    static bool IsWriter(ITypeSymbol? type)
        => SymbolMatcher.IsPDbTransactionWriter.IsSymbolOfType(type);

    /// <summary>
    /// Whether a transaction that was started outside the chain is passed to something as a writer. A transaction started within the chain is
    /// completed there as well, so whatever runs it is responsible; a writer that is only passed as a reader cannot write.
    /// </summary>
    static bool PassesOuterWriter(IOperation operation, IOperation chain)
        => operation.DescendantsAndSelf().OfType<IArgumentOperation>().Any(argument => IsOuterWriter(argument, chain));

    static bool IsOuterWriter(IArgumentOperation argument, IOperation chain)
        => IsWriter(argument.Parameter?.Type)
            && !(argument.Parent is IInvocationOperation invocation && settlesTransaction.Contains(invocation.TargetMethod.Name))
            && !IsOwnedElsewhere(argument.Value, chain);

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
            if (current is ILocalFunctionOperation localFunction && SymbolEqualityComparer.Default.Equals(localFunction.Symbol, parameter.ContainingSymbol)) {
                return isWithinChain;
            }
            if (current == chain) {
                isWithinChain = false;
            }
        }
        return false;
    }

    static bool IsAlwaysRolledBack(IAnonymousFunctionOperation function)
        => InvocationRunning(function)?.TargetMethod is { } method && RunsInRolledBackTransactionAnalyzer.IsMarked(method);

    /// <summary>A runner is recognised by what it does, not by its name: it gives the function a transaction, without having been given one itself.</summary>
    static bool IsTransactionRunner(IAnonymousFunctionOperation function, IInvocationOperation runner)
        => IsTransactionRunner(function.Symbol, runner) && !IsAlwaysRolledBack(function);

    static bool IsTransactionRunner(IMethodSymbol function, IInvocationOperation runner)
        => function.Parameters.Any(parameter => IsWriter(parameter.Type))
            && !IsWriter(runner.Instance?.Type)
            && runner.Arguments.None(argument => IsWriter(WithoutConversions(argument.Value).Type))
            && !RunsInRolledBackTransactionAnalyzer.IsMarked(runner.TargetMethod);

    /// <summary>A method that is given by its name, as in ExecuteInTransaction(Save), and that takes a transaction: it has no body here to look into, but its result type is known.</summary>
    static IMethodSymbol? FunctionGivenByName(IArgumentOperation argument)
        => WithoutConversions(argument.Value) is IMethodReferenceOperation { Method: var method, } && method.Parameters.Any(parameter => IsWriter(parameter.Type)) ? method : null;

    static IInvocationOperation? InvocationRunning(IAnonymousFunctionOperation function)
    {
        IOperation? current = function;
        while (current is IAnonymousFunctionOperation or IDelegateCreationOperation or IConversionOperation or IArgumentOperation) {
            current = current.Parent;
        }
        return current as IInvocationOperation;
    }

    /// <summary>
    /// In F(() => ...)() the function is given to a call that hands it back as the same kind of function, which is run where it stands: its result is that of the run.
    /// </summary>
    static IInvocationOperation? RunOfReturnedFunction(IAnonymousFunctionOperation function, IInvocationOperation given)
        => given.Parent is IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke, } run
            && run.Instance == given
            && given.Arguments.Any(argument => WithoutConversions(argument.Value) == function && SymbolEqualityComparer.Default.Equals(argument.Parameter?.Type, given.Type))
                ? run
                : null;

    static IOperation WithoutConversions(IOperation operation)
        => operation switch {
            IConversionOperation { Operand: var operand, } => WithoutConversions(operand),
            IDelegateCreationOperation { Target: var target, } => WithoutConversions(target),
            _ => operation,
        };

    static IOperation? Receiver(IInvocationOperation invocation)
        => invocation.Instance ?? invocation.Arguments.FirstOrDefault(argument => IsReceiverArgument(invocation, argument))?.Value;

    static bool IsReceiverArgument(IInvocationOperation invocation, IArgumentOperation argument)
        => invocation is { Instance: null, TargetMethod.IsExtensionMethod: true, } && argument.Parameter?.Ordinal == 0;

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
