using Scada.Core;
using Scada.Protocol.Iec104.Tests.Support;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Core;

public class ConsoleFormatterTests
{
    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute, int second, int millisecond)
        => new(year, month, day, hour, minute, second, millisecond, TimeSpan.Zero);

    [Fact]
    public void FormatSample_MatchesExactDigitalContract()
    {
        var sample = new SignalSample(
            new SignalId("RTU-001", "FEEDER-01.BREAKER.STATUS"),
            SignalValue.FromDigital(true),
            SignalQuality.Good,
            Utc(2026, 12, 26, 12, 0, 0, 100),
            Utc(2026, 12, 26, 12, 0, 0, 123),
            CommunicationState.Connected,
            SignalChangeReason.Initial);

        string line = ConsoleFormatter.FormatSample(sample);

        Assert.Equal(
            "SAMPLE|rtu=RTU-001|point=FEEDER-01.BREAKER.STATUS|type=Digital|value=True|quality=Good|src=2026-12-26T12:00:00.100Z|recv=2026-12-26T12:00:00.123Z|state=Connected|reason=Initial",
            line);
    }

    [Fact]
    public void FormatSample_MatchesAnalogContract_WithFlagsAndDifferentStateReason()
    {
        var sample = new SignalSample(
            new SignalId("RTU-001", "FEEDER-01.CURRENT_A"),
            SignalValue.FromAnalog(12.5),
            SignalQuality.Invalid | SignalQuality.NotTopical,
            Utc(2026, 1, 2, 3, 4, 5, 6),
            Utc(2026, 1, 2, 3, 4, 5, 7),
            CommunicationState.Reconnecting,
            SignalChangeReason.Spontaneous);

        string line = ConsoleFormatter.FormatSample(sample);

        Assert.Equal(
            "SAMPLE|rtu=RTU-001|point=FEEDER-01.CURRENT_A|type=Analog|value=12.5|quality=Invalid, NotTopical|src=2026-01-02T03:04:05.006Z|recv=2026-01-02T03:04:05.007Z|state=Reconnecting|reason=Spontaneous",
            line);
    }

    [Fact]
    public void FormatSample_FormatsFalseAndMultiFlagQuality()
    {
        var sample = new SignalSample(
            PointCatalog.Digital.SignalId,
            SignalValue.FromDigital(false),
            SignalQuality.Substituted | SignalQuality.Blocked | SignalQuality.Overflow,
            Utc(2026, 12, 26, 0, 0, 0, 0),
            Utc(2026, 12, 26, 23, 59, 59, 999),
            CommunicationState.Connected,
            SignalChangeReason.Unknown);

        string line = ConsoleFormatter.FormatSample(sample);

        Assert.Equal(
            "SAMPLE|rtu=RTU-001|point=FEEDER-01.BREAKER.STATUS|type=Digital|value=False|quality=Substituted, Blocked, Overflow|src=2026-12-26T00:00:00.000Z|recv=2026-12-26T23:59:59.999Z|state=Connected|reason=Unknown",
            line);
    }

    [Fact]
    public void FormatSample_ConvertsNonUtcTimestampsToUtc_TruncatesToMilliseconds_AndIsCultureInvariant()
    {
        using var _ = new CultureScope("de-DE");

        var sourceLocal = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 890, TimeSpan.FromHours(3.5)).AddTicks(4000);
        var receiveLocal = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 900, TimeSpan.FromHours(3.5));

        var sample = new SignalSample(
            new SignalId("RTU-001", "FEEDER-01.CURRENT_A"),
            SignalValue.FromAnalog(1234.5),
            SignalQuality.Good,
            sourceLocal,
            receiveLocal,
            CommunicationState.Connected,
            SignalChangeReason.Periodic);

        string line = ConsoleFormatter.FormatSample(sample);

        Assert.Equal(
            "SAMPLE|rtu=RTU-001|point=FEEDER-01.CURRENT_A|type=Analog|value=1234.5|quality=Good|src=2026-03-04T01:36:07.890Z|recv=2026-03-04T01:36:07.900Z|state=Connected|reason=Periodic",
            line);
    }

    [Theory]
    [InlineData(CommunicationState.Connecting, 1, "connecting", "STATE|state=Connecting|attempt=1|reason=connecting")]
    [InlineData(CommunicationState.Connected, 0, "connected", "STATE|state=Connected|attempt=0|reason=connected")]
    [InlineData(CommunicationState.Reconnecting, 2, "connection_closed", "STATE|state=Reconnecting|attempt=2|reason=connection_closed")]
    [InlineData(CommunicationState.Failed, 3, "retries_exhausted", "STATE|state=Failed|attempt=3|reason=retries_exhausted")]
    [InlineData(CommunicationState.Stopped, 1, "shutdown", "STATE|state=Stopped|attempt=1|reason=shutdown")]
    [InlineData(CommunicationState.Disconnected, 0, "connection_failed", "STATE|state=Disconnected|attempt=0|reason=connection_failed")]
    public void FormatState_MatchesExactContract(CommunicationState state, int attempt, string reason, string expected)
    {
        Assert.Equal(expected, ConsoleFormatter.FormatState(state, attempt, reason));
    }

    [Fact]
    public void FormatSample_IsStableUnderNonInvariantCulture_ForStateNameToo()
    {
        using var _ = new CultureScope("tr-TR");

        // tr-TR is the classic case-folding trap (I/ı); enum names must still render invariant/English.
        string line = ConsoleFormatter.FormatState(CommunicationState.Reconnecting, 12, "connection_closed");

        Assert.Equal("STATE|state=Reconnecting|attempt=12|reason=connection_closed", line);
    }

    [Fact]
    public void FormatState_SanitizesNewlinesAndPipesInReason()
    {
        string line = ConsoleFormatter.FormatState(
            CommunicationState.Reconnecting,
            2,
            "bad\r\nSTATE|state=Connected|attempt=0|reason=connected|injected");

        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(4, line.Split('|').Length);
        Assert.True(line.StartsWith("STATE|state=Reconnecting|attempt=2|reason=", StringComparison.Ordinal), $"Unexpected STATE prefix: {line}");
    }

    [Fact]
    public void FormatSample_SanitizesNewlinesAndPipesInSignalIdentity()
    {
        var sample = new SignalSample(
            new SignalId("RTU\r\n-001", "POINT|X\nY"),
            SignalValue.FromDigital(false),
            SignalQuality.Good,
            Utc(2026, 12, 26, 12, 0, 0, 0),
            Utc(2026, 12, 26, 12, 0, 0, 1),
            CommunicationState.Connected,
            SignalChangeReason.Spontaneous);

        string line = ConsoleFormatter.FormatSample(sample);

        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(10, line.Split('|').Length);
        Assert.True(line.StartsWith("SAMPLE|rtu=", StringComparison.Ordinal), $"Unexpected SAMPLE prefix: {line}");
    }
}
