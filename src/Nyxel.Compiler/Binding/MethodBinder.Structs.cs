using System.Collections.Immutable;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;

namespace Nyxel.Compiler.Binding;

internal sealed partial class MethodBinder
{
    /// <summary>
    /// Why a struct value can't be changed here, or null when it can (ADR-0032 decision 1, ADR-0044). Changing means
    /// setting one of its fields or properties, or calling one of its <c>var self</c> functions. <c>Root</c> is the
    /// part of the expression that decides: a <c>let</c> local, a parameter, <c>self</c>, a <c>let</c> field, or the
    /// property, indexer or call that gave a copy. <c>Reason</c> completes "'x', which ..." in the message.
    /// </summary>
    private sealed record Unchangeable(BoundExpression Root, bool IsCopy, string Reason);

    private Unchangeable? WhyCantChange(BoundExpression value)
    {
        switch (value)
        {
            case BoundLocalAccess or BoundParameterAccess or BoundSelf when Narrowable(value) is var (_, declared) && !ReferenceEquals(declared, value.Type):
                // A checked S? is read as the S inside the Nullable<S>, and an interface or object checked to be an S
                // as the S inside the box (ADR-0055): a copy, which C# can't change in place either.
                return new(value, true, AsDeclared(value) is null
                    ? "gives a copy of the struct once it is checked"
                    : $"gives a copy of the struct when it is used as a '{SymbolDisplay.FormatType(value.Type)}'");
            case BoundLocalAccess { Local.IsReadOnly: true } local:
                return new(local, false, local.Local.Identifier.Parent is ForStatementSyntax
                    ? "is the variable of a 'for' loop and can't change; copy it into a 'var' first"
                    : "is declared with 'let'; declare it with 'var'");
            case BoundLocalAccess or BoundArrayAccess:
                return null;
            case BoundParameterAccess parameter:
                return new(parameter, false, "is a parameter, which can't change; copy it into a 'var' first");
            case BoundSelf self:
                return CanChangeSelf ? null
                    : new(self, false, _method is { MethodKind: MethodKind.PropertyGet }
                        ? "is 'self' in a 'get', which can't change the value"
                        : "is 'self' in a function without 'var self'; write 'var self' to let the function change the value");
            case BoundFieldAccess field:
                if (field.Field.IsReadOnly && !IsLetFieldInOwnInit(field))
                {
                    return new(field, false, field.Field is SourceFieldSymbol ? "is a 'let' field" : "is a read-only field");
                }
                // A field of an object is in the object; a field of a struct is in the struct.
                return field.Receiver is { Type.IsValueType: true } receiver ? WhyCantChange(receiver) : null;
            case BoundPropertyAccess { Property.ReturnRefKind: RefKind.Ref } or BoundIndexerAccess { Indexer.ReturnRefKind: RefKind.Ref }
                or BoundCall { Method.ReturnRefKind: RefKind.Ref }:
                // Span<T> elements and functions that return 'ref' point to the storage itself.
                return null;
            case BoundPropertyAccess { Property.ReturnRefKind: RefKind.In } or BoundIndexerAccess { Indexer.ReturnRefKind: RefKind.In }
                or BoundCall { Method.ReturnRefKind: RefKind.In }:
                return new(value, false, "is read-only storage ('ref readonly', such as an element of a 'ReadOnlySpan')");
            default:
                // Properties, ordinary indexers (List<T>, dictionaries), calls and the rest give a copy.
                return new(value, true, "is a copy of the struct");
        }
    }

    /// <summary>
    /// <c>self</c> of a struct can change in an <c>init</c>, a <c>set</c> and a <c>var self</c> function; not in a
    /// <c>self</c> function or a <c>get</c> (ADR-0008, ADR-0044).
    /// </summary>
    private bool CanChangeSelf => _method is { IsReadOnly: false };

    /// <summary>A <c>let</c> field is set where it is declared and in an <c>init</c> of its type, through <c>self</c> (ADR-0006).</summary>
    private bool IsLetFieldInOwnInit(BoundFieldAccess field) =>
        _method is { MethodKind: MethodKind.Constructor } && ReferenceEquals(field.Field.ContainingType, _containingType)
        && field.Receiver is BoundSelf && field.Field is SourceFieldSymbol;

    /// <summary>
    /// Reports when <paramref name="action"/> (setting a field or property, calling a <c>var self</c> function)
    /// would change a struct that can't change here. Values of classes always can: the change is in the object. A
    /// value of a type parameter that isn't known to be a class may be a struct (ADR-0052 decision 5).
    /// </summary>
    private bool CheckCanChange(BoundExpression receiver, string action)
    {
        if (receiver.HasErrors || !MayBeStruct(receiver.Type) || receiver.Type.IsNullable || WhyCantChange(receiver) is not { } why)
        {
            return true;
        }
        Report(why.IsCopy ? DiagnosticDescriptors.ChangesStructCopy : DiagnosticDescriptors.ChangesReadOnlyStruct,
            why.Root.Syntax, action, why.Root.Syntax.ToString(), why.Reason);
        return false;
    }

