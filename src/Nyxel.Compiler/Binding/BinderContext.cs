using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

/// <summary>
/// What every part of binding shares: the symbols of the compilation, where diagnostics go, the scope of each file
/// and the values of constants.
/// </summary>
internal sealed class BinderContext(SymbolTable table, DiagnosticBag diagnostics)
{
    private ConstantEvaluator? _constants;
    private ZeroValues? _zeros;

    public SymbolTable Table => table;

    public DiagnosticBag Diagnostics => diagnostics;

    /// <summary>The scope of each file, filled in by the import pass.</summary>
    public Dictionary<SyntaxTree, ImportScope> Scopes { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Every <c>extension</c> block of the program, filled in by the declaration pass: for saying which <c>import</c> is missing.</summary>
    public List<SourceNamedTypeSymbol> SourceExtensions { get; } = [];

    public ConstantEvaluator Constants => _constants ??= new ConstantEvaluator(this);

    /// <summary>Which types take all zeros, .NET's default value, as a value (ADR-0057).</summary>
    public ZeroValues Zeros => _zeros ??= new ZeroValues(this);

    public NamedTypeSymbol GetSpecialType(SpecialType type) => table.GetSpecialType(type);

    public NamedTypeSymbol Void => table.GetSpecialType(SpecialType.System_Void);

    public NamedTypeSymbol Bool => table.GetSpecialType(SpecialType.System_Boolean);

    public NamedTypeSymbol Int => table.GetSpecialType(SpecialType.System_Int32);

    public NamedTypeSymbol String => table.GetSpecialType(SpecialType.System_String);

    // Constraints of written types ---------------------------------------------------------------------------
    //
    // Pool<Slime> must satisfy the constraints of Pool's type parameter. Types written in declarations are checked
    // once every type has its constraints, base types and members, since new() and unmanaged look at those (pass 4);
    // the ones in bodies at once.

    private List<(NamedTypeSymbol Type, SyntaxTree Tree, SyntaxNode Location)>? _pendingConstraintChecks = [];

    /// <summary>Checks the type arguments of a generic type written in the source, now or once every member is declared.</summary>
    public void CheckConstraints(NamedTypeSymbol constructed, SyntaxTree tree, SyntaxNode location)
    {
        if (_pendingConstraintChecks is { } pending)
        {
            pending.Add((constructed, tree, location));
            return;
        }
        var definition = constructed.OriginalDefinition;
        var (parameters, arguments) = (definition.AllTypeParameters, constructed.AllTypeArguments);
        var map = (constructed as ConstructedNamedTypeSymbol)?.TypeMap;
        if (Binding.Constraints.Problem(parameters, arguments, t => map?.Substitute(t) ?? t, Zeros) is var (parameter, argument, reason))
        {
            Report(DiagnosticDescriptors.ConstraintNotSatisfied, tree, location, SymbolDisplay.FormatType(argument), parameter.Name, SymbolDisplay.FormatType(definition), reason);
        }
        else if (Binding.Constraints.NullableArgumentProblem(parameters, arguments) is var (nullParameter, nullArgument))
        {
            Report(DiagnosticDescriptors.ConstraintNotSatisfied, tree, location, SymbolDisplay.FormatType(nullArgument), nullParameter.Name, SymbolDisplay.FormatType(definition),
                Binding.Constraints.NullableArgumentReason(nullParameter, nullArgument));
        }
    }

    /// <summary>Every type has its members (after pass 4): the checks that waited for them run.</summary>
    public void MembersDeclared()
    {
        var pending = _pendingConstraintChecks ?? [];
        _pendingConstraintChecks = null;
        foreach (var (type, tree, location) in pending)
        {
            CheckConstraints(type, tree, location);
        }
    }

    public void Report(DiagnosticDescriptor descriptor, SyntaxTree tree, SyntaxNode node, params object[] args)
    {
        if (_trial is not null)
        {
            _trial.Count++;
            return;
        }
        diagnostics.Report(descriptor, new Location(tree.Text, node.Span), args);
    }

    // Trial binding --------------------------------------------------------------------------------------------
    //
    // A lambda passed to an overloaded function is bound once for each candidate's parameter types, to see whether
    // it fits and what it returns (C#'s rules, docs/design/semantic-analysis.md). Those bindings are trials: their
    // diagnostics are counted, not reported. The lambda is bound again for real with the overload chosen.

    private TrialDiagnostics? _trial;

    private sealed class TrialDiagnostics
    {
        public int Count { get; set; }
    }

    /// <summary>Runs <paramref name="bind"/> as a trial: whether it reported errors, and nothing reported.</summary>
    public (T Result, bool HasErrors) Trial<T>(Func<T> bind)
    {
        var outer = _trial;
        _trial = new TrialDiagnostics();
        try
        {
            var result = bind();
            return (result, _trial.Count > 0);
        }
        finally
        {
            _trial = outer;
        }
    }

    /// <summary>
    /// Runs <paramref name="bind"/> for real even inside a trial: for work that is kept and reports its problems
    /// once, such as the value of a constant (<see cref="ConstantEvaluator"/>).
    /// </summary>
    public T NotTrial<T>(Func<T> bind)
    {
        var outer = _trial;
        _trial = null;
        try
        {
            return bind();
        }
        finally
        {
            _trial = outer;
        }
    }

    /// <summary>The type a keyword such as <c>int</c> names (ADR-0007).</summary>
    public NamedTypeSymbol? GetPredefinedType(SyntaxKind keyword)
    {
        SpecialType type = keyword switch
        {
            SyntaxKind.BoolKeyword => SpecialType.System_Boolean,
            SyntaxKind.ByteKeyword => SpecialType.System_Byte,
            SyntaxKind.SByteKeyword => SpecialType.System_SByte,
            SyntaxKind.ShortKeyword => SpecialType.System_Int16,
            SyntaxKind.UShortKeyword => SpecialType.System_UInt16,
            SyntaxKind.IntKeyword => SpecialType.System_Int32,
            SyntaxKind.UIntKeyword => SpecialType.System_UInt32,
            SyntaxKind.LongKeyword => SpecialType.System_Int64,
            SyntaxKind.ULongKeyword => SpecialType.System_UInt64,
            SyntaxKind.FloatKeyword => SpecialType.System_Single,
            SyntaxKind.DoubleKeyword => SpecialType.System_Double,
            SyntaxKind.DecimalKeyword => SpecialType.System_Decimal,
            SyntaxKind.CharKeyword => SpecialType.System_Char,
            SyntaxKind.StringKeyword => SpecialType.System_String,
            SyntaxKind.ObjectKeyword => SpecialType.System_Object,
            _ => SpecialType.None,
        };
        return type == SpecialType.None ? null : table.GetSpecialType(type);
    }
}
