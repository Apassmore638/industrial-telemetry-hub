using System.Globalization;
using System.Text.Json;
using TelemetryHub.Core.Models;

namespace TelemetryHub.Core.Services;

public static class SerialFrameParser
{
    public static IReadOnlyList<(string Metric, double Value, string? Unit)> Parse(
        string line,
        string format = "Auto",
        IReadOnlyList<SerialColumnMapping>? csvColumns = null)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        var trimmed = line.Trim();
        var mode = (format ?? "Auto").Trim().ToLowerInvariant();

        if (mode == "auto")
        {
            if (trimmed.StartsWith('{'))
            {
                mode = "json";
            }
            else if (trimmed.Contains('=') || trimmed.Contains(':'))
            {
                mode = "keyvalue";
            }
            else
            {
                mode = "csv";
            }
        }

        return mode switch
        {
            "json" => ParseJson(trimmed),
            "keyvalue" or "kv" => ParseKeyValue(trimmed),
            "csv" => ParseCsv(trimmed, csvColumns),
            _ => []
        };
    }

    private static IReadOnlyList<(string Metric, double Value, string? Unit)> ParseJson(string line)
    {
        var results = new List<(string, double, string?)>();
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            // Support single-reading envelope: {"metric":"temp","value":42.5,"unit":"°C"}
            if (TryGetPropertyCaseInsensitive(doc.RootElement, "metric", out var metricProp) &&
                TryGetPropertyCaseInsensitive(doc.RootElement, "value", out var valueProp) &&
                metricProp.ValueKind == JsonValueKind.String &&
                TryReadDouble(valueProp, out var singleVal))
            {
                var metricName = metricProp.GetString()?.Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(metricName))
                {
                    string? unit = null;
                    if (TryGetPropertyCaseInsensitive(doc.RootElement, "unit", out var unitProp) &&
                        unitProp.ValueKind == JsonValueKind.String)
                    {
                        unit = unitProp.GetString();
                    }
                    results.Add((metricName, singleVal, unit));
                    return results;
                }
            }

            // Otherwise treat as flat metric -> numeric value map
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (TryReadDouble(prop.Value, out var num))
                {
                    var metricName = prop.Name.Trim().ToLowerInvariant();
                    if (!string.IsNullOrWhiteSpace(metricName))
                    {
                        results.Add((metricName, num, null));
                    }
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return results;
    }

    private static IReadOnlyList<(string Metric, double Value, string? Unit)> ParseKeyValue(string line)
    {
        var results = new List<(string, double, string?)>();
        var tokens = line.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var token in tokens)
        {
            var sepIdx = token.IndexOfAny(['=', ':']);
            if (sepIdx <= 0 || sepIdx >= token.Length - 1)
            {
                continue;
            }

            var key = token[..sepIdx].Trim().ToLowerInvariant();
            var rawVal = token[(sepIdx + 1)..].Trim();

            if (!string.IsNullOrWhiteSpace(key) &&
                double.TryParse(rawVal, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value))
            {
                results.Add((key, value, null));
            }
        }

        return results;
    }

    private static IReadOnlyList<(string Metric, double Value, string? Unit)> ParseCsv(
        string line,
        IReadOnlyList<SerialColumnMapping>? csvColumns)
    {
        var results = new List<(string, double, string?)>();
        var parts = line.Split(',', StringSplitOptions.TrimEntries);

        for (var i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value))
            {
                continue;
            }

            if (csvColumns is not null && i < csvColumns.Count && !string.IsNullOrWhiteSpace(csvColumns[i].Metric))
            {
                var unit = string.IsNullOrWhiteSpace(csvColumns[i].Unit) ? null : csvColumns[i].Unit;
                results.Add((csvColumns[i].Metric.Trim().ToLowerInvariant(), value, unit));
            }
            else
            {
                results.Add(($"ch{i}", value, null));
            }
        }

        return results;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryReadDouble(JsonElement element, out double value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number when element.TryGetDouble(out var d) && double.IsFinite(d):
                value = d;
                return true;
            case JsonValueKind.True:
                value = 1.0;
                return true;
            case JsonValueKind.False:
                value = 0.0;
                return true;
            default:
                value = default;
                return false;
        }
    }
}
