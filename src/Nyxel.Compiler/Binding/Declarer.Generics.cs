using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// The type parameters of Nyxel's generic types and functions (ADR-0012, ADR-0031, ADR-0053): declared with their
/// owner, their constraints bound afterwards with C#'s rules (a type's in pass 3, a function's with its signature),
/// and how a function that overrides or implements a generic one writes them.
/// </summary>
internal sealed partial class Declarer
{
    /// <summary>
    /// The type parameters of a type or function. A name is used once in the list, isn't its owner's, and isn't one of
    /// the type parameters around it (ADR-0053 decision 3, as ADR-0036 for locals).
    /// </summary>
    private ImmutableArray<TypeParameterSymbol> DeclareTypeParameters(Symbol owner, TypeParameterListSyntax? list, SyntaxTree tree, ImmutableArray<TypeParameterSymbol> outer)
    {
        if (list is null)
        {
            return [];
        }
        var result = ImmutableArray.CreateBuilder<TypeParameterSymbol>();
        foreach (var syntax in list.Parameters)
        {
            if (syntax.Identifier.IsMissing)
            {
                continue;
            }
            var name = syntax.Identifier.Text;
            var taken = result.Any(p => p.Name == name) ? $"a type parameter of '{owner.Name}'"
                : outer.FirstOrDefault(p => p.Name == name) is { ContainingSymbol: { } outerOwner } ? $"a type parameter of '{SymbolDisplay.Format(outerOwner)}'"
                : name == owner.Name ? $"the name of the {(owner is MethodSymbol ? "function" : "type")} it belongs to"
                : null;
            if (taken is not null)
            {
                context.Report(DiagnosticDescriptors.TypeParameterNameTaken, tree, syntax.Identifier, name, taken);
                continue;
            }
            result.Add(new SourceTypeParameterSymbol(owner, syntax, result.Count, context.Table));
        }
        return result.ToImmutable();
    }

