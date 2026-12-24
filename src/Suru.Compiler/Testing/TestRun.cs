using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Semantic;

namespace Suru.Compiler.Testing;

/// <summary>
/// Turns what a test build reported back into source annotations and diagnostics: it
/// matches each <see cref="Frame"/> to the directive that emitted it and writes the
/// results into the file the directives came from.
/// <para>
/// The reporting half of a test run. Bytes become frames in <see cref="FrameReader"/> and
/// reach here through <see cref="TestChannel"/>; nothing here knows how a frame travelled,
/// which is what lets the channel change underneath it.
/// </para>
/// </summary>
public static class TestRun
{
    /// <summary>
    /// Written back into a directive's line when the run finished without reaching it: the
    /// absence of a frame, where the directive was compiled and the program never got there.
    /// <para>
    /// Spelled like <see cref="Frame.Undefined"/>, a value the program reached and did not have,
    /// on purpose: in both cases the line has no value to show. An <c>#assert</c> keeps the two
    /// apart, since one on an undefined value is <c>fail, got undefined</c>.
    /// </para>
    /// </summary>
    internal const string Undefined = "undefined";

    /// <summary>
    /// Written back instead when the run <i>did not</i> finish. A stale value from an earlier
    /// run is a fresh-looking lie about a run that never reached the line, and
    /// <see cref="Undefined"/> would be the same lie in the compiler's own words: it means
    /// "reached the end, never hit this", which is precisely what did not happen. Blanking says
    /// only that nothing is known, and re-annotating a blank line reproduces it.
    /// </summary>
    private const string Unknown = "";

    /// <param name="entry">
    /// The function under test and the functions whose directives the run executed. Only their
    /// lines are annotated: every other function ran its production body, and writing
    /// <c>undefined</c> into its lines would claim they were considered and not reached.
    /// </param>
    /// <param name="saved">
    /// The <c>#save</c>s whose blocks were written to the spec. Each becomes <c>#spec</c> in the
    /// same write as the annotations, since the source now holds that saved test.
    /// </param>
    public static TestResult Report(
        Module module, TestEntryPoint entry, string sourcePath, ChannelRun run,
        IReadOnlyList<TestRefDirective> saved)
    {
        var directives = CollectDirectives(entry.Live);

        // Keyed by position rather than by line, though a line carries one directive: the
        // column is what finds the '#' once a frame carries a position of its own, and the
        // key costs nothing until then.
        var annotations = new Dictionary<SourcePosition, string>();

        // Keyed by directive id rather than counted as frames arrive, because a loop is the
        // first construct that can report the same directive more than once: counting frames
        // would report a ten-iteration loop as ten passes with ten identical diagnostics.
        var viewed = new HashSet<int>();
        var outcomes = new Dictionary<int, bool>();
        var failureText = new Dictionary<int, string>();
        bool started = false, finished = false;
        string? stop = null;

        var pending = new HashSet<int>(directives.Keys);

        foreach (var frame in run.Frames)
        {
            switch (frame.Kind)
            {
                case Frame.RunStarted:
                    started = true;
                    continue;
                case Frame.RunFinished:
                    finished = true;
                    continue;
                case Frame.Stopped:
                    stop = Stop(entry, sourcePath, frame);
                    continue;
                case Frame.Overflow:
                    // The one thing a directive must never be annotated for: the program had a
                    // value and could not send it. Writing 'undefined' here would be the
                    // compiler disclaiming knowledge it was explicitly told exists.
                    throw new TestChannelException(
                        $"The test channel overflowed on the field '{frame["key"]}': " +
                        "the value was dropped rather than sent short.");
                case Frame.View:
                case Frame.Assert:
                    break;
                default:
                    // An unknown kind is skipped, per the protocol, so the event set can grow
                    // without a flag day.
                    continue;
            }

            var directive = Directive(directives, frame);
            var position = directive.Position;
            var id = Id(frame);
            pending.Remove(id);

            if (frame.Kind == Frame.View)
            {
                // Last hit wins: a '#view' shows a value, and in a loop the last one is the
                // value the line ends up holding.
                annotations[position] = Field(frame, "value");
                viewed.Add(id);
                continue;
            }

            var outcome = Field(frame, "outcome");
            var actual = Field(frame, "actual");
            var expected = Field(frame, "expected");

            // Two words, agreed between the emitted code and here. A third means one of the
            // two is broken, and guessing which would hide it.
            var held = outcome switch
            {
                "pass" => true,
                "fail" => false,
                _ => throw new TestChannelException(
                    $"The test channel sent an assert with an outcome of '{outcome}', " +
                    "which is neither 'pass' nor 'fail'."),
            };

            // An assertion is sticky, where a '#view' is last-hit-wins: one that ever failed
            // reads 'fail' with the first failing iteration's value, since a later pass does not
            // undo an earlier failure. It also agrees on every program with the intended
            // fail-fast end state, under which the first failure is the only one.
            outcomes[id] = outcomes.GetValueOrDefault(id, true) && held;

            if (held)
            {
                if (!failureText.ContainsKey(id))
                    annotations[position] = "pass";
            }
            else
            {
                if (failureText.TryAdd(
                        id,
                        $"{sourcePath}({position.Line},{position.Column}): " +
                        $"assert failed: expected {expected}, got {actual}"))
                    annotations[position] = $"fail, got {actual}";
            }
        }

        if (!started && !finished && stop is null)
            throw new TestChannelException(
                "The program connected to the test channel and never began its body.");

        // run-finished is what tells two silences apart. After it, an unreported directive is
        // 'undefined' — never reached — an answer that needs no notion of a branch, so it will
        // hold for an unreached '#view-step-N' or an unmocked parameter too. Without it the
        // program died on the way, and nothing is known about the line at all. A stop ends the
        // run as deliberately as finishing does: everything before it is known, and nothing
        // after it was reached.
        var ended = finished || stop is not null;
        foreach (var id in pending)
            annotations[directives[id].Position] = ended ? Undefined : Unknown;

        Annotate(sourcePath, annotations, saved);

        // Source order, since the parser numbers directives as it meets them. Outside a loop
        // that is also arrival order; inside one, source order is the readable answer.
        var failures = failureText.OrderBy(entry => entry.Key).Select(entry => entry.Value).ToList();

        return TestResult.Ran(
            run.Output, run.ExitCode, failures,
            passed: outcomes.Values.Count(held => held),
            views: viewed.Count,
            undefined: ended ? pending.Count : 0,
            crashed: !ended,
            unreported: ended ? 0 : pending.Count,
            stop: stop);
    }

