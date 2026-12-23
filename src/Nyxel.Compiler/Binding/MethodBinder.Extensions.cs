using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

// Extensions (ADR-0014, ADR-0051): C#'s extension methods, static methods whose first parameter takes the value
// before the dot (list.Where(f) is Enumerable.Where(list, f)), and the members of C# 14 extension blocks. A type's own
// members come first; the extensions are looked for when it has none by the name, or for a call none that applies.
// They are looked for a layer of namespaces at a time as types are (ImportScope.ExtensionLayers), and the first layer
// with one that applies is the one. The value before the dot converts to the first parameter only as it is, as a base
// type or interface, or boxed; a T? only to a parameter that takes null. A call is bound as the static call it is,
// the receiver its first argument, which is also how it is lowered: C# then has nothing to look up.
internal sealed partial class MethodBinder
{
    /// <summary>
    /// The extension methods named <paramref name="name"/>, a layer at a time, innermost first; layers without one are
    /// left out. The functions of Nyxel's own extension blocks are among them, as the static methods C# makes of them;
    /// a private one only in its own block (ADR-0014).
    /// </summary>
    private IEnumerable<ImmutableArray<MethodSymbol>> ExtensionMethodLayers(string name) =>
        _scope.ExtensionLayers()
            .Select(layer => layer.SelectMany(ns => ns.ExtensionClasses).Distinct()
                .SelectMany(c => c.GetMembers(name)).OfType<MethodSymbol>().Where(m => m.IsExtensionMethod)
                .Concat(layer.SelectMany(ns => ns.SourceExtensions).SelectMany(e => e.GetExtensionMethods(name)).Where(m => IsAccessibleHere(m.Accessibility, m.ContainingType)))
                .ToImmutableArray())
            .Where(methods => !methods.IsEmpty);

    /// <summary>The properties and static functions of extension blocks named <paramref name="name"/>, a layer at a time: C# 14's and Nyxel's own.</summary>
    private IEnumerable<ImmutableArray<ExtensionBlockMember>> BlockMemberLayers(string name) =>
        _scope.ExtensionLayers()
            .Select(layer => layer.SelectMany(ns => ns.ExtensionClasses).Distinct().SelectMany(c => c.GetBlockMembers(name))
                .Concat(layer.SelectMany(ns => ns.SourceExtensions).SelectMany(e => e.GetBlockMembers(name)).Where(m => IsAccessibleHere(m.Member.Accessibility, m.Implementation.ContainingType)))
                .ToImmutableArray())
            .Where(members => !members.IsEmpty);

    /// <summary>
    /// How the value before the dot converts to an extension's first parameter: only keeping the value, as it is, as a
    /// base type or interface, or boxed (ADR-0051). By <c>ref</c> or <c>in</c> it must be the type itself.
    /// </summary>
    private static ConversionKind? ReceiverConversion(TypeSymbol receiverType, TypeSymbol parameterType, RefKind refKind)
    {
        var conversion = Conversions.ClassifyImplicit(receiverType, parameterType);
        return refKind is RefKind.Ref or RefKind.In
            ? conversion == ConversionKind.Identity ? conversion : null
            : Conversions.KeepsValue(conversion, parameterType) ? conversion : null;
    }

    /// <summary>
    /// The type arguments that make the type a block extends (<paramref name="extended"/>, in the block's type
    /// parameters) take <paramref name="receiverType"/>, inferred from it alone as C# does; null when it can't take it.
    /// </summary>
    private ImmutableArray<TypeSymbol>? ReceiverTypeArguments(ImmutableArray<TypeParameterSymbol> parameters, TypeSymbol extended, RefKind refKind, TypeSymbol receiverType)
    {
        ImmutableArray<TypeSymbol> arguments = [];
        if (!parameters.IsEmpty)
        {
            var inferrer = new TypeInferrer(parameters);
            inferrer.LowerBound(receiverType, extended);
            for (var i = 0; i < inferrer.Count; i++)
            {
                if (!inferrer.HasBounds(i) || !inferrer.Fix(i))
                {
                    return null;
                }
            }
            arguments = inferrer.Result;
            extended = new TypeMap(parameters, arguments).Substitute(extended);
        }
        return ReceiverConversion(receiverType, extended, refKind) is null ? null : arguments;
    }

