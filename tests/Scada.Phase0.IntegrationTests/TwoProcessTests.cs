using System.Globalization;
using Scada.Phase0.IntegrationTests.Support;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// Two-process end-to-end tests: the built <c>Scada.RtuSimulator.dll</c> and <c>Scada.ConsoleClient.dll</c> are launched
/// as separate <c>dotnet &lt;dll&gt;</c> child processes with a fresh, empty temp working directory and a free loopback port.
/// </summary>
public class TwoProcessTests
{
    private static string PortText(int port) => port.ToString(CultureInfo.InvariantCulture);

    private static void AssertExited(ProcessResult result, int expectedExitCode, string what)
    {
        Assert.True(
            !result.TimedOut && result.ExitCode == expectedExitCode,
            $"{what}: expected exit code {expectedExitCode} but got {(result.TimedOut ? "TIMEOUT (process killed)" : result.ExitCode.ToString(CultureInfo.InvariantCulture))}.{Environment.NewLine}{result.Describe()}");
    }

    private static void AssertNoUnhandledException(ProcessResult result, string what)
    {
        Assert.False(
            result.StdErr.Contains("Unhandled exception", StringComparison.Ordinal),
            $"{what}: stderr contains an unhandled exception.{Environment.NewLine}{result.Describe()}");
    }

    private static string WriteDigitalClientConfig(TempDir configDir, int port)
    {
        string path = Path.Combine(configDir.Path, "scada-client.config.json");
        File.WriteAllText(
            path,
            $$"""
            {
              "schemaVersion": 1,
              "endpoints": [
                {
                  "endpointId": "RTU-001",
                  "host": "127.0.0.1",
                  "port": {{port.ToString(CultureInfo.InvariantCulture)}},
                  "signals": [
                    {
                      "signalId": "RTU-001.FEEDER-01.BREAKER.STATUS",
                      "displayName": "Feeder 01 Breaker Status",
                      "expectedKind": "digital",
                      "commonAddress": 1,
                      "informationObjectAddress": 1001,
                      "acceptedTypeIds": [30],
                      "enabled": true
                    }
                  ]
                }
              ]
            }
            """);
        return path;
    }

    private static void AssertDigitalSampleLine(SampleLine sample)
    {
        Assert.Equal("RTU-001", sample.EndpointId);
        Assert.Equal("RTU-001.FEEDER-01.BREAKER.STATUS", sample.SignalId);
        Assert.Equal("Feeder 01 Breaker Status", sample.DisplayName);
        Assert.Equal("Digital", sample.Type);
        Assert.Equal("1", sample.CommonAddress);
        Assert.Equal("1001", sample.InformationObjectAddress);
        Assert.True(sample.Value is "True" or "False", $"unexpected digital value '{sample.Value}' in: {sample.Raw}");
        Assert.Equal("Good", sample.Quality);
        Assert.True(ConsoleOutput.IsWellFormedTimestamp(sample.Src), $"src timestamp '{sample.Src}' must be yyyy-MM-ddTHH:mm:ss.fffZ in: {sample.Raw}");
        Assert.True(ConsoleOutput.IsWellFormedTimestamp(sample.Recv), $"recv timestamp '{sample.Recv}' must be yyyy-MM-ddTHH:mm:ss.fffZ in: {sample.Raw}");
        Assert.Equal("Connected", sample.State);
        Assert.True(sample.Reason is "Initial" or "Spontaneous", $"unexpected change reason '{sample.Reason}' in: {sample.Raw}");
    }

