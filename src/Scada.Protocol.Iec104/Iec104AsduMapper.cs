using lib60870;
using lib60870.CS101;
using Scada.Core;
using ValueType = Scada.Core.ValueType;

namespace Scada.Protocol.Iec104;

/// <summary>
/// Isolated IEC 60870-5-104 ASDU mapper for the phase-0 point types:
/// TypeID 30 (M_SP_TB_1, single point with CP56Time2a) and TypeID 36 (M_ME_TF_1, short float with CP56Time2a).
/// Decoding never throws for malformed input; it returns false and leaves <c>sample</c> null.
/// </summary>
public static class Iec104AsduMapper
{
    private const int MaxInformationObjectAddress = 0xFF_FFFF;

    /// <summary>Attempts to decode one configured point out of a received ASDU.</summary>
    public static bool TryDecode(
        ASDU asdu,
        PointConfiguration point,
        DateTimeOffset receiveTimestamp,
        bool isFirstSample,
        out SignalSample? sample)
    {
        sample = null;

        if (asdu is null || point is null)
            return false;

        try
        {
            if (asdu.IsTest || asdu.IsNegative)
                return false;

            if (asdu.TypeId != ExpectedTypeId(point))
                return false;

            if (asdu.Ca != point.CommonAddress)
                return false;

            int count = asdu.NumberOfElements;
            if (count <= 0)
                return false;

            // lib60870 2.3.0 decodes ASDU payloads leniently and does not check that the payload length
            // matches the element count claimed by VSQ. Walk every claimed element before trusting any
            // of them: a missing/truncated element either parses as null or throws inside the library
            // (caught below), so the whole frame is rejected instead of accepting a premature match.
            InformationObject? match = null;
            for (int index = 0; index < count; index++)
            {
                InformationObject? informationObject = asdu.GetElement(index);
                if (informationObject is null)
                    return false;

                if (match is null && informationObject.ObjectAddress == point.InformationObjectAddress)
                    match = informationObject;
            }

            if (match is null)
                return false;

            if (!TryDecodeValue(point, match, out SignalValue value, out SignalQuality quality, out DateTimeOffset sourceTimestamp))
                return false;

            sample = new SignalSample(
                point.SignalId,
                value,
                quality,
                sourceTimestamp,
                receiveTimestamp,
                CommunicationState.Connected,
                MapChangeReason(asdu.Cot, isFirstSample));
            return true;
        }
        catch (Exception)
        {
            // Malformed/truncated payloads can surface as any parsing/index exception from the library; never escape.
            sample = null;
            return false;
        }
    }

    /// <summary>Builds a one-object sample ASDU for the configured point (TypeID 30 or 36).</summary>
    public static ASDU CreateSampleAsdu(
        ApplicationLayerParameters alParams,
        PointConfiguration point,
        SignalValue value,
        SignalQuality quality,
        DateTimeOffset sourceTimestamp,
        CauseOfTransmission cot,
        byte originatorAddress = 0)
    {
        ArgumentNullException.ThrowIfNull(alParams);
        ArgumentNullException.ThrowIfNull(point);

        InformationObject informationObject = CreateInformationObject(point, value, quality, sourceTimestamp);
        var asdu = new ASDU(alParams, cot, isTest: false, isNegative: false, originatorAddress, point.CommonAddress, isSequence: false);
        if (!asdu.AddInformationObject(informationObject))
            throw new InvalidOperationException("The IEC 104 library refused to add the information object to the ASDU.");

        return asdu;
    }

