using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;
using Xunit;

namespace TelemetryHub.Tests;

public sealed class AnomalyDetectionEngineTests
{
    private readonly AnomalyDetectionEngine _engine = new();

    private static TelemetryReading Sample(double value, DateTimeOffset ts, string metric = "gas_pressure_psi", string unit = "psi") => new()
    {
        DeviceId = "cold-spray-cell-01",
        Metric = metric,
        Value = value,
        Unit = unit,
        TimestampUtc = ts
    };

    [Fact]
    public void Evaluate_NormalReading_TriggersNoAlerts()
    {
        var baseTime = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var history = Enumerable.Range(0, 6)
            .Select(i => Sample(580 + (i % 2 == 0 ? 2 : -2), baseTime.AddSeconds(i * 5)))
            .ToList();
        var rule = new AlertRule { DeviceId = "cold-spray-cell-01", Metric = "gas_pressure_psi", MinValue = 400, MaxValue = 750, MaxRatePerSecond = 50, ZScoreThreshold = 3.0 };

        var alerts = _engine.Evaluate(Sample(581, baseTime.AddSeconds(35)), rule, history);

        Assert.Empty(alerts);
    }

    [Fact]
    public void Evaluate_MaxThresholdBreach_TriggersCriticalThresholdHigh()
    {
        var now = DateTimeOffset.UtcNow;
        var rule = new AlertRule { DeviceId = "cold-spray-cell-01", Metric = "gas_pressure_psi", MaxValue = 750, Severity = AlertSeverity.Critical, ZScoreThreshold = null };

        var alerts = _engine.Evaluate(Sample(790, now), rule, []);

        var alert = Assert.Single(alerts);
        Assert.Equal("ThresholdHigh", alert.RuleType);
        Assert.Equal(AlertSeverity.Critical, alert.Severity);
    }

    [Fact]
    public void Evaluate_ZScoreSpike_TriggersSpikeAlert()
    {
        var baseTime = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var history = new List<TelemetryReading>
        {
            Sample(50, baseTime),
            Sample(51, baseTime.AddSeconds(2)),
            Sample(49, baseTime.AddSeconds(4)),
            Sample(50, baseTime.AddSeconds(6)),
            Sample(51, baseTime.AddSeconds(8)),
            Sample(49, baseTime.AddSeconds(10))
        };
        var rule = new AlertRule { DeviceId = "cold-spray-cell-01", Metric = "servo_torque_nm", MaxValue = 100, ZScoreThreshold = 3.0 };

        var alerts = _engine.Evaluate(Sample(70, baseTime.AddSeconds(12), "servo_torque_nm", "Nm"), rule, history);

        Assert.Contains(alerts, a => a.RuleType == "ZScoreSpike");
    }

    [Fact]
    public void Evaluate_RateOfChangeExceeded_TriggersAlert()
    {
        var baseTime = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var history = new List<TelemetryReading> { Sample(500, baseTime) };
        var rule = new AlertRule { DeviceId = "cold-spray-cell-01", Metric = "gas_pressure_psi", MaxRatePerSecond = 25, ZScoreThreshold = null };

        var alerts = _engine.Evaluate(Sample(600, baseTime.AddSeconds(2)), rule, history);

        Assert.Contains(alerts, a => a.RuleType == "RateOfChange");
    }

    [Fact]
    public void Evaluate_WithinCooldown_SuppressesDuplicateAlert()
    {
        var now = DateTimeOffset.UtcNow;
        var rule = new AlertRule { DeviceId = "cold-spray-cell-01", Metric = "gas_pressure_psi", MaxValue = 750, CooldownSeconds = 30 };

        var alerts = _engine.Evaluate(Sample(800, now), rule, [], lastAlertTriggeredUtc: now.AddSeconds(-10));

        Assert.Empty(alerts);
    }
}