    // A variable a type check narrowed to a struct (ADR-0055) -----------------------------------------------------

    /// <summary>
    /// The variable as it was declared, when a type check narrowed it to what is or may be a struct: <c>c</c> declared
    /// <c>ICooldown</c>, <c>object</c> or a <c>T</c> and checked with <c>c is Cooldown</c>. Reading it as the struct
    /// takes a copy out of the box, so what the declared type can do is done on the variable itself. Null for any
    /// other value, a checked <c>S?</c> included: that has no other type to be used as.
    /// </summary>
    private static BoundExpression? AsDeclared(BoundExpression? value) =>
        value is not null && Narrowable(value) is var (_, declared) && !value.Type.IsNullable && MayBeStruct(value.Type)
            && !ReferenceEquals(declared.NonNullable, value.Type)
            ? ReadAs(value, declared.NonNullable)
            : null;

    /// <summary>The same variable read as another type.</summary>
    private static BoundExpression ReadAs(BoundExpression variable, TypeSymbol type) => variable switch
    {
        BoundLocalAccess local => new BoundLocalAccess(local.Syntax, local.Local, type),
        BoundParameterAccess parameter => new BoundParameterAccess(parameter.Syntax, parameter.Parameter, type),
        BoundSelf self => new BoundSelf(self.Syntax, type, self.Extension),
        _ => throw new InvalidOperationException($"{variable.GetType().Name} is not a variable."),
    };

    /// <summary>
    /// The function of the variable's declared type that <paramref name="method"/> implements, with the variable read
    /// as that type: <c>c.Tick()</c> on an <c>ICooldown</c> checked to be a <c>Cooldown</c> is <c>ICooldown.Tick</c> on
    /// the object, as it is without the check (ADR-0055). Null when there is none: the struct's own functions.
    /// </summary>
    private (BoundExpression Receiver, MethodSymbol Method)? OnDeclaredType(BoundExpression? receiver, MethodSymbol method)
    {
        if (method.IsStatic || AsDeclared(receiver) is not { } variable)
        {
            return null;
        }
        var found = LookupMembers(variable.Type, method.Name).OfType<MethodSymbol>().Where(m => IsImplementedBy(m, method)).ToList();
        if (Declaring(variable, found) is not { } member)
        {
            return null;
        }
        return (Through(variable, member.ContainingType), member.IsGeneric ? member.Construct(method.TypeArguments) : member);
    }

    /// <summary>The property or indexer of the variable's declared type that <paramref name="property"/> implements, as for a function.</summary>
    private (BoundExpression Receiver, PropertySymbol Property)? OnDeclaredType(BoundExpression? receiver, PropertySymbol property)
    {
        if (property.IsStatic || AsDeclared(receiver) is not { } variable)
        {
            return null;
        }
        var found = LookupMembers(variable.Type, property.Name).OfType<PropertySymbol>().Where(p => IsImplementedBy(p, property)).ToList();
        return Declaring(variable, found) is { } member ? (Through(variable, member.ContainingType), member) : null;
    }

    /// <summary>
    /// The member to use of those found: any of them on an object, which the call goes to through the interface that
    /// declares it. A value of a type parameter keeps its type, as reading it as the interface would box a copy, so
    /// there C# has to find the member without help.
    /// </summary>
    private static T? Declaring<T>(BoundExpression variable, List<T> found) where T : Symbol =>
        found.Count == 1 || variable.Type.IsReferenceType ? found.FirstOrDefault() : null;

    private static BoundExpression Through(BoundExpression variable, NamedTypeSymbol declaring) =>
        variable.Type.IsReferenceType && !ReferenceEquals(variable.Type, declaring) ? ReadAs(variable, declaring) : variable;

