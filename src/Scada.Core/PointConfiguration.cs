namespace Scada.Core;

/// <summary>Phase-0 mapping of one point to its IEC 104 address and wire type.</summary>
public sealed record PointConfiguration(
    SignalId SignalId,
    int CommonAddress,
    int InformationObjectAddress,
    int TypeId,
    ValueType ValueType);
