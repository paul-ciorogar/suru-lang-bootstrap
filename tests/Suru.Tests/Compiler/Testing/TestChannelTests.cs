using System.Diagnostics;
using Suru.Compiler;
using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Semantic;
using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// The channel's failures, each its own sentence. A run that fails on the channel leaves the
/// source unwritten, since nothing it reported can be trusted to be the whole story.
/// <para>
/// Most of them cannot be produced from Suru — nothing in the language exits mid-run, writes a
/// raw byte or floods stdout on purpose — so <see cref="CChildren"/> stand in for the test build
/// and are driven against <see cref="TestChannel"/> directly. They are also the first direct
/// tests of the shim.
/// </para>
/// </summary>
[Collection("Integration")]
public class TestChannelTests : IClassFixture<CChildren>
{
    /// <summary>Short, because the run is meant to be killed at this deadline.</summary>
    private static readonly TestOptions Hang =
        new(TestOptions.Default.Connect, TimeSpan.FromMilliseconds(200));

    /// <summary>Short, because the child is meant never to connect.</summary>
    private static readonly TestOptions NoConnect =
        new(TimeSpan.FromMilliseconds(100), TestOptions.Default.Run);

    private readonly CompiledFixtures _fixtures;
    private readonly CChildren _children;

    public TestChannelTests(CompiledFixtures fixtures, CChildren children)
    {
        _fixtures = fixtures;
        _children = children;
    }

    [Fact]
    public void AProgramThatNeverEndsIsKilledAtTheRunDeadline()
    {
        Assert.Equal(
            ["The program connected but did not finish within 200ms, and was killed. Raise it with --timeout=<ms>."],
            _fixtures.GetFailedTestRun("hang", "main", Hang).Errors);
    }

    [Fact]
    public void AKilledRunLeavesTheSourceUnwritten()
    {
        // The '#view' before the loop did send its frame; it is still not written back.
        Assert.Equal(
            File.ReadAllText(CompiledFixtures.FixturePath("hang")),
            _fixtures.GetFailedTestRun("hang", "main", Hang).Source);
    }

    /// <summary>
    /// The Suru end of the line-buffered stdout: the program's 'printLn' ran before the loop,
    /// and a killed process takes a full buffer down with it.
    /// </summary>
    [Fact]
    public void AKilledRunStillShowsWhatTheProgramPrinted()
    {
        Assert.Equal("1\n", _fixtures.GetFailedTestRun("hang", "main", Hang).Output);
    }

