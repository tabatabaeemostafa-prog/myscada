using Scada.Core;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Core;

public class ClientConfigTests
{
    private static string SignalJson(
        string signalId,
        string kind = "digital",
        int ca = 1,
        int ioa = 1001,
        int typeId = 30,
        bool enabled = true,
        string? displayName = null)
        => $$"""
            {
              "signalId": "{{signalId}}",
              "displayName": "{{displayName ?? signalId}}",
              "expectedKind": "{{kind}}",
              "commonAddress": {{ca}},
              "informationObjectAddress": {{ioa}},
              "acceptedTypeIds": [{{typeId}}],
              "enabled": {{(enabled ? "true" : "false")}}
            }
            """;

    private static string ConfigJson(params (string EndpointId, int Port, string SignalsJson)[] endpoints)
    {
        string endpointJson = string.Join(",\n", endpoints.Select(e => $$"""
            {
              "endpointId": "{{e.EndpointId}}",
              "host": "127.0.0.1",
              "port": {{e.Port}},
              "signals": [{{e.SignalsJson}}]
            }
            """));
        return $$"""
            {
              "schemaVersion": 1,
              "endpoints": [{{endpointJson}}]
            }
            """;
    }

    [Fact]
    public void Parse_ValidMultiEndpointConfig_AllowsSameAddressAcrossEndpoints()
    {
        string json = ConfigJson(
            ("RTU-001", 2404, SignalJson("RTU-001.D1001", displayName: "Feeder 1 Breaker")),
            ("RTU-002", 2405, SignalJson("RTU-002.D1001") + "," + SignalJson("RTU-002.A2001", "analog", 1, 2001, 36)));

        ClientConfiguration config = ClientConfigJson.Parse(json);

        Assert.Equal(1, config.SchemaVersion);
        Assert.Equal(2, config.Endpoints.Count);
        Assert.Equal("RTU-001", config.Endpoints[0].EndpointId);
        Assert.Equal(2405, config.Endpoints[1].Port);
        Assert.Equal("Feeder 1 Breaker", config.Endpoints[0].Signals[0].DisplayName);
        Assert.Equal(ValueType.Analog, config.Endpoints[1].Signals[1].ExpectedKind);
        Assert.Equal([36], config.Endpoints[1].Signals[1].AcceptedTypeIds);
        Assert.True(config.Endpoints[0].Signals[0].Enabled);
    }

    [Fact]
    public void Parse_AllowsDisabledSignal()
    {
        string json = ConfigJson(("RTU-001", 2404, SignalJson("RTU-001.DISABLED", enabled: false)));

        ClientConfiguration config = ClientConfigJson.Parse(json);

        Assert.False(config.Endpoints[0].Signals[0].Enabled);
    }

    [Fact]
    public void Parse_RejectsDuplicateEndpointId()
    {
        string json = ConfigJson(
            ("RTU-001", 2404, SignalJson("S1")),
            ("RTU-001", 2405, SignalJson("S2")));

        var ex = Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(json));
        Assert.Contains("duplicate endpointId", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_RejectsDuplicateSignalId_EvenAcrossEndpoints()
    {
        string json = ConfigJson(
            ("RTU-001", 2404, SignalJson("SAME.SIGNAL")),
            ("RTU-002", 2405, SignalJson("SAME.SIGNAL")));

        var ex = Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(json));
        Assert.Contains("duplicate signalId", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_RejectsDuplicateCaAndIoaWithinOneEndpoint()
    {
        string json = ConfigJson(
            ("RTU-001", 2404, SignalJson("S1", ca: 1, ioa: 1001) + "," + SignalJson("S2", ca: 1, ioa: 1001)));

        var ex = Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(json));
        Assert.Contains("duplicate (commonAddress, informationObjectAddress)", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("digital", 36)]
    [InlineData("analog", 30)]
    [InlineData("digital", 45)]
    [InlineData("digital", 100)]
    public void Parse_RejectsIncompatibleOrUnsupportedAcceptedTypeId(string kind, int typeId)
    {
        string json = ConfigJson(("RTU-001", 2404, SignalJson("S1", kind: kind, typeId: typeId)));

        var ex = Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(json));
        Assert.True(
            ex.Message.Contains("incompatible", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("unsupported TypeID", StringComparison.OrdinalIgnoreCase),
            ex.Message);
    }

    [Fact]
    public void Parse_RejectsInvalidKind()
    {
        string json = ConfigJson(("RTU-001", 2404, SignalJson("S1", kind: "counter")));

        var ex = Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(json));
        Assert.Contains("invalid expectedKind", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\": 99, \"endpoints\": []}")]
    [InlineData("{\"schemaVersion\": 1, \"endpoints\": []}")]
    [InlineData("{\"schemaVersion\": 1, \"endpoints\": [{\"endpointId\": \"E\", \"host\": \"127.0.0.1\", \"port\": 2404, \"signals\": []}]}")]
    [InlineData("{\"schemaVersion\": 1, \"endpoints\": [{\"endpointId\": \"E\", \"host\": \"not-an-ip\", \"port\": 2404, \"signals\": [{\"signalId\": \"S\", \"expectedKind\": \"digital\", \"commonAddress\": 1, \"informationObjectAddress\": 1001, \"acceptedTypeIds\": [30], \"enabled\": true}]}]}")]
    [InlineData("{\"schemaVersion\": 1, \"endpoints\": [{\"endpointId\": \"E\", \"host\": \"127.0.0.1\", \"port\": 70000, \"signals\": [{\"signalId\": \"S\", \"expectedKind\": \"digital\", \"commonAddress\": 1, \"informationObjectAddress\": 1001, \"acceptedTypeIds\": [30], \"enabled\": true}]}]}")]
    public void Parse_RejectsCorruptOrIncompleteConfiguration(string json)
    {
        Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(json));
    }

