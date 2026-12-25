using System.Text.RegularExpressions;
using TelemetryHub.Core.Models;

namespace TelemetryHub.Core.Services;

/// <summary>
/// Parses standardized industrial MQTT topics of the form:
/// industrial/{plant}/{cell}/{deviceId}/{metric}
/// </summary>
public static partial class MqttTopicParser
{
    private const string Prefix = "industrial";

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$")]
    private static partial Regex SegmentRegex();

    public static bool TryParse(string? topic, out MqttTopicInfo? result, out string? error)
    {
        result = null;
        error = null;

        if (string.IsNullOrWhiteSpace(topic))
        {
            error = "Topic cannot be null or empty.";
            return false;
        }

        if (topic.Contains('+') || topic.Contains('#'))
        {
            error = "Wildcard characters ('+' or '#') are not allowed in telemetry topics.";
            return false;
        }

        var parts = topic.Trim().Trim('/').Split('/');
        if (parts.Length != 5)
        {
            error = $"Expected 5 topic segments ('{Prefix}/{{plant}}/{{cell}}/{{deviceId}}/{{metric}}'), got {parts.Length}.";
            return false;
        }

        if (!string.Equals(parts[0], Prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Topic must start with '{Prefix}/', got '{parts[0]}/'.";
            return false;
        }

        for (var i = 1; i < parts.Length; i++)
        {
            if (!SegmentRegex().IsMatch(parts[i]))
            {
                error = $"Invalid topic segment '{parts[i]}'. Allowed characters: letters, digits, '.', '_', '-'.";
                return false;
            }
        }

        result = new MqttTopicInfo(
            Plant: parts[1].ToLowerInvariant(),
            Cell: parts[2].ToLowerInvariant(),
            DeviceId: parts[3].ToLowerInvariant(),
            Metric: parts[4].ToLowerInvariant());
        return true;
    }

    public static string Format(string plant, string cell, string deviceId, string metric)
        => $"{Prefix}/{plant.ToLowerInvariant()}/{cell.ToLowerInvariant()}/{deviceId.ToLowerInvariant()}/{metric.ToLowerInvariant()}";
}
