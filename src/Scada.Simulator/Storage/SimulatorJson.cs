using System.Globalization;
using System.Text;
using System.Text.Json;
using Scada.Core;
using Scada.Simulator.Domain;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Storage;

/// <summary>Schema versions and migration hook for the two JSON documents (config and state).</summary>
public static class SimulatorJsonSchema
{
    public const int CurrentConfigVersion = 1;
    public const int CurrentStateVersion = 1;

    /// <summary>
    /// Hook for future config migrations. Version 1 is the first released schema, so there is nothing to migrate yet;
    /// a newer-than-supported version is rejected before this method is called.
    /// </summary>
    public static string MigrateConfig(string json, int fromVersion) => json;

    /// <summary>Hook for future state migrations (see <see cref="MigrateConfig"/>).</summary>
    public static string MigrateState(string json, int fromVersion) => json;
}

/// <summary>Reads and writes config/simulator.config.json (manual parsing for clear, signal-aware error messages).</summary>
public static class SimulatorConfigJson
{
    private const string Prefix = "Invalid simulator configuration";

    public static bool TryParse(string json, out SimulatorConfig? config, out string? error)
    {
        try
        {
            config = Parse(json);
            error = null;
            return true;
        }
        catch (SimulatorConfigurationException ex)
        {
            config = null;
            error = ex.Message;
            return false;
        }
    }

    public static SimulatorConfig Parse(string json) => Parse(json, validate: true);

