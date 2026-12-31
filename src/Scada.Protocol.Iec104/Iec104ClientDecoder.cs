using System.Globalization;
using Scada.Core;
using ValueType = Scada.Core.ValueType;

namespace Scada.Protocol.Iec104;

/// <summary>Outcome of decoding one TypeID 100 (C_IC_NA_1) response.</summary>
public enum GiResponseStatus
{
    None,
    ActivationConfirmed,
    ActivationTerminated,
    Failed,
}

/// <summary>One decoded operational or test signal value tied to its configured signal definition.</summary>
public sealed record DecodedClientUpdate(ClientSignalConfiguration Signal, SignalSample Sample);

/// <summary>Result of one strict ASDU decode. Never throws for malformed input.</summary>
public sealed record ClientAsduDecodeResult(
    IReadOnlyList<DecodedClientUpdate> Samples,
    IReadOnlyList<DecodedClientUpdate> TestSamples,
    GiResponseStatus GiStatus,
    string? GiFailureReason,
    bool StructuralFailure,
    bool UnsupportedType)
{
    public static ClientAsduDecodeResult Empty { get; } = new(
        Array.Empty<DecodedClientUpdate>(),
        Array.Empty<DecodedClientUpdate>(),
        GiResponseStatus.None,
        null,
        false,
        false);
}

/// <summary>
/// Strict IEC 60870-5-104 ASDU parser/decoder for the read-only multi-signal console client.
/// Validates TypeID, VSQ/SQ, object count, payload length, COT, common address, CP56Time2a, quality descriptor,
/// test and negative flags before mapping every information object by (endpoint, CA, IOA).
/// </summary>
public sealed class Iec104ClientDecoder
{
    private const int MaxInformationObjectAddress = 0xFF_FFFF;
    private const int TypeDigital = 30;
    private const int TypeAnalog = 36;
    private const int TypeInterrogation = 100;
    private const int GiQualifier = 20;

    private readonly ClientEndpointConfiguration _endpoint;
    private readonly IPhase0Log _log;
    private readonly Dictionary<(int CommonAddress, int Ioa), ClientSignalConfiguration> _signals = new();
    private readonly int _interrogationCommonAddress;

    private bool _firstGiSampleDelivered;

    public Iec104ClientDecoder(ClientEndpointConfiguration endpoint, IPhase0Log log)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        if (endpoint.Signals is null || endpoint.Signals.Count == 0)
            throw new ArgumentException("Endpoint must contain at least one signal.", nameof(endpoint));

        foreach (ClientSignalConfiguration signal in endpoint.Signals)
        {
            if (signal is null)
                throw new ArgumentException("Endpoint signals must not contain null.", nameof(endpoint));
            _signals[(signal.CommonAddress, signal.InformationObjectAddress)] = signal;
        }

