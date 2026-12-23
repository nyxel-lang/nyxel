using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// Whether all zeros is a value of a type (ADR-0057, docs/design/semantic-analysis.md "全零的值"). .NET fills new arrays
/// with it, and its functions return it when they find nothing (<c>FirstOrDefault</c>). For a class that is null, and
/// for a Nyxel struct a value that no <c>init</c> made. It is one the struct allows when its own <c>init</c> could have
/// made it: every field takes zeros, and either there is no <c>init</c> and every initial value is zero, or a public
/// <c>init</c> only stores its parameters, which may all be zero.
/// </summary>
internal sealed class ZeroValues(BinderContext context)
{
    /// <summary>How a message names the value itself, rather than a part of it.</summary>
    private const string Whole = "it";

    // What zeros would skip in each struct, null when nothing. Said of a subject: the struct may be a field of another.
    private readonly Dictionary<SourceNamedTypeSymbol, Func<string, string>?> _skipped = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SourceMethodSymbol, bool> _storesParameters = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SourceNamedTypeSymbol> _inProgress = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TypeSymbol> _containing = new(ReferenceEqualityComparer.Instance);

    /// <summary>A struct was asked about while binding its own <c>init</c> or initial values to find out.</summary>
    private bool _askedAgain;

    /// <summary>Why all zeros isn't a value of the type, as a clause for a message; null when it is one.</summary>
    public string? Problem(TypeSymbol type) => Problem(type, Whole);

    private string? Problem(TypeSymbol type, string subject)
    {
        if (type.IsError || type.IsNullable)
        {
            return null;
        }
        var name = SymbolDisplay.FormatType(type);
        switch (type)
        {
            case TypeParameterSymbol { IsKnownReferenceType: false }:
                return $"zeros aren't a value of every type that '{name}' can be";
            case { TypeKind: TypeKind.Enum }:
                return LacksZero(type) ? $"{subject} would be 0, which isn't a case of '{name}'" : null;
            case SourceNamedTypeSymbol { IsDataEnum: true, TypeKind: TypeKind.Struct } structEnum:
                return structEnum.Cases.FirstOrDefault() is { HasData: true } first
                    ? $"{subject} would be the case '{name}.{first.Name}', with data that nobody gave it"
                    : null;
            case NamedTypeSymbol { TypeKind: TypeKind.Struct, OriginalDefinition: SourceNamedTypeSymbol definition } named:
                return StructProblem(named, definition, subject);
            // A struct of C# is all zeros by C#'s rules, but what it holds of its type arguments is theirs to allow.
            case ConstructedNamedTypeSymbol { TypeKind: TypeKind.Struct, OriginalDefinition: MetadataNamedTypeSymbol definition } constructed:
                return definition.StoredTypeArguments.Select(constructed.TypeMap.Substitute)
                    .Select(t => Problem(t, subject == Whole ? $"the '{SymbolDisplay.FormatType(t)}' in it" : $"the '{SymbolDisplay.FormatType(t)}' in {subject}"))
                    .FirstOrDefault(p => p is not null);
            case { TypeKind: TypeKind.Struct }:
                return null;
            default:
                return $"{subject} would be null";
        }
    }

    /// <summary>
    /// Whether 0 is no value of an enum (ADR-0024): a flags enum's 0 is "none", and any other needs a case whose value
    /// is 0. C#'s enums take it, as in C#.
    /// </summary>
    public static bool LacksZero(TypeSymbol type) =>
        type is SourceNamedTypeSymbol { TypeKind: TypeKind.Enum, IsFlags: false } enumType
        && enumType.Cases.All(c => c.ConstantValue is not null) && !enumType.Cases.Any(c => IsZeroConstant(c.ConstantValue));

