using System.Globalization;
using Scada.Core;
using Scada.Protocol.Iec104.Tests.Support;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Protocol;

public class Iec104ClientDecoderTests
{
    private static readonly DateTimeOffset SourceTs = new(2026, 12, 26, 12, 0, 0, 100, TimeSpan.Zero);
    private static readonly DateTimeOffset RecvTs = new(2026, 12, 26, 12, 0, 0, 123, TimeSpan.Zero);

    private static readonly string[] RequiredLogFields =
    [
        "level", "event_name", "endpoint_id", "type_id", "cause_of_transmission", "test_flag",
        "negative_flag", "common_address", "ioa", "signal_id", "expected_kind", "actual_kind",
        "expected_type_ids", "actual_type_id", "reason",
    ];

    private static ClientSignalConfiguration Digital(int ioa, string? id = null, bool enabled = true, int ca = 1)
        => new(id ?? $"RTU-001.D.{ioa}", $"Digital {ioa}", ValueType.Digital, ca, ioa, [30], enabled);

    private static ClientSignalConfiguration Analog(int ioa, string? id = null, bool enabled = true, int ca = 1)
        => new(id ?? $"RTU-001.A.{ioa}", $"Analog {ioa}", ValueType.Analog, ca, ioa, [36], enabled);

    private static ClientEndpointConfiguration Endpoint(params ClientSignalConfiguration[] signals)
        => new("RTU-001", "127.0.0.1", 2404, signals);

    private static Iec104ClientDecoder Decoder(RecordingLog log, params ClientSignalConfiguration[] signals)
        => new(Endpoint(signals), log);

    private static byte[] Cp56(DateTimeOffset ts) => Cp56Time2aCodec.Encode(ts);

    private static byte[] Header(
        byte typeId,
        byte vsq,
        int cause,
        int ca = 1,
        bool test = false,
        bool negative = false,
        byte oa = 0)
    {
        byte cot = (byte)(cause & 0x3F);
        if (test) cot |= 0x80;
        if (negative) cot |= 0x40;
        return [typeId, vsq, cot, oa, (byte)(ca & 0xFF), (byte)((ca >> 8) & 0xFF)];
    }

    private static byte[] Ioa(int ioa) => [(byte)(ioa & 0xFF), (byte)((ioa >> 8) & 0xFF), (byte)((ioa >> 16) & 0xFF)];

    private static byte[] DigitalObject(int ioa, bool value, byte siqFlags = 0, DateTimeOffset? ts = null)
    {
        var bytes = new List<byte>();
        bytes.AddRange(Ioa(ioa));
        bytes.Add((byte)((value ? 0x01 : 0x00) | siqFlags));
        bytes.AddRange(Cp56(ts ?? SourceTs));
        return bytes.ToArray();
    }

    private static byte[] DigitalSequenceObject(bool value, byte siqFlags = 0, DateTimeOffset? ts = null)
    {
        var bytes = new List<byte> { (byte)((value ? 0x01 : 0x00) | siqFlags) };
        bytes.AddRange(Cp56(ts ?? SourceTs));
        return bytes.ToArray();
    }

    private static byte[] AnalogObject(int ioa, float value, byte qds = 0, DateTimeOffset? ts = null)
    {
        var bytes = new List<byte>();
        bytes.AddRange(Ioa(ioa));
        bytes.AddRange(BitConverter.GetBytes(value));
        bytes.Add(qds);
        bytes.AddRange(Cp56(ts ?? SourceTs));
        return bytes.ToArray();
    }

    private static byte[] AnalogSequenceObject(float value, byte qds = 0, DateTimeOffset? ts = null)
    {
        var bytes = new List<byte>();
        bytes.AddRange(BitConverter.GetBytes(value));
        bytes.Add(qds);
        bytes.AddRange(Cp56(ts ?? SourceTs));
        return bytes.ToArray();
    }

    private static byte[] Asdu(params byte[][] parts)
    {
        var bytes = new List<byte>();
        foreach (byte[] part in parts)
            bytes.AddRange(part);
        return bytes.ToArray();
    }

    private static byte[] Type100(int cause, int ca, int ioa, byte qoi = 20, bool test = false, bool negative = false)
        => Asdu(Header(100, 0x01, cause, ca, test, negative), Ioa(ioa), [qoi]);

    private static void AssertRequiredFields(LogEntry entry)
    {
        foreach (string key in RequiredLogFields)
        {
            Assert.True(entry.Fields.ContainsKey(key), $"Log '{entry.EventName}' is missing required field '{key}'.");
            Assert.NotNull(entry.Fields[key]);
        }
        Assert.Equal(entry.EventName, entry.Fields["event_name"]);
    }

