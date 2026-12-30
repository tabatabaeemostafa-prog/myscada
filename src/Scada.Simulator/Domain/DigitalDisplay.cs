namespace Scada.Simulator.Domain;

/// <summary>
/// Single place that maps the internal boolean of a digital signal to the descriptive GUI text.
/// The IEC 104 wire value and the Console Client output stay true/false; only the simulator GUI uses OPEN/CLOSED.
/// </summary>
public static class DigitalDisplay
{
    public const string FalseText = "OPEN (False)";
    public const string TrueText = "CLOSED (True)";

    public static string Format(bool value) => value ? TrueText : FalseText;

    public static bool TryParse(string? text, out bool value)
    {
        if (bool.TryParse(text?.Trim(), out value))
            return true;

        switch (text?.Trim().ToUpperInvariant())
        {
            case "OPEN":
            case "OPEN (FALSE)":
            case "OFF":
            case "0":
            case "FALSE":
                value = false;
                return true;

            case "CLOSED":
            case "CLOSED (TRUE)":
            case "ON":
            case "1":
            case "TRUE":
                value = true;
                return true;

            default:
                value = false;
                return false;
        }
    }
}