    /// <summary>
    /// <c>value.Name</c> or <c>Type.Name</c> when the type has no member by the name, or for a call none it can call:
    /// the extensions by the name (ADR-0051). A property of an extension block that takes the value is its value;
    /// extension methods by the name are a group for the call to choose from. Null when there is no extension by the
    /// name at all.
    /// </summary>
    private BoundExpression? BindExtensionMember(MemberAccessExpressionSyntax syntax, BoundExpression receiver, string name, ImmutableArray<TypeSymbol> typeArguments, bool onType, bool invoked)
    {
        if (onType)
        {
            return BindStaticExtensionMember(syntax, receiver, name, typeArguments, invoked);
        }
        var properties = BlockMemberLayers(name).Select(layer => layer.Where(m => !m.IsStatic).ToImmutableArray()).Where(l => !l.IsEmpty).ToList();
        if (!invoked)
        {
            foreach (var layer in properties)
            {
                var fitting = FittingProperties(layer, receiver.Type);
                if (fitting.Count == 0)
                {
                    continue;
                }
                if (typeArguments.Length > 0)
                {
                    ReportTypeArgumentCount(syntax, typeArguments.Length);
                    return Bad(syntax, receiver);
                }
                return ChooseProperty(syntax, receiver, fitting);
            }
        }
        if (ExtensionMethodLayers(name).Any())
        {
            return new BoundMethodGroup(syntax, receiver, name, [], typeArguments, mayBeExtension: true);
        }
        if (invoked || properties.Count == 0)
        {
            return null;
        }
        // Properties by the name that don't take the value: a T? where a value would do, or another type.
        var all = properties.SelectMany(l => l).ToList();
        if (receiver.Type.IsNullable && all.Any(m => FittingProperties([m], receiver.Type.NonNullable).Count > 0))
        {
            ReportMaybeNull(receiver, syntax.Expression, suggestConditional: true);
        }
        else
        {
            ReportNotForReceiver(syntax.Name, name, all.Select(m => m.ExtendedType), receiver);
        }
        return Bad(syntax, receiver);
    }

    /// <summary>The instance properties of extension blocks that take a value of the type, with the block's type arguments in place.</summary>
    private List<(ExtensionPropertySymbol Property, TypeSymbol Extended)> FittingProperties(IEnumerable<ExtensionBlockMember> members, TypeSymbol receiverType)
    {
        var fitting = new List<(ExtensionPropertySymbol, TypeSymbol)>();
        foreach (var member in members)
        {
            var property = (ExtensionPropertySymbol)member.Member;
            if (ReceiverTypeArguments(member.BlockTypeParameters, member.ExtendedType, property.ReceiverRefKind, receiverType) is not { } arguments)
            {
                continue;
            }
            var constructed = property.Construct(arguments);
            if (!arguments.IsEmpty && ConstraintProblem(constructed.Getter ?? constructed.Setter!) is not null)
            {
                continue;
            }
            fitting.Add((constructed, arguments.IsEmpty ? member.ExtendedType : new TypeMap(member.BlockTypeParameters, arguments).Substitute(member.ExtendedType)));
        }
        return fitting;
    }

    /// <summary>Of the extension properties in one layer that take the value, the one it converts to best, as for an argument.</summary>
    private BoundExpression ChooseProperty(MemberAccessExpressionSyntax syntax, BoundExpression? receiver, List<(ExtensionPropertySymbol Property, TypeSymbol Extended)> fitting)
    {
        var best = receiver is null ? (fitting.Count == 1 ? fitting[0] : default)
            : fitting.FirstOrDefault(f => fitting.All(other => ReferenceEquals(other.Property, f.Property) || BetterConversion(receiver.Type, f.Extended, other.Extended) > 0));
        if (best.Property is null)
        {
            Report(DiagnosticDescriptors.AmbiguousCall, syntax.Name, SymbolDisplay.Format(fitting[0].Property), SymbolDisplay.Format(fitting[1].Property));
            return receiver is null ? Bad(syntax) : Bad(syntax, receiver);
        }
        if (!CheckGivesNoInvalidZeros(best.Property, syntax))
        {
            return receiver is null ? Bad(syntax) : Bad(syntax, receiver);
        }
        return new BoundPropertyAccess(syntax, receiver, best.Property);
    }