    public static string Write(SimulatorConfig config)
    {
        SimulatorConfigValidator.Validate(config);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", config.SchemaVersion);
            writer.WriteString("simulatorName", config.SimulatorName);
            writer.WriteString("bindAddress", config.BindAddress);
            writer.WriteNumber("tcpPort", config.TcpPort);

            writer.WriteStartObject("addressRanges");
            WriteRange(writer, "digital", config.AddressRanges.Digital);
            WriteRange(writer, "analog", config.AddressRanges.Analog);
            writer.WriteEndObject();

            writer.WriteStartObject("scenario");
            writer.WriteBoolean("enabled", config.Scenario.Enabled);
            writer.WriteNumber("intervalMs", config.Scenario.IntervalMs);
            writer.WriteEndObject();

            writer.WriteStartArray("signals");
            foreach (SimulatorSignalDefinition signal in config.Signals)
            {
                writer.WriteStartObject();
                writer.WriteString("signalId", signal.SignalId);
                writer.WriteString("displayName", signal.DisplayName);
                writer.WriteString("kind", signal.Kind == SignalKind.Digital ? "digital" : "analog");
                writer.WriteNumber("commonAddress", signal.CommonAddress);
                writer.WriteNumber("ioa", signal.Ioa);
                writer.WriteNumber("typeId", signal.TypeId);
                writer.WritePropertyName("initialValue");
                WriteSignalValue(writer, signal.InitialValue);
                if (signal.Kind == SignalKind.Analog)
                {
                    WriteNullableNumber(writer, "minValue", signal.MinValue);
                    WriteNullableNumber(writer, "maxValue", signal.MaxValue);
                    writer.WriteNumber("decimals", signal.Decimals);
                }

                writer.WriteString("quality", signal.InitialQuality.Name);
                writer.WriteBoolean("enabled", signal.Enabled);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static SimulatorConfig Parse(string json, bool validate)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new SimulatorConfigurationException($"{Prefix}: configuration text is empty.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new SimulatorConfigurationException($"{Prefix}: configuration is not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new SimulatorConfigurationException($"{Prefix}: root JSON value must be an object.");

            int schemaVersion = RequireInt(root, "schemaVersion", Prefix);
            if (schemaVersion > SimulatorJsonSchema.CurrentConfigVersion)
            {
                throw new SimulatorConfigurationException(
                    $"{Prefix}: unsupported schemaVersion {schemaVersion}; this build supports schemaVersion {SimulatorJsonSchema.CurrentConfigVersion}.");
            }

            if (schemaVersion < 1)
                throw new SimulatorConfigurationException($"{Prefix}: unsupported schemaVersion {schemaVersion}; schemaVersion must be 1.");

            string normalizedJson = schemaVersion == SimulatorJsonSchema.CurrentConfigVersion
                ? json
                : SimulatorJsonSchema.MigrateConfig(json, schemaVersion);

            if (schemaVersion != SimulatorJsonSchema.CurrentConfigVersion)
                return Parse(normalizedJson, validate);

            string simulatorName = OptionalString(root, "simulatorName", Prefix) ?? "RTU-Simulator";
            string bindAddress = OptionalString(root, "bindAddress", Prefix) ?? "127.0.0.1";
            int tcpPort = OptionalInt(root, "tcpPort", Prefix) ?? 2404;

            SimulatorAddressRanges ranges = ParseRanges(root, Prefix);

            SimulatorScenarioOptions scenario = SimulatorScenarioOptions.Default;
            if (root.TryGetProperty("scenario", out JsonElement scenarioElement))
            {
                if (scenarioElement.ValueKind != JsonValueKind.Object)
                    throw new SimulatorConfigurationException($"{Prefix}: 'scenario' must be an object.");

                bool enabled = OptionalBool(scenarioElement, "enabled", Prefix, "scenario") ?? false;
                int intervalMs = OptionalInt(scenarioElement, "intervalMs", Prefix, "scenario") ?? 1000;
                scenario = new SimulatorScenarioOptions(enabled, intervalMs);
            }

            if (!root.TryGetProperty("signals", out JsonElement signalsElement))
                throw new SimulatorConfigurationException($"{Prefix}: 'signals' array is required.");

            if (signalsElement.ValueKind != JsonValueKind.Array)
                throw new SimulatorConfigurationException($"{Prefix}: 'signals' must be an array.");

            var errors = new List<string>();
            var signals = new List<SimulatorSignalDefinition>();
            int index = 0;
            foreach (JsonElement signalElement in signalsElement.EnumerateArray())
            {
                SimulatorSignalDefinition? signal = ParseSignal(signalElement, index, errors);
                if (signal is not null)
                    signals.Add(signal);
                index++;
            }

            if (errors.Count > 0)
                throw new SimulatorConfigurationException(string.Join(Environment.NewLine, errors));

            var config = new SimulatorConfig(schemaVersion, simulatorName, bindAddress, tcpPort, ranges, scenario, signals);
            if (validate)
                SimulatorConfigValidator.Validate(config);

            return config;
        }
    }

    private static SimulatorAddressRanges ParseRanges(JsonElement root, string prefix)
    {
        if (!root.TryGetProperty("addressRanges", out JsonElement rangesElement))
            return SimulatorAddressRanges.Default;

        if (rangesElement.ValueKind != JsonValueKind.Object)
            throw new SimulatorConfigurationException($"{prefix}: 'addressRanges' must be an object.");

        return new SimulatorAddressRanges(
            ParseRange(rangesElement, "digital", SimulatorAddressRanges.Default.Digital, prefix),
            ParseRange(rangesElement, "analog", SimulatorAddressRanges.Default.Analog, prefix));
    }

    private static SignalAddressRange ParseRange(JsonElement rangesElement, string name, SignalAddressRange fallback, string prefix)
    {
        if (!rangesElement.TryGetProperty(name, out JsonElement element))
            return fallback;

        if (element.ValueKind != JsonValueKind.Object)
            throw new SimulatorConfigurationException($"{prefix}: 'addressRanges.{name}' must be an object.");

        string context = $"addressRanges.{name}";
        return new SignalAddressRange(
            RequireInt(element, "commonAddress", prefix, context),
            RequireInt(element, "startIoa", prefix, context),
            RequireInt(element, "endIoa", prefix, context));
    }

    private static SimulatorSignalDefinition? ParseSignal(JsonElement element, int index, List<string> errors)
    {
        string label = $"signals[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{Prefix}: {label} must be an object.");
            return null;
        }

        string? signalId = null;
        if (element.TryGetProperty("signalId", out JsonElement idElement) && idElement.ValueKind == JsonValueKind.String)
            signalId = idElement.GetString();
        if (!string.IsNullOrWhiteSpace(signalId))
            label = $"signals[{index}] ('{signalId}')";

        var local = new List<string>();

        string? kindText = null;
        if (!element.TryGetProperty("kind", out JsonElement kindElement) || kindElement.ValueKind != JsonValueKind.String)
            local.Add($"{Prefix}: {label}: 'kind' is required and must be 'digital' or 'analog'.");
        else
            kindText = kindElement.GetString();

