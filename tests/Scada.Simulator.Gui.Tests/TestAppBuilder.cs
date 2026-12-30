using Avalonia;
using Avalonia.Headless;
using Scada.RtuSimulator;

[assembly: AvaloniaTestApplication(typeof(Scada.Simulator.Gui.Tests.TestAppBuilder))]

namespace Scada.Simulator.Gui.Tests;

/// <summary>Headless Avalonia application builder for GUI smoke tests (no window server required).</summary>
public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
