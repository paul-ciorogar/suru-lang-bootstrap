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
public sealed record TestEntryPoint(
    string Name,
    FunctionDeclaration UnderTest,
    IReadOnlySet<FunctionDeclaration> Live);

/// <summary>
/// Chooses the function under test and checks that a run can call it. A run has no caller to pass
/// arguments, so the function's own <c>#mock</c>s are where its parameters get their values.
/// <para>
/// Runs after analysis, on a module that analyzed cleanly: it relies on each call's
/// <see cref="CallExpression.Target"/> and <see cref="CallExpression.Mock"/>.
/// </para>
/// </summary>
public static class TestEntry
{
    public static Result<TestEntryPoint, IReadOnlyList<string>> Prepare(Module module, string function) =>
        Resolve(module, function).AndThen(underTest =>
        {
            var errors = CheckParameters(module, underTest);
            return errors.Count > 0
                ? Result.Error<TestEntryPoint, IReadOnlyList<string>>(errors)
                : Result.Ok<TestEntryPoint, IReadOnlyList<string>>(
                    new TestEntryPoint(function, underTest, LiveSet(underTest)));
        });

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
    /// A parameter of the function under test has no value until a <c>#mock</c> gives it one, so
    /// it must be mocked before it is read. The mock must sit directly in the body, where it runs
    /// on every path: one inside an <c>if</c> arm might not.
    /// <para>
    /// Stands in for the <c>undefined</c> value (Phase D.2 in doc/RD/todo_test.md), which will let
    /// an unmocked parameter be read and absorb whatever it meets. Until then, the run passes a
    /// placeholder that this check guarantees nothing reads. It errs on the strict side: a
    /// nested block's own binding of the same name counts as a read.
    /// </para>
    /// </summary>
    private static List<string> CheckParameters(Module module, FunctionDeclaration underTest)
    {
        var errors = new List<string>();

        foreach (var parameter in underTest.Parameters)
        {
            foreach (var statement in underTest.Body.Statements)
            {
                // Before the mock check, so '#mock n: n + 1' is a read of the placeholder.
                var read = FunctionBody.Within(statement)
                    .SelectMany(FunctionBody.Expressions)
                    .OfType<IdentifierExpression>()
                    .FirstOrDefault(identifier => identifier.Name == parameter.Name);

                if (read is not null)
                {
                    errors.Add(
                        $"{module.SourcePath}({read.Position.Line},{read.Position.Column}): " +
                        $"'{underTest.Name}' is under test and reads its parameter '{parameter.Name}' " +
                        $"before mocking it; add '#mock {parameter.Name}: <value>' above it");
                    break;
                }

                if (statement is MockDirective mock && mock.Name == parameter.Name)
                    break;
            }
        }

        return errors;
    }

    /// <summary>
    /// The function under test and everything a <c>pass</c> reaches from it, however deep. A
    /// mock covers a call in its own function only, so each live function's own calls are all
    /// that decide which functions it makes live.
    /// </summary>
    private static HashSet<FunctionDeclaration> LiveSet(FunctionDeclaration underTest)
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
