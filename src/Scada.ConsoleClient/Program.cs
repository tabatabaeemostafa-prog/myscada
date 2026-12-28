using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Scada.Core;
using Scada.Protocol.Iec104;
using ValueType = Scada.Core.ValueType;

namespace Scada.ConsoleClient;

internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitRuntimeError = 1;
    private const int ExitRetriesExhausted = 2;
    private const int ExitInvalidArguments = 64;

    private const string Usage =
        """
        Scada.ConsoleClient - read-only IEC 60870-5-104 master for the phase-0 signal.

        Usage:
          dotnet Scada.ConsoleClient.dll [options]

        Options:
          --host <ipv4>                 Server IPv4 address (default: 127.0.0.1)
          --port <1..65535>             Server TCP port (default: 2404)
          --type <digital|analog>       Point type (default: digital)
          --ca <1..65535>               Common address (default: 1)
          --ioa <0..65535>              Information object address (default: 1001)
          --connect-timeout-ms <ms>     TCP connect/STARTDT timeout, > 0 (default: 3000)
          --gi-timeout-ms <ms>          General interrogation timeout, > 0 (default: 3000)
          --max-retries <n>             Bounded reconnect attempts, >= 0 (default: 3)
          --retry-base-delay-ms <ms>    First backoff delay, > 0 (default: 500)
          --retry-max-delay-ms <ms>     Maximum backoff delay, >= base (default: 5000)
          --run-for-ms <ms>             Run duration, > 0; omit to run until Ctrl+C
          --help                        Show this help text and exit

        Stdout (machine-readable): SAMPLE|... and STATE|... lines only. Logs go to stderr.
        Exit codes: 0 clean stop, 2 retries exhausted, 1 runtime error, 64 invalid arguments.
        Security: Phase 0 has no TLS and no authentication; every received sample is unauthenticated. Use only on a trusted, isolated network.
        """;

    private static async Task<int> Main(string[] args)
    {
        TextWriter stdout = Console.Out;
        TextWriter stderr = Console.Error;

        if (!TryParseArgs(args, out ClientArguments? parsed, out string? error, out bool help))
        {
            stderr.WriteLine(error);
            stderr.WriteLine(Usage);
            return ExitInvalidArguments;
        }

        if (help)
        {
            stdout.WriteLine(Usage);
            stdout.Flush();
            return ExitOk;
        }

        ClientArguments cli = parsed!;
        PointConfiguration basePoint = PointCatalog.ForType(cli.Type);
        PointConfiguration point = basePoint with
        {
            CommonAddress = cli.CommonAddress,
            InformationObjectAddress = cli.InformationObjectAddress,
        };

        var options = new Iec104ConnectionOptions
        {
            Host = cli.Host,
            Port = cli.Port,
            Point = point,
            ConnectTimeout = TimeSpan.FromMilliseconds(cli.ConnectTimeoutMs),
            StartDtTimeout = TimeSpan.FromMilliseconds(cli.ConnectTimeoutMs),
            GiTimeout = TimeSpan.FromMilliseconds(cli.GiTimeoutMs),
            T3KeepAlive = TimeSpan.FromSeconds(20),
            MaxRetries = cli.MaxRetries,
            RetryBaseDelay = TimeSpan.FromMilliseconds(cli.RetryBaseDelayMs),
            RetryMaxDelay = TimeSpan.FromMilliseconds(cli.RetryMaxDelayMs),
            MaxQueuedSamples = 100,
        };

        try
        {
            options.Validate();
        }
        catch (Exception ex)
        {
            stderr.WriteLine(ex.Message);
            stderr.WriteLine(Usage);
            return ExitInvalidArguments;
        }

        // The IEC 104 library occasionally writes diagnostics with Console.WriteLine on error paths.
        // Isolate stdout so it can only ever contain the contracted SAMPLE|/STATE| records.
        Console.SetOut(TextWriter.Null);

        var outputGate = new object();
        void WriteLine(string line)
        {
            lock (outputGate)
            {
                stdout.WriteLine(line);
                stdout.Flush();
            }
        }

        var log = new TextWriterPhase0Log(stderr);
        var runner = new AcquisitionRunner(() => new Iec104ClientAdapter(options, log), options, log);
        runner.StateChanged += (_, change) => WriteLine(ConsoleFormatter.FormatState(change.State, change.Attempt, change.Reason));
        runner.SampleReceived += (_, sample) => WriteLine(ConsoleFormatter.FormatSample(sample));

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

        if (cli.RunForMs > 0)
            cts.CancelAfter(TimeSpan.FromMilliseconds(cli.RunForMs));

        AcquisitionResult result;
        try
        {
            result = await runner.RunAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Error("client_fatal", ex, new Dictionary<string, object?>
            {
                ["host"] = cli.Host,
                ["port"] = cli.Port,
                ["error_type"] = ex.GetType().Name,
            });
            return ExitRuntimeError;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }

        stdout.Flush();
        return result == AcquisitionResult.Failed ? ExitRetriesExhausted : ExitOk;
    }

    private static bool TryParseArgs(
        string[] args,
        out ClientArguments? parsed,
        out string? error,
        out bool help)
    {
        parsed = null;
        error = null;
        help = false;

        string host = "127.0.0.1";
        int port = 2404;
        ValueType type = ValueType.Digital;
        int ca = 1;
        int ioa = 1001;
        int connectTimeoutMs = 3000;
        int giTimeoutMs = 3000;
        int maxRetries = 3;
        int retryBaseDelayMs = 500;
        int retryMaxDelayMs = 5000;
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
                case "--host":
                    host = value;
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

                case "--ca":
                    if (!TryParseInt(value, out ca) || ca is < 1 or > 65535)
                    {
                        error = $"Invalid value for --ca: '{value}'. Expected an integer between 1 and 65535.";
                        return false;
                    }

                    break;

                case "--ioa":
                    if (!TryParseInt(value, out ioa) || ioa is < 0 or > 65535)
                    {
                        error = $"Invalid value for --ioa: '{value}'. Expected an integer between 0 and 65535.";
                        return false;
                    }

                    break;

                case "--connect-timeout-ms":
                    if (!TryParseInt(value, out connectTimeoutMs) || connectTimeoutMs <= 0)
                    {
                        error = $"Invalid value for --connect-timeout-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                case "--gi-timeout-ms":
                    if (!TryParseInt(value, out giTimeoutMs) || giTimeoutMs <= 0)
                    {
                        error = $"Invalid value for --gi-timeout-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                case "--max-retries":
                    if (!TryParseInt(value, out maxRetries) || maxRetries < 0)
                    {
                        error = $"Invalid value for --max-retries: '{value}'. Expected an integer greater than or equal to 0.";
                        return false;
                    }

                    break;

                case "--retry-base-delay-ms":
                    if (!TryParseInt(value, out retryBaseDelayMs) || retryBaseDelayMs <= 0)
                    {
                        error = $"Invalid value for --retry-base-delay-ms: '{value}'. Expected a positive integer.";
                        return false;
                    }

                    break;

                case "--retry-max-delay-ms":
                    if (!TryParseInt(value, out retryMaxDelayMs) || retryMaxDelayMs <= 0)
                    {
                        error = $"Invalid value for --retry-max-delay-ms: '{value}'. Expected a positive integer.";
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

        if (string.IsNullOrWhiteSpace(host) ||
            !IPAddress.TryParse(host, out IPAddress? address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
        {
            error = $"Invalid value for --host: '{host}'. Expected an IPv4 address such as 127.0.0.1.";
            return false;
        }

        if (retryMaxDelayMs < retryBaseDelayMs)
        {
            error = "--retry-max-delay-ms must be greater than or equal to --retry-base-delay-ms.";
            return false;
        }

        parsed = new ClientArguments(
            host,
            port,
            type,
            ca,
            ioa,
            connectTimeoutMs,
            giTimeoutMs,
            maxRetries,
            retryBaseDelayMs,
            retryMaxDelayMs,
            runForMs);
        return true;
    }

    private static bool TryParseInt(string text, out int value)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private sealed record ClientArguments(
        string Host,
        int Port,
        ValueType Type,
        int CommonAddress,
        int InformationObjectAddress,
        int ConnectTimeoutMs,
        int GiTimeoutMs,
        int MaxRetries,
        int RetryBaseDelayMs,
        int RetryMaxDelayMs,
        int RunForMs);
}
