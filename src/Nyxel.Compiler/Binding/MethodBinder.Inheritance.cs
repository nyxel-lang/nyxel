using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// What a function body does with inheritance (ADR-0013, ADR-0015, ADR-0027): <c>super.Name</c>, the
/// <c>init super(...)</c> that starts an init, and the base type's init called without arguments otherwise.
/// </summary>
internal sealed partial class MethodBinder
{
    /// <summary>
    /// Set while the arguments of <c>init super(...)</c> are bound: <c>self</c> and <c>super</c> aren't built yet, as in
    /// C#'s <c>: base(...)</c> (CS0027).
    /// </summary>
    private string? _initCallInProgress;

    /// <summary>
    /// <c>super</c> before a dot, in a function with <c>self</c> or an init of a type with a base type: the members as
    /// the base type has them, not as an override has them (ADR-0013).
    /// </summary>
    private BoundExpression BindSuper(InstanceExpressionSyntax syntax)
    {
        if (_initCallInProgress is { } call)
        {
            Report(DiagnosticDescriptors.SelfInInitCall, syntax, call, "super");
            return Bad(syntax);
        }
        if (syntax.Parent is not MemberAccessExpressionSyntax { Kind: not SyntaxKind.ConditionalMemberAccessExpression } access
            || !ReferenceEquals(access.Expression, syntax))
        {
            Report(DiagnosticDescriptors.SuperNotAvailable, syntax, "super", "is written before a '.', as in 'super.Update(dt = dt)'");
            return Bad(syntax);
        }
        if (!HasSelf || _containingType.BaseType is not { } baseType)
        {
            Report(DiagnosticDescriptors.SuperNotAvailable, syntax, "super", "is for the functions with 'self' and the inits of a class or struct, to use what its base type has");
            return Bad(syntax);
        }
        if (_function.IsLambda && _containingType.TypeKind == TypeKind.Struct)
        {
            Report(DiagnosticDescriptors.SelfInStructLambda, syntax);
            return Bad(syntax);
        }
        return new BoundSuper(syntax, baseType);
    }

    /// <summary>
    /// The first statement of an init that calls another (ADR-0013, ADR-0027): <c>init super(...)</c> and
    /// <c>init super.Homing(...)</c> build the base part with one of the base type's inits, <c>init self(...)</c> and
    /// <c>init self.Small(...)</c> hand the whole value to another init of this type. The init is chosen by the
    /// arguments as for <c>new</c>; a named one is the only one with its name.
    /// </summary>
    private BoundStatement BindInitStatement(InitStatementSyntax syntax)
    {
        var isSuper = syntax.Receiver.Kind == SyntaxKind.SuperKeyword;
        var receiver = isSuper ? "super" : "self";
        var name = syntax.Name is { IsMissing: false } nameToken ? nameToken.Text : null;
        var written = $"init {receiver}{(name is null ? "" : "." + name)}(...)";
        var isFirst = !_function.IsLambda && _method?.Syntax is InitDeclarationSyntax init && ReferenceEquals(init.Body.Statements.FirstOrDefault(), syntax);
        if (!isFirst)
        {
            Report(DiagnosticDescriptors.InitCallNotFirst, syntax.InitKeyword, written);
            return new BoundExpressionStatement(syntax, Bad(syntax));
        }
        NamedTypeSymbol target;
        if (!isSuper)
        {
            target = _containingType;
        }
        else if (_containingType.TypeKind != TypeKind.Class || _containingType.IsDataEnum || _containingType.BaseType is not { } baseType)
        {
            Report(DiagnosticDescriptors.SuperNotAvailable, syntax.Receiver, written, "is for classes; a struct has no base type to build");
            return new BoundExpressionStatement(syntax, Bad(syntax));
        }
        else
        {
            target = baseType;
        }
        _initCallInProgress = written;
        try
        {
            var arguments = BindArguments(syntax.ArgumentList);
            if (arguments.Any(a => a.HasErrors) || syntax.Name is { IsMissing: true })
            {
                return new BoundExpressionStatement(syntax, Bad(syntax));
            }
            var shown = SymbolDisplay.FormatType(target);
            var constructors = name is null
                ? target.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>().Where(c => !c.IsStatic).ToImmutableArray()
                : NamedInit(target, name, inherited: false) is { } namedInit ? [namedInit] : [];
            if (constructors.IsEmpty)
            {
                ReportNoSuchInit(syntax, target, name, receiver);
                return new BoundExpressionStatement(syntax, Bad(syntax));
            }
            var label = name is null ? $"init {shown}" : $"init {shown}.{name}";
            var resolved = Resolve(syntax, label, constructors.CastArray<Symbol>(), arguments);
            if (resolved is not { Member: MethodSymbol constructor } result || (isSuper && !CheckAccessible(constructor, syntax.Name ?? syntax.Receiver)))
            {
                return new BoundExpressionStatement(syntax, Bad(syntax));
            }
            return new BoundInitCall(syntax, constructor, result.Arguments, isDelegation: !isSuper);
        }
        finally
        {
            _initCallInProgress = null;
        }
    }

