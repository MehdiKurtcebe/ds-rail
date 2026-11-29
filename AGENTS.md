# AGENTS.md — DS Rail Monitoring System

This repository implements the **DS Rail Monitoring System** ("Ray İzleme Sistemi"): an end-to-end telemetry ingestion, train localization, rail defect detection, and real-time visualization platform for the Istanbul Marmaray B1 line (**Halkalı ⇄ Gebze**, 75.65 km, 43 stations, 4 tunnels).

> **Single Source of Truth:** This file is the universal entry point for all AI coding assistants (Antigravity, Claude Code, Codex, Cursor, GitHub Copilot, Gemini CLI, etc.). Detailed specifications live in `docs/ai/` — read the relevant module before modifying any subsystem.

---

## 1. Non-Negotiable Constraints

1. **Simulator is immutable:** Never modify anything inside `ds-rail-simulator/` or `ds-rail-simulator.zip`. Evaluation runs against the original simulator binary for several hours.
2. **Fixed SignalR ingestion contract:**
   - Hubs: `/gps-telemetry` and `/feature-telemetry` (simulator connects with `?routerId=<id>`).
   - Method: `ingest` (or `Ingest`; SignalR method matching is case-insensitive), accepting one telemetry record per invocation.
   - Throwing `HubException` causes the simulator to permanently reject/drop the message; transient transport/timeout errors cause retry.
3. **Fixed REST API contract (graded automatically — NEVER rename fields or routes):**
   - `GET /api/train` — exact fields: `timestampUtc`, `chainageM`, `lat`, `lon`, `speedKmh`, `direction` (`"Gebze"` | `"Halkalı"`), `source` (`"gps"` | `"estimate"`), `uncertaintyM`.
   - `GET /api/defects` — exact fields per item: `id`, `chainageM`, `lat`, `lon`, `confidence` (`0..1`), `passCount`, `firstSeenUtc`, `lastSeenUtc`.
   - `GET /api/defects/{id}` — defect detail including its contributing measurements (free-form shape).
   - Extra endpoints and extra fields are allowed, **never** break or require auth on the three automated grading endpoints or the two simulator SignalR hubs.
4. **No polling in the frontend:** Live train position and defect updates must be pushed from server to web UI over SignalR/WebSocket.
5. **Single-command startup:** The entire system (PostgreSQL + Backend API + Frontend Web UI) must start cleanly via `docker compose up` with zero extra host setup.
6. **Simulation time != wall-clock time:** Simulator supports `--hiz 1..60` time acceleration. **Never** use `DateTime.UtcNow` for telemetry event ordering, speed calculation, outage windows, or defect localization — always use record timestamps (GPS clock as reference).
7. **Secrets & configuration:** No hardcoded passwords, JWT signing keys, or connection strings in source code. Manage via configuration files + environment variables (`.env.example` provided).
8. **Git commit hygiene:** Progress via small, focused, descriptive commits. Never squash everything into one giant commit (Git history is explicitly graded).

---

## 2. Technology Stack & Scope

| Layer | Technology |
|---|---|
| **Backend** | .NET 11 (`net11.0`), ASP.NET Core Web API, SignalR, OpenAPI |
| **Database & ORM** | PostgreSQL + Entity Framework Core (`Npgsql.EntityFrameworkCore.PostgreSQL`), EF Core Migrations |
| **Application Layer** | MediatR (CQRS: Commands & Queries), FluentValidation |
| **Observability** | Serilog (structured logging) + ASP.NET Core Health Checks (`/health`, `/health/ready`) |
| **Authentication** | JWT Bearer (Access + Refresh Token rotation) for user login & protected user/admin endpoints |
| **Frontend** | React + TypeScript (Vite), Leaflet (`react-leaflet`), Tailwind CSS, `i18next` (TR / EN) |
| **Testing** | xUnit (pure Domain unit tests first; optional Testcontainers integration tests later) |
| **Orchestration** | Docker & Docker Compose (`docker compose up`) |

