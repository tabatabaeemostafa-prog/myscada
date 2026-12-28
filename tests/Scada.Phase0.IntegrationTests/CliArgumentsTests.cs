using Scada.Phase0.IntegrationTests.Support;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// Process-level CLI contract for both executables: <c>--help</c> exits 0 with usage, and every invalid argument
/// (unknown flag, missing value, non-numeric number, out-of-range value, non-positive timeout) exits 64 with the
/// usage/error message on stderr and an empty stdout.
/// </summary>
public class CliArgumentsTests
{
    [Theory]
    [InlineData(ProcessRunner.Simulator)]
    [InlineData(ProcessRunner.Client)]
    public async Task Help_PrintsUsage_AndExitsZero(string exe)
    {
        using var work = new TempDir("cli-help");
        await using var process = ProcessRunner.Start(exe, work.Path, "--help");
        var result = await process.WaitForExitAsync(TimeSpan.FromSeconds(15));

        Assert.True(
            !result.TimedOut && result.ExitCode == 0,
            $"{exe} --help: expected exit code 0 within 15s.{Environment.NewLine}{result.Describe()}");
        Assert.False(
            string.IsNullOrWhiteSpace(result.StdOut + result.StdErr),
            $"{exe} --help: expected a non-empty usage text on stdout or stderr.");
        Assert.False(
            result.StdErr.Contains("Unhandled exception", StringComparison.Ordinal),
            $"{exe} --help printed an unhandled exception.{Environment.NewLine}{result.Describe()}");
        Assert.Empty(work.Entries());
    }

    [Theory]
    // Simulator: invalid arguments
    [InlineData(ProcessRunner.Simulator, "--type bogus")]
    [InlineData(ProcessRunner.Simulator, "--port 0")]
    [InlineData(ProcessRunner.Simulator, "--port 70000")]
    [InlineData(ProcessRunner.Simulator, "--interval-ms abc")]
    [InlineData(ProcessRunner.Simulator, "--initial maybe")]
    [InlineData(ProcessRunner.Simulator, "--type analog --initial 1e39")]
    [InlineData(ProcessRunner.Simulator, "--type analog --initial NaN")]
    [InlineData(ProcessRunner.Simulator, "--unknown-flag")]
    [InlineData(ProcessRunner.Simulator, "--port")]
    // Console client: invalid arguments
    [InlineData(ProcessRunner.Client, "--type bogus")]
    [InlineData(ProcessRunner.Client, "--port 0")]
    [InlineData(ProcessRunner.Client, "--port 70000")]
    [InlineData(ProcessRunner.Client, "--max-retries -1")]
    [InlineData(ProcessRunner.Client, "--connect-timeout-ms 0")]
    [InlineData(ProcessRunner.Client, "--gi-timeout-ms -5")]
    [InlineData(ProcessRunner.Client, "--retry-base-delay-ms 0")]
    [InlineData(ProcessRunner.Client, "--unknown-flag")]
    [InlineData(ProcessRunner.Client, "--host")]
    [InlineData(ProcessRunner.Client, "--port")]
    public async Task InvalidArguments_Exit64_AndWriteMessageToStderrOnly(string exe, string argumentLine)
    {
        using var work = new TempDir("cli-invalid");
        string[] args = argumentLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(args);

        await using var process = ProcessRunner.Start(exe, work.Path, args);
        var result = await process.WaitForExitAsync(TimeSpan.FromSeconds(15));

        Assert.True(
            !result.TimedOut && result.ExitCode == 64,
            $"{exe} {argumentLine}: expected exit code 64 within 15s.{Environment.NewLine}{result.Describe()}");
        Assert.True(
            string.IsNullOrEmpty(result.StdOut),
            $"{exe} {argumentLine}: stdout must stay empty for invalid arguments, got:{Environment.NewLine}{result.StdOut}");
        Assert.False(
            string.IsNullOrWhiteSpace(result.StdErr),
            $"{exe} {argumentLine}: usage/error message must be written to stderr.");
        Assert.False(
            result.StdErr.Contains("Unhandled exception", StringComparison.Ordinal),
            $"{exe} {argumentLine}: printed an unhandled exception.{Environment.NewLine}{result.Describe()}");
        Assert.Empty(work.Entries());
    }
}