    /// <summary>
    /// The diagnostic for a run that stopped, positioned at the statement it stopped at. A frame
    /// carries a position rather than an id, since only directives have ids, so the statement is
    /// found by its position among the live functions' code; one that is not there is a frame
    /// about code this run does not have.
    /// </summary>
    private static string Stop(TestEntryPoint entry, string sourcePath, Frame frame)
    {
        var reason = Field(frame, "reason");
        if (reason != Frame.UndefinedCondition)
            throw new TestChannelException(
                $"The test channel sent a '{frame.Kind}' for a reason this compiler does not know: '{reason}'.");

        var position = new SourcePosition(Number(frame, "line"), Number(frame, "column"));
        var keyword = entry.Live
            .SelectMany(FunctionBody.Statements)
            .Where(statement => statement.Position == position)
            .Select(statement => statement switch
            {
                IfStatement => "if",
                WhileStatement => "while",
                _ => null,
            })
            .FirstOrDefault(keyword => keyword is not null)
            ?? throw new TestChannelException(
                $"The test channel reported a stop at {position.Line},{position.Column}, " +
                "where this program has no 'if' or 'while'.");

        // The parameters nobody mocked are the only source of 'undefined' yet, so they are the
        // whole of the advice.
        var advice = entry.Unmocked.Count == 0 ? "" : $"; mock {Names(entry.Unmocked)} to run past it";

        return $"{sourcePath}({position.Line},{position.Column}): '{entry.Name}': " +
               $"the condition of this '{keyword}' is undefined{advice}";
    }

    /// <summary><c>'a'</c>, <c>'a' and 'b'</c>, <c>'a', 'b' and 'c'</c>.</summary>
    private static string Names(IReadOnlyList<string> names)
    {
        var quoted = names.Select(name => $"'{name}'").ToList();
        return quoted.Count == 1
            ? quoted[0]
            : $"{string.Join(", ", quoted[..^1])} and {quoted[^1]}";
    }

    private static int Number(Frame frame, string key) =>
        int.TryParse(Field(frame, key), out var number)
            ? number
            : throw new TestChannelException(
                $"The test channel sent a '{frame.Kind}' whose {key} is not a number: '{frame[key]}'.");

