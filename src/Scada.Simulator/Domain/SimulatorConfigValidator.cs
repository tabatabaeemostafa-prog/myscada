using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Scada.Core;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Domain;

/// <summary>Validation rules for simulator configuration, signal definitions and value updates.</summary>
public static class SimulatorConfigValidator
{
    public const int MaxInformationObjectAddress = 0xFF_FFFF;
    public const int MaxDecimals = 6;

    public static void Validate(SimulatorConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<string>();
        const string prefix = "Invalid simulator configuration";

        if (config.SchemaVersion != SimulatorConfig.CurrentSchemaVersion)
            errors.Add($"{prefix}: unsupported schemaVersion {config.SchemaVersion}; supported version is {SimulatorConfig.CurrentSchemaVersion}.");

        if (string.IsNullOrWhiteSpace(config.SimulatorName) || ContainsControl(config.SimulatorName))
            errors.Add($"{prefix}: simulatorName must be a non-empty single-line text.");

        if (string.IsNullOrWhiteSpace(config.BindAddress) ||
            !IPAddress.TryParse(config.BindAddress, out IPAddress? address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
            errors.Add($"{prefix}: bindAddress '{config.BindAddress}' must be an IPv4 address such as 127.0.0.1.");

        if (config.TcpPort is < 1 or > 65535)
            errors.Add($"{prefix}: tcpPort {config.TcpPort} must be between 1 and 65535.");

        if (config.AddressRanges is null)
        {
            errors.Add($"{prefix}: addressRanges is required.");
            throw new SimulatorConfigurationException(string.Join(Environment.NewLine, errors));
        }

        ValidateRange(config.AddressRanges.Digital, "digital", errors);
        ValidateRange(config.AddressRanges.Analog, "analog", errors);
        if (config.AddressRanges.Digital is not null &&
            config.AddressRanges.Analog is not null &&
            config.AddressRanges.Digital.Overlaps(config.AddressRanges.Analog))
        {
            errors.Add($"{prefix}: digital range ({config.AddressRanges.Digital}) overlaps analog range ({config.AddressRanges.Analog}); digital and analog address ranges must be disjoint when they share a common address.");
        }

        if (config.Scenario is null)
            errors.Add($"{prefix}: scenario settings are required (use enabled=false to disable).");
        else if (config.Scenario.IntervalMs <= 0)
            errors.Add($"{prefix}: scenario.intervalMs must be positive.");

        if (config.Signals is null)
        {
            errors.Add($"{prefix}: signals list is required.");
            throw new SimulatorConfigurationException(string.Join(Environment.NewLine, errors));
        }

        var signalIds = new HashSet<string>(StringComparer.Ordinal);
        var addresses = new Dictionary<(int CommonAddress, int Ioa), string>();
        for (int index = 0; index < config.Signals.Count; index++)
        {
            SimulatorSignalDefinition? signal = config.Signals[index];
            string label = signal is null ? $"signals[{index}]" : $"signals[{index}] ('{signal.SignalId}')";

            if (signal is null)
            {
                errors.Add($"{prefix}: {label} must not be null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(signal.SignalId) || signal.SignalId != signal.SignalId.Trim() || ContainsControl(signal.SignalId))
            {
                errors.Add($"{prefix}: {label} signalId must be a non-empty trimmed single-line text.");
            }
            else if (!signalIds.Add(signal.SignalId))
            {
                errors.Add($"{prefix}: duplicate signalId '{signal.SignalId}' at {label}: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}; every signal must have a unique signalId.");
            }

            if (string.IsNullOrWhiteSpace(signal.DisplayName) || ContainsControl(signal.DisplayName))
                errors.Add($"{prefix}: {label} displayName must be a non-empty single-line text.");

            bool digitalType = signal.Kind == SignalKind.Digital && signal.TypeId == PointCatalog.DigitalTypeId;
            bool analogType = signal.Kind == SignalKind.Analog && signal.TypeId == PointCatalog.AnalogTypeId;
            if (!digitalType && !analogType)
            {
                errors.Add($"{prefix}: incompatible kind/typeId: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}; digital requires typeId=30 (M_SP_TB_1) and analog requires typeId=36 (M_ME_TF_1).");
            }

            bool addressFieldsValid = true;
            if (signal.CommonAddress is < 1 or > 65535)
            {
                errors.Add($"{prefix}: invalid common address: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}; common address must be between 1 and 65535.");
                addressFieldsValid = false;
            }

            if (signal.Ioa is < 0 or > MaxInformationObjectAddress)
            {
                errors.Add($"{prefix}: invalid information object address: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}; IOA must be between 0 and {MaxInformationObjectAddress} (24-bit IEC 104 address space).");
                addressFieldsValid = false;
            }

            if (addressFieldsValid)
            {
                SignalAddressRange? range = config.AddressRanges.Digital is null || config.AddressRanges.Analog is null
                    ? null
                    : config.AddressRanges.For(signal.Kind);
                if (range is not null && !range.Contains(signal.CommonAddress, signal.Ioa))
                {
                    errors.Add($"{prefix}: address outside {signal.Kind.ToString().ToLowerInvariant()} range: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}; expected {range}.");
                }

                var key = (signal.CommonAddress, signal.Ioa);
                if (addresses.TryGetValue(key, out string? existingSignalId))
                {
                    errors.Add($"{prefix}: duplicate (CA, IOA): signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId} conflicts with signalId='{existingSignalId}'.");
                }
                else
                {
                    addresses.Add(key, signal.SignalId);
                }
            }

            if (signal.InitialQuality is null)
                errors.Add($"{prefix}: {label} quality is required.");

            if (signal.Kind == SignalKind.Analog)
            {
                if (signal.MinValue is not double min || signal.MaxValue is not double max)
                {
                    errors.Add($"{prefix}: analog signal requires minValue and maxValue: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}.");
                }
                else if (!IsShortFloat(min) || !IsShortFloat(max) || min > max)
                {
                    errors.Add($"{prefix}: invalid analog range: signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}; minValue={min.ToString(CultureInfo.InvariantCulture)}, maxValue={max.ToString(CultureInfo.InvariantCulture)} must be finite short floats with minValue <= maxValue.");
                }

                if (signal.Decimals is < 0 or > MaxDecimals)
                    errors.Add($"{prefix}: invalid decimals for signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}: {signal.Decimals}; decimals must be between 0 and {MaxDecimals}.");
            }

            try
            {
                NormalizeAndValidateValue(signal, signal.InitialValue);
            }
            catch (SignalValidationException ex)
            {
                errors.Add($"{prefix}: invalid initialValue for signalId='{signal.SignalId}', ca={signal.CommonAddress}, ioa={signal.Ioa}, typeId={signal.TypeId}: {ex.Message}");
            }
        }

        if (errors.Count > 0)
            throw new SimulatorConfigurationException(string.Join(Environment.NewLine, errors));
    }

    /// <summary>Validates an analog text input (invariant culture) and returns it rounded to the configured decimals.</summary>
    public static double ParseAnalogInput(SimulatorSignalDefinition signal, string? text)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.Kind != SignalKind.Analog)
            throw new ArgumentException("Signal is not analog.", nameof(signal));

        if (string.IsNullOrWhiteSpace(text))
            throw new SignalValidationException($"Value for '{signal.SignalId}' must be a number.");

        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            throw new SignalValidationException($"Value '{text.Trim()}' for '{signal.SignalId}' is not a valid number. Use a decimal number such as 12.5 (invariant culture).");

        if (!double.IsFinite(parsed))
            throw new SignalValidationException($"Value '{text.Trim()}' for '{signal.SignalId}' must be a finite number (NaN and Infinity are not allowed).");

        return NormalizeAnalog(signal, parsed);
    }

    /// <summary>Validates and normalizes a value for the signal (analog rounded to the configured decimals).</summary>
    public static SignalValue NormalizeAndValidateValue(SimulatorSignalDefinition signal, SignalValue value)
    {
        ArgumentNullException.ThrowIfNull(signal);

        if (signal.Kind == SignalKind.Digital)
        {
            if (value.Type != ValueType.Digital)
                throw new SignalValidationException($"Signal '{signal.SignalId}' is digital and requires a true/false value.");

            return SignalValue.FromDigital(value.Digital);
        }

        if (value.Type != ValueType.Analog)
            throw new SignalValidationException($"Signal '{signal.SignalId}' is analog and requires a numeric value.");

        return SignalValue.FromAnalog(NormalizeAnalog(signal, value.Analog));
    }

    private static double NormalizeAnalog(SimulatorSignalDefinition signal, double value)
    {
        if (!double.IsFinite(value))
            throw new SignalValidationException($"Value for '{signal.SignalId}' must be finite (NaN and Infinity are not allowed).");

        if (!float.IsFinite((float)value))
            throw new SignalValidationException($"Value {value.ToString("G17", CultureInfo.InvariantCulture)} for '{signal.SignalId}' is outside the IEC 104 short-float range.");

        double min = signal.MinValue ?? double.NegativeInfinity;
        double max = signal.MaxValue ?? double.PositiveInfinity;
        if (value < min || value > max)
        {
            throw new SignalValidationException(
                $"Value {value.ToString("G17", CultureInfo.InvariantCulture)} for '{signal.SignalId}' is outside the allowed range {Format(min)}..{Format(max)}.");
        }

        double rounded = Math.Round(value, signal.Decimals, MidpointRounding.AwayFromZero);
        if (rounded < min || rounded > max)
        {
            throw new SignalValidationException(
                $"Value {value.ToString("G17", CultureInfo.InvariantCulture)} for '{signal.SignalId}' becomes {rounded.ToString("G17", CultureInfo.InvariantCulture)} after rounding to {signal.Decimals} decimals, which is outside the allowed range {Format(min)}..{Format(max)}.");
        }

        if (!float.IsFinite((float)rounded))
            throw new SignalValidationException($"Value {rounded.ToString("G17", CultureInfo.InvariantCulture)} for '{signal.SignalId}' is outside the IEC 104 short-float range.");

        return rounded;
    }

    public static PointConfiguration ToPointConfiguration(SimulatorSignalDefinition signal)
    {
        ArgumentNullException.ThrowIfNull(signal);

        string id = signal.SignalId.Trim();
        int separator = id.IndexOf('.');
        SignalId coreId = separator > 0 && separator < id.Length - 1
            ? new SignalId(id[..separator], id[(separator + 1)..])
            : new SignalId("SIM", id);

        ValueType valueType = signal.Kind == SignalKind.Digital ? ValueType.Digital : ValueType.Analog;
        return new PointConfiguration(coreId, signal.CommonAddress, signal.Ioa, signal.TypeId, valueType);
    }

    private static void ValidateRange(SignalAddressRange? range, string name, List<string> errors)
    {
        const string prefix = "Invalid simulator configuration";
        if (range is null)
        {
            errors.Add($"{prefix}: addressRanges.{name} is required.");
            return;
        }

        if (range.CommonAddress is < 1 or > 65535)
            errors.Add($"{prefix}: addressRanges.{name}.commonAddress {range.CommonAddress} must be between 1 and 65535.");

        if (range.StartIoa is < 0 or > MaxInformationObjectAddress || range.EndIoa is < 0 or > MaxInformationObjectAddress)
            errors.Add($"{prefix}: addressRanges.{name} IOA bounds {range.StartIoa}..{range.EndIoa} must be between 0 and {MaxInformationObjectAddress}.");

        if (range.EndIoa < range.StartIoa)
            errors.Add($"{prefix}: addressRanges.{name}.endIoa ({range.EndIoa}) must be greater than or equal to startIoa ({range.StartIoa}).");
    }

    private static bool IsShortFloat(double value) => double.IsFinite(value) && float.IsFinite((float)value);

    private static bool ContainsControl(string text)
    {
        foreach (char c in text)
        {
            if (char.IsControl(c))
                return true;
        }

        return false;
    }

    private static string Format(double value)
        => double.IsInfinity(value) ? (value < 0 ? "-inf" : "+inf") : value.ToString("G9", CultureInfo.InvariantCulture);
}
