namespace Suru.Compiler.Parse.Ast;

public abstract class Statement(SourcePosition position)
{
    public SourcePosition Position { get; } = position;
}

public sealed class ExpressionStatement(Expression expression) : Statement(expression.Position)
{
    public Expression Expression { get; } = expression;
}

/// <summary>
/// <c>let &lt;name&gt; &lt;type&gt;: &lt;value&gt;</c>. The type is written out, so
/// <paramref name="typePosition"/> lets an unknown type name point at the type
/// rather than at the <c>let</c>, and <paramref name="namePosition"/> lets a reserved name point
/// at the name.
/// </summary>
public sealed class LetStatement(
    SourcePosition position,
    string name,
    SourcePosition namePosition,
    string typeName,
    SourcePosition typePosition,
    Expression value) : Statement(position)
{
    public string Name { get; } = name;
    public SourcePosition NamePosition { get; } = namePosition;
    public string TypeName { get; } = typeName;
    public SourcePosition TypePosition { get; } = typePosition;
    public Expression Value { get; } = value;
}

/// <summary>
/// <c>{ ... }</c>. A scope: bindings made inside it are visible only until the <c>}</c>,
/// and one may shadow an outer binding of the same name.
/// </summary>
public sealed class BlockStatement(
    SourcePosition position,
    IReadOnlyList<Statement> statements,
    ScopeKind kind = ScopeKind.Plain) : Statement(position)
{
    /// <summary>
    /// Set by the parser, the only stage that knows <i>why</i> it built the block: a loop body
    /// and an <c>if</c> arm are the same syntax. Downstream stages read it rather than re-derive
    /// it, so they cannot drift apart.
    /// </summary>
    public ScopeKind Kind { get; } = kind;

    public IReadOnlyList<Statement> Statements { get; } = statements;
}

/// <summary>
/// <c>if &lt;condition&gt; { ... }</c>, with an optional <c>else</c>. Both arms are blocks, so
/// both are scopes with no rule of their own.
/// <para>
/// <see cref="Else"/> is a <see cref="BlockStatement"/>, or another <see cref="IfStatement"/>
/// for <c>else if</c> — which is why no stage past the parser has a case for <c>else if</c>.
/// </para>
/// </summary>
public sealed class IfStatement(
    SourcePosition position, Expression condition, BlockStatement then, Statement? otherwise)
    : Statement(position)
{
    public Expression Condition { get; } = condition;
    public BlockStatement Then { get; } = then;
    public Statement? Else { get; } = otherwise;
}

/// <summary>
/// <c>while &lt;condition&gt; { ... }</c>. The condition is re-evaluated before every iteration;
/// the body is a block, so a scope with no rule of its own.
/// </summary>
public sealed class WhileStatement(
    SourcePosition position, Expression condition, BlockStatement body) : Statement(position)
{
    public Expression Condition { get; } = condition;
    public BlockStatement Body { get; } = body;
}

/// <summary>
/// <c>break</c>: leaves the innermost enclosing loop. There are no labels, so nesting alone
/// picks the loop.
/// </summary>
public sealed class BreakStatement(SourcePosition position) : Statement(position);

/// <summary>
/// <c>continue</c>: re-tests the innermost enclosing loop's condition. Picks its loop by
/// nesting, as <see cref="BreakStatement"/> does.
/// </summary>
public sealed class ContinueStatement(SourcePosition position) : Statement(position);

/// <summary>
/// <c>return</c>, with or without a value. A value belongs to it only if it begins on the
/// <c>return</c>'s own line (see <c>Parser.ParseReturn</c>), so a statement on the next line is
/// never mistaken for one.
/// </summary>
public sealed class ReturnStatement(SourcePosition position, Expression? value) : Statement(position)
{
    public Expression? Value { get; } = value;
}

/// <summary><c>&lt;name&gt;: &lt;value&gt;</c>, storing into an existing binding.</summary>
public sealed class AssignmentStatement(SourcePosition position, string name, Expression value)
    : Statement(position)
{
    public string Name { get; } = name;
    public Expression Value { get; } = value;
}

/// <summary>
/// A <c>#</c> test directive. Only a <see cref="BuildMode.Test"/> compilation ever sees one:
/// a production build discards the line in the lexer. Its <see cref="Statement.Position"/> is
/// its <c>#</c>.
/// </summary>
public abstract class Directive(SourcePosition position) : Statement(position);

/// <summary>
/// <c>#mock &lt;name&gt;: &lt;value&gt;</c>: an assignment that exists only in a test build.
/// It takes effect where it is written rather than replacing the binding's initialiser, so
/// it obeys the ordinary assignment rules and needs no case of its own in scoping or codegen;
/// <paramref name="namePosition"/> is where those diagnostics point.
/// </summary>
public sealed class MockDirective(
    SourcePosition position,
    string name,
    SourcePosition namePosition,
    Expression value,
    string valueText) : Directive(position)
{
    public string Name { get; } = name;
    public SourcePosition NamePosition { get; } = namePosition;
    public Expression Value { get; } = value;

    /// <summary>
    /// <see cref="Value"/> as it was written: what a save stores, so <c>0xff</c> stays <c>0xff</c>.
    /// </summary>
    public string ValueText { get; } = valueText;
}