        _interrogationCommonAddress = endpoint.Signals[0].CommonAddress;
    }

    /// <summary>Common address used for the single general interrogation request of this endpoint.</summary>
    public int InterrogationCommonAddress => _interrogationCommonAddress;

    public string EndpointId => _endpoint.EndpointId;

    /// <summary>Resets the "first GI sample is Initial" marker (per connection attempt).</summary>
    public void ResetSessionState() => _firstGiSampleDelivered = false;

    public ClientSignalLookupResult Resolve(int commonAddress, int ioa)
    {
        if (!_signals.TryGetValue((commonAddress, ioa), out ClientSignalConfiguration? signal))
            return new ClientSignalLookupResult(ClientSignalLookupStatus.NotFound, null);
        return signal.Enabled
            ? new ClientSignalLookupResult(ClientSignalLookupStatus.Found, signal)
            : new ClientSignalLookupResult(ClientSignalLookupStatus.Disabled, signal);
    }

    public ClientAsduDecodeResult DecodeAsdu(ReadOnlySpan<byte> asdu, DateTimeOffset receiveTimestamp)
    {
        try
        {
            return DecodeCore(asdu, receiveTimestamp);
        }
        catch (Exception ex)
        {
            // The strict parser never lets malformed input escape; any unexpected failure is still contained.
            LogIssue("decode_failed", new Header(0, 0, 0, 0, false, false), 0, null, "decoder_exception", ex.GetType().Name);
            return new ClientAsduDecodeResult(
                Array.Empty<DecodedClientUpdate>(),
                Array.Empty<DecodedClientUpdate>(),
                GiResponseStatus.None,
                null,
                StructuralFailure: true,
                UnsupportedType: false);
        }
    }

    private ClientAsduDecodeResult DecodeCore(ReadOnlySpan<byte> asdu, DateTimeOffset receiveTimestamp)
    {
        if (asdu.Length < 6)
        {
            Header partial = asdu.Length > 0
                ? new Header(
                    asdu[0],
                    asdu.Length > 1 ? asdu[1] : (byte)0,
                    asdu.Length > 2 ? asdu[2] : (byte)0,
                    asdu.Length >= 6 ? ReadUInt16(asdu, 4) : 0,
                    asdu.Length > 2 && (asdu[2] & 0x80) != 0,
                    asdu.Length > 2 && (asdu[2] & 0x40) != 0)
                : new Header(0, 0, 0, 0, false, false);
            LogIssue("decode_failed", partial, 0, null, "truncated_asdu_header", null);
            return Fail();
        }

        byte typeId = asdu[0];
        byte vsq = asdu[1];
        byte cotByte = asdu[2];
        int cause = cotByte & 0x3F;
        bool isTest = (cotByte & 0x80) != 0;
        bool isNegative = (cotByte & 0x40) != 0;
        int commonAddress = ReadUInt16(asdu, 4);
        var header = new Header(typeId, vsq, cotByte, commonAddress, isTest, isNegative);

        if (typeId is not (TypeDigital or TypeAnalog or TypeInterrogation))
        {
            LogIssue("unsupported_type", header, 0, null, "unsupported_type_id", null);
            return new ClientAsduDecodeResult(
                Array.Empty<DecodedClientUpdate>(),
                Array.Empty<DecodedClientUpdate>(),
                GiResponseStatus.None,
                null,
                StructuralFailure: false,
                UnsupportedType: true);
        }

        bool isSequence = (vsq & 0x80) != 0;
        int objectCount = vsq & 0x7F;
        if (objectCount == 0)
        {
            LogIssue("decode_failed", header, 0, null, "invalid_vsq_zero_objects", null);
            return Fail();
        }

        if (typeId == TypeInterrogation)
        {
            if (isSequence || objectCount != 1)
            {
                LogIssue("decode_failed", header, 0, null, "invalid_vsq_for_type_100", null);
                return Fail();
            }

            if (asdu.Length != 10)
            {
                LogIssue("decode_failed", header, 0, null, $"payload_length_mismatch:expected=10,actual={asdu.Length}", null);
                return Fail();
            }

            if (cause is not (6 or 7 or 10))
            {
                LogIssue("decode_failed", header, 0, null, "unexpected_cause_of_transmission", null);
                return Fail();
            }

            int commandIoa = ReadIoa(asdu.Slice(6, 3));
            if (commandIoa != 0)
            {
                LogIssue("decode_failed", header, commandIoa, null, "invalid_interrogation_ioa", null);
                return Fail();
            }

            if (commonAddress != _interrogationCommonAddress)
            {
                LogIssue("decode_failed", header, 0, null, "unexpected_common_address", null);
                return Fail();
            }

            byte qoi = asdu[9];
            if (qoi != GiQualifier)
            {
                LogIssue("decode_failed", header, 0, null, "invalid_interrogation_qoi", null);
                return Fail();
            }

            if (isNegative)
            {
                string reason = cause == 7
                    ? "negative_activation_confirmation"
                    : cause == 10
                        ? "negative_activation_termination"
                        : "negative_response";
                LogIssue("protocol_negative_response", header, 0, null, reason, null);
                return new ClientAsduDecodeResult(
                    Array.Empty<DecodedClientUpdate>(),
                    Array.Empty<DecodedClientUpdate>(),
                    GiResponseStatus.Failed,
                    reason,
                    StructuralFailure: false,
                    UnsupportedType: false);
            }

            if (isTest)
            {
                LogIssue("test_data_received", header, 0, null, "test_flag_set", null);
                return ClientAsduDecodeResult.Empty;
            }

            GiResponseStatus status = cause switch
            {
                7 => GiResponseStatus.ActivationConfirmed,
                10 => GiResponseStatus.ActivationTerminated,
                _ => GiResponseStatus.None,
            };
            return ClientAsduDecodeResult.Empty with { GiStatus = status };
        }

        if (cause is not (1 or 2 or 3 or 20))
        {
            LogIssue("decode_failed", header, 0, null, "unexpected_cause_of_transmission", null);
            return Fail();
        }

        var objects = new List<DecodedObject>(objectCount);
        if (typeId == TypeDigital)
        {
            if (!TryParseDigitalObjects(asdu, header, isSequence, objectCount, objects, out string? reason))
            {
                LogIssue("decode_failed", header, objects.Count > 0 ? objects[0].Ioa : 0, null, reason!, null);
                return Fail();
            }
        }
        else
        {
            if (!TryParseAnalogObjects(asdu, header, isSequence, objectCount, objects, out string? reason))
            {
                LogIssue("decode_failed", header, objects.Count > 0 ? objects[0].Ioa : 0, null, reason!, null);
                return Fail();
            }
        }

        if (isNegative)
        {
            LogIssue(
                "protocol_negative_response",
                header,
                objects.Count > 0 ? objects[0].Ioa : 0,
                null,
                "negative_response",
                null);
            return new ClientAsduDecodeResult(
                Array.Empty<DecodedClientUpdate>(),
                Array.Empty<DecodedClientUpdate>(),
                GiResponseStatus.None,
                null,
                StructuralFailure: false,
                UnsupportedType: false);
        }

        var samples = new List<DecodedClientUpdate>();
        var testSamples = new List<DecodedClientUpdate>();

        foreach (DecodedObject decodedObject in objects)
        {
            ClientSignalLookupResult lookup = Resolve(commonAddress, decodedObject.Ioa);
            ClientSignalConfiguration? signal = lookup.Signal;
            string actualKind = typeId == TypeDigital ? "Digital" : "Analog";
            string reason = lookup.Status switch
            {
                ClientSignalLookupStatus.NotFound => "unknown_endpoint_ca_ioa",
                ClientSignalLookupStatus.Disabled => "signal_disabled",
                _ => "type_not_accepted",
            };

            if (isTest)
            {
                bool mappable = lookup.Status == ClientSignalLookupStatus.Found &&
                                signal!.AcceptedTypeIds.Contains(typeId);
                if (mappable)
                {
                    SignalSample testSample = BuildSample(signal!, decodedObject, typeId, cause, receiveTimestamp, forTest: true);
                    testSamples.Add(new DecodedClientUpdate(signal!, testSample));
                    LogIssue("test_data_received", header, decodedObject.Ioa, signal, "test_flag_set", null);
                }
                else
                {
                    string testReason = lookup.Status switch
                    {
                        ClientSignalLookupStatus.NotFound => "unmapped_test_signal",
                        ClientSignalLookupStatus.Disabled => "disabled_test_signal",
                        _ => "type_mismatch_test_signal",
                    };
                    LogIssue("test_data_received", header, decodedObject.Ioa, signal, testReason, null);
                }

                continue;
            }

            if (lookup.Status != ClientSignalLookupStatus.Found)
            {
                LogIssue("unmapped_signal", header, decodedObject.Ioa, signal, reason, null);
                continue;
            }

            if (!signal!.AcceptedTypeIds.Contains(typeId))
            {
                string mismatchReason = !KindMatchesTypeId(signal.ExpectedKind, typeId) ? "kind_mismatch" : "type_not_accepted";
                LogIssue("type_mismatch", header, decodedObject.Ioa, signal, mismatchReason, null);
                continue;
            }

            SignalSample operationalSample = BuildSample(signal, decodedObject, typeId, cause, receiveTimestamp, forTest: false);
            samples.Add(new DecodedClientUpdate(signal, operationalSample));
        }

        return new ClientAsduDecodeResult(
            samples,
            testSamples,
            GiResponseStatus.None,
            null,
            StructuralFailure: false,
            UnsupportedType: false);
    }

    private bool TryParseDigitalObjects(
        ReadOnlySpan<byte> asdu,
        Header header,
        bool isSequence,
        int objectCount,
        List<DecodedObject> objects,
        out string? reason)
    {
        reason = null;
        int expectedLength = isSequence ? 9 + (objectCount * 8) : 6 + (objectCount * 11);
        if (asdu.Length != expectedLength)
        {
            reason = string.Create(
                CultureInfo.InvariantCulture,
                $"payload_length_mismatch:expected={expectedLength},actual={asdu.Length}");
            return false;
        }

        int offset = 6;
        int baseIoa = isSequence ? ReadIoa(asdu.Slice(offset, 3)) : 0;
        if (isSequence)
            offset += 3;

        for (int index = 0; index < objectCount; index++)
        {
            int ioa;
            if (isSequence)
            {
                long candidate = (long)baseIoa + index;
                if (candidate > MaxInformationObjectAddress)
                {
                    reason = "sequence_ioa_overflow";
                    return false;
                }

                ioa = (int)candidate;
            }
            else
            {
                ioa = ReadIoa(asdu.Slice(offset, 3));
                offset += 3;
            }

            byte siq = asdu[offset];
            offset++;
            ReadOnlySpan<byte> timestamp = asdu.Slice(offset, 7);
            offset += 7;

            if ((siq & 0x0E) != 0)
            {
                reason = "invalid_quality_reserved_bits";
                return false;
            }

            if (!TryDecodeTimestamp(timestamp, out DateTimeOffset sourceTimestamp))
            {
                reason = "invalid_timestamp";
                return false;
            }

            SignalQuality quality = MapSiq(siq & 0xF0);
            objects.Add(new DecodedObject(ioa, SignalValue.FromDigital((siq & 0x01) != 0), quality, sourceTimestamp));
        }

        _ = header;
        return true;
    }

    private bool TryParseAnalogObjects(
        ReadOnlySpan<byte> asdu,
        Header header,
        bool isSequence,
        int objectCount,
        List<DecodedObject> objects,
        out string? reason)
    {
        reason = null;
        int expectedLength = isSequence ? 9 + (objectCount * 12) : 6 + (objectCount * 15);
        if (asdu.Length != expectedLength)
        {
            reason = string.Create(
                CultureInfo.InvariantCulture,
                $"payload_length_mismatch:expected={expectedLength},actual={asdu.Length}");
            return false;
        }

        int offset = 6;
        int baseIoa = isSequence ? ReadIoa(asdu.Slice(offset, 3)) : 0;
        if (isSequence)
            offset += 3;

        for (int index = 0; index < objectCount; index++)
        {
            int ioa;
            if (isSequence)
            {
                long candidate = (long)baseIoa + index;
                if (candidate > MaxInformationObjectAddress)
                {
                    reason = "sequence_ioa_overflow";
                    return false;
                }

                ioa = (int)candidate;
            }
            else
            {
                ioa = ReadIoa(asdu.Slice(offset, 3));
                offset += 3;
            }

            float value = BitConverter.Int32BitsToSingle(ReadInt32(asdu, offset));
            offset += 4;
            byte qds = asdu[offset];
            offset++;
            ReadOnlySpan<byte> timestamp = asdu.Slice(offset, 7);
            offset += 7;

            if ((qds & 0x0E) != 0)
            {
                reason = "invalid_quality_reserved_bits";
                return false;
            }

            if (!float.IsFinite(value))
            {
                reason = "invalid_float";
                return false;
            }

            if (!TryDecodeTimestamp(timestamp, out DateTimeOffset sourceTimestamp))
            {
                reason = "invalid_timestamp";
                return false;
            }

            SignalQuality quality = MapQds(qds);
            objects.Add(new DecodedObject(ioa, SignalValue.FromAnalog(value), quality, sourceTimestamp));
        }

        _ = header;
        return true;
    }

    private SignalSample BuildSample(
        ClientSignalConfiguration signal,
        DecodedObject decodedObject,
        int typeId,
        int cause,
        DateTimeOffset receiveTimestamp,
        bool forTest)
    {
        SignalChangeReason reason = cause switch
        {
            3 => SignalChangeReason.Spontaneous,
            1 => SignalChangeReason.Periodic,
            20 => forTest ? SignalChangeReason.Interrogated : ConsumeGiReason(),
            _ => SignalChangeReason.Unknown,
        };

        _ = typeId;
        var signalId = new SignalId(_endpoint.EndpointId, signal.SignalId);
        return new SignalSample(
            signalId,
            decodedObject.Value,
            decodedObject.Quality,
            decodedObject.SourceTimestamp,
            receiveTimestamp,
            CommunicationState.Connected,
            reason);
    }

    private SignalChangeReason ConsumeGiReason()
    {
        if (!_firstGiSampleDelivered)
        {
            _firstGiSampleDelivered = true;
            return SignalChangeReason.Initial;
        }

        return SignalChangeReason.Interrogated;
    }

    private static bool KindMatchesTypeId(ValueType kind, int typeId)
        => (typeId == TypeDigital && kind == ValueType.Digital) ||
           (typeId == TypeAnalog && kind == ValueType.Analog);

    private static SignalQuality MapSiq(int upperNibble)
    {
        SignalQuality quality = SignalQuality.Good;
        if ((upperNibble & 0x80) != 0) quality |= SignalQuality.Invalid;
        if ((upperNibble & 0x40) != 0) quality |= SignalQuality.NotTopical;
        if ((upperNibble & 0x20) != 0) quality |= SignalQuality.Substituted;
        if ((upperNibble & 0x10) != 0) quality |= SignalQuality.Blocked;
        return quality;
    }

    private static SignalQuality MapQds(byte qds)
    {
        SignalQuality quality = SignalQuality.Good;
        if ((qds & 0x01) != 0) quality |= SignalQuality.Overflow;
        if ((qds & 0x10) != 0) quality |= SignalQuality.Blocked;
        if ((qds & 0x20) != 0) quality |= SignalQuality.Substituted;
        if ((qds & 0x40) != 0) quality |= SignalQuality.NotTopical;
        if ((qds & 0x80) != 0) quality |= SignalQuality.Invalid;
        return quality;
    }

    private static bool TryDecodeTimestamp(ReadOnlySpan<byte> encoded, out DateTimeOffset result)
    {
        result = default;
        if (encoded.Length < 7)
            return false;

        int millisecondsOfMinute = encoded[0] | (encoded[1] << 8);
        if (millisecondsOfMinute is < 0 or > 59_999)
            return false;

        // Reject the IV/reserved bits in the minute octet, SU/reserved bits in the hour octet and
        // reserved bits in the month/year octets. Phase 0 interprets CP56Time2a as UTC.
        if ((encoded[2] & 0xC0) != 0)
            return false;
        if ((encoded[3] & 0xC0) != 0)
            return false;
        if ((encoded[5] & 0xF0) != 0)
            return false;
        if ((encoded[6] & 0x80) != 0)
            return false;

        int second = millisecondsOfMinute / 1000;
        int millisecond = millisecondsOfMinute % 1000;
        int minute = encoded[2] & 0x3F;
        int hour = encoded[3] & 0x1F;
        int day = encoded[4] & 0x1F;
        int month = encoded[5] & 0x0F;
        int year = 2000 + (encoded[6] & 0x7F);

        if (minute > 59 || hour > 23 || month is < 1 or > 12 || day < 1 || day > 31)
            return false;

        try
        {
            var utc = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Utc);
            result = new DateTimeOffset(utc, TimeSpan.Zero);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private void LogIssue(
        string eventName,
        Header header,
        int ioa,
        ClientSignalConfiguration? signal,
        string reason,
        string? extraDetail)
    {
        string expectedKinds = signal?.ExpectedKindText ?? "n/a";
        string expectedTypeIds = signal is null
            ? "n/a"
            : string.Join(",", signal.AcceptedTypeIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        string actualKind = header.TypeId switch
        {
            TypeDigital => "Digital",
            TypeAnalog => "Analog",
            TypeInterrogation => "Interrogation",
            _ => "n/a",
        };

        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["level"] = "warn",
            ["event_name"] = eventName,
            ["endpoint_id"] = _endpoint.EndpointId,
            ["type_id"] = header.TypeId,
            ["cause_of_transmission"] = CauseName(header.Cause),
            ["test_flag"] = header.IsTest,
            ["negative_flag"] = header.IsNegative,
            ["common_address"] = header.CommonAddress,
            ["ioa"] = ioa,
            ["signal_id"] = signal?.SignalId ?? "n/a",
            ["expected_kind"] = expectedKinds,
            ["actual_kind"] = actualKind,
            ["expected_type_ids"] = expectedTypeIds,
            ["actual_type_id"] = header.TypeId,
            ["reason"] = reason,
            // Friendly aliases for operators used to the original client logs.
            ["cot"] = CauseName(header.Cause),
            ["ca"] = header.CommonAddress,
            ["is_test"] = header.IsTest,
            ["is_negative"] = header.IsNegative,
        };
        if (extraDetail is not null)
            fields["detail"] = extraDetail;

        _log.Warn(eventName, fields);
    }

    private static string CauseName(int cause) => cause switch
    {
        1 => "PERIODIC",
        2 => "BACKGROUND_SCAN",
        3 => "SPONTANEOUS",
        6 => "ACTIVATION",
        7 => "ACTIVATION_CON",
        10 => "ACTIVATION_TERMINATION",
        20 => "INTERROGATED_BY_STATION",
        _ => cause.ToString(CultureInfo.InvariantCulture),
    };

    private static int ReadUInt16(ReadOnlySpan<byte> data, int offset)
        => data[offset] | (data[offset + 1] << 8);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset)
        => data[offset] |
           (data[offset + 1] << 8) |
           (data[offset + 2] << 16) |
           (data[offset + 3] << 24);

    private static int ReadIoa(ReadOnlySpan<byte> data)
        => data[0] | (data[1] << 8) | (data[2] << 16);

    private ClientAsduDecodeResult Fail()
        => new(
            Array.Empty<DecodedClientUpdate>(),
            Array.Empty<DecodedClientUpdate>(),
            GiResponseStatus.None,
            null,
            StructuralFailure: true,
            UnsupportedType: false);

    private readonly record struct Header(
        byte TypeId,
        byte Vsq,
        byte CotByte,
        int CommonAddress,
        bool IsTest,
        bool IsNegative)
    {
        public int Cause => CotByte & 0x3F;
    }

    private sealed record DecodedObject(
        int Ioa,
        SignalValue Value,
        SignalQuality Quality,
        DateTimeOffset SourceTimestamp);
}
