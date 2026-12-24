namespace Suru.Compiler.Testing;

/// <summary>
/// What a <c>suru test</c> run found. Like <see cref="CompilationResult"/> it only carries
/// the outcome — the CLI is the only thing that prints.
/// </summary>
public sealed class TestResult
{
    /// <summary>Compiled, ran to the end, and every assertion held.</summary>
    public bool Success => Errors.Count == 0 && Failed == 0 && ExitCode == 0 && !Crashed && !Stopped;

    /// <summary>Compile errors, or a reason the program could not be run.</summary>
    public IReadOnlyList<string> Errors { get; private init; } = [];

    /// <summary>One <c>file(line,col): message</c> per failed assertion.</summary>
    public IReadOnlyList<string> Failures { get; private init; } = [];

    public int Passed { get; private init; }
    public int Failed { get; private init; }

    /// <summary>How many <c>#view</c> values were written back into the source.</summary>
    public int Views { get; private init; }

    /// <summary>
    /// Directives — <c>#view</c> and <c>#assert</c> alike — the run never reached, each written
    /// back as <c>undefined</c>. Deliberately neither a pass nor a failure and not part of
    /// <see cref="Success"/>: an assertion inside a branch the run does not take is honest, not
    /// broken. What would be dishonest is hiding it, which this count prevents.
    /// </summary>
    public int Undefined { get; private init; }

    /// <summary>
    /// The program never reported that its body finished, so it died on the way. Kept apart
    /// from a non-zero exit code, which is a program that ended and said so.
    /// </summary>
    public bool Crashed { get; private init; }

    /// <summary>
    /// Directives left unanswered by a crashed run, their lines blanked. Deliberately not
    /// folded into <see cref="Undefined"/>: "the run did not take this branch" and "the run
    /// died before we know" are different claims, and telling them apart is the whole reason
    /// the program announces that it finished.
    /// </summary>
    public int Unreported { get; private init; }

    /// <summary>
    /// Why the run stopped on purpose before its end, as a positioned diagnostic, or null when it
    /// did not. A stopped run fails without having crashed: everything up to the stop is known,
    /// so its lines are annotated, and an under-mocked test is never green.
    /// </summary>
    public string? Stop { get; private init; }

    public bool Stopped => Stop is not null;

    /// <summary>
    /// What the program itself printed. Verbatim — its output and its records travel on
    /// different file descriptors, so there is nothing to take out.
    /// </summary>
    public string Output { get; private init; } = "";

    public int ExitCode { get; private init; }

    /// <summary>
    /// The blocks the run wrote to the spec. Not part of <see cref="Success"/>: a save happens
    /// before the build, whatever the run then does, so a failed run may well have saved.
    /// </summary>
    public IReadOnlyList<SavedBlock> Saved { get; private init; } = [];

    /// <summary>One sentence per callee <c>#save</c> the run could not honour.</summary>
    public IReadOnlyList<string> Unsaved { get; private init; } = [];

    /// <summary>This result, carrying what the save before it wrote.</summary>
    internal TestResult WithSave(SaveResult save) =>
        new()
        {
            Errors = Errors,
            Failures = Failures,
            Passed = Passed,
            Failed = Failed,
            Views = Views,
            Undefined = Undefined,
            Crashed = Crashed,
            Unreported = Unreported,
            Stop = Stop,
            Output = Output,
            ExitCode = ExitCode,
            Saved = save.Saved,
            Unsaved = save.Unsaved,
        };

    public static TestResult Fail(IReadOnlyList<string> errors) => new() { Errors = errors };

    public static TestResult Fail(string error) => Fail([error]);

    /// <summary>A run that started and then failed, with what it printed before it did.</summary>
    public static TestResult Fail(string error, string output) =>
        new() { Errors = [error], Output = output };

    internal static TestResult Ran(
        string output, int exitCode, IReadOnlyList<string> failures,
        int passed, int views, int undefined, bool crashed, int unreported, string? stop) =>
        new()
        {
            Output = output,
            ExitCode = exitCode,
            Failures = failures,
            Passed = passed,
            Failed = failures.Count,
            Views = views,
            Undefined = undefined,
            Crashed = crashed,
            Unreported = unreported,
            Stop = stop,
        };
}
