using Suru.Compiler.Parse.Ast;
using Suru.Lib;

namespace Suru.Compiler.Testing;

/// <summary>
/// The saved tests of one source file, as read from or written to its <c>price.spec</c>
/// (see <c>doc/spec-file.md</c>). Holds what the file says and nothing about the code it was
/// saved against: placing a line on a directive is matching's job, so a spec stays readable
/// however the code has changed since.
/// <para>
/// Not a bare <c>Spec</c>: that name is the CLI's command-line reader.
/// </para>
/// </summary>
public sealed record SpecFile(IReadOnlyList<TestSpecFunction> Functions)
{
    /// <summary>
    /// Fails only when the text is not a spec: off the grammar, a block twice, or a value that
    /// is not constant data.
    /// </summary>
    public static Result<SpecFile, SpecError> Read(string text, string path) => SpecReader.Read(text, path);

    /// <summary>
    /// The one layout a spec is written in, whatever layout it was read from, so the next save
    /// normalizes a hand-edited file and a change to one value is a change to one line.
    /// </summary>
    public string Write() => SpecWriter.Write(this);
}

/// <summary>A <c>fn &lt;name&gt; { ... }</c> block. A nested function is named <c>outer.helper</c>.</summary>
public sealed record TestSpecFunction(string Name, SourcePosition Position, IReadOnlyList<TestSpec> Tests);

/// <summary>
/// A <c>spec</c> block: one test's lines for this function.
/// </summary>
/// <param name="Root">
/// <c>null</c> for a test of this function; otherwise the function under test of the test in
/// which this one runs live, <c>price</c> in <c>spec price::bulk</c>.
/// </param>
public sealed record TestSpec(string? Root, string Name, SourcePosition Position, IReadOnlyList<TestSpecLine> Lines)
{
    /// <summary>The block's key as written: <c>bulk</c>, or <c>price::bulk</c>.</summary>
    public string Ref => Root is null ? Name : $"{Root}::{Name}";
}

/// <summary>One directive of a saved test: its source line without the <c>#</c>.</summary>
public abstract record TestSpecLine(SourcePosition Position)
{
    /// <summary>The line as the spec spells it, <c>mock qty: 10</c>, which is also how a report quotes it.</summary>
    public string Text => SpecWriter.LineOf(this);
}

/// <summary><c>mock qty: 10</c>.</summary>
public sealed record TestSpecMock(SourcePosition Position, string Name, TestSpecValue Value) : TestSpecLine(Position);

/// <summary><c>mock f(): 3</c>, <c>mock f() pass</c> or <c>mock f() skip</c>.</summary>
/// <param name="Value">Set exactly when <paramref name="Kind"/> is <see cref="MockKind.Value"/>.</param>
public sealed record TestSpecMockCall(SourcePosition Position, string Name, MockKind Kind, TestSpecValue? Value)
    : TestSpecLine(Position);

/// <summary><c>assert(t * rate, 100)</c>: the actual expression is the line's name, the expected value its data.</summary>
public sealed record TestSpecAssert(SourcePosition Position, TestSpecValue Actual, TestSpecValue Expected)
    : TestSpecLine(Position);

/// <summary>
/// Suru syntax kept both ways: the text, because a value is written back as its author spelled
/// it (<c>0xff</c> stays <c>0xff</c>), and the parsed expression, because it is type-checked
/// against its directive.
/// </summary>
public sealed record TestSpecValue(string Text, Expression Expression);