### Active Bonus Features (Included in Core Plan)
- **Automatic device clock offset & drift estimation** (critical for metre-level accuracy too)
- **Observability** (Serilog structured logging + health check endpoints)
- **Authentication** (Login with JWT access + refresh tokens, keeping evaluator endpoints & simulator hubs compatible)
- **Multi-language UI** (Turkish `tr` & English `en`)

### Deferred Bonus Features (Evaluate After Core + Above Are Complete)
- Role/permission-based authorization (RBAC)
- Multi-tenancy
- Integration tests with Testcontainers
- CI pipeline (GitHub Actions)

---

## 3. Planned Solution & Directory Structure

```text
/
├── AGENTS.md                         # Universal AI context (this file)
├── CLAUDE.md                         # Thin pointer for Claude Code
├── .cursor/rules/project.mdc         # Thin pointer for Cursor
├── .github/copilot-instructions.md   # Thin pointer for GitHub Copilot
├── docs/ai/                          # Modular engineering specs (source of truth)
│   ├── 01-requirements.md
│   ├── 02-simulator-and-domain.md
│   ├── 03-architecture-and-data.md
│   ├── 04-algorithms.md
│   └── 05-roadmap-and-conventions.md
├── docker-compose.yml                # Starts postgres, api, web
├── .env.example                      # Required environment variables template
├── README.md                         # Comprehensive submission documentation
├── data/
│   └── marmaray.json                 # Copied untouched from simulator for app consumption
├── src/
│   ├── DsRail.Domain/                # Entities, value objects, rail line geo, pure algorithms (ZERO external deps)
│   ├── DsRail.Application/           # MediatR commands/queries, DTOs, interfaces, FluentValidation (deps: Domain only)
│   ├── DsRail.Infrastructure/        # EF Core DbContext, migrations, batch writer, background workers, JWT, Serilog
│   └── DsRail.Api/                   # REST endpoints, SignalR hubs, ProblemDetails middleware, OpenAPI, DI wiring
├── tests/
│   └── DsRail.Domain.Tests/          # xUnit unit tests (location, clock sync, defect detection, clustering — no DB/net)
└── web/                              # React + TypeScript + Vite + Leaflet + Tailwind + i18next (TR/EN)
```

> Keep `ds-rail-simulator.zip` and `*.pdf` out of Git via `.gitignore`. Keep `ds-rail-simulator/` tracked in Git untouched (never modify its files).

---

## 4. Architecture & Data Access Rules (40% of Grade)

1. **Strict Clean Architecture dependency direction:**
   - `Domain` → **no dependencies** on EF Core, ASP.NET Core, SignalR, or any other project.
   - `Application` → depends **only** on `Domain` (+ MediatR, FluentValidation).
   - `Infrastructure` → implements `Application` interfaces; owns EF Core, PostgreSQL, background workers, JWT token service.
   - `Api` → thin presentation layer: endpoints, SignalR hubs, middleware, DI composition.
2. **No unjustified abstractions:** Do not wrap EF Core `DbContext` in generic `IRepository<T>` layers that add indirection without value. Define purpose-built interfaces in `Application` (e.g., `IAppDbContext` or narrow read/write ports) and explain every pattern in `README.md`.
3. **DbContext lifetime discipline (CRITICAL — must be explained in README):**
   - **Never** hold `DbContext` in a Singleton or share it across concurrent tasks.
   - **HTTP requests:** Standard DI Scoped `DbContext` per request.
   - **SignalR Hubs:** Do **not** persist per-message synchronously in the hub; validate and enqueue into a bounded `System.Threading.Channels.Channel<T>` (fast ack, non-blocking). If a hub ever needs DB access directly, use a short-lived scope (`IServiceScopeFactory` or `IDbContextFactory<T>`).
   - **Background workers (batch writer & processor):** Singleton `BackgroundService` creates an explicit scope via `IServiceScopeFactory` (or `IDbContextFactory<AppDbContext>`) per batch/unit of work and disposes it immediately after `SaveChangesAsync`.
