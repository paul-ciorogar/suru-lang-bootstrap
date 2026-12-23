using Suru.Compiler.Parse.Ast;
using Suru.Lib;

namespace Suru.Compiler.Semantic;

/// <summary>
/// The function a test run is about, and every function the run makes live.
/// </summary>
/// <param name="Name">The qualified name the function was selected by, such as <c>outer.helper</c>.</param>
/// <param name="UnderTest">The function the run calls directly, in place of <c>main</c>.</param>
/// <param name="Live">
/// <paramref name="UnderTest"/> and every function reached from it through <c>#mock f() pass</c>.
/// Their directives run and their lines are annotated; every other function runs its production
/// body, and its lines are left alone.
/// </param>
/// <param name="Unmocked">
/// The parameters of <paramref name="UnderTest"/> read before a <c>#mock</c> directly in its body
/// gives them a value: the names a run stopped on an <c>undefined</c> condition tells you to mock.
/// </param>
public sealed record TestEntryPoint(
    string Name,
    FunctionDeclaration UnderTest,
    IReadOnlySet<FunctionDeclaration> Live,
    IReadOnlyList<string> Unmocked);

/// <summary>
/// Chooses the function under test and works out what its run needs to know. A run has no caller
/// to pass arguments, so a parameter the function's own <c>#mock</c>s do not set is
/// <c>undefined</c>.
/// <para>
/// Runs after analysis, on a module that analyzed cleanly: it relies on each call's
/// <see cref="CallExpression.Target"/> and <see cref="CallExpression.Mock"/>.
/// </para>
/// </summary>
public static class TestEntry
{
    public static Result<TestEntryPoint, IReadOnlyList<string>> Prepare(Module module, string function) =>
        Resolve(module, function).Map(underTest =>
            new TestEntryPoint(function, underTest, LiveSet(underTest), UnmockedParameters(underTest)));

    /// <summary>
    /// The declaration a qualified name selects. Two blocks in one function may each declare a
    /// function of the same name, which gives them the same qualified name, and a selector that
    /// could mean either is refused rather than guessed at.
    /// </summary>
    private static Result<FunctionDeclaration, IReadOnlyList<string>> Resolve(Module module, string function)
    {
        var matches = FunctionBody.Functions(module)
            .Where(candidate => candidate.Name == function)
            .Select(candidate => candidate.Declaration)
            .ToList();

        return matches.Count switch
        {
            1 => Result.Ok<FunctionDeclaration, IReadOnlyList<string>>(matches[0]),
            0 => Result.Error<FunctionDeclaration, IReadOnlyList<string>>(
                [$"no function '{function}' in {module.SourcePath}"]),
            _ => Result.Error<FunctionDeclaration, IReadOnlyList<string>>(
                [$"'{function}' names more than one function in {module.SourcePath}"]),
        };
    }

    /// <summary>
    /// The parameters of the function under test that are read before a <c>#mock</c> gives them a
    /// value. They are the source of every <c>undefined</c> a run can meet, so a run stopped on one
    /// names them as the inputs to mock.
    /// <para>
    /// A mock counts only directly in the body, where it runs on every path: one inside an
    /// <c>if</c> arm might not. It errs on the side of naming too many, since a nested block's own
    /// binding of the same name counts as a read.
    /// </para>
    /// </summary>
    private static List<string> UnmockedParameters(FunctionDeclaration underTest)
    {
        var unmocked = new List<string>();

        foreach (var parameter in underTest.Parameters)
        {
            foreach (var statement in underTest.Body.Statements)
            {
                // Before the mock check, so '#mock n: n + 1' is a read of the undefined value.
                var read = FunctionBody.Within(statement)
                    .SelectMany(FunctionBody.Expressions)
                    .OfType<IdentifierExpression>()
                    .Any(identifier => identifier.Name == parameter.Name);

                if (read)
                {
                    unmocked.Add(parameter.Name);
                    break;
                }

                if (statement is MockDirective mock && mock.Name == parameter.Name)
                    break;
            }
        }

        return unmocked;
    }

    /// <summary>
    /// The function under test and everything a <c>pass</c> reaches from it, however deep. A
    /// mock covers a call in its own function only, so each live function's own calls are all
    /// that decide which functions it makes live.
    /// </summary>
    internal static HashSet<FunctionDeclaration> LiveSet(FunctionDeclaration underTest)
    {
        var live = new HashSet<FunctionDeclaration>(ReferenceEqualityComparer.Instance) { underTest };
        var pending = new Queue<FunctionDeclaration>([underTest]);

        while (pending.TryDequeue(out var function))
        {
            var passed = FunctionBody.Statements(function)
                .SelectMany(FunctionBody.Expressions)
                .OfType<CallExpression>()
                .Where(call => call.Mock?.Kind == MockKind.Pass)
                .Select(call => call.Target)
                .OfType<FunctionDeclaration>();

            foreach (var callee in passed)
                if (live.Add(callee))
                    pending.Enqueue(callee);
        }

        return live;
    }
}
