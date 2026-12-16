using Suru.Compiler.Debug;
using SuruCompiler = Suru.Compiler.Compiler;

namespace Suru.Tests.Integration;

/// <summary>
/// The LLVM dump is the one stage that cannot be checked without LLVM, so it
/// drives a real compile rather than going through <see cref="CompiledFixtures"/>,
/// which does not take dump options.
/// </summary>
[Collection("Integration")]
public class DumpIntegrationTests : IDisposable
{
    private readonly string _buildDir =
        Path.Combine(Path.GetTempPath(), "suru-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_buildDir))
            Directory.Delete(_buildDir, recursive: true);
    }

    [Fact]
    public void DumpsLlvmIrAndNothingElse()
    {
        var dump = Compile(Dump.Llvm);

        Assert.Contains("===== llvm ir =====", dump);
        Assert.Contains("define i32 @main", dump);
        Assert.Contains("declare i32 @printf", dump);
        Assert.DoesNotContain("===== tokens =====", dump);
    }

    [Fact]
    public void DumpsEveryStageInPipelineOrder()
    {
        var dump = Compile(Dump.All);

        var titles = new[] { "tokens", "ast after parse", "ast after semantic analysis", "llvm ir" };
        var positions = titles.Select(title => dump.IndexOf($"===== {title} =====", StringComparison.Ordinal)).ToList();

        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public void WritesNothingWhenNoStageIsEnabled()
    {
        Assert.Equal("", Compile(Dump.None));
    }

    [Fact]
    public void EveryStackSlotSitsInTheEntryBlock()
    {
        // Suru's 'main' rather than the C entry point, which holds no bindings of its own.
        var dump = Compile(Dump.Llvm, "if");
        var main = dump[dump.IndexOf("define internal void @suru.main()", StringComparison.Ordinal)..];

        // 'entry' is the frame and nothing else: allocas, then the jump into the code.
        var entry = main[main.IndexOf("entry:", StringComparison.Ordinal)..];
        entry = entry[..entry.IndexOf("body:", StringComparison.Ordinal)];

        Assert.Contains("alloca", entry);
        Assert.Contains("br label %body", entry);
        Assert.DoesNotContain("call", entry);
        Assert.DoesNotContain("alloca", main[main.IndexOf("body:", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void ABranchEmitsLabelledBasicBlocks()
    {
        var dump = Compile(Dump.Llvm, "if");

        // Substrings rather than whole labels: LLVM uniquifies a name it has already used.
        Assert.Contains("br i1 ", dump);
        Assert.Contains("if.then", dump);
        Assert.Contains("if.else", dump);
        Assert.Contains("if.end", dump);
    }

    [Fact]
    public void FunctionsAreInternalQualifiedAndEmittedAfterMain()
    {
        var dump = Compile(Dump.Llvm, "functions");

        // The C entry point first, so the IR opens with where the program starts.
        Assert.True(
            dump.IndexOf("define i32 @main()", StringComparison.Ordinal)
            < dump.IndexOf("define internal", StringComparison.Ordinal));

        // A nested function is qualified by the one around it, and nothing a Suru program
        // declares is visible outside the module.
        Assert.Contains("define internal i64 @hypotenuseSquared.sq(i64 %x)", dump);
        Assert.DoesNotContain("define i64", dump);

        // A parameter is stored into its own slot, so it can be loaded and assigned like a 'let'.
        Assert.Contains("store i64 %n, ptr %n.addr", dump);

        // 'sign' returns from every arm; the block left open after them is declared unreachable.
        Assert.Contains("unreachable", dump);
    }

    [Fact]
    public void MainIsAnInternalFunctionTheEntryPointCalls()
    {
        var dump = Compile(Dump.Llvm, "main");

        // The C entry point is still the module's first function, and Suru's 'main' is an
        // ordinary internal one under a symbol no identifier can spell.
        Assert.True(
            dump.IndexOf("define i32 @main()", StringComparison.Ordinal)
            < dump.IndexOf("define internal void @suru.main()", StringComparison.Ordinal));
        Assert.Contains("call void @suru.main()", dump);
    }

    [Fact]
    public void AConstantIsAnImmediateWithNoSlotOrGlobal()
    {
        var dump = Compile(Dump.Llvm, "constants");
        var scaled = dump[dump.IndexOf("define internal i64 @scaled", StringComparison.Ordinal)..];
        scaled = scaled[..scaled.IndexOf('}')];

        Assert.Contains("mul i64 %n1, 12", scaled);
        Assert.Contains("add i64 %0, -3", scaled);
        Assert.DoesNotContain("@rate", dump);
        Assert.DoesNotContain("%rate", dump);
    }

    [Fact]
    public void AndOrBranchToAPhiInsteadOfComputingBothSides()
    {
        var dump = Compile(Dump.Llvm, "short-circuit");

        Assert.Contains("and.rhs", dump);
        Assert.Contains("and.end", dump);
        Assert.Contains("or.rhs", dump);
        Assert.Contains("or.end", dump);
        Assert.Contains("phi i1", dump);

        // The bitwise forms evaluate both operands, which is what short-circuiting rules out.
        Assert.DoesNotContain("= and i1", dump);
        Assert.DoesNotContain("= or i1", dump);
    }

    [Fact]
    public void FunctionMocksLeaveAProductionBuildUntouched()
    {
        var fixture = CompiledFixtures.FixturePath("mock-function");

        // Its own directory, so the copy's build lands apart from the fixture's.
        var unmockedDir = Path.Combine(_buildDir, "unmocked");
        Directory.CreateDirectory(unmockedDir);
        var unmocked = Path.Combine(unmockedDir, "main.suru");
        File.WriteAllLines(unmocked, File.ReadAllLines(fixture)
            .Where(line => !line.TrimStart().StartsWith("#mock", StringComparison.Ordinal)));

        Assert.Equal(CompilePath(Dump.Llvm, unmocked), CompilePath(Dump.Llvm, fixture));
    }

    // Live bodies exist only for a test run's function under test and what it passes to.
    [Fact]
    public void AProductionBuildHasOneBodyPerFunction()
    {
        Assert.DoesNotContain(".live", Compile(Dump.Llvm, "mock-function"));
    }

    // The defined bit is a test build's alone: the inert twin keeps the production signature.
    // The run has no caller, so the function under test's parameter arrives undefined.
    [Fact]
    public void ALiveBodyTakesAndReturnsTaggedValues()
    {
        var dump = TestDump("mock-function", "price");

        Assert.Contains("define internal { i64, i1 } @price.live({ i64, i1 } %qty)", dump);
        Assert.Contains("define internal i64 @price(i64 %qty)", dump);
        // { i64 0, i1 false }, which LLVM prints as all zeros.
        Assert.Contains("call { i64, i1 } @price.live({ i64, i1 } zeroinitializer)", dump);
    }

    // Production code cannot hold the bit, so a live body runs it only on defined arguments, and
    // a result it did not compute comes back undefined.
    [Fact]
    public void ALiveBodyRunsAnInertCallOnlyOnDefinedArguments()
    {
        var dump = TestDump("live-calls", "main");

        Assert.Contains("br i1 %x.defined, label %square.run, label %square.end", dump);
        Assert.Matches(@"%square\d* = phi i64 \[ %square\d*, %square\.run \], \[ 0, %body \]", dump);
        Assert.Contains("label %report.run, label %report.end", dump);
        Assert.Contains("label %printLn.run, label %printLn.end", dump);
    }

    // A directive reads the bit too: a value it does not have goes on the wire as a word, and an
    // assert with an undefined side fails whatever the raw values hold.
    [Fact]
    public void ALiveBodyReportsAnUndefinedValueAsSuch()
    {
        var dump = TestDump("directives", "main");

        Assert.Contains(@"c""undefined\00""", dump);
        Assert.Matches(@"%\d+ = select i1 %area\.defined\d*, ptr @\d+, ptr @\d+", dump);
        Assert.Matches(@"%held\d* = and i1 %\d+, %area\.defined\d*", dump);
    }

    // An 'if' or 'while' on a value that may be undefined stops the run there. Production never
    // meets the bit, so it never declares the stop.
    [Theory]
    [InlineData("if")]
    [InlineData("while")]
    public void ALiveBodyStopsOnAnUndefinedCondition(string keyword)
    {
        var dump = TestDump(keyword, "main");

        Assert.Matches($@"br i1 %[\w.]+, label %{keyword}\.go\d*, label %{keyword}\.stop\d*", dump);
        Assert.Matches(@"call void @suru_stop\(i32 \d+, i32 \d+, ptr @\d+\)\s+unreachable", dump);
        Assert.Contains(@"c""undefined-condition\00""", dump);

        Assert.DoesNotContain("suru_stop", Compile(Dump.Llvm, keyword));
    }

    /// <summary>
    /// The LLVM dump of a test run, on a copy of the fixture, because a test run rewrites the
    /// source it is given.
    /// </summary>
    private string TestDump(string fixture, string function)
    {
        var dir = Path.Combine(_buildDir, $"{fixture}-{function}");
        var source = Path.Combine(dir, "main.suru");
        Directory.CreateDirectory(dir);
        File.Copy(CompiledFixtures.FixturePath(fixture), source);

        var writer = new StringWriter();
        var result = new SuruCompiler(source, new DumpOptions(Dump.Llvm, writer)).Test(dir, function);

        // Built and run, not necessarily green: a fixture's failing assert is part of what it shows.
        Assert.Empty(result.Errors);
        return writer.ToString();
    }

    private string Compile(Dump stages, string fixture = "print") =>
        CompilePath(stages, CompiledFixtures.FixturePath(fixture));

    private string CompilePath(Dump stages, string path)
    {
        var writer = new StringWriter();
        var compiler = new SuruCompiler(path, new DumpOptions(stages, writer));

        var result = compiler.Compile(_buildDir);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        return writer.ToString();
    }
}
