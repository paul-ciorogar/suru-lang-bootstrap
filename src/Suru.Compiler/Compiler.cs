using System.Diagnostics;
using LLVMSharp.Interop;
using Suru.Compiler.Lex;
using Suru.Compiler.Parse;
using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Semantic;
using Suru.Compiler.Codegen;
using Suru.Compiler.Debug;
using Suru.Compiler.Testing;
using Suru.Lib;

namespace Suru.Compiler;

public class Compiler
{
    private readonly string _sourcePath;
    private readonly DumpOptions _dumps;

    public Compiler(string sourcePath) : this(sourcePath, DumpOptions.Off) { }

    public Compiler(string sourcePath, DumpOptions dumps)
    {
        _sourcePath = sourcePath;
        _dumps = dumps;
        LLVM.InitializeAllTargetInfos();
        LLVM.InitializeAllTargets();
        LLVM.InitializeAllTargetMCs();
        LLVM.InitializeAllAsmParsers();
        LLVM.InitializeAllAsmPrinters();

    }

    /// <summary>Builds for production: the <c>#</c> directives are never even lexed.</summary>
    public CompilationResult Compile(string buildDir)
    {
        var (failure, module, entry) = Analyze(BuildMode.Production, function: null);
        return failure ?? Emit(buildDir, module!, BuildMode.Production, entry);
    }

    /// <summary>
    /// Builds with the <c>#</c> directives live, calls <paramref name="function"/>, and reports
    /// what its directives saw. Running is the point of the mode: <c>#view</c> and
    /// <c>#assert</c> observe values that exist only at runtime.
    /// <para>
    /// The run starts at the function under test, not at <c>main</c>. Its directives run, and so
    /// do those of every function it reaches through <c>#mock f() pass</c>; every other function
    /// runs its production body.
    /// </para>
    /// <para>
    /// A file that analyzes first writes each block its <c>#save</c>s name to the spec beside it,
    /// whatever the run then does. A run that reports rewrites the source file, annotating each
    /// <c>#view</c> and <c>#assert</c> line of those live functions with its result and turning
    /// each saved <c>#save</c> into <c>#spec</c>.
    /// </para>
    /// </summary>
    /// <param name="function">The function under test, by qualified name, such as <c>outer.helper</c>.</param>
    public TestResult Test(string buildDir, string function) =>
        Test(buildDir, function, TestOptions.Default);

    /// <inheritdoc cref="Test(string, string)"/>
    /// <param name="options">The two deadlines the run answers to.</param>
    public TestResult Test(string buildDir, string function, TestOptions options)
    {
        var (failure, module, entry) = Analyze(BuildMode.Test, function);
        if (failure is not null)
            return TestResult.Fail(failure.Errors);

        // Before the build, since a row holds only the source's literals: how the run ends is a
        // verdict on the code, not on the test, so it cannot decide whether the test is saved.
        var saving = SpecSave.Save(module!, entry!, _sourcePath);
        if (!saving.TryGetValue(out var save))
            return TestResult.Fail(saving.ErrorOr([]));

        return Run(buildDir, module!, entry!, options, save).WithSave(save);
    }

    private TestResult Run(
        string buildDir, Module module, TestEntryPoint entry, TestOptions options, SaveResult save)
    {
        var result = Emit(buildDir, module, BuildMode.Test, entry);
        if (!result.Success)
            return TestResult.Fail(result.Errors);

        // Channel sentences are passed on verbatim: they are written to be read, and a
        // 'Could not run …:' prefix would only get in the way.
        ChannelRun run;
        try
        {
            run = TestChannel.Run(result.OutputPath!, options);
        }
        catch (TestChannelException ex)
        {
            return TestResult.Fail(ex.Message, ex.Output);
        }
        catch (Exception ex)
        {
            return TestResult.Fail($"Could not run {result.OutputPath}: {ex.Message}");
        }

        try
        {
            return TestRun.Report(module, entry, _sourcePath, run,
                save.Saved.Select(block => block.Directive).ToList());
        }
        catch (TestChannelException ex)
        {
            return TestResult.Fail(ex.Message, run.Output);
        }
    }

