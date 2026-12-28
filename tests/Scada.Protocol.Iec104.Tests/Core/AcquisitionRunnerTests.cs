using System.Collections.Concurrent;
using System.Diagnostics;
using Scada.Core;
using Scada.Protocol.Iec104.Tests.Support;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Core;

public class AcquisitionRunnerTests
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

    private static Iec104ConnectionOptions Options(int maxRetries, int baseDelayMs = 20, int maxDelayMs = 80)
        => new()
        {
            Host = "127.0.0.1",
            Port = 2404,
            Point = PointCatalog.Digital,
            ConnectTimeout = TimeSpan.FromMilliseconds(200),
            StartDtTimeout = TimeSpan.FromMilliseconds(200),
            GiTimeout = TimeSpan.FromMilliseconds(200),
            T3KeepAlive = TimeSpan.FromSeconds(5),
            MaxRetries = maxRetries,
            RetryBaseDelay = TimeSpan.FromMilliseconds(baseDelayMs),
            RetryMaxDelay = TimeSpan.FromMilliseconds(maxDelayMs),
            MaxQueuedSamples = 10,
        };

    private static SignalSample Sample(bool value, SignalChangeReason reason)
        => new(
            PointCatalog.Digital.SignalId,
            SignalValue.FromDigital(value),
            SignalQuality.Good,
            new DateTimeOffset(2026, 12, 26, 12, 0, 0, 100, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 26, 12, 0, 0, 123, TimeSpan.Zero),
            CommunicationState.Connected,
            reason);

    private sealed class RunnerProbe
    {
        private readonly ConcurrentQueue<RunnerStateChange> _states = new();
        private readonly ConcurrentQueue<SignalSample> _samples = new();

        public RunnerProbe(AcquisitionRunner runner)
        {
            runner.StateChanged += (_, change) => _states.Enqueue(change);
            runner.SampleReceived += (_, sample) => _samples.Enqueue(sample);
        }

        public RunnerStateChange[] States => _states.ToArray();

        public SignalSample[] Samples => _samples.ToArray();
    }

    [Fact]
    public async Task SuccessfulConnectAndGi_ForwardsSamples_AndCancelReturnsStoppedAndCleansUp()
    {
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript());
        var options = Options(maxRetries: 2);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        await Wait.UntilAsync(() => probe.States.Any(s => s.State == CommunicationState.Connected), DefaultWait, "runner never reported Connected");
        var client = Assert.Single(factory.Instances);
        await client.WaitForDisconnectStarted.WaitAsync(DefaultWait);

        var first = Sample(true, SignalChangeReason.Initial);
        var second = Sample(true, SignalChangeReason.Spontaneous); // duplicate value, new message
        client.RaiseSample(first);
        client.RaiseSample(second);

        await Wait.UntilAsync(() => probe.Samples.Length >= 2, DefaultWait, "runner did not forward raised samples");
        var forwarded = probe.Samples;
        Assert.True(forwarded.Any(s => ReferenceEquals(s, first)), "first sample was not forwarded");
        Assert.True(forwarded.Any(s => ReferenceEquals(s, second)), "second (duplicate-value) sample was not forwarded");

        cts.Cancel();
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.Single(factory.Connects);
        Assert.True(factory.Connects[0].Succeeded);
        Assert.Single(factory.Gis);
        Assert.True(factory.Gis[0].Succeeded);
        Assert.True(factory.DisconnectCalls >= 1, "DisconnectAsync was not called on stop");
        Assert.True(factory.DisposeCalls >= 1, "DisposeAsync was not called on stop");

        var states = probe.States;
        Assert.Equal(CommunicationState.Connecting, states.First().State);
        Assert.Equal(CommunicationState.Stopped, states.Last().State);
        Assert.DoesNotContain(states, s => s.State == CommunicationState.Failed);
        Assert.DoesNotContain(states, s => s.State == CommunicationState.Reconnecting);
        Assert.All(states, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason), "RunnerStateChange.Reason must be populated"));
        Assert.NotEmpty(log.Entries);
    }

    [Fact]
    public async Task ConnectFailures_AreRetriedExactlyMaxRetries_WithExponentialBackoff_ThenFailed()
    {
        const int maxRetries = 4;
        const int baseMs = 20;
        const int maxMs = 60;
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript { Connect = ConnectOutcome.Fail });
        var options = Options(maxRetries, baseMs, maxMs);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(AcquisitionResult.Failed, result);

        var connects = factory.Connects;
        Assert.Equal(1 + maxRetries, connects.Length);
        Assert.All(connects, c => Assert.False(c.Succeeded));
        Assert.Empty(factory.Gis);

        var states = probe.States;
        var reconnects = states.Where(s => s.State == CommunicationState.Reconnecting).ToArray();
        Assert.Equal(maxRetries, reconnects.Length);
        Assert.Equal(new[] { 1, 2, 3, 4 }, reconnects.Select(r => r.Attempt).ToArray());
        Assert.All(states, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason), "RunnerStateChange.Reason must be populated"));
        Assert.Equal(CommunicationState.Failed, states.Last().State);
        Assert.DoesNotContain(states, s => s.State == CommunicationState.Connected);

        // Backoff sequence: 20ms, 40ms, 60ms (80ms capped to MaxDelay=60ms), 60ms.
        double[] expectedDelaysMs = [baseMs, baseMs * 2, maxMs, maxMs];
        for (int i = 0; i < expectedDelaysMs.Length; i++)
        {
            double gap = connects[i + 1].StartMs - connects[i].EndMs!.Value;
            Assert.True(gap >= expectedDelaysMs[i] * 0.75 - 1, $"retry {i + 1}: backoff gap {gap:F1}ms is shorter than expected ~{expectedDelaysMs[i]}ms");
            Assert.True(gap <= expectedDelaysMs[i] + 2000, $"retry {i + 1}: backoff gap {gap:F1}ms far exceeds expected ~{expectedDelaysMs[i]}ms");
        }

        double totalBackoff = connects[^1].StartMs - connects[0].EndMs!.Value;
        Assert.True(totalBackoff >= expectedDelaysMs.Sum() * 0.75, $"total backoff {totalBackoff:F1}ms is shorter than expected ~{expectedDelaysMs.Sum()}ms");

        Assert.True(log.HasEventContaining("exhaust"), $"expected an exhaustion log event, got: {log.EventSummary()}");
        Assert.True(log.Entries.Count >= maxRetries, $"expected at least {maxRetries} log entries, got {log.Entries.Count}");
    }

    [Fact]
    public async Task ReconnectAfterEstablishedConnection_ResetsRetryCounter_AndRestartsBackoffAtBaseDelay()
    {
        const int maxRetries = 3;
        const int baseMs = 20;
        const int maxMs = 200;
        var log = new RecordingLog();
        var factory = new FakeClientFactory(number => number switch
        {
            1 => new FakeClientScript { Connect = ConnectOutcome.Fail },
            2 => new FakeClientScript(), // connects + GI succeeds, then the test drops the link
            3 => new FakeClientScript { Connect = ConnectOutcome.Fail },
            4 => new FakeClientScript { Connect = ConnectOutcome.Fail },
            _ => new FakeClientScript(), // 5th attempt only happens if the counter was reset
        });
        var options = Options(maxRetries, baseMs, maxMs);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        try
        {
            await Wait.UntilAsync(() => factory.Instances.Length >= 2, DefaultWait, "runner never created the second client");
            var connected = factory.Instances[1];
            await connected.WaitForDisconnectStarted.WaitAsync(DefaultWait);
            Assert.Equal(CommunicationState.Connected, connected.State);
            await Wait.UntilAsync(() => probe.States.Any(s => s.State == CommunicationState.Connected), DefaultWait, "runner never reported Connected");

            connected.SimulateDisconnect();

            await Wait.UntilAsync(
                () => factory.Instances.Length >= 5 && factory.Instances[4].State == CommunicationState.Connected,
                TimeSpan.FromSeconds(10),
                "runner did not reconnect after the retry counter reset (instance 5 never connected)");
            await Wait.UntilAsync(
                () => probe.States.Count(s => s.State == CommunicationState.Connected) >= 2,
                DefaultWait,
                "runner did not report a second Connected state");

            Assert.Equal(5, factory.Connects.Length);
            Assert.Equal(5, factory.Instances.Length);
            Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);

            var reconnectAttempts = probe.States.Where(s => s.State == CommunicationState.Reconnecting).Select(s => s.Attempt).ToArray();
            // Attempt 1 (initial connect fail), then after the reset the counter starts again: retry 1 (on disconnect), 2, 3.
            Assert.Equal(new[] { 1, 1, 2, 3 }, reconnectAttempts);

            var connects = factory.Connects;
            double gapAfterDisconnect = connects[2].StartMs - connects[1].EndMs!.Value;
            double gap3To4 = connects[3].StartMs - connects[2].EndMs!.Value;
            double gap4To5 = connects[4].StartMs - connects[3].EndMs!.Value;
            Assert.True(gapAfterDisconnect >= baseMs * 0.75 - 1, $"first backoff after reset {gapAfterDisconnect:F1}ms shorter than base {baseMs}ms");
            Assert.True(gap3To4 >= baseMs * 2 * 0.75 - 1, $"second backoff after reset {gap3To4:F1}ms shorter than ~{baseMs * 2}ms");
            Assert.True(gap4To5 >= baseMs * 4 * 0.75 - 1, $"third backoff after reset {gap4To5:F1}ms shorter than ~{baseMs * 4}ms");
        }
        finally
        {
            cts.Cancel();
        }

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.Equal(CommunicationState.Stopped, probe.States.Last().State);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);
    }

    [Fact]
    public async Task GiFailure_IsTreatedAsFailure_AndRetriedAfterBackoff()
    {
        const int baseMs = 20;
        var log = new RecordingLog();
        var factory = new FakeClientFactory(number => number == 1
            ? new FakeClientScript { Gi = GiOutcome.Fail, GiException = new TimeoutException("fake GI timeout") }
            : new FakeClientScript());
        var options = Options(maxRetries: 2, baseMs, maxDelayMs: 80);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        try
        {
            await Wait.UntilAsync(
                () => factory.Gis.Length >= 2 && factory.Gis.All(g => g.EndMs is not null) && probe.States.Any(s => s.State == CommunicationState.Connected),
                TimeSpan.FromSeconds(10),
                "runner did not retry a failed GI and reach Connected");

            var gis = factory.Gis;
            Assert.Equal(2, gis.Length);
            Assert.False(gis[0].Succeeded);
            Assert.True(gis[1].Succeeded);
            Assert.Equal(2, factory.Connects.Length);

            var firstReconnect = probe.States.First(s => s.State == CommunicationState.Reconnecting);
            Assert.Equal(1, firstReconnect.Attempt);
            Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);

            double gap = factory.Connects[1].StartMs - gis[0].EndMs!.Value;
            Assert.True(gap >= baseMs * 0.75 - 1, $"backoff after GI failure {gap:F1}ms is shorter than expected ~{baseMs}ms");
        }
        finally
        {
            cts.Cancel();
        }

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.True(factory.DisposeCalls >= 2, "both clients should have been disposed");
    }

    [Fact]
    public async Task GiFailure_OnEveryAttempt_ExhaustsRetries_AndReturnsFailed()
    {
        const int maxRetries = 1;
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript { Gi = GiOutcome.Fail });
        var options = Options(maxRetries, baseDelayMs: 20, maxDelayMs: 20);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(AcquisitionResult.Failed, result);
        Assert.Equal(1 + maxRetries, factory.Connects.Length);
        Assert.Equal(1 + maxRetries, factory.Gis.Length);
        Assert.All(factory.Gis, g => Assert.False(g.Succeeded));
        Assert.Equal(CommunicationState.Failed, probe.States.Last().State);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Connected);
    }

    [Fact]
    public async Task CancellationDuringBackoffDelay_ReturnsStoppedPromptly_WithoutFurtherAttempts()
    {
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript { Connect = ConnectOutcome.Fail });
        var options = Options(maxRetries: 5, baseDelayMs: 5000, maxDelayMs: 10000);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource();
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        await Wait.UntilAsync(() => probe.States.Any(s => s.State == CommunicationState.Reconnecting), DefaultWait, "runner never entered Reconnecting");
        Assert.Single(factory.Connects);
        await Task.Delay(50);

        var sw = Stopwatch.StartNew();
        cts.Cancel();
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(3));
        sw.Stop();

        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"cancellation during backoff took {sw.ElapsedMilliseconds}ms (delay was 5000ms)");
        Assert.Single(factory.Connects);
        Assert.Equal(CommunicationState.Stopped, probe.States.Last().State);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);
        Assert.True(factory.DisposeCalls >= 1, "DisposeAsync was not called on stop");
    }

    [Fact]
    public async Task CancellationDuringPendingConnect_ReturnsStopped_AndCallsDisconnectAndDispose()
    {
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript { Connect = ConnectOutcome.BlockUntilCancelled });
        var options = Options(maxRetries: 3, baseDelayMs: 20, maxDelayMs: 80);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource();
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        await Wait.UntilAsync(() => factory.Instances.Length >= 1, DefaultWait, "runner never created a client");
        await factory.Instances[0].ConnectStarted.WaitAsync(DefaultWait);
        Assert.Equal(CommunicationState.Connecting, factory.Instances[0].State);

        var sw = Stopwatch.StartNew();
        cts.Cancel();
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.True(sw.ElapsedMilliseconds < 2500, $"cancelling a pending connect took {sw.ElapsedMilliseconds}ms");
        Assert.Single(factory.Connects);
        Assert.True(factory.DisconnectCalls >= 1, "DisconnectAsync was not called when cancelling a pending connect");
        Assert.True(factory.DisposeCalls >= 1, "DisposeAsync was not called when cancelling a pending connect");
        Assert.Equal(CommunicationState.Stopped, probe.States.Last().State);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Reconnecting);
    }

    [Fact]
    public async Task CancellationDuringPendingGi_ReturnsStopped_AndCallsDisconnectAndDispose()
    {
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript { Gi = GiOutcome.BlockUntilCancelled });
        var options = Options(maxRetries: 3, baseDelayMs: 20, maxDelayMs: 80);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource();
        var runTask = Task.Run(() => runner.RunAsync(cts.Token));

        await Wait.UntilAsync(() => factory.Instances.Length >= 1, DefaultWait, "runner never created a client");
        await factory.Instances[0].GiStarted.WaitAsync(DefaultWait);

        var sw = Stopwatch.StartNew();
        cts.Cancel();
        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.True(sw.ElapsedMilliseconds < 2500, $"cancelling a pending GI took {sw.ElapsedMilliseconds}ms");
        Assert.Single(factory.Connects);
        Assert.Single(factory.Gis);
        Assert.True(factory.DisconnectCalls >= 1, "DisconnectAsync was not called when cancelling a pending GI");
        Assert.True(factory.DisposeCalls >= 1, "DisposeAsync was not called when cancelling a pending GI");
        Assert.Equal(CommunicationState.Stopped, probe.States.Last().State);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Failed);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Reconnecting);
    }

    [Fact]
    public async Task MaxRetriesZero_MeansSingleAttempt_NoReconnectingState()
    {
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript { Connect = ConnectOutcome.Fail, ConnectException = new InvalidOperationException("refused") });
        var options = Options(maxRetries: 0, baseDelayMs: 20, maxDelayMs: 20);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await runner.RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AcquisitionResult.Failed, result);
        Assert.Single(factory.Connects);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Reconnecting);
        Assert.Equal(CommunicationState.Failed, probe.States.Last().State);
    }

    [Theory]
    [InlineData("timeout", "timeout")]
    [InlineData("refused", "connection_failed")]
    public async Task ConnectFailure_IsClassifiedByExceptionType_NotAsBlanketTimeout(string kind, string expectedReason)
    {
        Exception connectException = kind == "timeout"
            ? new TimeoutException("fake connect timeout")
            : new IOException("fake connection refused");
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript
        {
            Connect = ConnectOutcome.Fail,
            ConnectException = connectException,
        });
        var options = Options(maxRetries: 1, baseDelayMs: 10, maxDelayMs: 10);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await runner.RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AcquisitionResult.Failed, result);
        var reconnect = Assert.Single(probe.States, s => s.State == CommunicationState.Reconnecting);
        Assert.Equal(1, reconnect.Attempt);
        Assert.Equal(expectedReason, reconnect.Reason);

        var failures = log.Entries.Where(e => e.EventName == "attempt_failed").ToArray();
        Assert.Equal(2, failures.Length); // 1 initial attempt + MaxRetries(1)
        Assert.All(failures, f => Assert.Equal(expectedReason, f.Fields["reason"]?.ToString()));
    }

    [Fact]
    public async Task AlreadyCancelledToken_ReturnsStopped_WithoutConnecting()
    {
        var log = new RecordingLog();
        var factory = new FakeClientFactory(new FakeClientScript());
        var options = Options(maxRetries: 2);
        var runner = new AcquisitionRunner(factory.Create, options, log);
        var states = new ConcurrentQueue<RunnerStateChange>();
        runner.StateChanged += (_, change) => states.Enqueue(change);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await runner.RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(AcquisitionResult.Stopped, result);
        Assert.DoesNotContain(states, s => s.State == CommunicationState.Failed);
        Assert.DoesNotContain(states, s => s.State == CommunicationState.Connected);
        Assert.DoesNotContain(states, s => s.State == CommunicationState.Reconnecting);
        // Either the runner short-circuits before creating a client, or it cancels the attempt: both are acceptable.
        Assert.True(factory.Connects.Length <= 1, "runner must not retry an already-cancelled run");
    }
}
