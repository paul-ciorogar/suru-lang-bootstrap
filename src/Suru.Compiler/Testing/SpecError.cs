using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Testing;

/// <summary>Why a file is not a spec, and where.</summary>
public sealed record SpecError(string Path, SourcePosition Position, string Message)
{
    /// <summary>The same <c>path(line,col): message</c> form as a source diagnostic.</summary>
    public override string ToString() => $"{Path}{Position}: {Message}";
}