/// <summary>What a <see cref="MockCallDirective"/> does to the call it covers.</summary>
public enum MockKind
{
    /// <summary><c>#mock f(): &lt;value&gt;</c>: the call yields the value and <c>f</c> does not run.</summary>
    Value,

    /// <summary><c>#mock f() skip</c>: a <c>void</c> <c>f</c> does not run.</summary>
    Skip,

    /// <summary><c>#mock f() pass</c>: <c>f</c> runs live, its own directives included.</summary>
    Pass,
}

/// <summary>
/// <c>#mock &lt;name&gt;()</c> followed by <c>: &lt;value&gt;</c>, <c>skip</c> or <c>pass</c>:
/// covers exactly the next call to the function, written below it in the same block. Kept apart
/// from <see cref="MockDirective"/> because it is not an assignment: the name is a function's,
/// and what it replaces is a call, not a binding.
/// <para>
/// The parentheses are empty for now; they are where argument matching will go.
/// </para>
/// </summary>
public sealed class MockCallDirective(
    SourcePosition position,
    string name,
    SourcePosition namePosition,
    MockKind kind,
    Expression? value,
    string? valueText) : Directive(position)
{
    public string Name { get; } = name;
    public SourcePosition NamePosition { get; } = namePosition;
    public MockKind Kind { get; } = kind;

    /// <summary>Set exactly when <see cref="Kind"/> is <see cref="MockKind.Value"/>.</summary>
    public Expression? Value { get; } = value;

    /// <inheritdoc cref="MockDirective.ValueText"/>
    public string? ValueText { get; } = valueText;
}

/// <summary>Which of the three directives naming a saved test a <see cref="TestRefDirective"/> is.</summary>
public enum TestRefKind
{
    /// <summary><c>#save</c>: before the build, the working copy is written to the spec as this test, whatever the run then does.</summary>
    Save,

    /// <summary><c>#load</c>: before the build, this test's saved values are written into the source.</summary>
    Load,

    /// <summary><c>#spec</c>: records which saved test the working copy came from; a run computes nothing from it.</summary>
    Spec,
}

/// <summary>
/// <c>#save</c>, <c>#load</c> or <c>#spec</c>, followed by a test: <c>bulk</c>, or
/// <c>price::bulk</c> in a function that runs live in <c>price</c>'s test. It names what the whole
/// function's directives are saved as, so it is only ever the first line of a body.
/// </summary>
/// <param name="root">
/// <c>null</c> for a test of this function; otherwise the function under test of the test this
/// one runs live in, as a qualified name such as <c>outer.helper</c>.
/// </param>
public sealed class TestRefDirective(
    SourcePosition position,
    TestRefKind kind,
    string? root,
    SourcePosition? rootPosition,
    string test,
    SourcePosition testPosition) : Directive(position)
{
    public TestRefKind Kind { get; } = kind;
    public string? Root { get; } = root;
    public SourcePosition? RootPosition { get; } = rootPosition;
    public string Test { get; } = test;
    public SourcePosition TestPosition { get; } = testPosition;

    /// <summary>The directive's word as written: <c>save</c>, <c>load</c> or <c>spec</c>.</summary>
    public string Keyword => Kind.ToString().ToLowerInvariant();

    /// <summary>The test as written: <c>bulk</c>, or <c>price::bulk</c>, the same key the spec file uses.</summary>
    public string Ref => Root is null ? Test : $"{Root}::{Test}";
}

/// <summary>
/// <c>#view &lt;subject&gt;:</c>: reports the subject's value into its own source line, after
/// the colon.
/// </summary>
public sealed class ViewDirective(SourcePosition position, int id, Expression subject)
    : Directive(position)
{
    /// <summary>
    /// How a value reported at runtime finds its way back to this source line. Numbered in
    /// source order, so it is stable across a run and readable in a dump.
    /// </summary>
    public int Id { get; } = id;

    public Expression Subject { get; } = subject;
}

/// <summary>
/// <c>#assert(&lt;actual&gt;, &lt;expected&gt;):</c>: records the outcome in its own source
/// line and, on failure, as a diagnostic.
/// </summary>
public sealed class AssertDirective(
    SourcePosition position,
    int id,
    Expression actual,
    string actualText,
    Expression expected,
    string expectedText) : Directive(position)
{
    /// <inheritdoc cref="ViewDirective.Id"/>
    public int Id { get; } = id;

    public Expression Actual { get; } = actual;

    /// <summary>
    /// <see cref="Actual"/> as it was written. It is the assert's name in a saved test, which
    /// matches it token by token, so the spelling the tree drops (parentheses, <c>0xff</c>) is kept.
    /// </summary>
    public string ActualText { get; } = actualText;

    public Expression Expected { get; } = expected;

    /// <inheritdoc cref="MockDirective.ValueText"/>
    public string ExpectedText { get; } = expectedText;
}
