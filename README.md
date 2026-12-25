# Industrial Telemetry Hub

[![.NET CI](https://github.com/Apassmore638/industrial-telemetry-hub/actions/workflows/ci.yml/badge.svg)](https://github.com/Apassmore638/industrial-telemetry-hub/actions/workflows/ci.yml)

A real-time **C# / .NET 9** industrial telemetry ingestion platform with live **OPC UA**, **REST (polling & push)**, **Snap7 (Siemens S7 PLC)**, **Serial (RS-232/RS-485/USB COM)**, and **MQTT** support, a deterministic anomaly detection engine, REST API, and live **Blazor Server** dashboard backed by **Entity Framework Core + SQLite**.

Designed to model production telemetry workflows for manufacturing cells, robotics, PLCs, benchtop sensors, and thermal hardware using standardized `industrial/{plant}/{cell}/{deviceId}/{metric}` topic conventions.

---

## Architecture

```mermaid
flowchart LR
    OPC["OPC UA Servers<br/>(opc.tcp://)"] --> MGR["ConnectionManagerService<br/>(Live Start/Stop/Retry)"]
    RESTP["REST Endpoints<br/>(JSONPath Poller)"] --> MGR
    S7["Siemens S7 PLCs<br/>(Snap7 / S7netplus)"] --> MGR
    SER["Serial COM Devices<br/>(JSON / KV / CSV)"] --> MGR
    PUSH["REST / MQTT Push<br/>(/api/telemetry)"] --> SVC["TelemetryService<br/>(Infrastructure)"]
    MGR --> SVC
    SVC --> ENGINE["AnomalyDetectionEngine<br/>(Bounds · Z-Score · Rate-of-Change)"]
    SVC --> DB[("SQLite via<br/>EF Core 9")]
    DB --> BLAZOR["Live Blazor Server<br/>Dashboard & Connection Manager"]
    ENGINE --> DB
```

---

## Key Features

- **Pluggable Live Protocol Connectors (`ITelemetryConnector`):**
  - **OPC UA (`OPCFoundation.NetStandard.Opc.Ua.Client`):** Connects to `opc.tcp://` servers with optional username/password auth, auto-accept lab cert store, batched node reads, and reconnect backoff.
  - **REST Poller & Push (`IHttpClientFactory` + `JsonPathExtractor`):** Polls external HTTP JSON endpoints using dot/array-index JSONPath mappings (`sensors.chamber.temp_c`, `items[0].pressure`), plus push ingestion via `POST /api/telemetry`.
  - **Snap7 / Siemens S7 PLC (`S7netplus`):** Reads `S7200`, `S7200Smart`, `S7300`, `S7400`, `S71200`, and `S71500` PLCs over ISO-on-TCP (port `102`), with validated S7 addressing (`DB1.DBD0`, `DB1.DBW4`, `DB1.DBX0.0`, `MW10`, `I0.1`, `Q1.0`) and scaling.
  - **Serial (`System.IO.Ports` + `SerialFrameParser`):** Streams RS-232/RS-485/USB-UART lines on Windows (`COM*`) or Linux (`/dev/ttyUSB*`), auto-detecting JSON lines, `key=value` / `key:value`, or mapped CSV frames.
  - **MQTT Topic Convention (`MqttTopicParser`):** Strictly validates and normalizes `industrial/{plant}/{cell}/{deviceId}/{metric}` topics while rejecting wildcards and malformed segments.
- **Deterministic Anomaly Detection Engine:**
  - Hard min/max threshold bounds (`ThresholdHigh` / `ThresholdLow`)
  - Rolling **Z-score** statistical spike detection (`ZScoreSpike`)
  - **Rate-of-change** excursion detection (`RateOfChange`)
  - Configurable per-rule **cooldown deduplication**
- **Live Blazor Server Dashboard & Connection Manager:**
  - Dark-mode dashboard polling every 2 seconds with severity badges and one-click alert acknowledgement.
  - Add, start, stop, monitor sample counts/errors, and delete real protocol connections right in the browser, plus a live **Simulator On/Off** toggle.
- **Automated Tests & CI:** xUnit unit tests (parsers, validators, topic parser, anomaly engine) + `WebApplicationFactory` integration tests running on every push via GitHub Actions.

---

## Quick Start

```bash
# Restore, build, and run tests
dotnet test IndustrialTelemetryHub.sln

# Run the API + live Blazor Server dashboard (http://localhost:5080)
dotnet run --project src/TelemetryHub.Web
```

On first boot, 4 ready-to-edit connection templates are seeded (`AutoStart = false`):
- **Local Hub Stats (REST Demo)** — polls `http://localhost:5080/api/stats` immediately when you click **Start**.
- **Robot Cell OPC UA** — template for `opc.tcp://localhost:4840`.
- **Siemens S7-1200 Line PLC** — template for `192.168.0.10:102` (`DB1.DBD0`, `DB1.DBW4`).
- **Benchtop Sensor Serial** — template for `COM3` at `115200` baud (`Auto` frame detection).

---

## REST API Endpoints

| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `GET` | `/health` | Service health check & supported protocol list |
| `GET` | `/api/stats` | Aggregate device, reading, and alert counts |
| `GET` | `/api/devices` | All devices with rolling metric summaries & active alert counts |
| `GET` | `/api/telemetry/{deviceId}?limit=50` | Recent telemetry readings for a device |
| `POST` | `/api/telemetry` | Push a single reading (by `topic` or `deviceId`+`metric`) |
| `POST` | `/api/telemetry/batch` | Push a batch of readings |
| `GET` | `/api/alerts?activeOnly=true` | List active or historical anomaly alerts |
| `POST` | `/api/alerts/{id}/acknowledge` | Acknowledge an active alert |
| `GET` | `/api/connections` | List all configured protocol connections & live runtime states |
| `GET` | `/api/connections/serial-ports` | List detected local serial/COM ports |
| `POST` | `/api/connections` | Validate and save a new OPC UA, REST, Snap7, or Serial connection |
| `POST` | `/api/connections/{id}/start` | Start a connection worker immediately |
| `POST` | `/api/connections/{id}/stop` | Stop a running connection worker |
| `DELETE` | `/api/connections/{id}` | Stop and delete a connection |
| `GET` | `/api/simulator` | Check whether the built-in device simulator is enabled |
| `POST` | `/api/simulator/toggle` | Pause/resume the built-in simulator live |

### Example Connection Payload (Snap7 / Siemens S7 PLC)

```bash
curl -X POST http://localhost:5080/api/connections \
  -H "Content-Type: application/json" \
  -d '{
    "name": "Cell C S7-1500 PLC",
    "protocol": 2,
    "deviceId": "plc-s7-cell-c",
    "plant": "worcester-alpha",
    "cell": "cell-c",
    "pollIntervalMs": 2000,
    "autoStart": false,
    "configJson": "{\"host\":\"192.168.0.10\",\"port\":102,\"cpuType\":\"S71500\",\"rack\":0,\"slot\":1,\"tags\":[{\"address\":\"DB1.DBD0\",\"metric\":\"line_pressure_psi\",\"unit\":\"psi\",\"scale\":1.0}]}"
  }'
```

---

## Project Layout

```text
industrial-telemetry-hub/
├── src/
│   ├── TelemetryHub.Core/            # Models, ITelemetryConnector, MqttTopicParser, SerialFrameParser, JsonPathExtractor, Snap7AddressValidator, AnomalyDetectionEngine
│   ├── TelemetryHub.Infrastructure/  # EF Core SQLite context, OPC UA / REST / Snap7 / Serial connectors, ConnectionManagerService, TelemetryService, Simulator worker
│   └── TelemetryHub.Web/             # ASP.NET Core REST API + Blazor Server live dashboard & Connection Manager UI
└── tests/
    └── TelemetryHub.Tests/           # xUnit unit & WebApplicationFactory integration tests
```

## License

MIT — © 2026 Abraham Passmore
