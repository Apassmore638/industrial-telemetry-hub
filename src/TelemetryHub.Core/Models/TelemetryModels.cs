namespace TelemetryHub.Core.Models;

public enum AlertSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

public sealed class Device
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Plant { get; set; } = string.Empty;
    public string Cell { get; set; } = string.Empty;
    public string Protocol { get; set; } = "MQTT";
    public bool IsOnline { get; set; } = true;
    public DateTimeOffset? LastSeenUtc { get; set; }
    public List<TelemetryReading> Readings { get; set; } = [];
    public List<AlertRule> AlertRules { get; set; } = [];
    public List<AlertEvent> Alerts { get; set; } = [];
}

public sealed class TelemetryReading
{
    public long Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string Metric { get; set; } = string.Empty;
    public double Value { get; set; }
    public string Unit { get; set; } = string.Empty;
    public string? Topic { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AlertRule
{
    public int Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string Metric { get; set; } = string.Empty;
    public double? MinValue { get; set; }
    public double? MaxValue { get; set; }
    public double? MaxRatePerSecond { get; set; }
    public double? ZScoreThreshold { get; set; } = 3.0;
    public int CooldownSeconds { get; set; } = 30;
    public AlertSeverity Severity { get; set; } = AlertSeverity.Warning;
}

public sealed class AlertEvent
{
    public long Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string Metric { get; set; } = string.Empty;
    public string RuleType { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public double ObservedValue { get; set; }
    public AlertSeverity Severity { get; set; }
    public bool Acknowledged { get; set; }
    public DateTimeOffset TriggeredUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcknowledgedUtc { get; set; }
}

public sealed record MqttTopicInfo(
    string Plant,
    string Cell,
    string DeviceId,
    string Metric);

public sealed record TelemetryIngestRequest(
    string? DeviceId,
    string? Metric,
    double Value,
    string? Unit = null,
    string? Topic = null,
    DateTimeOffset? TimestampUtc = null,
    string? Protocol = null);

public sealed record MetricSummary(
    string Metric,
    string Unit,
    double LatestValue,
    double MinValue,
    double MaxValue,
    double MeanValue,
    int SampleCount,
    DateTimeOffset LatestTimestampUtc);

public sealed record DeviceStatusDto(
    string Id,
    string Name,
    string Plant,
    string Cell,
    string Protocol,
    bool IsOnline,
    DateTimeOffset? LastSeenUtc,
    int ActiveAlertCount,
    IReadOnlyList<MetricSummary> Metrics);

public sealed record HubStatsDto(
    int TotalDevices,
    int OnlineDevices,
    long TotalReadings,
    int ActiveAlerts,
    int CriticalAlerts,
    DateTimeOffset GeneratedUtc);
