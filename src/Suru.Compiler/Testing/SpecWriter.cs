using System.Text;
using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Testing;

/// <summary>
/// Writes a <see cref="SpecFile"/> in its fixed layout (<c>doc/spec-file.md</c>, "Layout").
/// <para>
/// Blocks are sorted rather than kept in the order they were read or saved: moving a function
/// in the source, or saving a new test, must not move the blocks around it in a diff.
/// </para>
/// </summary>
internal static class SpecWriter
{
    public static string Write(SpecFile file)
    {
        var output = new StringBuilder();
        var functions = file.Functions
            .Where(function => function.Tests.Count > 0)
            .OrderBy(function => function.Name, StringComparer.Ordinal);

        foreach (var function in functions)
        {
            if (output.Length > 0)
                output.Append('\n');
            WriteFunction(output, function);
        }

        return output.ToString();
    }

    private static void WriteFunction(StringBuilder output, TestSpecFunction function)
    {
        output.Append($"fn {function.Name} {{\n");

        // A function's own tests first, then the tests of others it runs live in.
        var tests = function.Tests
            .OrderBy(test => test.Root is not null)
            .ThenBy(test => test.Root ?? "", StringComparer.Ordinal)
            .ThenBy(test => test.Name, StringComparer.Ordinal);

        var first = true;
        foreach (var test in tests)
        {
            if (!first)
                output.Append('\n');
            first = false;

            if (test.Lines.Count == 0)
            {
                output.Append($"  spec {test.Ref} {{}}\n");
                continue;
            }

            output.Append($"  spec {test.Ref} {{\n");
            foreach (var line in test.Lines)
                output.Append("    ").Append(LineOf(line)).Append('\n');
            output.Append("  }\n");
        }

        output.Append("}\n");
    }

    /// <summary>A line as the spec spells it, which is also how a report quotes it.</summary>
    internal static string LineOf(TestSpecLine line) => line switch
    {
        TestSpecMock mock => $"mock {mock.Name}: {mock.Value.Text}",
        TestSpecMockCall { Kind: MockKind.Value } call => $"mock {call.Name}(): {call.Value!.Text}",
        TestSpecMockCall { Kind: MockKind.Pass } call => $"mock {call.Name}() pass",
        TestSpecMockCall { Kind: MockKind.Skip } call => $"mock {call.Name}() skip",
        TestSpecAssert assert => $"assert({assert.Actual.Text}, {assert.Expected.Text})",
        _ => throw new InvalidOperationException($"no spec line for {line.GetType().Name}"),
    };
}
