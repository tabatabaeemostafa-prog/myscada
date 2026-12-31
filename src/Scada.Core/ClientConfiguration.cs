namespace Scada.Core;

/// <summary>
/// One signal entry of the read-only console client configuration. The signal is mapped by
/// (endpointId, commonAddress, informationObjectAddress); acceptedTypeIds lists the IEC 104 TypeIDs the signal
/// accepts on the wire (30 for Digital, 36 for Analog).
/// </summary>
public sealed record ClientSignalConfiguration(
    string SignalId,
    string DisplayName,
    ValueType ExpectedKind,
    int CommonAddress,
    int InformationObjectAddress,
    IReadOnlyList<int> AcceptedTypeIds,
    bool Enabled)
{
    public string ExpectedKindText => ExpectedKind == ValueType.Digital ? "digital" : "analog";
}

/// <summary>One TCP endpoint of the console client configuration.</summary>
public sealed record ClientEndpointConfiguration(
    string EndpointId,
    string Host,
    int Port,
    IReadOnlyList<ClientSignalConfiguration> Signals);

/// <summary>Validated multi-endpoint, multi-signal console client configuration (schema version 1).</summary>
public sealed record ClientConfiguration(
    int SchemaVersion,
    IReadOnlyList<ClientEndpointConfiguration> Endpoints)
{
    public const int CurrentSchemaVersion = 1;

    public static ClientConfiguration CreateDefault()
    {
        return new ClientConfiguration(
            CurrentSchemaVersion,
            [
                new ClientEndpointConfiguration(
                    "RTU-001",
                    "127.0.0.1",
                    2404,
                    [
                        new ClientSignalConfiguration(
                            "RTU-001.FEEDER-01.BREAKER.STATUS",
                            "Feeder 01 Breaker Status",
                            ValueType.Digital,
                            1,
                            1001,
                            [PointCatalog.DigitalTypeId],
                            true),
                        new ClientSignalConfiguration(
                            "RTU-001.FEEDER-01.CURRENT_A",
                            "Feeder 01 Current A",
                            ValueType.Analog,
                            1,
                            2001,
                            [PointCatalog.AnalogTypeId],
                            true),
                    ]),
            ]);
    }
}

/// <summary>Raised when a client configuration document is missing, corrupt or violates the schema contract.</summary>
public sealed class ClientConfigurationException : Exception
{
    public ClientConfigurationException(string message)
        : base(message)
    {
    }

    public ClientConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Address key of the client signal registry; (CA, IOA) uniqueness is per endpoint.</summary>
public readonly record struct ClientSignalAddressKey(string EndpointId, int CommonAddress, int InformationObjectAddress)
{
    public override string ToString()
        => string.Concat(EndpointId, "/", CommonAddress.ToString(System.Globalization.CultureInfo.InvariantCulture), "/",
            InformationObjectAddress.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>Result of resolving a received (endpoint, CA, IOA) against the configured signal registry.</summary>
public enum ClientSignalLookupStatus
{
    Found,
    Disabled,
    NotFound,
}

/// <summary>Resolved client signal plus the reason when it is not usable for operational data.</summary>
public sealed record ClientSignalLookupResult(
    ClientSignalLookupStatus Status,
    ClientSignalConfiguration? Signal);
