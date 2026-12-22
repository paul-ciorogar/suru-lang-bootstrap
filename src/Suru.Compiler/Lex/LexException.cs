using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Lex;

/// <summary>
/// The source holds text no token can be made of. The position is kept apart from the
/// message so a reader that is not a compilation, such as the spec file's, can report it in
/// its own terms.
/// </summary>
public sealed class LexException(string path, int line, int column, string reason)
    : Exception($"{path}({line},{column}): {reason}")
{
    public SourcePosition Position { get; } = new(line, column);

    /// <summary>The message without the path and position in front of it.</summary>
    public string Reason { get; } = reason;
}