    // ---------- happy paths + VSQ/SQ ----------

    [Fact]
    public void Type30_Sq0_MultiObject_DecodesEveryObject_AndMapsByCaAndIoa()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001), Digital(1002));
        DateTimeOffset ts1 = SourceTs;
        DateTimeOffset ts2 = SourceTs.AddSeconds(5);

        byte[] asdu = Asdu(
            Header(30, 0x02, 20),
            DigitalObject(1001, true, ts: ts1),
            DigitalObject(1002, false, ts: ts2));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.False(result.StructuralFailure);
        Assert.Equal(2, result.Samples.Count);
        Assert.Equal("RTU-001.D.1001", result.Samples[0].Signal.SignalId);
        Assert.Equal(new SignalId("RTU-001", "RTU-001.D.1001"), result.Samples[0].Sample.SignalId);
        Assert.True(result.Samples[0].Sample.Value.Digital);
        Assert.Equal(ts1, result.Samples[0].Sample.SourceTimestamp);
        Assert.Equal(SignalChangeReason.Initial, result.Samples[0].Sample.ChangeReason);

        Assert.Equal("RTU-001.D.1002", result.Samples[1].Signal.SignalId);
        Assert.False(result.Samples[1].Sample.Value.Digital);
        Assert.Equal(ts2, result.Samples[1].Sample.SourceTimestamp);
        Assert.Equal(SignalChangeReason.Interrogated, result.Samples[1].Sample.ChangeReason);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void Type36_Sq0_MultiObject_DecodesEveryAnalogObject()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Analog(2001), Analog(2002));

        byte[] asdu = Asdu(
            Header(36, 0x02, 3),
            AnalogObject(2001, 12.5f),
            AnalogObject(2002, -3.25f));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.Equal(2, result.Samples.Count);
        Assert.Equal(12.5, result.Samples[0].Sample.Value.Analog, 4);
        Assert.Equal(-3.25, result.Samples[1].Sample.Value.Analog, 4);
        Assert.All(result.Samples, u => Assert.Equal(SignalChangeReason.Spontaneous, u.Sample.ChangeReason));
        Assert.All(result.Samples, u => Assert.Equal(RecvTs, u.Sample.ReceiveTimestamp));
    }

    [Fact]
    public void Type30_Sq1_MultiObject_UsesSequentialIoaForEveryObject()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001), Digital(1002), Digital(1003));

        byte[] asdu = Asdu(
            Header(30, 0x83, 3),
            Ioa(1001),
            DigitalSequenceObject(true),
            DigitalSequenceObject(false),
            DigitalSequenceObject(true));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.False(result.StructuralFailure);
        Assert.Equal(3, result.Samples.Count);
        Assert.Equal([1001, 1002, 1003], result.Samples.Select(s => s.Signal.InformationObjectAddress));
        Assert.Equal([true, false, true], result.Samples.Select(s => s.Sample.Value.Digital));
    }

    [Fact]
    public void Type36_Sq1_MultiObject_UsesSequentialIoaForEveryObject()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Analog(2001), Analog(2002), Analog(2003));

        byte[] asdu = Asdu(
            Header(36, 0x83, 20),
            Ioa(2001),
            AnalogSequenceObject(1.5f),
            AnalogSequenceObject(2.5f),
            AnalogSequenceObject(3.5f));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.False(result.StructuralFailure);
        Assert.Equal(3, result.Samples.Count);
        Assert.Equal([2001, 2002, 2003], result.Samples.Select(s => s.Signal.InformationObjectAddress));
        Assert.Equal([1.5, 2.5, 3.5], result.Samples.Select(s => s.Sample.Value.Analog));
        Assert.Equal(SignalChangeReason.Initial, result.Samples[0].Sample.ChangeReason);
        Assert.Equal(SignalChangeReason.Interrogated, result.Samples[1].Sample.ChangeReason);
        Assert.Equal(SignalChangeReason.Interrogated, result.Samples[2].Sample.ChangeReason);
    }

    // ---------- mapping / classification ----------

    [Fact]
    public void UnmappedUnknownIoa_LogsUnmappedSignal_AndStillDeliversKnownObject()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        byte[] asdu = Asdu(
            Header(30, 0x02, 3),
            DigitalObject(1001, true),
            DigitalObject(9999, true));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.Single(result.Samples);
        Assert.Equal(1001, result.Samples[0].Signal.InformationObjectAddress);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("Warn", entry.Level);
        Assert.Equal("unmapped_signal", entry.EventName);
        Assert.Equal(9999, Convert.ToInt32(entry.Fields["ioa"], CultureInfo.InvariantCulture));
        Assert.Equal("unknown_endpoint_ca_ioa", entry.Fields["reason"]);
        Assert.Equal("RTU-001", entry.Fields["endpoint_id"]);
        AssertRequiredFields(entry);
    }

    [Fact]
    public void DisabledSignal_LogsUnmappedSignal_DisabledReason()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001, enabled: false));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 3), DigitalObject(1001, true)),
            RecvTs);

        Assert.Empty(result.Samples);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("unmapped_signal", entry.EventName);
        Assert.Equal("signal_disabled", entry.Fields["reason"]);
        Assert.Equal("RTU-001.D.1001", entry.Fields["signal_id"]);
        AssertRequiredFields(entry);
    }

    [Fact]
    public void TypeMismatch_KnownSignalWithIncompatibleType_LogsTypeMismatch()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(
            Asdu(Header(36, 0x01, 3), AnalogObject(1001, 5f)),
            RecvTs);

        Assert.Empty(result.Samples);
        Assert.False(result.StructuralFailure);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("type_mismatch", entry.EventName);
        Assert.Equal("RTU-001.D.1001", entry.Fields["signal_id"]);
        Assert.Equal("digital", entry.Fields["expected_kind"]);
        Assert.Equal("Analog", entry.Fields["actual_kind"]);
        Assert.Equal("30", entry.Fields["expected_type_ids"]);
        Assert.Equal(36, Convert.ToInt32(entry.Fields["actual_type_id"], CultureInfo.InvariantCulture));
        Assert.Equal("kind_mismatch", entry.Fields["reason"]);
        AssertRequiredFields(entry);
    }

    [Fact]
    public void UnsupportedType_LogsUnsupportedType_WithoutDecodeFailed()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(
            Asdu(Header(45, 0x01, 3), [0, 0, 0]),
            RecvTs);

        Assert.Empty(result.Samples);
        Assert.True(result.UnsupportedType);
        Assert.False(result.StructuralFailure);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("unsupported_type", entry.EventName);
        Assert.Equal(45, Convert.ToInt32(entry.Fields["type_id"], CultureInfo.InvariantCulture));
        Assert.Equal("n/a", entry.Fields["actual_kind"]);
        Assert.Equal("unsupported_type_id", entry.Fields["reason"]);
        AssertRequiredFields(entry);
    }

    [Theory]
    [InlineData(1, 30, 3)] // truncated header
    [InlineData(30, 0x00, 3)] // VSQ zero objects
    [InlineData(30, 0x02, 3)] // count says 2 objects, payload has 1
    [InlineData(36, 0x02, 3)] // analog count mismatch
    public void MalformedHeaderOrVsq_LogsDecodeFailed(byte typeId, byte vsq, int cause)
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001), Digital(1002), Analog(2001), Analog(2002));
        byte[] asdu = typeId == 1
            ? [1, 2, 3]
            : Asdu(Header(typeId, vsq, cause), typeId == 30 ? DigitalObject(1001, true) : AnalogObject(2001, 1f));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.True(result.StructuralFailure);
        Assert.Empty(result.Samples);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("decode_failed", entry.EventName);
        AssertRequiredFields(entry);
    }

    [Fact]
    public void TruncatedAndTrailingPayload_LogDecodeFailed()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        byte[] valid = Asdu(Header(30, 0x01, 3), DigitalObject(1001, true));
        byte[] truncated = valid[..^1];
        byte[] trailing = [.. valid, 0x00];

        var r1 = decoder.DecodeAsdu(truncated, RecvTs);
        var r2 = decoder.DecodeAsdu(trailing, RecvTs);

        Assert.True(r1.StructuralFailure);
        Assert.True(r2.StructuralFailure);
        Assert.Equal(2, log.Entries.Count);
        Assert.All(log.Entries, e => Assert.Equal("decode_failed", e.EventName));
    }

    [Fact]
    public void InvalidQualityReservedBits_LogsDecodeFailed()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001), Analog(2001));

        var r1 = decoder.DecodeAsdu(Asdu(Header(30, 0x01, 3), DigitalObject(1001, true, siqFlags: 0x02)), RecvTs);
        var r2 = decoder.DecodeAsdu(Asdu(Header(36, 0x01, 3), AnalogObject(2001, 1f, qds: 0x02)), RecvTs);

        Assert.True(r1.StructuralFailure);
        Assert.True(r2.StructuralFailure);
        Assert.All(log.Entries, e =>
        {
            Assert.Equal("decode_failed", e.EventName);
            Assert.Equal("invalid_quality_reserved_bits", e.Fields["reason"]);
        });
    }

    [Fact]
    public void InvalidTimestamp_LogsDecodeFailed()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        byte[] badTimestamp = Cp56(SourceTs);
        badTimestamp[5] = 13; // month 13
        byte[] asdu = Asdu(Header(30, 0x01, 3), Ioa(1001), [0x01], badTimestamp);

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.True(result.StructuralFailure);
        Assert.Equal("invalid_timestamp", log.Entries.Single().Fields["reason"]);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void InvalidAnalogFloat_LogsDecodeFailed(float value)
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Analog(2001));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(
            Asdu(Header(36, 0x01, 3), AnalogObject(2001, value)),
            RecvTs);

        Assert.True(result.StructuralFailure);
        Assert.Equal("decode_failed", log.Entries.Single().EventName);
        Assert.Equal("invalid_float", log.Entries.Single().Fields["reason"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(31)]
    public void UnexpectedCauseOfTransmission_LogsDecodeFailed(int cause)
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, cause), DigitalObject(1001, true)),
            RecvTs);

        Assert.True(result.StructuralFailure);
        Assert.Equal("unexpected_cause_of_transmission", log.Entries.Single().Fields["reason"]);
    }

    [Fact]
    public void SequenceOverflow_LogsDecodeFailed()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(0xFFFFFF));

        byte[] asdu = Asdu(
            Header(30, 0x82, 3),
            Ioa(0xFFFFFF),
            DigitalSequenceObject(true),
            DigitalSequenceObject(false));

        ClientAsduDecodeResult result = decoder.DecodeAsdu(asdu, RecvTs);

        Assert.True(result.StructuralFailure);
        Assert.Equal("sequence_ioa_overflow", log.Entries.Single().Fields["reason"]);
    }

    // ---------- quality / flags ----------

    [Fact]
    public void QualityDescriptors_AreMappedToSignalQuality()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001), Digital(1002), Analog(2001), Analog(2002));

        var d1 = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 3), DigitalObject(1001, true, siqFlags: 0xF0)),
            RecvTs).Samples.Single().Sample;
        var d2 = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 3), DigitalObject(1002, false, siqFlags: 0x40)),
            RecvTs).Samples.Single().Sample;
        var a1 = decoder.DecodeAsdu(
            Asdu(Header(36, 0x01, 3), AnalogObject(2001, 1f, qds: 0xF1)),
            RecvTs).Samples.Single().Sample;
        var a2 = decoder.DecodeAsdu(
            Asdu(Header(36, 0x01, 3), AnalogObject(2002, 1f, qds: 0x01)),
            RecvTs).Samples.Single().Sample;

        Assert.Equal(
            SignalQuality.Invalid | SignalQuality.NotTopical | SignalQuality.Substituted | SignalQuality.Blocked,
            d1.Quality);
        Assert.Equal(SignalQuality.NotTopical, d2.Quality);
        Assert.Equal(
            SignalQuality.Invalid | SignalQuality.NotTopical | SignalQuality.Substituted | SignalQuality.Blocked | SignalQuality.Overflow,
            a1.Quality);
        Assert.Equal(SignalQuality.Overflow, a2.Quality);
    }

    [Fact]
    public void TestFlagData_UpdatesOnlyTestSamples_LogsTestDataReceived_AndDoesNotConsumeInitialMarker()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        ClientAsduDecodeResult testResult = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 20, test: true), DigitalObject(1001, false)),
            RecvTs);

        Assert.Empty(testResult.Samples);
        Assert.Single(testResult.TestSamples);
        Assert.False(testResult.StructuralFailure);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("test_data_received", entry.EventName);
        Assert.Equal(true, entry.Fields["test_flag"]);
        Assert.Equal("test_flag_set", entry.Fields["reason"]);
        Assert.Equal("RTU-001.D.1001", entry.Fields["signal_id"]);
        AssertRequiredFields(entry);

        // The first operational GI sample after a test-flagged GI sample is still the Initial one.
        ClientAsduDecodeResult operational = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 20), DigitalObject(1001, true)),
            RecvTs);
        Assert.Equal(SignalChangeReason.Initial, operational.Samples.Single().Sample.ChangeReason);
        Assert.Equal(SignalChangeReason.Interrogated, testResult.TestSamples.Single().Sample.ChangeReason);
    }

    [Fact]
    public void TestFlagUnknownSignal_LogsTestDataReceived_NoSamples()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        var result = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 3, test: true), DigitalObject(9999, true)),
            RecvTs);

        Assert.Empty(result.Samples);
        Assert.Empty(result.TestSamples);
        Assert.Equal("test_data_received", log.Entries.Single().EventName);
        Assert.Equal("unmapped_test_signal", log.Entries.Single().Fields["reason"]);
    }

    [Fact]
    public void NegativeFlag_LogsProtocolNegativeResponse_AndReturnsNoSamples()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        var result = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 3, negative: true), DigitalObject(1001, true)),
            RecvTs);

        Assert.Empty(result.Samples);
        Assert.False(result.StructuralFailure);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("protocol_negative_response", entry.EventName);
        Assert.Equal(true, entry.Fields["negative_flag"]);
        Assert.Equal("negative_response", entry.Fields["reason"]);
        AssertRequiredFields(entry);
    }

    // ---------- Type 100 general interrogation ----------

    [Fact]
    public void Type100_ActivationConfirmationAndTermination_DecodeStatus()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));
        Assert.Equal(1, decoder.InterrogationCommonAddress);

        var confirmed = decoder.DecodeAsdu(Type100(7, 1, 0), RecvTs);
        var terminated = decoder.DecodeAsdu(Type100(10, 1, 0), RecvTs);
        Assert.Empty(log.Entries);
        var test = decoder.DecodeAsdu(Type100(7, 1, 0, test: true), RecvTs);

        Assert.Equal(GiResponseStatus.ActivationConfirmed, confirmed.GiStatus);
        Assert.Equal(GiResponseStatus.ActivationTerminated, terminated.GiStatus);
        Assert.Equal(GiResponseStatus.None, test.GiStatus);
        Assert.Equal("test_data_received", log.Entries.Single().EventName);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(10)]
    public void Type100_NegativeResponse_LogsProtocolNegativeResponse_AndFailsGi(int cause)
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        var result = decoder.DecodeAsdu(Type100(cause, 1, 0, negative: true), RecvTs);

        Assert.Equal(GiResponseStatus.Failed, result.GiStatus);
        Assert.NotNull(result.GiFailureReason);
        LogEntry entry = Assert.Single(log.Entries);
        Assert.Equal("protocol_negative_response", entry.EventName);
        AssertRequiredFields(entry);
    }

    [Fact]
    public void Type100_MalformedStructure_LogsDecodeFailed()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001));

        var wrongLength = decoder.DecodeAsdu(Asdu(Header(100, 0x01, 7), Ioa(0), [20, 0]), RecvTs);
        var wrongQoi = decoder.DecodeAsdu(Type100(7, 1, 0, qoi: 21), RecvTs);
        var wrongCa = decoder.DecodeAsdu(Type100(7, 2, 0), RecvTs);
        var wrongIoa = decoder.DecodeAsdu(Type100(7, 1, 5), RecvTs);
        var wrongVsq = decoder.DecodeAsdu(Type100(7, 1, 0)[..1].Concat(new byte[] { 0x81 }).Concat(Type100(7, 1, 0)[2..]).ToArray(), RecvTs);

        Assert.True(wrongLength.StructuralFailure);
        Assert.True(wrongQoi.StructuralFailure);
        Assert.True(wrongCa.StructuralFailure);
        Assert.True(wrongIoa.StructuralFailure);
        Assert.True(wrongVsq.StructuralFailure);
        Assert.Equal(5, log.Entries.Count);
        Assert.All(log.Entries, e => Assert.Equal("decode_failed", e.EventName));
    }

    [Fact]
    public void Decoder_InterrogationUsesFirstConfiguredSignalCommonAddress()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001, ca: 5), Digital(1002, ca: 8));

        Assert.Equal(5, decoder.InterrogationCommonAddress);
        var wrongCa = decoder.DecodeAsdu(
            Asdu(Header(30, 0x01, 3, ca: 8), DigitalObject(1002, true)),
            RecvTs);
        // Data ASDUs are mapped by (CA, IOA), so CA 8 maps to the CA-8 signal.
        Assert.Single(wrongCa.Samples);
        Assert.Equal("RTU-001.D.1002", wrongCa.Samples[0].Signal.SignalId);
    }

    [Fact]
    public void Resolve_ReportsFoundDisabledAndNotFound()
    {
        var log = new RecordingLog();
        var decoder = Decoder(log, Digital(1001), Digital(1002, enabled: false));

        Assert.Equal(ClientSignalLookupStatus.Found, decoder.Resolve(1, 1001).Status);
        Assert.Equal(ClientSignalLookupStatus.Disabled, decoder.Resolve(1, 1002).Status);
        Assert.Equal(ClientSignalLookupStatus.NotFound, decoder.Resolve(1, 9999).Status);
        Assert.Equal(ClientSignalLookupStatus.NotFound, decoder.Resolve(2, 1001).Status);
    }
}
