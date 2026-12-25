using Microsoft.EntityFrameworkCore;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;
using TelemetryHub.Infrastructure.Data;

namespace TelemetryHub.Infrastructure.Services;

public sealed class TelemetryService(TelemetryDbContext db, AnomalyDetectionEngine engine)
{
    public async Task EnsureSeededAsync(CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);

        if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "Connections" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Connections" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL,
                    "Protocol" TEXT NOT NULL,
                    "DeviceId" TEXT NOT NULL,
                    "Plant" TEXT NOT NULL,
                    "Cell" TEXT NOT NULL,
                    "PollIntervalMs" INTEGER NOT NULL,
                    "AutoStart" INTEGER NOT NULL,
                    "ConfigJson" TEXT NOT NULL,
                    "CreatedUtc" INTEGER NOT NULL
                );
                """, ct);
        }

        if (!await db.Devices.AnyAsync(ct))
        {
            var devices = new List<Device>
            {
                new()
                {
                    Id = "cold-spray-cell-01",
                    Name = "Cold Spray Cell 01",
                    Plant = "worcester-alpha",
                    Cell = "cell-a",
                    Protocol = "MQTT",
                    IsOnline = true
                },
                new()
                {
                    Id = "robot-arm-02",
                    Name = "6-Axis Robot Arm 02",
                    Plant = "worcester-alpha",
                    Cell = "cell-b",
                    Protocol = "OPC UA",
                    IsOnline = true
                },
                new()
                {
                    Id = "thermal-chamber-03",
                    Name = "Thermal Cure Chamber 03",
                    Plant = "worcester-alpha",
                    Cell = "cell-c",
                    Protocol = "Snap7",
                    IsOnline = true
                }
            };

            var rules = new List<AlertRule>
            {
                new() { DeviceId = "cold-spray-cell-01", Metric = "gas_pressure_psi", MinValue = 400, MaxValue = 750, MaxRatePerSecond = 80, ZScoreThreshold = 3.2, CooldownSeconds = 15, Severity = AlertSeverity.Critical },
                new() { DeviceId = "cold-spray-cell-01", Metric = "gas_temp_c", MinValue = 150, MaxValue = 620, ZScoreThreshold = 3.0, CooldownSeconds = 15, Severity = AlertSeverity.Warning },
                new() { DeviceId = "robot-arm-02", Metric = "servo_torque_nm", MinValue = 0, MaxValue = 85, MaxRatePerSecond = 30, ZScoreThreshold = 3.0, CooldownSeconds = 15, Severity = AlertSeverity.Critical },
                new() { DeviceId = "robot-arm-02", Metric = "vibration_mm_s", MinValue = 0, MaxValue = 4.5, ZScoreThreshold = 3.0, CooldownSeconds = 15, Severity = AlertSeverity.Warning },
                new() { DeviceId = "thermal-chamber-03", Metric = "chamber_temp_c", MinValue = 18, MaxValue = 215, ZScoreThreshold = 3.0, CooldownSeconds = 15, Severity = AlertSeverity.Critical }
            };

            db.Devices.AddRange(devices);
            db.AlertRules.AddRange(rules);
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Connections.AnyAsync(ct))
        {
            var templates = new List<TelemetryConnection>
            {
                new()
                {
                    Name = "Local Hub Stats (REST Demo)",
                    Protocol = ConnectionProtocol.Rest,
                    DeviceId = "hub-monitor-01",
                    Plant = "worcester-alpha",
                    Cell = "system",
                    PollIntervalMs = 3000,
                    AutoStart = false,
                    ConfigJson = """{"url":"http://localhost:5080/api/stats","method":"GET","fields":[{"jsonPath":"totalReadings","metric":"hub_total_readings","unit":""},{"jsonPath":"activeAlerts","metric":"hub_active_alerts","unit":""}]}"""
                },
                new()
                {
                    Name = "Robot Cell OPC UA",
                    Protocol = ConnectionProtocol.OpcUa,
                    DeviceId = "robot-arm-02",
                    Plant = "worcester-alpha",
                    Cell = "cell-b",
                    PollIntervalMs = 2000,
                    AutoStart = false,
                    ConfigJson = """{"endpointUrl":"opc.tcp://localhost:4840","useSecurity":false,"nodes":[{"nodeId":"ns=2;s=Robot.ServoTorque","metric":"servo_torque_nm","unit":"Nm"},{"nodeId":"ns=2;s=Robot.Vibration","metric":"vibration_mm_s","unit":"mm/s"}]}"""
                },
                new()
                {
                    Name = "Siemens S7-1200 Line PLC",
                    Protocol = ConnectionProtocol.Snap7,
                    DeviceId = "plc-s7-line-01",
                    Plant = "worcester-alpha",
                    Cell = "cell-c",
                    PollIntervalMs = 2000,
                    AutoStart = false,
                    ConfigJson = """{"host":"192.168.0.10","port":102,"cpuType":"S71200","rack":0,"slot":1,"tags":[{"address":"DB1.DBD0","metric":"line_pressure_psi","unit":"psi","scale":1.0},{"address":"DB1.DBW4","metric":"conveyor_rpm","unit":"rpm","scale":1.0}]}"""
                },
                new()
                {
                    Name = "Benchtop Sensor Serial",
                    Protocol = ConnectionProtocol.Serial,
                    DeviceId = "serial-bench-01",
                    Plant = "worcester-alpha",
                    Cell = "lab-1",
                    PollIntervalMs = 1000,
                    AutoStart = false,
                    ConfigJson = """{"portName":"COM3","baudRate":115200,"dataBits":8,"parity":"None","stopBits":"One","newLine":"\n","format":"Auto"}"""
                }
            };

            db.Connections.AddRange(templates);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<(TelemetryReading Reading, IReadOnlyList<AlertEvent> Alerts)> IngestAsync(
        TelemetryIngestRequest request,
        CancellationToken ct = default)
    {
        string deviceId;
        string metric;
        string plant = "unknown";
        string cell = "default";

        if (!string.IsNullOrWhiteSpace(request.Topic))
        {
            if (!MqttTopicParser.TryParse(request.Topic, out var parsed, out var error) || parsed is null)
            {
                throw new ArgumentException(error ?? "Invalid MQTT topic.", nameof(request));
            }
            deviceId = parsed.DeviceId;
            metric = parsed.Metric;
            plant = parsed.Plant;
            cell = parsed.Cell;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.DeviceId) || string.IsNullOrWhiteSpace(request.Metric))
            {
                throw new ArgumentException("Either 'topic' or both 'deviceId' and 'metric' must be provided.");
            }
            deviceId = request.DeviceId.Trim().ToLowerInvariant();
            metric = request.Metric.Trim().ToLowerInvariant();
        }

        var timestamp = request.TimestampUtc ?? DateTimeOffset.UtcNow;

        var resolvedProtocol = request.Protocol ?? (string.IsNullOrWhiteSpace(request.Topic) ? "REST" : "MQTT");

        var device = await db.Devices.FindAsync([deviceId], ct);
        if (device is null)
        {
            device = new Device
            {
                Id = deviceId,
                Name = deviceId,
                Plant = plant,
                Cell = cell,
                Protocol = resolvedProtocol,
                IsOnline = true,
                LastSeenUtc = timestamp
            };
            db.Devices.Add(device);
        }
        else
        {
            device.IsOnline = true;
            device.LastSeenUtc = timestamp;
            if (!string.IsNullOrWhiteSpace(request.Protocol))
            {
                device.Protocol = request.Protocol;
            }
        }

        var history = await db.Readings
            .AsNoTracking()
            .Where(r => r.DeviceId == deviceId && r.Metric == metric)
            .OrderByDescending(r => r.TimestampUtc)
            .Take(25)
            .ToListAsync(ct);

        var reading = new TelemetryReading
        {
            DeviceId = deviceId,
            Metric = metric,
            Value = request.Value,
            Unit = request.Unit ?? InferUnit(metric),
            Topic = request.Topic,
            TimestampUtc = timestamp
        };

        var rules = await db.AlertRules
            .AsNoTracking()
            .Where(r => r.DeviceId == deviceId && r.Metric == metric)
            .ToListAsync(ct);

        var triggeredAlerts = new List<AlertEvent>();
        foreach (var rule in rules)
        {
            var lastAlertUtc = await db.Alerts
                .AsNoTracking()
                .Where(a => a.DeviceId == deviceId && a.Metric == metric)
                .OrderByDescending(a => a.TriggeredUtc)
                .Select(a => (DateTimeOffset?)a.TriggeredUtc)
                .FirstOrDefaultAsync(ct);

            var newAlerts = engine.Evaluate(reading, rule, history, lastAlertUtc);
            triggeredAlerts.AddRange(newAlerts);
        }

        db.Readings.Add(reading);
        if (triggeredAlerts.Count > 0)
        {
            db.Alerts.AddRange(triggeredAlerts);
        }

        await db.SaveChangesAsync(ct);
        return (reading, triggeredAlerts);
    }

    public async Task<IReadOnlyList<DeviceStatusDto>> GetDeviceStatusesAsync(CancellationToken ct = default)
    {
        var devices = await db.Devices.AsNoTracking().OrderBy(d => d.Id).ToListAsync(ct);
        var activeAlerts = await db.Alerts
            .AsNoTracking()
            .Where(a => !a.Acknowledged)
            .GroupBy(a => a.DeviceId)
            .Select(g => new { DeviceId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DeviceId, x => x.Count, ct);

        var result = new List<DeviceStatusDto>(devices.Count);
        foreach (var d in devices)
        {
            var recent = await db.Readings
                .AsNoTracking()
                .Where(r => r.DeviceId == d.Id)
                .OrderByDescending(r => r.TimestampUtc)
                .Take(100)
                .ToListAsync(ct);

            var summaries = recent
                .GroupBy(r => r.Metric)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var latest = g.OrderByDescending(x => x.TimestampUtc).First();
                    return new MetricSummary(
                        Metric: g.Key,
                        Unit: latest.Unit,
                        LatestValue: Math.Round(latest.Value, 2),
                        MinValue: Math.Round(g.Min(x => x.Value), 2),
                        MaxValue: Math.Round(g.Max(x => x.Value), 2),
                        MeanValue: Math.Round(g.Average(x => x.Value), 2),
                        SampleCount: g.Count(),
                        LatestTimestampUtc: latest.TimestampUtc);
                })
                .ToList();

            result.Add(new DeviceStatusDto(
                d.Id,
                d.Name,
                d.Plant,
                d.Cell,
                d.Protocol,
                d.IsOnline,
                d.LastSeenUtc,
                activeAlerts.GetValueOrDefault(d.Id, 0),
                summaries));
        }

        return result;
    }

    public async Task<IReadOnlyList<TelemetryReading>> GetReadingsAsync(
        string deviceId,
        int limit = 50,
        CancellationToken ct = default)
    {
        var clamped = Math.Clamp(limit, 1, 500);
        return await db.Readings
            .AsNoTracking()
            .Where(r => r.DeviceId == deviceId.ToLowerInvariant())
            .OrderByDescending(r => r.TimestampUtc)
            .Take(clamped)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<AlertEvent>> GetAlertsAsync(
        bool activeOnly = true,
        int limit = 50,
        CancellationToken ct = default)
    {
        var query = db.Alerts.AsNoTracking();
        if (activeOnly)
        {
            query = query.Where(a => !a.Acknowledged);
        }

        return await query
            .OrderByDescending(a => a.TriggeredUtc)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);
    }

    public async Task<AlertEvent?> AcknowledgeAlertAsync(long alertId, CancellationToken ct = default)
    {
        var alert = await db.Alerts.FindAsync([alertId], ct);
        if (alert is null)
        {
            return null;
        }

        if (!alert.Acknowledged)
        {
            alert.Acknowledged = true;
            alert.AcknowledgedUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return alert;
    }

    public async Task<HubStatsDto> GetStatsAsync(CancellationToken ct = default)
    {
        var totalDevices = await db.Devices.CountAsync(ct);
        var onlineDevices = await db.Devices.CountAsync(d => d.IsOnline, ct);
        var totalReadings = await db.Readings.LongCountAsync(ct);
        var activeAlerts = await db.Alerts.CountAsync(a => !a.Acknowledged, ct);
        var criticalAlerts = await db.Alerts.CountAsync(a => !a.Acknowledged && a.Severity == AlertSeverity.Critical, ct);

        return new HubStatsDto(
            totalDevices,
            onlineDevices,
            totalReadings,
            activeAlerts,
            criticalAlerts,
            DateTimeOffset.UtcNow);
    }

    private static string InferUnit(string metric)
    {
        if (metric.Contains("psi")) return "psi";
        if (metric.Contains("temp_c")) return "°C";
        if (metric.Contains("torque")) return "Nm";
        if (metric.Contains("vibration")) return "mm/s";
        return string.Empty;
    }
}
