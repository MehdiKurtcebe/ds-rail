# 05 — Incremental Roadmap, Git Discipline & Coding Conventions

## 1. Git Commit Strategy (Explicitly Graded!)

The specification explicitly states:
> *"Geliştirme süreci Git üzerinde, küçük ve açıklayıcı commit'lerle ilerlemelidir. Tek seferde atılmış büyük bir commit kabul edilmez."*

### Rules
- Initialize Git early before writing application code.
- Exclude local assignment archives/docs from Git in `.gitignore` (keep `ds-rail-simulator/` tracked in Git untouched — do NOT gitignore it):
  - `*.pdf`
  - `ds-rail-simulator.zip`
  - standard `.NET`, `Node`, `Docker`, IDE artifacts (`bin/`, `obj/`, `node_modules/`, `dist/`, `.env`).
- Use **Conventional Commits** (`feat(...)`, `fix(...)`, `test(...)`, `docs(...)`, `chore(...)`, `refactor(...)`).
- Make **1 focused commit per logical milestone/sub-feature** (~12–20 clean, reviewable commits across the project).

---

## 2. Step-by-Step Implementation Roadmap

| # | Milestone | Key Deliverables | Suggested Commit(s) |
|---|---|---|---|
| **M0** | Repo & Solution Skeleton | `.gitignore`, `.env.example`, `DsRail.slnx` / `.sln`, 5 `.NET 11` projects (`Domain`, `Application`, `Infrastructure`, `Api`, `Domain.Tests`), copy `data/marmaray.json` | `chore: initialize repository and .NET 11 Clean Architecture solution` |
| **M1** | Domain Geo & Entities | `RailLine` loader, Haversine, `PositionAt`, `Project` (map matching), core domain entities & value objects, unit tests | `feat(domain): add Marmaray rail line geometry and map matching`<br>`test(domain): add unit tests for track geometry and map matching` |
| **M2** | Domain Algorithms — Localization & Clock Sync | GPS outlier filter + 1D tracker, `ClockSyncEstimator` (speed–RMS correlation + drift regression), `TrainTracker` (live + tunnel `session_id` anchoring + uncertainty), unit tests | `feat(domain): implement GPS filtering, clock sync, and tunnel estimation`<br>`test(domain): add unit tests for clock sync and outage localization` |
| **M3** | Domain Algorithms — Defect Detection & Clustering | Speed-normalized impact detector, sensor `-47.5m` localization, retroactive tunnel trajectory smoothing, spatial clustering, `passCount` & `confidence`, unit tests | `feat(domain): implement rail defect detection, clustering, and scoring`<br>`test(domain): add unit tests for defect detection and spurious filtering` |
| **M4** | Application Layer (CQRS + Validation) | MediatR commands/queries, DTOs matching exact REST contracts, `FluentValidation` validators & pipeline behavior, interfaces (`IAppDbContext`, `IIngestionQueue`, etc.) | `feat(application): add CQRS handlers, DTOs, and FluentValidation rules` |
| **M5** | Infrastructure — EF Core & PostgreSQL | `AppDbContext`, entity configs, unique/query indexes, initial EF Core migration, batch idempotent telemetry writer (`Channel<T>` + `BackgroundService`) | `feat(infra): configure EF Core PostgreSQL schema and initial migration`<br>`feat(infra): add Channel-based idempotent batch telemetry writer` |
| **M6** | Infrastructure — Processing Engine & Auth | Live telemetry processing service tying Domain algorithms to DB & real-time notifier; JWT access/refresh token auth + password hashing | `feat(infra): implement real-time telemetry processing and defect persistence`<br>`feat(auth): add JWT access and refresh token authentication` |
| **M7** | API Layer — Hubs, REST, OpenAPI & Observability | `/gps-telemetry` & `/feature-telemetry` SignalR hubs, `/hubs/monitoring` UI push hub, `/api/train`, `/api/defects`, `/api/defects/{id}`, `/api/line`, `/api/auth/*`, RFC 9457 ProblemDetails, Serilog, `/health/*`, OpenAPI | `feat(api): add SignalR telemetry hubs and real-time UI push hub`<br>`feat(api): expose REST endpoints, OpenAPI, ProblemDetails, and Serilog` |
| **M8** | Frontend (React + TS + Leaflet + Tailwind + i18n) | Vite + TS + Tailwind setup, TR/EN `i18next`, SignalR client hook (zero polling), Leaflet Marmaray map (track, tunnels, 43 stations, GPS vs estimate train marker, confidence-colored defects), defect list & detail drawer with measurements, Login/Register UI, clock/system status bar | `feat(web): scaffold React TypeScript app with Tailwind and TR/EN i18n`<br>`feat(web): build live Marmaray map, defect dashboard, and SignalR client`<br>`feat(web): add defect detail measurement view and JWT login UI` |
| **M9** | Docker Compose & End-to-End Verification | Multi-stage Dockerfiles (`api`, `web` + nginx proxy), `docker-compose.yml`, verify `docker compose up` + run original simulator at `--hiz 10` & `--hiz 30` across multiple round-trips, check accuracy (including tunnel defects!) | `chore(docker): add Dockerfiles and docker-compose full-stack setup`<br>`fix(...): tune algorithms based on multi-pass simulator verification` |
| **M10** | Documentation & Final Polish | Comprehensive `README.md` (with Mermaid architecture diagram, technology rationales, design patterns, DbContext lifecycle explanation, assumptions) | `docs: write comprehensive README with architecture and data access guide` |