    /// <summary>
    /// <c>Vector3.FromAngle(...)</c>, <c>List&lt;int&gt;.Make()</c>: a static function or property of a C# 14 extension
    /// block, whose extended type the type before the dot converts to (ADR-0014). The block's type arguments come
    /// from that type.
    /// </summary>
    private BoundExpression? BindStaticExtensionMember(MemberAccessExpressionSyntax syntax, BoundExpression typeReceiver, string name, ImmutableArray<TypeSymbol> typeArguments, bool invoked)
    {
        foreach (var layer in BlockMemberLayers(name))
        {
            var fitting = new List<(ExtensionBlockMember Member, ImmutableArray<TypeSymbol> Arguments)>();
            foreach (var member in layer.Where(m => m.IsStatic))
            {
                if (ReceiverTypeArguments(member.BlockTypeParameters, member.ExtendedType, RefKind.None, typeReceiver.Type) is { } arguments)
                {
                    fitting.Add((member, arguments));
                }
            }
            var functions = fitting.Where(f => f.Member.Member is MethodSymbol).ToList();
            var properties = fitting.Where(f => f.Member.Member is ExtensionPropertySymbol).ToList();
            if (fitting.Count == 0 || (invoked && functions.Count == 0))
            {
                continue;
            }
            if (properties.Count == 0 || (invoked && functions.Count > 0))
            {
                var methods = new List<MethodSymbol>();
                foreach (var (member, arguments) in functions)
                {
                    var method = (MethodSymbol)member.Member;
                    if (!arguments.IsEmpty)
                    {
                        if (method.TypeParameters.Length > arguments.Length)
                        {
                            return NotSupported(syntax.Name, "A generic static function of a generic C# extension block");
                        }
                        method = method.Construct(arguments);
                        if (ConstraintProblem(method) is not null)
                        {
                            continue;
                        }
                    }
                    methods.Add(method);
                }
                if (typeArguments.Length > 0)
                {
                    methods = [.. methods.Where(m => m.NeedsTypeArguments && m.TypeParameters.Length == typeArguments.Length).Select(m => m.Construct(typeArguments))];
                    if (methods.Count == 0)
                    {
                        ReportTypeArgumentCount(syntax, typeArguments.Length);
                        return Bad(syntax);
                    }
                }
                return new BoundMethodGroup(syntax, typeReceiver, name, [.. methods], typeArguments);
            }
            if (typeArguments.Length > 0)
            {
                ReportTypeArgumentCount(syntax, typeArguments.Length);
                return Bad(syntax);
            }
            return ChooseProperty(syntax, null, [.. properties.Select(p => (((ExtensionPropertySymbol)p.Member.Member).Construct(p.Arguments), p.Member.ExtendedType))]);
        }
        return null;
    }

    /// <summary>
    /// <c>list.Where(f)</c> as the call <c>Enumerable.Where(list, f)</c>: the extension methods by the name, a layer at a
    /// time, with the value before the dot as the first argument (ADR-0051). Null when none applies and
    /// <paramref name="reportIfNone"/> is false: the type's own functions are then what the error is about.
    /// </summary>
    private BoundExpression? BindExtensionCall(InvocationExpressionSyntax syntax, BoundMethodGroup group, ImmutableArray<PendingArgument> arguments, bool reportIfNone)
    {
        var receiver = group.Receiver!;
        var receiverSyntax = ((MemberAccessExpressionSyntax)group.Syntax).Expression;
        var withReceiver = arguments.Insert(0, new PendingArgument(receiverSyntax, null, null, receiver, IsLiteral: false, IsReceiver: true));
        var candidates = new List<MethodSymbol>();
        foreach (var layer in ExtensionMethodLayers(group.Name))
        {
            var methods = group.TypeArguments.IsEmpty
                ? layer
                : [.. layer.Select(m => WithTypeArguments(m, group.TypeArguments, receiver.Type)).OfType<MethodSymbol>()];
            if (methods.IsEmpty)
            {
                continue;
            }
            candidates.AddRange(methods);
            var resolved = Resolve(syntax, group.Name, methods.CastArray<Symbol>(), withReceiver, quiet: true, out var noneApplies);
            if (resolved is { Member: MethodSymbol method })
            {
                if (!CheckGivesNoInvalidZeros(method, ((MemberAccessExpressionSyntax)group.Syntax).Name))
                {
                    return Bad(syntax);
                }
                var call = new BoundCall(syntax, null, method, resolved.Arguments);
                return CheckRefReceiver(call, receiver) ? call : Bad(syntax, call);
            }
            if (!noneApplies)
            {
                return Bad(syntax);
            }
        }
        if (!reportIfNone)
        {
            return null;
        }
        ReportNoExtensionApplies(syntax, group, candidates, withReceiver);
        return Bad(syntax);
    }

