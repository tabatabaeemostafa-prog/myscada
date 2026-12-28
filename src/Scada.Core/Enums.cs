namespace Scada.Core;

/// <summary>Why a sample was produced, derived from the protocol cause of transmission.</summary>
public enum SignalChangeReason
{
    Initial,
    Interrogated,
    Spontaneous,
    Periodic,
    Unknown,
}

/// <summary>Communication state of the phase-0 acquisition path.</summary>
public enum CommunicationState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Failed,
    Stopped,
}