    [Fact]
    public void Parse_RejectsSimulatorConfigDocument()
    {
        const string simulatorConfig = """
            {
              "schemaVersion": 1,
              "simulatorName": "RTU-001-Simulator",
              "bindAddress": "127.0.0.1",
              "tcpPort": 2404,
              "addressRanges": {
                "digital": { "commonAddress": 1, "startIoa": 1001, "endIoa": 1999 },
                "analog": { "commonAddress": 1, "startIoa": 2001, "endIoa": 2999 }
              },
              "scenario": { "enabled": false, "intervalMs": 1000 },
              "signals": [
                {
                  "signalId": "RTU-001.FEEDER-01.BREAKER.STATUS",
                  "displayName": "Feeder 01 Breaker Status",
                  "kind": "digital",
                  "commonAddress": 1,
                  "ioa": 1001,
                  "typeId": 30,
                  "initialValue": false,
                  "quality": "good",
                  "enabled": true
                }
              ]
            }
            """;

        var ex = Assert.Throws<ClientConfigurationException>(() => ClientConfigJson.Parse(simulatorConfig));
        Assert.Contains("endpoints", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_AcceptsLargeSignalSet_WithoutArtificialSignalLimit()
    {
        const int count = 200;
        var signals = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            if (i % 2 == 0)
                signals.Add(SignalJson($"RTU-001.D{i:D4}", "digital", 1, 10000 + i, 30));
            else
                signals.Add(SignalJson($"RTU-001.A{i:D4}", "analog", 1, 20000 + i, 36));
        }

        string json = ConfigJson(("RTU-001", 2404, string.Join(",", signals)));

        ClientConfiguration config = ClientConfigJson.Parse(json);

        Assert.Equal(count, config.Endpoints[0].Signals.Count);
        Assert.Equal(count, config.Endpoints[0].Signals.Select(s => s.SignalId).Distinct().Count());
    }

    [Fact]
    public void Write_RoundTripsConfiguration()
    {
        string json = ConfigJson(
            ("RTU-001", 2404, SignalJson("S1", "digital", 1, 1001, 30) + "," + SignalJson("S2", "analog", 2, 2001, 36, enabled: false)),
            ("RTU-002", 2405, SignalJson("S3")));
        ClientConfiguration original = ClientConfigJson.Parse(json);

        string written = ClientConfigJson.Write(original);
        ClientConfiguration parsed = ClientConfigJson.Parse(written);

        Assert.Equal(original.Endpoints.Count, parsed.Endpoints.Count);
        Assert.Equal(original.Endpoints[0].Signals.Count, parsed.Endpoints[0].Signals.Count);
        Assert.Equal(original.Endpoints[1].Signals[0].SignalId, parsed.Endpoints[1].Signals[0].SignalId);
        Assert.False(parsed.Endpoints[0].Signals[1].Enabled);
        Assert.Equal(original.Endpoints[0].Signals[1].AcceptedTypeIds, parsed.Endpoints[0].Signals[1].AcceptedTypeIds);
    }

    [Fact]
    public async Task LoadAsync_MissingFile_ThrowsClientConfigurationException()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"scada-missing-{Guid.NewGuid():N}.json");
        await Assert.ThrowsAsync<ClientConfigurationException>(() => ClientConfigJson.LoadAsync(missing));
    }

    [Fact]
    public async Task LoadAsync_ReadsOnlySpecifiedFile_AndIgnoresSimulatorConfigInSameDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"scada-client-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string simulatorPath = Path.Combine(dir, "simulator.config.json");
            string clientPath = Path.Combine(dir, "scada-client.config.json");
            await File.WriteAllTextAsync(simulatorPath, "{ this is deliberately corrupt");
            await File.WriteAllTextAsync(clientPath, ConfigJson(("RTU-001", 2404, SignalJson("S1"))));

            ClientConfiguration config = await ClientConfigJson.LoadAsync(clientPath);

            Assert.Equal("RTU-001", config.Endpoints.Single().EndpointId);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DefaultConfiguration_IsValid()
    {
        ClientConfiguration configuration = ClientConfiguration.CreateDefault();

        ClientConfigJson.Validate(configuration);
        Assert.Equal(2, configuration.Endpoints.Single().Signals.Count);
    }
}