    /// <summary>
    /// The directive a frame is about. A frame carries only an id, so one this does not find is
    /// a frame with nothing to annotate — which would go quiet rather than wrong, and so is
    /// worth saying out loud.
    /// </summary>
    private static Directive Directive(IReadOnlyDictionary<int, Directive> directives, Frame frame)
    {
        var id = Id(frame);

        return directives.TryGetValue(id, out var directive)
            ? directive
            : throw new TestChannelException(
                $"The test channel reported a '{frame.Kind}' for directive {id}, " +
                "which is not in this program.");
    }

    private static int Id(Frame frame) =>
        int.TryParse(Field(frame, "id"), out var id)
            ? id
            : throw new TestChannelException(
                $"The test channel sent a '{frame.Kind}' whose id is not a number: '{frame["id"]}'.");

    private static string Field(Frame frame, string key) =>
        frame[key]
            ?? throw new TestChannelException(
                $"The test channel sent a '{frame.Kind}' with no '{key}' field.");

    /// <summary>
    /// Every directive of the live functions, by id, however deeply nested. Only a live body
    /// emits a directive, so a frame whose id is not here came from code this run should not
    /// have, and <see cref="Directive(IReadOnlyDictionary{int, Directive}, Frame)"/> says so.
    /// </summary>
    private static Dictionary<int, Directive> CollectDirectives(IEnumerable<FunctionDeclaration> live)
    {
        var directives = new Dictionary<int, Directive>();
        foreach (var function in live)
            foreach (var statement in FunctionBody.Statements(function))
                switch (statement)
                {
                    case ViewDirective view:
                        directives[view.Id] = view;
                        break;
                    case AssertDirective assert:
                        directives[assert.Id] = assert;
                        break;
                }

        return directives;
    }

    /// <summary>
    /// Writes each annotation into its directive's line, leaving line endings — CRLF included —
    /// as they were.
    /// <para>
    /// A line carries one directive, so no annotation has to be placed around another.
    /// </para>
    /// </summary>
    private static void Annotate(
        string sourcePath, IReadOnlyDictionary<SourcePosition, string> annotations,
        IReadOnlyList<TestRefDirective> saved)
    {
        if (annotations.Count == 0 && saved.Count == 0)
            return;

        var lines = File.ReadAllText(sourcePath).Split('\n');

        foreach (var testRef in saved)
        {
            var index = testRef.Position.Line - 1;
            if (index >= 0 && index < lines.Length)
                lines[index] = SavedAsSpec(lines[index], testRef.Position.Column - 1);
        }

        foreach (var (position, text) in annotations)
        {
            var index = position.Line - 1;
            if (index < 0 || index >= lines.Length)
                continue;

            var line = lines[index];
            var carriageReturn = line.EndsWith('\r') ? "\r" : "";
            var body = carriageReturn.Length > 0 ? line[..^1] : line;

            lines[index] = Annotated(body, text) + carriageReturn;
        }

        File.WriteAllText(sourcePath, string.Join('\n', lines));
    }

    /// <summary>
    /// <c>#save bulk</c> as <c>#spec bulk</c>. The word follows the <c>#</c>, perhaps after spaces,
    /// since the lexer reads them as two tokens.
    /// </summary>
    private static string SavedAsSpec(string line, int hash)
    {
        var word = hash + 1;
        while (word < line.Length && line[word] is ' ' or '\t')
            word++;

        return string.CompareOrdinal(line, word, "save", 0, 4) == 0
            ? line[..word] + "spec" + line[(word + 4)..]
            : line;
    }

    /// <summary>
    /// Replaces everything after the directive's colon, or appends one if it has never been
    /// annotated. Idempotent: annotating an already-annotated directive reproduces it.
    /// <para>
    /// The first colon after the <c>#</c> is always the right one, because no expression can
    /// contain a colon — it appears only in <c>let</c>, in an assignment and in a directive.
    /// </para>
    /// <para>
    /// Empty text leaves the colon bare rather than trailing a space after it, so a blanked
    /// line reproduces itself the next time round exactly as an annotated one does.
    /// </para>
    /// </summary>
    private static string Annotated(string line, string text)
    {
        var hash = line.IndexOf('#');
        var colon = hash < 0 ? -1 : line.IndexOf(':', hash);
        var head = colon >= 0 ? line[..(colon + 1)] : line.TrimEnd() + ":";
        return text.Length == 0 ? head : $"{head} {text}";
    }
}
