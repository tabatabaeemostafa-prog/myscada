using Scada.Core;
using Scada.Simulator.Domain;

namespace Scada.Simulator.Application;

/// <summary>
/// Synchronous in-process change dispatcher between the Signal State Store and its subscribers
/// (IEC 104 adapter, application service/UI notifications). Subscriber failures are isolated and logged.
/// </summary>
public sealed class ChangeEventDispatcher
{
    private readonly object _gate = new();
    private readonly List<Action<SignalChange>> _subscribers = new();
    private readonly IPhase0Log _log;

    public ChangeEventDispatcher(IPhase0Log log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public IDisposable Subscribe(Action<SignalChange> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
            _subscribers.Add(handler);
        return new Subscription(this, handler);
    }

    public void Publish(SignalChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        Action<SignalChange>[] handlers;
        lock (_gate)
            handlers = _subscribers.ToArray();

        foreach (Action<SignalChange> handler in handlers)
        {
            try
            {
                handler(change);
            }
            catch (Exception ex)
            {
                _log.Error("change_subscriber_failed", ex, new Dictionary<string, object?>
                {
                    ["signal_id"] = change.State.Definition.SignalId,
                    ["error_type"] = ex.GetType().Name,
                });
            }
        }
    }

    private void Unsubscribe(Action<SignalChange> handler)
    {
        lock (_gate)
            _subscribers.Remove(handler);
    }

    private sealed class Subscription : IDisposable
    {
        private readonly ChangeEventDispatcher _owner;
        private Action<SignalChange>? _handler;

        public Subscription(ChangeEventDispatcher owner, Action<SignalChange> handler)
        {
            _owner = owner;
            _handler = handler;
        }

        public void Dispose()
        {
            Action<SignalChange>? handler = Interlocked.Exchange(ref _handler, null);
            if (handler is not null)
                _owner.Unsubscribe(handler);
        }
    }
}