    /// <summary>
    /// Whether calling <paramref name="declared"/>, a function of an interface or of <c>object</c>, on the struct runs
    /// <paramref name="method"/>: the same function, one it overrides, or the interface's function it implements.
    /// </summary>
    private static bool IsImplementedBy(MethodSymbol declared, MethodSymbol method)
    {
        if (IsSameMember(declared, method, declared.OriginalDefinition, method.OriginalDefinition))
        {
            return true;
        }
        for (var overridden = method.OriginalDefinition.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
        {
            if (ReferenceEquals(overridden, declared.OriginalDefinition))
            {
                return true;
            }
        }
        return declared.ContainingType.TypeKind == TypeKind.Interface && method.ContainingType.TypeKind == TypeKind.Struct
            && method.Accessibility == Accessibility.Public && method.ReturnRefKind == declared.ReturnRefKind
            && Declarer.SameParameterTypes(method.ConstructedFrom, declared)
            && Conversions.IsSameRuntimeType(method.ReturnType, (declared.IsGeneric ? declared.Construct(method.TypeArguments) : declared).ReturnType)
            && SameOptionalParameters(method, declared)
            && (method.OriginalDefinition is not MetadataMethodSymbol metadata || metadata.Implements(declared.OriginalDefinition));
    }

    /// <summary>
    /// The same for a property or indexer. The interface's has to be readable and settable where the struct's is:
    /// setting one that the interface can only read changes the copy.
    /// </summary>
    private static bool IsImplementedBy(PropertySymbol declared, PropertySymbol property) =>
        IsSameMember(declared, property, declared.OriginalDefinition, property.OriginalDefinition)
        || (declared.ContainingType.TypeKind == TypeKind.Interface && property.ContainingType.TypeKind == TypeKind.Struct
            && property.Accessibility == Accessibility.Public && property.ReturnRefKind == declared.ReturnRefKind
            && ReferenceEquals(property.Type, declared.Type)
            && (declared.HasGetter || !property.HasGetter) && (declared.HasSetter || !property.HasSetter)
            && property.Parameters.Length == declared.Parameters.Length
            && property.Parameters.Zip(declared.Parameters).All(p => p.First.RefKind == p.Second.RefKind && Conversions.IsSameRuntimeType(p.First.Type, p.Second.Type))
            && (property.OriginalDefinition is not MetadataPropertySymbol metadata || metadata.Implements(declared.OriginalDefinition)));

    private static bool IsSameMember(Symbol a, Symbol b, Symbol definitionA, Symbol definitionB) =>
        ReferenceEquals(definitionA, definitionB) && ReferenceEquals(ContainingTypeOf(a), ContainingTypeOf(b));

    /// <summary>
    /// The same parameters can be left out, with the same values: C# fills them in from the function called. A Nyxel
    /// function that implements another has its default values (ADR-0052); a C# one can differ.
    /// </summary>
    private static bool SameOptionalParameters(MethodSymbol method, MethodSymbol declared) =>
        method.OriginalDefinition is SourceMethodSymbol
        || method.Parameters.Zip(declared.Parameters).All(p => p.First.IsParams == p.Second.IsParams
            && p.First.HasDefaultValue == p.Second.HasDefaultValue && Equals(p.First.DefaultValue, p.Second.DefaultValue));

    /// <summary>The arguments of a call for the interface's function instead: its parameters, by its names.</summary>
    private static ImmutableArray<BoundArgument> ForParameters(ImmutableArray<BoundArgument> arguments, ImmutableArray<ParameterSymbol> parameters) =>
        [.. arguments.Select(a => new BoundArgument(parameters[a.Parameter.Ordinal], a.Value, a.Name is null ? null : parameters[a.Parameter.Ordinal].Name))];

    // Checks -------------------------------------------------------------------------------------------------------

    /// <summary>A struct, or a type parameter that could be one: not known to be a reference type.</summary>
    private static bool MayBeStruct(TypeSymbol type) => type.IsValueType || type is TypeParameterSymbol { IsReferenceType: false };

    /// <summary>
    /// A Nyxel <c>var self</c> function changes the struct it is called on (ADR-0008), also through an interface on a
    /// value of a type parameter (ADR-0052 decision 5).
    /// </summary>
    private bool CheckVarSelfCall(BoundCall call) =>
        call is not { Method.ChangesSelf: true, Receiver: { } receiver }
        || CheckCanChange(receiver, $"Calling '{call.Method.Name}', a 'var self' function,");

    /// <summary>
    /// A C# struct method that isn't <c>readonly</c>, called for no value: that can only be for changing the struct,
    /// so it must be called where the struct can change (ADR-0032 decision 3). With its value used, it is called on a
    /// copy as in C#. A .NET interface's function on a value of a type parameter that may be a struct is the same
    /// (ADR-0052 decision 5): the interface doesn't say whether it changes the value.
    /// </summary>
    private void CheckUnusedCall(BoundCall call)
    {
        if (call is not { Method: { IsStatic: false, IsReadOnly: false } method, Receiver: { } receiver } || method.OriginalDefinition is SourceMethodSymbol)
        {
            return;
        }
        if (method.ContainingType.TypeKind == TypeKind.Struct)
        {
            CheckCanChange(receiver, $"Calling '{method.Name}' without using its value (C# doesn't mark it 'readonly', so it may change the struct)");
        }
        else if (method.ContainingType.TypeKind == TypeKind.Interface && receiver.Type is TypeParameterSymbol typeParameter && MayBeStruct(typeParameter))
        {
            CheckCanChange(receiver, $"Calling '{method.Name}' without using its value ('{typeParameter.Name}' may be a struct, and the .NET interface doesn't say whether it changes it)");
        }
    }
}