    [Fact]
    public async Task TwoProcess_DigitalFlow_ConnectsReceivesInitialAndChangedValues_AndWritesNoFiles()
    {
        using var work = new TempDir("two-process-flow");
        using var configDir = new TempDir("two-process-flow-config");
        int port = Wait.GetFreePort();
        string clientConfig = WriteDigitalClientConfig(configDir, port);

        await using var sim = ProcessRunner.Start(
            ProcessRunner.Simulator,
            work.Path,
            "--bind", "127.0.0.1",
            "--port", PortText(port),
            "--type", "digital",
            "--interval-ms", "400",
            "--initial", "true",
            // Wide margins: the client must connect, run its 2s window and stop well before the
            // simulator's own shutdown, even when process startup is slowed by parallel tests.
            "--run-for-ms", "4500");

        // Wait until the simulator has logged that it is listening before starting the client.
        await sim.WaitForStderrAsync("simulator_started", TimeSpan.FromSeconds(10));

        await using var client = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", clientConfig,
            "--max-retries", "3",
            "--retry-base-delay-ms", "100",
            "--retry-max-delay-ms", "300",
            "--connect-timeout-ms", "1000",
            "--gi-timeout-ms", "1500",
            "--run-for-ms", "2200");

        var clientResult = await client.WaitForExitAsync(TimeSpan.FromSeconds(15));
        AssertExited(clientResult, 0, "console client");
        AssertNoUnhandledException(clientResult, "console client");

        var simResult = await sim.WaitForExitAsync(TimeSpan.FromSeconds(15));
        AssertExited(simResult, 0, "RTU simulator");
        AssertNoUnhandledException(simResult, "RTU simulator");

        // stdout must contain ONLY the two contracted line shapes in their fixed field order.
        var output = ConsoleOutput.Parse(clientResult.StdOut);

        // ---------- SAMPLE lines ----------
        Assert.True(
            output.Samples.Count >= 3,
            $"expected at least 3 samples (initial value + toggles), got {output.Samples.Count}.{Environment.NewLine}{clientResult.Describe()}");
        Assert.All(output.Samples, AssertDigitalSampleLine);

        // First value is the GI "Initial" sample; every later value comes from the deterministic toggle ("Spontaneous").
        Assert.Equal("Initial", output.Samples[0].Reason);
        Assert.All(output.Samples.Skip(1), s => Assert.Equal("Spontaneous", s.Reason));

        // Both toggle states must be observed in order: a True followed later by a False.
        bool sawTrue = false;
        bool sawFalseAfterTrue = false;
        foreach (var sample in output.Samples)
        {
            if (sample.Value == "True")
                sawTrue = true;
            else if (sawTrue)
                sawFalseAfterTrue = true;
        }

        Assert.True(sawTrue, $"no True sample was printed.{Environment.NewLine}{clientResult.Describe()}");
        Assert.True(sawFalseAfterTrue, $"no False sample after a True sample was printed.{Environment.NewLine}{clientResult.Describe()}");

