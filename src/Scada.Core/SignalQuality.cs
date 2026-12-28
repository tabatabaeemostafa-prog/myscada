using System.Globalization;

namespace Scada.Core;

/// <summary>Quality flags of a signal sample (IEC 60870-5-101/104 quality descriptor bit layout).</summary>
[Flags]
public enum SignalQuality : byte
{
    Good = 0,
    Invalid = 1,
    NotTopical = 2,
    Substituted = 4,
    Blocked = 8,
    Overflow = 16,
}

public static class SignalQualityExtensions
{
    /// <summary>True only when no quality flag at all is set.</summary>
    public static bool IsGood(this SignalQuality quality) => quality == SignalQuality.Good;

    /// <summary>Returns "Good" for a clean quality, otherwise the set flag names in bit order joined with ", ".</summary>
    public static string ToDisplayString(this SignalQuality quality)
    {
        if (quality == SignalQuality.Good)
            return "Good";

        var parts = new List<string>(5);
        if (quality.HasFlag(SignalQuality.Invalid)) parts.Add("Invalid");
        if (quality.HasFlag(SignalQuality.NotTopical)) parts.Add("NotTopical");
        if (quality.HasFlag(SignalQuality.Substituted)) parts.Add("Substituted");
        if (quality.HasFlag(SignalQuality.Blocked)) parts.Add("Blocked");
        if (quality.HasFlag(SignalQuality.Overflow)) parts.Add("Overflow");

        if (parts.Count == 0)
            return ((byte)quality).ToString(CultureInfo.InvariantCulture);

        return string.Join(", ", parts);
    }
}
