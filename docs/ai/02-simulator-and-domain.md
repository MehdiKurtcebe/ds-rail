# 02 — Simulator Contracts, Marmaray Line & Field Conditions

> **Engineering Principle:** This document summarizes both the documented wire protocol (`ds-rail-simulator/README.md`) and the real-world physical/network field conditions simulated by `ds-rail-simulator`. Always design **general, physically principled algorithms** — never cheat or overfit to simulator internals/seeds.

---

## 1. Simulator Execution & Protocol

- **Runtime:** `.NET 11` console app (`ds-rail-simulator/src/DsRailSim`).
- **Command:**
  ```bash
  dotnet run --project ds-rail-simulator/src/DsRailSim -- http://localhost:5080 --hiz 10
  ```
- **Speed multiplier (`--hiz`):** `1` (real time; ~2h Halkalı→Gebze) up to `60` (60x faster; ~120+ records/sec combined).
- **Timestamps under acceleration:** Payload `ts` advances at `speed` × real time and quickly moves ahead of server `DateTime.UtcNow`. **Always use payload timestamps, never server wall-clock time.**
- **SignalR Hubs:**
  - GPS: `<host>/gps-telemetry?routerId=<routerId>` (e.g. `MR-GPS-512`)
  - Rail Vibration: `<host>/feature-telemetry?routerId=<routerId>` (e.g. `MR-RTR-207`)
- **Hub method:** `ingest` (1 message object per `InvokeAsync`, 10-second client timeout).
  - Return normally → simulator marks message delivered.
  - Throw `HubException` → simulator counts message as **rejected** and will **NOT** resend.
  - Network error / timeout / non-HubException failure → simulator re-queues message at front of backlog and retries.

---

## 2. Exact Wire Message Schemas

### 2.1 GPS Telemetry (`GpsIngestMessage`)
Sent every **1 second** while GPS has a fix (not in tunnel and not in signal outage).
```json
{
  "routerId": "MR-GPS-512",
  "msgId": 1834,
  "payload": {
    "ts": "2026-11-17T09:41:07Z",
    "lat": 41.0034871,
    "lon": 28.9771205,
    "route": "Marmaray: Halkalı - Gebze"
  }
}
```
- `routerId`: GPS device identifier (`MR-GPS-XXX`).
- `msgId`: Monotonically increasing sequence per device (`1, 2, 3, ...`). Combined `(routerId, msgId)` uniquely identifies a GPS record.
- `payload.ts`: UTC ISO-8601 (`yyyy-MM-ddTHH:mm:ssZ`). **GPS clock = authoritative reference clock.**
- `payload.lat`, `payload.lon`: Rounded to 7 decimal places.
- `payload.route`: Either `"Marmaray: Halkalı - Gebze"` (direction `"Gebze"`, `+1`) or `"Marmaray: Gebze - Halkalı"` (direction `"Halkalı"`, `-1`).

### 2.2 Rail Vibration Telemetry (`FeatureIngestMessage`)
1000 Hz 3-axis accelerometer summarized into 1-second windows. Sent every **1 second** when moving (or if an impact occurred), and every **10 seconds** when stationary.
```json
{
  "routerId": "MR-RTR-207",
  "unitId": "2f6c0b8e-...",
  "msgId": 912,
  "payload": {
    "uuid": "2f6c0b8e-...",
    "mid": 912,
    "can_id": 3,
    "ts": "2026-11-17T09:41:05.412Z",
    "source_row_id": 912,
    "record_type": "rail",
    "rail_record": {
      "session_id": 4127,
      "sequence": 38,
      "first_sample_index": 18734000,
      "rms_x": 0.05121,
      "rms_y": 0.06873,
      "rms_z": 0.08544,
      "max_micro_rms_x": 0.0712,
      "max_micro_rms_y": 0.0951,
      "max_micro_rms_z": 0.1188,
      "peak_raw_x": 611,
      "peak_raw_y": 702,
      "peak_raw_z": 1033,
      "peak_offset_x": 417,
      "peak_offset_y": 88,
      "peak_offset_z": 731,
      "sample_count": 1000,
      "flags": 0
    }
  }
}
```
Key field semantics:
- `routerId` + `msgId` (also `payload.mid`, `payload.source_row_id`): Unique record identity per device.
- `unitId` / `payload.uuid`: Sensor UUID.
- `payload.ts`: Start of the 1-second measurement window **in the sensor's own unsynchronized clock** (`yyyy-MM-ddTHH:mm:ss.fffZ`).
- `rail_record.session_id`: Increments by `+1` **every time the train departs a station** (`sequence` resets to `0`). Does **NOT** increment after a mid-segment red-signal hold!
- `rail_record.sequence`: Sequential record number inside the current station-to-station session (`0, 1, 2, ...`).
- `rail_record.first_sample_index`: Monotonic sample counter incrementing by `1000` per second of elapsed sensor time (even during stationary 10s gaps, `first_sample_index` jumps by `10,000`!).
- `rail_record.sample_count`: Always `1000` (1 second window at 1000 Hz).
- Axes: `x` = longitudinal (travel axis), `y` = lateral, `z` = vertical (**primary axis for rail defects**).
- `rms_*`: Average vibration over the 1s window in `g`. Scales linearly with train speed.
- `max_micro_rms_*`: Vibration in the most active short sub-window of the second, in `g`. Captures short high-energy impulses washed out in 1s RMS.
- `peak_raw_*`: Maximum impact magnitude in raw ADC counts. **`2048 counts = 1 g`**. Clipped at `32767` (`Int16.MaxValue`).
- `peak_offset_*`: Millisecond offset (`0..999`) within the 1-second window when the peak occurred.
  - **Impact time (sensor clock):** `payload.ts + peak_offset_z ms`.
