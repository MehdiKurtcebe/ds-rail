# CLAUDE.md

Read and follow [`AGENTS.md`](AGENTS.md) as the primary project context and source of truth.

Before starting any task, inspect the relevant specification under `docs/ai/`:
- `docs/ai/01-requirements.md` — Requirements, fixed REST/SignalR contracts, grading rubric, README checklist.
- `docs/ai/02-simulator-and-domain.md` — Wire payloads, Marmaray track/tunnel geometry, field anomalies.
- `docs/ai/03-architecture-and-data.md` — Clean Architecture layers, EF Core / PostgreSQL schema, DbContext lifetimes, batch ingestion, JWT auth, observability, Docker.
- `docs/ai/04-algorithms.md` — Map matching, clock offset/drift estimation, tunnel localization, defect detection & clustering.
- `docs/ai/05-roadmap-and-conventions.md` — Incremental milestones, Git commit discipline, coding & testing standards.
- `docs/ai/06-session-handoff.md` — Live milestone checklist & cross-AI handoff state (read at start, update after each milestone).

Key guardrails to never violate:
- Never modify `ds-rail-simulator/` or `ds-rail-simulator.zip`.
- Never alter required routes or JSON field names on `GET /api/train`, `GET /api/defects`, `GET /api/defects/{id}`, `/gps-telemetry`, or `/feature-telemetry`, and never block them behind mandatory auth.
- Keep `DsRail.Domain` completely dependency-free and unit-testable without DB/network.
- Never share or singleton-scope `DbContext`; always batch telemetry writes and use `.AsNoTracking()` for read queries.
- Never use server `DateTime.UtcNow` for simulation/telemetry event time; always use record timestamps.
- Commit in small, meaningful Git commits.
