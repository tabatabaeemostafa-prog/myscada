namespace Scada.Protocol.Iec104.Tests.Support;

/// <summary>Deterministic <see cref="TimeProvider"/> with a fixed UTC clock (no timers).</summary>
internal sealed class FixedTimeProvider : TimeProvider
{
    private readonly DateTimeOffset _utcNow;

    public FixedTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow() => _utcNow;
}