    [Fact]
    public void AStalledRunCarriesWhatItPrinted()
    {
        var child = _children.Build("prints-then-stalls", """
            int main(void)
            {
                printf("before\n");
                fflush(stdout);
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                sleep(30);
                return 0;
            }
            """);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, Hang));
        Assert.Equal(
            "The program connected but did not finish within 200ms, and was killed. Raise it with --timeout=<ms>.",
            error.Message);
        Assert.Equal("before\n", error.Output);
    }

    /// <summary>
    /// No <c>fflush</c>: the shim's line buffering is what gets the line out of a process that is
    /// then killed. Without it the line dies in a full buffer.
    /// </summary>
    [Fact]
    public void TheShimLineBuffersStdout()
    {
        var child = _children.Build("prints-unflushed-then-stalls", """
            int main(void)
            {
                printf("unflushed\n");
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                sleep(30);
                return 0;
            }
            """);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, Hang));
        Assert.Equal("unflushed\n", error.Output);
    }

    [Fact]
    public void AFrameErrorCarriesWhatTheProgramPrinted()
    {
        var child = _children.Build("prints-then-garbage", """
            int main(void)
            {
                int fd;
                printf("before\n");
                fflush(stdout);
                fd = connect_channel();
                write(fd, "garbage\n", 8);
                return 0;
            }
            """, withShim: false);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, TestOptions.Default));
        Assert.Equal("before\n", error.Output);
    }

    [Fact]
    public void AProgramThatExitsWithoutConnectingSaysSo()
    {
        var child = _children.Build("exits", "int main(void) { return 3; }", withShim: false);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, NoConnect));
        Assert.Equal(
            "The program exited with 3 without ever connecting to the test channel.",
            error.Message);
    }

    [Fact]
    public void AProgramThatNeverConnectsIsKilledAtTheConnectDeadline()
    {
        var child = _children.Build("never-connects", "int main(void) { sleep(30); return 0; }", withShim: false);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, NoConnect));
        Assert.Equal(
            "The program did not reach the test channel within 100ms. Raise it with --connect-timeout=<ms>.",
            error.Message);
    }

    [Fact]
    public void AProgramThatConnectsAndStallsIsKilledAtTheRunDeadline()
    {
        var child = _children.Build("stalls", """
            int main(void)
            {
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                sleep(30);
                return 0;
            }
            """);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, Hang));
        Assert.Equal(
            "The program connected but did not finish within 200ms, and was killed. Raise it with --timeout=<ms>.",
            error.Message);
    }

    [Fact]
    public void AProgramThatConnectsAndNeverBeginsSaysSo()
    {
        var child = _children.Build("never-begins", "int main(void) { return 0; }");
        var run = TestChannel.Run(child, TestOptions.Default);
        var sourcePath = Write("never-begins.suru", "fn main() void { }\n");

        var error = Assert.Throws<TestChannelException>(
            () => Report(sourcePath, run));
        Assert.Equal("The program connected to the test channel and never began its body.", error.Message);
    }

    [Fact]
    public void ACrashedRunKeepsWhatItReportedAndBlanksTheRest()
    {
        // SIGKILL rather than abort(): a core-dumping signal hands the process to the system's
        // crash reporter, which can hold it open, socket and all, past the run deadline.
        var child = _children.Build("crashes", """
            #include <signal.h>

            int main(void)
            {
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                begin("view"); suru_field("id", "%d", 0); suru_field("value", "%d", 7); suru_frame_end();
                raise(SIGKILL);
                return 0;
            }
            """);

        var run = TestChannel.Run(child, TestOptions.Default);
        Assert.Equal([Frame.RunStarted, Frame.View], run.Frames.Select(frame => frame.Kind));

        // The second line holds a stale value from an earlier run, which a crash must not leave
        // standing as if this run had confirmed it.
        var sourcePath = Write("crashes.suru", """
            fn main() void {
              let a i64: 7
              #view a:
              let b i64: 8
              #view b: 8
            }

            """);
        var result = Report(sourcePath, run);

        Assert.True(result.Crashed);
        Assert.Equal(1, result.Unreported);
        Assert.Equal(0, result.Undefined);
        Assert.Equal("""
            fn main() void {
              let a i64: 7
              #view a: 7
              let b i64: 8
              #view b:
            }

            """, File.ReadAllText(sourcePath));
    }

    /// <summary>
    /// What a live body sends for a value it does not have: the word as the format, the value's
    /// raw bits still passed and dropped, as the emitted code does. A '#view' shows it, and an
    /// '#assert' on it is a failure rather than the neutral 'undefined' of an unreached one.
    /// </summary>
    [Fact]
    public void AnUndefinedValueIsViewedAndFailsItsAssert()
    {
        var child = _children.Build("undefined-values", """
            int main(void)
            {
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                begin("view"); suru_field("id", "%d", 0); suru_field("value", "undefined", 7LL); suru_frame_end();
                begin("assert"); suru_field("id", "%d", 1); suru_field("outcome", "%s", "fail");
                suru_field("actual", "undefined", 50LL); suru_field("expected", "%lld", 50LL); suru_frame_end();
                begin("run-finished"); suru_field("run", "%d", 0); suru_field("exit", "%d", 0); suru_frame_end();
                return 0;
            }
            """);

        var run = TestChannel.Run(child, TestOptions.Default);
        Assert.Equal(Frame.Undefined, run.Frames[1]["value"]);

        var sourcePath = Write("undefined-values.suru", """
            fn main() void {
              let total i64: 50
              #view total:
              #assert(total, 50): pass
            }

            """);
        var result = Report(sourcePath, run);

        Assert.Equal(["undefined-values.suru(4,3): assert failed: expected 50, got undefined"],
            result.Failures.Select(Path.GetFileName));
        Assert.Equal(0, result.Undefined);
        Assert.Equal("""
            fn main() void {
              let total i64: 50
              #view total: undefined
              #assert(total, 50): fail, got undefined
            }

            """, File.ReadAllText(sourcePath));
    }

    /// <summary>
    /// What a live body does on an undefined condition: the shim's own <c>suru_stop</c>, which
    /// sends the frame and exits. Everything before the stop keeps its value, everything after it
    /// was never reached, and the run is neither finished nor crashed.
    /// </summary>
    [Fact]
    public void ARunStoppedOnAnUndefinedConditionKeepsWhatItReported()
    {
        var child = _children.Build("stops", """
            int main(void)
            {
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                begin("view"); suru_field("id", "%d", 0); suru_field("value", "%d", 7); suru_frame_end();
                printf("before\n");
                suru_stop(3, 3, "undefined-condition");
                printf("after\n");
                return 0;
            }
            """);

        var run = TestChannel.Run(child, TestOptions.Default);
        Assert.Equal([Frame.RunStarted, Frame.View, Frame.Stopped], run.Frames.Select(frame => frame.Kind));
        Assert.Equal("before\n", run.Output);

        // The second view holds a stale value, which a stopped run overwrites: it knows the line
        // was never reached.
        var sourcePath = Write("stops.suru", """
            fn main() void {
              #view 7:
              if true {
              }
              #view 8: 8
            }

            """);
        var result = Report(sourcePath, run, ["n", "m"]);

        Assert.Equal(
            $"{sourcePath}(3,3): 'main': the condition of this 'if' is undefined; " +
            "mock 'n' and 'm' to run past it",
            result.Stop);
        Assert.False(result.Success);
        Assert.False(result.Crashed);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, result.Undefined);
        Assert.Equal(1, result.Views);
        Assert.Equal("""
            fn main() void {
              #view 7: 7
              if true {
              }
              #view 8: undefined
            }

            """, File.ReadAllText(sourcePath));
    }

    [Fact]
    public void AStopWhereThereIsNoConditionIsAChannelError()
    {
        var child = _children.Build("stops-nowhere", """
            int main(void)
            {
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();
                suru_stop(1, 1, "undefined-condition");
                return 0;
            }
            """);

        var run = TestChannel.Run(child, TestOptions.Default);
        var sourcePath = Write("stops-nowhere.suru", "fn main() void { }\n");

        var error = Assert.Throws<TestChannelException>(() => Report(sourcePath, run));
        Assert.Equal(
            "The test channel reported a stop at 1,1, where this program has no 'if' or 'while'.",
            error.Message);
    }

    [Fact]
    public void GarbageOnTheChannelIsAFrameError()
    {
        var child = _children.Build("garbage", """
            int main(void)
            {
                int fd = connect_channel();
                write(fd, "garbage\n", 8);
                return 0;
            }
            """, withShim: false);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, TestOptions.Default));
        Assert.Equal(
            "the test channel sent a frame that does not begin with 'Content-Length:'",
            error.Message);
    }

    [Fact]
    public void AFrameCutShortIsReported()
    {
        var child = _children.Build("cut-short", """
            int main(void)
            {
                const char *bytes = "Content-Length: 50\r\n\r\nkind:4:view\n";
                int fd = connect_channel();
                write(fd, bytes, strlen(bytes));
                return 0;
            }
            """, withShim: false);

        var error = Assert.Throws<TestChannelException>(() => TestChannel.Run(child, TestOptions.Default));
        Assert.Equal(
            "The test channel ended in the middle of a frame: the program stopped mid-message.",
            error.Message);
    }

    /// <summary>
    /// A frame error ends the read while the child is still running. It has to be killed, or it
    /// outlives the run that started it. The child leaves its pid beside itself, since a run
    /// that throws hands nothing back.
    /// </summary>
    [Fact]
    public void AChildThatSentGarbageIsKilled()
    {
        var child = _children.Build("garbage-then-sleeps", """
            int main(int argc, char **argv)
            {
                char path[4096];
                FILE *pid;
                int fd;

                (void)argc;
                snprintf(path, sizeof path, "%s.pid", argv[0]);
                pid = fopen(path, "w");
                fprintf(pid, "%d", (int)getpid());
                fclose(pid);

                fd = connect_channel();
                write(fd, "garbage\n", 8);
                sleep(30);
                return 0;
            }
            """, withShim: false);

        Assert.Throws<TestChannelException>(() => TestChannel.Run(child, TestOptions.Default));

        var pid = int.Parse(File.ReadAllText(child + ".pid"));
        Assert.True(Gone(pid, TimeSpan.FromSeconds(2)), $"the child {pid} is still running");
    }

    /// <summary>
    /// Both pipes overfilled at once, interleaved: 1 MiB of stdout, against a pipe buffer of
    /// about 64 KB, and some 400 KB of frames against the socket's. A driver that read either
    /// to the end before the other would block until the deadline.
    /// </summary>
    [Fact]
    public void FloodingStdoutWhileFramingDoesNotDeadlock()
    {
        var child = _children.Build("floods", """
            int main(void)
            {
                static char block[16384];
                int round, i;

                memset(block, 'x', sizeof block);
                begin("run-started"); suru_field("run", "%d", 0); suru_frame_end();

                for (round = 0; round < 64; round++) {
                    fwrite(block, 1, sizeof block, stdout);
                    for (i = 0; i < 200; i++) {
                        begin("view"); suru_field("id", "%d", 0); suru_field("value", "%d", i); suru_frame_end();
                    }
                }

                fflush(stdout);
                begin("run-finished"); suru_field("run", "%d", 0); suru_field("exit", "%d", 0); suru_frame_end();
                return 0;
            }
            """);

        var run = TestChannel.Run(child, new TestOptions(TestOptions.Default.Connect, TimeSpan.FromSeconds(5)));

        Assert.Equal(64 * 16384, run.Output.Length);
        Assert.Equal(2 + 64 * 200, run.Frames.Count);
        Assert.Equal(Frame.RunFinished, run.Frames[^1].Kind);
        Assert.Equal(0, run.ExitCode);
    }

    /// <summary>
    /// What the driver makes of a run of the file's <c>main</c>. The children here stand in for a
    /// build of it, so <c>main</c> is the one live function.
    /// </summary>
    /// <param name="unmocked">The parameters the run is told nobody mocked.</param>
    private static TestResult Report(
        string sourcePath, ChannelRun run, IReadOnlyList<string>? unmocked = null)
    {
        var module = Source.Parse(File.ReadAllText(sourcePath), BuildMode.Test);
        var main = module.Statements.OfType<FunctionDeclaration>().Single(f => f.Name == "main");
        var entry = new TestEntryPoint(
            "main", main, new HashSet<FunctionDeclaration> { main }, unmocked ?? []);
        return TestRun.Report(module, entry, sourcePath, run, saved: []);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_children.Dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static bool Gone(int pid, TimeSpan within)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < within)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited)
                    return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            Thread.Sleep(20);
        }
        return false;
    }
}
