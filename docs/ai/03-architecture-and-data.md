# 03 — Architecture, Data Model, Data Access & Deployment

## 1. Clean Architecture Layering

```mermaid
flowchart TB
    Api["DsRail.Api<br/>(REST Endpoints, SignalR Hubs, Middleware, OpenAPI, DI)"]
    Infra["DsRail.Infrastructure<br/>(EF Core / Npgsql, Migrations, Batch Writers, Background Workers, JWT, Serilog)"]
    App["DsRail.Application<br/>(MediatR Commands/Queries, DTOs, Interfaces, FluentValidation)"]
    Domain["DsRail.Domain<br/>(Entities, Value Objects, RailLine Geo, Localization & Defect Algorithms)"]
    Tests["DsRail.Domain.Tests<br/>(xUnit — pure unit tests, no DB or network)"]

    Api --> App
    Api --> Infra
    Infra --> App
    App --> Domain
    Tests --> Domain
```

### Dependency Rules
- **`DsRail.Domain`**: Pure C# (`net11.0`). Zero NuGet dependencies (no EF Core, no ASP.NET, no SignalR, no MediatR). Contains domain entities, value objects, Marmaray track geometry (`RailLine`), map matching, clock sync estimator, train state/trajectory estimator, impact detector, and defect clusterer.
- **`DsRail.Application`**: Depends only on `DsRail.Domain`, `MediatR`, `FluentValidation`, `Microsoft.Extensions.Logging.Abstractions`. Contains CQRS handlers, request/response DTOs, validation behaviors, and narrow persistence/realtime interfaces (`IAppDbContext`, `IIngestionQueue`, `IMonitoringNotifier`, `ITokenService`, `IPasswordHasher`, `IRailLineProvider`).
- **`DsRail.Infrastructure`**: Depends on `DsRail.Application` (and transitively `Domain`). Contains `AppDbContext`, EF Core entity configurations & migrations, `Channel<T>`-backed ingestion buffers, `BackgroundService` workers (batch DB writer + telemetry processing engine), JWT + refresh token service, Serilog configuration, health checks.
- **`DsRail.Api`**: Thin composition root. Minimal APIs or Controllers for REST endpoints, SignalR hubs (`/gps-telemetry`, `/feature-telemetry`, `/hubs/monitoring`), centralized `IExceptionHandler` (RFC 9457 ProblemDetails), OpenAPI generation, JWT middleware, CORS.
- **No unjustified abstractions:** Do not introduce redundant `IGenericRepository<T>` wrappers over EF Core `DbSet<T>`. Use `IAppDbContext` directly in Application query/command handlers (with `.AsNoTracking()` on queries) and dedicated batch writer/processor ports where specialized SQL/batch semantics are required.

---

## 2. Database Schema & Indexing (PostgreSQL + EF Core)

Use snake_case table/column naming (`UseSnakeCaseNamingConvention()` or explicit `IEntityTypeConfiguration<T>`). All timestamps stored as `timestamptz` (UTC).

### Core Tables

1. **`gps_telemetry_records`**
   - `id` (`bigserial`, PK)
   - `router_id` (`varchar(64)`, NOT NULL)
   - `msg_id` (`bigint`, NOT NULL)
   - `recorded_at_utc` (`timestamptz`, NOT NULL) — from `payload.ts`
   - `received_at_utc` (`timestamptz`, NOT NULL) — server ingestion time (audit only)
   - `lat` (`double precision`, NOT NULL)
   - `lon` (`double precision`, NOT NULL)
   - `route` (`varchar(128)`, NOT NULL)
   - `projected_chainage_m` (`double precision`, NULL) — computed map-matched chainage
   - `is_outlier` (`boolean`, NOT NULL, default `false`)
   - **Constraints & Indexes:**
     - `UNIQUE (router_id, msg_id)` — guarantees idempotency against duplicate deliveries.
     - `INDEX (recorded_at_utc)` — fast time-window queries for trajectory interpolation & clock sync.

