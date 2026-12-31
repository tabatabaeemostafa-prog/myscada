using System.Collections.Concurrent;
using System.Globalization;
using Scada.Core;
using Scada.Phase0.IntegrationTests.Support;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// Process-level tests for the config-driven <c>Scada.ConsoleClient</c>: multi-endpoint config processing,
/// one connection / one GI per endpoint, separated simulator config, and structured error classification logs.
/// </summary>
public class ConfigDrivenClientTests
{
    private static readonly string[] RequiredLogFields =
    [
        "level", "event_name", "endpoint_id", "type_id", "cause_of_transmission", "test_flag",
        "negative_flag", "common_address", "ioa", "signal_id", "expected_kind", "actual_kind",
        "expected_type_ids", "actual_type_id", "reason",
    ];

    private static byte[] Header(byte typeId, byte vsq, int cause, int ca, bool test = false, bool negative = false)
    {
        byte cot = (byte)(cause & 0x3F);
        if (test) cot |= 0x80;
        if (negative) cot |= 0x40;
        return [typeId, vsq, cot, 0, (byte)(ca & 0xFF), (byte)((ca >> 8) & 0xFF)];
    }

    private static byte[] Ioa(int ioa) => [(byte)(ioa & 0xFF), (byte)((ioa >> 8) & 0xFF), (byte)((ioa >> 16) & 0xFF)];