    /// <summary>
    /// An extension method with the type arguments written after its name (<c>list.Map&lt;string&gt;(f)</c>). A Nyxel
    /// extension's are its function's own: those of its block come from the value before the dot, as in C# 14
    /// (ADR-0031). Null when it doesn't take them.
    /// </summary>
    private MethodSymbol? WithTypeArguments(MethodSymbol method, ImmutableArray<TypeSymbol> typeArguments, TypeSymbol receiverType)
    {
        if (!method.NeedsTypeArguments)
        {
            return null;
        }
        if (method is SourceExtensionMethodSymbol { BlockArity: > 0 } nyxel)
        {
            if (nyxel.TypeParameters.Length - nyxel.BlockArity != typeArguments.Length)
            {
                return null;
            }
            var blockParameters = nyxel.TypeParameters[..nyxel.BlockArity];
            var receiver = nyxel.Parameters[0];
            return ReceiverTypeArguments(blockParameters, receiver.Type, receiver.RefKind, receiverType) is { } blockArguments
                ? method.Construct(blockArguments.AddRange(typeArguments))
                : null;
        }
        return method.TypeParameters.Length == typeArguments.Length ? method.Construct(typeArguments) : null;
    }

    /// <summary>C#'s <c>this ref</c> changes the struct it is called on, as a <c>var self</c> function does (ADR-0032, ADR-0051).</summary>
    private bool CheckRefReceiver(BoundCall call, BoundExpression receiver) =>
        call.Method.Parameters[0].RefKind != RefKind.Ref
        || CheckCanChange(receiver, call.Method.OriginalDefinition is SourceExtensionMethodSymbol
            ? $"Calling '{call.Method.Name}', a 'var self' function,"
            : $"Calling '{call.Method.Name}', which takes the struct by 'ref' to change it,");

    /// <summary>Why no extension method by the name applies to the call.</summary>
    private void ReportNoExtensionApplies(InvocationExpressionSyntax syntax, BoundMethodGroup group, List<MethodSymbol> candidates, ImmutableArray<PendingArgument> withReceiver)
    {
        var receiver = withReceiver[0].Value;
        if (candidates.Count == 0)
        {
            // Type arguments were written that no extension by the name takes.
            ReportTypeArgumentCount((MemberAccessExpressionSyntax)group.Syntax, group.TypeArguments.Length);
            return;
        }
        var fitting = candidates.Where(m => ReceiverFits(m, receiver.Type)).ToList();
        if (fitting.Count == 0 && receiver.Type.IsNullable && candidates.Any(m => ReceiverFits(m, receiver.Type.NonNullable)))
        {
            // Extensions for the value, none of them taking null: check it first (ADR-0051).
            ReportMaybeNull(receiver, withReceiver[0].Expression, suggestConditional: true);
            return;
        }
        if (fitting.Count == 0)
        {
            ReportNotForReceiver(((MemberAccessExpressionSyntax)group.Syntax).Name, group.Name, candidates.Select(m => m.Parameters[0].Type), receiver);
            return;
        }
        ReportNotApplicable(syntax, group.Name, [.. fitting.Cast<Symbol>()], withReceiver);
    }

    /// <summary>
    /// NYX2114: the extensions by the name are for other types. A number isn't converted to another number type
    /// before the dot, nor a value wrapped into a <c>T?</c> (ADR-0051); the message says how to write the conversion.
    /// </summary>
    private void ReportNotForReceiver(SyntaxNode location, string name, IEnumerable<TypeSymbol> extendedTypes, BoundExpression receiver)
    {
        var types = extendedTypes.Distinct().ToList();
        var listed = string.Join(" or ", types.Select(t => $"'{SymbolDisplay.FormatType(t)}'"));
        // One that 'as' makes, which before the dot never happens by itself: another number type, a T?, an enum.
        var convertible = types.FirstOrDefault(t => Conversions.ClassifyExplicit(receiver.Type, t) is { } conversion && !Conversions.KeepsValue(conversion, t));
        var advice = convertible is null ? ""
            : $"; the value before '.' isn't converted to another type: write '({receiver.Syntax} as {SymbolDisplay.FormatType(convertible)}).{name}'";
        Report(DiagnosticDescriptors.ExtensionNotForReceiver, location, name, listed, SymbolDisplay.FormatType(receiver.Type), advice);
    }

