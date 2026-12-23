using System.Collections.Immutable;
using Nyxel.Compiler.Symbols;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// Whether type arguments satisfy their type parameters' constraints: those of a generic function a call chose, and
/// those of a generic type written with its arguments (<c>Pool&lt;Slime&gt;</c>). The rules are C#'s, with Nyxel's
/// <c>new()</c> (ADR-0053) and its <c>T?</c> where the constraints rule null out (ADR-0031).
/// </summary>
internal static class Constraints
{
    /// <summary>
    /// The first type argument that doesn't satisfy its type parameter's constraints, with what is wrong; null when
    /// they all do. <paramref name="map"/> puts the arguments in place in the constraints (<c>T: IComparable&lt;T&gt;</c>).
    /// A <c>T?</c> where the constraints rule out null is <see cref="NullableArgumentProblem"/>'s: C# only warns about it,
    /// so it doesn't change which overload is chosen.
    /// </summary>
    public static (TypeParameterSymbol Parameter, TypeSymbol Argument, string Reason)? Problem(
        ImmutableArray<TypeParameterSymbol> parameters, ImmutableArray<TypeSymbol> arguments, Func<TypeSymbol, TypeSymbol> map, ZeroValues zeros)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var (parameter, argument) = (parameters[i], arguments[i]);
            if (argument.IsError)
            {
                continue;
            }
            if (parameter.HasReferenceTypeConstraint && !argument.IsReferenceType)
            {
                return (parameter, argument, "it must be a reference type (a class, interface, array or function type)");
            }
            if (parameter.HasValueTypeConstraint && (!argument.IsValueType || argument.IsNullable))
            {
                return (parameter, argument, "it must be a struct or an enum, without '?'");
            }
            if (parameter.HasUnmanagedTypeConstraint && !IsUnmanaged(argument, []))
            {
                return (parameter, argument, "it must be a struct with no references in it (no class, string or array, also in its fields)");
            }
            if (parameter.HasConstructorConstraint && !CanCreateWithoutArguments(argument, zeros))
            {
                return (parameter, argument, argument switch
                {
                    TypeParameterSymbol => $"'new()' needs '{argument.Name}' to have the constraint 'new()' too (ADR-0053)",
                    { IsValueType: true } when IsNyxelType(argument) => "a Nyxel struct with an 'init' that takes parameters can only be made through it, so it needs a public 'init' without parameters (ADR-0053)",
                    { TypeKind: TypeKind.Struct } => $"'new()' makes it all zeros, and {zeros.Problem(argument)} (ADR-0057)",
                    { TypeKind: TypeKind.Enum } or SourceNamedTypeSymbol { IsDataEnum: true } => "an enum's values are its cases, not created with 'new'",
                    _ => "it must have a public 'init' without parameters, and not be abstract",
                });
            }
            // C# looks past the ? of a reference type here: whether null may go in is NullableArgumentProblem's.
            var source = argument.IsReferenceType ? argument.NonNullable : argument;
            foreach (var constraint in parameter.ConstraintTypes.Select(map))
            {
                if (!Satisfies(source, constraint.NonNullable))
                {
                    return (parameter, argument, $"it must be, inherit from or implement '{SymbolDisplay.FormatType(constraint)}'");
                }
            }
        }
        return null;
    }

    /// <summary>The argument converts to the constraint as C# requires: unchanged, as a reference, or boxed.</summary>
    private static bool Satisfies(TypeSymbol argument, TypeSymbol constraint) =>
        Conversions.ClassifyImplicit(argument, constraint) is ConversionKind.Identity or ConversionKind.ImplicitReference or ConversionKind.Boxing;

    /// <summary>
    /// A type argument that may be null for a type parameter whose constraints rule null out (ADR-0031: C# warns,
    /// CS8631 and CS8714; Nyxel reports it): a <c>T?</c>, or a type parameter without a constraint that rules null
    /// out. The first such, or null.
    /// </summary>
    public static (TypeParameterSymbol Parameter, TypeSymbol Argument)? NullableArgumentProblem(ImmutableArray<TypeParameterSymbol> parameters, ImmutableArray<TypeSymbol> arguments)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var (parameter, argument) = (parameters[i], arguments[i]);
            var ruledOut = argument switch
            {
                { IsNullable: true, IsValueType: true } => parameter.HasNotNullConstraint,
                { IsNullable: true } or TypeParameterSymbol { MayBeNull: true } => !parameter.AllowsNullableArgument,
                _ => false,
            };
            if (ruledOut)
            {
                return (parameter, argument);
            }
        }
        return null;
    }

    /// <summary>What <see cref="NullableArgumentProblem"/> found, for NYX2112's message.</summary>
    public static string NullableArgumentReason(TypeParameterSymbol parameter, TypeSymbol argument) => argument is TypeParameterSymbol
        ? $"its values may be null, and the constraints of '{parameter.Name}' rule null out; add a constraint to '{argument.Name}' that rules null out too ('notnull', 'class', 'struct', a base class or an interface)"
        : $"it may be null, and the constraints of '{parameter.Name}' rule null out; check the value first";

    /// <summary>A Nyxel type, also with its type arguments in place (<c>Pool&lt;Slime&gt;</c>).</summary>
    public static bool IsNyxelType(TypeSymbol type) => type is NamedTypeSymbol { OriginalDefinition: SourceNamedTypeSymbol };

    /// <summary>
    /// For the <c>unmanaged</c> constraint: a struct or enum that holds no references, also in its fields. A .NET
    /// struct is as Roslyn says; a generic one counts when its type arguments do.
    /// </summary>
    public static bool IsUnmanaged(TypeSymbol type, HashSet<TypeSymbol> visited)
    {
        if (type.IsNullable || !type.IsValueType)
        {
            return false;
        }
        if (type.TypeKind == TypeKind.Enum || Conversions.IsNumeric(type.SpecialType) || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char)
        {
            return true;
        }
        return type switch
        {
            TypeParameterSymbol parameter => parameter.HasUnmanagedTypeConstraint,
            SourceNamedTypeSymbol source => !visited.Add(source) || Declarer.StoredMembers(source).All(m => IsUnmanaged(m.Type, visited)),
            ConstructedNamedTypeSymbol { OriginalDefinition: SourceNamedTypeSymbol source } constructed =>
                !visited.Add(constructed) || Declarer.StoredMembers(source).All(m => IsUnmanaged(constructed.TypeMap.Substitute(m.Type), visited)),
            MetadataNamedTypeSymbol metadata => metadata.RoslynSymbol.IsUnmanagedType,
            NamedTypeSymbol { OriginalDefinition: MetadataNamedTypeSymbol } constructed => constructed.TypeArguments.All(a => IsUnmanaged(a, visited)),
            _ => false,
        };
    }

    /// <summary>
    /// For the <c>new()</c> constraint (ADR-0053): a type that Nyxel can write <c>new X()</c> for. A class that isn't
    /// abstract with a public <c>init</c> without parameters; a C# struct, whose <c>new()</c> is all zeros unless it
    /// declares one, so what it holds must take them (ADR-0057); a Nyxel struct without an <c>init</c>, or
    /// with a public one without parameters (one with parameters must be gone through); a type parameter with
    /// <c>new()</c> itself. Not an enum, whose values are its cases, nor a <c>T?</c>.
    /// </summary>
    public static bool CanCreateWithoutArguments(TypeSymbol type, ZeroValues zeros) => type switch
    {
        TypeParameterSymbol parameter => parameter.HasConstructorConstraint,
        NamedTypeSymbol { TypeKind: TypeKind.Struct } named when !IsNyxelType(named) => HasOwnParameterlessConstructor(named) || zeros.Problem(named) is null,
        NamedTypeSymbol { TypeKind: TypeKind.Struct } named => named.OriginalDefinition is SourceNamedTypeSymbol { IsDataEnum: false } && HasPublicInitWithoutParameters(named),
        NamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false } named =>
            named.OriginalDefinition is not SourceNamedTypeSymbol { IsDataEnum: true } && HasPublicInitWithoutParameters(named),
        _ => false,
    };

    /// <summary>Whether a C# struct declares a constructor without parameters; otherwise <c>new S()</c> is all zeros.</summary>
    public static bool HasOwnParameterlessConstructor(NamedTypeSymbol type) =>
        type.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>()
            .Any(c => !c.IsStatic && c.Parameters.Length == 0 && c.OriginalDefinition is not MetadataMethodSymbol { RoslynSymbol.IsImplicitlyDeclared: true });

    private static bool HasPublicInitWithoutParameters(NamedTypeSymbol type) =>
        type.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>().Any(c => !c.IsStatic && c.Parameters.Length == 0 && c.Accessibility == Accessibility.Public);
}