    private string? StructProblem(NamedTypeSymbol type, SourceNamedTypeSymbol definition, string subject)
    {
        // A struct that contains itself was reported as that (NYX2079).
        if (!_containing.Add(type))
        {
            return null;
        }
        try
        {
            var map = (type as ConstructedNamedTypeSymbol)?.TypeMap;
            foreach (var (name, _, memberType) in Declarer.StoredMembers(definition))
            {
                if (Problem(map?.Substitute(memberType) ?? memberType, MemberOf(subject, name)) is { } problem)
                {
                    return problem;
                }
            }
        }
        finally
        {
            _containing.Remove(type);
        }
        return Skipped(definition)?.Invoke(subject);
    }

    /// <summary><c>'Name'</c>, <c>'Main.Name'</c>, or <c>'Name' of the 'Slot' in it</c>.</summary>
    private static string MemberOf(string subject, string member) =>
        subject == Whole ? $"'{member}'" : subject[0] == '\'' && subject[^1] == '\'' ? $"{subject[..^1]}.{member}'" : $"'{member}' of {subject}";

    // What an init does ----------------------------------------------------------------------------------------
    //
    // These answers are the same for every type argument: a parameter is stored in a field of its own type, or
    // converted in a way that keeps zero, and whether the field takes zeros is asked first.

    /// <summary>What zeros would skip of a struct whose fields all take them; null when nothing.</summary>
    private Func<string, string>? Skipped(SourceNamedTypeSymbol type)
    {
        if (_skipped.TryGetValue(type, out var known))
        {
            return known;
        }
        if (!_inProgress.Add(type))
        {
            // Its own init or initial value makes an array of it, so that one does more than store zeros.
            _askedAgain = true;
            return _ => "zeros would skip its 'init' or initial values";
        }
        try
        {
            return _skipped[type] = FindSkipped(type);
        }
        finally
        {
            _inProgress.Remove(type);
        }
    }

    private Func<string, string>? FindSkipped(SourceNamedTypeSymbol type)
    {
        var inits = type.GetMembers().OfType<SourceMethodSymbol>().Where(m => m is { MethodKind: MethodKind.Constructor, Syntax: InitDeclarationSyntax }).ToList();
        if (inits.Count == 0)
        {
            return Stored(type).FirstOrDefault(m => !StartsAsZero(m)) is { } member ? subject => StartsAsOther(member, subject) : null;
        }
        var visible = inits.Where(i => i.Accessibility == Accessibility.Public).ToList();
        if (visible.Any(StoresItsParameters))
        {
            return null;
        }
        var why = visible.Count switch
        {
            0 => "isn't public",
            1 => "does more than store its parameters",
            _ => "does more than store its parameters, whichever is called",
        };
        return subject => $"zeros would skip {(subject == Whole ? "its 'init'" : $"the 'init' of {subject}")}, which {why}";
    }

    private static IEnumerable<Symbol> Stored(SourceNamedTypeSymbol type) =>
        type.GetMembers().Where(m => m is SourceFieldSymbol { IsStatic: false } or SourcePropertySymbol { IsStatic: false, IsAuto: true });

    /// <summary>A member without an initial value was reported, when no <c>init</c> sets it either.</summary>
    private bool StartsAsZero(Symbol member) =>
        !HasInitializer(member) || (context.Constants.Initializer(member) is { } value && (value.HasErrors || IsZero(value)));

    private static bool HasInitializer(Symbol member) =>
        member is SourceFieldSymbol { Syntax.Initializer: not null } or SourcePropertySymbol { Syntax.Initializer: not null };

    private string StartsAsOther(Symbol member, string subject)
    {
        var name = MemberOf(subject, member.Name);
        // Vector3.Zero is a property like any other to the compiler.
        return context.Constants.Initializer(member) switch
        {
            { ConstantValue: null } value and (BoundPropertyAccess { Receiver: null } or BoundFieldAccess { Receiver: null }) =>
                $"{name} starts as '{value.Syntax}', and the compiler can't tell whether that is all zeros"
                + (Constraints.IsNyxelType(value.Type) ? "" : $" ('new {SymbolDisplay.FormatType(value.Type)}()' is)"),
            _ => $"{name} doesn't start as zero",
        };
    }

