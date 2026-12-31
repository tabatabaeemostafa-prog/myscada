using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Scada.Core;

/// <summary>
/// Parser, validator and strict JSON loader for config/scada-client.config.json.
/// This loader knows only the client schema; it never reads or accepts simulator configuration documents.
/// </summary>
public static class ClientConfigJson
{
    private const string Prefix = "Invalid client configuration";
    private const int MaxInformationObjectAddress = 0xFF_FFFF;
    private const int MaxConfigFileBytes = 16 * 1024 * 1024;

    public static bool TryParse(string json, out ClientConfiguration? configuration, out string? error)
    {
        try
        {
            configuration = Parse(json);
            error = null;
            return true;
        }
        catch (ClientConfigurationException ex)
        {
            configuration = null;
            error = ex.Message;
            return false;
        }
    }

    public static ClientConfiguration Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ClientConfigurationException($"{Prefix}: configuration text is empty.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new ClientConfigurationException($"{Prefix}: configuration is not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ClientConfigurationException($"{Prefix}: root JSON value must be an object.");

            int schemaVersion = RequireInt(root, "schemaVersion", Prefix, "root");
            if (schemaVersion != ClientConfiguration.CurrentSchemaVersion)
            {
                throw new ClientConfigurationException(
                    $"{Prefix}: unsupported schemaVersion {schemaVersion}; this build supports schemaVersion {ClientConfiguration.CurrentSchemaVersion}.");
            }

            if (!root.TryGetProperty("endpoints", out JsonElement endpointsElement))
                throw new ClientConfigurationException($"{Prefix}: 'endpoints' array is required.");
            if (endpointsElement.ValueKind != JsonValueKind.Array)
                throw new ClientConfigurationException($"{Prefix}: 'endpoints' must be an array.");

            var errors = new List<string>();
            var endpoints = new List<ClientEndpointConfiguration>();
            int endpointIndex = 0;
            foreach (JsonElement endpointElement in endpointsElement.EnumerateArray())
            {
                ClientEndpointConfiguration? endpoint = ParseEndpoint(endpointElement, endpointIndex, errors);
                if (endpoint is not null)
                    endpoints.Add(endpoint);
                endpointIndex++;
            }

            if (errors.Count > 0)
                throw new ClientConfigurationException(string.Join(Environment.NewLine, errors));

            var configuration = new ClientConfiguration(schemaVersion, endpoints);
            Validate(configuration);
            return configuration;
        }
    }

    /// <summary>Reads and parses a client configuration file (bounded to 16 MiB, UTF-8).</summary>
    public static async Task<ClientConfiguration> LoadAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ClientConfigurationException($"{Prefix}: configuration path is required.");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ClientConfigurationException($"{Prefix}: invalid configuration path '{path}': {ex.Message}", ex);
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
                throw new ClientConfigurationException($"{Prefix}: configuration file '{path}' was not found.");
            if (info.Length > MaxConfigFileBytes)
                throw new ClientConfigurationException($"{Prefix}: configuration file '{path}' exceeds the {MaxConfigFileBytes} byte limit.");

            string json = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
            return Parse(json);
        }
        catch (ClientConfigurationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new ClientConfigurationException($"{Prefix}: cannot read configuration file '{path}': {ex.Message}", ex);
        }
    }

    /// <summary>Serializes a validated configuration in the schema-1 JSON shape.</summary>
    public static string Write(ClientConfiguration configuration)
    {
        Validate(configuration);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", configuration.SchemaVersion);
            writer.WriteStartArray("endpoints");
            foreach (ClientEndpointConfiguration endpoint in configuration.Endpoints)
            {
                writer.WriteStartObject();
                writer.WriteString("endpointId", endpoint.EndpointId);
                writer.WriteString("host", endpoint.Host);
                writer.WriteNumber("port", endpoint.Port);
                writer.WriteStartArray("signals");
                foreach (ClientSignalConfiguration signal in endpoint.Signals)
                {
                    writer.WriteStartObject();
                    writer.WriteString("signalId", signal.SignalId);
                    writer.WriteString("displayName", signal.DisplayName);
                    writer.WriteString("expectedKind", signal.ExpectedKindText);
                    writer.WriteNumber("commonAddress", signal.CommonAddress);
                    writer.WriteNumber("informationObjectAddress", signal.InformationObjectAddress);
                    writer.WriteStartArray("acceptedTypeIds");
                    foreach (int typeId in signal.AcceptedTypeIds)
                        writer.WriteNumberValue(typeId);
                    writer.WriteEndArray();
                    writer.WriteBoolean("enabled", signal.Enabled);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static void Validate(ClientConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();

        if (configuration.SchemaVersion != ClientConfiguration.CurrentSchemaVersion)
        {
            errors.Add(
                $"{Prefix}: unsupported schemaVersion {configuration.SchemaVersion}; supported version is {ClientConfiguration.CurrentSchemaVersion}.");
        }

        if (configuration.Endpoints is null || configuration.Endpoints.Count == 0)
        {
            errors.Add($"{Prefix}: at least one endpoint is required.");
            throw new ClientConfigurationException(string.Join(Environment.NewLine, errors));
        }

        var endpointIds = new HashSet<string>(StringComparer.Ordinal);
        var signalIds = new HashSet<string>(StringComparer.Ordinal);

        for (int endpointIndex = 0; endpointIndex < configuration.Endpoints.Count; endpointIndex++)
        {
            ClientEndpointConfiguration? endpoint = configuration.Endpoints[endpointIndex];
            string endpointLabel = $"endpoints[{endpointIndex}]";
            if (endpoint is null)
            {
                errors.Add($"{Prefix}: {endpointLabel} must not be null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(endpoint.EndpointId) || ContainsControl(endpoint.EndpointId))
            {
                errors.Add($"{Prefix}: {endpointLabel}: endpointId must be a non-empty single-line text.");
            }
            else if (!endpointIds.Add(endpoint.EndpointId.Trim()))
            {
                errors.Add($"{Prefix}: duplicate endpointId '{endpoint.EndpointId}'.");
            }

            if (string.IsNullOrWhiteSpace(endpoint.Host) ||
                !IPAddress.TryParse(endpoint.Host, out IPAddress? address) ||
                address.AddressFamily != AddressFamily.InterNetwork)
            {
                errors.Add($"{Prefix}: {endpointLabel}: host must be a valid IPv4 address (for example 127.0.0.1).");
            }

            if (endpoint.Port is < 1 or > 65535)
                errors.Add($"{Prefix}: {endpointLabel}: port must be between 1 and 65535.");

            if (endpoint.Signals is null || endpoint.Signals.Count == 0)
            {
                errors.Add($"{Prefix}: {endpointLabel}: signals must contain at least one signal.");
                continue;
            }

            var addresses = new HashSet<(int CommonAddress, int InformationObjectAddress)>();
            for (int signalIndex = 0; signalIndex < endpoint.Signals.Count; signalIndex++)
            {
                ClientSignalConfiguration? signal = endpoint.Signals[signalIndex];
                string signalLabel = $"{endpointLabel}.signals[{signalIndex}]";
                if (signal is null)
                {
                    errors.Add($"{Prefix}: {signalLabel} must not be null.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(signal.SignalId) || ContainsControl(signal.SignalId))
                {
                    errors.Add($"{Prefix}: {signalLabel}: signalId must be a non-empty single-line text.");
                }
                else
                {
                    string trimmed = signal.SignalId.Trim();
                    if (!signalIds.Add(trimmed))
                        errors.Add($"{Prefix}: duplicate signalId '{trimmed}' across the configuration.");
                    signalLabel = $"{signalLabel} ('{trimmed}')";
                }

                if (string.IsNullOrWhiteSpace(signal.DisplayName) || ContainsControl(signal.DisplayName))
                    errors.Add($"{Prefix}: {signalLabel}: displayName must be a non-empty single-line text.");

                if (signal.ExpectedKind is not (ValueType.Digital or ValueType.Analog))
                    errors.Add($"{Prefix}: {signalLabel}: expectedKind must be 'digital' or 'analog'.");

                if (signal.CommonAddress is < 1 or > 65535)
                    errors.Add($"{Prefix}: {signalLabel}: commonAddress must be between 1 and 65535.");

                if (signal.InformationObjectAddress is < 0 or > MaxInformationObjectAddress)
                    errors.Add($"{Prefix}: {signalLabel}: informationObjectAddress must be between 0 and {MaxInformationObjectAddress}.");

                if (signal.AcceptedTypeIds is null || signal.AcceptedTypeIds.Count == 0)
                {
                    errors.Add($"{Prefix}: {signalLabel}: acceptedTypeIds must contain at least one TypeID.");
                }
                else
                {
                    var seenTypes = new HashSet<int>();
                    foreach (int typeId in signal.AcceptedTypeIds)
                    {
                        if (!seenTypes.Add(typeId))
                        {
                            errors.Add($"{Prefix}: {signalLabel}: acceptedTypeIds contains duplicate TypeID {typeId}.");
                            continue;
                        }

                        if (!IsSupportedDataTypeId(typeId))
                        {
                            errors.Add(
                                $"{Prefix}: {signalLabel}: acceptedTypeIds contains unsupported TypeID {typeId}; supported signal TypeIDs are 30 (Digital) and 36 (Analog).");
                            continue;
                        }

                        int kindTypeId = signal.ExpectedKind == ValueType.Digital
                            ? PointCatalog.DigitalTypeId
                            : PointCatalog.AnalogTypeId;
                        if (typeId != kindTypeId)
                        {
                            errors.Add(
                                $"{Prefix}: {signalLabel}: accepted TypeID {typeId} is incompatible with expectedKind '{signal.ExpectedKindText}'.");
                        }
                    }
                }

                if (signal.CommonAddress is >= 1 and <= 65535 &&
                    signal.InformationObjectAddress is >= 0 and <= MaxInformationObjectAddress &&
                    !addresses.Add((signal.CommonAddress, signal.InformationObjectAddress)))
                {
                    errors.Add(
                        $"{Prefix}: {signalLabel}: duplicate (commonAddress, informationObjectAddress) ({signal.CommonAddress}, {signal.InformationObjectAddress}) within endpoint.");
                }
            }
        }

        if (errors.Count > 0)
            throw new ClientConfigurationException(string.Join(Environment.NewLine, errors));
    }

    private static ClientEndpointConfiguration? ParseEndpoint(JsonElement element, int index, List<string> errors)
    {
        string label = $"endpoints[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{Prefix}: {label} must be an object.");
            return null;
        }

        var local = new List<string>();
        string? endpointId = OptionalString(element, "endpointId", local, label);
        if (string.IsNullOrWhiteSpace(endpointId))
            local.Add($"{Prefix}: {label}: 'endpointId' is required and must be a non-empty string.");
        else
            label = $"endpoints[{index}] ('{endpointId!.Trim()}')";

        string? host = OptionalString(element, "host", local, label);
        if (string.IsNullOrWhiteSpace(host))
            local.Add($"{Prefix}: {label}: 'host' is required and must be a string.");

        int port = ExtractRequiredInt(element, "port", local, label);

        List<ClientSignalConfiguration>? signals = null;
        if (!element.TryGetProperty("signals", out JsonElement signalsElement))
        {
            local.Add($"{Prefix}: {label}: 'signals' array is required.");
        }
        else if (signalsElement.ValueKind != JsonValueKind.Array)
        {
            local.Add($"{Prefix}: {label}: 'signals' must be an array.");
        }
        else
        {
            signals = new List<ClientSignalConfiguration>();
            int signalIndex = 0;
            foreach (JsonElement signalElement in signalsElement.EnumerateArray())
            {
                ClientSignalConfiguration? signal = ParseSignal(signalElement, signalIndex, errors, label);
                if (signal is not null)
                    signals.Add(signal);
                signalIndex++;
            }
        }

        if (local.Count > 0)
        {
            errors.AddRange(local);
            return null;
        }

        return new ClientEndpointConfiguration(endpointId!.Trim(), host!.Trim(), port, signals ?? []);
    }

    private static ClientSignalConfiguration? ParseSignal(
        JsonElement element,
        int index,
        List<string> errors,
        string endpointLabel)
    {
        string label = $"{endpointLabel}.signals[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{Prefix}: {label} must be an object.");
            return null;
        }

        var local = new List<string>();
        string? signalId = OptionalString(element, "signalId", local, label);
        if (string.IsNullOrWhiteSpace(signalId))
            local.Add($"{Prefix}: {label}: 'signalId' is required and must be a non-empty string.");
        else
            label = $"{endpointLabel}.signals[{index}] ('{signalId!.Trim()}')";

        string? displayName = OptionalString(element, "displayName", local, label);
        displayName = string.IsNullOrWhiteSpace(displayName) ? signalId : displayName;

        string? kindText = OptionalString(element, "expectedKind", local, label);
        ValueType kind = ValueType.Digital;
        bool kindValid = false;
        if (string.IsNullOrWhiteSpace(kindText))
        {
            local.Add($"{Prefix}: {label}: 'expectedKind' is required and must be 'digital' or 'analog'.");
        }
        else if (string.Equals(kindText, "digital", StringComparison.OrdinalIgnoreCase))
        {
            kind = ValueType.Digital;
            kindValid = true;
        }
        else if (string.Equals(kindText, "analog", StringComparison.OrdinalIgnoreCase))
        {
            kind = ValueType.Analog;
            kindValid = true;
        }
        else
        {
            local.Add($"{Prefix}: {label}: invalid expectedKind '{kindText}'; expected 'digital' or 'analog'.");
        }

        int commonAddress = ExtractRequiredInt(element, "commonAddress", local, label);
        int informationObjectAddress = ExtractRequiredInt(element, "informationObjectAddress", local, label);

        var acceptedTypeIds = new List<int>();
        if (!element.TryGetProperty("acceptedTypeIds", out JsonElement acceptedElement))
        {
            local.Add($"{Prefix}: {label}: 'acceptedTypeIds' array is required.");
        }
        else if (acceptedElement.ValueKind != JsonValueKind.Array)
        {
            local.Add($"{Prefix}: {label}: 'acceptedTypeIds' must be an array of TypeIDs.");
        }
        else
        {
            foreach (JsonElement item in acceptedElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int typeId))
                    local.Add($"{Prefix}: {label}: 'acceptedTypeIds' must contain only integer TypeIDs.");
                else
                    acceptedTypeIds.Add(typeId);
            }
        }

        bool enabled = true;
        if (element.TryGetProperty("enabled", out JsonElement enabledElement))
        {
            if (enabledElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                enabled = enabledElement.GetBoolean();
            else
                local.Add($"{Prefix}: {label}: 'enabled' must be true or false.");
        }

        _ = kindValid;
        if (local.Count > 0)
        {
            errors.AddRange(local);
            return null;
        }

        return new ClientSignalConfiguration(
            signalId!.Trim(),
            displayName!.Trim(),
            kind,
            commonAddress,
            informationObjectAddress,
            acceptedTypeIds,
            enabled);
    }

    private static string? OptionalString(JsonElement element, string name, List<string> errors, string context)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            return null;
        if (property.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{Prefix}: {context}: '{name}' must be a string.");
            return null;
        }

        return property.GetString();
    }

    private static int ExtractRequiredInt(JsonElement element, string name, List<string> errors, string context)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
        {
            errors.Add($"{Prefix}: {context}: '{name}' is required.");
            return 0;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out int value))
        {
            errors.Add($"{Prefix}: {context}: '{name}' must be an integer.");
            return 0;
        }

        return value;
    }

    private static int RequireInt(JsonElement element, string name, string prefix, string context)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            throw new ClientConfigurationException($"{prefix}: '{name}' is required in {context}.");
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out int value))
            throw new ClientConfigurationException($"{prefix}: '{name}' must be an integer in {context}.");
        return value;
    }

    private static bool IsSupportedDataTypeId(int typeId)
        => typeId is PointCatalog.DigitalTypeId or PointCatalog.AnalogTypeId;

    private static bool ContainsControl(string text)
        => text.Any(char.IsControl);
}
