using System.Globalization;
using Scada.Core;
using Scada.Protocol.Iec104.Tests.Support;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Core;

public class SignalModelTests
{
    [Fact]
    public void SignalId_ToString_IsRtuSlashPoint()
    {
        var id = new SignalId("RTU-001", "FEEDER-01.BREAKER.STATUS");

        Assert.Equal("RTU-001/FEEDER-01.BREAKER.STATUS", id.ToString());
    }

    [Fact]
    public void SignalId_IsValueEqualRecordStruct()
    {
        var a = new SignalId("RTU-001", "P1");
        var b = new SignalId("RTU-001", "P1");
        var c = new SignalId("RTU-001", "P2");

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);

        var (rtuId, pointId) = a;
        Assert.Equal("RTU-001", rtuId);
        Assert.Equal("P1", pointId);
    }

    [Theory]
    [InlineData(true, "True")]
    [InlineData(false, "False")]
    public void SignalValue_FromDigital_DisplaysBool(bool value, string expected)
    {
        var signal = SignalValue.FromDigital(value);

        Assert.Equal(ValueType.Digital, signal.Type);
        Assert.Equal(value, signal.Digital);
        Assert.Equal(expected, signal.ToDisplayString());
    }

    [Theory]
    [InlineData(12.5, "12.5")]
    [InlineData(-7.25, "-7.25")]
    [InlineData(0.0, "0")]
    [InlineData(1234.5, "1234.5")]
    [InlineData(0.125, "0.125")]
    public void SignalValue_FromAnalog_DisplaysInvariantG9(double value, string expected)
    {
        var signal = SignalValue.FromAnalog(value);

        Assert.Equal(ValueType.Analog, signal.Type);
        Assert.Equal(value, signal.Analog);
        Assert.Equal(expected, signal.ToDisplayString());
    }

    [Fact]
    public void SignalValue_AnalogDisplay_IsIndependentOfCurrentCulture()
    {
        using var _ = new CultureScope("de-DE");
        Assert.Equal("de-DE", CultureInfo.CurrentCulture.Name);

        Assert.Equal("12.5", SignalValue.FromAnalog(12.5).ToDisplayString());
        Assert.Equal("-7.25", SignalValue.FromAnalog(-7.25).ToDisplayString());
        Assert.Equal("1234567.5", SignalValue.FromAnalog(1234567.5).ToDisplayString());
    }

    [Fact]
    public void SignalValue_IsValueEqualRecordStruct()
    {
        Assert.Equal(SignalValue.FromDigital(true), SignalValue.FromDigital(true));
        Assert.NotEqual(SignalValue.FromDigital(true), SignalValue.FromDigital(false));
        Assert.Equal(SignalValue.FromAnalog(1.5), SignalValue.FromAnalog(1.5));
        Assert.NotEqual(SignalValue.FromDigital(true), SignalValue.FromAnalog(1.0));
    }

    [Fact]
    public void SignalQuality_HasExpectedFlagsAndByteUnderlyingType()
    {
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(SignalQuality)));
        Assert.Equal(0, (int)SignalQuality.Good);
        Assert.Equal(1, (int)SignalQuality.Invalid);
        Assert.Equal(2, (int)SignalQuality.NotTopical);
        Assert.Equal(4, (int)SignalQuality.Substituted);
        Assert.Equal(8, (int)SignalQuality.Blocked);
        Assert.Equal(16, (int)SignalQuality.Overflow);
        Assert.True(typeof(SignalQuality).IsDefined(typeof(FlagsAttribute), inherit: false));
    }

    [Fact]
    public void SignalQuality_IsGood_IsTrueOnlyWhenNoFlagsSet()
    {
        Assert.True(SignalQuality.Good.IsGood());

        foreach (var flag in new[]
                 {
                     SignalQuality.Invalid, SignalQuality.NotTopical, SignalQuality.Substituted,
                     SignalQuality.Blocked, SignalQuality.Overflow,
                 })
        {
            Assert.False(flag.IsGood());
            Assert.False((SignalQuality.Good | flag).IsGood());
        }

        Assert.False((SignalQuality.Invalid | SignalQuality.Blocked).IsGood());
        Assert.False(((SignalQuality)0xFF).IsGood());
    }

    [Theory]
    [InlineData(SignalQuality.Good, "Good")]
    [InlineData(SignalQuality.Invalid, "Invalid")]
    [InlineData(SignalQuality.NotTopical, "NotTopical")]
    [InlineData(SignalQuality.Substituted, "Substituted")]
    [InlineData(SignalQuality.Blocked, "Blocked")]
    [InlineData(SignalQuality.Overflow, "Overflow")]
    [InlineData(SignalQuality.Invalid | SignalQuality.NotTopical, "Invalid, NotTopical")]
    [InlineData(SignalQuality.NotTopical | SignalQuality.Substituted, "NotTopical, Substituted")]
    [InlineData(SignalQuality.Substituted | SignalQuality.Blocked | SignalQuality.Overflow, "Substituted, Blocked, Overflow")]
    [InlineData(SignalQuality.Invalid | SignalQuality.NotTopical | SignalQuality.Substituted | SignalQuality.Blocked | SignalQuality.Overflow, "Invalid, NotTopical, Substituted, Blocked, Overflow")]
    public void SignalQuality_ToDisplayString_ReturnsGoodOrFlagList(SignalQuality quality, string expected)
    {
        Assert.Equal(expected, quality.ToDisplayString());
    }

    [Fact]
    public void CommunicationState_HasExactlyThePhase0States()
    {
        var names = Enum.GetNames<CommunicationState>();

        Assert.Equal(
            new[] { "Disconnected", "Connecting", "Connected", "Reconnecting", "Failed", "Stopped" },
            names);
    }

    [Fact]
    public void SignalChangeReason_HasExactlyThePhase0Reasons()
    {
        var names = Enum.GetNames<SignalChangeReason>();

        Assert.Equal(
            new[] { "Initial", "Interrogated", "Spontaneous", "Periodic", "Unknown" },
            names);
    }

    [Fact]
    public void PointCatalog_ExposesFixedPhase0Points()
    {
        Assert.Equal("RTU-001", PointCatalog.RtuId);
        Assert.Equal(1, PointCatalog.DefaultCommonAddress);
        Assert.Equal(1001, PointCatalog.DefaultInformationObjectAddress);

        Assert.Equal(
            new PointConfiguration(
                new SignalId("RTU-001", "FEEDER-01.BREAKER.STATUS"),
                1,
                1001,
                30,
                ValueType.Digital),
            PointCatalog.Digital);

        Assert.Equal(
            new PointConfiguration(
                new SignalId("RTU-001", "FEEDER-01.CURRENT_A"),
                1,
                1001,
                36,
                ValueType.Analog),
            PointCatalog.Analog);
    }

    [Fact]
    public void PointCatalog_ForType_ReturnsMatchingPoint_AndRejectsUnknownTypes()
    {
        Assert.Equal(PointCatalog.Digital, PointCatalog.ForType(ValueType.Digital));
        Assert.Equal(PointCatalog.Analog, PointCatalog.ForType(ValueType.Analog));
        Assert.Same(PointCatalog.Digital, PointCatalog.ForType(ValueType.Digital));
        Assert.Same(PointCatalog.Analog, PointCatalog.ForType(ValueType.Analog));

        Assert.ThrowsAny<ArgumentException>(() => PointCatalog.ForType((ValueType)99));
    }

    [Theory]
    [InlineData("digital", true, ValueType.Digital)]
    [InlineData("DIGITAL", true, ValueType.Digital)]
    [InlineData("Digital", true, ValueType.Digital)]
    [InlineData("analog", true, ValueType.Analog)]
    [InlineData("ANALOG", true, ValueType.Analog)]
    [InlineData("AnAlOg", true, ValueType.Analog)]
    [InlineData("", false, (ValueType)0)]
    [InlineData("digitally", false, (ValueType)0)]
    [InlineData("analog1", false, (ValueType)0)]
    [InlineData("1", false, (ValueType)0)]
    [InlineData("digital analog", false, (ValueType)0)]
    public void PointCatalog_TryParseValueType_IsCaseInsensitiveAndStrict(string? text, bool expectedOk, ValueType expectedType)
    {
        bool ok = PointCatalog.TryParseValueType(text, out var type);

        Assert.Equal(expectedOk, ok);
        if (expectedOk)
            Assert.Equal(expectedType, type);
    }

    [Fact]
    public void PointCatalog_TryParseValueType_RejectsNull()
    {
        Assert.False(PointCatalog.TryParseValueType(null, out _));
    }

    [Fact]
    public void PointConfiguration_IsValueEqualRecord()
    {
        var a = PointCatalog.Digital;
        var b = PointCatalog.Digital with { };
        var c = PointCatalog.Digital with { InformationObjectAddress = 1002 };

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(30, a.TypeId);
        Assert.Equal(ValueType.Digital, a.ValueType);
    }

    [Fact]
    public void SignalSample_IsValueEqualRecord_AndSupportsWith()
    {
        var source = new DateTimeOffset(2026, 12, 26, 12, 0, 0, 100, TimeSpan.Zero);
        var receive = new DateTimeOffset(2026, 12, 26, 12, 0, 0, 123, TimeSpan.Zero);

        var a = new SignalSample(
            PointCatalog.Digital.SignalId,
            SignalValue.FromDigital(true),
            SignalQuality.Good,
            source,
            receive,
            CommunicationState.Connected,
            SignalChangeReason.Initial);

        var b = a with { };
        var c = a with { ChangeReason = SignalChangeReason.Spontaneous };

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        Assert.Equal(SignalChangeReason.Initial, a.ChangeReason);
        Assert.Equal(SignalChangeReason.Spontaneous, c.ChangeReason);
        Assert.Equal(source, a.SourceTimestamp);
        Assert.Equal(receive, a.ReceiveTimestamp);
        Assert.Equal(CommunicationState.Connected, a.CommunicationState);
    }
}
