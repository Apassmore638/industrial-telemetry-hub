using System.IO.Ports;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;

namespace TelemetryHub.Infrastructure.Connectors;

public sealed class SerialTelemetryConnector(ILogger<SerialTelemetryConnector> logger) : ITelemetryConnector
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public ConnectionProtocol Protocol => ConnectionProtocol.Serial;

    public static string[] GetAvailablePorts()
    {
        try
        {
            return SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch
        {
            return [];
        }
    }

    public string? ValidateConfig(string configJson)
    {
        SerialConnectionConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<SerialConnectionConfig>(configJson, JsonOpts);
        }
        catch (JsonException ex)
        {
            return $"Invalid Serial config JSON: {ex.Message}";
        }

        if (cfg is null || string.IsNullOrWhiteSpace(cfg.PortName))
        {
            return "Serial portName is required (e.g. COM3 or /dev/ttyUSB0).";
        }

        if (cfg.BaudRate <= 0)
        {
            return "Serial baudRate must be greater than 0.";
        }

        if (cfg.DataBits is < 5 or > 8)
        {
            return "Serial dataBits must be between 5 and 8.";
        }

        if (!Enum.TryParse<Parity>(cfg.Parity, ignoreCase: true, out _))
        {
            return $"Invalid parity '{cfg.Parity}'. Valid: None, Odd, Even, Mark, Space.";
        }

        if (!Enum.TryParse<StopBits>(cfg.StopBits, ignoreCase: true, out var stopBits) || stopBits == StopBits.None)
        {
            return $"Invalid stopBits '{cfg.StopBits}'. Valid: One, OnePointFive, Two.";
        }

        return null;
    }

    public async Task RunAsync(
        TelemetryConnection connection,
        Func<TelemetryIngestRequest, CancellationToken, Task> onSample,
        Action<ConnectionState, string?> onStatusChanged,
        CancellationToken ct)
    {
        var cfg = JsonSerializer.Deserialize<SerialConnectionConfig>(connection.ConfigJson, JsonOpts)!;
        var parity = Enum.Parse<Parity>(cfg.Parity, ignoreCase: true);
        var stopBits = Enum.Parse<StopBits>(cfg.StopBits, ignoreCase: true);
        var newLine = string.IsNullOrEmpty(cfg.NewLine) ? "\n" : cfg.NewLine;

        while (!ct.IsCancellationRequested)
        {
            SerialPort? port = null;
            try
            {
                onStatusChanged(ConnectionState.Connecting, null);

                port = new SerialPort(cfg.PortName, cfg.BaudRate, parity, cfg.DataBits, stopBits)
                {
                    NewLine = newLine,
                    ReadTimeout = 1000,
                    WriteTimeout = 1000,
                    DtrEnable = true
                };

                port.Open();
                onStatusChanged(ConnectionState.Connected, null);
                logger.LogInformation("Opened serial port {Port} @ {Baud} baud ({Name}).", cfg.PortName, cfg.BaudRate, connection.Name);

                while (!ct.IsCancellationRequested && port.IsOpen)
                {
                    string line;
                    try
                    {
                        line = await Task.Run(port.ReadLine, ct);
                    }
                    catch (TimeoutException)
                    {
                        continue;
                    }

                    var parsed = SerialFrameParser.Parse(line, cfg.Format, cfg.CsvColumns);
                    if (parsed.Count == 0)
                    {
                        continue;
                    }

                    var now = DateTimeOffset.UtcNow;
                    foreach (var (metric, value, unit) in parsed)
                    {
                        var topic = MqttTopicParser.Format(connection.Plant, connection.Cell, connection.DeviceId, metric);
                        await onSample(new TelemetryIngestRequest(
                            DeviceId: connection.DeviceId,
                            Metric: metric,
                            Value: value,
                            Unit: unit,
                            Topic: topic,
                            TimestampUtc: now,
                            Protocol: Protocol.ToDisplayName()), ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                onStatusChanged(ConnectionState.Faulted, ex.Message);
                logger.LogWarning(ex, "Serial connector '{Name}' on {Port} faulted; retrying in 3s.", connection.Name, cfg.PortName);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
            finally
            {
                if (port is not null)
                {
                    try { if (port.IsOpen) port.Close(); } catch { }
                    port.Dispose();
                }
            }
        }
    }
}