        SignalKind kind = SignalKind.Digital;
        bool kindValid = false;
        if (kindText is not null)
        {
            if (string.Equals(kindText, "digital", StringComparison.OrdinalIgnoreCase))
            {
                kind = SignalKind.Digital;
                kindValid = true;
            }
            else if (string.Equals(kindText, "analog", StringComparison.OrdinalIgnoreCase))
            {
                kind = SignalKind.Analog;
                kindValid = true;
            }
            else
            {
                local.Add($"{Prefix}: {label}: invalid kind '{kindText}'; expected 'digital' or 'analog'.");
            }
        }

        if (signalId is null || string.IsNullOrWhiteSpace(signalId))
            local.Add($"{Prefix}: {label}: 'signalId' is required and must be a non-empty string.");

        string? displayName = null;
        if (element.TryGetProperty("displayName", out JsonElement displayElement))
        {
            if (displayElement.ValueKind != JsonValueKind.String)
                local.Add($"{Prefix}: {label}: 'displayName' must be a string.");
            else
                displayName = displayElement.GetString();
        }

        displayName ??= signalId;

        int commonAddress = 0;
        int ioa = 0;
        bool addressOk = TryGetRequiredInt(element, "commonAddress", label, local, out commonAddress)
                         & TryGetRequiredInt(element, "ioa", label, local, out ioa);

        int defaultTypeId = kind == SignalKind.Analog ? PointCatalog.AnalogTypeId : PointCatalog.DigitalTypeId;
        int typeId = OptionalInt(element, "typeId", Prefix, label) ?? defaultTypeId;

        int decimals = kind == SignalKind.Analog ? 2 : 0;
        if (kind == SignalKind.Analog)
        {
            int? configuredDecimals = OptionalInt(element, "decimals", Prefix, label);
            if (configuredDecimals is not null)
                decimals = configuredDecimals.Value;
        }

        double? minValue = OptionalNumber(element, "minValue", Prefix, label, local);
        double? maxValue = OptionalNumber(element, "maxValue", Prefix, label, local);

        SignalValue initialValue = default;
        if (!element.TryGetProperty("initialValue", out JsonElement initialElement))
        {
            local.Add($"{Prefix}: {label}: 'initialValue' is required.");
        }
        else if (kindValid)
        {
            if (kind == SignalKind.Digital)
            {
                if (initialElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    initialValue = SignalValue.FromDigital(initialElement.GetBoolean());
                else
                    local.Add($"{Prefix}: {label}: 'initialValue' for a digital signal must be true or false.");
            }
            else
            {
                if (initialElement.ValueKind == JsonValueKind.Number && initialElement.TryGetDouble(out double analog) && double.IsFinite(analog))
                    initialValue = SignalValue.FromAnalog(analog);
                else
                    local.Add($"{Prefix}: {label}: 'initialValue' for an analog signal must be a finite number.");
            }
        }

        SignalQualitySelection quality = SignalQualitySelection.Good;
        if (element.TryGetProperty("quality", out JsonElement qualityElement))
        {
            if (qualityElement.ValueKind == JsonValueKind.String)
            {
                if (!SignalQualitySelection.TryParse(qualityElement.GetString(), out quality, out string? qualityError))
                    local.Add($"{Prefix}: {label}: {qualityError}");
            }
            else
            {
                local.Add($"{Prefix}: {label}: 'quality' must be a string.");
            }
        }

        bool enabled = OptionalBool(element, "enabled", Prefix, label) ?? true;

        if (local.Count > 0)
        {
            errors.AddRange(local);
            return null;
        }

        _ = addressOk;
        return new SimulatorSignalDefinition(
            signalId!.Trim(),
            displayName!.Trim(),
            kind,
            commonAddress,
            ioa,
            typeId,
            initialValue,
            kind == SignalKind.Analog ? minValue : null,
            kind == SignalKind.Analog ? maxValue : null,
            decimals,
            quality,
            enabled);
    }

