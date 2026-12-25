using System.Text.Json;
using Microsoft.Extensions.Logging;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;

namespace TelemetryHub.Infrastructure.Connectors;

public sealed class RestTelemetryConnector(
    IHttpClientFactory httpClientFactory,
    ILogger<RestTelemetryConnector> logger) : ITelemetryConnector
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public ConnectionProtocol Protocol => ConnectionProtocol.Rest;

    public string? ValidateConfig(string configJson)
    {
        RestConnectionConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<RestConnectionConfig>(configJson, JsonOpts);
        }
        catch (JsonException ex)
        {
            return $"Invalid REST config JSON: {ex.Message}";
        }

        if (cfg is null || string.IsNullOrWhiteSpace(cfg.Url))
        {
            return "REST url is required (e.g. http://localhost:5080/api/stats).";
        }

        if (!Uri.TryCreate(cfg.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "REST url must be a valid http:// or https:// URL.";
        }

        if (cfg.Fields is null || cfg.Fields.Count == 0)
        {
            return "At least one REST JSONPath field mapping is required.";
        }

        foreach (var field in cfg.Fields)
        {
            if (string.IsNullOrWhiteSpace(field.JsonPath) || string.IsNullOrWhiteSpace(field.Metric))
            {
                return "Every REST field mapping must specify both jsonPath and metric.";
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
        var cfg = JsonSerializer.Deserialize<RestConnectionConfig>(connection.ConfigJson, JsonOpts)!;
        var fields = cfg.Fields!;
        var method = new HttpMethod(string.IsNullOrWhiteSpace(cfg.Method) ? "GET" : cfg.Method.Trim().ToUpperInvariant());
        var pollDelay = TimeSpan.FromMilliseconds(Math.Max(250, connection.PollIntervalMs));
        var client = httpClientFactory.CreateClient("TelemetryRestPoller");
        client.Timeout = TimeSpan.FromSeconds(10);

        onStatusChanged(ConnectionState.Connecting, null);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var req = new HttpRequestMessage(method, cfg.Url);
                if (cfg.Headers is not null)
                {
                    foreach (var (k, v) in cfg.Headers)
                    {
                        if (!string.IsNullOrWhiteSpace(k))
                        {
                            req.Headers.TryAddWithoutValidation(k, v);
                        }
                    }
                }

                using var resp = await client.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

                onStatusChanged(ConnectionState.Connected, null);

                var now = DateTimeOffset.UtcNow;
                foreach (var field in fields)
                {
                    if (!JsonPathExtractor.TryExtractDouble(doc.RootElement, field.JsonPath, out var value))
                    {
                        continue;
                    }

                    var topic = MqttTopicParser.Format(connection.Plant, connection.Cell, connection.DeviceId, field.Metric);
                    await onSample(new TelemetryIngestRequest(
                        DeviceId: connection.DeviceId,
                        Metric: field.Metric,
                        Value: value,
                        Unit: string.IsNullOrWhiteSpace(field.Unit) ? null : field.Unit,
                        Topic: topic,
                        TimestampUtc: now,
                        Protocol: Protocol.ToDisplayName()), ct);
                }

                await Task.Delay(pollDelay, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                onStatusChanged(ConnectionState.Faulted, ex.Message);
                logger.LogWarning(ex, "REST connector '{Name}' faulted; retrying in 3s.", connection.Name);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }
}
