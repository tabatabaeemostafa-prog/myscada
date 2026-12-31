using System.Globalization;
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
        Scada.ConsoleClient - config-driven read-only IEC 60870-5-104 master for multiple endpoints and signals.

        Usage:
          dotnet Scada.ConsoleClient.dll --config <path> [options]

        Options:
          --config <path>               Client configuration JSON (required; e.g. config/scada-client.config.json)
          --connect-timeout-ms <ms>     TCP connect/STARTDT timeout, > 0 (default: 3000)
          --gi-timeout-ms <ms>          General interrogation timeout, > 0 (default: 3000)
          --max-retries <n>             Bounded reconnect attempts per endpoint, >= 0 (default: 3)
          --retry-base-delay-ms <ms>    First backoff delay, > 0 (default: 500)
          --retry-max-delay-ms <ms>     Maximum backoff delay, >= base (default: 5000)
          --run-for-ms <ms>             Run duration, > 0; omit to run until Ctrl+C
          --help                        Show this help text and exit

        Endpoint addresses, common addresses, information object addresses and signal types come only from the
        client configuration file. --host, --port, --type, --ca and --ioa are not accepted.
        Stdout (machine-readable): SAMPLE|... and STATE|... lines only. Logs go to stderr.
        Exit codes: 0 clean stop, 2 retries exhausted, 1 runtime error, 64 invalid arguments/configuration.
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
        ClientConfiguration configuration;
        try
        {
            using var configCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            configuration = await ClientConfigJson.LoadAsync(cli.ConfigPath, configCts.Token).ConfigureAwait(false);
        }
        catch (ClientConfigurationException ex)
        {
            stderr.WriteLine(ex.Message);
            stderr.WriteLine(Usage);
            return ExitInvalidArguments;
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("Timed out while reading client configuration.");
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

        var baseLog = new TextWriterPhase0Log(stderr);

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

        var tasks = new List<Task<AcquisitionResult>>(configuration.Endpoints.Count);
        try
        {
            foreach (ClientEndpointConfiguration endpoint in configuration.Endpoints)
            {
                Iec104ConnectionOptions options = BuildEndpointOptions(endpoint, cli);
                var endpointLog = new EndpointPhase0Log(baseLog, endpoint.EndpointId);
                int endpointConnected = 0;
                var runner = new AcquisitionRunner(
                    () => new Iec104EndpointClient(endpoint, options, endpointLog)
                    {
                        InterrogationReason = Volatile.Read(ref endpointConnected) != 0 ? "reconnect" : "initial_connect",
                    },
                    options,
                    endpointLog);

                var signalsById = new Dictionary<string, ClientSignalConfiguration>(StringComparer.Ordinal);
                foreach (ClientSignalConfiguration signal in endpoint.Signals)
                    signalsById[signal.SignalId] = signal;

                string endpointId = endpoint.EndpointId;
                runner.StateChanged += (_, change) =>
                {
                    if (change.State == CommunicationState.Connected)
                        Volatile.Write(ref endpointConnected, 1);
                    WriteLine(ConsoleFormatter.FormatClientState(endpointId, change.State, change.Attempt, change.Reason));
                };
                runner.SampleReceived += (_, sample) =>
                {
                    if (signalsById.TryGetValue(sample.SignalId.PointId, out ClientSignalConfiguration? signal))
                        WriteLine(ConsoleFormatter.FormatClientSample(endpointId, signal, sample));
                    else
                        baseLog.Error("sample_format_failed", null, new Dictionary<string, object?>
                        {
                            ["endpoint_id"] = endpointId,
                            ["signal_id"] = sample.SignalId.PointId,
                            ["reason"] = "signal_missing_from_configuration",
                        });
                };

                tasks.Add(RunEndpointAsync(runner, endpointLog, endpointId, cts.Token));
            }

            AcquisitionResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            stdout.Flush();
            return results.Any(r => r == AcquisitionResult.Failed) ? ExitRetriesExhausted : ExitOk;
        }
        catch (Exception ex)
        {
            baseLog.Error("client_fatal", ex, new Dictionary<string, object?>
            {
                ["reason"] = "unhandled_client_exception",
                ["error_type"] = ex.GetType().Name,
            });
            return ExitRuntimeError;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static async Task<AcquisitionResult> RunEndpointAsync(
        AcquisitionRunner runner,
        EndpointPhase0Log log,
        string endpointId,
        CancellationToken ct)
    {
        try
        {
            return await runner.RunAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return AcquisitionResult.Stopped;
        }
        catch (Exception ex)
        {
            log.Error("client_endpoint_fatal", ex, new Dictionary<string, object?>
            {
                ["endpoint_id"] = endpointId,
                ["reason"] = "unhandled_endpoint_exception",
                ["error_type"] = ex.GetType().Name,
            });
            return AcquisitionResult.Failed;
        }
    }

    private static Iec104ConnectionOptions BuildEndpointOptions(
        ClientEndpointConfiguration endpoint,
        ClientArguments cli)
    {
        ClientSignalConfiguration primarySignal = endpoint.Signals[0];
        int typeId = primarySignal.ExpectedKind == ValueType.Digital
            ? PointCatalog.DigitalTypeId
            : PointCatalog.AnalogTypeId;
        int runnerIoa = primarySignal.InformationObjectAddress is >= 0 and <= 65535
            ? primarySignal.InformationObjectAddress
            : 0;
        var primaryPoint = new PointConfiguration(
            new SignalId(endpoint.EndpointId, primarySignal.SignalId),
            primarySignal.CommonAddress,
            runnerIoa,
            typeId,
            primarySignal.ExpectedKind);

        var options = new Iec104ConnectionOptions
        {
            Host = endpoint.Host,
            Port = endpoint.Port,
            Point = primaryPoint,
            ConnectTimeout = TimeSpan.FromMilliseconds(cli.ConnectTimeoutMs),
            StartDtTimeout = TimeSpan.FromMilliseconds(cli.ConnectTimeoutMs),
            GiTimeout = TimeSpan.FromMilliseconds(cli.GiTimeoutMs),
            T3KeepAlive = TimeSpan.FromSeconds(20),
            MaxRetries = cli.MaxRetries,
            RetryBaseDelay = TimeSpan.FromMilliseconds(cli.RetryBaseDelayMs),
            RetryMaxDelay = TimeSpan.FromMilliseconds(cli.RetryMaxDelayMs),
            MaxQueuedSamples = 100,
        };
        options.Validate();
        return options;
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

        string? configPath = null;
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
                case "--config":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        error = "Invalid value for --config: path must not be empty.";
                        return false;
                    }

                    configPath = value;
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
                    error = $"Unknown option '{name}'. Endpoint/point options such as --host, --port, --type, --ca and --ioa are not supported; use --config <path>.";
                    return false;
            }
        }

        if (configPath is null)
        {
            error = "Missing required option '--config <path>'.";
            return false;
        }

        if (retryMaxDelayMs < retryBaseDelayMs)
        {
            error = "--retry-max-delay-ms must be greater than or equal to --retry-base-delay-ms.";
            return false;
        }

        parsed = new ClientArguments(
            configPath,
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
        string ConfigPath,
        int ConnectTimeoutMs,
        int GiTimeoutMs,
        int MaxRetries,
        int RetryBaseDelayMs,
        int RetryMaxDelayMs,
        int RunForMs);
}
