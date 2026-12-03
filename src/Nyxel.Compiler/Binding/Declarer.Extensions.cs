using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

// Nyxel's own extension blocks (ADR-0014, ADR-0031, ADR-0032, ADR-0054). A block is declared as a type: its type
// parameters in the first pass, their constraints and the extended type in the third, its functions and properties in
// the fourth, with 'self' of the extended type. Then the namespace's extensions of one type are checked together,
// as the C# class they go into, and each member gets the static method C# makes of it, which callers find as an
// extension (MethodBinder.Extensions.cs).
internal sealed partial class Declarer
{
    private void DeclareExtension(SyntaxTree tree, NamespaceSymbol ns, ExtensionDeclarationSyntax syntax)
    {
        var extension = new SourceNamedTypeSymbol(syntax, tree, ns);
        extension.DeclaredTypeParameters = DeclareTypeParameters(extension, syntax.TypeParameterList, tree, []);
        ns.AddExtension(extension);
        _extensions.Add(extension);
        context.SourceExtensions.Add(extension);
        foreach (var modifier in syntax.Modifiers.Where(m => m.Kind != SyntaxKind.PublicKeyword))
        {
            context.Report(DiagnosticDescriptors.ModifierNotAllowed, tree, modifier, modifier.Text,
                "an extension is visible in its assembly, or to other assemblies with 'public' (ADR-0054)");
        }
    }

    /// <summary>
    /// The type after <c>extension</c>, in the scope of the block's type parameters, and the C# class its members go
    /// into. A <c>public extension</c> is for other assemblies, so they must see the type (ADR-0054 decision 1).
    /// </summary>
    private void DeclareExtendedType(SourceNamedTypeSymbol extension, ImportScope fileScope)
    {
        var syntax = (ExtensionDeclarationSyntax)extension.Syntax;
        var tree = extension.SyntaxTree;
        var scope = fileScope.ForMember(extension, null);
        // extension List<T> for extension<T> List<T> (ADR-0031): say where T is declared rather than that it isn't.
        if (syntax.TypeParameterList is null && LooksLikeTypeParameters(syntax.ExtendedType).FirstOrDefault(n => scope.LookupTypeOrNamespace(n.Identifier.Text, 0, n) is null) is { } missing)
        {
            context.Report(DiagnosticDescriptors.ExtensionTypeParameterMissing, tree, missing, missing.Identifier.Text, syntax.ExtendedType.ToString());
            extension.ExtendedType = ErrorTypeSymbol.Instance;
            return;
        }
        var extended = scope.BindType(syntax.ExtendedType);
        extension.ExtendedType = extended;
        if (extended.IsError)
        {
            return;
        }
        extension.DeclaredClassName = ExtensionClassName(extended);
        if (extension.Accessibility == Accessibility.Public && !IsVisibleEverywhere(extended))
        {
            context.Report(DiagnosticDescriptors.PublicExtensionOfHiddenType, tree, syntax.ExtendedType, SymbolDisplay.FormatType(Hidden(extended)));
        }

        // The part of a type other assemblies can't see.
        static TypeSymbol Hidden(TypeSymbol type) => type switch
        {
            ArrayTypeSymbol array => Hidden(array.ElementType),
            NullableTypeSymbol nullable => Hidden(nullable.UnderlyingType),
            NamedTypeSymbol named when named.Accessibility == Accessibility.Public && named.TypeArguments.FirstOrDefault(a => !IsVisibleEverywhere(a)) is { } argument => Hidden(argument),
            _ => type,
        };
    }

