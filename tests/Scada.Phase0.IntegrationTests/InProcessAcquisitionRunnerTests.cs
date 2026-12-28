using Scada.Core;
using Scada.Phase0.IntegrationTests.Support;
using Scada.Protocol.Iec104;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// In-process integration of <see cref="AcquisitionRunner"/> with the real <see cref="Iec104ClientAdapter"/>
/// against the real <see cref="Iec104SignalServer"/>: reconnect after a server restart, bounded retry exhaustion
/// when the server stays down, and clean stop on cancellation.
/// </summary>
public class InProcessAcquisitionRunnerTests
{
    private static Iec104ConnectionOptions RunnerOptions(int port, int maxRetries, int baseDelayMs = 80, int maxDelayMs = 250)
        => new()
        {
            Host = "127.0.0.1",
            Port = port,
            Point = PointCatalog.Digital,
            ConnectTimeout = TimeSpan.FromMilliseconds(800),
            StartDtTimeout = TimeSpan.FromMilliseconds(800),
            GiTimeout = TimeSpan.FromMilliseconds(800),
            T3KeepAlive = TimeSpan.FromSeconds(2),
            MaxRetries = maxRetries,
            RetryBaseDelay = TimeSpan.FromMilliseconds(baseDelayMs),
            RetryMaxDelay = TimeSpan.FromMilliseconds(maxDelayMs),
            MaxQueuedSamples = 100,
        };

    private static DateTimeOffset NowMs()
        => DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    [Fact]
    public async Task Runner_ReconnectsAfterServerStopAndRestart_ThenReturnsStoppedOnCancel()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var options = RunnerOptions(port, maxRetries: 8);

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, NowMs());
        server.Start("127.0.0.1", port);

        var runner = new AcquisitionRunner(() => new Iec104ClientAdapter(options, log), options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        try
        {
            // 1. Connect and receive the initial value.
            var first = await probe.WaitForSampleAsync(s => s.Value.Type == ValueType.Digital && s.Value.Digital, TimeSpan.FromSeconds(10));
            Assert.Equal(SignalQuality.Good, first.Quality);
            Assert.Equal(SignalChangeReason.Initial, first.ChangeReason);
            await probe.WaitForStateAsync(s => s.State == CommunicationState.Connected, TimeSpan.FromSeconds(5));

            // 2. Stop the server: the runner must notice the dropped connection and enter Reconnecting.
            server.Stop();
            Assert.False(server.IsRunning);

            var reconnect = await probe.WaitForStateAsync(s => s.State == CommunicationState.Reconnecting, TimeSpan.FromSeconds(10));
            Assert.True(reconnect.Attempt >= 1, $"Reconnecting attempt must be >= 1, got {reconnect.Attempt}");
            Assert.False(string.IsNullOrWhiteSpace(reconnect.Reason), "Reconnecting must carry a non-empty reason");
            Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);

            // 3. Keep the server down briefly so at least one reconnect attempt is expected to fail,
            //    change the value while offline, then bring the server back on the same port.
            await Task.Delay(120);
            var offlineTs = NowMs();
            server.SetSignal(SignalValue.FromDigital(false), SignalQuality.Good, offlineTs);
            server.Start("127.0.0.1", port);
            Assert.True(server.IsRunning);

            // 4. The runner must reconnect on its own, re-run GI and deliver the new value without a restart.
            var afterReconnect = await probe.WaitForSampleAsync(
                s => s.Value.Type == ValueType.Digital && !s.Value.Digital,
                TimeSpan.FromSeconds(15));
            Assert.Equal(PointCatalog.Digital.SignalId, afterReconnect.SignalId);
            Assert.Equal(SignalQuality.Good, afterReconnect.Quality);
            Assert.Equal(CommunicationState.Connected, afterReconnect.CommunicationState);

            await Wait.UntilAsync(
                () => probe.States.Count(s => s.State == CommunicationState.Connected) >= 2,
                TimeSpan.FromSeconds(5),
                "runner never reported a second Connected state after the server restart");
            Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);

            // 5. A further spontaneous change on the reconnected session must also flow through.
            var postTs = NowMs();
            server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, postTs);
            var postReconnect = await probe.WaitForSampleAsync(
                s => s.Value.Type == ValueType.Digital && s.Value.Digital && s.SourceTimestamp == postTs,
                TimeSpan.FromSeconds(10));
            Assert.Equal(SignalChangeReason.Spontaneous, postReconnect.ChangeReason);
            Assert.Equal(SignalQuality.Good, postReconnect.Quality);
        }
        finally
        {
            // 6. Cancellation while connected must return Stopped (never Failed) and close the connection.
            cts.Cancel();
        }

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.Equal(CommunicationState.Stopped, probe.States.Last().State);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);
        Assert.True(probe.States.Count(s => s.State == CommunicationState.Connected) >= 2, "expected two Connected transitions");
        Assert.True(probe.States.Count(s => s.State == CommunicationState.Reconnecting) >= 1, "expected at least one Reconnecting transition");
        Assert.All(probe.States, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason), "every RunnerStateChange must have a populated reason"));

        await Wait.UntilAsync(
            () => server.OpenConnections == 0,
            TimeSpan.FromSeconds(5),
            "server still reports an open connection after the runner returned Stopped");
        Assert.NotEmpty(log.Entries);
    }

    [Fact]
    public async Task Runner_WhenServerStopsPermanently_ExhaustsBoundedRetries_AndReturnsFailed()
    {
        const int maxRetries = 2;
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var options = RunnerOptions(port, maxRetries, baseDelayMs: 50, maxDelayMs: 100);

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, NowMs());
        server.Start("127.0.0.1", port);

        var runner = new AcquisitionRunner(() => new Iec104ClientAdapter(options, log), options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        await probe.WaitForSampleAsync(s => s.Value.Type == ValueType.Digital, TimeSpan.FromSeconds(10));
        await probe.WaitForStateAsync(s => s.State == CommunicationState.Connected, TimeSpan.FromSeconds(5));

        server.Stop();

        // The runner must terminate on its own (no cancellation) once the bounded retries are exhausted.
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(AcquisitionResult.Failed, result);
        var states = probe.States;
        Assert.Equal(CommunicationState.Failed, states.Last().State);
        Assert.False(string.IsNullOrWhiteSpace(states.Last().Reason), "Failed state must carry a reason");

        var reconnects = states.Where(s => s.State == CommunicationState.Reconnecting).ToArray();
        Assert.Equal(maxRetries, reconnects.Length);
        Assert.Equal(Enumerable.Range(1, maxRetries).ToArray(), reconnects.Select(r => r.Attempt).ToArray());
        Assert.Equal(1, states.Count(s => s.State == CommunicationState.Connected));

        await Wait.UntilAsync(
            () => server.OpenConnections == 0,
            TimeSpan.FromSeconds(5),
            "server still reports an open connection after it was stopped");
        Assert.True(log.HasEventContaining("exhaust"), $"expected a retry-exhaustion log event, got: {log.EventSummary()}");
    }
}
