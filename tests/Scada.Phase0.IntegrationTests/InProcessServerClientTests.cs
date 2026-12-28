using Scada.Core;
using Scada.Phase0.IntegrationTests.Support;
using Scada.Protocol.Iec104;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// In-process integration: the real <see cref="Iec104SignalServer"/> (IEC 104 outstation) talking over loopback TCP
/// to the real <see cref="Iec104ClientAdapter"/> (IEC 104 master).
/// </summary>
public class InProcessServerClientTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private static Iec104ConnectionOptions ClientOptions(int port, PointConfiguration point)
        => new()
        {
            Host = "127.0.0.1",
            Port = port,
            Point = point,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            StartDtTimeout = TimeSpan.FromSeconds(2),
            GiTimeout = TimeSpan.FromSeconds(2),
            T3KeepAlive = TimeSpan.FromSeconds(5),
            MaxRetries = 2,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50),
            RetryMaxDelay = TimeSpan.FromMilliseconds(150),
            MaxQueuedSamples = 100,
        };

    /// <summary>Current UTC time truncated to whole milliseconds (CP56Time2a resolution), optionally shifted into the past.</summary>
    private static DateTimeOffset NowMs(long subtractMilliseconds = 0)
        => DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - subtractMilliseconds);

    private static async Task StopClientAsync(Iec104ClientAdapter client, RecordingLog log, Iec104SignalServer server, CancellationToken ct)
    {
        await client.DisconnectAsync(ct).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.NotEqual(CommunicationState.Connected, client.State);
        await Wait.UntilAsync(
            () => server.OpenConnections == 0,
            TimeSpan.FromSeconds(5),
            $"server still reports OpenConnections={server.OpenConnections} after the client disconnected. Log: {log.EventSummary()}");
    }

    [Fact]
    public async Task Digital_ServerAndAdapter_ReceiveInitialSample_ThenSpontaneousChange_ThenCleanDisconnect()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var initialTs = NowMs(2000); // a few seconds in the past so ReceiveTimestamp >= SourceTimestamp is unambiguous
        var options = ClientOptions(port, PointCatalog.Digital);

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, initialTs);
        server.Start("127.0.0.1", port);
        Assert.True(server.IsRunning, "server must be running after Start");

        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var probe = new ClientProbe(client);

            await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.Contains(CommunicationState.Connected, probe.States);

            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var initial = await probe.WaitForSampleAsync(_ => true, WaitTimeout);
            Assert.Equal(PointCatalog.Digital.SignalId, initial.SignalId);
            Assert.Equal(ValueType.Digital, initial.Value.Type);
            Assert.True(initial.Value.Digital);
            Assert.Equal(SignalQuality.Good, initial.Quality);
            Assert.Equal(initialTs, initial.SourceTimestamp);
            Assert.Equal(TimeSpan.Zero, initial.SourceTimestamp.Offset);
            Assert.Equal(TimeSpan.Zero, initial.ReceiveTimestamp.Offset);
            Assert.True(
                initial.ReceiveTimestamp >= initial.SourceTimestamp,
                $"ReceiveTimestamp {initial.ReceiveTimestamp:O} must be >= SourceTimestamp {initial.SourceTimestamp:O}");
            Assert.Equal(CommunicationState.Connected, initial.CommunicationState);
            Assert.Equal(SignalChangeReason.Initial, initial.ChangeReason);

            await Wait.UntilAsync(
                () => server.OpenConnections == 1,
                TimeSpan.FromSeconds(5),
                $"server did not report exactly one open connection (OpenConnections={server.OpenConnections})");
            Assert.True(server.InterrogationCount >= 1, "server did not record the general interrogation");
            Assert.True(server.Current.Value.Digital, "server Current value must reflect the value that was sent");
            Assert.Equal(SignalQuality.Good, server.Current.Quality);

            // Spontaneous change while connected: must arrive without reconnect and keep the same connection.
            var changeTs = NowMs();
            server.SetSignal(SignalValue.FromDigital(false), SignalQuality.Good, changeTs);

            var change = await probe.WaitForSampleAsync(s => s.ChangeReason != SignalChangeReason.Initial, WaitTimeout);
            Assert.Equal(PointCatalog.Digital.SignalId, change.SignalId);
            Assert.Equal(ValueType.Digital, change.Value.Type);
            Assert.False(change.Value.Digital);
            Assert.Equal(SignalQuality.Good, change.Quality);
            Assert.Equal(changeTs, change.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, change.CommunicationState);
            Assert.Equal(SignalChangeReason.Spontaneous, change.ChangeReason);
            Assert.True(
                change.ReceiveTimestamp >= change.SourceTimestamp,
                $"ReceiveTimestamp {change.ReceiveTimestamp:O} must be >= SourceTimestamp {change.SourceTimestamp:O}");
            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.DoesNotContain(probe.States, s => s == CommunicationState.Reconnecting || s == CommunicationState.Failed);

            await StopClientAsync(client, log, server, cts.Token);
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Analog_ServerAndAdapter_ReceiveInitialSample_ThenSpontaneousChange()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var initialTs = NowMs(2000);
        var options = ClientOptions(port, PointCatalog.Analog);

        using var server = new Iec104SignalServer(PointCatalog.Analog, log);
        server.SetSignal(SignalValue.FromAnalog(12.5), SignalQuality.Good, initialTs);
        server.Start("127.0.0.1", port);

        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var probe = new ClientProbe(client);

            await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var initial = await probe.WaitForSampleAsync(s => s.Value.Type == ValueType.Analog, WaitTimeout);
            Assert.Equal(PointCatalog.Analog.SignalId, initial.SignalId);
            Assert.Equal(12.5, initial.Value.Analog, 4);
            Assert.Equal(SignalQuality.Good, initial.Quality);
            Assert.Equal(initialTs, initial.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, initial.CommunicationState);
            Assert.Equal(SignalChangeReason.Initial, initial.ChangeReason);

            var changeTs = NowMs();
            server.SetSignal(SignalValue.FromAnalog(13.75), SignalQuality.Good, changeTs);

            var change = await probe.WaitForSampleAsync(s => s.ChangeReason != SignalChangeReason.Initial, WaitTimeout);
            Assert.Equal(PointCatalog.Analog.SignalId, change.SignalId);
            Assert.Equal(ValueType.Analog, change.Value.Type);
            Assert.Equal(13.75, change.Value.Analog, 4);
            Assert.Equal(SignalQuality.Good, change.Quality);
            Assert.Equal(changeTs, change.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, change.CommunicationState);
            Assert.Equal(SignalChangeReason.Spontaneous, change.ChangeReason);
            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.DoesNotContain(probe.States, s => s == CommunicationState.Reconnecting || s == CommunicationState.Failed);

            await StopClientAsync(client, log, server, cts.Token);
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task SpontaneousDuplicateValue_AndInvalidQuality_AreBothDeliveredWithoutReconnect()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var initialTs = NowMs(2000);
        var options = ClientOptions(port, PointCatalog.Digital);

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, initialTs);
        server.Start("127.0.0.1", port);

        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var probe = new ClientProbe(client);

            await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var initial = await probe.WaitForSampleAsync(s => s.ChangeReason == SignalChangeReason.Initial, WaitTimeout);
            Assert.True(initial.Value.Digital);

            // Duplicate message: same value, new quality/timestamp must surface as a new Spontaneous sample
            // (duplicate suppression would silently drop real plant events).
            var duplicateTs = NowMs();
            server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, duplicateTs);

            var duplicate = await probe.WaitForSampleAsync(s => s.ChangeReason == SignalChangeReason.Spontaneous, WaitTimeout);
            Assert.Equal(PointCatalog.Digital.SignalId, duplicate.SignalId);
            Assert.True(duplicate.Value.Digital);
            Assert.Equal(SignalQuality.Good, duplicate.Quality);
            Assert.Equal(duplicateTs, duplicate.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, duplicate.CommunicationState);
            Assert.Equal(SignalChangeReason.Spontaneous, duplicate.ChangeReason);

            // Invalid quality on the same value must be delivered with exactly the Invalid flag set.
            var invalidTs = NowMs();
            server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Invalid, invalidTs);

            var invalid = await probe.WaitForSampleAsync(s => (s.Quality & SignalQuality.Invalid) != 0, WaitTimeout);
            Assert.Equal(PointCatalog.Digital.SignalId, invalid.SignalId);
            Assert.True(invalid.Value.Digital);
            Assert.Equal(SignalQuality.Invalid, invalid.Quality);
            Assert.Equal(invalidTs, invalid.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, invalid.CommunicationState);
            Assert.Equal(SignalChangeReason.Spontaneous, invalid.ChangeReason);

            // None of this may have torn down the connection.
            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.DoesNotContain(probe.States, s => s == CommunicationState.Reconnecting || s == CommunicationState.Failed);
            Assert.Equal(1, server.OpenConnections);

            await StopClientAsync(client, log, server, cts.Token);
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task SecondInterrogation_OnSameConnection_ProducesInterrogatedReason()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var initialTs = NowMs(2000);
        var options = ClientOptions(port, PointCatalog.Digital);

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, initialTs);
        server.Start("127.0.0.1", port);

        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var probe = new ClientProbe(client);

            await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var first = await probe.WaitForSampleAsync(s => s.ChangeReason == SignalChangeReason.Initial, WaitTimeout);
            Assert.Equal(PointCatalog.Digital.SignalId, first.SignalId);
            Assert.Equal(initialTs, first.SourceTimestamp);

            // A second general interrogation on the same connection must be distinguishable from the initial one.
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var second = await probe.WaitForSampleAsync(s => s.ChangeReason == SignalChangeReason.Interrogated, WaitTimeout);
            Assert.Equal(PointCatalog.Digital.SignalId, second.SignalId);
            Assert.True(second.Value.Digital);
            Assert.Equal(SignalQuality.Good, second.Quality);
            Assert.Equal(initialTs, second.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, second.CommunicationState);

            Assert.True(probe.Samples.Length >= 2, $"expected at least 2 GI samples, got {probe.Samples.Length}");
            await Wait.UntilAsync(
                () => server.InterrogationCount >= 2,
                TimeSpan.FromSeconds(5),
                $"server did not record a second interrogation (InterrogationCount={server.InterrogationCount})");
            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.DoesNotContain(probe.States, s => s == CommunicationState.Reconnecting || s == CommunicationState.Failed);
            Assert.Equal(1, server.OpenConnections);

            await StopClientAsync(client, log, server, cts.Token);

            server.Stop();
            Assert.False(server.IsRunning, "server must stop accepting after Stop");
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
