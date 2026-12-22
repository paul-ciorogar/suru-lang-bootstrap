using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Parse;

/// <summary>
/// The tokens do not follow the grammar. The position is kept apart from the message for the
/// reason <see cref="Lex.LexException"/> gives.
/// </summary>
public sealed class ParseException(string path, int line, int column, string reason)
    : Exception($"{path}({line},{column}): {reason}")
{
    public SourcePosition Position { get; } = new(line, column);

    /// <summary>The message without the path and position in front of it.</summary>
    public string Reason { get; } = reason;
}
