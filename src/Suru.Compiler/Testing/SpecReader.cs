using System.Text;
using Suru.Compiler.Lex;
using Suru.Compiler.Parse;
using Suru.Compiler.Parse.Ast;
using Suru.Lib;

namespace Suru.Compiler.Testing;

/// <summary>
/// Reads a spec file (<c>doc/spec-file.md</c>, "The shape") with the Suru lexer and a grammar of
/// its own. Values go through the Suru expression parser, so a spec line reads exactly like the
/// directive it was saved from.
/// <para>
/// <c>fn</c>, <c>spec</c>, <c>mock</c>, <c>assert</c>, <c>pass</c> and <c>skip</c> are words of
/// this grammar, not Suru keywords. A misspelt one is an error rather than a line skipped, so
/// a typo cannot drop saved data silently.
/// </para>
/// </summary>
internal sealed class SpecReader
{
    private readonly string _source;
    private readonly string _path;
    private readonly Tokens _tokens;

    private SpecReader(string source, string path)
    {
        _source = source;
        _path = path;
        // Test mode, so a '#' line is a token the grammar rejects rather than a comment.
        _tokens = new Tokens(new Lexer(source, path, BuildMode.Test));
    }

    public static Result<SpecFile, SpecError> Read(string source, string path)
    {
        try
        {
            return Result.Ok<SpecFile, SpecError>(new SpecReader(source, path)._Read());
        }
        catch (LexException exception)
        {
            return Result.Error<SpecFile, SpecError>(new SpecError(path, exception.Position, exception.Reason));
        }
        catch (ParseException exception)
        {
            return Result.Error<SpecFile, SpecError>(new SpecError(path, exception.Position, exception.Reason));
        }
    }

    private SpecFile _Read()
    {
        var functions = new List<TestSpecFunction>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (_tokens.Current().Kind != TokenKind.Eof)
            functions.Add(ReadFunction(names));
        return new SpecFile(functions);
    }

    private TestSpecFunction ReadFunction(HashSet<string> names)
    {
        var keyword = Expect(TokenKind.Fn, "'fn'");
        var name = Expect(TokenKind.Identifier, "a function name");
        var fullName = ReadRestOfFunctionName(name);
        if (!names.Add(fullName))
            throw Fail(keyword, $"a second 'fn {fullName}' block; a function has one");

        _ = Expect(TokenKind.LeftBrace, "'{'");
        var tests = new List<TestSpec>();
        var refs = new HashSet<string>(StringComparer.Ordinal);
        while (_tokens.Current().Kind is not TokenKind.RightBrace and not TokenKind.Eof)
            tests.Add(ReadTest(fullName, refs));
        _ = Expect(TokenKind.RightBrace, "'}'");

        return new TestSpecFunction(fullName, PositionOf(keyword), tests);
    }

    /// <summary>The <c>.helper</c> parts of a nested function's name, after its first identifier.</summary>
    private string ReadRestOfFunctionName(Token first)
    {
        var name = new StringBuilder(first.Text);
        while (_tokens.Current().Kind == TokenKind.Dot)
        {
            _tokens.Next();
            name.Append('.').Append(Expect(TokenKind.Identifier, "a function name").Text);
        }
        return name.ToString();
    }

    /// <summary><c>spec bulk { ... }</c>, or a callee's <c>spec price::bulk { ... }</c>.</summary>
    private TestSpec ReadTest(string function, HashSet<string> refs)
    {
        var keyword = ExpectWord("spec");
        var first = Expect(TokenKind.Identifier, "a test name");

        string? root = null;
        var name = first.Text;
        if (_tokens.Current().Kind is TokenKind.Dot or TokenKind.ColonColon)
        {
            root = ReadRestOfFunctionName(first);
            _ = Expect(TokenKind.ColonColon, "'::'");
            name = Expect(TokenKind.Identifier, "a test name").Text;
        }

        var test = new TestSpec(root, name, PositionOf(keyword), []);
        if (!refs.Add(test.Ref))
            throw Fail(keyword, $"a second 'spec {test.Ref}' block in 'fn {function}'");

        _ = Expect(TokenKind.LeftBrace, "'{'");
        var lines = new List<TestSpecLine>();
        while (_tokens.Current().Kind is not TokenKind.RightBrace and not TokenKind.Eof)
            lines.Add(ReadLine());
        _ = Expect(TokenKind.RightBrace, "'}'");

        return test with { Lines = lines };
    }

    private TestSpecLine ReadLine()
    {
        var word = _tokens.Current();
        return word switch
        {
            { Kind: TokenKind.Identifier, Text: "mock" } => ReadMock(),
            { Kind: TokenKind.Identifier, Text: "assert" } => ReadAssert(),
            _ => throw Fail(word, $"expected 'mock', 'assert' or '}}', got {Describe(word)}"),
        };
    }