    /// <summary>The names in a type that read like type parameters (<c>T</c>, <c>TKey</c>), where a type argument goes.</summary>
    private static IEnumerable<IdentifierNameSyntax> LooksLikeTypeParameters(TypeSyntax type) => type switch
    {
        IdentifierNameSyntax name when ReadsLikeTypeParameter(name.Identifier.Text) => [name],
        GenericNameSyntax generic => generic.TypeArgumentList.Arguments.SelectMany(LooksLikeTypeParameters),
        QualifiedNameSyntax { Right: GenericNameSyntax right } => LooksLikeTypeParameters(right),
        ArrayTypeSyntax array => LooksLikeTypeParameters(array.ElementType),
        NullableTypeSyntax nullable => LooksLikeTypeParameters(nullable.ElementType),
        FunctionTypeSyntax function => function.ParameterTypes.SelectMany(LooksLikeTypeParameters)
            .Concat(function.ReturnType is { } returnType ? LooksLikeTypeParameters(returnType.Type) : []),
        _ => [],
    };

    private static bool ReadsLikeTypeParameter(string name) => name switch
    {
        [var only] => char.IsUpper(only),
        ['T', var second, ..] => char.IsUpper(second),
        _ => false,
    };

    /// <summary>
    /// The C# static class an extension of the type goes into (ADR-0054): <c>Vector3Extensions</c>, named as Nyxel
    /// writes the type, without its type arguments or <c>?</c>: <c>ListExtensions</c>, <c>IntExtensions</c>,
    /// <c>ArrayExtensions</c>, <c>FuncExtensions</c>; <c>GenericExtensions</c> for a type parameter. A Nyxel enum's
    /// functions go into the same class as extensions of it (ADR-0029).
    /// </summary>
    internal static string? ExtensionClassName(TypeSymbol type)
    {
        var name = type.NonNullable switch
        {
            ArrayTypeSymbol array => Capitalized(array.Name),
            TypeParameterSymbol => "Generic",
            NamedTypeSymbol function when SymbolTable.IsFunctionType(function) => "Func",
            NamedTypeSymbol named when SymbolDisplay.Keyword(named.SpecialType) is { } keyword => Capitalized(keyword),
            NamedTypeSymbol named => named.Name,
            _ => null,
        };
        return name is null ? null : name + "Extensions";

        static string Capitalized(string text) => char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    /// <c>var self</c> takes the value by <c>ref</c> to change it, which only means something for a struct (ADR-0032
    /// decision 2): the extended type is one, or a type parameter constrained to one (C#'s CS9300).
    /// </summary>
    private void CheckExtensionVarSelf(SourceNamedTypeSymbol extension, SyntaxToken varKeyword)
    {
        if (extension.ExtendedType is not { IsError: false, IsValueType: false } extended)
        {
            return;
        }
        var reason = extended switch
        {
            TypeParameterSymbol parameter => $"may be a class; add 'struct' to the constraints of '{parameter.Name}'",
            { TypeKind: TypeKind.Interface } => "is an interface, whose values may be objects of classes; write 'self'",
            _ => "is a class, whose objects 'self' can always change; write 'self'",
        };
        context.Report(DiagnosticDescriptors.VarSelfInExtension, extension.SyntaxTree, varKeyword, SymbolDisplay.FormatType(extended), reason);
    }

    /// <summary>
    /// A property of an extension computes its value: the type holds the values, so there is nothing to store one in
    /// (C#'s CS9282). A <c>set</c> on a struct isn't supported yet: C# would set a copy, or with a <c>ref</c> receiver
    /// couldn't read the property of a copy (ADR-0054). False when the property isn't declared.
    /// </summary>
    private bool CheckExtensionProperty(SourceNamedTypeSymbol extension, PropertyDeclarationSyntax property)
    {
        var tree = extension.SyntaxTree;
        var accessors = property.AccessorList.Accessors;
        if (accessors.Count > 0 && accessors.All(a => a.Body is null && a.ExpressionBody is null))
        {
            context.Report(DiagnosticDescriptors.ExtensionMemberKind, tree, property.Identifier, "a property that stores its value; give 'get' a body");
            return false;
        }
        var isStatic = property.Modifiers.Any(m => m.Kind == SyntaxKind.StaticKeyword);
        if (!isStatic && extension.ExtendedType is { IsError: false, IsReferenceType: false }
            && accessors.FirstOrDefault(a => a.Kind == SyntaxKind.SetAccessorDeclaration) is { } setter)
        {
            context.Report(DiagnosticDescriptors.NotSupportedYet, tree, setter.Keyword, "A 'set' in an extension of a struct (or of a type parameter that may be one)");
            return false;
        }
        return true;
    }

    /// <summary>An extension's members are private to the block or <c>public</c>, and none is inherited.</summary>
    private void CheckExtensionMemberModifiers(SourceNamedTypeSymbol extension, MemberDeclarationSyntax member)
    {
        foreach (var modifier in member.Modifiers)
        {
            var reason = modifier.Kind switch
            {
                SyntaxKind.ProtectedKeyword => "nothing derives from an extension; its members are private to the block, or 'public'",
                SyntaxKind.AbstractKeyword or SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword =>
                    "an extension's members aren't inherited",
                _ => null,
            };
            if (reason is not null)
            {
                context.Report(DiagnosticDescriptors.ModifierNotAllowed, extension.SyntaxTree, modifier, modifier.Text, reason);
            }
        }
    }

    /// <summary>
    /// The extensions of a namespace, a C# class at a time (ADR-0054): the blocks that extend one type (whatever its
    /// type arguments) share one set of names (decision 2); none takes the name of a member the type has (decision
    /// 3), nor of a function of a Nyxel enum whose class it is; and no type of the namespace takes the class's name.
    /// Then each member that passed gets the static method C# makes of it, which callers find.
    /// </summary>
    private void CheckExtensions()
    {
        var classes = _extensions.Where(e => e.DeclaredClassName is not null).GroupBy(e => (e.ContainingNamespace, e.Name)).ToList();
        foreach (var group in classes)
        {
            var (ns, className) = group.Key;
            var enumType = _types.FirstOrDefault(t => t.TypeKind == TypeKind.Enum && ReferenceEquals(t.ContainingNamespace, ns) && t.Name + "Extensions" == className);
            var seen = new Dictionary<string, (SyntaxToken Identifier, SyntaxTree Tree)>();
            foreach (var extension in group)
            {
                var tree = extension.SyntaxTree;
                var extended = extension.ExtendedType!;
                foreach (var member in extension.GetMembers())
                {
                    var identifier = member switch
                    {
                        SourceMethodSymbol { Syntax: FunctionDeclarationSyntax function } => function.Identifier,
                        SourcePropertySymbol property => property.Syntax.Identifier,
                        _ => (SyntaxToken?)null,
                    };
                    if (identifier is not { } name)
                    {
                        continue;
                    }
                    if (seen.TryGetValue(name.Text, out var first))
                    {
                        var line = first.Tree.Text.GetLinePosition(first.Identifier.Position).Line + 1;
                        var where = ReferenceEquals(first.Tree, tree) ? $"line {line}" : $"line {line} of {Path.GetFileName(first.Tree.Text.Path)}";
                        context.Report(DiagnosticDescriptors.DuplicateExtensionMember, tree, name, name.Text, ExtendedDescription(extended), where);
                        continue;
                    }
                    seen.Add(name.Text, (name, tree));
                    if (MemberOfExtended(extended, name.Text) is not null)
                    {
                        context.Report(DiagnosticDescriptors.SameNameAsBaseMember, tree, name, name.Text, SymbolDisplay.FormatType(extended));
                        continue;
                    }
                    if (enumType?.GetMembers(name.Text).FirstOrDefault() is not null)
                    {
                        context.Report(DiagnosticDescriptors.SameNameAsBaseMember, tree, name, name.Text, enumType.Name);
                        continue;
                    }
                    DeclareImplementation(extension, member);
                }
            }
            CheckClassNameFree(ns, className, $"the extensions of {ExtendedDescription(group.First().ExtendedType!)}");
        }
        foreach (var enumType in _types.Where(t => t.TypeKind == TypeKind.Enum && t.GetMembers().Any(m => m is SourceMethodSymbol or SourcePropertySymbol or SourceFieldSymbol)))
        {
            if (!classes.Any(g => ReferenceEquals(g.Key.ContainingNamespace, enumType.ContainingNamespace) && g.Key.Name == enumType.Name + "Extensions"))
            {
                CheckClassNameFree(enumType.ContainingNamespace, enumType.Name + "Extensions", $"the functions and properties of enum '{enumType.Name}'");
            }
        }
    }

    /// <summary>NYX2149: a Nyxel type named like the C# class that holds extensions or an enum's functions.</summary>
    private void CheckClassNameFree(NamespaceSymbol ns, string className, string holds)
    {
        foreach (var type in ns.GetTypes(className).OfType<SourceNamedTypeSymbol>())
        {
            context.Report(DiagnosticDescriptors.ExtensionClassNameTaken, type.SyntaxTree, type.Identifier, className, holds);
        }
    }

    /// <summary>How a message names the types whose extensions share a class: <c>'Vector3'</c>, <c>'List&lt;...&gt;'</c>, <c>arrays</c>.</summary>
    private static string ExtendedDescription(TypeSymbol extended) => extended.NonNullable switch
    {
        ArrayTypeSymbol array => $"'{array.Name}<...>'",
        TypeParameterSymbol => "type parameters",
        NamedTypeSymbol function when SymbolTable.IsFunctionType(function) => "function types",
        NamedTypeSymbol { Arity: > 0 } generic => $"'{generic.Name}<{string.Join(", ", generic.TypeParameters.Select(_ => "..."))}>'",
        var type => $"'{SymbolDisplay.FormatType(type)}'",
    };

    /// <summary>
    /// A member of the extended type an extension member can't share its name with (ADR-0054 decision 3): a public
    /// one of the type, its base types and interfaces, <c>object</c>; of a type parameter, its constraints'; of a value
    /// type's <c>T?</c>, also <c>Nullable&lt;T&gt;</c>'s, which hide extensions (ADR-0051).
    /// </summary>
    private Symbol? MemberOfExtended(TypeSymbol extended, string name)
    {
        var type = extended.NonNullable;
        var types = new List<TypeSymbol>();
        for (TypeSymbol? current = type; current != null; current = current.BaseType)
        {
            types.Add(current);
        }
        types.AddRange(type.AllInterfaces());
        if (type.TypeKind == TypeKind.Interface)
        {
            types.Add(context.GetSpecialType(SpecialType.System_Object));
        }
        if (extended.IsNullable && extended.IsValueType)
        {
            types.Add(context.GetSpecialType(SpecialType.System_Nullable_T));
        }
        return types.SelectMany(t => t.GetMembers(name)).FirstOrDefault(m => m.Accessibility == Accessibility.Public && m is not NamedTypeSymbol);
    }

    /// <summary>The static method (or property with static accessors) C# makes of an extension's member, for callers to find.</summary>
    private static void DeclareImplementation(SourceNamedTypeSymbol extension, Symbol member)
    {
        var extended = extension.ExtendedType!;
        switch (member)
        {
            case SourceMethodSymbol { MethodKind: MethodKind.Ordinary } function:
                var method = new SourceExtensionMethodSymbol(function);
                if (function.IsStatic)
                {
                    extension.AddBlockMember(function.Name, new ExtensionBlockMember(method, extended, extension.Arity));
                }
                else
                {
                    extension.AddExtensionMethod(method);
                }
                break;
            case SourcePropertySymbol property when (property.Getter ?? property.Setter) is not null:
                var getter = property.Getter is { } get ? new SourceExtensionMethodSymbol(get) : null;
                var setter = property.Setter is { } set ? new SourceExtensionMethodSymbol(set) : null;
                var symbol = new ExtensionPropertySymbol(property.Name, property.IsStatic, getter, setter, property.SetterAccessibility, property.Accessibility);
                extension.AddBlockMember(property.Name, new ExtensionBlockMember(symbol, extended, extension.Arity));
                break;
        }
    }
}
