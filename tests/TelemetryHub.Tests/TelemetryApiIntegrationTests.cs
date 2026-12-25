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

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
    }
}
