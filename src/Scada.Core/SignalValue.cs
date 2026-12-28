using System.Globalization;

namespace Scada.Core;

/// <summary>Kind of a phase-0 signal value.</summary>
public enum ValueType
{
    Digital,
    Analog,
}

/// <summary>
/// Protocol-independent value of a single signal. Only the field matching <see cref="Type"/> is meaningful.
/// </summary>
public readonly record struct SignalValue(ValueType Type, bool Digital, double Analog)
{
    public static SignalValue FromDigital(bool value) => new(ValueType.Digital, value, 0d);

    public static SignalValue FromAnalog(double value) => new(ValueType.Analog, false, value);

    /// <summary>Formats the value with invariant culture (digital: True/False, analog: round-trip G9).</summary>
    public string ToDisplayString()
    {
        return Type switch
        {
            ValueType.Digital => Digital ? "True" : "False",
            ValueType.Analog => Analog.ToString("G9", CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unsupported value type '{Type}'."),
        };
    }
}
