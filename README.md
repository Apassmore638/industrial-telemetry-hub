# Industrial Telemetry Hub

[![.NET CI](https://github.com/Apassmore638/industrial-telemetry-hub/actions/workflows/ci.yml/badge.svg)](https://github.com/Apassmore638/industrial-telemetry-hub/actions/workflows/ci.yml)

A real-time **C# / .NET 9** industrial telemetry ingestion platform, anomaly detection engine, REST API, and live **Blazor Server** dashboard backed by **Entity Framework Core + SQLite**.

Designed to model production telemetry workflows for manufacturing cells, robotics, and thermal hardware using standardized `industrial/{plant}/{cell}/{deviceId}/{metric}` MQTT topic conventions.

---

## Architecture

```mermaid
flowchart LR
    SIM["Simulated / Field Devices<br/>(MQTT / OPC UA / Modbus / REST)"] --> API["ASP.NET Core 9<br/>Minimal REST API"]
    API --> PARSER["MqttTopicParser<br/>(TelemetryHub.Core)"]
    PARSER --> SVC["TelemetryService<br/>(Infrastructure)"]
    SVC --> ENGINE["AnomalyDetectionEngine<br/>(Bounds · Z-Score · Rate-of-Change)"]
    SVC --> DB[("SQLite via<br/>EF Core 9")]
    DB --> BLAZOR["Live Blazor Server<br/>Dashboard"]
    ENGINE --> DB
```

---

## Key Features

- **Standardized MQTT Topic Parser:** Strictly validates and normalizes `industrial/{plant}/{cell}/{deviceId}/{metric}` topics while rejecting wildcards and malformed segments.
- **Deterministic Anomaly Detection Engine:**
  - Hard min/max threshold bounds (`ThresholdHigh` / `ThresholdLow`)
  - Rolling **Z-score** statistical spike detection (`ZScoreSpike`)
  - **Rate-of-change** excursion detection (`RateOfChange`)
  - Configurable per-rule **cooldown deduplication**
- **REST API + SQLite Persistence:** Single and batch ingestion endpoints, rolling per-device summaries, alert acknowledgement, and global hub statistics.
- **Live Blazor Server Dashboard:** 100% C# dark-mode dashboard polling every 3 seconds with severity badges and one-click alert acknowledgement.
- **Automated Tests & CI:** xUnit unit tests + `WebApplicationFactory` integration tests running on every push via GitHub Actions.

---

## Quick Start

```bash
# Restore, build, and run tests
dotnet test IndustrialTelemetryHub.sln

# Run the API + live Blazor Server dashboard
dotnet run --project src/TelemetryHub.Web
```

Then open the URL printed in the console (for example `http://localhost:5000`).

---

## REST API Endpoints

| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `GET` | `/health` | Service health check |
| `GET` | `/api/stats` | Aggregate device, reading, and alert counts |
| `GET` | `/api/devices` | All devices with rolling metric summaries & active alert counts |
| `GET` | `/api/telemetry/{deviceId}?limit=50` | Recent telemetry readings for a device |
| `POST` | `/api/telemetry` | Ingest a single reading (by `topic` or `deviceId`+`metric`) |
| `POST` | `/api/telemetry/batch` | Ingest a batch of readings |
| `GET` | `/api/alerts?activeOnly=true` | List active or historical anomaly alerts |
| `POST` | `/api/alerts/{id}/acknowledge` | Acknowledge an active alert |

### Example Ingestion Request

```bash
curl -X POST http://localhost:5000/api/telemetry \
  -H "Content-Type: application/json" \
  -d '{
    "topic": "industrial/worcester-alpha/cell-a/cold-spray-cell-01/gas_pressure_psi",
    "value": 798.5,
    "unit": "psi"
  }'
```

---

## Project Layout

```text
industrial-telemetry-hub/
├── src/
│   ├── TelemetryHub.Core/            # Domain models, MqttTopicParser, AnomalyDetectionEngine
│   ├── TelemetryHub.Infrastructure/  # EF Core SQLite context, TelemetryService, Simulator worker
│   └── TelemetryHub.Web/             # ASP.NET Core REST API + Blazor Server live dashboard
└── tests/
    └── TelemetryHub.Tests/           # xUnit unit & WebApplicationFactory integration tests
```

## License

MIT — © 2026 Abraham Passmore
