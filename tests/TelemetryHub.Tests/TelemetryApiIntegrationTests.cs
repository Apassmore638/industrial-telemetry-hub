using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using TelemetryHub.Core.Models;
using Xunit;

namespace TelemetryHub.Tests;

public sealed class TelemetryApiIntegrationTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"telemetry-test-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public TelemetryApiIntegrationTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:TelemetryDb"] = $"Data Source={_dbPath}",
                    ["Simulator:Enabled"] = "false"
                });
            });
        });
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task EndToEnd_IngestAlertAndAcknowledge_WorksCleanly()
    {
        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var devices = await _client.GetFromJsonAsync<List<DeviceStatusDto>>("/api/devices");
        Assert.NotNull(devices);
        Assert.True(devices.Count >= 3);

        // Ingest an out-of-bounds reading over an MQTT topic
        var ingest = await _client.PostAsJsonAsync("/api/telemetry", new TelemetryIngestRequest(
            DeviceId: null,
            Metric: null,
            Value: 810.5,
            Unit: "psi",
            Topic: "industrial/worcester-alpha/cell-a/cold-spray-cell-01/gas_pressure_psi"));
        Assert.Equal(HttpStatusCode.Created, ingest.StatusCode);

        var alerts = await _client.GetFromJsonAsync<List<AlertEvent>>("/api/alerts?activeOnly=true");
        Assert.NotNull(alerts);
        var alert = Assert.Single(alerts);
        Assert.Equal("ThresholdHigh", alert.RuleType);

        var ack = await _client.PostAsync($"/api/alerts/{alert.Id}/acknowledge", content: null);
        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);

        var remaining = await _client.GetFromJsonAsync<List<AlertEvent>>("/api/alerts?activeOnly=true");
        Assert.NotNull(remaining);
        Assert.Empty(remaining);

        var stats = await _client.GetFromJsonAsync<HubStatsDto>("/api/stats");
        Assert.NotNull(stats);
        Assert.Equal(1, stats.TotalReadings);
        Assert.Equal(0, stats.ActiveAlerts);
    }

    [Fact]
    public async Task PostTelemetry_MalformedTopic_ReturnsBadRequest()
    {
        var resp = await _client.PostAsJsonAsync("/api/telemetry", new TelemetryIngestRequest(
            DeviceId: null,
            Metric: null,
            Value: 42.0,
            Topic: "bad/topic"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task ConnectionsAndSimulatorEndpoints_WorkEndToEnd()
    {
        var seeded = await _client.GetFromJsonAsync<List<ConnectionRuntimeStatusDto>>("/api/connections");
        Assert.NotNull(seeded);
        Assert.True(seeded.Count >= 4);
        Assert.Contains(seeded, c => c.Protocol == ConnectionProtocol.OpcUa);
        Assert.Contains(seeded, c => c.Protocol == ConnectionProtocol.Rest);
        Assert.Contains(seeded, c => c.Protocol == ConnectionProtocol.Snap7);
        Assert.Contains(seeded, c => c.Protocol == ConnectionProtocol.Serial);

        var portsResp = await _client.GetAsync("/api/connections/serial-ports");
        Assert.Equal(HttpStatusCode.OK, portsResp.StatusCode);

        // Reject invalid Snap7 config
        var bad = await _client.PostAsJsonAsync("/api/connections", new ConnectionCreateRequest(
            Name: "Bad PLC",
            Protocol: ConnectionProtocol.Snap7,
            DeviceId: "bad-plc",
            Plant: "p1",
            Cell: "c1",
            PollIntervalMs: 1000,
            AutoStart: false,
            ConfigJson: """{"host":"10.0.0.1","cpuType":"S71200","tags":[{"address":"NOT_VALID","metric":"x"}]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // Create valid connection, stop, and delete
        var create = await _client.PostAsJsonAsync("/api/connections", new ConnectionCreateRequest(
            Name: "Test Snap7 PLC",
            Protocol: ConnectionProtocol.Snap7,
            DeviceId: "test-plc-01",
            Plant: "p1",
            Cell: "c1",
            PollIntervalMs: 2000,
            AutoStart: false,
            ConfigJson: """{"host":"192.168.1.50","port":102,"cpuType":"S71500","rack":0,"slot":1,"tags":[{"address":"DB1.DBD0","metric":"pressure_psi","unit":"psi","scale":1.0}]}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var created = await create.Content.ReadFromJsonAsync<ConnectionRuntimeStatusDto>();
        Assert.NotNull(created);
        Assert.Equal(ConnectionProtocol.Snap7, created.Protocol);

        var stop = await _client.PostAsync($"/api/connections/{created.Id}/stop", null);
        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);

        var del = await _client.DeleteAsync($"/api/connections/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);

        // Toggle simulator off -> on
        var toggle1 = await _client.PostAsync("/api/simulator/toggle", null);
        Assert.Equal(HttpStatusCode.OK, toggle1.StatusCode);
        var state1 = await toggle1.Content.ReadFromJsonAsync<SimulatorToggleDto>();
        Assert.NotNull(state1);
        Assert.True(state1.Enabled);
    }

    private sealed record SimulatorToggleDto(bool Enabled);

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
    }
}