    private static bool TryGetRequiredInt(JsonElement element, string name, string context, List<string> errors, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out JsonElement property))
        {
            errors.Add($"{Prefix}: {context}: '{name}' is required.");
            return false;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out value))
        {
            errors.Add($"{Prefix}: {context}: '{name}' must be an integer.");
            return false;
        }

        return true;
    }

    private static int RequireInt(JsonElement element, string name, string prefix, string? context = null)
    {
        string where = context is null ? string.Empty : $" in {context}";
        if (!element.TryGetProperty(name, out JsonElement property) ||
            property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt32(out int value))
        {
            throw new SimulatorConfigurationException($"{prefix}: '{name}'{where} is required and must be an integer.");
        }

        return value;
    }

    private static int? OptionalInt(JsonElement element, string name, string prefix, string? context = null)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            return null;

        string where = context is null ? string.Empty : $" in {context}";
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out int value))
            throw new SimulatorConfigurationException($"{prefix}: '{name}'{where} must be an integer.");

        return value;
    }

    private static string? OptionalString(JsonElement element, string name, string prefix)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            return null;

        if (property.ValueKind != JsonValueKind.String)
            throw new SimulatorConfigurationException($"{prefix}: '{name}' must be a string.");

        return property.GetString();
    }

    private static bool? OptionalBool(JsonElement element, string name, string prefix, string? context)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            return null;

        string where = context is null ? string.Empty : $" in {context}";
        if (property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new SimulatorConfigurationException($"{prefix}: '{name}'{where} must be true or false.");

        return property.GetBoolean();
    }

    private static double? OptionalNumber(JsonElement element, string name, string prefix, string context, List<string> errors)
    {
        if (!element.TryGetProperty(name, out JsonElement property))
            return null;

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetDouble(out double value) || !double.IsFinite(value))
        {
            errors.Add($"{prefix}: {context}: '{name}' must be a finite number.");
            return null;
        }

        return value;
    }

    private static void WriteRange(Utf8JsonWriter writer, string name, SignalAddressRange range)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("commonAddress", range.CommonAddress);
        writer.WriteNumber("startIoa", range.StartIoa);
        writer.WriteNumber("endIoa", range.EndIoa);
        writer.WriteEndObject();
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is double number)
            writer.WriteNumber(name, number);
        else
            writer.WriteNull(name);
    }

    private static void WriteSignalValue(Utf8JsonWriter writer, SignalValue value)
    {
        if (value.Type == ValueType.Digital)
            writer.WriteBooleanValue(value.Digital);
        else
            writer.WriteNumberValue(value.Analog);
    }
}

/// <summary>Reads and writes state/simulator.state.json; it only ever stores the latest state of each signal.</summary>
public static class SimulatorStateJson
{
    public const string TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fff'Z'";

    public static bool TryParse(string json, out PersistedSimulatorState? state, out string? error)
    {
        try
        {
            state = Parse(json);
            error = null;
            return true;
        }
        catch (SimulatorStateFormatException ex)
        {
            state = null;
            error = ex.Message;
            return false;
        }
    }

