using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;

namespace TelemetryHub.Infrastructure.Connectors;

public sealed class OpcUaTelemetryConnector(ILogger<OpcUaTelemetryConnector> logger) : ITelemetryConnector
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public ConnectionProtocol Protocol => ConnectionProtocol.OpcUa;

    public string? ValidateConfig(string configJson)
    {
        OpcUaConnectionConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<OpcUaConnectionConfig>(configJson, JsonOpts);
        }
        catch (JsonException ex)
        {
            return $"Invalid OPC UA config JSON: {ex.Message}";
        }

        if (cfg is null || string.IsNullOrWhiteSpace(cfg.EndpointUrl))
        {
            return "OPC UA endpointUrl is required (e.g. opc.tcp://localhost:4840).";
        }

        if (!Uri.TryCreate(cfg.EndpointUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "opc.tcp", StringComparison.OrdinalIgnoreCase))
        {
            return "OPC UA endpointUrl must start with opc.tcp://.";
        }

        if (cfg.Nodes is null || cfg.Nodes.Count == 0)
        {
            return "At least one OPC UA node mapping is required.";
        }

        foreach (var node in cfg.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.NodeId) || string.IsNullOrWhiteSpace(node.Metric))
            {
                return "Every OPC UA node mapping must specify both nodeId and metric.";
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
        var cfg = JsonSerializer.Deserialize<OpcUaConnectionConfig>(connection.ConfigJson, JsonOpts)!;
        var nodes = cfg.Nodes!;
        var pollDelay = TimeSpan.FromMilliseconds(Math.Max(250, connection.PollIntervalMs));

        var certRoot = Path.Combine(Path.GetTempPath(), "telemetry-hub-opcua-pki");
        var appConfig = new ApplicationConfiguration
        {
            ApplicationName = "IndustrialTelemetryHub",
            ApplicationUri = $"urn:{Environment.MachineName}:IndustrialTelemetryHub",
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(certRoot, "own"),
                    SubjectName = "CN=IndustrialTelemetryHub"
                },
                TrustedIssuerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(certRoot, "issuers")
                },
                TrustedPeerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(certRoot, "trusted")
                },
                RejectedCertificateStore = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(certRoot, "rejected")
                },
                AutoAcceptUntrustedCertificates = true,
                RejectSHA1SignedCertificates = false
            },
            TransportQuotas = new TransportQuotas { OperationTimeout = 10000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 }
        };

        await appConfig.ValidateAsync(ApplicationType.Client, ct);
        appConfig.CertificateValidator.CertificateValidation += (_, e) =>
        {
            if (appConfig.SecurityConfiguration.AutoAcceptUntrustedCertificates)
            {
                e.Accept = true;
            }
        };

        while (!ct.IsCancellationRequested)
        {
            Session? session = null;
            try
            {
                onStatusChanged(ConnectionState.Connecting, null);

                var selectedEndpoint = await CoreClientUtils.SelectEndpointAsync(appConfig, cfg.EndpointUrl, cfg.UseSecurity, 8000, new DefaultTelemetry(), ct);
                var endpointConfig = EndpointConfiguration.Create(appConfig);
                var configuredEndpoint = new ConfiguredEndpoint(null, selectedEndpoint, endpointConfig);

                IUserIdentity identity = !string.IsNullOrWhiteSpace(cfg.Username)
                    ? new UserIdentity(cfg.Username, System.Text.Encoding.UTF8.GetBytes(cfg.Password ?? string.Empty))
                    : new UserIdentity(new AnonymousIdentityToken());

                var factory = new DefaultSessionFactory(new DefaultTelemetry());
                session = (Session)await factory.CreateAsync(
                    appConfig,
                    configuredEndpoint,
                    updateBeforeConnect: false,
                    sessionName: $"TelemetryHub-{connection.DeviceId}",
                    sessionTimeout: 60000,
                    identity: identity,
                    preferredLocales: null,
                    ct: ct);

                onStatusChanged(ConnectionState.Connected, null);
                logger.LogInformation("Connected to OPC UA endpoint {Endpoint} ({Name}).", cfg.EndpointUrl, connection.Name);

                var readIds = new ReadValueIdCollection(
                    nodes.Select(n => new ReadValueId
                    {
                        NodeId = NodeId.Parse(n.NodeId),
                        AttributeId = Attributes.Value
                    }));

                while (!ct.IsCancellationRequested)
                {
                    var response = await session.ReadAsync(
                        null,
                        0,
                        TimestampsToReturn.Both,
                        readIds,
                        ct);

                    for (var i = 0; i < nodes.Count && i < response.Results.Count; i++)
                    {
                        var dv = response.Results[i];
                        if (StatusCode.IsBad(dv.StatusCode) || !TryToDouble(dv.Value, out var value))
                        {
                            continue;
                        }

                        var node = nodes[i];
                        var ts = dv.SourceTimestamp != DateTime.MinValue
                            ? new DateTimeOffset(DateTime.SpecifyKind(dv.SourceTimestamp, DateTimeKind.Utc))
                            : DateTimeOffset.UtcNow;

                        var topic = MqttTopicParser.Format(connection.Plant, connection.Cell, connection.DeviceId, node.Metric);
                        await onSample(new TelemetryIngestRequest(
                            DeviceId: connection.DeviceId,
                            Metric: node.Metric,
                            Value: value,
                            Unit: string.IsNullOrWhiteSpace(node.Unit) ? null : node.Unit,
                            Topic: topic,
                            TimestampUtc: ts,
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
                logger.LogWarning(ex, "OPC UA connector '{Name}' faulted; retrying in 3s.", connection.Name);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
            finally
            {
                if (session is not null)
                {
                    try { await session.CloseAsync(CancellationToken.None); } catch { }
                    session.Dispose();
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

    private sealed class DefaultTelemetry : ITelemetryContext
    {
        public ILoggerFactory LoggerFactory { get; } = Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance;
        public System.Diagnostics.ActivitySource ActivitySource { get; } = new("IndustrialTelemetryHub.OpcUa");
        public System.Diagnostics.Metrics.Meter CreateMeter() => new("IndustrialTelemetryHub.OpcUa");
    }
}
