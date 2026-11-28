# 06 — Progress & Cross-AI Session Handoff

> **For every AI assistant:** Read this file at the start of a session (alongside `git log -n 5` and `git status`) and update it whenever you complete a milestone or change a technical decision. This keeps Antigravity, Claude Code, Codex, Cursor, and Copilot completely in sync.

---

## Current Status
- **Active Phase:** **M1 completed** — Pure `DsRail.Domain` geometry (`RailLine` loader, Haversine, `PositionAt`, ENU orthogonal map matching `Project` with hinted fallback, station/tunnel queries), core entities, enums, and value objects implemented; all 5 projects build (`0 warnings, 0 errors`) and all **15/15** xUnit tests pass.
- **Git Repository:** Active on `main`.
- **Next Action:** Start **M2** — Domain GPS outlier filter, `ClockSyncEstimator` (offset + drift), `TrainTracker` (live + 12.4 km tunnel `session_id` anchoring + uncertainty), and unit tests.

---

## Milestone Checklist

- [x] **M0** — Git init, `.gitignore`, `.env.example`, `.NET 11` Clean Architecture solution (`Domain`, `Application`, `Infrastructure`, `Api`, `Domain.Tests`), `data/marmaray.json`
- [x] **M1** — Domain: `RailLine` geometry, map matching, entities & unit tests
- [ ] **M2** — Domain: GPS outlier filter, `ClockSyncEstimator` (offset + drift), `TrainTracker` (live + 12.4 km tunnel `session_id` anchoring + uncertainty) & unit tests
- [ ] **M3** — Domain: Speed-normalized impact detector, `-47.5 m` sensor localization, retroactive tunnel smoothing, spatial clustering, `passCount` & `confidence` & unit tests
- [ ] **M4** — Application: MediatR CQRS commands/queries, exact REST DTOs, FluentValidation, persistence/notifier/auth interfaces
- [ ] **M5** — Infrastructure: EF Core + PostgreSQL schema, unique/query indexes, migrations, `Channel<T>` idempotent batch telemetry writer
- [ ] **M6** — Infrastructure: Real-time processing engine + JWT access/refresh token auth
- [ ] **M7** — API: `/gps-telemetry` & `/feature-telemetry` hubs, `/hubs/monitoring` push hub, REST endpoints, OpenAPI, RFC 9457 ProblemDetails, Serilog, `/health/*`
- [ ] **M8** — Frontend: React + TS + Vite + Leaflet + Tailwind + `i18next` (TR/EN), SignalR live updates (no polling), defect map/list/detail, Login/Register UI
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
