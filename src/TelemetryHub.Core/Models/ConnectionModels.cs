namespace TelemetryHub.Core.Models;

public enum ConnectionProtocol
{
    OpcUa = 0,
    Rest = 1,
    Snap7 = 2,
    Serial = 3
}

public enum ConnectionState
{
    Stopped = 0,
    Connecting = 1,
    Connected = 2,
    Faulted = 3
}

public static class ConnectionProtocolExtensions
{
    public static string ToDisplayName(this ConnectionProtocol protocol) => protocol switch
    {
        ConnectionProtocol.OpcUa => "OPC UA",
        ConnectionProtocol.Rest => "REST",
        ConnectionProtocol.Snap7 => "Snap7",
        ConnectionProtocol.Serial => "Serial",
        _ => protocol.ToString()
    };
}

public sealed class TelemetryConnection
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public ConnectionProtocol Protocol { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string Plant { get; set; } = "plant-1";
    public string Cell { get; set; } = "cell-a";
    public int PollIntervalMs { get; set; } = 2000;
    public bool AutoStart { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record OpcUaNodeMapping(
    string NodeId,
    string Metric,
    string Unit = "");

public sealed record OpcUaConnectionConfig(
    string EndpointUrl,
    bool UseSecurity = false,
    string? Username = null,
    string? Password = null,
    List<OpcUaNodeMapping>? Nodes = null);

public sealed record RestFieldMapping(
    string JsonPath,
    string Metric,
    string Unit = "");

public sealed record RestConnectionConfig(
    string Url,
    string Method = "GET",
    Dictionary<string, string>? Headers = null,
    List<RestFieldMapping>? Fields = null);

public sealed record Snap7TagMapping(
    string Address,
    string Metric,
    string Unit = "",
    double Scale = 1.0);

public sealed record Snap7ConnectionConfig(
    string Host,
    int Port = 102,
    string CpuType = "S71200",
    short Rack = 0,
    short Slot = 1,
    List<Snap7TagMapping>? Tags = null);

public sealed record SerialColumnMapping(
    string Metric,
    string Unit = "");

public sealed record SerialConnectionConfig(
    string PortName,
    int BaudRate = 115200,
    int DataBits = 8,
    string Parity = "None",
    string StopBits = "One",
    string NewLine = "\n",
    string Format = "Auto",
    List<SerialColumnMapping>? CsvColumns = null);

public sealed record ConnectionCreateRequest(
    string Name,
    ConnectionProtocol Protocol,
    string DeviceId,
    string Plant,
    string Cell,
    int PollIntervalMs,
    bool AutoStart,
    string ConfigJson);

public sealed record ConnectionRuntimeStatusDto(
    int Id,
    string Name,
    ConnectionProtocol Protocol,
    string DeviceId,
    string Plant,
    string Cell,
    int PollIntervalMs,
    bool AutoStart,
    string ConfigJson,
    ConnectionState State,
    string? LastError,
    long SamplesIngested,
    DateTimeOffset? LastSampleUtc);