- `flags`: Bitmask. Bit 0 (`flags & 0x1 != 0`) = ADC saturation (clipped at `32767`).

---

## 3. Marmaray Line Geometry (`data/marmaray.json`)

Schema of `data/marmaray.json`:
```json
{
  "name": "...",
  "ref": "...",
  "source": "...",
  "attribution": "© OpenStreetMap contributors, ODbL 1.0 (...)",
  "lengthM": 75650.6,
  "track": [[41.0184846, 28.7666865], ...],
  "stations": [
    { "name": "Halkalı", "chainageM": 0.0, "lat": 41.0184846, "lon": 28.7666865, "offsetFromTrackM": 0.0 }
  ],
  "tunnels": [
    { "fromM": 18229.4, "toM": 18289.9 }
  ]
}
```
Key geometric facts:
- **Length:** `75,650.6 m` (1,291 polyline vertices; Haversine Earth radius = `6,371,008.8 m`).
- **Stations:** 43 stations ordered from `Halkalı` (`0.0 m`) to `Gebze` (`75,650.6 m`).
- **Tunnels (4 total):**
  1. `18,229.4 m .. 18,289.9 m` (60.5 m)
  2. `18,635.6 m .. 18,754.8 m` (119.2 m)
  3. **`19,865.1 m .. 32,262.9 m` (12,397.8 m — Bosphorus Tube Tunnel!)**
  4. `33,115.8 m .. 33,200.5 m` (84.7 m)
- **Stations around and INSIDE the 12.4 km Bosphorus Tunnel:**
  - `Kazlıçeşme` — `19,241.0 m` (624 m before tunnel portal)
  - **`Yenikapı` — `22,718.9 m` (INSIDE tunnel — no GPS!)**
  - **`Sirkeci` — `25,135.1 m` (INSIDE tunnel — no GPS!)**
  - **`Üsküdar` — `28,468.9 m` (INSIDE tunnel — no GPS!)**
  - `Ayrılık Çeşmesi` — `32,344.5 m` (81.6 m after tunnel exit)

---

## 4. Critical Field Conditions to Handle

Every single one of these directly affects the **25% Accuracy** and **15% Field Resilience** grading criteria:

### 4.1 Physical Geometry: Sensor-to-Antenna Offset
- The rail vibration sensor is mounted **47.5 m toward the Halkalı end** relative to the GPS antenna.
- Trains are bidirectional push-pull (they reverse direction at terminals without turning around).
- Therefore, in **BOTH** travel directions (`→Gebze` and `→Halkalı`):
  $$\text{chainage}_{\text{sensor}} = \text{chainage}_{\text{GPS antenna}} - 47.5\text{ m}$$
- Forgetting the sign rule causes a **95 m split** between forward and reverse passes of the same defect!

### 4.2 Unsynchronized Sensor Clock (Offset + Drift)
- Rail sensor clock has an unknown initial offset (typically `±1 s` to `±4 s`) relative to GPS UTC, plus linear clock drift (up to `±60 ppm`, i.e., `~0.22 s/hour`).
- At 90 km/h (`25 m/s`), a 3-second clock error shifts apparent defect locations by **±75 m** (in opposite directions for `→Gebze` vs `→Halkalı`, producing a 150 m split!).
- Must estimate `clockOffset(t) = offset0 + drift * (t - t0)` automatically from data and apply `t_gps = t_rail - clockOffset(t)` before looking up train position.

