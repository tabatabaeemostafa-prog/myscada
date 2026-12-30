using System.Text;
using Scada.Core;

namespace Scada.Simulator.Domain;

/// <summary>
/// Named simulator quality presets mapped onto the five IEC 60870-5-101/104 quality descriptor bits.
/// The chosen preset name is preserved for display and persistence; raw flag combinations are accepted as well.
/// Note: Uncertain and Stale both map to NotTopical on the wire (the IEC descriptor has no separate uncertainty bit).
/// </summary>
public sealed record SignalQualitySelection(string Name, SignalQuality Flags)
{
    public static readonly SignalQualitySelection Good = new("Good", SignalQuality.Good);
    public static readonly SignalQualitySelection Bad = new("Bad", SignalQuality.Invalid);
    public static readonly SignalQualitySelection Uncertain = new("Uncertain", SignalQuality.NotTopical);
    public static readonly SignalQualitySelection CommunicationLost = new("CommunicationLost", SignalQuality.Invalid | SignalQuality.NotTopical);
    public static readonly SignalQualitySelection Stale = new("Stale", SignalQuality.NotTopical);
    public static readonly SignalQualitySelection Substituted = new("Substituted", SignalQuality.Substituted);
    public static readonly SignalQualitySelection OutOfRange = new("OutOfRange", SignalQuality.Overflow);

    public static IReadOnlyList<SignalQualitySelection> Presets { get; } =
    [
        Good, Bad, Uncertain, CommunicationLost, Stale, Substituted, OutOfRange,
    ];

    public static bool TryParse(string? text, out SignalQualitySelection selection, out string? error)
    {
        selection = Good;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Quality must not be empty. Expected one of: Good, Bad, Uncertain, CommunicationLost, Stale, Substituted, OutOfRange, or a comma-separated flag list.";
            return false;
        }

        string trimmed = text.Trim();
        string compact = Compact(trimmed);
        SignalQualitySelection? preset = compact switch
        {
            "good" => Good,
            "bad" => Bad,
            "uncertain" => Uncertain,
            "communicationlost" => CommunicationLost,
            "stale" => Stale,
            "substituted" => Substituted,
            "outofrange" => OutOfRange,
            _ => null,
        };

        if (preset is not null)
        {
            selection = preset;
            return true;
        }

        SignalQuality flags = SignalQuality.Good;
        bool any = false;
        foreach (string part in trimmed.Split([',', '+'], StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0)
            {
                error = $"Invalid quality '{text}': empty flag in list. Expected flag names: good, invalid, nottopical, substituted, blocked, overflow.";
                return false;
            }

            switch (Compact(part))
            {
                case "good":
                case "valid":
                    break;
                case "invalid":
                case "bad":
                    flags |= SignalQuality.Invalid;
                    break;
                case "nottopical":
                case "nontopical":
                    flags |= SignalQuality.NotTopical;
                    break;
                case "substituted":
                    flags |= SignalQuality.Substituted;
                    break;
                case "blocked":
                    flags |= SignalQuality.Blocked;
                    break;
                case "overflow":
                case "outofrange":
                    flags |= SignalQuality.Overflow;
                    break;
                default:
                    error = $"Invalid quality '{text}'. Expected one of: Good, Bad, Uncertain, CommunicationLost, Stale, Substituted, OutOfRange, or a comma-separated flag list (good, invalid, nottopical, substituted, blocked, overflow).";
                    return false;
            }

            any = true;
        }

        if (!any)
        {
            error = $"Invalid quality '{text}'.";
            return false;
        }

        selection = new SignalQualitySelection(flags.ToDisplayString(), flags);
        return true;
    }

    /// <summary>Parses a known quality string or throws a validation exception with a clear message.</summary>
    public static SignalQualitySelection Parse(string? text)
    {
        if (!TryParse(text, out SignalQualitySelection selection, out string? error))
            throw new SignalValidationException(error ?? "Invalid quality.");

        return selection;
    }

    public override string ToString() => Name;

    private static string Compact(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is ' ' or '_' or '-')
                continue;
            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}
