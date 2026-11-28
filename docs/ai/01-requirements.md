# 01 — Requirements, Fixed Contracts & Evaluation Rubric

## 1. Project Goal
Build an end-to-end backend + web monitoring system for the **Marmaray B1 line (Halkalı ⇄ Gebze)** that ingests live telemetry from a train simulator (GPS receiver + 1000 Hz 3-axis rail vibration sensor) over SignalR, persists every record reliably, tracks train position (including during GPS blackouts/tunnels), detects fixed rail defects with metre-level precision, and presents real-time state via REST API + Web UI.

---

## 2. Mandatory Functional Requirements

### 2.1 Telemetry Ingestion (SignalR)
- Expose two SignalR hubs matching the simulator contract:
  - `/gps-telemetry`
  - `/feature-telemetry`
- Both hubs expose an `ingest` (or `Ingest`) method accepting a single telemetry record per call.
- Simulator appends `?routerId=<device-id>` to the hub URL.
- Persist **every** received record in PostgreSQL (idempotently, batched — not 1 DB write per message).
- Malformed or incomplete records must be logged and safely rejected/skipped without crashing the server.
- Optional: Server may send `server_message` string notifications back to connected devices.

### 2.2 Train Position Tracking
- Track train position along the Marmaray line:
  - Distance along track from Halkalı (`chainageM`, metres)
  - Latitude & longitude (`lat`, `lon`) projected/snapped to track
  - Speed (`speedKmh`)
  - Travel direction (`"Gebze"` or `"Halkalı"`)
  - Source (`"gps"` or `"estimate"`)
  - Estimated position error / uncertainty (`uncertaintyM`, metres)
- When GPS is unavailable (tunnels or random GPS signal outages), estimate position and continuously report realistic `uncertaintyM`.

### 2.3 Rail Defect Detection
- Detect fixed rail defects from vibration telemetry at **metre-level precision**.
- Distinguish persistent physical rail defects (recurring across passes) from single-occurrence spurious impacts (ballast, foreign objects, rail joints).
- For each detected defect compute:
  - Location (`chainageM`, `lat`, `lon`)
  - Confidence score (`confidence`, `0.0` to `1.0`)
  - Distinct pass count (`passCount`)
  - `firstSeenUtc` and `lastSeenUtc`
  - Supporting measurement history (returned by detail endpoint).

### 2.4 Fixed REST API Contract (Automatically Graded)
> **CRITICAL:** Endpoint paths and JSON property names below are read by automated grading scripts. Do **not** rename fields or change response root shapes. Extra fields and extra endpoints are permitted.

#### `GET /api/train`
Current train state (JSON object):
```json
{
  "timestampUtc": "2026-11-17T09:41:07Z",
  "chainageM": 23104.5,
  "lat": 41.0034871,
  "lon": 28.9771205,
  "speedKmh": 72.4,
  "direction": "Gebze",
  "source": "gps",
  "uncertaintyM": 6.0
}
```
| Field | Required Meaning / Values |
|---|---|
| `timestampUtc` | ISO-8601 UTC timestamp of latest train state (from telemetry clock, NOT server clock) |
| `chainageM` | Distance along track from Halkalı in metres |
| `lat`, `lon` | Track coordinates |
| `speedKmh` | Speed in km/h |
| `direction` | Exact strings: `"Gebze"` or `"Halkalı"` |
| `source` | Exact strings: `"gps"` (direct GPS) or `"estimate"` (estimated during GPS absence) |
| `uncertaintyM` | Estimated position error margin in metres |

