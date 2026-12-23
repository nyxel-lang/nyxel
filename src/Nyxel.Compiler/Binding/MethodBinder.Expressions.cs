using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Nyxel.Compiler.Diagnostics;
using Nyxel.Compiler.Symbols;
using Nyxel.Compiler.Syntax;
using SpecialType = Microsoft.CodeAnalysis.SpecialType;

namespace Nyxel.Compiler.Binding;

internal sealed partial class MethodBinder
{
    /// <summary>
    /// Binds an expression that may also be a type, a namespace or a function name (the left of <c>.</c>, the
    /// function of a call). <paramref name="expected"/> is the type the position wants, which decides the type of
    /// number literals (ADR-0007, ADR-0013); the caller still converts the result.
    /// </summary>
    private BoundExpression BindExpression(ExpressionSyntax syntax, TypeSymbol? expected)
    {
        if (syntax.GetFirstToken().IsMissing && syntax.GetLastToken().IsMissing)
        {
            return Bad(syntax);
        }
        if (IsLiteralOnly(syntax))
        {
            return BindLiteralOnly(syntax, expected);
        }
        switch (syntax)
        {
            case LiteralExpressionSyntax literal:
                return BindLiteral(literal);
            case InterpolatedStringExpressionSyntax interpolated:
                return BindInterpolatedString(interpolated);
            case IdentifierNameSyntax name:
                return BindName(name);
            case InstanceExpressionSyntax { Kind: SyntaxKind.SuperExpression } super:
                return BindSuper(super);
            case InstanceExpressionSyntax { Kind: SyntaxKind.SelfExpression } self:
                if (_initCallInProgress is { } initCall)
                {
                    Report(DiagnosticDescriptors.SelfInInitCall, self, initCall, "self");
                    return Bad(self);
                }
                if (!HasSelf)
                {
                    Report(DiagnosticDescriptors.SelfNotAvailable, self);
                    return Bad(self);
                }
                if (_function.IsLambda && (_containingType.TypeKind == TypeKind.Struct || _method is { ContainingType.IsExtension: true, HasVarSelf: true }))
                {
                    // As in C# (CS1673, and CS1628 for the 'ref' receiver of a 'var self' extension): the lambda may
                    // outlive the call, and the struct it was called on.
                    Report(DiagnosticDescriptors.SelfInStructLambda, self);
                    return Bad(self);
                }
                if (_containingType.IsExtension)
                {
                    return new BoundSelf(self, TypeAtThisPoint(_containingType, _containingType.SelfType), _containingType);
                }
                return new BoundSelf(self, _containingType);
            case ParenthesizedExpressionSyntax parenthesized:
                return BindExpression(parenthesized.Expression, expected);
            case MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax when DeepestConditional(syntax) is { } conditional:
                return BindConditionalAccess(syntax, conditional);
            case MemberAccessExpressionSyntax memberAccess:
                return BindMemberAccess(memberAccess);
            case InvocationExpressionSyntax invocation:
                return BindInvocation(invocation);
            case ElementAccessExpressionSyntax elementAccess:
                return BindElementAccess(elementAccess);
            case ObjectCreationExpressionSyntax creation:
                return BindObjectCreation(creation);
            case UnaryExpressionSyntax { Kind: SyntaxKind.LogicalNotExpression }:
                return BindLogical(syntax);
            case UnaryExpressionSyntax { Kind: SyntaxKind.UnaryMinusExpression or SyntaxKind.UnaryPlusExpression or SyntaxKind.BitwiseNotExpression } unary:
                return BindUnary(unary, expected);
            case BinaryExpressionSyntax { Kind: SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression }:
                return BindLogical(syntax);
            case BinaryExpressionSyntax { Kind: SyntaxKind.CoalesceExpression } coalesce:
                return BindCoalesce(coalesce);
            case BinaryExpressionSyntax { Kind: SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression } equality when IsNullLiteral(equality.Left) || IsNullLiteral(equality.Right):
                return BindNullCheck(equality, IsNullLiteral(equality.Right) ? equality.Left : equality.Right, equality.Kind == SyntaxKind.EqualsExpression);
            case BinaryExpressionSyntax binary:
                return BindBinary(binary, expected);
            case IsExpressionSyntax isExpression:
                return BindIs(isExpression);
            case AsExpressionSyntax asExpression:
                return BindAs(asExpression);
            case MatchExpressionSyntax match:
                return BindMatchExpression(match, expected);
            case LambdaExpressionSyntax lambda:
                return BindLambda(lambda, expected);
            case TypeSyntax type:
                return new BoundTypeExpression(type, _scope.BindType(type));
            default:
                return NotSupported(syntax, Describe(syntax));
        }
    }

    // Literals -------------------------------------------------------------------------------------------------

    private BoundExpression BindLiteral(LiteralExpressionSyntax syntax) => syntax.Kind switch
    {
        SyntaxKind.StringLiteralExpression => new BoundLiteral(syntax, syntax.Token.Value as string ?? "", _context.String),
        SyntaxKind.CharacterLiteralExpression => new BoundLiteral(syntax, syntax.Token.Value as char? ?? '\0', _context.GetSpecialType(SpecialType.System_Char)),
        SyntaxKind.TrueLiteralExpression => new BoundLiteral(syntax, true, _context.Bool),
        SyntaxKind.FalseLiteralExpression => new BoundLiteral(syntax, false, _context.Bool),
        SyntaxKind.NullLiteralExpression => new BoundLiteral(syntax, null, NullTypeSymbol.Instance),
        _ => NotSupported(syntax, Describe(syntax)),
    };

    /// <summary>
    /// Numbers and arithmetic of numbers only (<c>-1</c>, <c>1.5 * 2</c>): typed by the position (ADR-0013). With an
    /// expected numeric type, every literal has that type, so <c>let x: float = 1.5 * 2</c> is a float 3; without
    /// one, whole numbers are <c>int</c> (or the next type that holds them) and a decimal makes it <c>double</c>, as
    /// in C#. Dividing whole numbers stays whole-number division as in C#, so doing it inside a decimal calculation
    /// (<c>let x: float = 1 / 2</c>) is an error rather than a silent 0 (ADR-0038). Their remainder loses nothing, so
    /// <c>let x: float = 7 % 2</c> is C#'s 1 (ADR-0060). The value is folded here, which also catches values out of
    /// range.
    /// </summary>
    private BoundExpression BindLiteralOnly(ExpressionSyntax syntax, TypeSymbol? expected)
    {
        TypeSymbol type;
        if (expected is { } target && IsLiteralTarget(target.SpecialType))
        {
            if (Conversions.IsIntegral(target.SpecialType) && FirstDecimalLiteral(syntax) is { } decimalLiteral)
            {
                Report(DiagnosticDescriptors.DecimalLiteralForInteger, decimalLiteral, decimalLiteral.Token.Text, SymbolDisplay.FormatType(target));
                return Bad(syntax);
            }
            type = target;
        }
        else if (FirstDecimalLiteral(syntax) is not null)
        {
            type = _context.GetSpecialType(SpecialType.System_Double);
        }
        else
        {
            var largest = syntax.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>().Select(l => l.Token.Value as ulong? ?? 0).DefaultIfEmpty().Max();
            // As in C# (ADR-0007): int, or the first of uint, long, ulong that holds the value.
            type = _context.GetSpecialType(largest <= int.MaxValue ? SpecialType.System_Int32
                : largest <= uint.MaxValue ? SpecialType.System_UInt32
                : largest <= long.MaxValue ? SpecialType.System_Int64
                : SpecialType.System_UInt64);
        }

        if (!Conversions.IsIntegral(type.SpecialType) && IntegerLiteralDivision(syntax) is { } division)
        {
            Report(DiagnosticDescriptors.IntegerLiteralDivisionInDecimal, division, division.ToString(), DecimalDivisionSuggestion(division));
            return Bad(syntax);
        }

        var value = Fold(syntax, type.SpecialType);
        return value is null ? Bad(syntax) : new BoundLiteral(syntax, value, type);
    }