    /// <summary>
    /// <c>init self.Name(...)</c> or <c>init super.Name(...)</c> without an init by that name, or <c>init self(...)</c>,
    /// <c>init super(...)</c> of a type whose inits all have names.
    /// </summary>
    private void ReportNoSuchInit(InitStatementSyntax syntax, NamedTypeSymbol target, string? name, string receiver)
    {
        var shown = SymbolDisplay.FormatType(target);
        if (name is null)
        {
            // A .NET type whose constructors are all hidden from other assemblies has none either.
            var first = target.GetMembers().OfType<MethodSymbol>().FirstOrDefault(m => m.IsNamedInit);
            Report(DiagnosticDescriptors.NoSuchInit, syntax.Receiver, shown, first is null ? "init that can be called here" : "init without a name",
                first is null ? "" : $"; its inits have names, as in 'init {receiver}.{first.Name}(...)'");
            return;
        }
        var hint = NamedInit(target, name, inherited: true) is { } further
            ? $"; named inits aren't inherited (ADR-0027), so only '{SymbolDisplay.FormatType(further.ContainingType)}' has one"
            : "";
        Report(DiagnosticDescriptors.NoSuchInit, syntax.Name!, shown, $"init named '{name}'", hint);
    }

    /// <summary>
    /// An init of a class that doesn't start with <c>init super(...)</c> calls the base type's init without arguments,
    /// which must be there (ADR-0013); so does the init a class without one gets.
    /// </summary>
    private void CheckBaseInit()
    {
        if (_method is not { MethodKind: MethodKind.Constructor } method || _containingType.TypeKind != TypeKind.Class
            || _containingType.IsDataEnum || _containingType.BaseType is not { } baseType)
        {
            return;
        }
        // One written anywhere is reported where it is, if it isn't first; not again here.
        if (method.Syntax is InitDeclarationSyntax init && init.Body.Statements.Any(s => s is InitStatementSyntax))
        {
            return;
        }
        var callable = baseType.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>()
            .Any(c => !c.IsStatic && IsAccessibleHere(c.Accessibility, baseType) && c.Parameters.All(p => p.HasDefaultValue || p.IsParams));
        if (!callable)
        {
            // A base type whose inits all have names is built with one of them (ADR-0027).
            var call = baseType.GetMembers(MethodSymbol.ConstructorName).IsEmpty && NamedInitsOf(baseType).FirstOrDefault() is { } named
                ? $"init super.{named.Name}(...)"
                : "init super(...)";
            var hint = method.Syntax is null
                ? $"; give '{_containingType.Name}' an init that starts with '{call}'"
                : $"; start this init with '{call}'";
            Report(DiagnosticDescriptors.NoBaseInit, method.NameLocation, SymbolDisplay.FormatType(baseType), _containingType.Name, hint);
        }
    }

    /// <summary>
    /// C#'s rule for a protected instance member (CS1540): a derived type uses it on itself (<c>self</c>,
    /// <c>super</c>) or on another value of its own type or one derived from it, not on just any value of the base type.
    /// </summary>
    private bool CheckProtectedReceiver(Symbol member, BoundExpression? receiver, SyntaxNode location)
    {
        if (member.Accessibility != Accessibility.Protected || IsStatic(member)
            || receiver is null or BoundSelf or BoundSuper or BoundTypeExpression || receiver.Type.IsError
            || DerivesFrom(receiver.Type.NonNullable, _containingType))
        {
            return true;
        }
        Report(DiagnosticDescriptors.ProtectedThroughOther, location, SymbolDisplay.Format(member), _containingType.Name, SymbolDisplay.FormatType(receiver.Type));
        return false;
    }

    /// <summary>An abstract member has no body for <c>super.</c> to call (C#'s CS0205).</summary>
    private bool CheckNotAbstractThroughSuper(Symbol member, BoundExpression? receiver, SyntaxNode location)
    {
        var isAbstract = member switch
        {
            MethodSymbol method => method.IsAbstract,
            PropertySymbol property => property.IsAbstract,
            _ => false,
        };
        if (receiver is not BoundSuper || !isAbstract)
        {
            return true;
        }
        Report(DiagnosticDescriptors.AbstractThroughSuper, location, SymbolDisplay.Format(member), member.Name);
        return false;
    }

    private static bool DerivesFrom(TypeSymbol type, NamedTypeSymbol? baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (ReferenceEquals((current as NamedTypeSymbol)?.OriginalDefinition ?? current, baseType?.OriginalDefinition))
            {
                return true;
            }
        }
        return false;
    }
}
