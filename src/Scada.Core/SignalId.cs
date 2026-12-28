namespace Scada.Core;

/// <summary>Stable identity of one signal: RTU identifier plus point identifier.</summary>
public readonly record struct SignalId
{
    public SignalId(string rtuId, string pointId)
    {
        if (string.IsNullOrWhiteSpace(rtuId))
            throw new ArgumentException("RTU id must not be empty.", nameof(rtuId));
        if (string.IsNullOrWhiteSpace(pointId))
            throw new ArgumentException("Point id must not be empty.", nameof(pointId));

        RtuId = rtuId.Trim();
        PointId = pointId.Trim();
    }

    public string RtuId { get; init; }

    public string PointId { get; init; }

    public void Deconstruct(out string rtuId, out string pointId)
    {
        rtuId = RtuId;
        pointId = PointId;
    }

    public override string ToString() => string.Concat(RtuId, "/", PointId);
}
