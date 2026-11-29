# 06 — Progress & Cross-AI Session Handoff

> **For every AI assistant:** Read this file at the start of a session (alongside `git log -n 5` and `git status`) and update it whenever you complete a milestone or change a technical decision. This keeps Antigravity, Claude Code, Codex, Cursor, and Copilot completely in sync.

---

## Current Status
- **Active Phase:** **M8 completed** — React 19 + TypeScript + Vite 6 + Leaflet (`react-leaflet 5`) + Tailwind CSS v4 + `i18next` (TR/EN) frontend in `web/` is complete! Connects exclusively over SignalR (`/hubs/monitoring`, zero REST polling), renders the full Marmaray B1 track, dashed tunnel sections, 43 stations, live train marker (`gps` vs `estimate`) with uncertainty radius halo, confidence-colored defect markers, sortable/filterable defect list, defect detail panel with contributing measurements, live clock-sync & ingestion diagnostics strip, and JWT login/register/refresh modal (`tsc -b && vite build` clean).
- **Git Repository:** Active on `main`.
- **Next Action:** Start **M9** — Multi-stage Dockerfiles (`src/DsRail.Api/Dockerfile`, `web/Dockerfile` + `web/nginx.conf`), `docker-compose.yml` (`postgres`, `api`, `web`), and full live end-to-end verification with the untouched `ds-rail-simulator` (`--hiz 10` / `--hiz 20`).

---

## Milestone Checklist

- [x] **M0** — Git init, `.gitignore`, `.env.example`, `.NET 11` Clean Architecture solution (`Domain`, `Application`, `Infrastructure`, `Api`, `Domain.Tests`), `data/marmaray.json`
- [x] **M1** — Domain: `RailLine` geometry, map matching, entities & unit tests
- [x] **M2** — Domain: GPS outlier filter, `ClockSyncEstimator` (offset + drift), `TrainTracker` (live + 12.4 km tunnel `session_id` anchoring + uncertainty) & unit tests
- [x] **M3** — Domain: Speed-normalized impact detector, `-47.5 m` sensor localization, retroactive tunnel smoothing, spatial clustering, `passCount` & `confidence` & unit tests
- [x] **M4** — Application: MediatR CQRS commands/queries, exact REST DTOs, FluentValidation, persistence/notifier/auth interfaces
- [x] **M5** — Infrastructure: EF Core + PostgreSQL schema, unique/query indexes, migrations, `Channel<T>` idempotent batch telemetry writer
- [x] **M6** — Infrastructure: Real-time processing engine + JWT access/refresh token auth
- [x] **M7** — API: `/gps-telemetry` & `/feature-telemetry` hubs, `/hubs/monitoring` push hub, REST endpoints, OpenAPI, RFC 9457 ProblemDetails, Serilog, `/health/*`
- [x] **M8** — Frontend: React + TS + Vite + Leaflet + Tailwind + `i18next` (TR/EN), SignalR live updates (no polling), defect map/list/detail, Login/Register UI
- [ ] **M9** — Docker Compose (`postgres`, `api`, `web` + nginx proxy) & live simulator end-to-end verification (`--hiz 10` / `--hiz 20`)
- [ ] **M10** — Comprehensive `README.md` (with Mermaid architecture diagram, technology rationales, design patterns, DbContext lifecycle explanation)

### Deferred Bonus Scope (Decide After M10)
- [ ] Role/permission-based authorization (RBAC)
- [ ] Multi-tenancy
- [ ] Integration tests (Testcontainers + PostgreSQL)
- [ ] CI pipeline (GitHub Actions)

---

## Locked Architectural Decisions
1. **Stack:** .NET 11, ASP.NET Core Web API, SignalR, PostgreSQL, EF Core (Npgsql), MediatR, FluentValidation, Serilog, Health Checks, xUnit, React + TypeScript (Vite) + Leaflet + Tailwind CSS + `i18next` (TR/EN).
2. **Evaluator-Safe Auth:** JWT access + refresh token authentication is implemented and wired in UI/API, while automated grading endpoints (`GET /api/train`, `GET /api/defects`, `GET /api/defects/{id}`) and simulator SignalR hubs (`/gps-telemetry`, `/feature-telemetry`) remain open by default (`Auth:ProtectReadEndpoints=false`).
3. **Simulator Immutability:** `ds-rail-simulator/` is tracked untouched in Git (never modify its files); `ds-rail-simulator.zip` and `*.pdf` are excluded via `.gitignore`. `data/marmaray.json` will be copied into app `/data` for runtime consumption.
4. **Tunnel Localization Insight:** Marmaray's 12.4 km Bosphorus tunnel (`19,865.1 m .. 32,262.9 m`) contains 3 underground stations (`Yenikapı`, `Sirkeci`, `Üsküdar`). Because `rail_record.session_id` increments on every station departure (and NOT on red-signal holds), station anchoring + normalized RMS speed integration achieves high-accuracy localization for the tunnel defects as well.

---