    /// <summary><c>mock qty: 10</c>, or a function mock: <c>mock f(): 3</c>, <c>mock f() pass</c>, <c>mock f() skip</c>.</summary>
    private TestSpecLine ReadMock()
    {
        var word = ExpectWord("mock");
        var name = Expect(TokenKind.Identifier, "a name to mock");

        if (_tokens.Current().Kind != TokenKind.LeftParen)
        {
            _ = Expect(TokenKind.Colon, "':'");
            return new TestSpecMock(PositionOf(word), name.Text, ReadValue());
        }

        _tokens.Next();
        _ = Expect(TokenKind.RightParen, "')'");

        var next = _tokens.Current();
        switch (next)
        {
            case { Kind: TokenKind.Colon }:
                _tokens.Next();
                return new TestSpecMockCall(PositionOf(word), name.Text, MockKind.Value, ReadValue());
            case { Kind: TokenKind.Identifier, Text: "pass" }:
                _tokens.Next();
                return new TestSpecMockCall(PositionOf(word), name.Text, MockKind.Pass, null);
            case { Kind: TokenKind.Identifier, Text: "skip" }:
                _tokens.Next();
                return new TestSpecMockCall(PositionOf(word), name.Text, MockKind.Skip, null);
            default:
                throw Fail(next, $"expected ':', 'skip' or 'pass' after 'mock {name.Text}()', got {Describe(next)}");
        }
    }

    /// <summary><c>assert(&lt;actual&gt;, &lt;expected&gt;)</c>. The actual side may be any expression; it is the line's name.</summary>
    private TestSpecLine ReadAssert()
    {
        var word = ExpectWord("assert");
        _ = Expect(TokenKind.LeftParen, "'('");
        var actual = ReadExpression();
        _ = Expect(TokenKind.Comma, "','");
        var expected = ReadValue();
        _ = Expect(TokenKind.RightParen, "')'");
        return new TestSpecAssert(PositionOf(word), actual, expected);
    }

    /// <summary>
    /// A saved value must be constant data, the rule a file-level <c>let</c> follows, so that
    /// one binary can hold every test of a file as data. Today that means a literal.
    /// </summary>
    private TestSpecValue ReadValue()
    {
        var value = ReadExpression();
        if (value.Expression is not (BoolLiteral or IntLiteral or FloatLiteral))
            throw new ParseException(
                _path, value.Expression.Position.Line, value.Expression.Position.Column,
                $"'{value.Text}' is not constant data; a saved value must be a literal");
        return value;
    }

    private TestSpecValue ReadExpression()
    {
        var first = _tokens.Current();
        var expression = Parser.ParseExpression(_tokens);
        return new TestSpecValue(TextOf(_source[first.Start.._tokens.LastConsumed!.End]), expression);
    }

    /// <summary>
    /// The expression's own spelling, on one line. A hand-edited spec may break an expression
    /// across lines or comment inside it, and the writer must still give each line one
    /// directive: a gap holding a newline or a comment becomes one space, any other is kept.
    /// </summary>
    private static string TextOf(string span)
    {
        var lexer = new Lexer(span, "", BuildMode.Test);
        var text = new StringBuilder();
        Token? previous = null;
        for (var token = lexer.NextToken(); token.Kind != TokenKind.Eof; token = lexer.NextToken())
        {
            if (previous is not null)
            {
                var gap = span[previous.End..token.Start];
                text.Append(gap.Contains('\n') || gap.Contains('/') ? " " : gap);
            }
            text.Append(span[token.Start..token.End]);
            previous = token;
        }
        return text.ToString();
    }

    private Token ExpectWord(string word)
    {
        var token = _tokens.Current();
        if (token.Kind != TokenKind.Identifier || token.Text != word)
            throw Fail(token, $"expected '{word}', got {Describe(token)}");
        _tokens.Next();
        return token;
    }

    private Token Expect(TokenKind kind, string what)
    {
        var token = _tokens.Current();
        if (token.Kind != kind)
            throw Fail(token, $"expected {what}, got {Describe(token)}");
        _tokens.Next();
        return token;
    }

    /// <summary>A token as it was written, so a misspelt word is quoted back as the author typed it.</summary>
    private string Describe(Token token) =>
        token.Kind == TokenKind.Eof ? "the end of the file" : $"'{_source[token.Start..token.End]}'";

    private ParseException Fail(Token at, string reason) => new(_path, at.Line, at.Column, reason);

    private static SourcePosition PositionOf(Token token) => new(token.Line, token.Column);
}
