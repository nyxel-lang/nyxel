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
    /// <c>init super(...)</c> as the first statement of an init: the base part is built by one of the base type's
    /// inits, chosen by the arguments as for <c>new</c> (ADR-0013, ADR-0027). Named inits come later.
    /// </summary>
    private BoundStatement BindInitStatement(InitStatementSyntax syntax)
    {
        var receiver = syntax.Receiver.Kind == SyntaxKind.SuperKeyword ? "super" : "self";
        var written = $"init {receiver}{(syntax.Name is { } written1 ? "." + written1.Text : "")}(...)";
        var isFirst = !_function.IsLambda && _method?.Syntax is InitDeclarationSyntax init && ReferenceEquals(init.Body.Statements.FirstOrDefault(), syntax);
        if (!isFirst)
        {
            Report(DiagnosticDescriptors.InitCallNotFirst, syntax.InitKeyword, written);
            return new BoundExpressionStatement(syntax, Bad(syntax));
        }
        if (syntax.Name is { } name)
        {
            return new BoundExpressionStatement(syntax, NotSupported(name, "A named 'init'"));
        }
        if (receiver == "self")
        {
            return new BoundExpressionStatement(syntax, NotSupported(syntax.Receiver, "'init self(...)', which goes with named inits,"));
        }
        if (_containingType.TypeKind != TypeKind.Class || _containingType.IsDataEnum || _containingType.BaseType is not { } baseType)
        {
            Report(DiagnosticDescriptors.SuperNotAvailable, syntax.Receiver, "init super(...)", "is for classes; a struct has no base type to build");
            return new BoundExpressionStatement(syntax, Bad(syntax));
        }
        _initCallInProgress = "init super(...)";
        try
        {
            var arguments = BindArguments(syntax.ArgumentList);
            if (arguments.Any(a => a.HasErrors))
            {
                return new BoundExpressionStatement(syntax, Bad(syntax));
            }
            var constructors = baseType.GetMembers(MethodSymbol.ConstructorName).OfType<MethodSymbol>().Where(c => !c.IsStatic).ToImmutableArray();
            var resolved = Resolve(syntax, $"init {SymbolDisplay.FormatType(baseType)}", constructors.CastArray<Symbol>(), arguments);
            if (resolved is not { Member: MethodSymbol constructor } result || !CheckAccessible(constructor, syntax.Receiver))
            {
                return new BoundExpressionStatement(syntax, Bad(syntax));
            }
            return new BoundInitCall(syntax, constructor, result.Arguments);
        }
        finally
        {
            _initCallInProgress = null;
        }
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
            var hint = method.Syntax is null
                ? $"; give '{_containingType.Name}' an init that starts with 'init super(...)'"
                : "; start this init with 'init super(...)'";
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
