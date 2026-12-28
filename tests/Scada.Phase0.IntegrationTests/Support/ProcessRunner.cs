using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Scada.Phase0.IntegrationTests.Support;

internal sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut, TimeSpan Elapsed)
{
    public string Describe()
        => $"ExitCode={ExitCode} TimedOut={TimedOut} ElapsedMs={Elapsed.TotalMilliseconds:F0}{Environment.NewLine}" +
           $"--- stdout ---{Environment.NewLine}{StdOut}{Environment.NewLine}" +
           $"--- stderr ---{Environment.NewLine}{StdErr}";
}

/// <summary>
/// Launches the built phase-0 executables as separate <c>dotnet &lt;dll&gt;</c> child processes.
/// The DLLs are located relative to the solution root (walking up from the test output directory),
/// in the same <c>Configuration</c> as the test project.
/// </summary>
internal static class ProcessRunner
{
    public const string Simulator = "Scada.RtuSimulator";
    public const string Client = "Scada.ConsoleClient";

    private static readonly Lazy<string> LazyRepoRoot = new(FindRepoRoot);
    private static readonly Lazy<string> LazyConfiguration = new(DetectConfiguration);

    public static string RepoRoot => LazyRepoRoot.Value;

    public static string Configuration => LazyConfiguration.Value;

    public static string SolutionPath => Path.Combine(RepoRoot, "src", "Scada.Phase0.sln");

    public static string ExecutablePath(string exeName)
        => Path.Combine(RepoRoot, "src", exeName, "bin", Configuration, "net10.0", exeName + ".dll");

    public static RunningProcess Start(string exeName, string workingDirectory, params string[] args)
    {
        string dll = ExecutablePath(exeName);
        if (!File.Exists(dll))
        {
            throw new FileNotFoundException(
                $"Built executable not found: '{dll}'. Build src{Path.DirectorySeparatorChar}Scada.Phase0.sln with configuration '{Configuration}' before running two-process tests.",
                dll);
        }

        if (!Directory.Exists(workingDirectory))
            throw new DirectoryNotFoundException($"Working directory does not exist: '{workingDirectory}'.");

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(dll);
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";

        var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start 'dotnet \"{dll}\"'.");

        return new RunningProcess(process);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Scada.Phase0.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find src{Path.DirectorySeparatorChar}Scada.Phase0.sln walking up from '{AppContext.BaseDirectory}'. " +
            "Two-process integration tests require the built solution.");
    }

    private static string DetectConfiguration()
    {
        var tfmDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (tfmDir.Parent is not null && tfmDir.Name.StartsWith("net", StringComparison.OrdinalIgnoreCase))
            return tfmDir.Parent.Name;

        throw new InvalidOperationException(
            $"Unexpected test output directory '{AppContext.BaseDirectory}'; expected " +
            $"...{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}<Configuration>{Path.DirectorySeparatorChar}net10.0{Path.DirectorySeparatorChar}.");
    }
}

/// <summary>A started child process with asynchronously collected stdout/stderr and bounded wait/kill semantics.</summary>
internal sealed class RunningProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly TaskCompletionSource _stdoutClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stderrClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _exitTask;
    private ProcessResult? _result;

    internal RunningProcess(Process process)
    {
        _process = process;
        _process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                _stdoutClosed.TrySetResult();
                return;
            }

            lock (_gate)
                _stdout.AppendLine(e.Data);
        };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                _stderrClosed.TrySetResult();
                return;
            }

            lock (_gate)
                _stderr.AppendLine(e.Data);
        };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _exitTask = _process.WaitForExitAsync();
    }

    public int Id => _process.Id;

    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>
    /// Waits until <paramref name="fragment"/> has appeared in the process's collected stderr (bounded by
    /// <paramref name="timeout"/>). Fails early if the process exits before logging it.
    /// </summary>
    public async Task WaitForStderrAsync(string fragment, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            lock (_gate)
            {
                if (_stderr.ToString().Contains(fragment, StringComparison.Ordinal))
                    return;
            }

            if (_exitTask.IsCompleted)
            {
                string err;
                lock (_gate)
                    err = _stderr.ToString();
                throw new InvalidOperationException(
                    $"Process exited (code {SafeExitCode()}) before logging '{fragment}' to stderr. stderr:{Environment.NewLine}{err}");
            }

            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Process did not log '{fragment}' to stderr within {timeout.TotalMilliseconds:F0}ms.");

            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    private int SafeExitCode()
    {
        try
        {
            return _process.HasExited ? _process.ExitCode : -1;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> for the process to exit. On timeout the whole process tree is killed
    /// and the result is flagged <see cref="ProcessResult.TimedOut"/>. Safe to call more than once.
    /// </summary>
    public async Task<ProcessResult> WaitForExitAsync(TimeSpan timeout)
    {
        if (_result is not null)
            return _result;

        var winner = await Task.WhenAny(_exitTask, Task.Delay(timeout)).ConfigureAwait(false);
        bool timedOut = winner != _exitTask;
        if (timedOut)
        {
            KillTree();
            await Task.WhenAny(_exitTask, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }

        // Give the async output readers a bounded chance to flush remaining lines after exit.
        await Task.WhenAny(
                Task.WhenAll(_stdoutClosed.Task, _stderrClosed.Task),
                Task.Delay(TimeSpan.FromSeconds(3)))
            .ConfigureAwait(false);

        int exitCode = -1;
        if (!timedOut)
        {
            try
            {
                if (_process.HasExited)
                    exitCode = _process.ExitCode;
            }
            catch (InvalidOperationException)
            {
            }
        }

        string stdout;
        string stderr;
        lock (_gate)
        {
            stdout = _stdout.ToString();
            stderr = _stderr.ToString();
        }

        _result = new ProcessResult(exitCode, stdout, stderr, timedOut, _clock.Elapsed);
        return _result;
    }

    public void KillTree()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
        catch (NotSupportedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        KillTree();
        await Task.WhenAny(_exitTask, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        if (_exitTask.IsCompleted)
        {
            try
            {
                _process.Dispose();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