2. **`rail_telemetry_records`**
   - `id` (`bigserial`, PK)
   - `router_id` (`varchar(64)`, NOT NULL)
   - `unit_id` (`varchar(64)`, NOT NULL)
   - `msg_id` (`bigint`, NOT NULL)
   - `can_id` (`integer`, NOT NULL)
   - `sensor_ts_utc` (`timestamptz`, NOT NULL) — raw `payload.ts` (unsynchronized sensor clock)
   - `received_at_utc` (`timestamptz`, NOT NULL)
   - `record_type` (`varchar(32)`, NOT NULL)
   - `session_id` (`bigint`, NOT NULL)
   - `sequence` (`bigint`, NOT NULL)
   - `first_sample_index` (`bigint`, NOT NULL)
   - `rms_x`, `rms_y`, `rms_z` (`double precision`, NOT NULL)
   - `max_micro_rms_x`, `max_micro_rms_y`, `max_micro_rms_z` (`double precision`, NOT NULL)
   - `peak_raw_x`, `peak_raw_y`, `peak_raw_z` (`integer`, NOT NULL)
   - `peak_offset_x`, `peak_offset_y`, `peak_offset_z` (`integer`, NOT NULL)
   - `sample_count` (`integer`, NOT NULL)
   - `flags` (`integer`, NOT NULL)
   - `is_impact_candidate` (`boolean`, NOT NULL, default `false`)
   - `is_processed` (`boolean`, NOT NULL, default `false`)
   - **Constraints & Indexes:**
     - `UNIQUE (router_id, msg_id)` — idempotency.
     - `INDEX (sensor_ts_utc)` — chronological replay & clock alignment.
     - `INDEX (session_id, sequence)` — station-to-station segment analysis.
     - Partial index `INDEX (is_impact_candidate, is_processed) WHERE is_impact_candidate = true` — fast lookup of impact candidates needing localization/re-localization.

3. **`rail_defects`**
   - `id` (`uuid`, PK)
   - `chainage_m` (`double precision`, NOT NULL)
   - `lat` (`double precision`, NOT NULL)
   - `lon` (`double precision`, NOT NULL)
   - `confidence` (`double precision`, NOT NULL) — `0.0..1.0`
   - `pass_count` (`integer`, NOT NULL)
   - `first_seen_utc` (`timestamptz`, NOT NULL)
   - `last_seen_utc` (`timestamptz`, NOT NULL)
   - `is_confirmed` (`boolean`, NOT NULL) — distinguishes exposed defects vs single-pass candidate clusters (or expose with calibrated confidence; see `04-algorithms.md`)
   - `updated_at_utc` (`timestamptz`, NOT NULL)
   - **Indexes:** `INDEX (chainage_m)`, `INDEX (confidence DESC)`.

4. **`defect_measurements`** (FK → `rail_defects.id` ON DELETE CASCADE, FK → `rail_telemetry_records.id`)
   - `id` (`uuid`, PK)
   - `defect_id` (`uuid`, FK → `rail_defects.id`, NULLABLE initially or linked to candidate cluster)
   - `rail_record_id` (`bigint`, FK → `rail_telemetry_records.id`, UNIQUE — one impact measurement per rail record)
   - `impact_time_utc` (`timestamptz`, NOT NULL) — clock-corrected UTC impact timestamp
   - `estimated_chainage_m` (`double precision`, NOT NULL)
   - `position_uncertainty_m` (`double precision`, NOT NULL)
   - `position_source` (`varchar(16)`, NOT NULL) — `"gps"` | `"estimate"`
   - `direction` (`varchar(16)`, NOT NULL) — `"Gebze"` | `"Halkalı"`
   - `speed_kmh` (`double precision`, NOT NULL)
   - `session_id` (`bigint`, NOT NULL)
   - `pass_key` (`varchar(64)`, NOT NULL) — identifies the pass (e.g., trip/session + direction) for distinct `passCount`
   - `peak_raw_z` (`integer`, NOT NULL)
   - `max_micro_rms_z` (`double precision`, NOT NULL)
   - `rms_z` (`double precision`, NOT NULL)
   - `impact_score` (`double precision`, NOT NULL) — speed-normalized anomaly score
   - `is_saturated` (`boolean`, NOT NULL)
   - **Indexes:** `INDEX (defect_id, impact_time_utc DESC)`, `INDEX (estimated_chainage_m)`.

5. **`train_state_snapshots`** (or single-row `train_states` + optional periodic history)
   - Persists latest computed train state so `GET /api/train` survives API restarts and stays consistent with DB.
   - Columns: `id` (PK, singleton row key `"active"` or `router_id`), `timestamp_utc`, `chainage_m`, `lat`, `lon`, `speed_kmh`, `direction`, `source`, `uncertainty_m`, `clock_offset_s`, `clock_drift_ppm`, `clock_confidence`, `updated_at_utc`.

