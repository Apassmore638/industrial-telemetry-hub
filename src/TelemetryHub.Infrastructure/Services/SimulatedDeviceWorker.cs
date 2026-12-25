using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;

namespace TelemetryHub.Infrastructure.Services;

public sealed class SimulatorOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalMs { get; set; } = 3000;
}

public sealed class SimulatorState(IOptions<SimulatorOptions> options)
{
    private volatile bool _enabled = options.Value.Enabled;

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }
}

public sealed class SimulatedDeviceWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<SimulatorOptions> options,
    SimulatorState simulatorState,
    ILogger<SimulatedDeviceWorker> logger) : BackgroundService
{
    private readonly Random _rng = new(42);
    private int _tick;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Telemetry simulator worker started (enabled: {Enabled}, interval: {IntervalMs} ms).",
            simulatorState.Enabled,
            options.Value.IntervalMs);

        while (!stoppingToken.IsCancellationRequested)
        {
            if (simulatorState.Enabled)
            {
                try
                {
                    _tick++;
                    using var scope = scopeFactory.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<TelemetryService>();

                    var injectAnomaly = _tick % 8 == 0;
                    var samples = new[]
                    {
                        new TelemetryIngestRequest(
                            DeviceId: null, Metric: null,
                            Value: injectAnomaly ? 792.4 : 580 + (_rng.NextDouble() * 40 - 20),
                            Unit: "psi",
                            Topic: MqttTopicParser.Format("worcester-alpha", "cell-a", "cold-spray-cell-01", "gas_pressure_psi")),
                        new TelemetryIngestRequest(
                            DeviceId: null, Metric: null,
                            Value: 410 + (_rng.NextDouble() * 30 - 15),
                            Unit: "°C",
                            Topic: MqttTopicParser.Format("worcester-alpha", "cell-a", "cold-spray-cell-01", "gas_temp_c")),
                        new TelemetryIngestRequest(
                            DeviceId: null, Metric: null,
                            Value: injectAnomaly ? 94.2 : 48 + (_rng.NextDouble() * 14 - 7),
                            Unit: "Nm",
                            Topic: MqttTopicParser.Format("worcester-alpha", "cell-b", "robot-arm-02", "servo_torque_nm"),
                            Protocol: "OPC UA"),
                        new TelemetryIngestRequest(
                            DeviceId: null, Metric: null,
                            Value: 1.8 + (_rng.NextDouble() * 0.9 - 0.3),
                            Unit: "mm/s",
                            Topic: MqttTopicParser.Format("worcester-alpha", "cell-b", "robot-arm-02", "vibration_mm_s"),
                            Protocol: "OPC UA"),
                        new TelemetryIngestRequest(
                            DeviceId: null, Metric: null,
                            Value: 125 + (_rng.NextDouble() * 10 - 5),
                            Unit: "°C",
                            Topic: MqttTopicParser.Format("worcester-alpha", "cell-c", "thermal-chamber-03", "chamber_temp_c"),
                            Protocol: "Snap7")
                    };

                    foreach (var sample in samples)
                    {
                        await service.IngestAsync(sample, stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error generating simulated telemetry reading.");
                }
            }

            await Task.Delay(Math.Max(250, options.Value.IntervalMs), stoppingToken);
        }
    }
}