    /// <summary>
    /// Whether an extension method can take the value before the dot, judged from it alone (for saying what is wrong):
    /// the type arguments it gives are inferred, and a parameter type that still has open ones is taken to fit when
    /// the value could be of it.
    /// </summary>
    private bool ReceiverFits(MethodSymbol method, TypeSymbol receiverType)
    {
        if (method.Parameters.IsEmpty)
        {
            return false;
        }
        var parameter = method.Parameters[0];
        var type = parameter.Type;
        if (method.NeedsTypeArguments)
        {
            var inferrer = new TypeInferrer(method.TypeParameters);
            inferrer.LowerBound(receiverType, type);
            for (var i = 0; i < inferrer.Count; i++)
            {
                if (inferrer.HasBounds(i) && !inferrer.Fix(i))
                {
                    return false;
                }
            }
            type = inferrer.Substitute(type);
            if (inferrer.ContainsUnfixed(type))
            {
                return CouldBe(receiverType, type);
            }
        }
        return ReceiverConversion(receiverType, type, parameter.RefKind) is not null;

        // A type parameter takes any value; a generic type one that is, derives from or implements it.
        static bool CouldBe(TypeSymbol value, TypeSymbol open) => open switch
        {
            TypeParameterSymbol => true,
            NullableTypeSymbol nullable => CouldBe(value.NonNullable, nullable.UnderlyingType),
            ArrayTypeSymbol array => value is ArrayTypeSymbol valueArray && valueArray.Rank == array.Rank,
            NamedTypeSymbol named => SelfAndBases(value).Any(t => t is NamedTypeSymbol n && ReferenceEquals(n.OriginalDefinition, named.OriginalDefinition)),
            _ => false,
        };

        static IEnumerable<TypeSymbol> SelfAndBases(TypeSymbol type)
        {
            for (TypeSymbol? current = type; current != null; current = current.BaseType)
            {
                yield return current;
            }
            foreach (var implemented in type.AllInterfaces())
            {
                yield return implemented;
            }
        }
    }

    /// <summary>
    /// NYX2115 when the name is an extension that takes the value (or, after a type name, a static one of the type)
    /// in a namespace the file doesn't import: which <c>import</c> is missing.
    /// </summary>
    private bool ReportMissingImport(MemberAccessExpressionSyntax syntax, BoundExpression receiver, string name, bool onType)
    {
        var type = receiver.Type.NonNullable;
        var namespaces = _context.Table.NamespacesWithExtension(name)
            .Where(ns => !ns.IsGlobal && ns.ExtensionClasses.Any(Fits))
            .Concat(_context.SourceExtensions.Where(e => e.ExtensionMemberNames.Contains(name) && SourceFits(e)).Select(e => e.ContainingNamespace))
            .Where(ns => !ns.IsGlobal)
            .Select(ns => ns.FullName).Distinct().Order(StringComparer.Ordinal).ToList();
        if (namespaces.Count == 0)
        {
            return false;
        }
        Report(DiagnosticDescriptors.ExtensionNotImported, syntax.Name, name, SymbolDisplay.FormatType(receiver.Type),
            string.Join(" or ", namespaces.Select(n => $"'{n}'")), namespaces[0]);
        return true;

        bool Fits(MetadataNamedTypeSymbol extensions) => onType
            ? extensions.GetBlockMembers(name).Any(m => m.IsStatic && ReceiverTypeArguments(m.BlockTypeParameters, m.ExtendedType, RefKind.None, type) is not null)
            : extensions.GetMembers(name).OfType<MethodSymbol>().Any(m => m.IsExtensionMethod && ReceiverFits(m, type))
                || FittingProperties(extensions.GetBlockMembers(name).Where(m => !m.IsStatic), type).Count > 0;

        // A Nyxel extension's public member: a private one is only for its block, which is never elsewhere.
        bool SourceFits(SourceNamedTypeSymbol extension) => onType
            ? extension.GetBlockMembers(name).Any(m => m.IsStatic && m.Member.Accessibility == Accessibility.Public
                && ReceiverTypeArguments(m.BlockTypeParameters, m.ExtendedType, RefKind.None, type) is not null)
            : extension.GetExtensionMethods(name).Any(m => m.Accessibility == Accessibility.Public && ReceiverFits(m, type))
                || FittingProperties(extension.GetBlockMembers(name).Where(m => !m.IsStatic && m.Member.Accessibility == Accessibility.Public), type).Count > 0;
    }

    /// <summary>A member a call can call: a function, or a field or property whose value is a function.</summary>
    private static bool IsInvocable(Symbol member) => member switch
    {
        MethodSymbol => true,
        FieldSymbol field => field.Type.NonNullable.TypeKind == TypeKind.Delegate,
        PropertySymbol property => property.Type.NonNullable.TypeKind == TypeKind.Delegate,
        _ => false,
    };
}