    private static bool IsLiteralTarget(SpecialType type) => Conversions.IsNumeric(type) && type != SpecialType.System_Char;

    /// <summary>The first <c>/</c> in a literal-only expression whose both sides are whole numbers.</summary>
    private static BinaryExpressionSyntax? IntegerLiteralDivision(ExpressionSyntax syntax) =>
        syntax.DescendantNodesAndSelf().OfType<BinaryExpressionSyntax>().FirstOrDefault(binary =>
            binary.Kind == SyntaxKind.DivideExpression && IsWholeNumbersOnly(binary));

    private static bool IsWholeNumbersOnly(ExpressionSyntax syntax) => FirstDecimalLiteral(syntax) is null;

    /// <summary>The same division with one side written as a decimal: <c>1.0 / 2</c>.</summary>
    private static string DecimalDivisionSuggestion(BinaryExpressionSyntax division)
    {
        var left = division.Left.ToString();
        var right = division.Right.ToString();
        return division.Left is LiteralExpressionSyntax leftLiteral && IsPlainDigits(leftLiteral.Token.Text) ? $"{left}.0 / {right}"
            : division.Right is LiteralExpressionSyntax rightLiteral && IsPlainDigits(rightLiteral.Token.Text) ? $"{left} / {right}.0"
            : $"{left} * 1.0 / {right}";
    }

    /// <summary>
    /// A whole-number calculation with a <c>/</c> in it that is about to become a <c>float</c>, <c>double</c> or
    /// <c>decimal</c> without anyone asking (ADR-0042): <c>let ratio: float = kills / total</c> has already dropped
    /// the fraction. Reported with the two ways to say which was meant: convert a side first, or convert the result
    /// with <c>as</c>. The same check for literals alone is NYX2054 (ADR-0038).
    /// </summary>
    private bool ReportIntegerDivisionAsDecimal(BoundExpression expression, TypeSymbol target)
    {
        var targetType = target.NonNullable;
        var isDecimal = Conversions.IsFloating(targetType.SpecialType) || targetType.SpecialType == SpecialType.System_Decimal;
        if (!isDecimal || !Conversions.IsIntegral(expression.Type.SpecialType)
            || IntegerDivisionIn(expression) is not { Syntax: BinaryExpressionSyntax division })
        {
            return false;
        }
        var typeName = SymbolDisplay.FormatType(targetType);
        Report(DiagnosticDescriptors.IntegerDivisionAsDecimal, division, division.ToString(), typeName, DecimalDivisionSuggestion(division, typeName), expression.Syntax.ToString());
        return true;
    }

    /// <summary>
    /// The <c>/</c> of two whole numbers whose result reaches this expression through whole-number arithmetic only
    /// (<c>a / b</c>, <c>a / b * 100</c>, <c>-(a / b)</c>). A call, an <c>as</c>, a shift or anything else in between
    /// shows the whole number is wanted.
    /// </summary>
    private static BoundBinary? IntegerDivisionIn(BoundExpression expression) => expression switch
    {
        BoundBinary { OperatorKind: BinaryOperatorKind.Divide } division when Conversions.IsIntegral(division.Type.SpecialType) => division,
        BoundBinary { OperatorKind: BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply or BinaryOperatorKind.Modulo } binary
            when Conversions.IsIntegral(binary.Type.SpecialType) => IntegerDivisionIn(binary.Left) ?? IntegerDivisionIn(binary.Right),
        BoundUnary { OperatorKind: UnaryOperatorKind.Negate or UnaryOperatorKind.Plus } unary => IntegerDivisionIn(unary.Operand),
        BoundConversion { IsExplicit: false, ConversionKind: ConversionKind.ImplicitNumeric } conversion => IntegerDivisionIn(conversion.Operand),
        _ => null,
    };

    /// <summary>The division with one side made a decimal first: <c>10.0 / count</c>, <c>count / 2.0</c>, <c>kills as float / total</c>.</summary>
    private static string DecimalDivisionSuggestion(BinaryExpressionSyntax division, string typeName)
    {
        var left = division.Left.ToString();
        var right = division.Right.ToString();
        if (division.Left is LiteralExpressionSyntax leftLiteral && IsPlainDigits(leftLiteral.Token.Text))
        {
            return $"{left}.0 / {right}";
        }
        if (division.Right is LiteralExpressionSyntax rightLiteral && IsPlainDigits(rightLiteral.Token.Text))
        {
            return $"{left} / {right}.0";
        }
        // 'as' binds tighter than '*' and '/' (ADR-0014), so only a calculation on the left needs parentheses.
        return division.Left is BinaryExpressionSyntax ? $"({left}) as {typeName} / {right}" : $"{left} as {typeName} / {right}";
    }

    private static bool IsPlainDigits(string text) => text.All(c => char.IsAsciiDigit(c) || c == '_');