    /// <summary>
    /// The front end: lex, parse, analyze and, in test mode, choose the function under test.
    /// Split from <see cref="Emit"/> because a test run saves between the two.
    /// </summary>
    /// <param name="function">The function under test; null in a production build.</param>
    /// <returns>A failure, or the module and, in test mode, its test entry.</returns>
    private (CompilationResult? Failure, Module? Module, TestEntryPoint? Entry) Analyze(
        BuildMode mode, string? function)
    {
        if (!File.Exists(_sourcePath))
            return (CompilationResult.Fail($"File not found: {_sourcePath}"), null, null);

        var source = File.ReadAllText(_sourcePath);
        var lexer = new Lexer(source, _sourcePath, mode);

        // 1. Lex
        _dumps.Section(Dump.Tokens, "tokens", () => TokenPrinter.Print(source, _sourcePath, mode));

        // 2. Parse
        Module module;
        try
        {
            module = Parser.Parse(lexer);
        }
        catch (Exception ex) when (ex is ParseException or LexException)
        {
            return (CompilationResult.Fail(ex.Message), null, null);
        }

        _dumps.Section(Dump.Ast, "ast after parse", () => AstPrinter.Print(module));

        // 3. Semantic analysis
        var semanticErrors =  SemanticAnalyzer.Analyze(module);

        // Dumped before the error check: a failed analysis is when you want to see how far
        // typing got.
        _dumps.Section(Dump.TypedAst, "ast after semantic analysis",
            () => AstPrinter.Print(module, withTypes: true));

        if (semanticErrors.Count > 0)
            return (CompilationResult.Fail(semanticErrors), module, null);

        // A test build is about one function, chosen and checked only once the module is known
        // to be sound, since the check reads what analysis resolved.
        TestEntryPoint? entry = null;
        if (mode == BuildMode.Test)
        {
            var prepared = TestEntry.Prepare(module, function
                ?? throw new ArgumentNullException(nameof(function), "a test build needs a function under test"));
            if (!prepared.TryGetValue(out entry))
                return (CompilationResult.Fail(prepared.ErrorOr([])), module, null);
        }

        return (null, module, entry);
    }

    /// <summary>The back end: codegen, verification, the object file and the link.</summary>
    private CompilationResult Emit(string buildDir, Module module, BuildMode mode, TestEntryPoint? entry)
    {
        Directory.CreateDirectory(buildDir);
        var baseName = Path.GetFileNameWithoutExtension(_sourcePath);

        // 4. Codegen → LLVM IR → object file
        LLVMModuleRef llvmModule;
        try
        {
            llvmModule = CodeGenerator.Generate(module, mode, entry);
        }
        catch (CodegenException ex)
        {
            return CompilationResult.Fail($"Internal compiler error: {ex.Message}");
        }

        using var ownedModule = llvmModule;

        // Dumped before verifying: a module that fails verification is the one worth reading.
        _dumps.Section(Dump.Llvm, "llvm ir", llvmModule.PrintToString);

        // Always run, not gated on a flag, so malformed IR is caught here rather than as a
        // crash in the emitted executable.
        if (!llvmModule.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out var verifyError))
            return CompilationResult.Fail($"Internal compiler error: invalid LLVM module: {verifyError}");

        var objectPath = Path.Combine(buildDir, baseName + ".o");

        try
        {
            EmitObjectFile(llvmModule, objectPath);
        }
        catch (Exception ex)
        {
            return CompilationResult.Fail($"Codegen failed: {ex.Message}");
        }

        // 5. Link, plus the test channel's runtime in test mode. The shim is located here rather
        // than in Link so a missing one reads as the broken installation it is, not as a
        // 'Link failed:' quoting cc.
        string? runtimePath = null;
        if (mode == BuildMode.Test)
        {
            runtimePath = RuntimeShim.Locate();
            if (runtimePath is null)
                return CompilationResult.Fail(RuntimeShim.MissingMessage);
        }

        var executablePath = Path.Combine(buildDir, baseName);
        var linkError = Link(objectPath, executablePath, runtimePath);
        if (linkError is not null)
            return CompilationResult.Fail($"Link failed: {linkError}");

        return CompilationResult.Ok(executablePath);
    }

    private static void EmitObjectFile(LLVMModuleRef module, string outputPath)
    {
        var triple = LLVMTargetRef.DefaultTriple;
        if (!LLVMTargetRef.TryGetTargetFromTriple(triple, out var target, out var targetError))
            throw new Exception(targetError);

        var machine = target.CreateTargetMachine(
            triple,
            cpu: "generic",
            features: "",
            level: LLVMCodeGenOptLevel.LLVMCodeGenLevelDefault,
            reloc: LLVMRelocMode.LLVMRelocPIC,
            codeModel: LLVMCodeModel.LLVMCodeModelDefault);

        unsafe { LLVM.SetModuleDataLayout(module, machine.CreateTargetDataLayout()); }
        module.Target = triple;

        if (!machine.TryEmitToFile(module, outputPath, LLVMCodeGenFileType.LLVMObjectFile, out var emitError))
            throw new Exception(emitError);
    }

    /// <summary>
    /// The test channel's runtime, when there is one, is handed to <c>cc</c> as source rather
    /// than as a prebuilt object: compiling it costs about 50 ms.
    /// </summary>
    private static string? Link(string objectPath, string executablePath, string? runtimePath)
    {
        var runtime = runtimePath is null ? "" : $" \"{runtimePath}\"";

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cc",
            Arguments = $"\"{objectPath}\"{runtime} -o \"{executablePath}\"",
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;

        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0 ? null : stderr.Trim();
    }
}