4. **Batch writes & idempotency:**
   - Never execute a DB round-trip per telemetry record. Buffer incoming records in memory (`Channel<T>`) and flush in batches (e.g., every ~250–500 ms or ~100–250 records).
   - Deduplicate duplicates (`(router_id, msg_id)` unique index + `ON CONFLICT DO NOTHING` / conflict-safe insert).
5. **Read-only queries:** Always use `.AsNoTracking()` (and projections) for read queries.
6. **Async & cancellation:** Every DB and network operation must be `async` and propagate `CancellationToken`.
7. **Centralized error handling:** Use `IExceptionHandler` + RFC 9457 `ProblemDetails` (`AddProblemDetails()`). Malformed/incomplete telemetry messages must be logged and safely skipped without crashing the server or killing the hub.

---

## 5. Deep Context Map (`docs/ai/`)

Read the relevant document before working on a task:
- [`docs/ai/01-requirements.md`](docs/ai/01-requirements.md) — Mandatory specs, fixed API schemas, UI checklist, bonus features, evaluation weights, README checklist.
- [`docs/ai/02-simulator-and-domain.md`](docs/ai/02-simulator-and-domain.md) — Exact SignalR JSON payloads, `marmaray.json` structure, and all real-world field anomalies (clock offset/drift, 47.5 m offset, 12.4 km tunnel, GPS outliers, backlog shuffling, duplicates, spurious hits).
- [`docs/ai/03-architecture-and-data.md`](docs/ai/03-architecture-and-data.md) — Clean Architecture structure, PostgreSQL schema & indexes, DbContext lifetimes, batch ingestion pipeline, SignalR UI hub, JWT auth compatibility, observability, Docker setup.
- [`docs/ai/04-algorithms.md`](docs/ai/04-algorithms.md) — Mathematical & engineering design for map matching, clock offset/drift estimation, tunnel dead-reckoning & retroactive smoothing, impact detection, clustering, and confidence scoring.
- [`docs/ai/05-roadmap-and-conventions.md`](docs/ai/05-roadmap-and-conventions.md) — Milestone plan, Git commit discipline, coding conventions, and verification workflow.
- [`docs/ai/06-session-handoff.md`](docs/ai/06-session-handoff.md) — Live milestone checklist, locked decisions, and cross-AI session handoff log (read & update at each milestone).

---

## 6. AI Working Protocol

1. **Before coding:** Read `docs/ai/06-session-handoff.md`, the relevant `docs/ai/01..05` file(s), and check `git status` / `git log -n 5` to understand current progress.
2. **Never guess dependency versions:** Do **not** rely on training data when adding or upgrading packages (NuGet, npm, Docker images, etc.). Always query the official package manager/registry (`npm view` / `npm outdated`, `dotnet package search` / NuGet, official container registries) and choose the **latest compatible stable version**. Consult up-to-date documentation (e.g., via Context7 MCP when available) for migration or API changes.
3. **Keep algorithms principled:** Solve the physical/statistical telemetry problem generically — never hardcode simulator seeds or magic cheat heuristics.
4. **Verify every milestone:** Run `dotnet build`, `dotnet test`, frontend `npm run build`, and live end-to-end validation with `ds-rail-simulator` (e.g. `--hiz 10` or `--hiz 30`) and `docker compose up`.
5. **Maintain context:** Update `docs/ai/06-session-handoff.md` after finishing each milestone; if you change a schema, API shape, port, or architectural decision, update the corresponding `docs/ai/*.md` file and `README.md`.
6. **Commit incrementally:** Stage and commit cohesive, well-scoped changes with clear messages (Conventional Commits style: `feat(domain): ...`, `feat(api): ...`, `test(domain): ...`).
