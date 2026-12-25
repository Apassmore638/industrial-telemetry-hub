using System.Text.RegularExpressions;

namespace TelemetryHub.Core.Services;

public static partial class Snap7AddressValidator
{
    public static readonly IReadOnlyList<string> SupportedCpuTypes =
    [
        "S7200",
        "S7200Smart",
        "S7300",
        "S7400",
        "S71200",
        "S71500"
    ];

    public static bool IsValidCpuType(string? cpuType) =>
        !string.IsNullOrWhiteSpace(cpuType) &&
        SupportedCpuTypes.Any(c => string.Equals(c, cpuType.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsValidAddress(string? address) =>
        !string.IsNullOrWhiteSpace(address) &&
        S7AddressRegex().IsMatch(address.Trim());

    [GeneratedRegex(@"^(DB\d+\.(DBX\d+\.[0-7]|DBB\d+|DBW\d+|DBD\d+)|[IMQ](B|W|D)\d+|[IMQ]\d+\.[0-7])$", RegexOptions.IgnoreCase)]
    private static partial Regex S7AddressRegex();
}