    public static PersistedSimulatorState Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new SimulatorStateFormatException("State file is empty.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new SimulatorStateFormatException($"State file is not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new SimulatorStateFormatException("State root JSON value must be an object.");

            if (!root.TryGetProperty("schemaVersion", out JsonElement versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out int schemaVersion))
            {
                throw new SimulatorStateFormatException("State 'schemaVersion' is required and must be an integer.");
            }

            if (schemaVersion > SimulatorJsonSchema.CurrentStateVersion)
            {
                throw new SimulatorStateFormatException(
                    $"Unsupported state schemaVersion {schemaVersion}; this build supports schemaVersion {SimulatorJsonSchema.CurrentStateVersion}.");
            }

            if (schemaVersion < 1)
                throw new SimulatorStateFormatException($"Unsupported state schemaVersion {schemaVersion}; schemaVersion must be 1.");

            if (schemaVersion != SimulatorJsonSchema.CurrentStateVersion)
                return Parse(SimulatorJsonSchema.MigrateState(json, schemaVersion));

            DateTimeOffset? lastSave = null;
            if (root.TryGetProperty("lastSaveTimestamp", out JsonElement saveElement) && saveElement.ValueKind != JsonValueKind.Null)
                lastSave = ParseTimestamp(saveElement, "lastSaveTimestamp");

            if (!root.TryGetProperty("signals", out JsonElement signalsElement) || signalsElement.ValueKind != JsonValueKind.Array)
                throw new SimulatorStateFormatException("State 'signals' is required and must be an array.");

            var signals = new List<PersistedSignalState>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            foreach (JsonElement entry in signalsElement.EnumerateArray())
            {
                string label = $"signals[{index}]";
                if (entry.ValueKind != JsonValueKind.Object)
                    throw new SimulatorStateFormatException($"State {label} must be an object.");

                if (!entry.TryGetProperty("signalId", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(idElement.GetString()))
                    throw new SimulatorStateFormatException($"State {label}: 'signalId' is required and must be a non-empty string.");

                string signalId = idElement.GetString()!.Trim();
                if (!seen.Add(signalId))
                    throw new SimulatorStateFormatException($"State contains duplicate signalId '{signalId}'.");

                if (!entry.TryGetProperty("value", out JsonElement valueElement))
                    throw new SimulatorStateFormatException($"State signal '{signalId}': 'value' is required.");

                SignalValue value;
                if (valueElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    value = SignalValue.FromDigital(valueElement.GetBoolean());
                else if (valueElement.ValueKind == JsonValueKind.Number && valueElement.TryGetDouble(out double analog) && double.IsFinite(analog))
                    value = SignalValue.FromAnalog(analog);
                else
                    throw new SimulatorStateFormatException($"State signal '{signalId}': 'value' must be true/false or a finite number.");

                if (!entry.TryGetProperty("quality", out JsonElement qualityElement) || qualityElement.ValueKind != JsonValueKind.String)
                    throw new SimulatorStateFormatException($"State signal '{signalId}': 'quality' is required and must be a string.");

                if (!SignalQualitySelection.TryParse(qualityElement.GetString(), out SignalQualitySelection quality, out string? qualityError))
                    throw new SimulatorStateFormatException($"State signal '{signalId}': {qualityError}");

                DateTimeOffset sourceTimestamp = RequireTimestamp(entry, "sourceTimestamp", signalId);
                DateTimeOffset lastChangedAt = RequireTimestamp(entry, "lastChangedAt", signalId);
                DateTimeOffset lastUpdatedAt = RequireTimestamp(entry, "lastUpdatedAt", signalId);

                signals.Add(new PersistedSignalState(signalId, value, quality.Name, sourceTimestamp, lastChangedAt, lastUpdatedAt));
                index++;
            }

            return new PersistedSimulatorState(schemaVersion, lastSave, signals);
        }
    }

    public static string Write(PersistedSimulatorState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.SchemaVersion != SimulatorJsonSchema.CurrentStateVersion)
            throw new ArgumentOutOfRangeException(nameof(state), state.SchemaVersion, "Unsupported state schema version.");

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", state.SchemaVersion);
            if (state.LastSaveTimestamp is DateTimeOffset lastSave)
                writer.WriteString("lastSaveTimestamp", FormatTimestamp(lastSave));
            else
                writer.WriteNull("lastSaveTimestamp");

            writer.WriteStartArray("signals");
            foreach (PersistedSignalState signal in state.Signals)
            {
                writer.WriteStartObject();
                writer.WriteString("signalId", signal.SignalId);
                writer.WritePropertyName("value");
                if (signal.Value.Type == ValueType.Digital)
                    writer.WriteBooleanValue(signal.Value.Digital);
                else
                    writer.WriteNumberValue(signal.Value.Analog);
                writer.WriteString("quality", signal.Quality);
                writer.WriteString("sourceTimestamp", FormatTimestamp(signal.SourceTimestamp));
                writer.WriteString("lastChangedAt", FormatTimestamp(signal.LastChangedAt));
                writer.WriteString("lastUpdatedAt", FormatTimestamp(signal.LastUpdatedAt));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToUniversalTime().UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset RequireTimestamp(JsonElement entry, string name, string signalId)
    {
        if (!entry.TryGetProperty(name, out JsonElement element))
            throw new SimulatorStateFormatException($"State signal '{signalId}': '{name}' is required.");

        return ParseTimestamp(element, $"signal '{signalId}'.{name}");
    }

    private static DateTimeOffset ParseTimestamp(JsonElement element, string label)
    {
        if (element.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset timestamp))
        {
            throw new SimulatorStateFormatException($"State '{label}' must be an ISO-8601 UTC timestamp.");
        }

        return DateTimeOffset.FromUnixTimeMilliseconds(timestamp.ToUnixTimeMilliseconds());
    }
}
