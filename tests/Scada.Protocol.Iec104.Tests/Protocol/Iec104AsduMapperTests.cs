using lib60870;
using lib60870.CS101;
using Scada.Core;
using Scada.Protocol.Iec104.Tests.Support;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Protocol;

public class Iec104AsduMapperTests
{
    private static readonly ApplicationLayerParameters AlParams = new();
    private static readonly PointConfiguration DigitalPoint = PointCatalog.Digital;
    private static readonly PointConfiguration AnalogPoint = PointCatalog.Analog;
    private static readonly DateTimeOffset SourceTs = new(2026, 12, 26, 12, 0, 0, 100, TimeSpan.Zero);
    private static readonly DateTimeOffset RecvTs = new(2026, 12, 26, 12, 0, 0, 123, TimeSpan.Zero);

    // ---------- helpers ----------

    private static CP56Time2a Cp56(DateTimeOffset utc)
        => new(Cp56Time2aCodec.Encode(utc), 0);

    private static QualityDescriptor GoodQuality() => new(0);

    /// <summary>Serializes a programmatically built ASDU and re-parses it, exactly like a received wire frame.</summary>
    private static ASDU Wire(ASDU created)
    {
        byte[]? bytes = created.AsByteArray();
        Assert.NotNull(bytes);
        return new ASDU(AlParams, bytes!, 0, bytes!.Length);
    }

    private static ASDU BuildWire(
        InformationObject informationObject,
        CauseOfTransmission cot = CauseOfTransmission.SPONTANEOUS,
        int ca = 1,
        bool isTest = false,
        bool isNegative = false,
        byte oa = 0)
    {
        var created = new ASDU(AlParams, cot, isTest, isNegative, oa, ca, false);
        bool added = created.AddInformationObject(informationObject);
        Assert.True(added, "test setup: could not add information object to ASDU");
        return Wire(created);
    }

    private static ASDU WireDigital(
        bool value,
        QualityDescriptor quality,
        CP56Time2a timestamp,
        int ioa = 1001,
        int ca = 1,
        CauseOfTransmission cot = CauseOfTransmission.SPONTANEOUS,
        bool isTest = false,
        bool isNegative = false,
        byte oa = 0)
        => BuildWire(new SinglePointWithCP56Time2a(ioa, value, quality, timestamp), cot, ca, isTest, isNegative, oa);

    private static ASDU WireAnalog(
        float value,
        QualityDescriptor quality,
        CP56Time2a timestamp,
        int ioa = 1001,
        int ca = 1,
        CauseOfTransmission cot = CauseOfTransmission.SPONTANEOUS,
        bool isTest = false,
        bool isNegative = false,
        byte oa = 0)
        => BuildWire(new MeasuredValueShortWithCP56Time2a(ioa, value, quality, timestamp), cot, ca, isTest, isNegative, oa);

