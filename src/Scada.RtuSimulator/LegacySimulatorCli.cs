using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Scada.Core;
using Scada.Protocol.Iec104;
using ValueType = Scada.Core.ValueType;

namespace Scada.RtuSimulator;

internal static class LegacySimulatorCli
{
    private const int ExitOk = 0;
    private const int ExitRuntimeError = 1;
    private const int ExitInvalidArguments = 64;

    internal const string Usage =
        """
        Scada.RtuSimulator - IEC 60870-5-104 outstation simulator (Avalonia GUI by default, legacy single-point console mode with flags).

        Usage:
          dotnet Scada.RtuSimulator.dll                     Start the simulator GUI with config/simulator.config.json and state/simulator.state.json
          dotnet Scada.RtuSimulator.dll --gui [options]     Start the GUI with optional --config <path> and --state <path>
          dotnet Scada.RtuSimulator.dll [legacy options]    Run the legacy single-point read-only console outstation

        GUI options:
          --gui                     Start the Avalonia simulator GUI
          --config <path>           Simulator configuration file (default: config/simulator.config.json)
          --state <path>            Simulator state file (default: state/simulator.state.json)

        Legacy options:
          --bind <ipv4>             Bind IPv4 address (default: 127.0.0.1)
          --port <1..65535>         TCP port (default: 2404)
          --type <digital|analog>   Point type (default: digital)
          --interval-ms <ms>        Deterministic value change interval, > 0 (default: 1000)
          --initial <value>         Initial value: true|false for digital, finite number for analog
          --quality <flags>         good | invalid | numeric bits | comma-separated flag names (default: good)
          --drop-after-ms <ms>      Stop listening and close connections after this delay, > 0
          --restore-after-ms <ms>   Start listening again after this delay; requires --drop-after-ms and must be greater
          --run-for-ms <ms>         Run duration, > 0; omit to run until Ctrl+C
          --help                    Show this help text and exit

        Exit codes: 0 clean stop, 1 runtime error, 64 invalid arguments.
        Security: Phase 0 has no TLS and no authentication. Keep the default loopback bind or use an isolated lab network.
        """;

    internal static async Task<int> RunAsync(string[] args)
    {
        if (!TryParseArgs(args, out SimulatorArguments? parsed, out string? error, out bool help))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return ExitInvalidArguments;
        }

        if (help)
        {
            Console.Out.WriteLine(Usage);
            return ExitOk;
        }

        SimulatorArguments options = parsed!;
        var log = new TextWriterPhase0Log(Console.Error);
        PointConfiguration point = PointCatalog.ForType(options.Type);
        using var server = new Iec104SignalServer(point, log);

        DateTimeOffset initialTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        try
        {
            server.SetSignal(options.InitialValue, options.Quality, initialTimestamp);
            server.Start(options.BindAddress, options.Port);
        }
        catch (Exception ex)
        {
            log.Error("simulator_failed", ex, new Dictionary<string, object?>
            {
                ["bind"] = options.BindAddress,
                ["port"] = options.Port,
            });
            return ExitRuntimeError;
        }

        log.Info("simulator_started", new Dictionary<string, object?>
        {
            ["bind"] = options.BindAddress,
            ["port"] = options.Port,
            ["type"] = options.Type.ToString(),
            ["interval_ms"] = options.IntervalMs,
            ["initial"] = options.InitialValue.ToDisplayString(),
            ["quality"] = options.Quality.ToDisplayString(),
            ["ca"] = point.CommonAddress,
            ["ioa"] = point.InformationObjectAddress,
        });

        if (!(IPAddress.TryParse(options.BindAddress, out IPAddress? boundAddress) && IPAddress.IsLoopback(boundAddress)))
        {
            log.Warn("non_loopback_bind", new Dictionary<string, object?>
            {
                ["bind"] = options.BindAddress,
                ["port"] = options.Port,
                ["warning"] = "phase0_no_tls_no_auth",
            });
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        };
        Console.CancelKeyPress += cancelHandler;

        if (options.RunForMs > 0)
            cts.CancelAfter(TimeSpan.FromMilliseconds(options.RunForMs));

        int restoreFailed = 0;

