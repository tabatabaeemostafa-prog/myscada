using Avalonia;

namespace Scada.RtuSimulator;

/// <summary>Startup options of the simulator GUI. Paths are relative to the current working directory by default.</summary>
internal sealed record GuiStartupOptions(string ConfigPath, string StatePath)
{
    public static GuiStartupOptions Default { get; } = new("config/simulator.config.json", "state/simulator.state.json");
}

internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitRuntimeError = 1;
    private const int ExitInvalidArguments = 64;

    internal static GuiStartupOptions GuiOptions { get; private set; } = GuiStartupOptions.Default;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (!TryDispatch(args, out bool guiMode, out GuiStartupOptions options, out string? error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine(LegacySimulatorCli.Usage);
                return ExitInvalidArguments;
            }

            if (!guiMode)
                return LegacySimulatorCli.RunAsync(args).GetAwaiter().GetResult();

            GuiOptions = options;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime([]) == 0 ? ExitOk : ExitRuntimeError;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Scada.RtuSimulator failed: {ex.Message}");
            return ExitRuntimeError;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();

    /// <summary>
    /// Empty arguments, --gui, --config and --state start the Avalonia GUI. --help and every legacy flag keep the
    /// original single-point console mode so existing scripts and process-level tests remain unchanged.
    /// </summary>
    internal static bool TryDispatch(string[] args, out bool guiMode, out GuiStartupOptions options, out string? error)
    {
        guiMode = false;
        options = GuiStartupOptions.Default;
        error = null;

        if (args.Length == 0)
        {
            guiMode = true;
            return true;
        }

        bool guiRequested = false;
        foreach (string arg in args)
        {
            if (arg is "--gui" or "--config" or "--state")
            {
                guiRequested = true;
                break;
            }
        }

        if (!guiRequested)
            return true;

        foreach (string arg in args)
        {
            if (arg is "--help" or "-h")
                return true;
        }

        guiMode = true;
        string configPath = GuiStartupOptions.Default.ConfigPath;
        string statePath = GuiStartupOptions.Default.StatePath;
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            switch (arg)
            {
                case "--gui":
                    break;

                case "--config":
                    if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                    {
                        error = "GUI option '--config' requires a file path.";
                        return false;
                    }

                    configPath = args[++index];
                    break;

                case "--state":
                    if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                    {
                        error = "GUI option '--state' requires a file path.";
                        return false;
                    }

                    statePath = args[++index];
                    break;

                default:
                    error = $"Unknown GUI option '{arg}'. Supported GUI options: --gui, --config <path>, --state <path>.";
                    return false;
            }
        }

        options = new GuiStartupOptions(configPath, statePath);
        return true;
    }
}
