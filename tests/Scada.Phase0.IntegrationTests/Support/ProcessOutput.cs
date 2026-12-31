using System.Globalization;
using System.Text.RegularExpressions;

namespace Scada.Phase0.IntegrationTests.Support;

/// <summary>One parsed <c>SAMPLE|...</c> line from the console client's stdout.</summary>
internal sealed class SampleLine
{
    public SampleLine(int lineNumber, string raw, IReadOnlyDictionary<string, string> fields)
    {
        LineNumber = lineNumber;
        Raw = raw;
        Fields = fields;
    }

    /// <summary>Zero-based index among the non-empty stdout lines.</summary>
    public int LineNumber { get; }

    public string Raw { get; }

    public IReadOnlyDictionary<string, string> Fields { get; }

    public string EndpointId => Fields["endpoint_id"];

    public string SignalId => Fields["signal_id"];

    public string DisplayName => Fields["display_name"];

    public string Type => Fields["type"];

    public string CommonAddress => Fields["common_address"];

    public string InformationObjectAddress => Fields["information_object_address"];

    public string Value => Fields["value"];

    public string Quality => Fields["quality"];

    public string Src => Fields["src"];

    public string Recv => Fields["recv"];

    public string State => Fields["state"];

    public string Reason => Fields["reason"];
}

/// <summary>One parsed <c>STATE|...</c> line from the console client's stdout.</summary>
internal sealed class StateLine
{
    public StateLine(int lineNumber, string raw, IReadOnlyDictionary<string, string> fields)
    {
        LineNumber = lineNumber;
        Raw = raw;
        Fields = fields;
    }

    /// <summary>Zero-based index among the non-empty stdout lines.</summary>
    public int LineNumber { get; }

    public string Raw { get; }

    public IReadOnlyDictionary<string, string> Fields { get; }

    public string EndpointId => Fields["endpoint_id"];

    public string State => Fields["state"];

    public string Attempt => Fields["attempt"];

    public string Reason => Fields["reason"];

    public int AttemptNumber => int.Parse(Attempt, NumberStyles.None, CultureInfo.InvariantCulture);
}

/// <summary>
/// Strict parser/validator for console-client stdout. The contract allows only two line shapes, with fixed field
/// order and no extra text:
/// <c>SAMPLE|endpoint_id=...|signal_id=...|display_name=...|type=...|common_address=...|information_object_address=...|value=...|quality=...|src=...Z|recv=...Z|state=...|reason=...</c>
/// and <c>STATE|endpoint_id=...|state=...|attempt=...|reason=...</c>.
/// </summary>
internal sealed class ConsoleOutput
{
    private static readonly string[] SampleKeys =
    [
        "endpoint_id", "signal_id", "display_name", "type", "common_address", "information_object_address",
        "value", "quality", "src", "recv", "state", "reason",
    ];

    private static readonly string[] StateKeys = ["endpoint_id", "state", "attempt", "reason"];

    private static readonly Regex TimestampPattern =
        new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private ConsoleOutput(IReadOnlyList<SampleLine> samples, IReadOnlyList<StateLine> states)
    {
        Samples = samples;
        States = states;
    }

    public IReadOnlyList<SampleLine> Samples { get; }

    public IReadOnlyList<StateLine> States { get; }

    public static ConsoleOutput Parse(string stdout)
    {
        ArgumentNullException.ThrowIfNull(stdout);

        var samples = new List<SampleLine>();
        var states = new List<StateLine>();

        string[] rawLines = stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int lineNumber = 0;
        foreach (string rawLine in rawLines)
        {
            string line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
                continue; // blank line / trailing newline

            if (line.StartsWith("SAMPLE|", StringComparison.Ordinal))
            {
                samples.Add(new SampleLine(lineNumber, line, ParseFields(line, "SAMPLE", SampleKeys)));
            }
            else if (line.StartsWith("STATE|", StringComparison.Ordinal))
            {
                states.Add(new StateLine(lineNumber, line, ParseFields(line, "STATE", StateKeys)));
            }
            else
            {
                throw new FormatException(
                    $"Unexpected stdout line {lineNumber + 1}: stdout must contain only SAMPLE|/STATE| lines, got '{line}'.");
            }

            lineNumber++;
        }

        return new ConsoleOutput(samples, states);
    }

    public static bool IsWellFormedTimestamp(string text)
        => text is not null && TimestampPattern.IsMatch(text);

    public static DateTimeOffset ParseTimestamp(string text)
    {
        if (!IsWellFormedTimestamp(text))
            throw new FormatException($"Timestamp '{text}' is not in the required yyyy-MM-ddTHH:mm:ss.fffZ UTC format.");

        return DateTimeOffset.ParseExact(
            text,
            "yyyy-MM-ddTHH:mm:ss.fffZ",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    private static Dictionary<string, string> ParseFields(string line, string prefix, string[] expectedKeys)
    {
        string[] parts = line.Split('|');
        if (parts.Length != expectedKeys.Length + 1 || !string.Equals(parts[0], prefix, StringComparison.Ordinal))
        {
            throw new FormatException(
                $"Malformed {prefix} line: expected {expectedKeys.Length + 1} '|'-separated segments " +
                $"('{prefix}|{string.Join("|", expectedKeys.Select(k => k + "=..."))}'), got '{line}'.");
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < expectedKeys.Length; i++)
        {
            string part = parts[i + 1];
            int eq = part.IndexOf('=');
            if (eq <= 0)
                throw new FormatException($"Malformed segment '{part}' in {prefix} line: '{line}'.");

            string key = part[..eq];
            string value = part[(eq + 1)..];
            if (!string.Equals(key, expectedKeys[i], StringComparison.Ordinal))
            {
                throw new FormatException(
                    $"Unexpected field '{key}' at position {i + 1} in {prefix} line (expected '{expectedKeys[i]}'): '{line}'.");
            }

            if (!fields.TryAdd(key, value))
                throw new FormatException($"Duplicate field '{key}' in {prefix} line: '{line}'.");

            if (value.Length == 0)
                throw new FormatException($"Empty value for field '{key}' in {prefix} line: '{line}'.");
        }

        return fields;
    }
}
