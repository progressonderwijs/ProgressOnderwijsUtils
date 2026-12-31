using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ProgressOnderwijsUtils.Analyzers;

/// <summary>
/// A parameter typed as a writer, a class that implements IPDbWritableConnection and converts to a PDbReader implicitly, such as PDbTransactionWriter and PDbUnconstrainedWriter,
/// that is only used to read, asks its callers for more than it needs: it must be a PDbReader.
/// A PDbBeforeTransaction is left alone: besides a connection, it guarantees that no transaction is open, which a method may need even when it only reads.
/// Each method is judged on its own: once its parameter is a reader, a method that only passed its connection on to it is reported next.
/// Every use of the parameter must stay valid, with the same meaning, when it is a PDbReader:
/// - converted to a type that a PDbReader converts to implicitly, as an argument, in an assignment or a return, or with a cast; so must every further conversion of it,
///   and its type must not be tested;
/// - given to a type parameter of the called method that a PDbReader satisfies, that the call doesn't state explicitly, and that nothing else of that method mentions,
///   neither its other parameters, nor its return type, nor the constraints of its type parameters;
/// - the receiver of an extension that takes a PDbReader without a user-defined conversion, which doesn't apply to a receiver;
/// - the instance of a member that a PDbReader has too, with the same type, also in nullability: not UnderlyingConnection though, through which anything can be written.
/// Any other use keeps the connection type. Parameters whose type can't change on their own are skipped: of overrides, virtual or abstract methods, interface implementations,
/// lambdas and primary constructors, the receiver of an extension, and ref, out or in parameters; and so are unused parameters, which are left to IDE0060.
/// Known limits: a method that is used as a method group for a delegate that takes such a connection, can't take a reader; the compiler reports that after the change.
/// And a local isn't followed: a connection that is stored as an object and later cast back to its writer type, is reported, though the cast fails for a reader.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WriterParameterCouldBeReaderAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Rule = new(
#pragma warning disable RS2008 // Enable analyzer release tracking - why would we care?
        "POU1008",
