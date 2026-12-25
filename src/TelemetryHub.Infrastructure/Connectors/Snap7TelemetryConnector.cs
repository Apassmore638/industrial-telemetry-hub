using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using S7.Net;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;

namespace TelemetryHub.Infrastructure.Connectors;

public sealed class Snap7TelemetryConnector(ILogger<Snap7TelemetryConnector> logger) : ITelemetryConnector
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public ConnectionProtocol Protocol => ConnectionProtocol.Snap7;

    public string? ValidateConfig(string configJson)
    {
        Snap7ConnectionConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<Snap7ConnectionConfig>(configJson, JsonOpts);
        }
        catch (JsonException ex)
        {
            return $"Invalid Snap7 config JSON: {ex.Message}";
        }

        if (cfg is null || string.IsNullOrWhiteSpace(cfg.Host))
        {
            return "Snap7 PLC host / IP address is required.";
        }

        if (cfg.Port is < 1 or > 65535)
        {
            return "Snap7 port must be between 1 and 65535 (default 102).";
        }

        if (!Snap7AddressValidator.IsValidCpuType(cfg.CpuType))
        {
            return $"Unsupported S7 CPU type '{cfg.CpuType}'. Supported: {string.Join(", ", Snap7AddressValidator.SupportedCpuTypes)}.";
        }

        if (cfg.Rack < 0 || cfg.Slot < 0)
        {
            return "Snap7 rack and slot must be >= 0.";
        }

        if (cfg.Tags is null || cfg.Tags.Count == 0)
        {
            return "At least one S7 tag mapping is required (e.g. DB1.DBD0).";
        }

        foreach (var tag in cfg.Tags)
        {
            if (string.IsNullOrWhiteSpace(tag.Metric))
            {
                return "Every Snap7 tag mapping must specify a metric name.";
            }

            if (!Snap7AddressValidator.IsValidAddress(tag.Address))
            {
                return $"Invalid S7 tag address '{tag.Address}'. Example formats: DB1.DBD0, DB1.DBW4, DB1.DBX0.0, MW10, I0.1.";
            }
        }

        return null;
    }

    public async Task RunAsync(
        TelemetryConnection connection,
        Func<TelemetryIngestRequest, CancellationToken, Task> onSample,
        Action<ConnectionState, string?> onStatusChanged,
        CancellationToken ct)
    {
        var cfg = JsonSerializer.Deserialize<Snap7ConnectionConfig>(connection.ConfigJson, JsonOpts)!;
        var cpuType = Enum.Parse<CpuType>(cfg.CpuType, ignoreCase: true);
        var tags = cfg.Tags!;
        var pollDelay = TimeSpan.FromMilliseconds(Math.Max(250, connection.PollIntervalMs));

        while (!ct.IsCancellationRequested)
        {
            Plc? plc = null;
            try
            {
                onStatusChanged(ConnectionState.Connecting, null);

                plc = new Plc(cpuType, cfg.Host, cfg.Port, cfg.Rack, cfg.Slot)
                {
                    ReadTimeout = 5000,
                    WriteTimeout = 5000
                };

                await plc.OpenAsync(ct);
                onStatusChanged(ConnectionState.Connected, null);
                logger.LogInformation("Connected to Siemens S7 PLC ({Cpu}) at {Host}:{Port}.", cpuType, cfg.Host, cfg.Port);

                while (!ct.IsCancellationRequested && plc.IsConnected)
                {
                    var now = DateTimeOffset.UtcNow;
                    foreach (var tag in tags)
                    {
                        var raw = await plc.ReadAsync(tag.Address, ct);
                        if (!TryToDouble(raw, out var value))
                        {
                            continue;
                        }

                        var scaled = value * (tag.Scale == 0 ? 1.0 : tag.Scale);
                        var topic = MqttTopicParser.Format(connection.Plant, connection.Cell, connection.DeviceId, tag.Metric);

                        await onSample(new TelemetryIngestRequest(
                            DeviceId: connection.DeviceId,
                            Metric: tag.Metric,
                            Value: scaled,
                            Unit: string.IsNullOrWhiteSpace(tag.Unit) ? null : tag.Unit,
                            Topic: topic,
                            TimestampUtc: now,
                            Protocol: Protocol.ToDisplayName()), ct);
                    }

                    await Task.Delay(pollDelay, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                onStatusChanged(ConnectionState.Faulted, ex.Message);
                logger.LogWarning(ex, "Snap7 connector '{Name}' faulted; retrying in 3s.", connection.Name);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
            finally
            {
                if (plc is not null)
                {
                    try { plc.Close(); } catch { }
                }
            }
        }
    }

    private static bool TryToDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case null:
                value = default;
                return false;
            case bool b:
                value = b ? 1.0 : 0.0;
                return true;
            case double d when double.IsFinite(d):
                value = d;
                return true;
            case float f when float.IsFinite(f):
                value = f;
                return true;
            case IConvertible c:
                try
                {
                    value = c.ToDouble(CultureInfo.InvariantCulture);
                    return double.IsFinite(value);
                }
                catch
                {
                    value = default;
                    return false;
                }
            default:
                value = default;
                return false;
        }
    }
}
