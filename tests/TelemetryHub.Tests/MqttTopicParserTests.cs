using TelemetryHub.Core.Services;
using Xunit;

namespace TelemetryHub.Tests;

public sealed class MqttTopicParserTests
{
    [Fact]
    public void TryParse_ValidTopic_ExtractsNormalizedSegments()
    {
        var ok = MqttTopicParser.TryParse("industrial/Worcester-Alpha/cell-A/cold-spray-01/gas_pressure_psi", out var info, out var error);

        Assert.True(ok, error);
        Assert.NotNull(info);
        Assert.Equal("worcester-alpha", info.Plant);
        Assert.Equal("cell-a", info.Cell);
        Assert.Equal("cold-spray-01", info.DeviceId);
        Assert.Equal("gas_pressure_psi", info.Metric);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("factory/plant/cell/dev/metric")]
    [InlineData("industrial/plant/cell/dev")]
    [InlineData("industrial/plant/+/dev/metric")]
    [InlineData("industrial/plant/#")]
    [InlineData("industrial/plant/cell/dev/bad metric!")]
    public void TryParse_InvalidTopic_ReturnsFalseWithError(string? topic)
    {
        var ok = MqttTopicParser.TryParse(topic, out var info, out var error);

        Assert.False(ok);
        Assert.Null(info);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