    private static byte[] FullWireBytes(PointConfiguration point, SignalValue value)
    {
        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, point, value, SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS);
        byte[]? bytes = created.AsByteArray();
        Assert.NotNull(bytes);
        return bytes!;
    }

    // ---------- decode happy paths ----------

    [Fact]
    public void Digital_Decode_MapsValueQualityTimestampsAndReason()
    {
        var quality = new QualityDescriptor(0) { Invalid = true, NonTopical = true };
        var asdu = WireDigital(true, quality, Cp56(SourceTs), cot: CauseOfTransmission.SPONTANEOUS, oa: 7);

        bool decoded = Iec104AsduMapper.TryDecode(asdu, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? sample);

        Assert.True(decoded);
        var s = Assert.IsType<SignalSample>(sample);
        Assert.Equal(DigitalPoint.SignalId, s.SignalId);
        Assert.Equal(ValueType.Digital, s.Value.Type);
        Assert.True(s.Value.Digital);
        Assert.Equal(SignalQuality.Invalid | SignalQuality.NotTopical, s.Quality);
        Assert.Equal(SourceTs, s.SourceTimestamp);
        Assert.Equal(TimeSpan.Zero, s.SourceTimestamp.Offset);
        Assert.Equal(RecvTs, s.ReceiveTimestamp);
        Assert.NotEqual(s.SourceTimestamp, s.ReceiveTimestamp);
        Assert.Equal(CommunicationState.Connected, s.CommunicationState);
        Assert.Equal(SignalChangeReason.Spontaneous, s.ChangeReason);
    }

    [Fact]
    public void Analog_Decode_MapsValueQualityTimestampsAndReason()
    {
        var quality = new QualityDescriptor(0) { Overflow = true, Blocked = true };
        var asdu = WireAnalog(-7.25f, quality, Cp56(SourceTs), cot: CauseOfTransmission.PERIODIC);

        bool decoded = Iec104AsduMapper.TryDecode(asdu, AnalogPoint, RecvTs, isFirstSample: false, out SignalSample? sample);

        Assert.True(decoded);
        var s = Assert.IsType<SignalSample>(sample);
        Assert.Equal(AnalogPoint.SignalId, s.SignalId);
        Assert.Equal(ValueType.Analog, s.Value.Type);
        Assert.Equal(-7.25, s.Value.Analog, 4);
        Assert.Equal(SignalQuality.Overflow | SignalQuality.Blocked, s.Quality);
        Assert.Equal(SourceTs, s.SourceTimestamp);
        Assert.Equal(RecvTs, s.ReceiveTimestamp);
        Assert.Equal(CommunicationState.Connected, s.CommunicationState);
        Assert.Equal(SignalChangeReason.Periodic, s.ChangeReason);
    }

    [Fact]
    public void Digital_Encode_ProducesType30Asdu_ThatRoundTripsOverTheWire()
    {
        var quality = SignalQuality.Invalid | SignalQuality.NotTopical | SignalQuality.Substituted | SignalQuality.Blocked;
        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams,
            DigitalPoint,
            SignalValue.FromDigital(true),
            quality,
            SourceTs,
            CauseOfTransmission.INTERROGATED_BY_STATION,
            originatorAddress: 5);

        byte[]? bytes = created.AsByteArray();
        Assert.NotNull(bytes);
        var wire = new ASDU(AlParams, bytes!, 0, bytes!.Length);

        Assert.Equal(TypeID.M_SP_TB_1, wire.TypeId);
        Assert.Equal(30, (int)wire.TypeId);
        Assert.Equal(CauseOfTransmission.INTERROGATED_BY_STATION, wire.Cot);
        Assert.Equal(5, wire.Oa);
        Assert.Equal(1, wire.Ca);
        Assert.False(wire.IsTest);
        Assert.False(wire.IsNegative);
        Assert.Equal(1, wire.NumberOfElements);

        var element = Assert.IsType<SinglePointWithCP56Time2a>(wire.GetElement(0));
        Assert.Equal(1001, element.ObjectAddress);
        Assert.True(element.Value);
        Assert.True(element.Quality.Invalid);
        Assert.True(element.Quality.NonTopical);
        Assert.True(element.Quality.Substituted);
        Assert.True(element.Quality.Blocked);
        Assert.False(element.Quality.Overflow);

        var fields = Cp56Time2aCodec.Decode(element.Timestamp.GetEncodedValue());
        Assert.Equal(SourceTs.UtcDateTime, fields.Utc);
        Assert.False(fields.Invalid);
        Assert.False(fields.Substituted);
        Assert.False(fields.SummerTime);

        bool decoded = Iec104AsduMapper.TryDecode(wire, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? sample);
        Assert.True(decoded);
        var s = Assert.IsType<SignalSample>(sample);
        Assert.Equal(DigitalPoint.SignalId, s.SignalId);
        Assert.Equal(ValueType.Digital, s.Value.Type);
        Assert.True(s.Value.Digital);
        Assert.Equal(quality, s.Quality);
        Assert.Equal(SourceTs, s.SourceTimestamp);
        Assert.Equal(TimeSpan.Zero, s.SourceTimestamp.Offset);
        Assert.Equal(RecvTs, s.ReceiveTimestamp);
        Assert.Equal(SignalChangeReason.Initial, s.ChangeReason);
        Assert.Equal(CommunicationState.Connected, s.CommunicationState);
    }

    [Fact]
    public void Digital_EncodeFalse_WithGoodQuality_RoundTrips()
    {
        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, DigitalPoint, SignalValue.FromDigital(false), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS);
        var wire = Wire(created);

        var element = Assert.IsType<SinglePointWithCP56Time2a>(wire.GetElement(0));
        Assert.False(element.Value);
        Assert.False(element.Quality.Invalid);
        Assert.False(element.Quality.NonTopical);
        Assert.False(element.Quality.Substituted);
        Assert.False(element.Quality.Blocked);
        Assert.False(element.Quality.Overflow);

        Assert.True(Iec104AsduMapper.TryDecode(wire, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? sample));
        Assert.False(sample!.Value.Digital);
        Assert.Equal(SignalQuality.Good, sample.Quality);
        Assert.True(sample.Quality.IsGood());
    }

    [Theory]
    [InlineData(12.5)]
    [InlineData(-7.25)]
    [InlineData(0.0)]
    [InlineData(110.5)]
    public void Analog_Encode_ProducesType36Asdu_ThatRoundTripsOverTheWire(double value)
    {
        const SignalQuality quality = SignalQuality.Overflow | SignalQuality.Substituted | SignalQuality.NotTopical;
        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(value), quality, SourceTs, CauseOfTransmission.INTERROGATED_BY_STATION);

        byte[]? bytes = created.AsByteArray();
        Assert.NotNull(bytes);
        var wire = new ASDU(AlParams, bytes!, 0, bytes!.Length);

        Assert.Equal(TypeID.M_ME_TF_1, wire.TypeId);
        Assert.Equal(36, (int)wire.TypeId);
        Assert.Equal(CauseOfTransmission.INTERROGATED_BY_STATION, wire.Cot);
        Assert.Equal(0, wire.Oa);
        Assert.Equal(1, wire.Ca);
        Assert.False(wire.IsTest);
        Assert.False(wire.IsNegative);
        Assert.Equal(1, wire.NumberOfElements);

        var element = Assert.IsType<MeasuredValueShortWithCP56Time2a>(wire.GetElement(0));
        Assert.Equal(1001, element.ObjectAddress);
        Assert.Equal(value, (double)element.Value, 3);
        Assert.True(element.Quality.Overflow);
        Assert.True(element.Quality.Substituted);
        Assert.True(element.Quality.NonTopical);
        Assert.False(element.Quality.Invalid);
        Assert.False(element.Quality.Blocked);

        var fields = Cp56Time2aCodec.Decode(element.Timestamp.GetEncodedValue());
        Assert.Equal(SourceTs.UtcDateTime, fields.Utc);
        Assert.False(fields.Invalid);
        Assert.False(fields.Substituted);
        Assert.False(fields.SummerTime);

        Assert.True(Iec104AsduMapper.TryDecode(wire, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? sample));
        var s = sample!;
        Assert.Equal(AnalogPoint.SignalId, s.SignalId);
        Assert.Equal(ValueType.Analog, s.Value.Type);
        Assert.Equal(value, s.Value.Analog, 3);
        Assert.Equal(quality, s.Quality);
        Assert.Equal(SourceTs, s.SourceTimestamp);
        Assert.Equal(TimeSpan.Zero, s.SourceTimestamp.Offset);
        Assert.Equal(RecvTs, s.ReceiveTimestamp);
        Assert.Equal(SignalChangeReason.Initial, s.ChangeReason);
        Assert.Equal(CommunicationState.Connected, s.CommunicationState);
    }

    // ---------- quality mapping ----------

    public static TheoryData<SignalQuality> AllQualityCases => new()
    {
        SignalQuality.Good,
        SignalQuality.Invalid,
        SignalQuality.NotTopical,
        SignalQuality.Substituted,
        SignalQuality.Blocked,
        SignalQuality.Overflow,
        SignalQuality.Invalid | SignalQuality.NotTopical,
        SignalQuality.Substituted | SignalQuality.Blocked,
        SignalQuality.Blocked | SignalQuality.Overflow,
        SignalQuality.Invalid | SignalQuality.NotTopical | SignalQuality.Substituted | SignalQuality.Blocked | SignalQuality.Overflow,
    };

    [Theory]
    [MemberData(nameof(AllQualityCases))]
    public void QualityDescriptor_And_SignalQuality_RoundTripEveryFlag(SignalQuality quality)
    {
        var descriptor = Iec104AsduMapper.ToQualityDescriptor(quality);

        Assert.Equal(quality.HasFlag(SignalQuality.Invalid), descriptor.Invalid);
        Assert.Equal(quality.HasFlag(SignalQuality.NotTopical), descriptor.NonTopical);
        Assert.Equal(quality.HasFlag(SignalQuality.Substituted), descriptor.Substituted);
        Assert.Equal(quality.HasFlag(SignalQuality.Blocked), descriptor.Blocked);
        Assert.Equal(quality.HasFlag(SignalQuality.Overflow), descriptor.Overflow);

        Assert.Equal(quality, Iec104AsduMapper.MapQuality(descriptor));
        Assert.Equal(quality, Iec104AsduMapper.MapQuality(Iec104AsduMapper.ToQualityDescriptor(quality)));
    }

    [Fact]
    public void MapQuality_FromLibraryBuiltDescriptor_MapsEveryFlagIndependently()
    {
        Assert.Equal(SignalQuality.Good, Iec104AsduMapper.MapQuality(new QualityDescriptor(0)));
        Assert.Equal(SignalQuality.Invalid, Iec104AsduMapper.MapQuality(new QualityDescriptor(0) { Invalid = true }));
        Assert.Equal(SignalQuality.NotTopical, Iec104AsduMapper.MapQuality(new QualityDescriptor(0) { NonTopical = true }));
        Assert.Equal(SignalQuality.Substituted, Iec104AsduMapper.MapQuality(new QualityDescriptor(0) { Substituted = true }));
        Assert.Equal(SignalQuality.Blocked, Iec104AsduMapper.MapQuality(new QualityDescriptor(0) { Blocked = true }));
        Assert.Equal(SignalQuality.Overflow, Iec104AsduMapper.MapQuality(new QualityDescriptor(0) { Overflow = true }));
        Assert.Equal(
            SignalQuality.Invalid | SignalQuality.Substituted | SignalQuality.Overflow,
            Iec104AsduMapper.MapQuality(new QualityDescriptor(0) { Invalid = true, Substituted = true, Overflow = true }));
    }

    [Fact]
    public void ToQualityDescriptor_FromGoodDescriptor_HasNoFlagSet()
    {
        var descriptor = Iec104AsduMapper.ToQualityDescriptor(SignalQuality.Good);

        Assert.False(descriptor.Invalid);
        Assert.False(descriptor.NonTopical);
        Assert.False(descriptor.Substituted);
        Assert.False(descriptor.Blocked);
        Assert.False(descriptor.Overflow);
    }

    public static TheoryData<SignalQuality, bool> DigitalQualityCases()
    {
        var data = new TheoryData<SignalQuality, bool>();
        SignalQuality[] qualities =
        [
            SignalQuality.Good,
            SignalQuality.Invalid,
            SignalQuality.NotTopical,
            SignalQuality.Substituted,
            SignalQuality.Blocked,
            SignalQuality.Invalid | SignalQuality.NotTopical,
            SignalQuality.NotTopical | SignalQuality.Substituted,
            SignalQuality.Substituted | SignalQuality.Blocked,
            SignalQuality.Invalid | SignalQuality.NotTopical | SignalQuality.Substituted | SignalQuality.Blocked,
        ];

        foreach (var quality in qualities)
        {
            data.Add(quality, true);
            data.Add(quality, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(DigitalQualityCases))]
    public void Digital_EncodeDecode_RoundTripsValueAndAllSiqQualityBits(SignalQuality quality, bool value)
    {
        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, DigitalPoint, SignalValue.FromDigital(value), quality, SourceTs, CauseOfTransmission.SPONTANEOUS);
        var wire = Wire(created);

        Assert.True(Iec104AsduMapper.TryDecode(wire, DigitalPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.Equal(value, sample!.Value.Digital);
        Assert.Equal(quality, sample.Quality);
    }

    [Theory]
    [MemberData(nameof(AllQualityCases))]
    public void Analog_EncodeDecode_RoundTripsValueAndAllQualityBitsIncludingOverflow(SignalQuality quality)
    {
        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(5.5), quality, SourceTs, CauseOfTransmission.SPONTANEOUS);
        var wire = Wire(created);

        Assert.True(Iec104AsduMapper.TryDecode(wire, AnalogPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.Equal(5.5, sample!.Value.Analog, 4);
        Assert.Equal(quality, sample.Quality);
    }

    // ---------- timestamps ----------

    [Fact]
    public void SourceTimestamp_IsUtcMillisecondPrecision_AndReceiveTimestampIsDistinct()
    {
        var sourceWithSubMillisecond = new DateTimeOffset(2026, 12, 26, 23, 59, 59, 987, TimeSpan.Zero).AddTicks(4321);
        var expectedSource = new DateTimeOffset(2026, 12, 26, 23, 59, 59, 987, TimeSpan.Zero);
        var receive = expectedSource.AddMilliseconds(17);

        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, DigitalPoint, SignalValue.FromDigital(true), SignalQuality.Good, sourceWithSubMillisecond, CauseOfTransmission.SPONTANEOUS);
        var wire = Wire(created);

        Assert.True(Iec104AsduMapper.TryDecode(wire, DigitalPoint, receive, isFirstSample: false, out SignalSample? sample));
        var s = sample!;
        Assert.Equal(expectedSource, s.SourceTimestamp);
        Assert.Equal(TimeSpan.Zero, s.SourceTimestamp.Offset);
        Assert.Equal(receive, s.ReceiveTimestamp);
        Assert.Equal(TimeSpan.Zero, s.ReceiveTimestamp.Offset);
        Assert.NotEqual(s.SourceTimestamp, s.ReceiveTimestamp);
    }

    [Fact]
    public void Encode_ConvertsNonZeroOffsetSourceTimestampToUtcOnTheWire()
    {
        var local = new DateTimeOffset(2026, 12, 26, 15, 30, 0, 250, TimeSpan.FromHours(3.5));
        var expectedUtc = new DateTimeOffset(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);

        var created = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, DigitalPoint, SignalValue.FromDigital(false), SignalQuality.Good, local, CauseOfTransmission.SPONTANEOUS);
        var wire = Wire(created);

        var element = Assert.IsType<SinglePointWithCP56Time2a>(wire.GetElement(0));
        var fields = Cp56Time2aCodec.Decode(element.Timestamp.GetEncodedValue());
        Assert.Equal(expectedUtc.UtcDateTime, fields.Utc);
        Assert.False(fields.Invalid);

        Assert.True(Iec104AsduMapper.TryDecode(wire, DigitalPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.Equal(expectedUtc, sample!.SourceTimestamp);
        Assert.Equal(TimeSpan.Zero, sample.SourceTimestamp.Offset);
    }

    [Fact]
    public void Decode_ReadsCp56Time2aFieldsAsUtc_NotLocalTime()
    {
        var expected = new DateTimeOffset(2026, 12, 26, 9, 5, 7, 42, TimeSpan.Zero);
        var asdu = WireDigital(true, GoodQuality(), Cp56(expected), cot: CauseOfTransmission.SPONTANEOUS);

        Assert.True(Iec104AsduMapper.TryDecode(asdu, DigitalPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.Equal(expected, sample!.SourceTimestamp);
        Assert.Equal(TimeSpan.Zero, sample.SourceTimestamp.Offset);
    }

    // ---------- cause of transmission ----------

    [Theory]
    [InlineData(CauseOfTransmission.SPONTANEOUS, true, SignalChangeReason.Spontaneous)]
    [InlineData(CauseOfTransmission.SPONTANEOUS, false, SignalChangeReason.Spontaneous)]
    [InlineData(CauseOfTransmission.PERIODIC, true, SignalChangeReason.Periodic)]
    [InlineData(CauseOfTransmission.PERIODIC, false, SignalChangeReason.Periodic)]
    [InlineData(CauseOfTransmission.INTERROGATED_BY_STATION, true, SignalChangeReason.Initial)]
    [InlineData(CauseOfTransmission.INTERROGATED_BY_STATION, false, SignalChangeReason.Interrogated)]
    [InlineData(CauseOfTransmission.BACKGROUND_SCAN, false, SignalChangeReason.Unknown)]
    [InlineData(CauseOfTransmission.REQUEST, false, SignalChangeReason.Unknown)]
    [InlineData(CauseOfTransmission.INITIALIZED, false, SignalChangeReason.Unknown)]
    [InlineData(CauseOfTransmission.INTERROGATED_BY_GROUP_1, false, SignalChangeReason.Unknown)]
    [InlineData(CauseOfTransmission.ACTIVATION_CON, false, SignalChangeReason.Unknown)]
    public void ChangeReason_IsMappedFromCauseOfTransmission(CauseOfTransmission cot, bool isFirstSample, SignalChangeReason expected)
    {
        var asdu = WireDigital(true, GoodQuality(), Cp56(SourceTs), cot: cot);

        bool decoded = Iec104AsduMapper.TryDecode(asdu, DigitalPoint, RecvTs, isFirstSample, out SignalSample? sample);

        Assert.True(decoded);
        Assert.Equal(expected, sample!.ChangeReason);
    }

    [Fact]
    public void SameGiAsdu_DecodedTwice_IsInitialThenInterrogated()
    {
        var asdu = WireDigital(false, GoodQuality(), Cp56(SourceTs), cot: CauseOfTransmission.INTERROGATED_BY_STATION);
        var secondReceive = RecvTs.AddMilliseconds(5);

        Assert.True(Iec104AsduMapper.TryDecode(asdu, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? first));
        Assert.True(Iec104AsduMapper.TryDecode(asdu, DigitalPoint, secondReceive, isFirstSample: false, out SignalSample? second));

        Assert.Equal(SignalChangeReason.Initial, first!.ChangeReason);
        Assert.Equal(SignalChangeReason.Interrogated, second!.ChangeReason);
        Assert.Equal(first.SignalId, second.SignalId);
        Assert.Equal(first.Value, second.Value);
        Assert.Equal(first.Quality, second.Quality);
        Assert.Equal(first.SourceTimestamp, second.SourceTimestamp);
        Assert.Equal(RecvTs, first.ReceiveTimestamp);
        Assert.Equal(secondReceive, second.ReceiveTimestamp);
    }

    [Fact]
    public void DuplicateSpontaneousAsdu_DecodedTwice_ProducesEqualSamples()
    {
        var asdu = WireAnalog(13.75f, GoodQuality(), Cp56(SourceTs), cot: CauseOfTransmission.SPONTANEOUS);

        Assert.True(Iec104AsduMapper.TryDecode(asdu, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? first));
        Assert.True(Iec104AsduMapper.TryDecode(asdu, AnalogPoint, RecvTs, isFirstSample: false, out SignalSample? second));

        Assert.Equal(first, second);
        Assert.Equal(SignalChangeReason.Spontaneous, first!.ChangeReason);
        Assert.NotSame(first, second);
    }

    // ---------- multi-object ASDUs ----------

    [Fact]
    public void Decode_WithMultipleDigitalObjects_SelectsTheOneMatchingIoa()
    {
        var created = new ASDU(AlParams, CauseOfTransmission.SPONTANEOUS, false, false, 0, 1, false);
        Assert.True(created.AddInformationObject(new SinglePointWithCP56Time2a(999, false, GoodQuality(), Cp56(SourceTs))));
        Assert.True(created.AddInformationObject(new SinglePointWithCP56Time2a(1001, true, GoodQuality(), Cp56(SourceTs.AddMilliseconds(5)))));
        var wire = Wire(created);
        Assert.Equal(2, wire.NumberOfElements);

        Assert.True(Iec104AsduMapper.TryDecode(wire, DigitalPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.True(sample!.Value.Digital);
        Assert.Equal(SourceTs.AddMilliseconds(5), sample.SourceTimestamp);
    }

    [Fact]
    public void Decode_WithMultipleAnalogObjects_SelectsTheOneMatchingIoa()
    {
        var created = new ASDU(AlParams, CauseOfTransmission.SPONTANEOUS, false, false, 0, 1, false);
        Assert.True(created.AddInformationObject(new MeasuredValueShortWithCP56Time2a(999, 99.5f, GoodQuality(), Cp56(SourceTs))));
        Assert.True(created.AddInformationObject(new MeasuredValueShortWithCP56Time2a(1001, -3.25f, GoodQuality(), Cp56(SourceTs.AddMilliseconds(5)))));
        var wire = Wire(created);
        Assert.Equal(2, wire.NumberOfElements);

        Assert.True(Iec104AsduMapper.TryDecode(wire, AnalogPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.Equal(-3.25, sample!.Value.Analog, 4);
        Assert.Equal(SourceTs.AddMilliseconds(5), sample.SourceTimestamp);
    }

    [Fact]
    public void Decode_WithNoMatchingIoaAmongSeveralObjects_IsRejected()
    {
        var created = new ASDU(AlParams, CauseOfTransmission.SPONTANEOUS, false, false, 0, 1, false);
        Assert.True(created.AddInformationObject(new SinglePointWithCP56Time2a(999, true, GoodQuality(), Cp56(SourceTs))));
        Assert.True(created.AddInformationObject(new SinglePointWithCP56Time2a(1000, true, GoodQuality(), Cp56(SourceTs))));
        var wire = Wire(created);

        Assert.False(Iec104AsduMapper.TryDecode(wire, DigitalPoint, RecvTs, isFirstSample: false, out SignalSample? sample));
        Assert.Null(sample);
    }

    // ---------- rejection: filters ----------

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(65535)]
    public void WrongCommonAddress_IsRejected(int wrongCa)
    {
        var digital = WireDigital(true, GoodQuality(), Cp56(SourceTs), ca: wrongCa);
        Assert.False(Iec104AsduMapper.TryDecode(digital, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? digitalSample));
        Assert.Null(digitalSample);

        var analog = WireAnalog(1.5f, GoodQuality(), Cp56(SourceTs), ca: wrongCa);
        Assert.False(Iec104AsduMapper.TryDecode(analog, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? analogSample));
        Assert.Null(analogSample);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(1002)]
    [InlineData(65535)]
    public void WrongInformationObjectAddress_IsRejected(int wrongIoa)
    {
        var digital = WireDigital(true, GoodQuality(), Cp56(SourceTs), ioa: wrongIoa);
        Assert.False(Iec104AsduMapper.TryDecode(digital, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? digitalSample));
        Assert.Null(digitalSample);

        var analog = WireAnalog(1.5f, GoodQuality(), Cp56(SourceTs), ioa: wrongIoa);
        Assert.False(Iec104AsduMapper.TryDecode(analog, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? analogSample));
        Assert.Null(analogSample);
    }

    [Fact]
    public void WrongTypeId_IsRejected_ForBothDirections()
    {
        // Analog type (36) delivered to a Digital point.
        var analogFrame = WireAnalog(1.5f, GoodQuality(), Cp56(SourceTs));
        Assert.False(Iec104AsduMapper.TryDecode(analogFrame, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? s1));
        Assert.Null(s1);

        // Digital type (30) delivered to an Analog point.
        var digitalFrame = WireDigital(true, GoodQuality(), Cp56(SourceTs));
        Assert.False(Iec104AsduMapper.TryDecode(digitalFrame, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? s2));
        Assert.Null(s2);

        // M_SP_NA_1 (1), no timestamp, matching CA/IOA: not supported.
        var mspna = BuildWire(new SinglePointInformation(1001, true, GoodQuality()));
        Assert.Equal(TypeID.M_SP_NA_1, mspna.TypeId);
        Assert.False(Iec104AsduMapper.TryDecode(mspna, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? s3));
        Assert.Null(s3);

        // M_ME_NC_1 (13), short float without timestamp, matching CA/IOA: not supported.
        var mmenc = BuildWire(new MeasuredValueShort(1001, 1.5f, GoodQuality()));
        Assert.Equal(TypeID.M_ME_NC_1, mmenc.TypeId);
        Assert.False(Iec104AsduMapper.TryDecode(mmenc, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? s4));
        Assert.Null(s4);

        // M_ME_TC_1 (14) / M_SP_TA_1 (2): CP24 timestamp variants are not supported either.
        var mmetc = BuildWire(new MeasuredValueShortWithCP24Time2a(1001, 1.5f, GoodQuality(), new CP24Time2a(0, 0, 0)));
        Assert.Equal(TypeID.M_ME_TC_1, mmetc.TypeId);
        Assert.False(Iec104AsduMapper.TryDecode(mmetc, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? s5));
        Assert.Null(s5);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TestOrNegativeAsdu_IsRejected(bool isTest, bool isNegative)
    {
        var digital = WireDigital(true, GoodQuality(), Cp56(SourceTs), isTest: isTest, isNegative: isNegative);
        Assert.False(Iec104AsduMapper.TryDecode(digital, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? digitalSample));
        Assert.Null(digitalSample);

        var analog = WireAnalog(1.5f, GoodQuality(), Cp56(SourceTs), isTest: isTest, isNegative: isNegative);
        Assert.False(Iec104AsduMapper.TryDecode(analog, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? analogSample));
        Assert.Null(analogSample);
    }

    // ---------- rejection: malformed / truncated, never throwing ----------

    [Fact]
    public void TruncatedWireAsdu_IsRejectedWithoutThrowing()
    {
        foreach (var (point, value) in new[]
                 {
                     (DigitalPoint, SignalValue.FromDigital(true)),
                     (AnalogPoint, SignalValue.FromAnalog(12.5)),
                 })
        {
            byte[] full = FullWireBytes(point, value);
            Assert.True(full.Length > 6, "test setup: expected a payload-bearing ASDU");

            for (int cut = 1; cut < full.Length; cut++)
            {
                byte[] truncated = full[..cut];

                ASDU? parsed;
                try
                {
                    parsed = new ASDU(AlParams, truncated, 0, truncated.Length);
                }
                catch (ASDUParsingException)
                {
                    continue; // the library itself refuses this truncated frame; nothing reaches the mapper
                }

                bool decoded = Iec104AsduMapper.TryDecode(parsed, point, RecvTs, isFirstSample: true, out SignalSample? sample);
                Assert.False(decoded, $"truncated {point.ValueType} ASDU ({cut}/{full.Length} bytes) was accepted");
                Assert.Null(sample);
            }
        }
    }

    [Fact]
    public void AsduClaimingMoreElementsThanPresent_IsRejectedWithoutThrowing()
    {
        byte[] corrupted = (byte[])FullWireBytes(DigitalPoint, SignalValue.FromDigital(true)).Clone();
        Assert.Equal(0x01, corrupted[1]); // VSQ: one non-sequence object
        corrupted[1] = 0x02;              // claim two objects, payload still holds only one

        var parsed = new ASDU(AlParams, corrupted, 0, corrupted.Length);
        Assert.Equal(2, parsed.NumberOfElements);

        bool decoded = Iec104AsduMapper.TryDecode(parsed, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? sample);
        Assert.False(decoded);
        Assert.Null(sample);
    }

    [Fact]
    public void AsduWithZeroElements_IsRejectedWithoutThrowing()
    {
        // Type 30, VSQ=0 (no objects), COT=SPONTANEOUS, OA=0, CA=1.
        byte[] empty = [30, 0x00, 0x03, 0x00, 0x01, 0x00];
        var parsed = new ASDU(AlParams, empty, 0, empty.Length);

        Assert.Equal(TypeID.M_SP_TB_1, parsed.TypeId);
        Assert.Equal(0, parsed.NumberOfElements);

        bool decoded = Iec104AsduMapper.TryDecode(parsed, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? sample);
        Assert.False(decoded);
        Assert.Null(sample);
    }

    [Fact]
    public void TruncatedTimestamp_AfterMatchingIoa_IsRejectedWithoutThrowing()
    {
        // Type 30, VSQ=1, COT=SPONTANEOUS, OA=0, CA=1, IOA=1001, SIQ=0x01, then nothing (timestamp missing).
        byte[] digital = [30, 0x01, 0x03, 0x00, 0x01, 0x00, 0xE9, 0x03, 0x00, 0x01];
        var digitalAsdu = new ASDU(AlParams, digital, 0, digital.Length);
        Assert.False(Iec104AsduMapper.TryDecode(digitalAsdu, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? digitalSample));
        Assert.Null(digitalSample);

        // Type 36, VSQ=1, same header, IOA=1001, float 12.5 (00 00 48 41), then nothing (QDS + timestamp missing).
        byte[] analog = [36, 0x01, 0x03, 0x00, 0x01, 0x00, 0xE9, 0x03, 0x00, 0x00, 0x00, 0x48, 0x41];
        var analogAsdu = new ASDU(AlParams, analog, 0, analog.Length);
        Assert.False(Iec104AsduMapper.TryDecode(analogAsdu, AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? analogSample));
        Assert.Null(analogSample);
    }

    [Fact]
    public void GarbagePayload_IsRejectedWithoutThrowing()
    {
        // Type 30, VSQ=1, SPONTANEOUS, CA=1, payload = IOA 0xFFFFFF + junk.
        byte[] garbage = [30, 0x01, 0x03, 0x00, 0x01, 0x00, 0xFF, 0xFF, 0xFF, 0x7F, 0xDE, 0xAD];
        var parsed = new ASDU(AlParams, garbage, 0, garbage.Length);

        bool decoded = Iec104AsduMapper.TryDecode(parsed, DigitalPoint, RecvTs, isFirstSample: true, out SignalSample? sample);
        Assert.False(decoded);
        Assert.Null(sample);
    }

    // ---------- encode: mismatched value type ----------

    [Fact]
    public void CreateSampleAsdu_RejectsValueTypeThatDoesNotMatchThePoint()
    {
        Assert.ThrowsAny<ArgumentException>(() => Iec104AsduMapper.CreateSampleAsdu(
            AlParams, DigitalPoint, SignalValue.FromAnalog(1.5), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS));

        Assert.ThrowsAny<ArgumentException>(() => Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromDigital(true), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS));
    }

    [Fact]
    public void CreateSampleAsdu_RejectsAnalogValuesOutsideShortFloatRange()
    {
        // 1e39 is a finite double but overflows the IEC 104 short float (TypeID 36) to +Infinity on the wire.
        Assert.ThrowsAny<ArgumentException>(() => Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(1e39), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS));
        Assert.ThrowsAny<ArgumentException>(() => Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(-1e39), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS));
        Assert.ThrowsAny<ArgumentException>(() => Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(double.NaN), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS));
        Assert.ThrowsAny<ArgumentException>(() => Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(double.PositiveInfinity), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS));

        // Values at the edge of the short-float range are still accepted and round-trip through the wire format.
        ASDU atEdge = Iec104AsduMapper.CreateSampleAsdu(
            AlParams, AnalogPoint, SignalValue.FromAnalog(float.MaxValue), SignalQuality.Good, SourceTs, CauseOfTransmission.SPONTANEOUS);
        Assert.True(Iec104AsduMapper.TryDecode(Wire(atEdge), AnalogPoint, RecvTs, isFirstSample: true, out SignalSample? sample));
        Assert.Equal((double)float.MaxValue, sample!.Value.Analog);
    }
}