        // ---------- STATE lines ----------
        Assert.NotEmpty(output.States);
        Assert.All(output.States, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason), $"STATE line without reason: {s.Raw}"));
        Assert.All(output.States, s => Assert.True(s.AttemptNumber >= 0, $"STATE attempt must be a non-negative integer: {s.Raw}"));

        Assert.Equal("Connecting", output.States[0].State);
        Assert.Equal("connecting", output.States[0].Reason);
        Assert.Contains(output.States, s => s.State == "Connected" && s.Reason == "connected");
        var lastState = output.States[^1];
        Assert.Equal("Stopped", lastState.State);
        Assert.Equal("shutdown", lastState.Reason);
        Assert.DoesNotContain(output.States, s => s.State == "Failed");
        Assert.DoesNotContain(output.States, s => s.State == "Reconnecting");

        // ---------- stderr (logs live here; stdout stays machine-readable) ----------
        Assert.True(
            simResult.StdErr.Contains("simulator_started", StringComparison.Ordinal),
            $"simulator stderr must log simulator_started.{Environment.NewLine}{simResult.Describe()}");
        Assert.True(
            simResult.StdErr.Contains("simulator_stopped", StringComparison.Ordinal),
            $"simulator stderr must log simulator_stopped.{Environment.NewLine}{simResult.Describe()}");

        // ---------- filesystem cleanliness: no database / historian / log files ----------
        Assert.Empty(work.Entries());
    }

    [Fact]
    public async Task TwoProcess_SimulatorOutage_ClientReconnects_AndResumesDeliveringSamples()
    {
        using var work = new TempDir("two-process-reconnect");
        using var configDir = new TempDir("two-process-reconnect-config");
        int port = Wait.GetFreePort();
        string clientConfig = WriteDigitalClientConfig(configDir, port);

        await using var sim = ProcessRunner.Start(
            ProcessRunner.Simulator,
            work.Path,
            "--bind", "127.0.0.1",
            "--port", PortText(port),
            "--type", "digital",
            "--interval-ms", "300",
            "--initial", "true",
            // The outage is timed from simulator start, so leave generous room for the client
            // process to launch and connect before it begins (parallel test runs add startup jitter).
            "--drop-after-ms", "3000",
            "--restore-after-ms", "3500",
            "--run-for-ms", "9000");

        // Wait until the simulator is listening; the scripted outage begins ~3s after it is up.
        await sim.WaitForStderrAsync("simulator_started", TimeSpan.FromSeconds(10));

        await using var client = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", clientConfig,
            "--max-retries", "6",
            "--retry-base-delay-ms", "150",
            "--retry-max-delay-ms", "300",
            "--connect-timeout-ms", "800",
            "--gi-timeout-ms", "1000",
            "--run-for-ms", "4500");

        var clientResult = await client.WaitForExitAsync(TimeSpan.FromSeconds(20));
        AssertExited(clientResult, 0, "console client");
        AssertNoUnhandledException(clientResult, "console client");

        var simResult = await sim.WaitForExitAsync(TimeSpan.FromSeconds(20));
        AssertExited(simResult, 0, "RTU simulator");
        AssertNoUnhandledException(simResult, "RTU simulator");

        var output = ConsoleOutput.Parse(clientResult.StdOut);

        // ---------- timeline ordering: sample(s) -> Reconnecting -> Connected -> sample(s) ----------
        var reconnect = Assert.Single(output.States, s => s.State == "Reconnecting" && s.AttemptNumber == 1);
        Assert.Equal("connection_closed", reconnect.Reason);

        var connectedStates = output.States.Where(s => s.State == "Connected").ToArray();
        Assert.True(
            connectedStates.Length >= 2,
            $"expected at least two Connected states (before and after the outage), got {connectedStates.Length}.{Environment.NewLine}{clientResult.Describe()}");
        var secondConnected = connectedStates[1];
        Assert.True(
            secondConnected.LineNumber > reconnect.LineNumber,
            $"second Connected (line {secondConnected.LineNumber}) must appear after the first Reconnecting (line {reconnect.LineNumber}).{Environment.NewLine}{clientResult.Describe()}");

        Assert.Contains(output.Samples, s => s.LineNumber < reconnect.LineNumber);
        Assert.Contains(output.Samples, s => s.LineNumber > secondConnected.LineNumber);

        Assert.Equal("Connecting", output.States[0].State);
        var lastState = output.States[^1];
        Assert.Equal("Stopped", lastState.State);
        Assert.Equal("shutdown", lastState.Reason);
        Assert.DoesNotContain(output.States, s => s.State == "Failed");
        Assert.All(output.Samples, AssertDigitalSampleLine);

        // ---------- simulator-side observability of the scripted outage ----------
        Assert.True(
            simResult.StdErr.Contains("outage_begin", StringComparison.Ordinal),
            $"simulator stderr must log outage_begin.{Environment.NewLine}{simResult.Describe()}");
        Assert.True(
            simResult.StdErr.Contains("outage_end", StringComparison.Ordinal),
            $"simulator stderr must log outage_end.{Environment.NewLine}{simResult.Describe()}");
        Assert.True(
            simResult.StdErr.Contains("simulator_started", StringComparison.Ordinal),
            $"simulator stderr must log simulator_started.{Environment.NewLine}{simResult.Describe()}");
        Assert.True(
            simResult.StdErr.Contains("simulator_stopped", StringComparison.Ordinal),
            $"simulator stderr must log simulator_stopped.{Environment.NewLine}{simResult.Describe()}");

        Assert.Empty(work.Entries());
    }

    [Fact]
    public async Task TwoProcess_NoServerListening_ClientExhaustsRetries_Exits2_WithObservableAttempts()
    {
        using var work = new TempDir("two-process-exhaust");
        using var configDir = new TempDir("two-process-exhaust-config");
        int port = Wait.GetFreePort(); // reserve and release: nothing listens on this port
        string clientConfig = WriteDigitalClientConfig(configDir, port);

        await using var client = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", clientConfig,
            "--max-retries", "2",
            "--retry-base-delay-ms", "50",
            "--retry-max-delay-ms", "100",
            "--connect-timeout-ms", "300",
            "--gi-timeout-ms", "300",
            "--run-for-ms", "8000");

        var result = await client.WaitForExitAsync(TimeSpan.FromSeconds(15));
        AssertExited(result, 2, "console client against a closed port");
        AssertNoUnhandledException(result, "console client");

        var output = ConsoleOutput.Parse(result.StdOut);
        Assert.Empty(output.Samples);
        Assert.DoesNotContain(output.States, s => s.State == "Connected");

        Assert.Equal("Connecting", output.States[0].State);

        var reconnects = output.States.Where(s => s.State == "Reconnecting").ToArray();
        Assert.Equal(new[] { 1, 2 }, reconnects.Select(r => r.AttemptNumber).ToArray());
        Assert.All(reconnects, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason), "Reconnecting must carry a non-empty reason"));

        var finalState = output.States[^1];
        Assert.Equal("Failed", finalState.State);
        Assert.Equal("retries_exhausted", finalState.Reason);

        Assert.True(
            result.StdErr.Contains("exhaust", StringComparison.OrdinalIgnoreCase),
            $"client stderr must log the retry exhaustion.{Environment.NewLine}{result.Describe()}");

        Assert.Empty(work.Entries());
    }

    [Fact]
    public async Task TwoProcess_MalformedRawServer_ClientExits2_WithoutSampleOrCrash()
    {
        using var work = new TempDir("two-process-malformed");
        using var configDir = new TempDir("two-process-malformed-config");

        int connectionNumber = 0;
        await using var fake = new RawTcpTestServer(async (stream, ct) =>
        {
            int n = Interlocked.Increment(ref connectionNumber);
            byte[] garbage = (n % 2) == 1
                // Invalid start byte, impossible APDU length, bogus control field.
                ? [0x00, 0xFF, 0x68, 0x02, 0x11, 0x22, 0x68, 0xFF, 0x01, 0x02, 0x03, 0x04]
                // Truncated APDU: declares 0x20 body bytes but the socket closes after 3.
                : [0x68, 0x20, 0x00, 0x01, 0x02];

            await Iec104Wire.WriteAsync(stream, garbage, ct).ConfigureAwait(false);
            // Returning closes the connection right after the garbage bytes.
        });

        await using var client = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", WriteDigitalClientConfig(configDir, fake.Port),
            "--max-retries", "1",
            "--retry-base-delay-ms", "50",
            "--retry-max-delay-ms", "100",
            "--connect-timeout-ms", "400",
            "--gi-timeout-ms", "400",
            "--run-for-ms", "8000");

        var result = await client.WaitForExitAsync(TimeSpan.FromSeconds(15));
        AssertExited(result, 2, "console client against a malformed raw server");
        AssertNoUnhandledException(result, "console client");

        var output = ConsoleOutput.Parse(result.StdOut);
        Assert.Empty(output.Samples);
        Assert.DoesNotContain(output.States, s => s.State == "Connected");
        var finalState = output.States[^1];
        Assert.Equal("Failed", finalState.State);
        Assert.Equal("retries_exhausted", finalState.Reason);

        Assert.True(
            fake.Accepted >= 2,
            $"expected 1 initial attempt + 1 retry = 2 connections to the fake server, accepted {fake.Accepted}.{Environment.NewLine}{result.Describe()}");
        Assert.True(result.StdErr.Length > 0, "the client must log failure details to stderr");
        Assert.Empty(fake.HandlerErrors);

        Assert.Empty(work.Entries());
    }
}