## Session Log
- **2026-11-27:** Created universal cross-tool AI context (`AGENTS.md`, `CLAUDE.md`, `.cursor/rules/project.mdc`, `.github/copilot-instructions.md`) and modular specifications (`docs/ai/01..06`).
- **2026-11-28:** Completed **M0** — initialized Git repo (`main`), added `.gitignore`, `.env.example`, `global.json`, copied `data/marmaray.json`, created `DsRail.slnx` with `DsRail.Domain`, `DsRail.Application`, `DsRail.Infrastructure`, `DsRail.Api`, and `DsRail.Domain.Tests` (with `ArchitectureGuardTests`), verified full solution build and xUnit test pass.
- **2026-11-28:** Completed **M1** — implemented `RailLine` (Marmaray JSON loader, Haversine, `PositionAt`, ENU map matching `Project`, station/tunnel lookup), core domain entities (`GpsTelemetryRecord`, `RailTelemetryRecord`, `RailDefect`, `DefectMeasurement`, `TrainStateSnapshot`, `User`, `RefreshToken`), value objects (`ClockSyncEstimate`, `TrainState`), and enums (`TravelDirection`, `PositionSource`), plus 14 new xUnit tests (15/15 passing).
- **2026-11-28:** Completed **M2** — implemented `GpsFixProcessor` (perpendicular & kinematic outlier rejection, 3-fix consensus recovery, 1D Kalman filter, out-of-order backlog backfill, zero-phase 6-point Savitzky-Golay GPS speed), `ClockSyncEstimator` (Hann-windowed cross-covariance coarse-to-fine lag search with 5-point binomial RMS smoothing, Theil-Sen drift regression, online RMS-to-speed calibration), and `TrainTracker` (live GPS + 12.4 km tunnel dead-reckoning with `session_id` station anchoring & red-signal hold handling), plus 9 new xUnit tests (24/24 passing).
- **2026-11-28:** Completed **M3** — implemented `ImpactDetector` (speed-normalized micro-RMS ratio, excess peak counts, cross-axis millisecond coincidence, ADC saturation), `TrajectoryResolver` (direct GPS interpolation + retroactive anchor-to-anchor normalized RMS speed integration across tunnels using `session_id` station anchors + `-47.5 m` Halkalı-side sensor offset), `DefectClusterer` (adaptive spatial clustering, stable UUID preservation, same-pass deduplication, direction-balanced inverse-variance centroids, calibrated confidence, bidirectional clock residual), and `TelemetryProcessingEngine`, plus 5 new unit/simulation tests (29/29 passing).
- **2026-11-28:** Completed **M4** — implemented `DsRail.Application` with `MediatR 12.5.0` & `FluentValidation 11.11.0`, exact fixed REST & SignalR contract DTOs, narrow persistence/queue/realtime/auth ports, CQRS monitoring queries (`GetTrainState`, `GetDefects`, `GetDefectDetail`, `GetRailLine`, `GetSystemDiagnostics`), JWT auth commands/queries with refresh token rotation & reuse detection, `ValidationBehavior`, and telemetry ingestion validators.
- **2026-11-28:** Completed **M5** — implemented `AppDbContext` (`Npgsql.EntityFrameworkCore.PostgreSQL 11.0.0`), snake_case entity configurations with unique `(router_id, msg_id)` constraints, FKs, and partial impact-candidate index, generated `InitialCreate` EF Core migration, added `AsNoTracking()` `MonitoringReadStore`, bounded `Channel<T>` `TelemetryIngestionQueue`, and `TelemetryBatchWriterService` using per-batch scoped `DbContext` + transactional `NpgsqlBatch` `ON CONFLICT DO NOTHING RETURNING id`.
- **2026-11-28:** Completed **M6** — implemented `LiveTelemetryProcessor` (serialized domain engine updates, execution-strategy-safe transactional DB sync for `train_state_snapshots`/`rail_defects`/`defect_measurements` with cascade-safe relocalization, throttled `IMonitoringNotifier` pushes, restart replay bootstrap), `DatabaseInitializerService` (auto-migrations with retry + optional demo user seeder), and JWT auth infrastructure (`Pbkdf2PasswordHasher`, `JwtTokenService`, `UserAuthStore`).
- **2026-11-28:** Completed **M7** — implemented `DsRail.Api` (`GpsTelemetryHub` at `/gps-telemetry`, `FeatureTelemetryHub` at `/feature-telemetry`, `MonitoringHub` & `SignalRMonitoringNotifier` at `/hubs/monitoring`, `MonitoringEndpoints`, `AuthEndpoints`, RFC 9457 `GlobalExceptionHandler`, `DatabaseAndLineHealthCheck` at `/health/ready`, Serilog structured logging, JWT Bearer auth, and auto-generated OpenAPI at `/openapi/v1.json`).
- **2026-11-29:** Completed **M8** — implemented React 19 + TypeScript + Vite 6 + Leaflet (`react-leaflet 5`) + Tailwind CSS v4 + `i18next` (TR/EN) frontend in `web/` with SignalR real-time push stream (`useMonitoringStream`, zero REST polling), interactive Marmaray map (`MarmarayMap` with track, dashed tunnels, 43 stations, `gps`/`estimate` train marker + uncertainty halo, confidence-colored defect markers, Follow Train / Fit Full Line), live telemetry & clock-sync strip (`TelemetryStrip`), defect list (`DefectListPanel`), defect measurement detail panel (`DefectDetailPanel`), and JWT auth context/modal (`useAuth`, `AuthModal`); verified clean `tsc -b && vite build`.