        Task tickTask = RunTicksAsync(server, options, log, cts.Token);
        Task? dropTask = options.DropAfterMs > 0
            ? RunOutageDropAsync(server, options, log, cts.Token)
            : null;
        Task? restoreTask = options.RestoreAfterMs > 0
            ? RunOutageRestoreAsync(server, options, log, cts.Token, () => Interlocked.Exchange(ref restoreFailed, 1))
            : null;

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await AwaitQuietlyAsync(tickTask).ConfigureAwait(false);
        if (dropTask is not null)
            await AwaitQuietlyAsync(dropTask).ConfigureAwait(false);
        if (restoreTask is not null)
            await AwaitQuietlyAsync(restoreTask).ConfigureAwait(false);

        Console.CancelKeyPress -= cancelHandler;

        server.Stop();
        log.Info("simulator_stopped", new Dictionary<string, object?>
        {
            ["bind"] = options.BindAddress,
            ["port"] = options.Port,
            ["reason"] = "shutdown",
        });

        return Volatile.Read(ref restoreFailed) != 0 ? ExitRuntimeError : ExitOk;
    }

    private static async Task RunTicksAsync(
        Iec104SignalServer server,
        SimulatorArguments options,
        IPhase0Log log,
        CancellationToken ct)
    {
        long tick = 0;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.IntervalMs));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                tick++;
                SignalValue value = ComputeTickValue(options, tick);
                DateTimeOffset timestamp = DateTimeOffset.FromUnixTimeMilliseconds(
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                try
                {
                    server.SetSignal(value, options.Quality, timestamp);
                }
                catch (Exception ex)
                {
                    log.Warn("signal_update_failed", new Dictionary<string, object?>
                    {
                        ["tick"] = tick,
                        ["error_type"] = ex.GetType().Name,
                        ["detail"] = ex.Message,
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static SignalValue ComputeTickValue(SimulatorArguments options, long tick)
    {
        if (options.Type == ValueType.Digital)
        {
            bool initial = options.InitialValue.Digital;
            return SignalValue.FromDigital((tick % 2) == 1 ? !initial : initial);
        }

        double initialAnalog = options.InitialValue.Analog;
        return SignalValue.FromAnalog(initialAnalog + ((tick % 4) * 1.0));
    }

    private static async Task RunOutageDropAsync(
        Iec104SignalServer server,
        SimulatorArguments options,
        IPhase0Log log,
        CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(options.DropAfterMs), ct).ConfigureAwait(false);
            log.Info("outage_begin", new Dictionary<string, object?>
            {
                ["after_ms"] = options.DropAfterMs,
            });
            server.Stop();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task RunOutageRestoreAsync(
        Iec104SignalServer server,
        SimulatorArguments options,
        IPhase0Log log,
        CancellationToken ct,
        Action markFailed)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(options.RestoreAfterMs), ct).ConfigureAwait(false);
            log.Info("outage_end", new Dictionary<string, object?>
            {
                ["after_ms"] = options.RestoreAfterMs,
            });
            try
            {
                server.Start(options.BindAddress, options.Port);
            }
            catch (Exception ex)
            {
                markFailed();
                log.Error("outage_restore_failed", ex, new Dictionary<string, object?>
                {
                    ["bind"] = options.BindAddress,
                    ["port"] = options.Port,
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task AwaitQuietlyAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Background loops log their own failures.
        }
    }

    private static bool TryParseArgs(
        string[] args,
        out SimulatorArguments? parsed,
        out string? error,
        out bool help)
    {
        parsed = null;
        error = null;
        help = false;

        string bind = "127.0.0.1";
        int port = 2404;
        ValueType type = ValueType.Digital;
        int intervalMs = 1000;
        string? initialText = null;
        SignalQuality quality = SignalQuality.Good;
        int dropAfterMs = 0;
        int restoreAfterMs = 0;
        int runForMs = 0;

        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (string.Equals(name, "--help", StringComparison.Ordinal))
            {
                help = true;
                return true;
            }

            if (i + 1 >= args.Length)
            {
                error = $"Missing value for option '{name}'.";
                return false;
            }

            string value = args[++i];
            switch (name)
            {
                case "--bind":
                    bind = value;
                    break;

                case "--port":
                    if (!TryParseInt(value, out port) || port is < 1 or > 65535)
                    {
                        error = $"Invalid value for --port: '{value}'. Expected an integer between 1 and 65535.";
                        return false;
                    }

                    break;

                case "--type":
                    if (!PointCatalog.TryParseValueType(value, out type))
                    {
                        error = $"Invalid value for --type: '{value}'. Expected 'digital' or 'analog'.";
                        return false;
                    }

                    break;

                case "--interval-ms":
                    if (!TryParseInt(value, out intervalMs) || intervalMs <= 0)
                    {
                        error = $"Invalid value for --interval-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                case "--initial":
                    initialText = value;
                    break;

                case "--quality":
                    if (!TryParseQuality(value, out quality))
                    {
                        error = $"Invalid value for --quality: '{value}'. Expected good, invalid, a 0..31 bit mask, or flag names.";
                        return false;
                    }

                    break;

                case "--drop-after-ms":
                    if (!TryParseInt(value, out dropAfterMs) || dropAfterMs <= 0)
                    {
                        error = $"Invalid value for --drop-after-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                case "--restore-after-ms":
                    if (!TryParseInt(value, out restoreAfterMs) || restoreAfterMs <= 0)
                    {
                        error = $"Invalid value for --restore-after-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                case "--run-for-ms":
                    if (!TryParseInt(value, out runForMs) || runForMs <= 0)
                    {
                        error = $"Invalid value for --run-for-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                default:
                    error = $"Unknown option '{name}'.";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(bind) ||
            !IPAddress.TryParse(bind, out IPAddress? address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
        {
            error = $"Invalid value for --bind: '{bind}'. Expected an IPv4 address such as 127.0.0.1.";
            return false;
        }

        if (restoreAfterMs > 0 && dropAfterMs <= 0)
        {
            error = "--restore-after-ms requires --drop-after-ms.";
            return false;
        }

        if (restoreAfterMs > 0 && restoreAfterMs <= dropAfterMs)
        {
            error = "--restore-after-ms must be greater than --drop-after-ms.";
            return false;
        }

        SignalValue initialValue;
        if (type == ValueType.Digital)
        {
            bool digital = false;
            if (initialText is not null && !bool.TryParse(initialText, out digital))
            {
                error = $"Invalid value for --initial: '{initialText}'. Expected 'true' or 'false' for a digital point.";
                return false;
            }

            initialValue = SignalValue.FromDigital(digital);
        }
        else
        {
            double analog = 0d;
            if (initialText is not null &&
                (!double.TryParse(initialText, NumberStyles.Float, CultureInfo.InvariantCulture, out analog) ||
                 !double.IsFinite(analog) ||
                 !float.IsFinite((float)analog)))
            {
                error = $"Invalid value for --initial: '{initialText}'. Expected a finite number within IEC 104 short-float range for an analog point.";
                return false;
            }

            initialValue = SignalValue.FromAnalog(analog);
        }

        parsed = new SimulatorArguments(
            bind,
            port,
            type,
            intervalMs,
            initialValue,
            quality,
            dropAfterMs,
            restoreAfterMs,
            runForMs);
        return true;
    }

    private static bool TryParseInt(string text, out int value)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryParseQuality(string text, out SignalQuality quality)
    {
        quality = SignalQuality.Good;

        if (string.Equals(text, "good", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(text, "invalid", StringComparison.OrdinalIgnoreCase))
        {
            quality = SignalQuality.Invalid;
            return true;
        }

        if (byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out byte raw))
        {
            if (raw > 31)
                return false;

            quality = (SignalQuality)raw;
            return true;
        }

        bool any = false;
        foreach (string part in text.Split([',', '+'], StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0)
                return false;

            switch (part.ToLowerInvariant())
            {
                case "good":
                    break;
                case "invalid":
                    quality |= SignalQuality.Invalid;
                    break;
                case "nottopical":
                    quality |= SignalQuality.NotTopical;
                    break;
                case "substituted":
                    quality |= SignalQuality.Substituted;
                    break;
                case "blocked":
                    quality |= SignalQuality.Blocked;
                    break;
                case "overflow":
                    quality |= SignalQuality.Overflow;
                    break;
                default:
                    return false;
            }

            any = true;
        }

        return any;
    }

    private sealed record SimulatorArguments(
        string BindAddress,
        int Port,
        ValueType Type,
        int IntervalMs,
        SignalValue InitialValue,
        SignalQuality Quality,
        int DropAfterMs,
        int RestoreAfterMs,
        int RunForMs);
}
