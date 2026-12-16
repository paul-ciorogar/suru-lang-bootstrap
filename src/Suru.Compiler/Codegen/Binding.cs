using LLVMSharp.Interop;

namespace Suru.Compiler.Codegen;

/// <summary>
/// What a name means to this stage — the counterpart of the analyzer's bindings. Variables,
/// constants and functions share one namespace, so they share one <see cref="ScopeStack{TEntry, TScope}"/>.
/// </summary>
public abstract record Binding : IScopeEntry
{
    public abstract bool SurvivesFunctionBoundary { get; }
}

/// <summary>
/// A <c>let</c>'s or a parameter's stack slot and the type to load it back through.
/// <para>
/// It does not survive a function boundary, for the same reason the analyzer's does not: a body
/// cannot see its caller's locals, so it can never be handed a slot in the caller's frame.
/// </para>
/// </summary>
public sealed record VariableSlot(LLVMValueRef Slot, LLVMTypeRef Type) : Binding
{
    public override bool SurvivesFunctionBoundary => false;
}

/// <summary>
/// An <c>fn</c>: the LLVM function and the function type a call is built through. It survives a
/// function boundary, because recursion and a call to a sibling resolve from inside a body to a
/// name declared outside it.
/// </summary>
/// <param name="Function">
/// The production body. In a test build it is the <i>inert</i> body: what a call runs when no
/// <c>pass</c> makes it live, so its directives are comments.
/// </param>
/// <param name="Live">
/// The body whose directives run, in a test build, for a function the run makes live. A null
/// handle otherwise; see <see cref="HasLive"/>.
/// </param>
/// <param name="LiveType">
/// <paramref name="Live"/>'s type: every parameter and a non-<c>void</c> result carry a defined
/// bit beside the value, which production code never sees.
/// </param>
public sealed record FunctionSymbol(
    LLVMValueRef Function, LLVMTypeRef Type, LLVMValueRef Live = default, LLVMTypeRef LiveType = default)
    : Binding
{
    public override bool SurvivesFunctionBoundary => true;

    public bool HasLive => Live.Handle != IntPtr.Zero;
}

/// <summary>
/// A file-level constant: the literal's LLVM immediate, used in place of every read. There is
/// no slot and no global, because a constant is never stored to.
/// <para>
/// It survives a function boundary, as the analyzer's does: every function body sees every
/// constant, and an immediate belongs to no frame.
/// </para>
/// </summary>
public sealed record ConstantSymbol(LLVMValueRef Value) : Binding
{
    public override bool SurvivesFunctionBoundary => true;
}