*(Optional M11 after user review: RBAC, Multi-tenancy, Testcontainers integration tests, GitHub Actions CI.)*

---

## 3. Coding Conventions

### Dependency & Package Management
- **Never guess versions from training data:** Whenever adding or upgrading any NuGet, npm, or Docker dependency, query the official package registry (`npm view <pkg> version`, `npm outdated`, `dotnet package search`, etc.) and install the **latest compatible stable version** (avoid prerelease tags unless explicitly required).
- When upgrading major versions or adopting new library APIs, verify breaking changes against current official documentation (e.g., via Context7 MCP).

### Backend (.NET 11 / C#)
- Enable `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` across all projects.
- Prefer `sealed` classes and `record` types for DTOs and value objects.
- Always accept and propagate `CancellationToken cancellationToken` on every `async` method.
- Never block async code (`.Result`, `.Wait()`).
- Always use `CultureInfo.InvariantCulture` when parsing/formatting coordinates, numbers, or ISO-8601 timestamps.
- Always parse/store timestamps as UTC (`DateTimeOffset` or `DateTime` with `DateTimeKind.Utc`).
- Use structured logging (`_logger.LogInformation("Flushed {Count} GPS records in {ElapsedMs}ms", ...)`), never string interpolation in log messages.

### Frontend (React / TypeScript)
- Strict TypeScript (`"strict": true`), zero `any`.
- Keep SignalR connection lifecycle cleanly inside a dedicated hook/context with automatic reconnect + initial REST hydration on connect/reconnect.
- Put ALL visible UI labels/messages in `web/src/i18n/tr.json` and `web/src/i18n/en.json` (no hardcoded Turkish/English text in components).
- Keep map rendering snappy under 60x simulator acceleration (throttle high-frequency state updates cleanly).

---

## 4. Verification Checklist Before Marking Any Milestone Done

1. **Build & Unit Tests:**
   ```bash
   dotnet build
   dotnet test
   ```
2. **Frontend Typecheck & Production Build:**
   ```bash
   cd web && npm run build
   ```
3. **Full Stack Docker Test:**
   ```bash
   docker compose up --build
   ```
4. **Live Simulator End-to-End Test (original unmodified simulator):**
   ```bash
   dotnet run --project ds-rail-simulator/src/DsRailSim -- http://localhost:5080 --hiz 20
   ```
   Verify during run:
   - Zero `Rejected` messages in simulator status output.
   - `GET /api/train` returns exact JSON schema, transitions cleanly between `"gps"` and `"estimate"` inside tunnels/outages, and updates `uncertaintyM` realistically.
   - Clock offset & drift converge within the first 2–3 stations.
   - After ≥ 2 passes (1 full round-trip), `GET /api/defects` detects defects accurately (including inside the 12.4 km Bosphorus tunnel!) with zero/minimal spurious false positives.
   - `GET /api/defects/{id}` returns contributing measurements.
   - Web UI updates live via SignalR with zero polling requests in Network tab, displays TR/EN toggle cleanly, and JWT login/refresh/logout works.
