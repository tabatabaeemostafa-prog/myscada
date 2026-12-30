using Scada.RtuSimulator;
using Xunit;

namespace Scada.Simulator.Gui.Tests;

/// <summary>Startup argument routing: GUI flags vs the unchanged legacy single-point CLI.</summary>
public class ProgramTests
{
    [Fact]
    public void EmptyArguments_StartGuiWithDefaultRelativePaths()
    {
        Assert.True(Program.TryDispatch([], out bool guiMode, out GuiStartupOptions options, out string? error));
        Assert.True(guiMode);
        Assert.Null(error);
        Assert.Equal("config/simulator.config.json", options.ConfigPath);
        Assert.Equal("state/simulator.state.json", options.StatePath);
        Assert.False(Path.IsPathRooted(options.ConfigPath));
        Assert.False(Path.IsPathRooted(options.StatePath));
    }

    [Fact]
    public void GuiFlags_ParseCustomConfigAndStatePaths()
    {
        Assert.True(Program.TryDispatch(
            ["--gui", "--config", "custom/sim.json", "--state", "custom/state.json"],
            out bool guiMode,
            out GuiStartupOptions options,
            out string? error));
        Assert.True(guiMode);
        Assert.Null(error);
        Assert.Equal("custom/sim.json", options.ConfigPath);
        Assert.Equal("custom/state.json", options.StatePath);
    }

    [Fact]
    public void ConfigAndStateWithoutGuiFlag_StillSelectGuiMode()
    {
        Assert.True(Program.TryDispatch(
            ["--state", "s.json", "--config", "c.json"],
            out bool guiMode,
            out GuiStartupOptions options,
            out string? error));
        Assert.True(guiMode);
        Assert.Null(error);
        Assert.Equal("c.json", options.ConfigPath);
        Assert.Equal("s.json", options.StatePath);
    }

    [Theory]
    [InlineData("--config")]
    [InlineData("--state")]
    public void GuiPathOptionWithoutValue_ReturnsInvalidArguments(string option)
    {
        Assert.False(Program.TryDispatch(["--gui", option], out _, out _, out string? error));
        Assert.NotNull(error);
        Assert.Contains(option, error!);
        Assert.Contains("requires a file path", error!);
    }

    [Fact]
    public void UnknownGuiOption_ReturnsInvalidArguments()
    {
        Assert.False(Program.TryDispatch(["--gui", "--bogus"], out _, out _, out string? error));
        Assert.NotNull(error);
        Assert.Contains("--bogus", error!);
    }

    [Fact]
    public void HelpAndLegacyFlags_KeepLegacyCliMode()
    {
        Assert.True(Program.TryDispatch(["--help"], out bool helpGui, out _, out string? helpError));
        Assert.False(helpGui);
        Assert.Null(helpError);

        Assert.True(Program.TryDispatch(["--gui", "--help"], out bool guiHelpGui, out _, out string? guiHelpError));
        Assert.False(guiHelpGui);
        Assert.Null(guiHelpError);

        Assert.True(Program.TryDispatch(["--bind", "127.0.0.1", "--port", "2404"], out bool legacyGui, out _, out string? legacyError));
        Assert.False(legacyGui);
        Assert.Null(legacyError);
    }
}
