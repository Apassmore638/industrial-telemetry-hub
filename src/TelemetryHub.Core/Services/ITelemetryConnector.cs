using TelemetryHub.Core.Models;

namespace TelemetryHub.Core.Services;

public interface ITelemetryConnector
{
    ConnectionProtocol Protocol { get; }

    /// <summary>
    /// Validates protocol-specific JSON configuration. Returns null when valid, or an error description.
    /// </summary>
    string? ValidateConfig(string configJson);

    /// <summary>
    /// Runs the connector loop until <paramref name="ct"/> is cancelled, invoking <paramref name="onSample"/>
    /// for each parsed telemetry reading and <paramref name="onStatusChanged"/> whenever connection state changes.
    /// </summary>
    Task RunAsync(
        TelemetryConnection connection,
        Func<TelemetryIngestRequest, CancellationToken, Task> onSample,
        Action<ConnectionState, string?> onStatusChanged,
        CancellationToken ct);
}