*(Edge case: Decide and document behavior when no telemetry has arrived yet — e.g., `404 ProblemDetails` or initial Halkalı waiting state; returning `404` before first telemetry or a clear empty state should be tested carefully. Prefer `404` with RFC 9457 ProblemDetails before any GPS/rail record exists, OR verify what's safest — wait: automated scripts only poll after simulator has run for hours, so once any telemetry arrives, `200 OK` is always returned!)*

#### `GET /api/defects`
List of detected rail defects (JSON array):
```json
[
  {
    "id": "8f2c...",
    "chainageM": 18492.0,
    "lat": 41.0021550,
    "lon": 28.9139021,
    "confidence": 0.92,
    "passCount": 4,
    "firstSeenUtc": "2026-11-17T08:12:44Z",
    "lastSeenUtc": "2026-11-17T12:31:09Z"
  }
]
```
| Field | Required Meaning / Values |
|---|---|
| `id` | Stable unique identifier (UUID string) |
| `chainageM` | Distance along track from Halkalı in metres |
| `lat`, `lon` | Defect coordinates on the track |
| `confidence` | Float in `[0.0, 1.0]` |
| `passCount` | Integer number of distinct train passes observing the defect |
| `firstSeenUtc`, `lastSeenUtc` | ISO-8601 UTC timestamps of first & latest observation |

#### `GET /api/defects/{id}`
Detail of a single defect (free-form JSON shape). Must include defect metadata **and** the list of contributing vibration/impact measurements (timestamp, raw peak Z, max micro RMS Z, RMS Z, speed at impact, estimated chainage, travel direction, clock-corrected impact time, etc.). Return `404 ProblemDetails` if not found.

#### Additional Helpful Endpoints (Non-breaking)
- `GET /api/line` — Marmaray track polyline, 43 stations, 4 tunnels (used by frontend map).
- `GET /api/diagnostics` (or `/api/system/clock`) — Current estimated sensor clock offset (s), drift (ppm), ingestion rates, GPS/RAIL connection status.
- `GET /health` & `GET /health/ready` — Observability health checks.
- `POST /api/auth/register`, `POST /api/auth/login`, `POST /api/auth/refresh`, `POST /api/auth/logout`, `GET /api/auth/me` — JWT authentication endpoints.
- OpenAPI specification (auto-generated via ASP.NET Core OpenAPI / Swagger UI or Scalar).

### 2.5 Web UI Requirements
- Interactive map (Leaflet) showing:
  - Full Marmaray track polyline & tunnel segments
  - All 43 stations
  - Live train position marker + uncertainty halo, visually distinguishing **`gps`** vs **`estimate`**
- Detected defects shown **both** on the map and in a side/bottom list, visually differentiated by **confidence level** (e.g., color/badge tiers: low / medium / high).
- Selecting a defect (from map or list) opens a detail view displaying its metadata and all contributing measurements (with pass history / amplitude / speed / chainage scatter).
- **Real-time updates via server push (SignalR)** — **NO periodic REST polling**.
- Focus on clear, accurate, readable operational information over flashy decoration.

### 2.6 Deployment & Runtime
- Single `docker compose up` launches PostgreSQL, Backend API, and Web UI.
- Simulator connects directly to the exposed backend port (e.g., `http://localhost:5080`).
- Zero manual setup steps required on the evaluator's machine.

---

## 3. Selected Bonus Features (In Scope Now)

1. **Automatic Device Clock Offset & Drift Estimation:**
   - Automatically estimate `clockOffsetS` and `clockDriftPpm` between GPS and RAIL sensor purely from telemetry data, expose current estimate in diagnostics/UI, and use it to correct every impact timestamp.
2. **Observability:**
   - **Serilog** structured logging (console JSON/compact templates + correlation/request logging).
   - **Health Checks** (`/health/live`, `/health/ready` verifying PostgreSQL connectivity and background worker health).
3. **Authentication (JWT Access + Refresh Token):**
   - User registration/login, bcrypt/ASP.NET PasswordHasher password hashing, short-lived JWT access tokens + database-persisted refresh token rotation & revocation.
   - Login UI modal/page in React frontend + authenticated user session management.
   - **Compatibility rule:** Keep `/gps-telemetry`, `/feature-telemetry`, `GET /api/train`, `GET /api/defects`, `GET /api/defects/{id}`, `GET /api/line`, and `/hubs/monitoring` accessible so the automated grading harness and live demo work seamlessly out of the box without manual token provisioning; protect user/account & operator action endpoints (e.g., `/api/auth/me`, `/api/auth/logout`, defect review/notes or system diagnostics management) with `[Authorize]`, and support optional auth toggle via config (`Auth:RequireForReadEndpoints=false` by default for evaluator compatibility, clearly documented in README).
4. **Multi-language UI (TR / EN):**
   - Full Turkish & English localization using `i18next` + `react-i18next` with language switcher persisted in `localStorage`.

### Deferred Bonus Features (Revisit After Core + Above Are Complete)
- Role/permission-based authorization (RBAC)
- Multi-tenancy
- Integration tests with Testcontainers
- GitHub Actions CI pipeline

---

## 4. Mandatory Non-Functional & Engineering Requirements
- **Architecture:** Clean Architecture (or Onion Architecture), separate projects per layer, dependencies pointing strictly inward, business rules testable without DB/network. Unjustified abstractions are penalized.
- **Data Access:** Explicit `DbContext` lifetime management (explained in README for HTTP, SignalR Hub, BackgroundService), batch writes, `.AsNoTracking()` for read queries, DB constraints (unique indexes, FKs) + transactions where needed, EF Core migrations, proper indexes on hot query columns, async + `CancellationToken` everywhere.
- **Error Handling & Logging:** Centralized exception handling returning RFC 9457 Problem Details; resilient against malformed records; log important lifecycle events and errors.
- **Unit Tests:** Mandatory unit tests covering **location calculation** and **defect detection** (xUnit).
- **OpenAPI:** Auto-generated OpenAPI spec documenting REST endpoints.
- **Git History:** Incremental, small, descriptive commits.

---

## 5. Evaluation Rubric

| Criterion | Weight |
|---|---|
| Accuracy: train position & defect detection | **25%** |
| Architecture & layer separation | **20%** |
| Data access & persistence layer | **20%** |
| Resilience to field conditions | **15%** |
| Code quality & tests | **10%** |
| Technology rationale, README & Git history | **10%** |
| *Bonus features* | *Extra points on top* |

---

## 6. Mandatory README.md Checklist (Section 8 of PDF)
Ensure `README.md` explicitly covers every item below before submission:
1. Setup & run instructions (`docker compose up`, connecting the simulator, ports, env vars).
2. Technology choices and rationale for each choice.
3. Architecture and layer responsibilities — **with an architecture diagram** (Mermaid).
4. Design patterns used and the exact problem each solves.
5. Data access decisions — **explicitly explaining how `DbContext` is obtained and managed in HTTP requests, SignalR hubs, and background services**, batch write strategy, indexing, idempotency, and transactions.
6. Assumptions made (e.g., physical sensor offset, clock drift model, auth mode for automated grading).
7. Any incomplete parts (transparently listed if any remain).
