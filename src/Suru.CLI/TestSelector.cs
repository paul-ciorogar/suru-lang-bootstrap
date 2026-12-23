using Suru.Lib;

namespace Suru.CLI;

/// <summary>
/// What <c>suru test</c> runs: <c>&lt;path&gt;[::&lt;function&gt;[::&lt;test&gt;]]</c>.
/// <para>
/// <c>::</c> rather than a path separator because a folder may be named like a function, and an
/// all-slash form could not tell <c>src/price</c> the folder from <c>price</c> the function.
/// </para>
/// </summary>
/// <param name="Path">A <c>.suru</c> file or a folder; <c>.</c> when nothing was given.</param>
/// <param name="Function">A dotted name such as <c>outer.helper</c>, the way codegen names a nested function.</param>
/// <param name="Test">
/// A saved test's name, after the second <c>::</c>. It is an identifier, as it is in the spec file
/// and in <c>#save</c>, so <c>price::bulk</c> reads the same in all three.
/// </param>
public sealed record TestSelector(string Path, string? Function, string? Test)
{
    public const string Separator = "::";

    public static Result<TestSelector, ArgsError> Parse(string argument)
    {
        var (path, rest) = Split(argument);
        if (path.Length == 0)
            path = ".";

        if (rest is null)
            return Ok(new TestSelector(path, null, null));

        var (function, test) = Split(rest);

        if (!IsFunctionName(function))
            return Fail($"'{function}' is not a function name; expected a name like 'price' or 'outer.helper'");

        if (test is { Length: 0 })
            return Fail($"expected a test name after '{function}{Separator}'");

        if (test is not null && !IsIdentifier(test))
            return Fail($"'{test}' is not a test name; a test name is an identifier like 'bulk'");

        return Ok(new TestSelector(path, function, test));
    }

    /// <summary>The argument this selector was read from, for messages that quote it back.</summary>
    public override string ToString() =>
        Path + (Function is null ? "" : Separator + Function) + (Test is null ? "" : Separator + Test);

    private static (string Head, string? Tail) Split(string text)
    {
        var index = text.IndexOf(Separator, StringComparison.Ordinal);
        return index < 0 ? (text, null) : (text[..index], text[(index + Separator.Length)..]);
    }

    private static bool IsFunctionName(string name) => name.Split('.').All(IsIdentifier);

    // The lexer's identifier rule, so a selector names only what a program can.
    private static bool IsIdentifier(string name) =>
        name.Length > 0
        && char.IsLetter(name[0])
        && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static Result<TestSelector, ArgsError> Ok(TestSelector selector) =>
        Result.Ok<TestSelector, ArgsError>(selector);

    private static Result<TestSelector, ArgsError> Fail(string message) =>
        Result.Error<TestSelector, ArgsError>(new ArgsError(message));
}
