namespace Scada.Core;

/// <summary>Outcome of one <see cref="AcquisitionRunner.RunAsync"/> execution.</summary>
public enum AcquisitionResult
{
    /// <summary>Stopped cleanly because the caller cancelled (shutdown).</summary>
    Stopped,

    /// <summary>Stopped because the bounded retry budget was exhausted.</summary>
    Failed,
}

/// <summary>One observable acquisition state transition (rendered as a STATE line by the console client).</summary>
public sealed record RunnerStateChange(CommunicationState State, int Attempt, string Reason);

/// <summary>
/// Protocol-independent acquisition state machine: bounded retries with exponential backoff, general interrogation
/// as part of connection establishment, clean shutdown and full observability of every transition.
/// Depends only on <see cref="ISignalClient"/>, <see cref="IPhase0Log"/> and <see cref="TimeProvider"/>.
/// </summary>
public sealed class AcquisitionRunner
{
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<ISignalClient> _clientFactory;
    private readonly Iec104ConnectionOptions _options;
    private readonly IPhase0Log _log;
    private readonly TimeProvider _timeProvider;

    public AcquisitionRunner(
        Func<ISignalClient> clientFactory,
        Iec104ConnectionOptions options,
        IPhase0Log log,
        TimeProvider? timeProvider = null)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options.Validate();
    }

    public event EventHandler<SignalSample>? SampleReceived;

    public event EventHandler<RunnerStateChange>? StateChanged;

    public async Task<AcquisitionResult> RunAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Stop(attempt: 0);

        // Number of consecutive failed attempts since the last successful connect+GI.
        // It is also the number of the next Reconnecting transition.
        int retryAttempt = 0;

        while (true)
        {
            if (ct.IsCancellationRequested)
                return Stop(retryAttempt);

            int attemptNumber = retryAttempt + 1;
            _log.Info("connecting", Fields(
                ("attempt", attemptNumber),
                ("host", _options.Host),
                ("port", _options.Port),
                ("ca", _options.Point.CommonAddress),
                ("ioa", _options.Point.InformationObjectAddress)));
            EmitState(CommunicationState.Connecting, attemptNumber, "connecting");

            ISignalClient? client = null;
            Exception? failure = null;
            string failureReason = "connection_failed";
            string phase = "connect";
            bool connected = false;

            try
            {
                client = _clientFactory();
                client.SampleReceived += OnClientSample;

                await client.ConnectAsync(ct).ConfigureAwait(false);

                phase = "gi";
                await client.RequestInitialValuesAsync(ct).ConfigureAwait(false);
                connected = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await CleanupAsync(client).ConfigureAwait(false);
                return Stop(retryAttempt);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested)
                {
                    await CleanupAsync(client).ConfigureAwait(false);
                    return Stop(retryAttempt);
                }

                failure = ex;
                failureReason = ClassifyFailure(phase, ex);
                _log.Warn("attempt_failed", Fields(
                    ("attempt", attemptNumber),
                    ("phase", phase),
                    ("reason", failureReason),
                    ("error_type", ex.GetType().Name),
                    ("detail", ex.Message)));
            }

            if (connected)
            {
                retryAttempt = 0;
                _log.Info("connected", Fields(
                    ("host", _options.Host),
                    ("port", _options.Port),
                    ("ca", _options.Point.CommonAddress),
                    ("ioa", _options.Point.InformationObjectAddress)));
                EmitState(CommunicationState.Connected, 0, "connected");

                bool retryableFailure = false;
                try
                {
                    await client!.WaitForDisconnectAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    await CleanupAsync(client).ConfigureAwait(false);
                    return Stop(0);
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        await CleanupAsync(client).ConfigureAwait(false);
                        return Stop(0);
                    }

                    failure = ex;
                    failureReason = ex is TimeoutException ? "timeout" : "connection_closed";
                    retryableFailure = true;
                }

                await CleanupAsync(client).ConfigureAwait(false);
                client = null;

                if (ct.IsCancellationRequested)
                    return Stop(0);

                if (!retryableFailure)
                {
                    failure = null;
                    failureReason = "connection_closed";
                    _log.Warn("connection_closed", Fields(
                        ("host", _options.Host),
                        ("port", _options.Port),
                        ("reason", failureReason)));
                }
            }
            else
            {
                await CleanupAsync(client).ConfigureAwait(false);
                client = null;

                if (ct.IsCancellationRequested)
                    return Stop(retryAttempt);
            }

            if (ct.IsCancellationRequested)
                return Stop(retryAttempt);

            if (retryAttempt >= _options.MaxRetries)
            {
                _log.Error("retry_exhausted", failure, Fields(
                    ("attempts", attemptNumber),
                    ("retries", retryAttempt),
                    ("max_retries", _options.MaxRetries),
                    ("reason", failureReason)));
                EmitState(CommunicationState.Failed, retryAttempt, "retries_exhausted");
                return AcquisitionResult.Failed;
            }

            retryAttempt++;
            TimeSpan delay = ComputeBackoff(retryAttempt);
            _log.Warn("retry_scheduled", Fields(
                ("attempt", retryAttempt),
                ("max_retries", _options.MaxRetries),
                ("delay_ms", (long)Math.Round(delay.TotalMilliseconds)),
                ("reason", failureReason)));
            EmitState(CommunicationState.Reconnecting, retryAttempt, failureReason);

            try
            {
                await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Stop(retryAttempt);
            }
        }
    }

    private static string ClassifyFailure(string phase, Exception ex)
    {
        if (phase == "gi")
            return "gi_failed";

        return ex is TimeoutException ? "timeout" : "connection_failed";
    }

    private TimeSpan ComputeBackoff(int retryAttempt)
    {
        double exponent = Math.Min(retryAttempt - 1, 30);
        double delayMs = Math.Min(
            _options.RetryMaxDelay.TotalMilliseconds,
            _options.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, exponent));
        return TimeSpan.FromMilliseconds(delayMs);
    }

    private async Task CleanupAsync(ISignalClient? client)
    {
        if (client is null)
            return;

        try
        {
            client.SampleReceived -= OnClientSample;
        }
        catch (Exception ex)
        {
            _log.Warn("sample_unsubscribe_failed", Fields(("error_type", ex.GetType().Name)));
        }

        try
        {
            await client.DisconnectAsync(CancellationToken.None).WaitAsync(CleanupTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn("disconnect_failed", Fields(("error_type", ex.GetType().Name), ("detail", ex.Message)));
        }

        try
        {
            await client.DisposeAsync().AsTask().WaitAsync(CleanupTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn("dispose_failed", Fields(("error_type", ex.GetType().Name), ("detail", ex.Message)));
        }
    }

    private void OnClientSample(object? sender, SignalSample sample)
    {
        try
        {
            SampleReceived?.Invoke(this, sample);
        }
        catch (Exception ex)
        {
            _log.Warn("sample_subscriber_failed", Fields(("error_type", ex.GetType().Name), ("detail", ex.Message)));
        }
    }

    private void EmitState(CommunicationState state, int attempt, string reason)
    {
        var change = new RunnerStateChange(state, attempt, reason);
        try
        {
            StateChanged?.Invoke(this, change);
        }
        catch (Exception ex)
        {
            _log.Warn("state_subscriber_failed", Fields(("state", state.ToString()), ("error_type", ex.GetType().Name), ("detail", ex.Message)));
        }
    }

    private AcquisitionResult Stop(int attempt)
    {
        _log.Info("runner_stopped", Fields(("attempt", attempt), ("reason", "shutdown")));
        EmitState(CommunicationState.Stopped, attempt, "shutdown");
        return AcquisitionResult.Stopped;
    }

    private static IReadOnlyDictionary<string, object?> Fields(params (string Key, object? Value)[] pairs)
    {
        var fields = new Dictionary<string, object?>(pairs.Length, StringComparer.Ordinal);
        foreach ((string key, object? value) in pairs)
            fields[key] = value;
        return fields;
    }
}