    private static byte[] Cp56(DateTimeOffset timestamp)
    {
        DateTime utc = timestamp.ToUniversalTime().UtcDateTime;
        int msec = (utc.Second * 1000) + utc.Millisecond;
        int dow = utc.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)utc.DayOfWeek;
        return
        [
            (byte)(msec & 0xFF),
            (byte)((msec >> 8) & 0xFF),
            (byte)(utc.Minute & 0x3F),
            (byte)(utc.Hour & 0x1F),
            (byte)(((dow & 0x07) << 5) | (utc.Day & 0x1F)),
            (byte)(utc.Month & 0x0F),
            (byte)(utc.Year % 100),
        ];
    }

    private static byte[] Asdu(params byte[][] parts)
    {
        var bytes = new List<byte>();
        foreach (byte[] part in parts)
            bytes.AddRange(part);
        return bytes.ToArray();
    }

    private static byte[] DigitalAsdu(
        int ioa,
        bool value,
        DateTimeOffset ts,
        int cause = 20,
        int ca = 1,
        bool test = false,
        bool negative = false)
        => Asdu(
            Header(30, 0x01, cause, ca, test, negative),
            Ioa(ioa),
            [(byte)(value ? 1 : 0)],
            Cp56(ts));

    private static byte[] AnalogAsdu(int ioa, float value, DateTimeOffset ts, int cause = 20, int ca = 1)
    {
        var bytes = new List<byte>();
        bytes.AddRange(Header(36, 0x01, cause, ca));
        bytes.AddRange(Ioa(ioa));
        bytes.AddRange(BitConverter.GetBytes(value));
        bytes.Add(0);
        bytes.AddRange(Cp56(ts));
        return bytes.ToArray();
    }

    private static byte[] InterrogationAsdu(int cause, int ca, bool negative = false)
        => Asdu(Header(100, 0x01, cause, ca, negative: negative), Ioa(0), [20]);

    private static void WriteDigitConfig(string path, int port, string endpointId, string signalId)
    {
        File.WriteAllText(
            path,
            $$"""
            {
              "schemaVersion": 1,
              "endpoints": [
                {
                  "endpointId": "{{endpointId}}",
                  "host": "127.0.0.1",
                  "port": {{port.ToString(CultureInfo.InvariantCulture)}},
                  "signals": [
                    {
                      "signalId": "{{signalId}}",
                      "displayName": "Signal {{signalId}}",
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
    }

    private static Task<RawTcpTestServer> StartSingleSignalServerAsync(
        bool value,
        DateTimeOffset sampleTs,
        ConcurrentQueue<(int TypeId, int Cot)> inbound,
        int delayBetweenFramesMs = 0)
    {
        return Task.FromResult(new RawTcpTestServer(async (stream, ct) =>
        {
            int serverSendSeq = 0;
            int nextExpectedFromClient = 0;
            while (!ct.IsCancellationRequested)
            {
                Apdu? apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                if (apdu is null)
                    return;

                if (apdu.Kind == ApduKind.U)
                {
                    byte? reply = apdu.Control switch
                    {
                        Iec104Wire.StartDtAct => Iec104Wire.StartDtCon,
                        Iec104Wire.TestFrAct => Iec104Wire.TestFrCon,
                        Iec104Wire.StopDtAct => Iec104Wire.StopDtCon,
                        _ => null,
                    };
                    if (reply is not null)
                        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(reply.Value), ct).ConfigureAwait(false);
                    continue;
                }

                if (apdu.Kind != ApduKind.I || apdu.Asdu.Length < 6)
                    continue;

                int typeId = apdu.Asdu[0];
                int cot = apdu.Asdu[2] & 0x3F;
                inbound.Enqueue((typeId, cot));
                nextExpectedFromClient = (apdu.SendSeq + 1) % 32768;

                if (typeId == 100 && cot == 6)
                {
                    byte[][] frames =
                    [
                        InterrogationAsdu(7, 1),
                        DigitalAsdu(1001, value, sampleTs),
                        InterrogationAsdu(10, 1),
                    ];
                    foreach (byte[] asdu in frames)
                    {
                        await Iec104Wire.WriteAsync(
                            stream,
                            Iec104Wire.CreateIFrame(serverSendSeq++ % 32768, nextExpectedFromClient, asdu),
                            ct).ConfigureAwait(false);
                        if (delayBetweenFramesMs > 0)
                            await Task.Delay(delayBetweenFramesMs, ct).ConfigureAwait(false);
                    }
                }
            }
        }));
    }

    [Fact]
    public async Task MultiEndpointProcess_LoadsBothEndpoints_SameCaAndIoa_DisplaysEachSignal_WithOneGiEach_AndIgnoresSimulatorConfig()
    {
        using var work = new TempDir("multi-endpoint-work");
        using var configDir = new TempDir("multi-endpoint-config");
        Directory.CreateDirectory(Path.Combine(work.Path, "config"));
        // Deliberately corrupt simulator configs in the working directory: the client must never read them.
        await File.WriteAllTextAsync(Path.Combine(work.Path, "simulator.config.json"), "{ corrupt simulator config");
        await File.WriteAllTextAsync(Path.Combine(work.Path, "config", "simulator.config.json"), "{ corrupt simulator config");

        var inboundA = new ConcurrentQueue<(int TypeId, int Cot)>();
        var inboundB = new ConcurrentQueue<(int TypeId, int Cot)>();
        DateTimeOffset ts = new(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);
        await using var serverA = await StartSingleSignalServerAsync(true, ts, inboundA);
        await using var serverB = await StartSingleSignalServerAsync(false, ts, inboundB);

        string configPath = Path.Combine(configDir.Path, "scada-client.config.json");
        File.WriteAllText(
            configPath,
            $$"""
            {
              "schemaVersion": 1,
              "endpoints": [
                {
                  "endpointId": "EP-A",
                  "host": "127.0.0.1",
                  "port": {{serverA.Port.ToString(CultureInfo.InvariantCulture)}},
                  "signals": [
                    {
                      "signalId": "EP-A.D1001",
                      "displayName": "Endpoint A Breaker",
                      "expectedKind": "digital",
                      "commonAddress": 1,
                      "informationObjectAddress": 1001,
                      "acceptedTypeIds": [30],
                      "enabled": true
                    }
                  ]
                },
                {
                  "endpointId": "EP-B",
                  "host": "127.0.0.1",
                  "port": {{serverB.Port.ToString(CultureInfo.InvariantCulture)}},
                  "signals": [
                    {
                      "signalId": "EP-B.D1001",
                      "displayName": "Endpoint B Breaker",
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

        await using var process = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", configPath,
            "--max-retries", "0",
            "--retry-base-delay-ms", "50",
            "--retry-max-delay-ms", "100",
            "--connect-timeout-ms", "1000",
            "--gi-timeout-ms", "1500",
            "--run-for-ms", "1800");

        ProcessResult result = await process.WaitForExitAsync(TimeSpan.FromSeconds(15));
        Assert.True(
            !result.TimedOut && result.ExitCode == 0,
            $"multi-endpoint client failed.{Environment.NewLine}{result.Describe()}");

        ConsoleOutput output = ConsoleOutput.Parse(result.StdOut);
        Assert.Equal(2, output.Samples.Count);
        SampleLine sampleA = output.Samples.Single(s => s.EndpointId == "EP-A");
        SampleLine sampleB = output.Samples.Single(s => s.EndpointId == "EP-B");
        Assert.Equal("EP-A.D1001", sampleA.SignalId);
        Assert.Equal("Endpoint A Breaker", sampleA.DisplayName);
        Assert.Equal("True", sampleA.Value);
        Assert.Equal("EP-B.D1001", sampleB.SignalId);
        Assert.Equal("Endpoint B Breaker", sampleB.DisplayName);
        Assert.Equal("False", sampleB.Value);
        Assert.Contains(output.States, s => s.EndpointId == "EP-A" && s.State == "Connected");
        Assert.Contains(output.States, s => s.EndpointId == "EP-B" && s.State == "Connected");

        // Each endpoint has one connection and exactly one GI, and every inbound ASDU is the GI activation.
        Assert.Equal(1, serverA.Accepted);
        Assert.Equal(1, serverB.Accepted);
        Assert.All(inboundA.ToArray(), f => Assert.Equal((100, 6), f));
        Assert.All(inboundB.ToArray(), f => Assert.Equal((100, 6), f));
        Assert.Single(inboundA);
        Assert.Single(inboundB);
        Assert.Empty(serverA.HandlerErrors);
        Assert.Empty(serverB.HandlerErrors);
        Assert.DoesNotContain("corrupt", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Invalid client configuration", result.StdErr, StringComparison.OrdinalIgnoreCase);

        string[] logLines = result.StdErr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach ((string endpointId, string expectedReason) in new[] { ("EP-A", "initial_connect"), ("EP-B", "initial_connect") })
        {
            string line = Assert.Single(
                logLines,
                l => l.Contains(" interrogation_sent ", StringComparison.Ordinal) &&
                     l.Contains($"endpoint_id={endpointId} ", StringComparison.Ordinal));
            Assert.Contains(" common_address=1 ", line, StringComparison.Ordinal);
            Assert.Contains(" qoi=20 ", line, StringComparison.Ordinal);
            Assert.Contains($" reason={expectedReason} ", line, StringComparison.Ordinal);
            Assert.Matches(@" connection_id=[0-9a-f]{32} ", line);
            Assert.Contains(" timestamp=20", line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Process_RealDisconnect_ReconnectsOnce_LogsInitialConnectAndReconnectGiReasons()
    {
        using var work = new TempDir("reconnect-work");
        using var configDir = new TempDir("reconnect-config");
        DateTimeOffset ts = new(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);
        int connectionCount = 0;

        await using var server = new RawTcpTestServer(async (stream, ct) =>
        {
            int connectionNumber = Interlocked.Increment(ref connectionCount);
            int serverSendSeq = 0;
            while (!ct.IsCancellationRequested)
            {
                Apdu? apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                if (apdu is null)
                    return;

                if (apdu.Kind == ApduKind.U)
                {
                    byte? reply = apdu.Control switch
                    {
                        Iec104Wire.StartDtAct => Iec104Wire.StartDtCon,
                        Iec104Wire.TestFrAct => Iec104Wire.TestFrCon,
                        Iec104Wire.StopDtAct => Iec104Wire.StopDtCon,
                        _ => null,
                    };
                    if (reply is not null)
                        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(reply.Value), ct).ConfigureAwait(false);
                    continue;
                }

                if (apdu.Kind != ApduKind.I || apdu.Asdu.Length < 6)
                    continue;

                int typeId = apdu.Asdu[0];
                int cot = apdu.Asdu[2] & 0x3F;
                if (typeId != 100 || cot != 6)
                    continue;

                int nextExpectedFromClient = (apdu.SendSeq + 1) % 32768;
                byte[][] frames =
                [
                    InterrogationAsdu(7, 1),
                    DigitalAsdu(1001, true, ts),
                    InterrogationAsdu(10, 1),
                ];
                foreach (byte[] asdu in frames)
                {
                    await Iec104Wire.WriteAsync(
                        stream,
                        Iec104Wire.CreateIFrame(serverSendSeq++ % 32768, nextExpectedFromClient, asdu),
                        ct).ConfigureAwait(false);
                }

                if (connectionNumber == 1)
                {
                    // Genuine transport loss after the first successful GI: client must reconnect and re-GI.
                    await Task.Delay(150, ct).ConfigureAwait(false);
                    return;
                }
            }
        });

        string configPath = Path.Combine(configDir.Path, "scada-client.config.json");
        WriteDigitConfig(configPath, server.Port, "RTU-001", "RTU-001.D1001");

        await using var process = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", configPath,
            "--max-retries", "3",
            "--retry-base-delay-ms", "100",
            "--retry-max-delay-ms", "200",
            "--connect-timeout-ms", "1000",
            "--gi-timeout-ms", "1500",
            "--run-for-ms", "3000");

        ProcessResult result = await process.WaitForExitAsync(TimeSpan.FromSeconds(15));
        Assert.True(
            !result.TimedOut && result.ExitCode == 0,
            $"reconnect client failed.{Environment.NewLine}{result.Describe()}");

        ConsoleOutput output = ConsoleOutput.Parse(result.StdOut);
        Assert.Equal(2, output.States.Count(s => s.State == "Connected"));
        Assert.Contains(output.States, s => s.State == "Reconnecting");
        Assert.Equal(2, output.Samples.Count);
        Assert.Equal(2, server.Accepted);
        Assert.Empty(server.HandlerErrors);

        string[] logLines = result.StdErr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        string[] giLines = logLines
            .Where(l => l.Contains(" interrogation_sent ", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, giLines.Length);
        Assert.Contains(" reason=initial_connect ", giLines[0], StringComparison.Ordinal);
        Assert.Contains(" reason=reconnect ", giLines[1], StringComparison.Ordinal);
        var connectionIds = new List<string>();
        foreach (string line in giLines)
        {
            Assert.Contains(" endpoint_id=RTU-001 ", line, StringComparison.Ordinal);
            Assert.Contains(" common_address=1 ", line, StringComparison.Ordinal);
            Assert.Contains(" qoi=20 ", line, StringComparison.Ordinal);
            Assert.Contains(" timestamp=20", line, StringComparison.Ordinal);
            int start = line.IndexOf(" connection_id=", StringComparison.Ordinal) + " connection_id=".Length;
            int end = line.IndexOf(' ', start);
            string id = end < 0 ? line[start..] : line[start..end];
            Assert.Matches("^[0-9a-f]{32}$", id);
            connectionIds.Add(id);
        }

        Assert.NotEqual(connectionIds[0], connectionIds[1]);
    }

    [Fact]
    public async Task Process_ErrorClassifications_LoggedToStderrWithRequiredFields_OnlyOperationalSampleOnStdout()
    {
        using var work = new TempDir("classify-work");
        using var configDir = new TempDir("classify-config");
        DateTimeOffset ts = new(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);
        var inbound = new ConcurrentQueue<(int TypeId, int Cot)>();

        await using var fake = new RawTcpTestServer(async (stream, ct) =>
        {
            int serverSendSeq = 0;
            int nextExpectedFromClient = 0;
            bool giSent = false;
            while (!ct.IsCancellationRequested)
            {
                Apdu? apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                if (apdu is null)
                    return;

                if (apdu.Kind == ApduKind.U)
                {
                    byte? reply = apdu.Control switch
                    {
                        Iec104Wire.StartDtAct => Iec104Wire.StartDtCon,
                        Iec104Wire.TestFrAct => Iec104Wire.TestFrCon,
                        Iec104Wire.StopDtAct => Iec104Wire.StopDtCon,
                        _ => null,
                    };
                    if (reply is not null)
                        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(reply.Value), ct).ConfigureAwait(false);
                    continue;
                }

                if (apdu.Kind != ApduKind.I || apdu.Asdu.Length < 6)
                    continue;

                int typeId = apdu.Asdu[0];
                int cot = apdu.Asdu[2] & 0x3F;
                inbound.Enqueue((typeId, cot));
                nextExpectedFromClient = (apdu.SendSeq + 1) % 32768;
                if (giSent || typeId != 100 || cot != 6)
                    continue;
                giSent = true;

                byte[][] frames =
                [
                    InterrogationAsdu(7, 1),
                    DigitalAsdu(1001, false, ts),
                    DigitalAsdu(9999, true, ts), // unmapped_signal
                    AnalogAsdu(1001, 5.5f, ts), // type_mismatch (signal expects Digital/30)
                    Asdu(Header(45, 0x01, 3, 1), [0, 0, 0]), // unsupported_type
                    Asdu(Header(30, 0x01, 3, 1), Ioa(1001)), // truncated -> decode_failed
                    DigitalAsdu(1001, false, ts, test: true), // test_data_received (not stdout)
                    DigitalAsdu(1001, false, ts, negative: true), // protocol_negative_response
                    InterrogationAsdu(10, 1),
                ];

                foreach (byte[] asdu in frames)
                {
                    await Iec104Wire.WriteAsync(
                        stream,
                        Iec104Wire.CreateIFrame(serverSendSeq++ % 32768, nextExpectedFromClient, asdu),
                        ct).ConfigureAwait(false);
                }
            }
        });

        string configPath = Path.Combine(configDir.Path, "scada-client.config.json");
        WriteDigitConfig(configPath, fake.Port, "RTU-001", "RTU-001.D1001");

        await using var process = ProcessRunner.Start(
            ProcessRunner.Client,
            work.Path,
            "--config", configPath,
            "--max-retries", "0",
            "--retry-base-delay-ms", "50",
            "--retry-max-delay-ms", "100",
            "--connect-timeout-ms", "1000",
            "--gi-timeout-ms", "1500",
            "--run-for-ms", "1800");

        ProcessResult result = await process.WaitForExitAsync(TimeSpan.FromSeconds(15));
        Assert.True(
            !result.TimedOut && result.ExitCode == 0,
            $"classification client failed.{Environment.NewLine}{result.Describe()}");

        ConsoleOutput output = ConsoleOutput.Parse(result.StdOut);
        SampleLine sample = Assert.Single(output.Samples);
        Assert.Equal("RTU-001.D1001", sample.SignalId);
        Assert.Equal("False", sample.Value);
        Assert.Equal("1", sample.CommonAddress);
        Assert.Equal("1001", sample.InformationObjectAddress);

        string[] errorEvents =
        [
            "unmapped_signal", "type_mismatch", "unsupported_type", "decode_failed",
            "test_data_received", "protocol_negative_response",
        ];
        string[] stderrLines = result.StdErr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string eventName in errorEvents)
        {
            string[] matching = stderrLines.Where(l => l.Contains($"event_name={eventName}", StringComparison.Ordinal)).ToArray();
            Assert.True(matching.Length > 0, $"stderr missing event '{eventName}'.{Environment.NewLine}{result.StdErr}");
            string line = matching[0];
            foreach (string field in RequiredLogFields)
                Assert.Contains($" {field}=", line, StringComparison.Ordinal);
        }

        // Read-only: only the single GI activation was ever sent.
        Assert.Single(inbound);
        Assert.Equal((100, 6), inbound.Single());
        Assert.Empty(fake.HandlerErrors);
    }
}
