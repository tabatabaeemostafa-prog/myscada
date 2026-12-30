using Scada.Core;
using Scada.Simulator.Domain;

namespace Scada.Simulator.Application;

/// <summary>
/// Thread-safe source of truth for the current value/quality/timestamps of every configured signal.
/// Only <see cref="Apply"/> mutates the store; every successful mutation returns a <see cref="SignalChange"/>.
/// </summary>
public sealed class SignalStateStore
{
    private readonly object _gate = new();
    private readonly List<string> _order = new();
    private readonly Dictionary<string, SignalState> _states = new(StringComparer.Ordinal);

    public SignalStateStore(IEnumerable<SignalState> initialStates)
    {
        ArgumentNullException.ThrowIfNull(initialStates);
        foreach (SignalState state in initialStates)
        {
            if (state is null)
                throw new ArgumentException("Initial signal state must not be null.", nameof(initialStates));

            string signalId = state.Definition.SignalId;
            if (!_states.TryAdd(signalId, state))
                throw new ArgumentException($"Duplicate signal state for '{signalId}'.", nameof(initialStates));
            _order.Add(signalId);
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _order.Count;
        }
    }

    /// <summary>Returns a consistent snapshot of every signal in configuration order.</summary>
    public IReadOnlyList<SignalState> Snapshot()
    {
        lock (_gate)
        {
            var copy = new SignalState[_order.Count];
            for (int i = 0; i < _order.Count; i++)
                copy[i] = _states[_order[i]];
            return copy;
        }
    }

    public bool TryGet(string signalId, out SignalState state)
    {
        lock (_gate)
        {
            if (_states.TryGetValue(signalId, out SignalState? found))
            {
                state = found;
                return true;
            }
        }

        state = null!;
        return false;
    }

    /// <summary>Returns the definition of a signal or throws <see cref="SignalNotFoundException"/>.</summary>
    public SimulatorSignalDefinition GetDefinition(string signalId)
    {
        lock (_gate)
        {
            if (_states.TryGetValue(signalId, out SignalState? found))
                return found.Definition;
        }

        throw new SignalNotFoundException(signalId);
    }

    /// <summary>
    /// Validates and applies one update. Disabled signals and invalid values/qualities are rejected with
    /// <see cref="SignalValidationException"/> and leave the store unchanged. The timestamp is truncated to
    /// whole milliseconds and converted to UTC.
    /// </summary>
    public SignalChange Apply(
        string signalId,
        SignalValue value,
        SignalQualitySelection quality,
        DateTimeOffset timestamp,
        SignalChangeCause cause)
    {
        ArgumentNullException.ThrowIfNull(quality);

        lock (_gate)
        {
            if (!_states.TryGetValue(signalId, out SignalState? previous))
                throw new SignalNotFoundException(signalId);

            SimulatorSignalDefinition definition = previous.Definition;
            if (!definition.Enabled)
                throw new SignalValidationException($"Signal '{signalId}' is disabled and cannot be changed.");

            SignalValue normalized = SimulatorConfigValidator.NormalizeAndValidateValue(definition, value);
            DateTimeOffset utc = DateTimeOffset.FromUnixTimeMilliseconds(timestamp.ToUnixTimeMilliseconds());

            var next = new SignalState(
                definition,
                normalized,
                quality,
                utc,
                utc,
                utc);

            _states[signalId] = next;
            return new SignalChange(next, cause, previous.Value, previous.Quality, utc);
        }
    }
}
