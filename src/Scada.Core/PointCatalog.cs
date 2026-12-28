namespace Scada.Core;

/// <summary>Fixed phase-0 point catalog (one digital and one analog point).</summary>
public static class PointCatalog
{
    public const string RtuId = "RTU-001";

    public const int DefaultCommonAddress = 1;

    public const int DefaultInformationObjectAddress = 1001;

    public const int DigitalTypeId = 30; // M_SP_TB_1 (single point with CP56Time2a)

    public const int AnalogTypeId = 36; // M_ME_TF_1 (short float with CP56Time2a)

    public static readonly PointConfiguration Digital = new(
        new SignalId(RtuId, "FEEDER-01.BREAKER.STATUS"),
        DefaultCommonAddress,
        DefaultInformationObjectAddress,
        DigitalTypeId,
        ValueType.Digital);

    public static readonly PointConfiguration Analog = new(
        new SignalId(RtuId, "FEEDER-01.CURRENT_A"),
        DefaultCommonAddress,
        DefaultInformationObjectAddress,
        AnalogTypeId,
        ValueType.Analog);

    public static PointConfiguration ForType(ValueType type)
    {
        return type switch
        {
            ValueType.Digital => Digital,
            ValueType.Analog => Analog,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported value type."),
        };
    }

    /// <summary>Case-insensitive strict parser for the CLI values "digital" and "analog".</summary>
    public static bool TryParseValueType(string? text, out ValueType type)
    {
        if (string.Equals(text, "digital", StringComparison.OrdinalIgnoreCase))
        {
            type = ValueType.Digital;
            return true;
        }

        if (string.Equals(text, "analog", StringComparison.OrdinalIgnoreCase))
        {
            type = ValueType.Analog;
            return true;
        }

        type = default;
        return false;
    }
}