    /// <summary>
    /// Builds one ASDU holding as many objects from <paramref name="items"/> starting at <paramref name="startIndex"/>
    /// as fit into the ASDU payload (all items must share the same common address and TypeID).
    /// Spontaneous single-object ASDUs and chunked general-interrogation ASDUs both go through this helper.
    /// </summary>
    public static ASDU CreateStationAsdu(
        ApplicationLayerParameters alParams,
        int commonAddress,
        IReadOnlyList<StationSignalValue> items,
        int startIndex,
        CauseOfTransmission cot,
        out int objectsAdded)
    {
        ArgumentNullException.ThrowIfNull(alParams);
        ArgumentNullException.ThrowIfNull(items);
        objectsAdded = 0;

        if (startIndex < 0 || startIndex >= items.Count)
            throw new ArgumentOutOfRangeException(nameof(startIndex), startIndex, "Start index must refer to an item in the list.");
        if (commonAddress is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(commonAddress), commonAddress, "Common address must be between 1 and 65535.");

        int expectedTypeId = (items[startIndex] ?? throw new ArgumentException("Station signal item must not be null.", nameof(items))).Point.TypeId;
        var asdu = new ASDU(alParams, cot, isTest: false, isNegative: false, oa: 0, commonAddress, isSequence: false);
        for (int index = startIndex; index < items.Count; index++)
        {
            StationSignalValue item = items[index] ?? throw new ArgumentException("Station signal item must not be null.", nameof(items));
            if (item.Point.CommonAddress != commonAddress)
                throw new ArgumentException("All station signal items in one ASDU must share the same common address.", nameof(items));
            if (item.Point.TypeId != expectedTypeId)
                throw new ArgumentException("All station signal items in one ASDU must share the same TypeID.", nameof(items));

            InformationObject informationObject = CreateInformationObject(item.Point, item.Value, item.Quality, item.SourceTimestamp);
            if (!asdu.AddInformationObject(informationObject))
            {
                if (objectsAdded == 0)
                    throw new InvalidOperationException("The IEC 104 library refused to add even one information object to a fresh ASDU.");
                break;
            }

            objectsAdded++;
        }

        return asdu;
    }

    private static InformationObject CreateInformationObject(
        PointConfiguration point,
        SignalValue value,
        SignalQuality quality,
        DateTimeOffset sourceTimestamp)
    {
        ArgumentNullException.ThrowIfNull(point);

        TypeID expectedType = ExpectedTypeId(point);
        if (expectedType == (TypeID)(-1))
            throw new ArgumentException("Point must be TypeId 30/Digital or TypeId 36/Analog.", nameof(point));

        if (value.Type != point.ValueType)
        {
            throw new ArgumentException(
                $"Value type '{value.Type}' does not match point type '{point.ValueType}'.",
                nameof(value));
        }

        if (point.CommonAddress is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(point), point.CommonAddress, "Common address must be between 0 and 65535.");

        if (point.InformationObjectAddress is < 0 or > MaxInformationObjectAddress)
            throw new ArgumentOutOfRangeException(nameof(point), point.InformationObjectAddress, "Information object address is out of range.");

        QualityDescriptor descriptor = ToQualityDescriptor(quality);
        CP56Time2a timestamp = EncodeTimestamp(sourceTimestamp);

        if (expectedType == TypeID.M_SP_TB_1)
            return new SinglePointWithCP56Time2a(point.InformationObjectAddress, value.Digital, descriptor, timestamp);

        // IEC 104 TypeID 36 carries a 32-bit short float; a finite double outside the float range would be
        // encoded as +/-Infinity and rejected by the decoder on the other side, silently losing the signal.
        if (!double.IsFinite(value.Analog) || !float.IsFinite((float)value.Analog))
            throw new ArgumentException("Analog value must be a finite number representable as an IEC 104 short float.", nameof(value));

        return new MeasuredValueShortWithCP56Time2a(point.InformationObjectAddress, (float)value.Analog, descriptor, timestamp);
    }

    /// <summary>Maps IEC 104 quality descriptor bits onto <see cref="SignalQuality"/>.</summary>
    public static SignalQuality MapQuality(QualityDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        SignalQuality quality = SignalQuality.Good;
        if (descriptor.Invalid) quality |= SignalQuality.Invalid;
        if (descriptor.NonTopical) quality |= SignalQuality.NotTopical;
        if (descriptor.Substituted) quality |= SignalQuality.Substituted;
        if (descriptor.Blocked) quality |= SignalQuality.Blocked;
        if (descriptor.Overflow) quality |= SignalQuality.Overflow;
        return quality;
    }

    /// <summary>Maps <see cref="SignalQuality"/> onto an IEC 104 quality descriptor.</summary>
    public static QualityDescriptor ToQualityDescriptor(SignalQuality quality)
    {
        return new QualityDescriptor(0)
        {
            Invalid = quality.HasFlag(SignalQuality.Invalid),
            NonTopical = quality.HasFlag(SignalQuality.NotTopical),
            Substituted = quality.HasFlag(SignalQuality.Substituted),
            Blocked = quality.HasFlag(SignalQuality.Blocked),
            Overflow = quality.HasFlag(SignalQuality.Overflow),
        };
    }