#pragma warning restore RS2008 // Enable analyzer release tracking
        "A connection parameter that is only used to read must be a PDbReader",
        "Parameter '{0}' is only used to read, so type it as PDbReader instead of {1}",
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
        context.RegisterCompilationStartAction(
            start => {
                if (start.Compilation.GetTypeByMetadataName("Progress.Business.PDbReader") is { } reader
                    && start.Compilation.GetTypeByMetadataName("Progress.Business.IPDbWritableConnection") is { } writable) {
                    var uses = new ReaderUses(start.Compilation, reader);
                    start.RegisterOperationBlockAction(block => AnalyzeBlock(block, uses, type => IsWriter(start.Compilation, reader, writable, type)));
                }
            }
        );
    }

    static void AnalyzeBlock(OperationBlockAnalysisContext context, ReaderUses uses, Func<ITypeSymbol, bool> isWriter)
    {
        var operations = context.OperationBlocks.SelectMany(block => block.DescendantsAndSelf()).ToArray();
        var references = operations.OfType<IParameterReferenceOperation>().ToLookup(reference => reference.Parameter, SymbolEqualityComparer.Default);
        var methods = operations.OfType<ILocalFunctionOperation>().Select(function => function.Symbol).Concat(context.OwningSymbol is IMethodSymbol owner ? [owner,] : []);
        foreach (var method in methods.Where(CanChangeItsParameterTypes)) {
            foreach (var parameter in method.Parameters) {
                if (parameter.RefKind == RefKind.None
                    && !(method.IsExtensionMethod && parameter.Ordinal == 0)
                    && isWriter(parameter.Type)
                    && references[parameter].ToArray() is { Length: > 0, } parameterReferences
                    && parameterReferences.All(uses.OnlyReads)
                    && parameter.Locations is { Length: > 0, } locations) {
                    context.ReportDiagnostic(Diagnostic.Create(Rule, locations[0], parameter.Name, parameter.Type.Name));
                }
            }
        }
    }

    static bool IsWriter(Compilation compilation, INamedTypeSymbol reader, INamedTypeSymbol writable, ITypeSymbol type)
        => type.TypeKind == TypeKind.Class
            && type.AllInterfaces.Contains(writable, SymbolEqualityComparer.Default)
            && compilation.ClassifyCommonConversion(type, reader).IsImplicit;

    static bool CanChangeItsParameterTypes(IMethodSymbol method)
        => method is {
                MethodKind: MethodKind.Ordinary or MethodKind.Constructor or MethodKind.LocalFunction,
                IsOverride: false,
                IsVirtual: false,
                IsAbstract: false,
                IsExtern: false,
                ExplicitInterfaceImplementations.IsEmpty: true,
            }
            && method.DeclaringSyntaxReferences.None(reference => reference.GetSyntax() is TypeDeclarationSyntax)
            && method.ContainingType.AllInterfaces
                .SelectMany(@interface => @interface.GetMembers())
                .None(member => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method));

    sealed class ReaderUses(Compilation compilation, INamedTypeSymbol reader)
    {
        public bool OnlyReads(IOperation reference)
        {
            var current = WithoutParentheses(reference);
            if (current.Parent is IConversionOperation) {
                while (current.Parent is IConversionOperation conversion) {
                    if (conversion.Type is not { } target || !IsImplicitConversionTo(target, AllowedConversion.AnyImplicit)) {
                        return false;
                    }
                    current = WithoutParentheses(conversion);
                }
                return current.Parent is not (IIsTypeOperation or IIsPatternOperation);
            }
            return current.Parent switch {
                IArgumentOperation { Parameter: { } parameter, Syntax: var syntax, } argument => AcceptsArgument(
                    argument,
                    parameter,
                    syntax is ArgumentSyntax ? AllowedConversion.AnyImplicit : AllowedConversion.WithoutUserDefined
                ),
                IMemberReferenceOperation member when member.Instance == current => HasSameMember(member.Member),
                IInvocationOperation invocation when invocation.Instance == current => HasSameMember(invocation.TargetMethod),
                _ => false,
            };
        }

        static IOperation WithoutParentheses(IOperation operation)
        {
            var current = operation;
            while (current.Parent is IParenthesizedOperation parenthesized) {
                current = parenthesized;
            }
            return current;
        }

        bool AcceptsArgument(IArgumentOperation argument, IParameterSymbol parameter, AllowedConversion allowed)
            => argument.Parent is IInvocationOperation { Syntax: InvocationExpressionSyntax { Expression: var expression, }, }
                && expression is GenericNameSyntax or MemberAccessExpressionSyntax { Name: GenericNameSyntax, } or MemberBindingExpressionSyntax { Name: GenericNameSyntax, }
                    ? parameter.RefKind == RefKind.None && IsImplicitConversionTo(parameter.Type, allowed)
                    : Accepts(parameter, allowed);

        bool Accepts(IParameterSymbol parameter, AllowedConversion allowed)
            => parameter.RefKind == RefKind.None
                && (parameter.OriginalDefinition.Type is ITypeParameterSymbol typeParameter
                    ? IsInferredOnlyFrom(typeParameter, parameter.OriginalDefinition) && IsSatisfiedBy(typeParameter)
                    : IsImplicitConversionTo(parameter.Type, allowed));

        bool IsImplicitConversionTo(ITypeSymbol target, AllowedConversion allowed)
            => compilation.ClassifyCommonConversion(reader, target) is var conversion
                && (conversion.IsIdentity || conversion is { IsImplicit: true, IsReference: true, } || conversion.IsImplicit && allowed == AllowedConversion.AnyImplicit);

        static bool IsInferredOnlyFrom(ITypeParameterSymbol typeParameter, IParameterSymbol parameter)
            => typeParameter.DeclaringMethod is { } method
                && SymbolEqualityComparer.Default.Equals(method, parameter.ContainingSymbol)
                && !Mentions(method.ReturnType, typeParameter)
                && method.Parameters.Count(other => Mentions(other.Type, typeParameter)) == 1
                && method.TypeParameters.None(other => other.ConstraintTypes.Any(constraint => Mentions(constraint, typeParameter)));

        static bool Mentions(ITypeSymbol type, ITypeParameterSymbol typeParameter)
            => type switch {
                ITypeParameterSymbol other => SymbolEqualityComparer.Default.Equals(other, typeParameter),
                IArrayTypeSymbol array => Mentions(array.ElementType, typeParameter),
                INamedTypeSymbol named => named.TypeArguments.Any(argument => Mentions(argument, typeParameter)),
                _ => false,
            };

        bool IsSatisfiedBy(ITypeParameterSymbol typeParameter)
            => typeParameter is { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false, HasConstructorConstraint: false, }
                && typeParameter.ConstraintTypes.All(constraint => IsImplicitConversionTo(constraint, AllowedConversion.WithoutUserDefined));

        bool HasSameMember(ISymbol member)
        {
            if (member.Name == "UnderlyingConnection") {
                return false;
            }
            if (member.ContainingType is { IsExtension: true, ExtensionParameter: { } receiver, }) {
                return Accepts(receiver, AllowedConversion.WithoutUserDefined);
            }
            if (IsImplicitConversionTo(member.ContainingType, AllowedConversion.WithoutUserDefined)) {
                return true;
            }
            return reader.GetMembers(member.Name)
                .Any(candidate => candidate.Kind == member.Kind && !candidate.IsStatic && compilation.IsSymbolAccessibleWithin(candidate, compilation.Assembly) && HaveSameType(candidate, member));
        }

        static bool HaveSameType(ISymbol candidate, ISymbol member)
            => (candidate, member) switch {
                (IPropertySymbol property, IPropertySymbol other) => property.Parameters.IsEmpty && other.Parameters.IsEmpty && AreSame(property.Type, other.Type),
                (IFieldSymbol field, IFieldSymbol other) => AreSame(field.Type, other.Type),
                (IMethodSymbol method, IMethodSymbol other) => method.Arity == 0
                    && other.Arity == 0
                    && AreSame(method.ReturnType, other.ReturnType)
                    && method.Parameters.Length == other.Parameters.Length
                    && method.Parameters.Zip(other.Parameters, (parameter, otherParameter) => parameter.RefKind == otherParameter.RefKind && AreSame(parameter.Type, otherParameter.Type)).All(same => same),
                _ => false,
            };

        static bool AreSame(ITypeSymbol type, ITypeSymbol other)
            => SymbolEqualityComparer.IncludeNullability.Equals(type, other);
    }

    enum AllowedConversion { AnyImplicit, WithoutUserDefined, }
}