### 4.3 GPS Noise, Outliers & Blackouts
- Normal GPS accuracy: Gaussian noise `σ ≈ 4 m` in North & East (~5–6 m horizontal).
- **Outliers (~2%):** Occasional jumps of `σ = 25..70 m` (multipath / urban canyon). Naive map-matching without outlier rejection will spike speed and corrupt position!
- **Tunnels:** Complete GPS loss inside all 4 tunnels — especially the **12.4 km** tunnel spanning 3 underground stations.
- **Random open-air GPS outages:** Exponentially spaced (~every 5 min mean gap), lasting 5–60 s (70%), 60–300 s (25%), or 300–900 s (5%).

### 4.4 Guaranteed Tunnel Defects
- Defects are fixed points along the line (minimum separation ~400 m; typically ~12 defects in a run).
- **Up to 2 defects are placed inside the longest (12.4 km) tunnel** where GPS is completely absent!
- Therefore, accurate localization of tunnel defects requires combining:
  - Known station coordinates + `session_id` departure triggers,
  - Dwell / signal-hold detection from vibration idle periods,
  - RMS-based speed profile estimation + distance normalization between known station anchors (or tunnel portal GPS fixes).

### 4.5 Train Kinematics & Operational Stops
- Cruise speed varies per station-to-station segment (~62–100 km/h; capped at ~80 km/h in tunnels).
- Acceleration ≈ 0.85 m/s² (tapering with speed); service braking ≈ 0.75 m/s².
- Station dwells: typically 18–45 s (sometimes up to several minutes); terminal turnarounds: 3–9 min.
- **Red-signal holds (~12% of segments):** Train stops mid-way between two stations for 12–240 s and resumes **without** incrementing `session_id`! Distinguishing a station stop (`session_id` increments on departure) from a red-signal hold (`session_id` unchanged) is essential for tunnel station counting.

### 4.6 Vibration Signal Characteristics & Spurious Impacts
- **Speed-dependent baseline noise:** Background vibration rises linearly with speed (`rms_z ≈ 0.012 + 0.0035 * v` with ~12% log-normal jitter; `rms_x ≈ 0.6 * rms_z`, `rms_y ≈ 0.8 * rms_z`; background `peak_raw ≈ 2.8..4.5 * rms * 2048`; background `max_micro_rms ≈ 1.3 * rms`).
- **Impact signature:** Real defects spike `peak_raw_z` and `max_micro_rms_z` dramatically above the speed-dependent baseline, with correlated smaller spikes on `x` and `y` within `±3..4 ms` (`peak_offset_x/y ≈ peak_offset_z ± 4 ms`)!
- **Speed scaling & attenuation:** Impact amplitude scales sub-linearly with speed (~$v^{0.7}$), varies by defect severity (some defects are mild, `0.12..0.3`, others severe `0.35..1.0`), and ~15% of passes over a real defect produce an attenuated hit (`0.15..0.4x`).
- **Saturation:** Very strong impacts clip `peak_raw_*` at `32767` and set `flags & 0x1`.
- **Spurious (one-off) impacts:** Random non-repeating impacts occur roughly once every ~300 s while moving (`> 3 m/s`) with amplitudes `2500..12000` counts. Single hits must never be promoted to high-confidence defects; only spatially recurring hits across multiple passes confirm a real defect.

### 4.7 Cellular Outages, Duplicates & Out-of-Order Delivery
- GPS and RAIL have **independent** cellular uplink outages (20–420 s, ~every 15 min).
- During an outage, messages buffer on the device. When uplink restores:
  - Live records and buffered backlog records are **interleaved** (alternating live & backlog).
  - Backlog chunks (25 messages) are partially **shuffled** (~35% swap probability) before transmission!
- **Duplicates (~1.5%):** Already-delivered messages are randomly re-enqueued into the backlog and sent again later with the exact same `(routerId, msgId)`.
- **Consequences for backend:**
  1. Ingestion must be **idempotent** on `(routerId, msgId)` (unique constraint + conflict-safe batch insert).
  2. Live train tracking must ignore older out-of-order backlog records when computing "current" state (`timestamp > latestTimestamp`), **while** still feeding backfilled records into historical trajectory/clock-sync/defect processing so defects observed during cellular outages are NOT lost!
  3. Because GPS and RAIL outages happen independently, a RAIL impact may arrive minutes BEFORE or AFTER its corresponding GPS fixes — defect localization must handle **deferred / retroactive resolution** once matching GPS (or station-anchored tunnel trajectory) arrives.