6. **`users`** & **`refresh_tokens`** (JWT Authentication Bonus)
   - `users`: `id` (`uuid`, PK), `email` (`varchar(256)`, UNIQUE), `display_name` (`varchar(128)`), `password_hash` (`text`), `created_at_utc` (`timestamptz`).
   - `refresh_tokens`: `id` (`uuid`, PK), `user_id` (`uuid`, FK → `users.id` ON DELETE CASCADE), `token_hash` (`varchar(128)`, UNIQUE), `expires_at_utc` (`timestamptz`), `created_at_utc` (`timestamptz`), `revoked_at_utc` (`timestamptz`, NULL), `replaced_by_token_hash` (`varchar(128)`, NULL).
   - Seed a default demo user on startup (configurable via environment variables, never hardcoded in C# code) for easy testing of the login screen.

---

## 3. DbContext Lifecycle & Batched Ingestion Pipeline (Critical Requirement)

This must be cleanly implemented and explicitly explained in `README.md`:

| Execution Context | Lifetime | How `DbContext` Is Obtained | Rationale |
|---|---|---|---|
| **HTTP Requests** (`GET /api/train`, `/api/defects`, `/api/auth/*`) | Per HTTP request (Scoped) | Injected via DI into MediatR handlers (`IAppDbContext`) | Natural unit of work per request; read queries use `.AsNoTracking()` for zero change-tracking overhead. |
| **SignalR Telemetry Hubs** (`/gps-telemetry`, `/feature-telemetry`) | Per hub invocation (Transient) | **Does NOT touch `DbContext` directly.** Validates incoming DTO and enqueues into singleton bounded `Channel<T>` (`IIngestionQueue`). | Prevents blocking the simulator's 10s SignalR invoke timeout under 60x burst loads and avoids 1 DB transaction per record. |
| **Background Workers** (`TelemetryBatchWriterService`, `TelemetryProcessorService`) | Application lifetime (Singleton `BackgroundService`) | Uses `IServiceScopeFactory.CreateAsyncScope()` (or `IDbContextFactory<AppDbContext>`) **per batch / processing cycle** and disposes immediately on completion. | `DbContext` is NOT thread-safe and must never live in a Singleton; per-batch scoping keeps memory bounded and connections pooled cleanly. |

### Ingestion & Processing Flow
```mermaid
sequenceDiagram
    participant Sim as DS Rail Simulator
    participant Hub as SignalR Hubs (/gps & /feature)
    participant Ch as Bounded Channels (GPS / Rail)
    participant Writer as BatchWriter BackgroundService
    participant PG as PostgreSQL
    participant Engine as Processing Engine (Domain)
    participant UIHub as SignalR UI Hub (/hubs/monitoring)
    participant Web as React Web UI

    Sim->>Hub: Invoke("ingest", record)
    Hub->>Hub: Validate DTO (log & drop if malformed)
    Hub->>Ch: Enqueue record (non-blocking)
    Hub-->>Sim: Ack (fast)
    loop Every 250ms or 200 records
        Writer->>Ch: Drain batch
        Writer->>PG: Batch idempotent insert (ON CONFLICT DO NOTHING)
        Writer->>Engine: Feed newly accepted records (in-memory hot state)
        Engine->>PG: Upsert train state & updated defects/measurements (transactional)
        Engine->>UIHub: Push TrainStateUpdated / DefectsUpdated / SystemStatsUpdated
        UIHub-->>Web: Real-time push (zero polling)
    end
```

### Batch Idempotency Detail (PostgreSQL)
Because the simulator resends ~1.5% duplicates and may flush backlogs concurrently, EF Core `AddRange` + `SaveChangesAsync` would throw `23505 unique_violation` if any single row in the batch is a duplicate!
**Best approach:**
- Deduplicate within the in-memory batch first by `(routerId, msgId)`.
- Persist telemetry batches using **parameterized PostgreSQL `INSERT ... ON CONFLICT (router_id, msg_id) DO NOTHING RETURNING id, router_id, msg_id`** (via Npgsql / EF Core raw SQL or `NpgsqlBatch` inside a transaction) — ultra-fast, completely immune to duplicates, returns only genuinely new rows (and their generated IDs) so the processing engine never double-counts a duplicate!
- Use EF Core entities & transactions for `rail_defects`, `defect_measurements`, `train_state_snapshots`, `users`, and `refresh_tokens`.

---

## 4. Real-Time Web UI Push Hub (`/hubs/monitoring`)

Never use `setInterval` / REST polling in React.
- Frontend connects once to `/hubs/monitoring` using `@microsoft/signalr` with automatic reconnect.
- On initial page load (and on reconnect), frontend fetches initial snapshot via REST (`GET /api/line`, `GET /api/train`, `GET /api/defects`), then receives incremental live pushes:
  - `TrainUpdated(TrainStateDto)` — throttled to at most ~4–5 updates/sec (so even at `--hiz 60`, browser rendering stays smooth at 60 FPS!).
  - `DefectsUpdated(IReadOnlyList<DefectSummaryDto>)` — pushed whenever a defect is created or significantly updated (passCount / confidence / chainage changes).
  - `DiagnosticsUpdated(SystemDiagnosticsDto)` — pushed every ~1–2 seconds with clock offset, drift ppm, GPS/RAIL link status, ingestion counts.

---

## 5. Authentication Design (Bonus — Evaluator-Safe)

- Endpoints:
  - `POST /api/auth/register` — create account (FluentValidation: valid email, password strength).
  - `POST /api/auth/login` — returns `{ accessToken, expiresAtUtc, refreshToken, user }`.
  - `POST /api/auth/refresh` — validates refresh token hash in DB, rotates refresh token (revokes old, issues new; detects reuse and revokes token family).
  - `POST /api/auth/logout` — revokes active refresh token.
  - `GET /api/auth/me` — `[Authorize]`, returns authenticated user profile.
- **Evaluator Compatibility:**
  - Automated grading hits `GET /api/train`, `GET /api/defects`, `GET /api/defects/{id}`, and the unmodified simulator connects to `/gps-telemetry` and `/feature-telemetry` without auth headers.
  - Therefore, those endpoints MUST remain accessible by default (`Auth:ProtectReadEndpoints=false` default, configurable to `true` via env var if an operator wants full lockdown).
  - Protected routes (`/api/auth/me`, `/api/auth/logout`, plus optional operator annotation/ack endpoint like `POST /api/defects/{id}/notes` if desired) enforce `[Authorize]` with JWT Bearer validation.
  - Frontend offers a clean Login/Register modal/drawer and persists session (access token in memory + refresh token flow), showing authenticated state clearly in the header while still rendering the live dashboard cleanly out of the box.

---

## 6. Observability & Error Handling

- **Serilog:** Structured logging configured from `appsettings.json` + env vars. Log key events: hub connect/disconnect, malformed payload warnings, batch flush metrics (debug/info), clock sync convergence, tunnel entry/exit, new/confirmed defect detections, unhandled exceptions.
- **Health Checks:**
  - `GET /health/live` — process liveness (always `200 OK` if API is running).
  - `GET /health/ready` — verifies PostgreSQL connection (`AspNetCore.HealthChecks.NpgSql`) and RailLine data loaded.
- **Centralized Error Handling:**
  - ASP.NET Core `IExceptionHandler` pipeline mapping:
    - `FluentValidation.ValidationException` → `400 Bad Request` (`ValidationProblemDetails`, RFC 9457)
    - `NotFoundException` → `404 Not Found` (RFC 9457)
    - `ConflictException` → `409 Conflict` (RFC 9457)
    - `UnauthorizedAccessException` → `401 Unauthorized` (RFC 9457)
    - Unhandled exceptions → `500 Internal Server Error` (RFC 9457, traceId included, stack trace hidden in Production).

---

## 7. Docker Compose Topology

`docker-compose.yml` defines 3 services on a shared bridge network:
1. **`postgres`** (`postgres:19-alpine`)
   - Healthcheck via `pg_isready -h 127.0.0.1`.
   - Named volume mounted at `/var/lib/postgresql` (PostgreSQL 18+/19 versioned `PGDATA=/var/lib/postgresql/19/docker` layout).
   - Credentials from environment variables (with safe dev defaults in `.env` / compose).
2. **`api`** (multi-stage Dockerfile using `mcr.microsoft.com/dotnet/sdk:11.0` → `mcr.microsoft.com/dotnet/aspnet:11.0`)
   - Exposes `5080:8080` so simulator connects directly to `http://localhost:5080`.
   - Applies EF Core migrations automatically on startup (`Database.MigrateAsync()` with retry on startup).
   - Depends on `postgres` (`condition: service_healthy`).
   - Mounts/copies `data/marmaray.json`.
3. **`web`** (multi-stage Dockerfile: `node:26-alpine` Vite build → `nginx:stable-alpine`)
   - Exposes `3000:80` (or `8080:80` — document clearly in README).
   - Nginx serves SPA static assets (`try_files $uri /index.html`) AND reverse-proxies `/api/*` and `/hubs/*` (with WebSocket upgrade headers!) to `http://api:8080`, eliminating CORS issues in Docker!
