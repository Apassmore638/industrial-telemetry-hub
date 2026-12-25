using System.Globalization;
using System.Text.Json;

namespace TelemetryHub.Core.Services;

public static class JsonPathExtractor
{
    /// <summary>
    /// Extracts a numeric value from a JSON document using a simple dot + array-index path,
    /// e.g. "totalReadings", "sensors.chamber.temp_c", or "items[0].pressure".
    /// </summary>
    public static bool TryExtractDouble(JsonElement root, string path, out double value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var current = root;
        var trimmed = path.Trim();
        if (trimmed.StartsWith("$."))
        {
            trimmed = trimmed[2..];
        }
        else if (trimmed.StartsWith('$'))
        {
            trimmed = trimmed[1..];
        }

        var segments = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var segment in segments)
        {
            var cursor = 0;
            while (cursor < segment.Length)
            {
                var bracketStart = segment.IndexOf('[', cursor);
                if (bracketStart < 0)
                {
                    var propName = segment[cursor..];
                    if (!TryStepProperty(ref current, propName))
                    {
                        return false;
                    }
                    break;
                }

                if (bracketStart > cursor)
                {
                    var propName = segment[cursor..bracketStart];
                    if (!TryStepProperty(ref current, propName))
                    {
                        return false;
                    }
                }

                var bracketEnd = segment.IndexOf(']', bracketStart + 1);
                if (bracketEnd < 0)
                {
                    return false;
                }

                var idxText = segment[(bracketStart + 1)..bracketEnd];
                if (!int.TryParse(idxText, NumberStyles.None, CultureInfo.InvariantCulture, out var idx) ||
                    current.ValueKind != JsonValueKind.Array ||
                    idx < 0 || idx >= current.GetArrayLength())
                {
                    return false;
                }

                current = current[idx];
                cursor = bracketEnd + 1;
            }
        }

        return TryConvertToDouble(current, out value);
    }

    private static bool TryStepProperty(ref JsonElement current, string name)
    {
        if (current.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var prop in current.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                current = prop.Value;
                return true;
            }
        }

        return false;
    }

    private static bool TryConvertToDouble(JsonElement element, out double value)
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
            case JsonValueKind.String when double.TryParse(
                element.GetString(),
                NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var parsed) && double.IsFinite(parsed):
                value = parsed;
                return true;
            default:
                value = default;
                return false;
        }
    }
}
