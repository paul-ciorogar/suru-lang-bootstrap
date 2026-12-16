using System.Collections.Concurrent;
using System.Diagnostics;
using Suru.Compiler.Testing;

namespace Suru.Tests;

/// <summary>
/// Small C programs compiled at test time, standing in for a test build where Suru cannot: a
/// program that crashes mid-run, sends bytes that are not a frame, or floods its stdout on
/// purpose. Linked against the real shim unless a case needs the channel without it.
/// </summary>
public sealed class CChildren : IDisposable
{
    /// <summary>
    /// The shim has no header, so its functions are declared here, together with the two
    /// things every child keeps doing.
    /// </summary>
    public const string Prelude = """
        #include <stdio.h>
        #include <stdlib.h>
        #include <string.h>
        #include <unistd.h>
        #include <sys/socket.h>
        #include <sys/un.h>

        void suru_frame_begin(void);
        void suru_field(const char *key, const char *format, ...);
        void suru_frame_end(void);
        void suru_stop(int line, int column, const char *reason);

        /* Starts a frame; 'kind' is always its first field. */
        static inline void begin(const char *kind)
        {
            suru_frame_begin();
            suru_field("kind", "%s", kind);
        }

        /* The channel opened by hand, for a child that must write what the shim never would. */
        static inline int connect_channel(void)
        {
            struct sockaddr_un addr;
            const char *path = getenv("SURU_TEST_CHANNEL");
            int fd = socket(AF_UNIX, SOCK_STREAM, 0);

            memset(&addr, 0, sizeof addr);
            addr.sun_family = AF_UNIX;
            strncpy(addr.sun_path, path, sizeof addr.sun_path - 1);
            if (connect(fd, (struct sockaddr *)&addr, sizeof addr) != 0)
                exit(99);
            return fd;
        }

        """;

    private readonly ConcurrentDictionary<string, string> _built = new();

    /// <summary>A directory of its own, for the children and anything a case writes beside them.</summary>
    public string Dir { get; } =
        Path.Combine(Path.GetTempPath(), "suru-tests", Guid.NewGuid().ToString("N"));

    public CChildren() => Directory.CreateDirectory(Dir);

    /// <summary>Compiles <paramref name="source"/> after the <see cref="Prelude"/>, once per name.</summary>
    public string Build(string name, string source, bool withShim = true)
        => _built.GetOrAdd(name, _ => Compile(name, source, withShim));

    public void Dispose()
    {
        if (Directory.Exists(Dir))
            Directory.Delete(Dir, recursive: true);
    }

    private string Compile(string name, string source, bool withShim)
    {
        var sourcePath = Path.Combine(Dir, name + ".c");
        var executablePath = Path.Combine(Dir, name);
        File.WriteAllText(sourcePath, Prelude + source);

        var info = new ProcessStartInfo
        {
            FileName = "cc",
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(sourcePath);
        if (withShim)
            info.ArgumentList.Add(RuntimeShim.Locate() ?? throw new InvalidOperationException(RuntimeShim.MissingMessage));
        info.ArgumentList.Add("-o");
        info.ArgumentList.Add(executablePath);

        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"C child '{name}' failed to compile:\n{stderr}");

        return executablePath;
    }
}
