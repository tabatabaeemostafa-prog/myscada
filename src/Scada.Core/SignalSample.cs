namespace Scada.Core;

/// <summary>Immutable protocol-independent signal sample.</summary>
public sealed record SignalSample(
    SignalId SignalId,
    SignalValue Value,
    SignalQuality Quality,
    DateTimeOffset SourceTimestamp,
    DateTimeOffset ReceiveTimestamp,
    CommunicationState CommunicationState,
    SignalChangeReason ChangeReason);
