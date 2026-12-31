using Scada.Core;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Tests;

/// <summary>
/// Verifies the two checked-in runtime configuration files remain separate and compatible:
/// simulator.config.json is simulator-only, scada-client.config.json is client-only, and the client maps the
/// root simulator signals by (endpoint, commonAddress, informationObjectAddress) and TypeID.
/// </summary>
public class RootConfigTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Scada.Phase0.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "config", "simulator.config.json")) &&
                File.Exists(Path.Combine(dir.FullName, "config", "scada-client.config.json")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException($"Could not locate repository root from {AppContext.BaseDirectory}.");
    }

    [Fact]
    public void RootConfigs_AreSeparated_AndClientConfigCoversSimulatorSignals()
    {
        string root = FindRepoRoot();
        string simulatorJson = File.ReadAllText(Path.Combine(root, "config", "simulator.config.json"));
        string clientJson = File.ReadAllText(Path.Combine(root, "config", "scada-client.config.json"));

        SimulatorConfig simulator = SimulatorConfigJson.Parse(simulatorJson);
        ClientConfiguration client = ClientConfigJson.Parse(clientJson);

        // Neither loader accepts the other program's configuration shape.
        Assert.False(SimulatorConfigJson.TryParse(clientJson, out _, out _));
        Assert.False(ClientConfigJson.TryParse(simulatorJson, out _, out string? clientError));
        Assert.False(string.IsNullOrWhiteSpace(clientError));

        Assert.Single(client.Endpoints);
        ClientEndpointConfiguration endpoint = client.Endpoints[0];
        Assert.Equal(simulator.BindAddress, endpoint.Host);
        Assert.Equal(simulator.TcpPort, endpoint.Port);

        foreach (SimulatorSignalDefinition definition in simulator.Signals)
        {
            ValueType expectedKind = definition.Kind == SignalKind.Digital ? ValueType.Digital : ValueType.Analog;
            ClientSignalConfiguration? match = endpoint.Signals.SingleOrDefault(s =>
                s.CommonAddress == definition.CommonAddress && s.InformationObjectAddress == definition.Ioa);
            Assert.NotNull(match);
            Assert.Equal(definition.SignalId, match!.SignalId);
            Assert.Equal(definition.DisplayName, match.DisplayName);
            Assert.Equal(expectedKind, match.ExpectedKind);
            Assert.Equal(definition.Enabled, match.Enabled);
            Assert.Contains(definition.TypeId, match.AcceptedTypeIds);
        }
    }
}
