using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Semantic;

/// <summary>
/// The function mocks written in one scope that no call has taken yet, oldest first per function.
/// A scope's own rather than a binding in it, because the function a mock names usually lives in
/// that same scope and a second entry under its name would collide with it.
/// <para>
/// Keyed by the function a mock resolved to, not by its name, so a nested <c>fn</c> that shadows
/// the mocked one does not take a mock meant for the other. By reference, because
/// <see cref="FunctionBinding"/> is a record and two functions could compare equal by value.
/// </para>
/// </summary>
public sealed class PendingMocks
{
    private readonly Dictionary<FunctionBinding, Queue<MockCallDirective>> _byFunction =
        new(ReferenceEqualityComparer.Instance);

    public void Add(FunctionBinding function, MockCallDirective mock)
    {
        if (!_byFunction.TryGetValue(function, out var queue))
            _byFunction[function] = queue = new Queue<MockCallDirective>();
        queue.Enqueue(mock);
    }

    public bool TryTake(FunctionBinding function, out MockCallDirective mock)
    {
        if (_byFunction.TryGetValue(function, out var queue) && queue.TryDequeue(out var taken))
        {
            mock = taken;
            return true;
        }

        mock = null!;
        return false;
    }

    /// <summary>Every mock no call has taken, in source order.</summary>
    public IEnumerable<MockCallDirective> Remaining =>
        _byFunction.Values.SelectMany(queue => queue)
            .OrderBy(mock => mock.Position.Line)
            .ThenBy(mock => mock.Position.Column);
}
