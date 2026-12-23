using System.Globalization;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// Inheritance and interfaces (ADR-0008, ADR-0015, ADR-0029, ADR-0052): the base list in pass 3, the modifiers that
/// say how a member is inherited in pass 4, and once every member is declared, what each <c>override</c> overrides,
/// that no member takes a name a base type uses, and that abstract members and interfaces are implemented.
/// </summary>
internal sealed partial class Declarer
{
    /// <summary>The types after each type's colon, with where they are written.</summary>
    private readonly Dictionary<SourceNamedTypeSymbol, List<(NamedTypeSymbol Type, TypeSyntax Syntax)>> _baseTypeSyntax = new(ReferenceEqualityComparer.Instance);

    // Pass 3: the base list -----------------------------------------------------------------------------------

    /// <summary>
    /// <c>public</c> on every type; <c>abstract</c> and <c>sealed</c> on a class. A type is visible in its assembly
    /// unless it is <c>public</c> (ADR-0008); <c>private</c> was reported by the parser.
    /// </summary>
    private void CheckTypeModifiers(SourceNamedTypeSymbol type)
    {
        var syntax = type.Syntax;
        var what = syntax switch
        {
            EnumDeclarationSyntax => "an enum",
            { Kind: SyntaxKind.StructDeclaration } => "a struct",
            { Kind: SyntaxKind.InterfaceDeclaration } => "an interface",
            _ => "a class",
        };
        foreach (var modifier in syntax.Modifiers)
        {
            var reason = (modifier.Kind, what) switch
            {
                (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword, _) => null,
                (SyntaxKind.StaticKeyword, _) => null,
                (SyntaxKind.AbstractKeyword or SyntaxKind.SealedKeyword, "a class") => null,
                (SyntaxKind.AbstractKeyword, "an interface") => "an interface is abstract already",
                (SyntaxKind.SealedKeyword, "an interface") => "an interface is there to be implemented",
                (SyntaxKind.AbstractKeyword, _) => $"{what} can't be derived from",
                (SyntaxKind.SealedKeyword, _) => $"{what} can't be derived from anyway",
                (SyntaxKind.ProtectedKeyword, _) => "a type is visible in its assembly, or everywhere with 'public'",
                _ => $"'{modifier.Text}' is for functions and properties",
            };
            if (modifier.Kind == SyntaxKind.StaticKeyword)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, type.SyntaxTree, modifier, $"A 'static' {what[(what.IndexOf(' ') + 1)..]}");
            }
            else if (reason is not null)
            {
                context.Report(DiagnosticDescriptors.ModifierNotAllowed, type.SyntaxTree, modifier, modifier.Text, reason);
            }
        }
        if (type.Syntax.Kind == SyntaxKind.ClassDeclaration && syntax.Modifiers.Any(m => m.Kind == SyntaxKind.AbstractKeyword)
            && syntax.Modifiers.FirstOrDefault(m => m.Kind == SyntaxKind.SealedKeyword) is { } sealedKeyword)
        {
            context.Report(DiagnosticDescriptors.ModifierNotAllowed, type.SyntaxTree, sealedKeyword, "sealed", "an abstract class is there to be derived from");
        }
    }

    /// <summary>
    /// The types after the colon: a class's base class first, then interfaces; a struct's, an interface's and a
    /// <c>struct enum</c>'s or <c>class enum</c>'s only interfaces (ADR-0008, ADR-0029). A struct's base type is
    /// <c>ValueType</c>, as in .NET; an interface has none.
    /// </summary>
    private void DeclareBaseList(SourceNamedTypeSymbol type)
    {
        var tree = type.SyntaxTree;
        var scope = context.Scopes[tree].ForMember(type, null);
        var isClass = type.TypeKind == TypeKind.Class && !type.IsDataEnum;
        NamedTypeSymbol? baseClass = null;
        var interfaces = new List<NamedTypeSymbol>();
        var written = new List<(NamedTypeSymbol, TypeSyntax)>();
        var types = type.BaseList?.Types ?? SeparatedSyntaxList<TypeSyntax>.Empty;
        for (var i = 0; i < types.Count; i++)
        {
            var syntax = types[i];
            if (type.IsDataEnum && syntax is PredefinedTypeSyntax { Keyword.Kind: var keyword } && SyntaxFacts.IsIntegerType(keyword))
            {
                continue;   // an underlying type, which the parser reported (NYX1229)
            }
            var bound = scope.BindType(syntax);
            if (bound.IsError)
            {
                continue;
            }
            var text = SymbolDisplay.FormatType(bound);
            if (bound is not NamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Interface or TypeKind.Struct or TypeKind.Enum or TypeKind.Delegate } named)
            {
                Report(syntax, text, isClass ? "only a class and interfaces can" : "only interfaces can");
                continue;
            }
            if (named.TypeKind == TypeKind.Interface)
            {
                if (interfaces.Contains(named))
                {
                    context.Report(DiagnosticDescriptors.DuplicateBaseType, tree, syntax, text);
                    continue;
                }
                interfaces.Add(named);
                written.Add((named, syntax));
                CheckVisible(syntax, named);
                continue;
            }
            var reason = !isClass ? (type.TypeKind == TypeKind.Interface ? "an interface only inherits interfaces"
                    : type.IsDataEnum ? "an enum only implements interfaces"
                    : "a struct only implements interfaces")
                : baseClass is not null ? "a class has one base class"
                : i > 0 ? "the base class goes first, before the interfaces"
                : named.TypeKind != TypeKind.Class || named is SourceNamedTypeSymbol { IsDataEnum: true }
                    ? $"it is {(named.TypeKind == TypeKind.Delegate ? "a function type" : named.IsDeclaredEnumLike() ? "an enum" : "a struct")}, which can't be derived from"
                : named.IsStatic ? "it is a static class, which can't be derived from"
                : named.IsSealed ? "it is sealed"
                : named.SpecialType is SpecialType.System_Enum or SpecialType.System_ValueType or SpecialType.System_Delegate
                    or SpecialType.System_MulticastDelegate or SpecialType.System_Array ? "only .NET itself derives from it"
                : null;
            if (reason is not null)
            {
                Report(syntax, text, reason);
                continue;
            }
            baseClass = named;
            written.Add((named, syntax));
            CheckVisible(syntax, named);
        }
        type.DeclaredBaseType = type.TypeKind switch
        {
            TypeKind.Interface => null,
            TypeKind.Struct => context.GetSpecialType(SpecialType.System_ValueType),
            _ => baseClass ?? context.GetSpecialType(SpecialType.System_Object),
        };
        type.DeclaredInterfaces = [.. interfaces];
        _baseTypeSyntax[type] = written;

        void Report(TypeSyntax syntax, string text, string reason) =>
            context.Report(DiagnosticDescriptors.BaseTypeNotAllowed, tree, syntax, text, type.Name, reason);

        // A public type's base types are public too, or other assemblies couldn't use it (C#'s CS0060, CS0061).
        void CheckVisible(TypeSyntax syntax, NamedTypeSymbol baseType)
        {
            if (type.Accessibility == Accessibility.Public && !IsVisibleEverywhere(baseType))
            {
                Report(syntax, SymbolDisplay.FormatType(baseType),
                    $"it is visible only in this assembly; write 'public' on it, or leave 'public' off '{type.Name}'");
            }
        }
    }

    private static bool IsVisibleEverywhere(TypeSymbol type) => type switch
    {
        NamedTypeSymbol named => named.Accessibility == Accessibility.Public
            && (named.ContainingType is null || IsVisibleEverywhere(named.ContainingType))
            && named.TypeArguments.All(IsVisibleEverywhere),
        ArrayTypeSymbol array => IsVisibleEverywhere(array.ElementType),
        NullableTypeSymbol nullable => IsVisibleEverywhere(nullable.UnderlyingType),
        _ => true,
    };

    /// <summary>
    /// A class that would derive from itself, through other classes, or an interface that would inherit itself (C#'s
    /// CS0146, CS0529): reported once, at the type whose colon closes the circle, which then inherits nothing there.
    /// Everything after this pass walks the base types, so they must end.
    /// </summary>
    private void BreakInheritanceCycles()
    {
        foreach (var type in _types)
        {
            var path = new List<SourceNamedTypeSymbol> { type };
            for (var current = type.BaseType as SourceNamedTypeSymbol; current is not null; current = current.BaseType as SourceNamedTypeSymbol)
            {
                if (ReferenceEquals(current, type))
                {
                    ReportCycle(type, type.BaseType!, string.Join(" : ", path.Select(t => t.Name).Append(type.Name)));
                    type.DeclaredBaseType = context.GetSpecialType(SpecialType.System_Object);
                    break;
                }
                if (path.Contains(current))
                {
                    break;   // a circle without this type, broken at one of its own
                }
                path.Add(current);
            }
            foreach (var direct in type.Interfaces.OfType<SourceNamedTypeSymbol>().ToList())
            {
                if (InheritsInterface(direct, type, []))
                {
                    ReportCycle(type, direct, $"'{direct.Name}' inherits '{type.Name}'");
                    type.DeclaredInterfaces = type.DeclaredInterfaces.Remove(direct);
                }
            }
        }

        static bool InheritsInterface(SourceNamedTypeSymbol from, SourceNamedTypeSymbol target, HashSet<SourceNamedTypeSymbol> visited) =>
            ReferenceEquals(from, target)
            || (visited.Add(from) && from.Interfaces.OfType<SourceNamedTypeSymbol>().Any(i => InheritsInterface(i, target, visited)));

        void ReportCycle(SourceNamedTypeSymbol type, NamedTypeSymbol through, string path)
        {
            var syntax = _baseTypeSyntax[type].First(b => ReferenceEquals(b.Type, through)).Syntax;
            context.Report(DiagnosticDescriptors.InheritanceCycle, type.SyntaxTree, syntax, type.Name, path);
        }
    }

    // Pass 4: modifiers and bodies ----------------------------------------------------------------------------

    /// <summary>
    /// What a member's modifiers may say about inheritance, as in C# (ADR-0008, ADR-0052). An interface's members are
    /// public and have no bodies, so they take no modifiers; <c>static</c> ones aren't supported yet.
    /// </summary>
    private void CheckMemberModifiers(SourceNamedTypeSymbol type, MemberDeclarationSyntax member)
    {
        var tree = type.SyntaxTree;
        var modifiers = member.Modifiers;
        bool Has(SyntaxKind kind) => modifiers.Any(m => m.Kind == kind);
        if (type.TypeKind == TypeKind.Interface)
        {
            foreach (var modifier in modifiers)
            {
                if (modifier.Kind == SyntaxKind.StaticKeyword)
                {
                    context.Report(DiagnosticDescriptors.NotSupportedYet, tree, modifier, "A 'static' member in an interface");
                    continue;
                }
                var reason = modifier.Kind is SyntaxKind.PublicKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.PrivateKeyword
                    ? "the members of an interface are public; leave the visibility out"
                    : "the members of an interface have no bodies; the types that implement it give them one";
                context.Report(DiagnosticDescriptors.ModifierNotAllowed, tree, modifier, modifier.Text, reason);
            }
            return;
        }
        var overridable = member is FunctionDeclarationSyntax or PropertyDeclarationSyntax;
        foreach (var modifier in modifiers.Where(m => m.Kind is SyntaxKind.VirtualKeyword or SyntaxKind.AbstractKeyword
            or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword))
        {
            var reason = !overridable ? (member is InitDeclarationSyntax ? "an init isn't inherited" : "only functions and properties are inherited this way")
                : Has(SyntaxKind.StaticKeyword) ? "a static member isn't inherited this way"
                : type.TypeKind == TypeKind.Struct && modifier.Kind != SyntaxKind.OverrideKeyword ? "a struct can't be derived from"
                : modifier.Kind is SyntaxKind.VirtualKeyword && type.IsSealed ? $"'{type.Name}' is sealed, so nothing derives from it"
                : modifier.Kind is SyntaxKind.VirtualKeyword && Has(SyntaxKind.AbstractKeyword) ? "an abstract member is virtual already"
                : modifier.Kind is SyntaxKind.VirtualKeyword && Has(SyntaxKind.OverrideKeyword) ? "an override is virtual already"
                : modifier.Kind is SyntaxKind.SealedKeyword && !Has(SyntaxKind.OverrideKeyword) ? "'sealed' goes with 'override', to stop types further down overriding it again"
                : modifier.Kind is SyntaxKind.SealedKeyword && Has(SyntaxKind.AbstractKeyword) ? "an abstract member is there to be overridden"
                : null;
            if (reason is not null)
            {
                context.Report(DiagnosticDescriptors.ModifierNotAllowed, tree, modifier, modifier.Text, reason);
            }
        }
        if (!overridable || Has(SyntaxKind.StaticKeyword) || type.TypeKind != TypeKind.Class)
        {
            return;
        }
        if (modifiers.FirstOrDefault(m => m.Kind is SyntaxKind.VirtualKeyword or SyntaxKind.AbstractKeyword) is { } virtualKeyword
            && !Has(SyntaxKind.PublicKeyword) && !Has(SyntaxKind.ProtectedKeyword))
        {
            context.Report(DiagnosticDescriptors.VirtualMemberPrivate, tree, virtualKeyword, virtualKeyword.Text);
        }
        if (modifiers.FirstOrDefault(m => m.Kind == SyntaxKind.AbstractKeyword) is { } abstractKeyword && !type.IsAbstract)
        {
            var name = member switch
            {
                FunctionDeclarationSyntax function => function.Identifier.Text,
                PropertyDeclarationSyntax property => property.Identifier.Text,
                _ => "",
            };
            context.Report(DiagnosticDescriptors.AbstractInConcreteClass, tree, abstractKeyword, name, type.Name);
        }
    }

    /// <summary>A function has a body unless it is abstract, which it is in an interface (ADR-0052).</summary>
    private void CheckBody(SourceNamedTypeSymbol type, SourceMethodSymbol method)
    {
        var tree = type.SyntaxTree;
        if (method.IsAbstract && method.HasBody)
        {
            if (type.TypeKind == TypeKind.Interface)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, tree, method.NameLocation, "A function with a body in an interface (C#'s default implementation)");
            }
            else
            {
                context.Report(DiagnosticDescriptors.AbstractHasBody, tree, method.NameLocation, method.Name, "body", type.Name);
            }
        }
        else if (!method.IsAbstract && !method.HasBody && type.TypeKind != TypeKind.Interface)
        {
            context.Report(DiagnosticDescriptors.MemberNeedsBody, tree, method.NameLocation, method.Name);
        }
    }

    /// <summary>An abstract property, or one in an interface, has accessors without bodies and no initial value.</summary>
    private void CheckAbstractProperty(SourceNamedTypeSymbol type, SourcePropertySymbol property, bool hasBodies)
    {
        var tree = type.SyntaxTree;
        var isInterface = type.TypeKind == TypeKind.Interface;
        if (hasBodies)
        {
            if (isInterface)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, tree, property.Syntax.Identifier, "A property with a body in an interface (C#'s default implementation)");
            }
            else
            {
                context.Report(DiagnosticDescriptors.AbstractHasBody, tree, property.Syntax.Identifier, property.Name, "body", type.Name);
            }
        }
        if (property.Syntax.Initializer is { } initializer)
        {
            if (isInterface)
            {
                context.Report(DiagnosticDescriptors.InterfaceMemberKind, tree, initializer, "a property with an initial value");
            }
            else
            {
                context.Report(DiagnosticDescriptors.AbstractHasBody, tree, initializer, property.Name, "initial value", type.Name);
            }
        }
    }

    // After pass 4: overrides, names, abstract members, interfaces -----------------------------------------------

    /// <summary>
    /// Types are checked base types first, so that what a base type's members override is known when a derived type
    /// asks whether an abstract member was overridden on the way down.
    /// </summary>
    private void CheckInheritance()
    {
        var depths = new Dictionary<SourceNamedTypeSymbol, int>(ReferenceEqualityComparer.Instance);
        foreach (var type in _types.Where(t => t.TypeKind != TypeKind.Enum).OrderBy(t => Depth(t, depths)))
        {
            var overridden = new HashSet<MethodSymbol>(ReferenceEqualityComparer.Instance);
            foreach (var member in type.GetMembers())
            {
                switch (member)
                {
                    case SourceMethodSymbol { MethodKind: MethodKind.Ordinary, IsOverride: true } method:
                        ResolveOverride(type, method);
                        // Overrides may share a name only to override different overloads (ADR-0011).
                        if (method.OverriddenMethod is { } target && !overridden.Add(target))
                        {
                            context.Report(DiagnosticDescriptors.DuplicateMemberName, type.SyntaxTree, method.NameLocation, method.Name, type.Name);
                        }
                        break;
                    case SourcePropertySymbol { IsOverride: true } property:
                        ResolveOverride(type, property);
                        break;
                }
            }
            if (type.TypeKind != TypeKind.Interface)
            {
                CheckInterfacesImplemented(type);
            }
            foreach (var member in type.GetMembers())
            {
                if (member is not (SourceMethodSymbol { IsOverride: true } or SourcePropertySymbol { IsOverride: true } or SourceMethodSymbol { MethodKind: not MethodKind.Ordinary, IsNamedInit: false })
                    && !_implementations.ContainsKey(member))
                {
                    CheckNameAgainstBaseTypes(type, member);
                }
            }
            if (type.TypeKind == TypeKind.Class && !type.IsAbstract && !type.IsDataEnum)
            {
                CheckAbstractMembersOverridden(type);
            }
        }
        // Once every type has said what implements its interfaces: a base class's function may be one of them.
        foreach (var type in _types)
        {
            CheckEscapedNames(type);
        }

        static int Depth(TypeSymbol? type, Dictionary<SourceNamedTypeSymbol, int> depths)
        {
            if (type is not SourceNamedTypeSymbol source)
            {
                return 0;
            }
            if (!depths.TryGetValue(source, out var depth))
            {
                depth = 1 + source.Interfaces.Select(i => Depth(i, depths)).Append(Depth(source.BaseType, depths)).Max();
                depths[source] = depth;
            }
            return depth;
        }
    }

    /// <summary>The interface members each function or property implements, for the default values checked after binding.</summary>
    private readonly Dictionary<Symbol, List<Symbol>> _implementations = new(ReferenceEqualityComparer.Instance);

    /// <summary>A base type's member that a derived type sees: public or protected (ADR-0015).</summary>
    private static bool IsInherited(Symbol member) => member.Accessibility is Accessibility.Public or Accessibility.Protected;

    private static bool IsOverridable(Symbol member) => member switch
    {
        MethodSymbol method => (method.IsVirtual || method.IsAbstract || method.IsOverride) && !method.IsSealed && !method.IsStatic,
        PropertySymbol property => (property.IsVirtual || property.IsAbstract || property.IsOverride) && !property.IsSealed && !property.IsStatic,
        _ => false,
    };

    /// <summary>
    /// The base type's function an <c>override</c> overrides: the nearest one up the base types with the same
    /// parameter types, as in C#. It must be overridable, and the override is written as it is (ADR-0052): the same
    /// parameter names and types, a return type that may drop the outermost <c>?</c>, the same visibility (ADR-0015).
    /// The default values are compared once they are bound (<see cref="CheckDefaultValues"/>).
    /// </summary>
    private void ResolveOverride(SourceNamedTypeSymbol type, SourceMethodSymbol method)
    {
        var tree = type.SyntaxTree;
        var candidates = new List<MethodSymbol>();
        Symbol? other = null;
        MethodSymbol? match = null;
        for (var baseType = type.BaseType; baseType is not null && match is null; baseType = baseType.BaseType)
        {
            foreach (var member in baseType.GetMembers(method.Name).Where(IsInherited))
            {
                if (member is MethodSymbol { MethodKind: MethodKind.Ordinary } candidate)
                {
                    candidates.Add(candidate);
                    if (match is null && SameParameterTypes(candidate, method))
                    {
                        match = candidate;
                    }
                }
                else
                {
                    other ??= member;
                }
            }
        }
        if (match is null)
        {
            if (candidates.Count == 1)
            {
                context.Report(DiagnosticDescriptors.OverrideSignature, tree, method.NameLocation, QualifiedName(candidates[0]),
                    $"its parameters are ({string.Join(", ", candidates[0].Parameters.Select(p => SymbolDisplay.FormatType(p.Type)))})", Declaration(candidates[0], "override"));
            }
            else if (candidates.Count == 0 && other is not null)
            {
                context.Report(DiagnosticDescriptors.CannotOverride, tree, method.NameLocation, SymbolDisplay.Format(other), $"it is {MemberKind(other)}, not a function");
            }
            else
            {
                var parameters = candidates.Count > 1 ? $" with the parameters ({string.Join(", ", method.Parameters.Select(p => SymbolDisplay.FormatType(p.Type)))})" : "";
                context.Report(DiagnosticDescriptors.NothingToOverride, tree, method.NameLocation, type.Name, method.Name, parameters);
            }
            return;
        }
        method.DeclaredOverriddenMethod = match.OriginalDefinition;
        if (!IsOverridable(match))
        {
            context.Report(DiagnosticDescriptors.CannotOverride, tree, method.NameLocation, SymbolDisplay.Format(match),
                match.IsSealed ? "it is 'sealed'" : match.IsStatic ? "it is static" : "it isn't 'virtual' or 'abstract'");
            return;
        }
        if (SignatureProblem(method, match) is { } problem)
        {
            context.Report(DiagnosticDescriptors.OverrideSignature, tree, problem.Location, QualifiedName(match), problem.Reason, Declaration(match, "override"));
            return;
        }
        if (method.Accessibility != match.Accessibility)
        {
            ReportVisibility(type, method.NameLocation, method.Name, match);
        }
    }

    /// <summary>
    /// A property's <c>override</c>: the nearest property of the name up the base types, overridable, of the same type
    /// (or dropping the outermost <c>?</c> when the override has no <c>set</c>, ADR-0052), with the accessors it
    /// declares and their visibility.
    /// </summary>
    private void ResolveOverride(SourceNamedTypeSymbol type, SourcePropertySymbol property)
    {
        var tree = type.SyntaxTree;
        Symbol? found = null;
        for (var baseType = type.BaseType; baseType is not null && found is null; baseType = baseType.BaseType)
        {
            found = baseType.GetMembers(property.Name).FirstOrDefault(IsInherited);
        }
        if (found is not PropertySymbol { IsIndexer: false } match)
        {
            if (found is null)
            {
                context.Report(DiagnosticDescriptors.NothingToOverride, tree, property.Syntax.Identifier, type.Name, property.Name, "");
            }
            else
            {
                context.Report(DiagnosticDescriptors.CannotOverride, tree, property.Syntax.Identifier, SymbolDisplay.Format(found), $"it is {MemberKind(found)}, not a property");
            }
            return;
        }
        property.DeclaredOverriddenProperty = match.OriginalDefinition;
        if (!IsOverridable(match))
        {
            context.Report(DiagnosticDescriptors.CannotOverride, tree, property.Syntax.Identifier, SymbolDisplay.Format(match),
                match.IsSealed ? "it is 'sealed'" : match.IsStatic ? "it is static" : "it isn't 'virtual' or 'abstract'");
            return;
        }
        var reason = !TypeFits(match.Type, property.Type, mayDropNullable: property.Setter is null) ? $"its type is '{SymbolDisplay.FormatType(match.Type)}'"
            : property.Getter is not null && !match.HasGetter ? "it has no 'get' to override"
            : property.Setter is not null && !match.HasSetter ? "it has no 'set' to override"
            : property.Getter is { } getter && getter.Accessibility != property.Accessibility && getter.Accessibility != match.GetterAccessibility
                ? $"its 'get' is {Visibility(match.GetterAccessibility)}"
            : property.Setter is { } setter && setter.Accessibility != property.Accessibility && setter.Accessibility != match.SetterAccessibility
                ? $"its 'set' is {Visibility(match.SetterAccessibility)}"
            : null;
        if (reason is not null)
        {
            context.Report(DiagnosticDescriptors.OverrideSignature, tree, property.Syntax.Identifier, SymbolDisplay.Format(match), reason, PropertyDeclaration(match, "override"));
            return;
        }
        if (property.Accessibility != match.Accessibility)
        {
            ReportVisibility(type, property.Syntax.Identifier, property.Name, match);
        }
    }

    private void ReportVisibility(SourceNamedTypeSymbol type, SyntaxNode location, string name, Symbol overridden) =>
        context.Report(DiagnosticDescriptors.OverrideVisibility, type.SyntaxTree, location, name, Visibility(overridden.Accessibility),
            SymbolDisplay.FormatType(ContainingTypeOf(overridden)));

    private static string Visibility(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => "public",
        Accessibility.Protected => "protected",
        _ => "private",
    };

    /// <summary>
    /// The same parameter types as .NET sees them (<c>string</c> and <c>string?</c> are one) and the same <c>ref</c>
    /// kinds; for generic functions, the same number of type parameters, compared by position (<c>Pick&lt;T&gt;(x: T)</c>
    /// and <c>Pick&lt;U&gt;(x: U)</c> are one).
    /// </summary>
    internal static bool SameParameterTypes(MethodSymbol a, MethodSymbol b)
    {
        if (a.Parameters.Length != b.Parameters.Length || a.TypeParameters.Length != b.TypeParameters.Length)
        {
            return false;
        }
        var map = TypeParametersOf(a, b);
        return a.Parameters.Zip(b.Parameters).All(p => p.First.RefKind == p.Second.RefKind && Conversions.IsSameRuntimeType(p.First.Type, map(p.Second.Type)));
    }

    /// <summary>
    /// Where a function written to override or implement <paramref name="written"/> differs from it, and how (ADR-0052,
    /// ADR-0053): the type parameters with their names and constraints; the parameter types exactly, <c>?</c>
    /// included; their names; the return type, which may drop the outermost <c>?</c> of a reference type. Null when
    /// they agree.
    /// </summary>
    private static (SyntaxNode Location, string Reason)? SignatureProblem(SourceMethodSymbol method, MethodSymbol written)
    {
        if (TypeParameterProblem(method, written) is { } typeParameters)
        {
            return typeParameters;
        }
        var map = TypeParametersOf(method, written);
        if (method.Parameters.Length != written.Parameters.Length)
        {
            return (method.NameLocation, $"it has {Count(written.Parameters.Length, "parameter")}");
        }
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var (mine, theirs) = ((SourceParameterSymbol)method.Parameters[i], written.Parameters[i]);
            if (mine.RefKind != theirs.RefKind || !ReferenceEquals(mine.Type, map(theirs.Type)))
            {
                return (((ParameterSyntax)mine.Syntax).Type ?? (SyntaxNode)mine.Identifier, $"the type of '{theirs.Name}' is '{SymbolDisplay.FormatType(theirs.Type)}'");
            }
            if (mine.Name != theirs.Name)
            {
                return (mine.Identifier, $"the parameter is named '{SyntaxFacts.EscapeName(theirs.Name)}'");
            }
        }
        if (!TypeFits(map(written.ReturnType), method.ReturnType, mayDropNullable: true))
        {
            var location = (method.Syntax as FunctionDeclarationSyntax)?.ReturnType?.Type ?? (SyntaxNode)method.NameLocation;
            return (location, written.ReturnsVoid ? "it returns nothing" : $"it returns '{SymbolDisplay.FormatType(written.ReturnType)}'");
        }
        return null;
    }

    /// <summary>The same type, or the type without the outermost <c>?</c> of a reference type where that may be dropped (ADR-0052).</summary>
    private static bool TypeFits(TypeSymbol written, TypeSymbol mine, bool mayDropNullable) =>
        ReferenceEquals(written, mine) || written.IsError || mine.IsError
        || (mayDropNullable && written is NullableTypeSymbol { IsReferenceType: true } nullable && ReferenceEquals(nullable.UnderlyingType, mine));

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    /// <summary>
    /// A member that takes a name a base type's member has (ADR-0052 decision 3): Nyxel neither hides nor overloads
    /// them. An overridable function or property of the same kind is a missing <c>override</c>. A function that
    /// implements an interface member keeps the interface's name (<c>IEquatable&lt;T&gt;.Equals</c> beside
    /// <c>object.Equals</c>), as ADR-0011 allows.
    /// </summary>
    private void CheckNameAgainstBaseTypes(SourceNamedTypeSymbol type, Symbol member)
    {
        var baseTypes = type.TypeKind == TypeKind.Interface
            ? type.AllInterfaces()
            : BaseTypesOf(type);
        foreach (var baseType in baseTypes)
        {
            // Named inits aren't inherited (ADR-0027): each class may have its own by a name its base type's has.
            var isNamedInit = member is MethodSymbol { IsNamedInit: true };
            var inherited = baseType.GetMembers(member.Name)
                .Where(m => IsInherited(m) && m is not NamedTypeSymbol && !(isNamedInit && m is MethodSymbol { IsNamedInit: true })).ToList();
            if (inherited.Count == 0)
            {
                continue;
            }
            var location = NameLocation(member);
            var overridable = inherited.FirstOrDefault(m => IsOverridable(m) && m.Kind == member.Kind && !IsStaticMember(member));
            if (overridable is not null && type.TypeKind != TypeKind.Interface)
            {
                var header = overridable is MethodSymbol method ? $"{Visibility(method.Accessibility)} override func {method.Name}" : $"{Visibility(overridable.Accessibility)} override property {overridable.Name}";
                context.Report(DiagnosticDescriptors.MissingOverride, type.SyntaxTree, location, member.Name, SymbolDisplay.FormatType(baseType), header);
            }
            else
            {
                context.Report(DiagnosticDescriptors.SameNameAsBaseMember, type.SyntaxTree, location, member.Name, SymbolDisplay.FormatType(baseType));
            }
            return;
        }
    }

    /// <summary>
    /// A function or property, and the parameters of a function, are named with <c>@</c> only when they override or
    /// implement something that is named so (ADR-0058). An override's names were compared with the base type's; the same
    /// goes for an implementation, also for one that doesn't fit its interface and was reported.
    /// </summary>
    private void CheckEscapedNames(SourceNamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            IEnumerable<SyntaxNode> names = member switch
            {
                SourceMethodSymbol { MethodKind: MethodKind.Ordinary, IsOverride: false } method =>
                    method.Parameters.Cast<SourceParameterSymbol>().Select(p => p.Identifier).Prepend(method.NameLocation),
                SourcePropertySymbol { IsOverride: false } property => [property.Syntax.Identifier],
                _ => [],
            };
            var escaped = names.OfType<SyntaxToken>().Where(n => n.IsEscaped && SyntaxFacts.NeedsEscape(n.Text)).ToList();
            if (escaped.Count == 0 || _implementations.ContainsKey(member) || type.AllInterfaces().Any(i => !i.GetMembers(member.Name).IsEmpty))
            {
                continue;
            }
            foreach (var name in escaped)
            {
                context.Report(DiagnosticDescriptors.EscapedNameNotInherited, type.SyntaxTree, name, name.Text, member.Name);
            }
        }
    }

    private static IEnumerable<NamedTypeSymbol> BaseTypesOf(NamedTypeSymbol type)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            yield return baseType;
        }
    }

    private static bool IsStaticMember(Symbol member) => member switch
    {
        MethodSymbol method => method.IsStatic,
        PropertySymbol property => property.IsStatic,
        FieldSymbol field => field.IsStatic,
        _ => false,
    };

    private static SyntaxNode NameLocation(Symbol member) => member switch
    {
        SourceMethodSymbol method => method.NameLocation,
        SourcePropertySymbol property => property.Syntax.Identifier,
        SourceFieldSymbol field => field.Syntax.Identifier,
        SourceEnumCaseSymbol @case => @case.Syntax.Identifier,
        _ => throw new ArgumentException($"Not a member declared in Nyxel: {member}.", nameof(member)),
    };

    /// <summary>
    /// A class that isn't abstract overrides every abstract member of its base types, there or on the way down (C#'s
    /// CS0534).
    /// </summary>
    private void CheckAbstractMembersOverridden(SourceNamedTypeSymbol type)
    {
        var missing = new List<string>();
        foreach (var baseType in BaseTypesOf(type).Where(t => t.IsAbstract))
        {
            foreach (var member in baseType.GetMembers())
            {
                var isAbstract = member is MethodSymbol { MethodKind: MethodKind.Ordinary, IsAbstract: true, IsStatic: false }
                    or PropertySymbol { IsAbstract: true, IsStatic: false };
                if (isAbstract && !OverriddenBelow(type, baseType, member) && type.GetMembers(member.Name).IsEmpty)
                {
                    missing.Add(member is MethodSymbol method ? $"'{Declaration(method, "override")}'" : PropertyText((PropertySymbol)member, "override"));
                }
            }
        }
        if (missing.Count > 0)
        {
            context.Report(DiagnosticDescriptors.AbstractNotImplemented, type.SyntaxTree, type.Identifier, type.Name, string.Join(", ", missing));
        }
    }

    /// <summary>Whether a type from <paramref name="type"/> down to (not including) <paramref name="owner"/> overrides the member.</summary>
    private static bool OverriddenBelow(NamedTypeSymbol type, NamedTypeSymbol owner, Symbol member)
    {
        var definition = OriginalDefinitionOf(member);
        for (NamedTypeSymbol? current = type; current is not null && !ReferenceEquals(current.OriginalDefinition, owner.OriginalDefinition); current = current.BaseType)
        {
            foreach (var candidate in current.GetMembers(member.Name))
            {
                for (var overridden = Overridden(OriginalDefinitionOf(candidate)); overridden is not null; overridden = Overridden(overridden))
                {
                    if (ReferenceEquals(overridden, definition))
                    {
                        return true;
                    }
                }
            }
        }
        return false;

        static Symbol? Overridden(Symbol symbol) => symbol switch
        {
            MethodSymbol method => method.OverriddenMethod,
            PropertySymbol property => property.OverriddenProperty,
            _ => null,
        };
    }

    private static Symbol OriginalDefinitionOf(Symbol member) => member switch
    {
        MethodSymbol method => method.OriginalDefinition,
        PropertySymbol property => property.OriginalDefinition,
        _ => member,
    };

    /// <summary>
    /// Every function and property of the interfaces a type declares has a public, instance implementation in the
    /// type or its base types, written as the interface writes it (ADR-0052): the same parameters, a return type that
    /// may drop the outermost <c>?</c>, and <c>var self</c> only where a Nyxel interface says <c>var self</c>.
    /// Interfaces the base class implements already were checked for it.
    /// </summary>
    private void CheckInterfacesImplemented(SourceNamedTypeSymbol type)
    {
        var tree = type.SyntaxTree;
        var inherited = type.BaseType?.AllInterfaces().ToHashSet(ReferenceEqualityComparer.Instance) ?? [];
        foreach (var @interface in type.AllInterfaces().Where(i => !inherited.Contains(i)))
        {
            var location = InterfaceLocation(type, @interface);
            if (UnsupportedMembers(@interface) is { } unsupported)
            {
                context.Report(DiagnosticDescriptors.NotSupportedYet, tree, location, $"Implementing {unsupported} ('{SymbolDisplay.FormatType(@interface)}')");
                continue;
            }
            var missing = new List<string>();
            foreach (var member in @interface.GetMembers())
            {
                switch (member)
                {
                    case MethodSymbol { MethodKind: MethodKind.Ordinary, IsAbstract: true, IsStatic: false } method:
                        if (!ImplementFunction(type, @interface, method))
                        {
                            missing.Add($"'{Declaration(method, null)}'");
                        }
                        break;
                    case PropertySymbol { IsAbstract: true, IsStatic: false, IsIndexer: false } property:
                        if (!ImplementProperty(type, @interface, property))
                        {
                            missing.Add(PropertyText(property, null));
                        }
                        break;
                    case PropertySymbol { IsAbstract: true, IsIndexer: true }:
                        context.Report(DiagnosticDescriptors.NotSupportedYet, tree, location, $"Implementing an indexer ('{SymbolDisplay.FormatType(@interface)}')");
                        break;
                }
            }
            if (missing.Count > 0)
            {
                context.Report(DiagnosticDescriptors.InterfaceNotImplemented, tree, location, type.Name, string.Join(", ", missing), SymbolDisplay.FormatType(@interface));
            }
        }
    }

    /// <summary>Where the interface is written after the colon, or the type's name when it comes from another interface.</summary>
    private SyntaxNode InterfaceLocation(SourceNamedTypeSymbol type, NamedTypeSymbol @interface) =>
        _baseTypeSyntax.TryGetValue(type, out var written) && written.FirstOrDefault(w => ReferenceEquals(w.Type, @interface)).Syntax is { } syntax
            ? syntax
            : type.Identifier;

    /// <summary>Members of a .NET interface Nyxel can't implement yet: events and static abstract members (ADR-0052).</summary>
    private static string? UnsupportedMembers(NamedTypeSymbol @interface)
    {
        if (@interface.OriginalDefinition is not MetadataNamedTypeSymbol metadata)
        {
            return null;
        }
        var members = metadata.RoslynSymbol.GetMembers();
        return members.Any(m => m is Microsoft.CodeAnalysis.IEventSymbol) ? "an interface with events"
            : members.Any(m => m.IsStatic && m.IsAbstract) ? "an interface with static abstract members"
            : null;
    }

    /// <summary>The function that implements an interface's: public and not static, its name the interface's, in the type or a base type.</summary>
    private bool ImplementFunction(SourceNamedTypeSymbol type, NamedTypeSymbol @interface, MethodSymbol wanted)
    {
        var tree = type.SyntaxTree;
        for (NamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            var candidates = current.GetMembers(wanted.Name).OfType<MethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary).ToList();
            if (candidates.Count == 0)
            {
                continue;
            }
            var method = candidates.FirstOrDefault(m => SameParameterTypes(m, wanted)) ?? candidates[0];
            if (method is not SourceMethodSymbol source)
            {
                // A .NET base class's method: C# checks it, as the base class is written in C#.
                return method.Accessibility == Accessibility.Public && !method.IsStatic && SameParameterTypes(method, wanted);
            }
            var interfaceMember = $"{SymbolDisplay.FormatType(@interface)}.{wanted.Name}";
            var problem = SignatureProblem(source, wanted);
            var reason = source.Accessibility != Accessibility.Public ? "it must be 'public'"
                : source.IsStatic ? "it has 'self'"
                : problem is not null ? $"it is written '{Declaration(wanted, null)}' ({problem.Value.Reason})"
                : source.HasVarSelf && wanted.OriginalDefinition is SourceMethodSymbol && !wanted.ChangesSelf
                    ? $"it can't change the value: the interface writes 'self', not 'var self' (ADR-0052)"
                : null;
            if (reason is not null)
            {
                // Reported where the function is when it is this type's own; a base type's is reported against it.
                if (ReferenceEquals(source.ContainingType, type))
                {
                    var location = source.Accessibility == Accessibility.Public && !source.IsStatic && problem is { } at ? at.Location : source.NameLocation;
                    context.Report(DiagnosticDescriptors.ImplementationMismatch, tree, location, source.Name, interfaceMember, reason);
                }
                else
                {
                    context.Report(DiagnosticDescriptors.ImplementationMismatch, tree, InterfaceLocation(type, @interface), SymbolDisplay.Format(source), interfaceMember, reason);
                }
                return true;
            }
            Implements(source, wanted);
            return true;
        }
        return false;
    }

    /// <summary>The property that implements an interface's: public, not static, of its type, with a public <c>get</c> and <c>set</c> where the interface has them.</summary>
    private bool ImplementProperty(SourceNamedTypeSymbol type, NamedTypeSymbol @interface, PropertySymbol wanted)
    {
        var tree = type.SyntaxTree;
        for (NamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers(wanted.Name).FirstOrDefault() is not { } found)
            {
                continue;
            }
            if (found is not PropertySymbol property)
            {
                return false;
            }
            if (property is not SourcePropertySymbol source)
            {
                return property.Accessibility == Accessibility.Public && !property.IsStatic;
            }
            var reason = source.Accessibility != Accessibility.Public ? "it must be 'public'"
                : source.IsStatic ? "it can't be static"
                : !TypeFits(wanted.Type, source.Type, mayDropNullable: !wanted.HasSetter) ? $"its type is '{SymbolDisplay.FormatType(wanted.Type)}'"
                : wanted.HasGetter && (source.Getter is null || source.GetterAccessibility != Accessibility.Public) ? "it needs a public 'get'"
                : wanted.HasSetter && (source.Setter is null || source.SetterAccessibility != Accessibility.Public) ? "it needs a public 'set'"
                : null;
            if (reason is not null)
            {
                var interfaceMember = $"{SymbolDisplay.FormatType(@interface)}.{wanted.Name}";
                var location = ReferenceEquals(source.ContainingType, type) ? source.Syntax.Identifier : InterfaceLocation(type, @interface);
                context.Report(DiagnosticDescriptors.ImplementationMismatch, tree, location, source.Name, interfaceMember, reason);
                return true;
            }
            Implements(source, wanted);
            return true;
        }
        return false;
    }

    private void Implements(Symbol implementation, Symbol interfaceMember)
    {
        if (!_implementations.TryGetValue(implementation, out var list))
        {
            _implementations[implementation] = list = [];
        }
        list.Add(interfaceMember);
    }

    // After pass 5: default values ----------------------------------------------------------------------------

    /// <summary>
    /// An override's default values are those of the function it overrides, and an implementation's those of the
    /// interface's function (ADR-0052 decision 1): the same parameters have one, with the same value. Checked once the
    /// values are bound, with the bodies.
    /// </summary>
    internal static void CheckDefaultValues(BinderContext context, DeclaredProgram declared, IReadOnlyDictionary<ParameterSymbol, BoundExpression> values)
    {
        foreach (var type in declared.Types)
        {
            foreach (var method in type.GetMembers().OfType<SourceMethodSymbol>())
            {
                var targets = new List<(MethodSymbol Written, bool IsOverride)>();
                if (method.OverriddenMethod is { } overridden && overridden.Parameters.Length == method.Parameters.Length)
                {
                    targets.Add((overridden, true));
                }
                if (declared.Implementations.TryGetValue(method, out var implemented))
                {
                    targets.AddRange(implemented.OfType<MethodSymbol>().Where(m => m.Parameters.Length == method.Parameters.Length).Select(m => (m, false)));
                }
                foreach (var (written, isOverride) in targets)
                {
                    for (var i = 0; i < method.Parameters.Length; i++)
                    {
                        var (mine, theirs) = ((SourceParameterSymbol)method.Parameters[i], written.Parameters[i]);
                        var (myValue, theirValue) = (DefaultOf(mine, values), DefaultOf(theirs, values));
                        if (Equals(myValue, theirValue))
                        {
                            continue;
                        }
                        var text = DefaultValueText(theirs);
                        var reason = ReferenceEquals(theirValue, NoDefault) ? $"'{theirs.Name}' has no default value"
                            : ReferenceEquals(myValue, NoDefault) ? $"'{theirs.Name}' has the default value '{text[3..]}'"
                            : $"the default value of '{theirs.Name}' is '{text[3..]}'";
                        var location = (mine.Syntax as ParameterSyntax)?.Default ?? (SyntaxNode)mine.Identifier;
                        if (isOverride)
                        {
                            context.Report(DiagnosticDescriptors.OverrideSignature, type.SyntaxTree, location, QualifiedName(written), reason, Declaration(written, "override"));
                        }
                        else
                        {
                            context.Report(DiagnosticDescriptors.ImplementationMismatch, type.SyntaxTree, location, method.Name, QualifiedName(written),
                                $"it is written '{Declaration(written, null)}' ({reason})");
                        }
                        break;
                    }
                }
            }
        }
    }

    /// <summary>Stands for a parameter without a default value.</summary>
    private static readonly object NoDefault = new();

    /// <summary>
    /// A parameter's default as a value to compare: the constant, or null for <c>null</c> and a struct's zeros
    /// (<c>new S()</c>), as .NET stores them; <see cref="NoDefault"/> without one.
    /// </summary>
    private static object? DefaultOf(ParameterSymbol parameter, IReadOnlyDictionary<ParameterSymbol, BoundExpression> values)
    {
        parameter = parameter.OriginalDefinition;
        if (parameter is not SourceParameterSymbol)
        {
            return parameter.HasDefaultValue ? parameter.DefaultValue : NoDefault;
        }
        if (!values.TryGetValue(parameter, out var value))
        {
            return NoDefault;
        }
        while (value is BoundConversion { ConversionKind: ConversionKind.ImplicitNullable or ConversionKind.Boxing or ConversionKind.ImplicitReference } conversion)
        {
            value = conversion.Operand;
        }
        return value switch
        {
            BoundConversion { ConversionKind: ConversionKind.NullLiteral } or BoundLiteral { Value: null } or BoundObjectCreation => null,
            _ => value.ConstantValue,
        };
    }

    // Texts -------------------------------------------------------------------------------------------------------

    private static string QualifiedName(Symbol member) => $"{SymbolDisplay.FormatType(ContainingTypeOf(member))}.{member.Name}";

    private static NamedTypeSymbol ContainingTypeOf(Symbol member) => member switch
    {
        MethodSymbol method => method.ContainingType,
        PropertySymbol property => property.ContainingType,
        FieldSymbol field => field.ContainingType,
        _ => throw new ArgumentException($"Not a member: {member}.", nameof(member)),
    };

    private static string MemberKind(Symbol member) => member switch
    {
        PropertySymbol => "a property",
        FieldSymbol => "a field",
        MethodSymbol => "a function",
        _ => "a type",
    };

    /// <summary>
    /// How a function that overrides or implements <paramref name="method"/> is written in Nyxel (ADR-0052):
    /// <c>public override func TakeDamage(self, amount: int, critical: bool = false)</c>.
    /// </summary>
    internal static string Declaration(MethodSymbol method, string? modifier)
    {
        var self = method.ChangesSelf ? "var self" : "self";
        var parameters = method.Parameters.Select(p => $"{SyntaxFacts.EscapeName(p.Name)}: {RefText(p.RefKind)}{SymbolDisplay.FormatType(p.Type)}{DefaultValueText(p)}").Prepend(self);
        var returns = method.ReturnsVoid ? "" : $" -> {SymbolDisplay.FormatType(method.ReturnType)}";
        return $"{Visibility(method.Accessibility)} {(modifier is null ? "" : modifier + " ")}func {SyntaxFacts.EscapeName(method.Name)}{TypeParameterListText(method)}({string.Join(", ", parameters)}){returns}";
    }

    /// <summary>
    /// <c>public override property HP: int { get }</c>. Accessors go on lines of their own, so with both a <c>get</c>
    /// and a <c>set</c> only the first line is written (<see cref="PropertyText"/> says the rest in words).
    /// </summary>
    internal static string PropertyDeclaration(PropertySymbol property, string? modifier)
    {
        var accessors = (property.HasGetter, property.HasSetter) switch
        {
            (true, false) => " { get }",
            (false, true) => " { set }",
            _ => "",
        };
        return $"{Visibility(property.Accessibility)} {(modifier is null ? "" : modifier + " ")}property {SyntaxFacts.EscapeName(property.Name)}: {SymbolDisplay.FormatType(property.Type)}{accessors}";
    }

    /// <summary>The quoted declaration, and for a property with both accessors <c>with 'get' and 'set'</c> after it.</summary>
    private static string PropertyText(PropertySymbol property, string? modifier) =>
        $"'{PropertyDeclaration(property, modifier)}'" + (property.HasGetter && property.HasSetter ? " with 'get' and 'set'" : "");

    private static string RefText(RefKind refKind) => refKind switch
    {
        RefKind.Ref => "ref ",
        RefKind.Out => "out ",
        RefKind.In => "in ",
        _ => "",
    };

    /// <summary><c> = false</c>: a Nyxel parameter's default as written, a .NET one's as a Nyxel literal.</summary>
    internal static string DefaultValueText(ParameterSymbol parameter)
    {
        parameter = parameter.OriginalDefinition;
        if (parameter is SourceParameterSymbol { Syntax: ParameterSyntax { Default: { } written } })
        {
            return $" = {written.Value}";
        }
        if (parameter is SourceParameterSymbol || !parameter.HasDefaultValue)
        {
            return "";
        }
        var type = parameter.Type.NonNullable;
        return " = " + parameter.DefaultValue switch
        {
            null when parameter.Type.IsNullable || parameter.Type.IsReferenceType => "null",
            null => $"new {SymbolDisplay.FormatType(type)}()",
            bool value => value ? "true" : "false",
            string text => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
            char character => $"'{character}'",
            var value when type.TypeKind == TypeKind.Enum =>
                type.GetMembers().OfType<FieldSymbol>().FirstOrDefault(f => f.IsConst && Equals(f.ConstantValue, value)) is { } field
                    ? $"{SymbolDisplay.FormatType(type)}.{field.Name}"
                    : $"{Convert.ToString(value, CultureInfo.InvariantCulture)} as {SymbolDisplay.FormatType(type)}",
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            var other => other.ToString() ?? "",
        };
    }
}

internal static class NamedTypeSymbolExtensions
{
    /// <summary>An enum of any kind: .NET's, or one of Nyxel's four (ADR-0024, ADR-0039).</summary>
    public static bool IsDeclaredEnumLike(this NamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Enum || type is SourceNamedTypeSymbol { IsDeclaredEnum: true };
}