    /// <summary>
    /// The constraints after each type parameter's colon (ADR-0012), with C#'s rules: <c>class</c>, <c>struct</c>,
    /// <c>unmanaged</c>, <c>notnull</c> or a base class first and only one of them; interfaces and other type
    /// parameters next; <c>new()</c> last and not with a struct. <paramref name="scope"/> has the type parameters
    /// themselves, which a constraint may name (<c>T: IComparable&lt;T&gt;</c>).
    /// </summary>
    private void DeclareConstraints(ImmutableArray<TypeParameterSymbol> typeParameters, ImportScope scope, SyntaxTree tree, bool isPublic)
    {
        foreach (var parameter in typeParameters.Cast<SourceTypeParameterSymbol>())
        {
            var constraints = parameter.Syntax.ConstraintClause?.Constraints ?? SeparatedSyntaxList<TypeParameterConstraintSyntax>.Empty;
            var special = SpecialConstraints.None;
            var types = new List<TypeSymbol>();
            for (var i = 0; i < constraints.Count; i++)
            {
                var constraint = constraints[i];
                var isLast = i == constraints.Count - 1;
                switch (constraint)
                {
                    case ClassOrStructConstraintSyntax classOrStruct:
                        if (Primary(constraint, classOrStruct.Keyword.Text, i))
                        {
                            special |= classOrStruct.Kind == SyntaxKind.ClassConstraint ? SpecialConstraints.Class : SpecialConstraints.Struct;
                        }
                        break;
                    case TypeConstraintSyntax { Type: IdentifierNameSyntax { Identifier.Text: "unmanaged" or "notnull" } name }
                        when scope.LookupTypeParameter(name.Identifier.Text) is null:
                        // Read as type names, not keywords (ADR-0031).
                        if (Primary(constraint, name.Identifier.Text, i))
                        {
                            special |= name.Identifier.Text == "unmanaged" ? SpecialConstraints.Unmanaged : SpecialConstraints.NotNull;
                        }
                        break;
                    case ConstructorConstraintSyntax:
                        if (!isLast)
                        {
                            Report(constraint, "new()", "'new()' goes last, after the other constraints");
                        }
                        else if ((special & (SpecialConstraints.Struct | SpecialConstraints.Unmanaged)) != 0)
                        {
                            Report(constraint, "new()", "a struct can always be created; 'new()' says nothing more");
                        }
                        else
                        {
                            special |= SpecialConstraints.New;
                        }
                        break;
                    case TypeConstraintSyntax { Type: NullableTypeSyntax } nullable:
                        Report(constraint, nullable.Type.ToString(), "a constraint is written without '?'");
                        break;
                    case TypeConstraintSyntax typeConstraint:
                        var bound = scope.BindType(typeConstraint.Type);
                        if (bound.IsError)
                        {
                            break;
                        }
                        var text = SymbolDisplay.FormatType(bound);
                        var reason = bound switch
                        {
                            _ when types.Contains(bound) => "it is written already",
                            _ when ReferenceEquals(bound, parameter) => "a type parameter can't be constrained to itself",
                            TypeParameterSymbol { HasValueTypeConstraint: true } => $"'{text}' is a struct, which nothing else can be",
                            TypeParameterSymbol => null,
                            NamedTypeSymbol { TypeKind: TypeKind.Interface } => null,
                            NamedTypeSymbol { TypeKind: TypeKind.Class } baseClass => BaseClassProblem(baseClass, i, special),
                            NamedTypeSymbol { TypeKind: TypeKind.Struct or TypeKind.Enum } => "it is a struct or an enum, which nothing else can be; a constraint is an interface, a class that isn't sealed, or a type parameter",
                            _ => "a constraint is an interface, a class that isn't sealed, or a type parameter",
                        };
                        if (reason is not null)
                        {
                            Report(constraint, text, reason);
                            break;
                        }
                        if (isPublic && !IsVisibleEverywhere(bound))
                        {
                            Report(constraint, text, "it is visible only in this assembly, and the constraint is part of a public declaration; write 'public' on it");
                            break;
                        }
                        types.Add(bound);
                        break;
                }
            }
            parameter.DeclaredSpecialConstraints = special;
            parameter.DeclaredConstraintTypes = [.. types];

            // The first constraint says what kind of type the argument is, so only one of these can be, first.
            bool Primary(TypeParameterConstraintSyntax constraint, string text, int index)
            {
                if (index == 0)
                {
                    return true;
                }
                Report(constraint, text, $"'{text}' goes first, and only one of 'class', 'struct', 'unmanaged', 'notnull' and a base class can be written");
                return false;
            }

            void Report(TypeParameterConstraintSyntax constraint, string text, string reason) =>
                context.Report(DiagnosticDescriptors.ConstraintNotAllowed, tree, constraint, text, parameter.Name, reason);
        }
        BreakConstraintCycles(typeParameters, tree);
        foreach (var parameter in typeParameters.Cast<SourceTypeParameterSymbol>())
        {
            // T: U where U: class, with T: struct (C#'s CS0455).
            if (parameter.HasValueTypeConstraint && parameter.ConstraintTypeParameters().FirstOrDefault(p => p.IsKnownReferenceType) is { } reference)
            {
                context.Report(DiagnosticDescriptors.ConstraintNotAllowed, tree, parameter.Syntax.Identifier, reference.Name, parameter.Name,
                    $"'{reference.Name}' is a reference type and '{parameter.Name}' a struct");
            }
        }
    }

    /// <summary>
    /// A class as a constraint (C#'s CS0406, CS0450, CS0701, CS0702): first, not with <c>class</c> or <c>struct</c>,
    /// one that can be derived from, and not one only .NET itself derives from.
    /// </summary>
    private static string? BaseClassProblem(NamedTypeSymbol baseClass, int index, SpecialConstraints special) =>
        index > 0 || special != SpecialConstraints.None ? "a base class goes first, and only one of 'class', 'struct', 'unmanaged', 'notnull' and a base class can be written"
        : baseClass.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Array
            ? "every type is one already, or only .NET itself derives from it"
        : baseClass.IsSealed || baseClass.IsStatic || baseClass is SourceNamedTypeSymbol { IsDataEnum: true }
            ? "nothing can derive from it, so only the class itself could be the argument; write that class instead of a type parameter"
        : null;

    /// <summary>
    /// Type parameters constrained to each other in a circle (<c>T: U</c>, <c>U: T</c>, C#'s CS0454): reported at the
    /// one that closes it, which then drops that constraint. Everything afterwards walks these constraints.
    /// </summary>
    private void BreakConstraintCycles(ImmutableArray<TypeParameterSymbol> typeParameters, SyntaxTree tree)
    {
        foreach (var parameter in typeParameters.Cast<SourceTypeParameterSymbol>())
        {
            foreach (var other in parameter.DeclaredConstraintTypes.OfType<TypeParameterSymbol>().ToList())
            {
                if (Reaches(other, parameter, []))
                {
                    var location = parameter.Syntax.ConstraintClause?.Constraints.OfType<TypeConstraintSyntax>()
                        .FirstOrDefault(c => c.Type is IdentifierNameSyntax name && name.Identifier.Text == other.Name) ?? (SyntaxNode)parameter.Syntax.Identifier;
                    context.Report(DiagnosticDescriptors.ConstraintNotAllowed, tree, location, other.Name, parameter.Name,
                        $"'{other.Name}' is constrained to '{parameter.Name}' already, so the constraints would go round in a circle");
                    parameter.DeclaredConstraintTypes = parameter.DeclaredConstraintTypes.Remove(other);
                }
            }
        }

        static bool Reaches(TypeParameterSymbol from, TypeParameterSymbol target, HashSet<TypeParameterSymbol> visited) =>
            ReferenceEquals(from, target)
            || (visited.Add(from) && from.ConstraintTypes.OfType<TypeParameterSymbol>().Any(next => Reaches(next, target, visited)));
    }

