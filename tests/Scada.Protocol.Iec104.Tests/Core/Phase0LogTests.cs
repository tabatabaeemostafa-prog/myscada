using System.Text;
using Scada.Core;
using Scada.Protocol.Iec104.Tests.Support;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Core;

public class Phase0LogTests
{
    private static int CountNonEmptyLines(string text)
        => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;

    [Fact]
    public void NullPhase0Log_IsSingleton_AndAcceptsEveryCall()
    {
        var log = NullPhase0Log.Instance;

        Assert.NotNull(log);
        Assert.Same(log, NullPhase0Log.Instance);

        var fields = new Dictionary<string, object?> { ["attempt"] = 2, ["detail"] = null };
        var ex = Record.Exception(() =>
        {
            log.Info("evt_info", fields);
            log.Warn("evt_warn", fields);
            log.Error("evt_error", ex: null, fields);
            log.Error("evt_error2", new InvalidOperationException("boom"), fields);
        });

        Assert.Null(ex);
    }

    [Fact]
    public void TextWriterPhase0Log_WritesOneLinePerEntry_WithEventNameLevelAndFields()
    {
        var writer = new StringWriter();
        var time = new FixedTimeProvider(new DateTimeOffset(2031, 5, 6, 7, 8, 9, 123, TimeSpan.Zero));
        var log = new TextWriterPhase0Log(writer, time);

        log.Info("simulator_started", new Dictionary<string, object?> { ["port"] = 2404, ["type"] = "Digital" });
        log.Warn("retry_scheduled", new Dictionary<string, object?> { ["attempt"] = 2, ["delay_ms"] = 50 });
        log.Error("retry_exhausted", new InvalidOperationException("connect refused"), new Dictionary<string, object?> { ["attempt"] = 3 });

        string output = writer.ToString();
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);

        Assert.True(output.Contains("simulator_started", StringComparison.Ordinal), output);
        Assert.True(output.Contains("port", StringComparison.Ordinal), output);
        Assert.True(output.Contains("2404", StringComparison.Ordinal), output);
        Assert.True(lines[0].Contains("info", StringComparison.OrdinalIgnoreCase), lines[0]);

        Assert.True(output.Contains("retry_scheduled", StringComparison.Ordinal), output);
        Assert.True(lines[1].Contains("warn", StringComparison.OrdinalIgnoreCase), lines[1]);
        Assert.True(output.Contains("attempt", StringComparison.Ordinal), output);
        Assert.True(lines[1].Contains("2", StringComparison.Ordinal), lines[1]);
        Assert.True(lines[1].Contains("50", StringComparison.Ordinal), lines[1]);

        Assert.True(output.Contains("retry_exhausted", StringComparison.Ordinal), output);
        Assert.True(lines[2].Contains("error", StringComparison.OrdinalIgnoreCase), lines[2]);
        Assert.True(output.Contains("InvalidOperationException", StringComparison.Ordinal), output);
        Assert.True(output.Contains("connect refused", StringComparison.Ordinal), output);
    }

    [Fact]
    public void TextWriterPhase0Log_UsesInjectedTimeProvider()
    {
        var writer = new StringWriter();
        var time = new FixedTimeProvider(new DateTimeOffset(2031, 5, 6, 7, 8, 9, 123, TimeSpan.Zero));
        var log = new TextWriterPhase0Log(writer, time);

        log.Info("event_with_fake_clock", new Dictionary<string, object?>());

        string output = writer.ToString();
        Assert.True(output.Contains("2031", StringComparison.Ordinal), output);
        Assert.True(CountNonEmptyLines(output) == 1, "expected exactly one log line");
    }

    [Fact]
    public void TextWriterPhase0Log_ErrorWithNullException_IsStillSingleLine()
    {
        var writer = new StringWriter();
        var log = new TextWriterPhase0Log(writer, new FixedTimeProvider(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        log.Error("evt_null_ex", ex: null, new Dictionary<string, object?> { ["reason"] = "x" });

        string output = writer.ToString();
        Assert.True(output.Contains("evt_null_ex", StringComparison.Ordinal), output);
        Assert.Equal(1, CountNonEmptyLines(output));
    }

    [Fact]
    public void TextWriterPhase0Log_SanitizesEmbeddedNewlinesInFieldsAndExceptionMessages()
    {
        var writer = new StringWriter();
        var log = new TextWriterPhase0Log(writer, new FixedTimeProvider(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        log.Warn("injected_event", new Dictionary<string, object?>
        {
            ["detail"] = "line1\nline2\r\nFAKE|state=Failed|attempt=0|reason=fake",
        });
        log.Error(
            "injected_error",
            new InvalidOperationException("boom\r\nsecond line\nthird line"),
            new Dictionary<string, object?> { ["field\r\nname"] = "value\nwith\nbreaks" });

        string output = writer.ToString();
        // Newlines in field values / exception messages must be flattened so one log record stays one line.
        Assert.Equal(2, CountNonEmptyLines(output));
        Assert.True(output.Contains("injected_event", StringComparison.Ordinal), output);
        Assert.True(output.Contains("injected_error", StringComparison.Ordinal), output);
    }

    [Fact]
    public async Task TextWriterPhase0Log_IsSafeForConcurrentWriters()
    {
        var writer = new StringWriter();
        var log = new TextWriterPhase0Log(writer, new FixedTimeProvider(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        const int workers = 8;
        const int entriesPerWorker = 25;
        var tasks = Enumerable.Range(0, workers).Select(worker => Task.Run(() =>
        {
            for (int i = 0; i < entriesPerWorker; i++)
                log.Info("concurrent_event", new Dictionary<string, object?> { ["worker"] = worker, ["i"] = i });
        })).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        string output = writer.ToString();
        Assert.Equal(workers * entriesPerWorker, CountNonEmptyLines(output));
    }
}
