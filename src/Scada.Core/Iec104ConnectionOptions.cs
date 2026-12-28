using System.Net;
using System.Net.Sockets;

namespace Scada.Core;

/// <summary>
/// Validated connection/retry settings for the IEC 104 client adapter and the acquisition runner.
/// Validation is explicit via <see cref="Validate"/> so options can be built with object initializers.
/// </summary>
public sealed record Iec104ConnectionOptions
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 2404;

    public PointConfiguration Point { get; init; } = PointCatalog.Digital;

    public TimeSpan ConnectTimeout { get; init; } = DefaultTimeout;

    public TimeSpan StartDtTimeout { get; init; } = DefaultTimeout;

    public TimeSpan GiTimeout { get; init; } = DefaultTimeout;

    public TimeSpan T3KeepAlive { get; init; } = TimeSpan.FromSeconds(20);

    public int MaxRetries { get; init; } = 3;

    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan RetryMaxDelay { get; init; } = TimeSpan.FromSeconds(5);

    public int MaxQueuedSamples { get; init; } = 100;

    /// <summary>Validates every setting; throws <see cref="ArgumentException"/> on the first violation.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) ||
            !IPAddress.TryParse(Host, out IPAddress? address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Host must be a non-empty IPv4 address (for example 127.0.0.1).", nameof(Host));
        }

        if (Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "Port must be between 1 and 65535.");

        if (Point is null)
            throw new ArgumentException("Point configuration is required.", nameof(Point));

        if (Point.CommonAddress is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Point), Point.CommonAddress, "Common address must be between 1 and 65535.");

        if (Point.InformationObjectAddress is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Point), Point.InformationObjectAddress, "Information object address must be between 0 and 65535 in phase 0.");

        bool typeMatchesValueType =
            (Point.TypeId == PointCatalog.DigitalTypeId && Point.ValueType == ValueType.Digital) ||
            (Point.TypeId == PointCatalog.AnalogTypeId && Point.ValueType == ValueType.Analog);
        if (!typeMatchesValueType)
        {
            throw new ArgumentException(
                "TypeId must be 30 (M_SP_TB_1) for Digital points or 36 (M_ME_TF_1) for Analog points.",
                nameof(Point));
        }

        RequirePositive(ConnectTimeout, nameof(ConnectTimeout));
        RequirePositive(StartDtTimeout, nameof(StartDtTimeout));
        RequirePositive(GiTimeout, nameof(GiTimeout));
        RequirePositive(T3KeepAlive, nameof(T3KeepAlive));

        if (MaxRetries < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxRetries), MaxRetries, "MaxRetries must not be negative.");

        RequirePositive(RetryBaseDelay, nameof(RetryBaseDelay));
        RequirePositive(RetryMaxDelay, nameof(RetryMaxDelay));

        if (RetryMaxDelay < RetryBaseDelay)
            throw new ArgumentException("RetryMaxDelay must be greater than or equal to RetryBaseDelay.", nameof(RetryMaxDelay));

        if (MaxQueuedSamples < 1)
            throw new ArgumentOutOfRangeException(nameof(MaxQueuedSamples), MaxQueuedSamples, "MaxQueuedSamples must be at least 1.");
    }

    private static void RequirePositive(TimeSpan value, string name)
    {
        // InfiniteTimeSpan is negative (-1 ms), so it is rejected as well.
        if (value <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(name, value, "Timeout/delay values must be positive and finite.");
    }
}