    private static TypeID ExpectedTypeId(PointConfiguration point)
    {
        if (point.TypeId == PointCatalog.DigitalTypeId && point.ValueType == ValueType.Digital)
            return TypeID.M_SP_TB_1;

        if (point.TypeId == PointCatalog.AnalogTypeId && point.ValueType == ValueType.Analog)
            return TypeID.M_ME_TF_1;

        // Unsupported point configuration: return an impossible value so the TypeId check rejects every ASDU.
        return (TypeID)(-1);
    }

    private static bool TryDecodeValue(
        PointConfiguration point,
        InformationObject informationObject,
        out SignalValue value,
        out SignalQuality quality,
        out DateTimeOffset sourceTimestamp)
    {
        value = default;
        quality = SignalQuality.Good;
        sourceTimestamp = default;

        if (point.ValueType == ValueType.Digital)
        {
            if (informationObject is not SinglePointWithCP56Time2a digital)
                return false;

            CP56Time2a? cp56 = digital.Timestamp;
            if (cp56 is null || !TryDecodeTimestamp(cp56, out sourceTimestamp))
                return false;

            value = SignalValue.FromDigital(digital.Value);
            quality = MapQuality(digital.Quality);
            return true;
        }

        if (point.ValueType == ValueType.Analog)
        {
            if (informationObject is not MeasuredValueShortWithCP56Time2a analog)
                return false;

            CP56Time2a? cp56 = analog.Timestamp;
            if (cp56 is null || !TryDecodeTimestamp(cp56, out sourceTimestamp))
                return false;

            float analogValue = analog.Value;
            if (float.IsNaN(analogValue) || float.IsInfinity(analogValue))
                return false;

            value = SignalValue.FromAnalog(analogValue);
            quality = MapQuality(analog.Quality);
            return true;
        }

        return false;
    }

    private static SignalChangeReason MapChangeReason(CauseOfTransmission cot, bool isFirstSample)
    {
        return cot switch
        {
            CauseOfTransmission.INTERROGATED_BY_STATION => isFirstSample ? SignalChangeReason.Initial : SignalChangeReason.Interrogated,
            CauseOfTransmission.SPONTANEOUS => SignalChangeReason.Spontaneous,
            CauseOfTransmission.PERIODIC => SignalChangeReason.Periodic,
            _ => SignalChangeReason.Unknown,
        };
    }

    // CP56Time2a is interpreted as UTC milliseconds (phase-0 convention): no local-time conversion, IV bit rejected.
    private static CP56Time2a EncodeTimestamp(DateTimeOffset sourceTimestamp)
    {
        DateTime utc = sourceTimestamp.ToUniversalTime().UtcDateTime;
        if (utc.Year is < 2000 or > 2127)
            throw new ArgumentOutOfRangeException(nameof(sourceTimestamp), sourceTimestamp, "CP56Time2a supports years 2000..2127.");

        int millisecondsOfMinute = (utc.Second * 1000) + utc.Millisecond;
        int dayOfWeek = utc.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)utc.DayOfWeek; // IEC: 1=Monday .. 7=Sunday

        byte[] encoded =
        [
            (byte)(millisecondsOfMinute & 0xFF),
            (byte)((millisecondsOfMinute >> 8) & 0xFF),
            (byte)(utc.Minute & 0x3F),
            (byte)(utc.Hour & 0x1F),
            (byte)(((dayOfWeek & 0x07) << 5) | (utc.Day & 0x1F)),
            (byte)(utc.Month & 0x0F),
            (byte)(utc.Year % 100),
        ];

        return new CP56Time2a(encoded, 0);
    }

    private static bool TryDecodeTimestamp(CP56Time2a timestamp, out DateTimeOffset result)
    {
        result = default;

        byte[]? encoded = timestamp.GetEncodedValue();
        if (encoded is null || encoded.Length < 7)
            return false;

        if ((encoded[2] & 0x80) != 0) // IV (invalid) flag
            return false;

        int millisecondsOfMinute = encoded[0] | (encoded[1] << 8);
        if (millisecondsOfMinute is < 0 or > 59_999)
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
}
