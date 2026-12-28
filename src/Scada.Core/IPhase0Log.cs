using System.Globalization;
using System.Text;

namespace Scada.Core;

/// <summary>Structured diagnostic log used by phase-0 components. Never written to stdout by the console client.</summary>
public interface IPhase0Log
{
    void Info(string eventName, IReadOnlyDictionary<string, object?> fields);

    void Warn(string eventName, IReadOnlyDictionary<string, object?> fields);

    void Error(string eventName, Exception? ex, IReadOnlyDictionary<string, object?> fields);
}

/// <summary>Log sink that discards every entry (useful for tests and library callers without logging).</summary>
public sealed class NullPhase0Log : IPhase0Log
{
    private NullPhase0Log()
    {
    }

    public static NullPhase0Log Instance { get; } = new();

    public void Info(string eventName, IReadOnlyDictionary<string, object?> fields)
    {
    }

    public void Warn(string eventName, IReadOnlyDictionary<string, object?> fields)
    {
    }

    public void Error(string eventName, Exception? ex, IReadOnlyDictionary<string, object?> fields)
    {
    }
}

/// <summary>
/// Thread-safe single-line text log: UTC timestamp, level, event name, structured fields and optional exception.
/// Carriage returns, line feeds and pipes in values are flattened so one entry always stays on one line.
/// </summary>
public sealed class TextWriterPhase0Log : IPhase0Log
{
    private readonly TextWriter _writer;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    public TextWriterPhase0Log(TextWriter writer, TimeProvider? timeProvider = null)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Info(string eventName, IReadOnlyDictionary<string, object?> fields)
        => Write("info", eventName, null, fields);

    public void Warn(string eventName, IReadOnlyDictionary<string, object?> fields)
        => Write("warn", eventName, null, fields);

    public void Error(string eventName, Exception? ex, IReadOnlyDictionary<string, object?> fields)
        => Write("error", eventName, ex, fields);

    private void Write(string level, string eventName, Exception? ex, IReadOnlyDictionary<string, object?>? fields)
    {
        var line = new StringBuilder(160);
        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();
        line.Append(now.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        line.Append(' ').Append(level);
        line.Append(' ').Append(Flatten(eventName));

        if (fields is not null)
        {
            foreach (KeyValuePair<string, object?> field in fields)
            {
                line.Append(' ');
                line.Append(Flatten(field.Key));
                line.Append('=');
                line.Append(FormatValue(field.Value));
            }
        }

        if (ex is not null)
        {
            line.Append(" error=");
            line.Append(Flatten(ex.GetType().FullName ?? ex.GetType().Name));
            line.Append(": ");
            line.Append(Flatten(ex.Message));
        }

        lock (_gate)
        {
            _writer.WriteLine(line.ToString());
            _writer.Flush();
        }
    }

    private static string FormatValue(object? value)
    {
        string text = value switch
        {
            null => "null",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty,
        };
        return Flatten(text);
    }

    private static string Flatten(string? text)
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
                _ when char.IsControl(c) => ' ', // CR/LF/ESC and other control characters never reach the terminal raw
                _ => c,
            });
        }

        return builder.ToString();
    }
}
