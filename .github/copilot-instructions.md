# GitHub Copilot Instructions — DS Rail Monitoring System

Always read and follow [`AGENTS.md`](../AGENTS.md) and the modular specifications in [`docs/ai/`](../docs/ai/).

## Critical Rules
- **Immutable Simulator:** Never modify `ds-rail-simulator/` or `ds-rail-simulator.zip`.
- **Fixed Contracts:** Preserve exact routes and JSON field names for `GET /api/train`, `GET /api/defects`, `GET /api/defects/{id}`, and SignalR hubs `/gps-telemetry` and `/feature-telemetry` (`ingest` method). Keep these accessible for automated evaluation without requiring JWT auth.
- **Clean Architecture (.NET 11):** `Domain` has zero framework/ORM dependencies; `Application` depends only on `Domain` (+ MediatR, FluentValidation); `Infrastructure` owns EF Core (Npgsql/PostgreSQL), migrations, background workers, JWT, Serilog; `Api` is thin presentation.
- **Data Access:** Never store `DbContext` in a Singleton or share across tasks. Buffer telemetry via `Channel<T>` and write in batches with idempotent deduplication on `(router_id, msg_id)`. Use `.AsNoTracking()` on read-only queries and pass `CancellationToken` everywhere.
- **Simulation Time:** Never use server wall-clock time (`DateTime.UtcNow`) for telemetry physics/ordering — always use payload timestamps (GPS clock as reference, adjusted for sensor clock offset & drift).
- **Frontend:** React + TypeScript (Vite), Leaflet, Tailwind CSS, `i18next` (TR/EN). Push live updates over SignalR/WebSocket — never poll REST endpoints periodically.
- **Errors & Secrets:** Central RFC 9457 ProblemDetails error handling; never crash on malformed telemetry; no hardcoded secrets.
