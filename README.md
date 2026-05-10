# AI Event Processing System

A high-performance backend service built with **.NET 8**, **EF Core**, and **PostgreSQL** that ingests, stores, and queries AI/IoT device telemetry events.

---

## Quick Start

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Docker & Docker Compose](https://docs.docker.com/get-docker/)

### Run with Docker Compose (recommended)

```bash
# Clone the repo
git clone <your-repo-url>
cd AIEventProcessor

# Start PostgreSQL + API
docker-compose up --build

# API is available at http://localhost:8080
# Swagger UI at http://localhost:8080/swagger
```

### Run locally (manual)

```bash
# 1. Start only the database
docker-compose up postgres -d

# 2. Run the API
cd src/AIEventProcessor.API
dotnet run
```

---

## API Reference

### `POST /api/events` — Ingest a single event

```bash
curl -X POST http://localhost:8080/api/events \
  -H "Content-Type: application/json" \
  -d '{
    "deviceId": "dev-001",
    "timestamp": "2026-04-07T10:15:30Z",
    "temperature": 32.5,
    "status": "OK",
    "metadata": { "modelVersion": "v1.2", "confidence": 0.93 }
  }'
```

**Response:** `201 Created` with the stored event.

---

### `POST /api/events/bulk` — Ingest up to 10,000 events

```bash
curl -X POST http://localhost:8080/api/events/bulk \
  -H "Content-Type: application/json" \
  -d '{
    "events": [
      { "deviceId": "dev-001", "timestamp": "2026-04-07T10:00:00Z", "temperature": 30.1, "status": "OK" },
      { "deviceId": "dev-002", "timestamp": "2026-04-07T10:01:00Z", "temperature": 28.5, "status": "ERROR" }
    ]
  }'
```

**Response:** `202 Accepted`
```json
{ "accepted": 2, "inserted": 2, "elapsedMs": 45 }
```

---

### `GET /api/events` — Query events with filters

| Query Param | Type     | Description                        |
|-------------|----------|------------------------------------|
| `deviceId`  | string   | Filter by device ID                |
| `from`      | datetime | Start of timestamp range (UTC)     |
| `to`        | datetime | End of timestamp range (UTC)       |
| `status`    | string   | Filter by status (`OK`, `ERROR`…)  |
| `page`      | int      | Page number (default: 1)           |
| `pageSize`  | int      | Results per page (default: 100)    |

```bash
curl "http://localhost:8080/api/events?deviceId=dev-001&status=OK&from=2026-04-01&page=1&pageSize=50"
```

---

### `GET /api/events/summary` — Per-device aggregated stats

```bash
curl http://localhost:8080/api/events/summary
```

**Response:**
```json
[
  {
    "deviceId": "dev-001",
    "eventCount": 1500,
    "averageTemperature": 28.4,
    "maxTemperature": 45.0,
    "minTemperature": 12.1
  }
]
```

---

## Running Tests

```bash
# Unit tests only (no Docker required)
dotnet test --filter "FullyQualifiedName~Unit"

# All tests including integration (requires Docker for Testcontainers)
dotnet test

# With coverage report
dotnet test --collect:"XPlat Code Coverage"
```

---

## Project Structure

```
AIEventProcessor/
├── src/
│   ├── AIEventProcessor.API/
│   │   ├── Controllers/         # HTTP layer — thin, delegates to services
│   │   ├── Data/                # EF Core DbContext and configurations
│   │   ├── DTOs/                # Request / response models
│   │   ├── Middleware/          # Global exception handler
│   │   ├── Models/              # Domain entities (Device, Event)
│   │   ├── Services/            # Business logic (EventService)
│   │   ├── Program.cs           # App bootstrap and DI wiring
│   │   └── appsettings.json
│   └── AIEventProcessor.Tests/
│       ├── Unit/                # Fast in-memory tests
│       ├── Integration/         # Real Postgres via Testcontainers
│       └── TestHelpers.cs
├── docker-compose.yml
├── Dockerfile
└── README.md
```

---

## Architecture Decisions

### 1. EF Core + EFCore.BulkExtensions for bulk inserts

**Decision:** Standard EF Core `SaveChangesAsync` is used for single-event ingestion. For bulk ingestion (up to 10,000 events), `EFCore.BulkExtensions` is used.

**Why:** EF Core's default `AddRange` + `SaveChanges` issues one `INSERT` per row, which is catastrophically slow at scale. `BulkInsert` maps to a single `COPY` or multi-row `INSERT` statement, reducing 10,000 round-trips to roughly 10 (chunked at 1,000 rows each).

**Trade-off:** BulkExtensions adds a third-party dependency and slightly increases complexity, but the performance gain (100x+ for large batches) justifies it.

---

### 2. Denormalized `DeviceId` string on the `Events` table

**Decision:** `Events` stores both a foreign key (`DeviceEntityId`) and a copy of the `DeviceId` string.

**Why:** The most common query pattern filters by `DeviceId` string directly (from an API query parameter). Doing a join to resolve the string through the FK on every query adds unnecessary cost. The denormalized string column, combined with a composite index `(DeviceId, Timestamp)`, makes the hottest queries index-only scans.

**Trade-off:** Slight data duplication. Acceptable because `DeviceId` is immutable once created.

---

### 3. `Metadata` stored as PostgreSQL `JSONB`

**Decision:** The `metadata` field is stored as a `jsonb` column rather than a separate table or a `varchar`.

**Why:** The task specifies a JSON column. `jsonb` (binary JSON) in PostgreSQL is indexed, queryable with operators (`->`, `@>`), and more efficient than `json` (text) for reads. It also allows future GIN indexing on specific metadata keys without schema changes.

**Trade-off:** Slightly more complex EF Core configuration. JSON column filtering is not done in this version (not required), so the full power of JSONB isn't used yet — but the door is open.

---

### 4. Concurrency handling with execution strategy + unique index

**Decision:** Device upsert uses an optimistic "check then insert" pattern with a `DbUpdateException` catch on the unique index constraint.

**Why:** Under concurrent load, two requests for a brand-new `deviceId` can race. Rather than using pessimistic locking (which serializes all device writes), we let the unique index enforce the constraint and gracefully handle the rare collision by fetching the already-inserted PK. The `CreateExecutionStrategy` wrapper ensures the retry logic is compatible with Npgsql's retry policy.

**Trade-off:** Slightly more code. The trade-off is worth it for higher throughput under concurrent write load.

---

### 5. `AsNoTracking()` on all read queries

**Decision:** All `GET` operations use `.AsNoTracking()`.

**Why:** EF Core's change tracker adds memory overhead and CPU cost for every entity loaded. Since `GET` queries never modify data, tracking is wasteful. `AsNoTracking` gives a measurable speedup on high-frequency read paths.

---

### 6. Single aggregation query for `/summary`

**Decision:** The summary endpoint uses a single `GROUP BY` query translated by EF Core rather than loading all events into memory and aggregating in C#.

**Why:** Pushing aggregation to the database is always faster than loading millions of rows into the application layer. EF Core correctly translates the LINQ `GroupBy` → `SELECT … GROUP BY` with `AVG`, `MAX`, `MIN`, `COUNT`.

---

## Trade-offs & Assumptions

| Area | Decision | Trade-off |
|---|---|---|
| Auth | No authentication | Assumed internal/trusted network. Add JWT or API key middleware for production. |
| Migrations | Auto-applied at startup | Convenient for dev/Docker. For production, run `dotnet ef database update` in a separate deploy step. |
| Bulk batch size | 1,000 rows/chunk | Balances memory pressure vs. round-trips. Tune based on row size and available RAM. |
| Pagination | Default 100, max 10,000 | Prevents runaway queries. Cursor-based pagination would be better for very large result sets. |
| Metadata querying | Not indexed | JSONB GIN index can be added if metadata filtering becomes a requirement. |
| Timestamp storage | Stored as UTC | All timestamps are normalised to UTC on ingestion. Clients must send UTC or offset-aware timestamps. |
| Integration tests | Testcontainers (Docker) | Requires Docker on CI. Provides realistic test coverage; InMemory DB alone cannot test JSONB or index behaviour. |

---

## Database Schema

```sql
-- Devices
CREATE TABLE "Devices" (
    "Id"          SERIAL PRIMARY KEY,
    "DeviceId"    VARCHAR(100) NOT NULL UNIQUE,
    "FirstSeenAt" TIMESTAMPTZ NOT NULL,
    "LastSeenAt"  TIMESTAMPTZ NOT NULL
);
CREATE UNIQUE INDEX "IX_Devices_DeviceId" ON "Devices" ("DeviceId");

-- Events
CREATE TABLE "Events" (
    "Id"             BIGSERIAL PRIMARY KEY,
    "DeviceId"       VARCHAR(100) NOT NULL,
    "Timestamp"      TIMESTAMPTZ  NOT NULL,
    "Temperature"    DOUBLE PRECISION NOT NULL,
    "Status"         VARCHAR(50)  NOT NULL,
    "Metadata"       JSONB        NOT NULL DEFAULT '{}',
    "CreatedAt"      TIMESTAMPTZ  NOT NULL,
    "DeviceEntityId" INT          NOT NULL REFERENCES "Devices"("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_Events_DeviceId_Timestamp" ON "Events" ("DeviceId", "Timestamp" DESC);
CREATE INDEX "IX_Events_Status"             ON "Events" ("Status");
```

---

## Health Check

```bash
curl http://localhost:8080/health
# {"status":"Healthy","results":{"postgres":{"status":"Healthy"}}}
```
