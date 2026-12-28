namespace Scada.Core;

/// <summary>
/// Read-only signal acquisition client. Intentionally exposes no command, write, setpoint or control method.
/// </summary>
public interface ISignalClient : IAsyncDisposable
{
    CommunicationState State { get; }

    event EventHandler<SignalSample>? SampleReceived;

    event EventHandler<CommunicationState>? StateChanged;

    /// <summary>Establishes the transport session and starts data transfer (bounded by connect/start timeouts).</summary>
    Task ConnectAsync(CancellationToken ct);

    /// <summary>Performs a general interrogation and completes when the interrogation terminates.</summary>
    Task RequestInitialValuesAsync(CancellationToken ct);

    /// <summary>Completes when the remote side disconnects or the token is cancelled.</summary>
    Task WaitForDisconnectAsync(CancellationToken ct);

    /// <summary>Closes the session cleanly; safe to call repeatedly and when never connected.</summary>
    Task DisconnectAsync(CancellationToken ct);
}
