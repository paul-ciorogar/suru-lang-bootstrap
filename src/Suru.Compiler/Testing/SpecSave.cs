using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Semantic;
using Suru.Lib;

namespace Suru.Compiler.Testing;

/// <summary>One block a save wrote: <paramref name="Function"/>'s lines of the test <paramref name="Ref"/>.</summary>
/// <param name="Directive">The <c>#save</c> that asked for it, which the source write turns into <c>#spec</c>.</param>
/// <param name="Function">The holder's qualified name, as the spec names it.</param>
public sealed record SavedBlock(TestRefDirective Directive, string Function, string Ref);

/// <param name="Updated">The spec with the saved blocks in place and every other block as it was read.</param>
/// <param name="Saved">The blocks written, the function under test's first.</param>
/// <param name="Unsaved">One sentence per callee <c>#save</c> this run could not honour.</param>
public sealed record SaveResult(SpecFile Updated, IReadOnlyList<SavedBlock> Saved, IReadOnlyList<string> Unsaved)
{
    public static readonly SaveResult None = new(new SpecFile([]), [], []);
}

/// <summary>
/// Writes a working copy to the spec as the test its <c>#save</c> names
/// (<c>doc/spec-file.md</c>, "Writing").
/// <para>
/// A row holds the source's literals and nothing the run computes, so the save happens before the
/// build and whatever the run then does: a failing assert, a crash or a timeout is a verdict on
/// the code, not on the test, and a test written ahead of its code is meant to fail.
/// </para>
/// </summary>
public static class SpecSave
{
    /// <summary>The spec beside a source file: <c>price.spec</c> for <c>price.suru</c>.</summary>
    public static string PathFor(string sourcePath) => Path.ChangeExtension(sourcePath, ".spec");

    /// <summary>
    /// Saves every block this run's <c>#save</c>s ask for. A spec that does not parse is an error
    /// and is left as it is, since overwriting it would throw away a hand edit.
    /// </summary>
    /// <param name="module">Analyzed in test mode with no errors.</param>
    public static Result<SaveResult, IReadOnlyList<string>> Save(
        Module module, TestEntryPoint entry, string sourcePath)
    {
        // A run with nothing to save never reads the spec, so a broken one cannot stop it.
        var empty = Plan(module, entry, new SpecFile([]));
        if (empty.Saved.Count == 0)
            return Result.Ok<SaveResult, IReadOnlyList<string>>(empty);

        var specPath = PathFor(sourcePath);
        var existing = new SpecFile([]);
        if (File.Exists(specPath))
        {
            var read = SpecFile.Read(File.ReadAllText(specPath), specPath);
            if (!read.TryGetValue(out existing))
                return Result.Error<SaveResult, IReadOnlyList<string>>(
                    [$"{read.ErrorOr(null!)}; nothing was saved"]);
        }

        var result = Plan(module, entry, existing);
        WriteAtomically(specPath, result.Updated.Write());
        return Result.Ok<SaveResult, IReadOnlyList<string>>(result);
    }

    /// <summary>What a save would write into <paramref name="existing"/>, without touching a file.</summary>
    public static SaveResult Plan(Module module, TestEntryPoint entry, SpecFile existing)
    {
        var names = FunctionBody.Functions(module)
            .ToDictionary(function => function.Declaration, function => function.Name,
                (IEqualityComparer<FunctionDeclaration>)ReferenceEqualityComparer.Instance);

        var saved = new List<(SavedBlock Block, FunctionDeclaration Holder)>();
        var unsaved = new List<string>();

        var rootRef = TestRefOf(entry.UnderTest);
        if (rootRef is { Kind: TestRefKind.Save, Root: null })
            saved.Add((new SavedBlock(rootRef, entry.Name, rootRef.Ref), entry.UnderTest));

        // The root's own line names the test it holds, so a callee's block is saved only into that
        // test: one run then never writes blocks of two different tests.
        var heldTest = rootRef is { Kind: TestRefKind.Save or TestRefKind.Spec, Root: null } ? rootRef.Test : null;

        var callees = entry.Live
            .Where(function => !ReferenceEquals(function, entry.UnderTest))
            .Select(function => (Declaration: function, Name: names[function]))
            .OrderBy(function => function.Declaration.Position.Line)
            .ThenBy(function => function.Declaration.Position.Column);

        foreach (var (declaration, name) in callees)
        {
            // A '#save' rooted elsewhere belongs to another function's tests.
            if (TestRefOf(declaration) is not { Kind: TestRefKind.Save } testRef || testRef.Root != entry.Name)
                continue;

            if (testRef.Test == heldTest)
                saved.Add((new SavedBlock(testRef, name, testRef.Ref), declaration));
            else
                unsaved.Add($"'#save {testRef.Ref}' in '{name}' was not saved: " +
                            $"'{entry.Name}' holds no test '{testRef.Test}'");
        }

        var updated = existing;
        foreach (var (block, holder) in saved)
            updated = Replace(updated, block, Row(holder, block.Directive));

        return new SaveResult(updated, saved.Select(save => save.Block).ToList(), unsaved);
    }

    private static TestRefDirective? TestRefOf(FunctionDeclaration function) =>
        function.Body.Statements.FirstOrDefault() as TestRefDirective;

    /// <summary>The holder's own mocks and asserts, in source order, as the spec spells them.</summary>
    private static TestSpec Row(FunctionDeclaration function, TestRefDirective testRef)
    {
        var lines = FunctionBody.Statements(function)
            .Select(Line)
            .OfType<TestSpecLine>()
            .ToList();

        return new TestSpec(testRef.Root, testRef.Test, testRef.Position, lines);
    }

    private static TestSpecLine? Line(Statement statement) => statement switch
    {
        MockDirective mock =>
            new TestSpecMock(mock.Position, mock.Name, new TestSpecValue(mock.ValueText, mock.Value)),
        MockCallDirective mock =>
            new TestSpecMockCall(mock.Position, mock.Name, mock.Kind,
                mock.Value is null ? null : new TestSpecValue(mock.ValueText!, mock.Value)),
        AssertDirective assert =>
            new TestSpecAssert(assert.Position,
                new TestSpecValue(assert.ActualText, assert.Actual),
                new TestSpecValue(assert.ExpectedText, assert.Expected)),
        _ => null,
    };

    /// <summary>
    /// Puts one block in place of the block with the same key, or beside the function's others.
    /// Every other block is kept as it was read, since a value the code cannot place today may
    /// still be placed by hand.
    /// </summary>
    private static SpecFile Replace(SpecFile file, SavedBlock block, TestSpec row)
    {
        var functions = file.Functions.ToList();
        var index = functions.FindIndex(function => function.Name == block.Function);
        if (index < 0)
        {
            functions.Add(new TestSpecFunction(block.Function, row.Position, [row]));
            return new SpecFile(functions);
        }

        var function = functions[index];
        var tests = function.Tests.Where(test => test.Ref != row.Ref).Append(row).ToList();
        functions[index] = function with { Tests = tests };
        return new SpecFile(functions);
    }

    /// <summary>
    /// A temporary file in the same directory renamed over the spec, so a crash mid-write leaves
    /// the old spec or the new one and never half of either.
    /// </summary>
    private static void WriteAtomically(string path, string text)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
