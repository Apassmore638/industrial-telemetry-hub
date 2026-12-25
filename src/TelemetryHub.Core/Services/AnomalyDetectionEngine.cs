using TelemetryHub.Core.Models;

namespace TelemetryHub.Core.Services;

/// <summary>
/// Deterministic anomaly detection engine evaluating hard threshold bounds,
/// rolling Z-score spikes, and rate-of-change violations with cooldown deduplication.
/// </summary>
public sealed class AnomalyDetectionEngine
{
    public const int MinimumZScoreSamples = 5;

    public IReadOnlyList<AlertEvent> Evaluate(
        TelemetryReading incoming,
        AlertRule rule,
        IReadOnlyList<TelemetryReading> recentHistory,
        DateTimeOffset? lastAlertTriggeredUtc = null)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(recentHistory);

        if (lastAlertTriggeredUtc.HasValue && rule.CooldownSeconds > 0)
        {
            var elapsed = incoming.TimestampUtc - lastAlertTriggeredUtc.Value;
            if (elapsed.TotalSeconds >= 0 && elapsed.TotalSeconds < rule.CooldownSeconds)
            {
                return [];
            }
        }

        var alerts = new List<AlertEvent>();
        var unitSuffix = string.IsNullOrWhiteSpace(incoming.Unit) ? string.Empty : $" {incoming.Unit}";

        // 1. Hard threshold bounds
        if (rule.MaxValue.HasValue && incoming.Value > rule.MaxValue.Value)
        {
            alerts.Add(new AlertEvent
            {
                DeviceId = incoming.DeviceId,
                Metric = incoming.Metric,
                RuleType = "ThresholdHigh",
                Message = $"{incoming.Metric} exceeded max {rule.MaxValue.Value:F2}{unitSuffix} (observed {incoming.Value:F2}{unitSuffix}).",
                ObservedValue = incoming.Value,
                Severity = rule.Severity,
                TriggeredUtc = incoming.TimestampUtc
            });
        }
        else if (rule.MinValue.HasValue && incoming.Value < rule.MinValue.Value)
        {
            alerts.Add(new AlertEvent
            {
                DeviceId = incoming.DeviceId,
                Metric = incoming.Metric,
                RuleType = "ThresholdLow",
                Message = $"{incoming.Metric} dropped below min {rule.MinValue.Value:F2}{unitSuffix} (observed {incoming.Value:F2}{unitSuffix}).",
                ObservedValue = incoming.Value,
                Severity = rule.Severity,
                TriggeredUtc = incoming.TimestampUtc
            });
        }

        // 2. Rate-of-change check against most recent prior reading
        if (rule.MaxRatePerSecond.HasValue && recentHistory.Count > 0)
        {
            var previous = recentHistory.OrderByDescending(r => r.TimestampUtc).First();
            var dtSeconds = (incoming.TimestampUtc - previous.TimestampUtc).TotalSeconds;
            if (dtSeconds > 0.001)
            {
                var rate = Math.Abs(incoming.Value - previous.Value) / dtSeconds;
                if (rate > rule.MaxRatePerSecond.Value)
                {
                    alerts.Add(new AlertEvent
                    {
                        DeviceId = incoming.DeviceId,
                        Metric = incoming.Metric,
                        RuleType = "RateOfChange",
                        Message = $"{incoming.Metric} changed at {rate:F2}{unitSuffix}/s (limit {rule.MaxRatePerSecond.Value:F2}{unitSuffix}/s).",
                        ObservedValue = incoming.Value,
                        Severity = AlertSeverity.Warning > rule.Severity ? AlertSeverity.Warning : rule.Severity,
                        TriggeredUtc = incoming.TimestampUtc
                    });
                }
            }
        }

        // 3. Rolling Z-score spike detection
        if (rule.ZScoreThreshold.HasValue && recentHistory.Count >= MinimumZScoreSamples)
        {
            var mean = recentHistory.Average(r => r.Value);
            var variance = recentHistory.Sum(r => Math.Pow(r.Value - mean, 2)) / recentHistory.Count;
            var stdDev = Math.Sqrt(variance);

            if (stdDev > 1e-9)
            {
                var zScore = Math.Abs((incoming.Value - mean) / stdDev);
                if (zScore >= rule.ZScoreThreshold.Value)
                {
                    alerts.Add(new AlertEvent
                    {
                        DeviceId = incoming.DeviceId,
                        Metric = incoming.Metric,
                        RuleType = "ZScoreSpike",
                        Message = $"{incoming.Metric} spike detected (z={zScore:F2}, baseline μ={mean:F2}, σ={stdDev:F2}, observed {incoming.Value:F2}{unitSuffix}).",
                        ObservedValue = incoming.Value,
                        Severity = AlertSeverity.Warning,
                        TriggeredUtc = incoming.TimestampUtc
                    });
                }
            }
        }

        return alerts;
    }
}