    /// <summary>
    /// An <c>init</c> that makes all zeros when its arguments are: each statement stores a parameter, or a zero, in a
    /// field or auto property, and what it doesn't set starts as zero. Its body is bound as a trial, since the pass
    /// that binds it for real may come later.
    /// </summary>
    private bool StoresItsParameters(SourceMethodSymbol init)
    {
        if (_storesParameters.TryGetValue(init, out var known))
        {
            return known;
        }
        // An init that creates its own struct doesn't only store parameters.
        _storesParameters[init] = false;
        var type = init.ContainingType;
        var outer = _askedAgain;
        _askedAgain = false;
        var (body, hasErrors) = context.Trial(() => new MethodBinder(context, context.Scopes[type.SyntaxTree], type, init).BindBody());
        var set = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        var result = true;
        foreach (var statement in body.Statements)
        {
            if (statement is not BoundAssignment assignment || InitAnalysis.StoredMember(assignment.Target) is not { } member || !IsParameterOrZero(assignment.Value))
            {
                // Its own mistakes are reported there; everything that relies on it isn't reported too.
                result = hasErrors && !_askedAgain;
                break;
            }
            set.Add(member);
        }
        result = result && Stored(type).Where(m => !set.Contains(m)).All(StartsAsZero);
        _askedAgain = outer;
        return _storesParameters[init] = result;
    }

    private bool IsParameterOrZero(BoundExpression value) => value switch
    {
        BoundParameterAccess => true,
        BoundConversion conversion when KeepsZero(conversion) => IsParameterOrZero(conversion.Operand),
        _ => IsZero(value),
    };

    /// <summary>0 stays 0 as another number or an enum, and null as another <c>T?</c>; an <c>int</c> of 0 isn't the null of an <c>int?</c>.</summary>
    private static bool KeepsZero(BoundConversion conversion) => conversion.ConversionKind switch
    {
        ConversionKind.Identity or ConversionKind.ImplicitNumeric or ConversionKind.ExplicitNumeric or ConversionKind.ExplicitEnum => true,
        ConversionKind.ImplicitReference => conversion.Operand.Type.IsNullable,
        _ => false,
    };

    /// <summary>Whether a value is all zeros, as far as the compiler can tell without running code.</summary>
    private bool IsZero(BoundExpression value) => value switch
    {
        { ConstantValue: { } constant } => IsZeroConstant(constant),
        BoundConversion { ConversionKind: ConversionKind.NullLiteral } => true,
        BoundConversion conversion => KeepsZero(conversion) && IsZero(conversion.Operand),
        BoundEnumCase { Case: { Ordinal: 0, HasData: false }, Type.IsValueType: true } => true,
        BoundObjectCreation creation when IsZeroStruct(creation) => true,
        BoundObjectCreation { Type.IsValueType: true, Constructor.OriginalDefinition: SourceMethodSymbol init } creation =>
            init.Syntax is null
                ? Skipped(init.ContainingType) is null
                : creation.Arguments.Length == init.Parameters.Length && creation.Arguments.All(a => IsZero(a.Value)) && StoresItsParameters(init),
        _ => false,
    };

    /// <summary>
    /// <c>new S()</c> of a C# struct that is all zeros: Roslyn gives a struct from metadata a parameterless constructor
    /// of its own when it declares none. One the struct declares runs code.
    /// </summary>
    public static bool IsZeroStruct(BoundExpression value) =>
        value is BoundObjectCreation { Arguments.Length: 0, Type.IsValueType: true } creation && !Constraints.IsNyxelType(creation.Type)
        && creation.Constructor is null or MetadataMethodSymbol { RoslynSymbol.IsImplicitlyDeclared: true };

    /// <summary>A constant whose bits are all 0; the floating-point <c>-0.0</c> isn't, though it equals 0.</summary>
    private static bool IsZeroConstant(object? value) => value switch
    {
        bool b => !b,
        float f => BitConverter.SingleToInt32Bits(f) == 0,
        double d => BitConverter.DoubleToInt64Bits(d) == 0,
        decimal m => m == 0,
        _ => ConstantFolder.AsInteger(value) is { IsZero: true },
    };
}