    // Overriding and implementing generic functions (ADR-0053 decision 4) ----------------------------------------

    /// <summary>
    /// The parameter and return types of <paramref name="written"/> as <paramref name="method"/> sees them: its type
    /// parameters in place of the other's, by position. Two functions with different numbers of type parameters are
    /// never the same.
    /// </summary>
    private static Func<TypeSymbol, TypeSymbol> TypeParametersOf(MethodSymbol method, MethodSymbol written)
    {
        if (written.TypeParameters.IsEmpty || written.TypeParameters.Length != method.TypeParameters.Length)
        {
            return t => t;
        }
        var map = new TypeMap(written.TypeParameters, [.. method.TypeParameters]);
        return map.Substitute;
    }

    /// <summary>
    /// Where the type parameters of a function written to override or implement a generic one differ from its
    /// (ADR-0053): their number, their names, their constraints. Null when they agree.
    /// </summary>
    private static (SyntaxNode Location, string Reason)? TypeParameterProblem(SourceMethodSymbol method, MethodSymbol written)
    {
        var (mine, theirs) = (method.TypeParameters, written.TypeParameters);
        var list = (method.Syntax as FunctionDeclarationSyntax)?.TypeParameterList;
        if (mine.Length != theirs.Length)
        {
            return ((SyntaxNode?)list ?? method.NameLocation, theirs.IsEmpty ? "it has no type parameters" : $"its type parameters are {TypeParameterListText(written)}");
        }
        var map = TypeParametersOf(method, written);
        for (var i = 0; i < mine.Length; i++)
        {
            var (my, their) = ((SourceTypeParameterSymbol)mine[i], theirs[i]);
            if (my.Name != their.Name || !SameConstraints(my, their, map))
            {
                return (my.Syntax, $"its type parameters are {TypeParameterListText(written)}");
            }
        }
        return null;
    }

    private static bool SameConstraints(TypeParameterSymbol mine, TypeParameterSymbol theirs, Func<TypeSymbol, TypeSymbol> map) =>
        ConstraintWords(mine).SequenceEqual(ConstraintWords(theirs))
        && mine.ConstraintTypes.Length == theirs.ConstraintTypes.Length
        && theirs.ConstraintTypes.Select(map).All(t => mine.ConstraintTypes.Contains(t));

    /// <summary>The constraints that aren't types, in the order they are written: <c>class</c>, <c>struct</c>, <c>unmanaged</c>, <c>notnull</c>; <c>new()</c>.</summary>
    private static IEnumerable<string> ConstraintWords(TypeParameterSymbol parameter)
    {
        if (parameter.HasUnmanagedTypeConstraint)
        {
            yield return "unmanaged";
        }
        else if (parameter.HasValueTypeConstraint)
        {
            yield return "struct";
        }
        else if (parameter.HasReferenceTypeConstraint)
        {
            yield return "class";
        }
        else if (parameter.HasNotNullConstraint)
        {
            yield return "notnull";
        }
        if (parameter.HasConstructorConstraint)
        {
            yield return "new()";
        }
    }

    /// <summary><c>&lt;T: class and IPoolable, U&gt;</c> as Nyxel writes it, or nothing for a function that isn't generic.</summary>
    internal static string TypeParameterListText(MethodSymbol method)
    {
        if (method.TypeParameters.IsEmpty)
        {
            return "";
        }
        return $"<{string.Join(", ", method.TypeParameters.Select(Text))}>";

        static string Text(TypeParameterSymbol parameter)
        {
            var words = ConstraintWords(parameter).ToList();
            var constraints = words.Where(w => w != "new()")
                .Concat(parameter.ConstraintTypes.Select(SymbolDisplay.FormatType))
                .Concat(words.Where(w => w == "new()"))
                .ToList();
            return constraints.Count == 0 ? parameter.Name : $"{parameter.Name}: {string.Join(" and ", constraints)}";
        }
    }
}
