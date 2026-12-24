namespace Suru.Compiler.Parse.Ast;

public abstract class Expression(SourcePosition position)
{
    public SourcePosition Position { get; } = position;

    /// <summary>Filled in by the semantic analyzer; null until then, or if analysis failed.</summary>
    public SuruType? Type { get; internal set; }

    /// <summary>
    /// Constant data, the one rule a file-level <c>let</c>, a saved test's value and a
    /// <c>#save</c> function's values share: nothing evaluates at compile time, and a saved value
    /// must mean the same thing whatever the code around it becomes. <c>-1</c> is one, since the
    /// parser folds the sign into the literal.
    /// </summary>
    public bool IsLiteral => this is BoolLiteral or IntLiteral or FloatLiteral;
}

public sealed class BoolLiteral(SourcePosition position, bool value) : Expression(position)
{
    public bool Value { get; } = value;
}

public sealed class IntLiteral(SourcePosition position, long value) : Expression(position)
{
    public long Value { get; } = value;
}

public sealed class FloatLiteral(SourcePosition position, double value) : Expression(position)
{
    public double Value { get; } = value;
}

public sealed class CallExpression(SourcePosition position, string name, IReadOnlyList<Expression> args)
    : Expression(position)
{
    public string Name { get; } = name;
    public IReadOnlyList<Expression> Args { get; } = args;

    /// <summary>
    /// The function mock covering this call, filled in by the semantic analyzer so codegen does
    /// not repeat the lookup. Null when no mock covers it, and always in a production build.
    /// </summary>
    public MockCallDirective? Mock { get; internal set; }

    /// <summary>
    /// The declaration the call resolved to, filled in by the semantic analyzer. Null for a
    /// builtin and for a call that did not resolve.
    /// </summary>
    public FunctionDeclaration? Target { get; internal set; }
}

/// <summary>A use of a name bound by a <see cref="LetStatement"/>.</summary>
public sealed class IdentifierExpression(SourcePosition position, string name) : Expression(position)
{
    public string Name { get; } = name;
}

/// <summary>
/// Two operands and an operator. There is no precedence: the parser folds every
/// binary operator left to right, so the position is the left operand's.
/// </summary>
public sealed class BinaryExpression(
    SourcePosition position, BinaryOperator op, Expression left, Expression right) : Expression(position)
{
    public BinaryOperator Operator { get; } = op;
    public Expression Left { get; } = left;
    public Expression Right { get; } = right;
}

public sealed class UnaryExpression(SourcePosition position, UnaryOperator op, Expression operand)
    : Expression(position)
{
    public UnaryOperator Operator { get; } = op;
    public Expression Operand { get; } = operand;
}
