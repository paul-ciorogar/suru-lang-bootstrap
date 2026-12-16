using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Semantic;

/// <summary>
/// What a name means. Variables, constants and functions share one namespace, so they share one
/// <see cref="ScopeStack{TEntry, TScope}"/>, and differ only in whether they survive a function
/// boundary, which is all the barrier reads.
/// </summary>
public abstract record Binding : IScopeEntry
{
    public abstract bool SurvivesFunctionBoundary { get; }
}

/// <summary>A <c>let</c> or a parameter: invisible from inside a nested function's body.</summary>
public sealed record VariableBinding(SuruType Type) : Binding
{
    public override bool SurvivesFunctionBoundary => false;
}

/// <summary>
/// An <c>fn</c>. Visible through a function boundary, because a function's name is declared in
/// the scope around its body and a call to itself has to find it from within.
/// </summary>
/// <param name="Declaration">
/// What a call resolves to, so a test run can follow a <c>pass</c> to the body it makes live.
/// Null for a builtin, which has no body to follow.
/// </param>
public sealed record FunctionBinding(FunctionSignature Signature, FunctionDeclaration? Declaration = null)
    : Binding
{
    public override bool SurvivesFunctionBoundary => true;
}

/// <summary>
/// A file-level <c>let</c>, whose value is a literal. Visible through a function boundary,
/// because every function body sees every constant, and safe to be: its value lives in no
/// frame, so a body reading it never reaches into its caller's.
/// </summary>
public sealed record ConstantBinding(SuruType Type) : Binding
{
    public override bool SurvivesFunctionBoundary => true;
}
