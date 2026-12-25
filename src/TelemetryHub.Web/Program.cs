using Microsoft.EntityFrameworkCore;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;
using TelemetryHub.Infrastructure.Connectors;
using TelemetryHub.Infrastructure.Data;
using TelemetryHub.Infrastructure.Services;
using TelemetryHub.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<TelemetryDbContext>((sp, options) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var connectionString = cfg.GetConnectionString("TelemetryDb") ?? "Data Source=telemetry_hub.db";
    options.UseSqlite(connectionString);
});

builder.Services.AddHttpClient();
builder.Services.AddSingleton<AnomalyDetectionEngine>();
builder.Services.AddScoped<TelemetryService>();
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection("Simulator"));
builder.Services.AddSingleton<SimulatorState>();
builder.Services.AddHostedService<SimulatedDeviceWorker>();

builder.Services.AddSingleton<ITelemetryConnector, OpcUaTelemetryConnector>();
builder.Services.AddSingleton<ITelemetryConnector, RestTelemetryConnector>();
builder.Services.AddSingleton<ITelemetryConnector, Snap7TelemetryConnector>();
builder.Services.AddSingleton<ITelemetryConnector, SerialTelemetryConnector>();
builder.Services.AddSingleton<ConnectionManagerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ConnectionManagerService>());

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var service = scope.ServiceProvider.GetRequiredService<TelemetryService>();
    await service.EnsureSeededAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseAntiforgery();
app.UseStaticFiles();
app.MapStaticAssets();

// REST API Endpoints
app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "industrial-telemetry-hub",
    protocols = new[] { "OPC UA", "REST", "Snap7", "Serial", "MQTT" },
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/api/stats", async (TelemetryService service, CancellationToken ct) =>
    Results.Ok(await service.GetStatsAsync(ct)));

app.MapGet("/api/devices", async (TelemetryService service, CancellationToken ct) =>
    Results.Ok(await service.GetDeviceStatusesAsync(ct)));

app.MapGet("/api/telemetry/{deviceId}", async (string deviceId, int? limit, TelemetryService service, CancellationToken ct) =>
    Results.Ok(await service.GetReadingsAsync(deviceId, limit ?? 50, ct)));

app.MapPost("/api/telemetry", async (TelemetryIngestRequest request, TelemetryService service, CancellationToken ct) =>
{
    try
    {
        var (reading, alerts) = await service.IngestAsync(request, ct);
        return Results.Created($"/api/telemetry/{reading.DeviceId}", new
        {
            reading,
            alertsTriggered = alerts
        });
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/telemetry/batch", async (IReadOnlyList<TelemetryIngestRequest> requests, TelemetryService service, CancellationToken ct) =>
{
    if (requests.Count == 0)
    {
        return Results.BadRequest(new { error = "Batch payload cannot be empty." });
    }

    var ingested = 0;
    var alerts = new List<AlertEvent>();
    try
    {
        foreach (var req in requests)
        {
            var (_, triggered) = await service.IngestAsync(req, ct);
            ingested++;
            alerts.AddRange(triggered);
        }
        return Results.Ok(new { ingested, alertsTriggered = alerts });
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message, ingested });
    }
});

app.MapGet("/api/alerts", async (bool? activeOnly, int? limit, TelemetryService service, CancellationToken ct) =>
    Results.Ok(await service.GetAlertsAsync(activeOnly ?? true, limit ?? 50, ct)));

app.MapPost("/api/alerts/{id:long}/acknowledge", async (long id, TelemetryService service, CancellationToken ct) =>
{
    var alert = await service.AcknowledgeAlertAsync(id, ct);
    return alert is null ? Results.NotFound(new { error = $"Alert {id} not found." }) : Results.Ok(alert);
});

// Protocol Connections API
app.MapGet("/api/connections", async (ConnectionManagerService manager, CancellationToken ct) =>
    Results.Ok(await manager.GetAllAsync(ct)));

app.MapGet("/api/connections/serial-ports", () =>
    Results.Ok(SerialTelemetryConnector.GetAvailablePorts()));

app.MapPost("/api/connections", async (ConnectionCreateRequest request, ConnectionManagerService manager, CancellationToken ct) =>
{
    try
    {
        var created = await manager.CreateAsync(request, ct);
        return Results.Created($"/api/connections/{created.Id}", created);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/connections/{id:int}/start", async (int id, ConnectionManagerService manager, CancellationToken ct) =>
{
    var status = await manager.StartConnectionAsync(id, ct);
    return status is null ? Results.NotFound(new { error = $"Connection {id} not found." }) : Results.Ok(status);
});

app.MapPost("/api/connections/{id:int}/stop", async (int id, ConnectionManagerService manager, CancellationToken ct) =>
{
    var status = await manager.StopConnectionAsync(id, ct);
    return status is null ? Results.NotFound(new { error = $"Connection {id} not found." }) : Results.Ok(status);
});

app.MapDelete("/api/connections/{id:int}", async (int id, ConnectionManagerService manager, CancellationToken ct) =>
{
    var deleted = await manager.DeleteConnectionAsync(id, ct);
    return deleted ? Results.NoContent() : Results.NotFound(new { error = $"Connection {id} not found." });
});

// Simulator Control API
app.MapGet("/api/simulator", (SimulatorState state) =>
    Results.Ok(new { enabled = state.Enabled }));

app.MapPost("/api/simulator/toggle", (SimulatorState state) =>
{
    state.Enabled = !state.Enabled;
    return Results.Ok(new { enabled = state.Enabled });
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public partial class Program;