    private static bool IsLiteralOnly(ExpressionSyntax syntax) => syntax switch
    {
        LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } => true,
        ParenthesizedExpressionSyntax parenthesized => IsLiteralOnly(parenthesized.Expression),
        UnaryExpressionSyntax { Kind: SyntaxKind.UnaryMinusExpression or SyntaxKind.UnaryPlusExpression } unary => IsLiteralOnly(unary.Operand),
        BinaryExpressionSyntax
        {
            Kind: SyntaxKind.AddExpression or SyntaxKind.SubtractExpression or SyntaxKind.MultiplyExpression
            or SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression
        } binary => IsLiteralOnly(binary.Left) && IsLiteralOnly(binary.Right),
        _ => false,
    };

    private static LiteralExpressionSyntax? FirstDecimalLiteral(ExpressionSyntax syntax) =>
        syntax.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>().FirstOrDefault(l => l.Token.Value is double);

    /// <summary>The value of a literal-only expression in <paramref name="type"/>; null after a reported problem.</summary>
    private object? Fold(ExpressionSyntax syntax, SpecialType type)
    {
        if (Conversions.IsIntegral(type))
        {
            if (FoldInteger(syntax) is not { } integer)
            {
                return null;
            }
            if (!FitsIntegral(integer, type))
            {
                Report(DiagnosticDescriptors.ConstantOutOfRange, syntax, integer.ToString(CultureInfo.InvariantCulture), SymbolDisplay.Keyword(type)!);
                return null;
            }
            return ConstantFolder.ToIntegral(integer, type);
        }
        if (type == SpecialType.System_Decimal)
        {
            try
            {
                return FoldDecimal(syntax);
            }
            catch (OverflowException)
            {
                Report(DiagnosticDescriptors.ConstantOutOfRange, syntax, syntax.ToString(), "decimal");
                return null;
            }
        }
        var single = type == SpecialType.System_Single;
        if (FoldFloating(syntax, single) is not { } floating)
        {
            return null;
        }
        if (double.IsInfinity(floating))
        {
            Report(DiagnosticDescriptors.ConstantOutOfRange, syntax, syntax.ToString(), single ? "float" : "double");
            return null;
        }
        return single ? (float)floating : (object)floating;
    }

    private BigInteger? FoldInteger(ExpressionSyntax syntax)
    {
        switch (syntax)
        {
            case LiteralExpressionSyntax literal:
                return literal.Token.Value is ulong value ? new BigInteger(value) : null;
            case ParenthesizedExpressionSyntax parenthesized:
                return FoldInteger(parenthesized.Expression);
            case UnaryExpressionSyntax unary:
                return FoldInteger(unary.Operand) is { } operand ? (unary.Kind == SyntaxKind.UnaryMinusExpression ? -operand : operand) : null;
            case BinaryExpressionSyntax binary:
                if (FoldInteger(binary.Left) is not { } left || FoldInteger(binary.Right) is not { } right)
                {
                    return null;
                }
                if (binary.Kind is SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression && right.IsZero)
                {
                    Report(DiagnosticDescriptors.ConstantDivisionByZero, binary);
                    return null;
                }
                // BigInteger divides toward zero and keeps the sign of the dividend, as C# does.
                return binary.Kind switch
                {
                    SyntaxKind.AddExpression => left + right,
                    SyntaxKind.SubtractExpression => left - right,
                    SyntaxKind.MultiplyExpression => left * right,
                    SyntaxKind.DivideExpression => BigInteger.Divide(left, right),
                    _ => BigInteger.Remainder(left, right),
                };
            default:
                return null;
        }
    }

    private double? FoldFloating(ExpressionSyntax syntax, bool single)
    {
        switch (syntax)
        {
            case LiteralExpressionSyntax literal:
                double? value = literal.Token.Value switch
                {
                    ulong integer => single ? (float)integer : integer,
                    double number when single => float.Parse(LiteralText(literal), NumberStyles.Float, CultureInfo.InvariantCulture),
                    double number => number,
                    _ => null,
                };
                return value;
            case ParenthesizedExpressionSyntax parenthesized:
                return FoldFloating(parenthesized.Expression, single);
            case UnaryExpressionSyntax unary:
                return FoldFloating(unary.Operand, single) is { } operand ? (unary.Kind == SyntaxKind.UnaryMinusExpression ? -operand : operand) : null;
            case BinaryExpressionSyntax { Kind: SyntaxKind.ModuloExpression } remainder when IsWholeNumbersOnly(remainder):
                // Calculated as whole numbers and converted, as in C#: a float doesn't hold every one (16777217 % 2).
                return FoldInteger(remainder) is { } integerRemainder ? (single ? (float)integerRemainder : (double)integerRemainder) : null;
            case BinaryExpressionSyntax binary:
                if (FoldFloating(binary.Left, single) is not { } left || FoldFloating(binary.Right, single) is not { } right)
                {
                    return null;
                }
                var result = binary.Kind switch
                {
                    SyntaxKind.AddExpression => left + right,
                    SyntaxKind.SubtractExpression => left - right,
                    SyntaxKind.MultiplyExpression => left * right,
                    SyntaxKind.DivideExpression => left / right,
                    _ => left % right,
                };
                return single ? (float)result : result;
            default:
                return null;
        }
    }

    /// <summary>In <c>decimal</c>, which has every whole number a literal can be; null after a reported division by zero.</summary>
    private decimal? FoldDecimal(ExpressionSyntax syntax)
    {
        switch (syntax)
        {
            case LiteralExpressionSyntax { Token.Value: ulong integer }:
                return integer;
            case LiteralExpressionSyntax literal:
                return decimal.Parse(LiteralText(literal), NumberStyles.Float, CultureInfo.InvariantCulture);
            case ParenthesizedExpressionSyntax parenthesized:
                return FoldDecimal(parenthesized.Expression);
            case UnaryExpressionSyntax unary:
                return FoldDecimal(unary.Operand) is { } operand ? (unary.Kind == SyntaxKind.UnaryMinusExpression ? -operand : operand) : null;
            case BinaryExpressionSyntax binary:
                if (FoldDecimal(binary.Left) is not { } left || FoldDecimal(binary.Right) is not { } right)
                {
                    return null;
                }
                if (binary.Kind is SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression && right == 0)
                {
                    Report(DiagnosticDescriptors.ConstantDivisionByZero, binary);
                    return null;
                }
                return binary.Kind switch
                {
                    SyntaxKind.AddExpression => left + right,
                    SyntaxKind.SubtractExpression => left - right,
                    SyntaxKind.MultiplyExpression => left * right,
                    SyntaxKind.DivideExpression => left / right,
                    _ => left % right,
                };
            default:
                return null;
        }
    }

    private static string LiteralText(LiteralExpressionSyntax literal) => literal.Token.Text.Replace("_", "", StringComparison.Ordinal);

    /// <summary>Whether a whole-number literal's value fits an integer type; never <c>char</c>, which a number literal can't be.</summary>
    private static bool FitsIntegral(BigInteger value, SpecialType type) => Conversions.IsWholeNumber(type) && ConstantFolder.Fits(value, type);

    /// <summary>
    /// A literal-only operand next to a value of <paramref name="otherType"/> (ADR-0013): it takes the other
    /// operand's type, except that a decimal next to a whole number makes the operation floating, in the expected
    /// type when that is floating and in <c>double</c> otherwise.
    /// </summary>
    private BoundExpression BindLiteralOperand(ExpressionSyntax literal, TypeSymbol otherType, TypeSymbol? expected, bool arithmetic)
    {
        // Next to a float?, a literal is a float: 'f == 0.5' compares floats (ADR-0041).
        otherType = otherType.NonNullable;
        if (otherType.IsError)
        {
            return BindLiteralOnly(literal, null);
        }
        if (Conversions.IsIntegral(otherType.SpecialType) && FirstDecimalLiteral(literal) is not null)
        {
            var floating = arithmetic && expected is { } wanted && IsLiteralTarget(wanted.SpecialType)
                ? wanted
                : _context.GetSpecialType(SpecialType.System_Double);
            return BindLiteralOnly(literal, floating);
        }
        return BindLiteralOnly(literal, IsLiteralTarget(otherType.SpecialType) ? otherType : null);
    }

    private BoundExpression BindInterpolatedString(InterpolatedStringExpressionSyntax syntax)
    {
        var parts = ImmutableArray.CreateBuilder<BoundInterpolationPart>();
        foreach (var content in syntax.Contents)
        {
            switch (content)
            {
                case InterpolatedStringTextSyntax text:
                    parts.Add(new BoundInterpolationPart(text.TextToken.Value as string ?? "", null, null, null));
                    break;
                case InterpolationSyntax hole:
                    var value = BindValue(hole.Expression);
                    var alignment = hole.AlignmentClause is { } clause ? Convert(BindValue(clause.Value, _context.Int), _context.Int) : null;
                    var format = hole.FormatClause is { FormatStringToken.IsMissing: false } formatClause ? formatClause.FormatStringToken.Text : null;
                    parts.Add(new BoundInterpolationPart(null, value, alignment, format));
                    break;
            }
        }
        return new BoundInterpolatedString(syntax, parts.ToImmutable(), _context.String);
    }

    // Names and members ------------------------------------------------------------------------------------------

    /// <summary>
    /// A name without a receiver: a local or parameter (ADR-0008), or else a type or namespace. A member of the type
    /// written without <c>self.</c> or the type name gets a diagnostic that says which to write.
    /// </summary>
    private BoundExpression BindName(IdentifierNameSyntax syntax)
    {
        if (syntax.Identifier.IsMissing)
        {
            return Bad(syntax);
        }
        var name = syntax.Identifier.Text;
        switch (LookupLocal(name))
        {
            case LocalSymbol local:
                return new BoundLocalAccess(syntax, local, TypeAtThisPoint(local, local.Type));
            case ParameterSymbol parameter:
                return new BoundParameterAccess(syntax, parameter, TypeAtThisPoint(parameter, parameter.Type));
        }
        switch (_scope.LookupTypeOrNamespace(name, 0, syntax))
        {
            case TypeSymbol type:
                return new BoundTypeExpression(syntax, type);
            case NamespaceSymbol ns:
                return new BoundNamespaceExpression(syntax, ns);
        }
        if (LookupMembers(_containingType, name).FirstOrDefault() is { } member)
        {
            // An extension's static members are written after the type it extends: Vector3.FromAngle (ADR-0014).
            var owner = _containingType.IsExtension ? SymbolDisplay.FormatType(_containingType.SelfType) : _containingType.Name;
            var receiver = !IsStatic(member) ? "self" : _containingType.IsExtension ? owner : SymbolDisplay.FormatType(_containingType);
            Report(DiagnosticDescriptors.MemberNeedsReceiver, syntax, name, owner, receiver);
            return Bad(syntax);
        }
        if (NamedInit(_containingType, name, inherited: true) is { } namedInit)
        {
            Report(DiagnosticDescriptors.NamedInitWithoutNew, syntax, $"{SymbolDisplay.FormatType(namedInit.ContainingType)}.{name}");
            return Bad(syntax);
        }
        // Pool where only Pool<T> exists: inside it, its static members are Pool<T>'s (ADR-0053).
        if (_scope.ReportTypeArgumentCount(name, 0, syntax))
        {
            return Bad(syntax);
        }
        Report(DiagnosticDescriptors.UndefinedName, syntax, name);
        return Bad(syntax);
    }

    private BoundExpression BindMemberAccess(MemberAccessExpressionSyntax syntax)
    {
        // The receiver of 'a?.B' is in place already: a placeholder for 'a' without null (BindConditionalAccess).
        BoundExpression receiver = syntax.Kind == SyntaxKind.ConditionalMemberAccessExpression && _conditionalReceivers.TryGetValue(syntax, out var conditional)
            ? conditional
            : BindExpression(syntax.Expression, null);
        if (syntax.Name.Identifier.IsMissing)
        {
            return Bad(syntax, receiver);
        }
        var name = syntax.Name.Identifier.Text;
        var typeArguments = syntax.Name is GenericNameSyntax generic ? [.. generic.TypeArgumentList.Arguments.Select(_scope.BindType)] : ImmutableArray<TypeSymbol>.Empty;
        var invoked = syntax.Parent is InvocationExpressionSyntax invocation && ReferenceEquals(invocation.Expression, syntax);
        switch (receiver)
        {
            case BoundNamespaceExpression ns:
                if (ns.Namespace.GetTypes(name).FirstOrDefault(t => t.Arity == typeArguments.Length) is { } type)
                {
                    return new BoundTypeExpression(syntax, typeArguments.Length == 0 ? type : typeArguments.Any(a => a.IsError) ? ErrorTypeSymbol.Instance : type.Construct(typeArguments));
                }
                if (typeArguments.Length == 0 && ns.Namespace.GetNamespace(name) is { } child)
                {
                    return new BoundNamespaceExpression(syntax, child);
                }
                Report(DiagnosticDescriptors.MemberNotFound, syntax.Name, name, ns.Namespace.FullName);
                return Bad(syntax);
            case BoundMethodGroup group:
                Report(DiagnosticDescriptors.FunctionIsNotValue, syntax.Expression, group.Name);
                return Bad(syntax);
            case { HasErrors: true }:
                return Bad(syntax, receiver);
            case BoundTypeExpression { Type: TypeParameterSymbol typeParameter }:
                // C# 11's static abstract members of interfaces (T.Zero): not yet (ADR-0052 decision 4).
                return NotSupported(syntax, $"A static member of a type parameter ('{typeParameter.Name}.{name}')");
            case BoundTypeExpression typeReceiver:
                return BindMember(syntax, typeReceiver, name, typeArguments, onType: true, invoked);
            case { Type.IsVoid: true }:
                ReportNoValue(receiver);
                return Bad(syntax);
            case BoundPropertyAccess { Property.HasGetter: false } property:
                Report(DiagnosticDescriptors.PropertyHasNoGetter, syntax.Expression, SymbolDisplay.Format(property.Property));
                return Bad(syntax);
            case { Type: NullTypeSymbol }:
                Report(DiagnosticDescriptors.MemberNotFound, syntax.Name, name, "null");
                return Bad(syntax, receiver);
            case { Type.IsNullable: true }:
                // A T? has no members (ADR-0041), but an extension whose first parameter takes null can be called on
                // it (ADR-0051). The members of an int? are those of the int and of Nullable<int> (.Value).
                if (LookupMembers(receiver.Type.NonNullable, name).IsEmpty
                    && !(receiver.Type.IsValueType && _context.GetSpecialType(SpecialType.System_Nullable_T).GetMembers(name).Any())
                    && BindExtensionMember(syntax, receiver, name, typeArguments, onType: false, invoked) is { } extension)
                {
                    return extension;
                }
                ReportMaybeNull(receiver, syntax.Expression, suggestConditional: true);
                return Bad(syntax, receiver);
            case { Type: TypeParameterSymbol { MayBeNull: true } } when !IsCheckedNotNull(receiver):
                // A value of a T that may be null is checked before its members are used, as a T? is (ADR-0031); an
                // extension can still take it.
                if (LookupMembers(receiver.Type, name).IsEmpty && BindExtensionMember(syntax, receiver, name, typeArguments, onType: false, invoked) is { } maybeNullExtension)
                {
                    return maybeNullExtension;
                }
                ReportMaybeNull(receiver, syntax.Expression, suggestConditional: true);
                return Bad(syntax, receiver);
            default:
                return BindMember(syntax, receiver, name, typeArguments, onType: false, invoked);
        }
    }

    /// <summary>
    /// <c>Type.Name</c> (static members, nested types) or <c>value.Name</c> (instance members). Type arguments written
    /// on a function's name (<c>Array.Empty&lt;int&gt;</c>) leave the generic functions with that many type parameters,
    /// with them in place. Without a member by the name the extensions are looked at, and so they are for a call
    /// (<paramref name="invoked"/>) when no member by the name can be called (ADR-0051).
    /// </summary>
    private BoundExpression BindMember(MemberAccessExpressionSyntax syntax, BoundExpression receiver, string name, ImmutableArray<TypeSymbol> typeArguments, bool onType, bool invoked)
    {
        var members = LookupMembers(receiver.Type, name);
        // C# calls past a field or property that isn't a function: list.Count() is Enumerable.Count(list).
        if (invoked && !onType && !members.IsEmpty && !members.Any(IsInvocable) && ExtensionMethodLayers(name).Any())
        {
            members = [];
        }
        if (members.Length == 0)
        {
            if (BindExtensionMember(syntax, receiver, name, typeArguments, onType, invoked) is { } extension)
            {
                return extension;
            }
            if (!onType && ReportCaseDataAsMember(syntax, receiver.Type, name))
            {
                return Bad(syntax, receiver);
            }
            if (ReportMissingImport(syntax, receiver, name, onType))
            {
                return Bad(syntax, receiver);
            }
            if (onType && NamedInit(receiver.Type, name, inherited: true) is { } namedInit)
            {
                Report(DiagnosticDescriptors.NamedInitWithoutNew, syntax, $"{SymbolDisplay.FormatType(namedInit.ContainingType)}.{name}");
                return Bad(syntax, receiver);
            }
            Report(DiagnosticDescriptors.MemberNotFound, syntax.Name, name, SymbolDisplay.FormatType(receiver.Type));
            return Bad(syntax, receiver);
        }
        if (members.All(m => m is MethodSymbol))
        {
            var methods = members.Cast<MethodSymbol>().ToImmutableArray();
            if (typeArguments.Length > 0)
            {
                methods = [.. methods.Where(m => m.NeedsTypeArguments && m.TypeParameters.Length == typeArguments.Length)];
                if (methods.IsEmpty)
                {
                    ReportTypeArgumentCount(syntax, typeArguments.Length);
                    return Bad(syntax, receiver);
                }
                if (typeArguments.Any(a => a.IsError))
                {
                    return Bad(syntax, receiver);
                }
                methods = [.. methods.Select(m => m.Construct(typeArguments))];
            }
            return new BoundMethodGroup(syntax, receiver, name, methods, typeArguments, mayBeExtension: !onType);
        }
        if (typeArguments.Length > 0 && members[0] is not NamedTypeSymbol)
        {
            ReportTypeArgumentCount(syntax, typeArguments.Length);
            return Bad(syntax, receiver);
        }
        var member = members[0];
        if (!CheckAccessible(member, syntax.Name)
            || (!onType && (!CheckProtectedReceiver(member, receiver, syntax.Name) || !CheckNotAbstractThroughSuper(member, receiver, syntax.Name))))
        {
            return Bad(syntax, receiver);
        }
        if (member is NamedTypeSymbol nested)
        {
            if (!onType)
            {
                Report(DiagnosticDescriptors.StaticMemberOnValue, syntax.Name, name, SymbolDisplay.FormatType(receiver.Type));
                return Bad(syntax, receiver);
            }
            return new BoundTypeExpression(syntax, nested);
        }
        var isStatic = IsStatic(member);
        if (onType && !isStatic)
        {
            Report(DiagnosticDescriptors.InstanceMemberOnType, syntax.Name, name, SymbolDisplay.FormatType(receiver.Type));
            return Bad(syntax, receiver);
        }
        if (!onType && isStatic)
        {
            Report(DiagnosticDescriptors.StaticMemberOnValue, syntax.Name, name, SymbolDisplay.FormatType(ContainingTypeOf(member)!));
            return Bad(syntax, receiver);
        }
        if (member is PropertySymbol read && !CheckGivesNoInvalidZeros(read, syntax))
        {
            return Bad(syntax, receiver);
        }
        var instance = isStatic ? null : receiver;
        return member switch
        {
            SourceEnumCaseSymbol { ContainingType.IsDataEnum: true } @case => EnumCaseValue(syntax, @case),
            FieldSymbol field => new BoundFieldAccess(syntax, instance, field),
            PropertySymbol property => OnDeclaredType(instance, property) is var (variable, declared)
                ? new BoundPropertyAccess(syntax, variable, declared)
                : new BoundPropertyAccess(syntax, instance, property),
            _ => Bad(syntax, receiver),
        };
    }

    /// <summary>
    /// The members named <paramref name="name"/> of a type and its base types. Functions add up through the base
    /// types, leaving out the ones overridden further down; any other member hides those of base types.
    /// </summary>
    private ImmutableArray<Symbol> LookupMembers(TypeSymbol type, string name)
    {
        var methods = new List<MethodSymbol>();
        var types = new List<TypeSymbol>();
        for (TypeSymbol? current = type; current != null; current = current.BaseType)
        {
            types.Add(current);
        }
        if (type.TypeKind == TypeKind.Interface)
        {
            types.AddRange(type.AllInterfaces());
            types.Add(_context.GetSpecialType(SpecialType.System_Object));
        }
        else if (type.TypeKind == TypeKind.TypeParameter)
        {
            // A value of T has the members of its base class (object at least) and of its interfaces (C#).
            types.AddRange(type.AllInterfaces());
        }
        foreach (var current in types)
        {
            // A named init is created with 'new', not found as a member (ADR-0008).
            var members = current.GetMembers(name).Where(m => m is not MethodSymbol { IsNamedInit: true }).ToImmutableArray();
            var others = members.Where(m => m is not MethodSymbol).ToImmutableArray();
            if (others.Length > 0 && methods.Count == 0)
            {
                return others;
            }
            foreach (var method in members.OfType<MethodSymbol>())
            {
                if (!methods.Any(m => Overrides(m, method)))
                {
                    methods.Add(method);
                }
            }
        }
        return [.. methods];

        static bool Overrides(MethodSymbol derived, MethodSymbol baseMethod)
        {
            for (var overridden = derived.OriginalDefinition.OverriddenMethod; overridden != null; overridden = overridden.OverriddenMethod)
            {
                if (ReferenceEquals(overridden, baseMethod.OriginalDefinition))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// The init named <paramref name="name"/> of a type (ADR-0008); with <paramref name="inherited"/> also of its base
    /// types, for diagnostics: named inits aren't inherited (ADR-0027).
    /// </summary>
    private static MethodSymbol? NamedInit(TypeSymbol type, string name, bool inherited)
    {
        for (TypeSymbol? current = type; current is not null; current = inherited ? current.BaseType : null)
        {
            if (current.GetMembers(name).OfType<MethodSymbol>().FirstOrDefault(m => m.IsNamedInit) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary><c>Array.Empty&lt;int, int&gt;</c>, <c>list.Count&lt;int&gt;</c>: nothing by that name takes that many type arguments.</summary>
    private void ReportTypeArgumentCount(MemberAccessExpressionSyntax syntax, int count) =>
        Report(DiagnosticDescriptors.TypeArgumentCount, syntax.Name, $"{syntax.Expression}.{syntax.Name.Identifier.Text}",
            count == 1 ? "1 type argument" : $"{count} type arguments");

    private static bool IsStatic(Symbol member) => member switch
    {
        MethodSymbol method => method.IsStatic,
        FieldSymbol field => field.IsStatic,
        PropertySymbol property => property.IsStatic,
        _ => true,
    };

    private static NamedTypeSymbol? ContainingTypeOf(Symbol member) => member switch
    {
        MethodSymbol method => method.ContainingType,
        FieldSymbol field => field.ContainingType,
        PropertySymbol property => property.ContainingType,
        NamedTypeSymbol type => type.ContainingType,
        _ => null,
    };

    /// <summary>Private members are for their own type, protected ones for derived types too (ADR-0015).</summary>
    private bool CheckAccessible(Symbol member, SyntaxNode location)
    {
        var accessible = IsAccessibleHere(member.Accessibility, ContainingTypeOf(member));
        if (!accessible)
        {
            Report(DiagnosticDescriptors.Inaccessible, location, SymbolDisplay.Format(member), member.Accessibility == Accessibility.Private ? "private" : "protected");
        }
        return accessible;
    }

    /// <summary>Whether code in this type can use something of <paramref name="owner"/> with this visibility (also <c>private set</c>).</summary>
    private bool IsAccessibleHere(Accessibility accessibility, NamedTypeSymbol? owner)
    {
        owner = owner?.OriginalDefinition;
        return accessibility switch
        {
            Accessibility.Private => ReferenceEquals(owner, _containingType),
            Accessibility.Protected => DerivesFrom(_containingType, owner),
            _ => true,
        };
    }

    // Operators ------------------------------------------------------------------------------------------------

    private BoundExpression BindUnary(UnaryExpressionSyntax syntax, TypeSymbol? expected)
    {
        var operatorKind = syntax.Kind switch
        {
            SyntaxKind.UnaryMinusExpression => UnaryOperatorKind.Negate,
            SyntaxKind.UnaryPlusExpression => UnaryOperatorKind.Plus,
            SyntaxKind.BitwiseNotExpression => UnaryOperatorKind.BitwiseNot,
            _ => UnaryOperatorKind.LogicalNot,
        };
        var operand = BindValue(syntax.Operand, expected);
        return ResolveUnary(syntax, operatorKind, operand);
    }

    private BoundExpression ResolveUnary(UnaryExpressionSyntax syntax, UnaryOperatorKind operatorKind, BoundExpression operand)
    {
        if (operand.HasErrors)
        {
            return Bad(syntax, operand);
        }
        if (operatorKind == UnaryOperatorKind.BitwiseNot && operand.Type.TypeKind == TypeKind.Enum)
        {
            return ReportPlainEnumBits(syntax.OperatorToken, operand.Type) ? Bad(syntax, operand) : MakeUnary(syntax, operatorKind, operand, operand.Type);
        }
        var type = operand.Type.SpecialType;
        SpecialType? result = operatorKind switch
        {
            UnaryOperatorKind.LogicalNot => type == SpecialType.System_Boolean ? type : null,
            UnaryOperatorKind.BitwiseNot => Conversions.IsIntegral(type) ? UnaryPromotion(type) : null,
            UnaryOperatorKind.Negate => type == SpecialType.System_UInt64 ? null
                : type == SpecialType.System_UInt32 ? SpecialType.System_Int64
                : Conversions.IsNumeric(type) ? UnaryPromotion(type) : null,
            _ => Conversions.IsNumeric(type) ? UnaryPromotion(type) : null,
        };
        if (result is not { } resultType)
        {
            if (operatorKind == UnaryOperatorKind.LogicalNot && ReportNotBeforeComparison(syntax))
            {
                return Bad(syntax, operand);
            }
            if (operand.Type.IsNullable)
            {
                ReportMaybeNull(operand, operand.Syntax, suggestConditional: false);
                return Bad(syntax, operand);
            }
            Report(DiagnosticDescriptors.UnaryOperatorNotDefined, syntax.OperatorToken, syntax.OperatorToken.Text, SymbolDisplay.FormatType(operand.Type));
            return Bad(syntax, operand);
        }
        var typeSymbol = _context.GetSpecialType(resultType);
        return MakeUnary(syntax, operatorKind, Convert(operand, typeSymbol), typeSymbol);
    }

    /// <summary>
    /// <c>not hp &gt; 0</c>: <c>not</c> binds tighter than a comparison, as C#'s <c>!</c> does (ADR-0010), so it got
    /// <c>hp</c> alone. The precedence stays (ADR-0042); the message gives the comparison turned round and the
    /// parenthesized form instead of "not can't be applied to int".
    /// </summary>
    private bool ReportNotBeforeComparison(UnaryExpressionSyntax syntax)
    {
        var operand = syntax.Operand.ToString();
        string? whole = null, turned = null;
        switch (syntax.Parent)
        {
            case BinaryExpressionSyntax binary when ReferenceEquals(binary.Left, syntax) && TurnedComparison(binary.Kind) is { } opposite:
                whole = $"{operand} {binary.OperatorToken.Text} {binary.Right}";
                turned = $"{operand} {opposite} {binary.Right}";
                break;
            case IsExpressionSyntax isExpression when ReferenceEquals(isExpression.Expression, syntax):
                whole = $"{operand} is {(isExpression.NotKeyword is null ? "" : "not ")}{isExpression.Type}";
                turned = $"{operand} is {(isExpression.NotKeyword is null ? "not " : "")}{isExpression.Type}";
                break;
        }
        if (whole is null || turned is null)
        {
            return false;
        }
        Report(DiagnosticDescriptors.NotBeforeComparison, syntax.OperatorToken, operand, whole, turned);
        return true;

        static string? TurnedComparison(SyntaxKind kind) => kind switch
        {
            SyntaxKind.LessThanExpression => ">=",
            SyntaxKind.LessThanOrEqualExpression => ">",
            SyntaxKind.GreaterThanExpression => "<=",
            SyntaxKind.GreaterThanOrEqualExpression => "<",
            SyntaxKind.EqualsExpression => "!=",
            SyntaxKind.NotEqualsExpression => "==",
            _ => null,
        };
    }

    /// <summary>
    /// <c>mask &amp; 4 != 0</c>: <c>&amp;</c>, <c>^</c> and <c>|</c> bind looser than comparisons, as in C# (ADR-0010),
    /// so the comparison ran first and its <c>bool</c> met a number. The precedence stays (ADR-0042); the message
    /// shows how it was read and where the parentheses go.
    /// </summary>
    private bool ReportBitwiseBeforeComparison(SyntaxNode syntax, BoundExpression left, BoundExpression right)
    {
        if (syntax is not BinaryExpressionSyntax bitwise)
        {
            return false;
        }
        var op = bitwise.OperatorToken.Text;
        if (bitwise.Right is BinaryExpressionSyntax rightComparison && IsComparison(rightComparison.Kind) && left.Type.SpecialType != SpecialType.System_Boolean)
        {
            var compare = rightComparison.OperatorToken.Text;
            Report(DiagnosticDescriptors.BitwiseBeforeComparison, bitwise.OperatorToken, op, compare,
                $"{bitwise.Left} {op} ({rightComparison})",
                $"({bitwise.Left} {op} {rightComparison.Left}) {compare} {rightComparison.Right}");
            return true;
        }
        if (bitwise.Left is BinaryExpressionSyntax leftComparison && IsComparison(leftComparison.Kind) && right.Type.SpecialType != SpecialType.System_Boolean)
        {
            var compare = leftComparison.OperatorToken.Text;
            Report(DiagnosticDescriptors.BitwiseBeforeComparison, bitwise.OperatorToken, op, compare,
                $"({leftComparison}) {op} {bitwise.Right}",
                $"{leftComparison.Left} {compare} ({leftComparison.Right} {op} {bitwise.Right})");
            return true;
        }
        return false;

        static bool IsComparison(SyntaxKind kind) => kind is SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
            or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression
            or SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression;
    }

    /// <summary>C#'s unary numeric promotion: the small integer types and <c>char</c> become <c>int</c>.</summary>
    private static SpecialType UnaryPromotion(SpecialType type) => type is SpecialType.System_SByte or SpecialType.System_Byte
        or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Char ? SpecialType.System_Int32 : type;

    private BoundExpression BindBinary(BinaryExpressionSyntax syntax, TypeSymbol? expected)
    {
        var operatorKind = BinaryOperator(syntax.Kind);
        var arithmetic = operatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply
            or BinaryOperatorKind.Divide or BinaryOperatorKind.Modulo;
        // The expected type goes in through arithmetic (ADR-0013); a comparison or 'and' doesn't pass it on.
        var inward = arithmetic || operatorKind is BinaryOperatorKind.BitwiseAnd or BinaryOperatorKind.BitwiseOr or BinaryOperatorKind.ExclusiveOr
            ? expected
            : null;
        BoundExpression left, right;
        if (IsLiteralOnly(syntax.Left) && !IsLiteralOnly(syntax.Right))
        {
            right = BindValue(syntax.Right, inward);
            left = BindLiteralOperand(syntax.Left, right.Type, expected, arithmetic);
        }
        else if (IsLiteralOnly(syntax.Right) && !IsLiteralOnly(syntax.Left))
        {
            left = BindValue(syntax.Left, inward);
            right = operatorKind is BinaryOperatorKind.LeftShift or BinaryOperatorKind.RightShift
                ? BindLiteralOnly(syntax.Right, _context.Int)
                : BindLiteralOperand(syntax.Right, left.Type, expected, arithmetic);
        }
        else
        {
            left = BindValue(syntax.Left, inward);
            right = BindValue(syntax.Right, inward);
        }
        if (left.HasErrors || right.HasErrors || ReportCaseComparedWithEquals(syntax, left, right))
        {
            return Bad(syntax, left, right);
        }
        return ResolveBinary(syntax, syntax.OperatorToken, operatorKind, left, right);
    }

    private static BinaryOperatorKind BinaryOperator(SyntaxKind kind) => kind switch
    {
        SyntaxKind.AddExpression => BinaryOperatorKind.Add,
        SyntaxKind.SubtractExpression => BinaryOperatorKind.Subtract,
        SyntaxKind.MultiplyExpression => BinaryOperatorKind.Multiply,
        SyntaxKind.DivideExpression => BinaryOperatorKind.Divide,
        SyntaxKind.ModuloExpression => BinaryOperatorKind.Modulo,
        SyntaxKind.LeftShiftExpression => BinaryOperatorKind.LeftShift,
        SyntaxKind.RightShiftExpression => BinaryOperatorKind.RightShift,
        SyntaxKind.LessThanExpression => BinaryOperatorKind.Less,
        SyntaxKind.LessThanOrEqualExpression => BinaryOperatorKind.LessOrEqual,
        SyntaxKind.GreaterThanExpression => BinaryOperatorKind.Greater,
        SyntaxKind.GreaterThanOrEqualExpression => BinaryOperatorKind.GreaterOrEqual,
        SyntaxKind.EqualsExpression => BinaryOperatorKind.Equal,
        SyntaxKind.NotEqualsExpression => BinaryOperatorKind.NotEqual,
        SyntaxKind.BitwiseAndExpression => BinaryOperatorKind.BitwiseAnd,
        SyntaxKind.BitwiseOrExpression => BinaryOperatorKind.BitwiseOr,
        SyntaxKind.ExclusiveOrExpression => BinaryOperatorKind.ExclusiveOr,
        SyntaxKind.LogicalAndExpression => BinaryOperatorKind.LogicalAnd,
        _ => BinaryOperatorKind.LogicalOr,
    };

    /// <summary>C#'s predefined operators for the two operand types (ADR-0010); the operands come back converted.</summary>
    private BoundExpression ResolveBinary(SyntaxNode syntax, SyntaxToken operatorToken, BinaryOperatorKind operatorKind, BoundExpression left, BoundExpression right)
    {
        var l = left.Type.SpecialType;
        var r = right.Type.SpecialType;
        var boolType = _context.Bool;
        // "state: " + e is string concatenation, as for any value.
        var concatenation = operatorKind == BinaryOperatorKind.Add && (l == SpecialType.System_String || r == SpecialType.System_String);
        if (!concatenation && (left.Type.NonNullable.TypeKind == TypeKind.Enum || right.Type.NonNullable.TypeKind == TypeKind.Enum))
        {
            return ResolveEnumBinary(syntax, operatorToken, operatorKind, left, right) ?? NotDefined();
        }
        if (ResolveStructEnumEquality(syntax, operatorKind, left, right) is { } enumEquality)
        {
            return enumEquality;
        }
        if (operatorKind is BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual && ResolveTypeParameterEquality(syntax, operatorKind, left, right) is { } typeParameterEquality)
        {
            return typeParameterEquality;
        }
        switch (operatorKind)
        {
            case BinaryOperatorKind.Add when l == SpecialType.System_String || r == SpecialType.System_String:
                return MakeBinary(syntax, operatorKind, left, right, _context.String);
            case BinaryOperatorKind.LogicalAnd or BinaryOperatorKind.LogicalOr when l == SpecialType.System_Boolean && r == SpecialType.System_Boolean:
                return MakeBinary(syntax, operatorKind, left, right, boolType);
            case BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual when IsNullableValue(left.Type) || IsNullableValue(right.Type):
                return LiftedEquality();
            case BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual:
                if ((l == r && l is SpecialType.System_Boolean or SpecialType.System_String)
                    || (left.Type.IsReferenceType && right.Type.IsReferenceType
                        && (Conversions.ClassifyImplicit(left.Type, right.Type) is not null || Conversions.ClassifyImplicit(right.Type, left.Type) is not null)))
                {
                    return MakeBinary(syntax, operatorKind, left, right, boolType);
                }
                return Numeric(boolType);
            case BinaryOperatorKind.Less or BinaryOperatorKind.LessOrEqual or BinaryOperatorKind.Greater or BinaryOperatorKind.GreaterOrEqual:
                return Numeric(boolType);
            case BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide or BinaryOperatorKind.Modulo:
                return Numeric(null);
            case BinaryOperatorKind.BitwiseAnd or BinaryOperatorKind.BitwiseOr or BinaryOperatorKind.ExclusiveOr:
                if (l == SpecialType.System_Boolean && r == SpecialType.System_Boolean)
                {
                    return MakeBinary(syntax, operatorKind, left, right, boolType);
                }
                if (Conversions.IsIntegral(l) && Conversions.IsIntegral(r))
                {
                    return Numeric(null);
                }
                return ReportBitwiseBeforeComparison(syntax, left, right) ? Bad(syntax, left, right) : NotDefined();
            case BinaryOperatorKind.LeftShift or BinaryOperatorKind.RightShift:
                if (Conversions.IsIntegral(l) && Conversions.ClassifyImplicit(right.Type, _context.Int) is not null)
                {
                    var shifted = _context.GetSpecialType(UnaryPromotion(l));
                    return MakeBinary(syntax, operatorKind, Convert(left, shifted), Convert(right, _context.Int), shifted);
                }
                return NotDefined();
            default:
                return NotDefined();
        }

        BoundExpression Numeric(TypeSymbol? resultType)
        {
            if (NumericPromotion(l, r) is not { } promoted)
            {
                return NotDefined();
            }
            var operandType = _context.GetSpecialType(promoted);
            return MakeBinary(syntax, operatorKind, Convert(left, operandType), Convert(right, operandType), resultType ?? operandType);
        }

        // int? == int, int? != long?: C#'s lifted operators (ADR-0041). Both sides go to the T? of the type they would
        // be compared in without '?'; null equals only null.
        BoundExpression LiftedEquality()
        {
            var (l0, r0) = (left.Type.NonNullable.SpecialType, right.Type.NonNullable.SpecialType);
            SpecialType? compared = l0 == SpecialType.System_Boolean && r0 == SpecialType.System_Boolean ? SpecialType.System_Boolean : NumericPromotion(l0, r0);
            if (compared is not { } type)
            {
                Report(DiagnosticDescriptors.OperatorNotDefined, operatorToken, operatorToken.Text, SymbolDisplay.FormatType(left.Type), SymbolDisplay.FormatType(right.Type));
                return Bad(syntax, left, right);
            }
            var operandType = _context.Table.GetNullableType(_context.GetSpecialType(type));
            return MakeBinary(syntax, operatorKind, Convert(left, operandType), Convert(right, operandType), boolType);
        }

        static bool IsNullableValue(TypeSymbol type) => type.IsNullable && type.IsValueType;

        BoundExpression NotDefined()
        {
            // int? + 1: C# lifts the operator; Nyxel wants the value checked first, as for its members (ADR-0009).
            if (left.Type.IsNullable || right.Type.IsNullable)
            {
                var nullable = left.Type.IsNullable ? left : right;
                ReportMaybeNull(nullable, nullable.Syntax, suggestConditional: false);
                return Bad(syntax, left, right);
            }
            Report(DiagnosticDescriptors.OperatorNotDefined, operatorToken, operatorToken.Text, SymbolDisplay.FormatType(left.Type), SymbolDisplay.FormatType(right.Type));
            return Bad(syntax, left, right);
        }
    }

    /// <summary>
    /// <c>a == b</c> where a side is a value of a type parameter (ADR-0053): .NET's equality, what a <c>Dictionary</c>
    /// uses, for every type parameter. Both sides go to the side's type that the other converts to, or to its
    /// <c>T?</c> when the other may be null. Null when neither side is a type parameter's or they don't meet.
    /// </summary>
    private BoundExpression? ResolveTypeParameterEquality(SyntaxNode syntax, BinaryOperatorKind operatorKind, BoundExpression left, BoundExpression right)
    {
        if (left.Type.NonNullable is not TypeParameterSymbol && right.Type.NonNullable is not TypeParameterSymbol)
        {
            return null;
        }
        var candidates = new[] { left.Type, right.Type, _context.Table.GetNullableType(left.Type), _context.Table.GetNullableType(right.Type) };
        foreach (var compared in candidates.Where(c => c.NonNullable is TypeParameterSymbol))
        {
            if (Conversions.ClassifyImplicit(left.Type, compared) is not null && Conversions.ClassifyImplicit(right.Type, compared) is not null)
            {
                return new BoundTypeParameterEquality(syntax, Convert(left, compared), Convert(right, compared), compared, operatorKind == BinaryOperatorKind.NotEqual, _context.Bool);
            }
        }
        return null;
    }

    /// <summary>C#'s binary numeric promotion: the type both operands become; null when there is none.</summary>
    private static SpecialType? NumericPromotion(SpecialType left, SpecialType right)
    {
        if (!Conversions.IsNumeric(left) || !Conversions.IsNumeric(right))
        {
            return null;
        }
        if (left == SpecialType.System_Decimal || right == SpecialType.System_Decimal)
        {
            return Conversions.IsFloating(left) || Conversions.IsFloating(right) ? null : SpecialType.System_Decimal;
        }
        if (left == SpecialType.System_Double || right == SpecialType.System_Double)
        {
            return SpecialType.System_Double;
        }
        if (left == SpecialType.System_Single || right == SpecialType.System_Single)
        {
            return SpecialType.System_Single;
        }
        if (left == SpecialType.System_UInt64 || right == SpecialType.System_UInt64)
        {
            return Conversions.IsSigned(left) || Conversions.IsSigned(right) ? null : SpecialType.System_UInt64;
        }
        if (left == SpecialType.System_Int64 || right == SpecialType.System_Int64)
        {
            return SpecialType.System_Int64;
        }
        if (left == SpecialType.System_UInt32 || right == SpecialType.System_UInt32)
        {
            var other = left == SpecialType.System_UInt32 ? right : left;
            return other is SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 ? SpecialType.System_Int64 : SpecialType.System_UInt32;
        }
        return SpecialType.System_Int32;
    }

    private BoundExpression BindAs(AsExpressionSyntax syntax)
    {
        var operand = BindValue(syntax.Expression);
        var type = _scope.BindType(syntax.Type);
        if (operand.HasErrors || type.IsError)
        {
            return Bad(syntax, operand);
        }
        var kind = Conversions.ClassifyExplicit(operand.Type, type);
        if (kind is null)
        {
            var descriptor = Conversions.IsDowncast(operand.Type, type) ? DiagnosticDescriptors.AsMightFail : DiagnosticDescriptors.AsNotAllowed;
            Report(descriptor, syntax, SymbolDisplay.FormatType(operand.Type), SymbolDisplay.FormatType(type));
            return Bad(syntax, operand);
        }
        if (kind == ConversionKind.Identity)
        {
            return operand;
        }
        // A constant must fit (ADR-0014: a constant out of range is an error, as in C#).
        return MakeConversion(syntax, operand, kind.Value, type, isExplicit: true);
    }
}
