using System.Globalization;
using System.Text;

namespace Scada.Core;

/// <summary>Formats the machine-readable SAMPLE and STATE lines written to the console client's stdout.</summary>
public static class ConsoleFormatter
{
    private const string TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fff'Z'";

    public static string FormatSample(SignalSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);

        SignalValue value = sample.Value;
        return string.Concat(
            "SAMPLE|rtu=", Sanitize(sample.SignalId.RtuId),
            "|point=", Sanitize(sample.SignalId.PointId),
            "|type=", value.Type.ToString(),
            "|value=", value.ToDisplayString(),
            "|quality=", sample.Quality.ToDisplayString(),
            "|src=", FormatTimestamp(sample.SourceTimestamp),
            "|recv=", FormatTimestamp(sample.ReceiveTimestamp),
            "|state=", sample.CommunicationState.ToString(),
            "|reason=", sample.ChangeReason.ToString());
    }

    public static string FormatState(CommunicationState state, int attempt, string reason)
    {
        return string.Concat(
            "STATE|state=", state.ToString(),
            "|attempt=", attempt.ToString(CultureInfo.InvariantCulture),
            "|reason=", SanitizeReason(reason));
    }

    /// <summary>
    /// Formats one endpoint-scoped sample of the config-driven console client. The endpoint, signal identity,
    /// display name and configured IEC 104 address are carried explicitly so signals from multiple endpoints and
    /// multiple common addresses stay unambiguous.
    /// </summary>
    public static string FormatClientSample(
        string endpointId,
        ClientSignalConfiguration signal,
        SignalSample sample)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(sample);

        SignalValue value = sample.Value;
        return string.Concat(
            "SAMPLE|endpoint_id=", Sanitize(endpointId),
            "|signal_id=", Sanitize(signal.SignalId),
            "|display_name=", Sanitize(signal.DisplayName),
            "|type=", value.Type.ToString(),
            "|common_address=", signal.CommonAddress.ToString(CultureInfo.InvariantCulture),
            "|information_object_address=", signal.InformationObjectAddress.ToString(CultureInfo.InvariantCulture),
            "|value=", value.ToDisplayString(),
            "|quality=", sample.Quality.ToDisplayString(),
            "|src=", FormatTimestamp(sample.SourceTimestamp),
            "|recv=", FormatTimestamp(sample.ReceiveTimestamp),
            "|state=", sample.CommunicationState.ToString(),
            "|reason=", sample.ChangeReason.ToString());
    }

    public static string FormatClientState(string endpointId, CommunicationState state, int attempt, string reason)
    {
        return string.Concat(
            "STATE|endpoint_id=", Sanitize(endpointId),
            "|state=", state.ToString(),
            "|attempt=", attempt.ToString(CultureInfo.InvariantCulture),
            "|reason=", SanitizeReason(reason));
    }

    private static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToUniversalTime().UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    private static string SanitizeReason(string? reason)
    {
        string sanitized = Sanitize(reason);
        return sanitized.Length == 0 ? "unspecified" : sanitized;
    }

    /// <summary>
    /// Keeps a single stdout record intact: control characters (including CR/LF) and Unicode line separators become
    /// spaces, and the field separator '|' becomes '/'.
    /// </summary>
    private static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            builder.Append(c switch
            {
                '|' => '/',
                '\u2028' or '\u2029' => ' ',
                _ when char.IsControl(c) => ' ',
                _ => c,
            });
        }

        return builder.ToString();
    }
}
