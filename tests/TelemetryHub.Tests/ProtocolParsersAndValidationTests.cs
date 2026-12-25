using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TelemetryHub.Core.Models;
using TelemetryHub.Core.Services;
using TelemetryHub.Infrastructure.Connectors;
using Xunit;

namespace TelemetryHub.Tests;

public sealed class ProtocolParsersAndValidationTests
{
    [Fact]
    public void SerialFrameParser_ParsesJsonFlatObjectAndSingleEnvelope()
    {
        var flat = SerialFrameParser.Parse("""{"gas_pressure_psi": 581.2, "gas_temp_c": 412.5}""", "Auto");
        Assert.Equal(2, flat.Count);
        Assert.Contains(flat, x => x.Metric == "gas_pressure_psi" && x.Value == 581.2);
        Assert.Contains(flat, x => x.Metric == "gas_temp_c" && x.Value == 412.5);

        var env = SerialFrameParser.Parse("""{"metric":"ChamberTemp","value":128.4,"unit":"°C"}""", "Json");
        var single = Assert.Single(env);
        Assert.Equal("chambertemp", single.Metric);
        Assert.Equal(128.4, single.Value);
        Assert.Equal("°C", single.Unit);
    }

    [Fact]
    public void SerialFrameParser_ParsesKeyValueAndCsvFrames()
    {
        var kv = SerialFrameParser.Parse("pressure=601.5, temp:212.0; bad=abc", "Auto");
        Assert.Equal(2, kv.Count);
        Assert.Equal("pressure", kv[0].Metric);
        Assert.Equal(601.5, kv[0].Value);
        Assert.Equal("temp", kv[1].Metric);
        Assert.Equal(212.0, kv[1].Value);

        var cols = new List<SerialColumnMapping>
        {
            new("temp_c", "°C"),
            new("pressure_psi", "psi")
        };
        var csv = SerialFrameParser.Parse("24.5, 590.1", "Csv", cols);
        Assert.Equal(2, csv.Count);
        Assert.Equal(("temp_c", 24.5, "°C"), csv[0]);
        Assert.Equal(("pressure_psi", 590.1, "psi"), csv[1]);
    }

    [Fact]
    public void SerialFrameParser_IgnoresEmptyOrInvalidLines()
    {
        Assert.Empty(SerialFrameParser.Parse("   ", "Auto"));
        Assert.Empty(SerialFrameParser.Parse("{not json", "Json"));
    }

    [Fact]
    public void JsonPathExtractor_ExtractsFlatNestedArrayAndBooleanValues()
    {
        using var doc = JsonDocument.Parse("""
        {
          "totalReadings": 42,
          "active": true,
          "sensors": {
            "chamber": { "temp_c": 185.75 }
          },
          "items": [
            { "pressure": 712.4 }
          ]
        }
        """);

        Assert.True(JsonPathExtractor.TryExtractDouble(doc.RootElement, "totalReadings", out var total));
        Assert.Equal(42, total);

        Assert.True(JsonPathExtractor.TryExtractDouble(doc.RootElement, "$.active", out var active));
        Assert.Equal(1.0, active);

        Assert.True(JsonPathExtractor.TryExtractDouble(doc.RootElement, "sensors.chamber.temp_c", out var temp));
        Assert.Equal(185.75, temp);

        Assert.True(JsonPathExtractor.TryExtractDouble(doc.RootElement, "items[0].pressure", out var pressure));
        Assert.Equal(712.4, pressure);

        Assert.False(JsonPathExtractor.TryExtractDouble(doc.RootElement, "items[5].pressure", out _));
        Assert.False(JsonPathExtractor.TryExtractDouble(doc.RootElement, "missing.path", out _));
    }

    [Theory]
    [InlineData("DB1.DBD0", true)]
    [InlineData("DB12.DBW4", true)]
    [InlineData("DB1.DBX0.7", true)]
    [InlineData("DB2.DBB10", true)]
    [InlineData("MW10", true)]
    [InlineData("I0.1", true)]
    [InlineData("Q1.0", true)]
    [InlineData("DB1.DBX0.9", false)]
    [InlineData("BAD_ADDR", false)]
    public void Snap7AddressValidator_ValidatesAddresses(string address, bool expected)
    {
        Assert.Equal(expected, Snap7AddressValidator.IsValidAddress(address));
    }

    [Fact]
    public void ConnectorValidators_AcceptValidAndRejectInvalidConfigs()
    {
        var opc = new OpcUaTelemetryConnector(NullLogger<OpcUaTelemetryConnector>.Instance);
        Assert.Null(opc.ValidateConfig("""{"endpointUrl":"opc.tcp://localhost:4840","nodes":[{"nodeId":"ns=2;s=Temp","metric":"temp_c"}]}"""));
        Assert.NotNull(opc.ValidateConfig("""{"endpointUrl":"http://wrong-scheme","nodes":[{"nodeId":"ns=2;s=Temp","metric":"temp_c"}]}"""));

        var rest = new RestTelemetryConnector(new DummyHttpClientFactory(), NullLogger<RestTelemetryConnector>.Instance);
        Assert.Null(rest.ValidateConfig("""{"url":"http://localhost:5080/api/stats","fields":[{"jsonPath":"totalReadings","metric":"total"}]}"""));
        Assert.NotNull(rest.ValidateConfig("""{"url":"ftp://bad","fields":[{"jsonPath":"a","metric":"b"}]}"""));

        var s7 = new Snap7TelemetryConnector(NullLogger<Snap7TelemetryConnector>.Instance);
        Assert.Null(s7.ValidateConfig("""{"host":"192.168.0.10","port":102,"cpuType":"S71200","rack":0,"slot":1,"tags":[{"address":"DB1.DBD0","metric":"pressure"}]}"""));
        Assert.NotNull(s7.ValidateConfig("""{"host":"192.168.0.10","port":102,"cpuType":"S79999","rack":0,"slot":1,"tags":[{"address":"DB1.DBD0","metric":"pressure"}]}"""));
        Assert.NotNull(s7.ValidateConfig("""{"host":"192.168.0.10","port":102,"cpuType":"S71200","rack":0,"slot":1,"tags":[{"address":"INVALID","metric":"pressure"}]}"""));

        var serial = new SerialTelemetryConnector(NullLogger<SerialTelemetryConnector>.Instance);
        Assert.Null(serial.ValidateConfig("""{"portName":"COM3","baudRate":115200,"dataBits":8,"parity":"None","stopBits":"One","format":"Auto"}"""));
        Assert.NotNull(serial.ValidateConfig("""{"portName":"","baudRate":115200}"""));
        Assert.NotNull(serial.ValidateConfig("""{"portName":"COM3","baudRate":9600,"parity":"Bogus"}"""));
    }

    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
