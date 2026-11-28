# 04 — Core Domain Algorithms (Localization, Clock Sync & Defect Detection)

> All algorithms below live in **`DsRail.Domain`** as pure, deterministic C# classes with **zero DB or network dependencies**, enabling thorough xUnit unit testing with synthetic trajectories, outages, clock offsets, and noise.

---

## 1. Track Geometry & Map Matching (`RailLine`)

### Track Representation
Load `marmaray.json` (`1,291` `[lat, lon]` points, `43` stations, `4` tunnels):
- Precompute cumulative chainage `s[i]` along polyline using Haversine distance (`R = 6,371,008.8 m`), matching `ds-rail-simulator`.
- Forward mapping `PositionAt(double chainageM) -> GeoPoint` via binary search + linear interpolation between `s[lo]` and `s[hi]`.
- Inverse mapping (Map Matching) `Project(GeoPoint p, double? hintChainageM = null) -> ProjectionResult(ChainageM, PerpendicularDistanceM)`:
  - Convert each polyline segment to local tangent plane (ENU metres relative to segment midpoint) to project `p` orthogonally onto every segment `i..i+1` (clamping `t ∈ [0, 1]`).
  - If `hintChainageM` is available (previous known train location), prioritize segments within a generous search radius (e.g., `±max(500m, maxPossibleTravel + 200m)`) to prevent jumping onto parallel loops/curves, falling back to full-line search if no close match exists or on first fix.

### GPS Outlier Rejection
GPS has normal `σ ≈ 4 m` noise and ~2% multipath outliers (`σ = 25..70 m`).
A GPS fix is flagged as an **outlier** (`is_outlier = true`) and excluded from position/speed/clock updates if ANY of:
1. **Cross-track error too large:** `perpendicularDistanceM > 22.0 m` (~5.5σ of 4 m GPS noise; cleanly rejects most 25–70 m jumps while accepting normal fixes).
2. **Impossible along-track speed:** Comparing against the last trusted GPS fix (`Δt > 0`, `Δt ≤ 15 s`), implied speed `|Δs| / Δt > 35 m/s` (`126 km/h`; Marmaray max speed is ~100 km/h) or implied acceleration exceeds physical bounds (`> 4 m/s²` over ≥ 2 s).
   - *Safeguard against lockout:* If 3 consecutive GPS fixes agree closely with each other (mutual implied speed `< 32 m/s`) even after a long gap, re-anchor the filter to the new consensus rather than rejecting forever!

### Filtered GPS Speed & Position
- Smooth accepted along-track chainage using a light 1D Kalman filter (or α-β tracker) on `(s, v)` with process noise matching train acceleration (`~0.9 m/s²`) and measurement noise `σ_gps ≈ 4.5 m`.
- Maintain a **time-indexed GPS trajectory buffer** (sorted by `recorded_at_utc`, handling out-of-order backlog arrivals cleanly!).
- Direction comes from `payload.route`:
  - Contains `"Halkalı - Gebze"` → `"Gebze"` (`+1`)
  - Contains `"Gebze - Halkalı"` → `"Halkalı"` (`-1`)

---

## 2. Automatic Sensor Clock Offset & Drift Estimation (`ClockSyncEstimator`)

### Problem Statement
Every rail sensor timestamp `t_rail` relates to true GPS UTC time `t_gps` by:
$$t_{\text{rail}} \approx t_{\text{gps}} + \alpha + \beta \cdot (t_{\text{gps}} - t_0)$$
where $\alpha \in [-10, +10]\text{ s}$ (typically `±1..4 s`) is initial clock offset and $\beta$ (typically `±60 ppm`) is clock drift rate.
To convert a sensor timestamp to GPS time:
$$\hat{t}_{\text{gps}} = t_{\text{rail}} - \big(\hat{\alpha} + \hat{\beta} \cdot (t_{\text{rail}} - t_0)\big)$$

### Signal Link: Speed ↔ Vibration Baseline RMS
When GPS is available, we know the train's ground speed $v_{\text{gps}}(t)$ every 1 second.
From rail telemetry, every 1-second window provides `rms_x`, `rms_y`, `rms_z`, which increase monotonically with train speed (`baseRms ≈ c0 + c1 * v`). Notice:
- Even without hardcoding `c0`/`c1`, the **normalized shape** (Pearson correlation) of `v_gps(t)` vs `rms_xy(t)` — especially around station decelerations, dwells (`v = 0`), and accelerations every ~1.5–2 minutes — has a **sharp, unambiguous correlation peak** at the true lag `Δt = t_rail - t_gps`!
- Using `rms_xy = 0.5 * (rms_x / 0.6 + rms_y / 0.8)` (or `min(rms_x/0.6, rms_y/0.8, rms_z)` / `rms_x` + `rms_y`) makes the proxy resilient to vertical Z-axis rail impacts!

### Two-Stage Estimation Algorithm
1. **Stage A — Sliding-Window Cross-Correlation (Continuous Online Sync):**
   - Maintain aligned 1 Hz series of `v_gps(t)` (valid non-outlier GPS windows) and `s_rail(t_rail)` (smooth vibration proxy, filling stationary 10s intervals with the idle value).
   - Over windows containing meaningful speed variation (e.g., std-dev of speed `> 3 m/s`, spanning 3–8 minutes of GPS-covered motion):
     - Evaluate Pearson correlation $r(\tau)$ across candidate integer + sub-second lags $\tau \in [-10.0, +10.0]\text{ s}$ in `0.25 s` steps (using linear interpolation of `v_gps(t)`).
     - Refine around the peak $\tau^*$ with parabolic (3-point quadratic) interpolation to achieve **~0.05–0.10 s** lag resolution!
     - Accept a lag sample `(t_window_mid, tau_peak, r_peak)` only if peak correlation `r_peak >= 0.85` and peak prominence over secondary peaks is clear.
2. **Stage B — Robust Linear Regression for Offset + Drift:**
   - With 1–2 accepted samples: $\hat{\alpha} = \text{median}(\tau_i)$, $\hat{\beta} = 0$.
   - With $\ge 3$ accepted samples spanning $\ge 15$ minutes of simulation time: fit weighted/Huber (or Theil-Sen median-slope) linear regression $\tau(t) = \hat{\alpha} + \hat{\beta} (t - t_0)$ with sanity clamp $|\hat{\beta}| \le 500\text{ ppm}$.
   - **Self-calibrating RMS-to-speed model:** Using the synchronized `(v_gps, rms_xy)` pairs from Stage A, fit linear regression `v ≈ a * rms_xy + b` (clamped `>= 0`). This calibrated model then powers **speed estimation inside tunnels/GPS blackouts** without hardcoding simulator formulas!
3. **Stage C (Refinement) — Bidirectional Defect Pass Residual Check:**
   - Once ≥ 2 confirmed defects have been observed in **both** `"Gebze"` and `"Halkalı"` directions with GPS coverage:
     - Any residual clock error $\delta t$ shifts forward passes by $+v_+ \delta t$ and reverse passes by $-v_- \delta t$, giving $\delta t \approx \frac{s_+ - s_-}{v_+ + v_-}$.
     - If consistent across multiple defects, apply as a fine residual correction (clamped to `±0.5 s`), achieving **sub-metre** alignment!

### Retroactive Impact Re-localization
Because initial clock sync takes ~1–3 minutes of motion (first 1–2 station starts/stops) to converge tightly, and cellular outages can delay GPS records:
- Whenever clock offset changes by `> 0.15 s` (or when missing GPS / tunnel exit data arrives for a previously pending or coarse-estimate segment), **re-evaluate affected impact measurements** and recompute affected defect cluster centroids!

---

## 3. Train Position Tracking & Tunnel/Outage Estimation (`TrainTracker`)

### Live Position (`GET /api/train` & Real-Time UI Push)
Always track the **latest chronological state** (ignoring older out-of-order backlog records for "live" display, while still storing them for historical trajectory & defect processing).

#### Case 1: Fresh Accepted GPS Fix Available (`Δt_since_gps <= 3 s`)
- `source = "gps"`
- `chainageM` = Kalman-filtered map-matched chainage (and `(lat, lon) = railLine.PositionAt(chainageM)`)
- `speedKmh` = filtered speed × 3.6
- `direction` = from `payload.route`
- `uncertaintyM` ≈ `5.0..8.0 m` (from Kalman position covariance + GPS base accuracy).

#### Case 2: GPS Unavailable (Tunnel or Signal Outage, `Δt_since_gps > 3 s`)
- `source = "estimate"`
- Estimate train motion forward from the last known anchor (`lastKnownChainage`, `lastKnownTime`, `direction`) using incoming **rail sensor records**:
  1. **Station departure anchoring (HUGE accuracy win in the 12.4 km tunnel!):**
     - Track `lastSessionId`. When `rail.session_id` increments (`session_id > lastSessionId`) while in an outage/tunnel:
       - The train has just **departed the next station** in `direction`!
       - Advance `expectedStationIndex` to the nearest station consistent with current estimated chainage (or `lastStationIndex + direction`), **snap `chainageM` to `station.ChainageM`** and reset `uncertaintyM` down to **~8–15 m**!
       - Handle terminal turnaround if at index `0` (Halkalı) or `42` (Gebze).
  2. **Station arrival / red-signal hold detection:**
     - If `rms` drops to idle baseline (estimated speed `< 0.5 m/s`) or record spacing jumps to ~10 s:
       - Train is stationary (`speedKmh = 0`).
       - If within ~150 m of the next station along `direction`, clamp near station; otherwise it is a **mid-segment red-signal hold** (`session_id` will NOT increment on restart — hold position steady and do not advance station index!).
  3. **Motion integration between stations:**
     - Estimate instantaneous speed $\hat{v}_k$ from the online-calibrated RMS-to-speed model `v = max(0, a * rms_xy + b)` (smoothed with physical acceleration limit `|Δv| <= 1.3 m/s²` and tunnel speed limit awareness).
     - Advance `chainageM += direction * v_hat * Δt`, clamped so it does not overshoot the next station before `session_id` increments.
  4. **Uncertainty growth (`uncertaintyM`):**
     - Starts from last anchor uncertainty (`~6 m` at GPS loss, `~10 m` at station departure snap).
     - Grows proportionally with integrated distance (~`8–12%` of distance travelled since last anchor, plus small time drift term when rail telemetry is also paused due to cellular outage), e.g.:
       `uncertaintyM = sqrt(anchorUncertainty^2 + (0.10 * distanceSinceAnchor)^2 + (timeWithoutRail * 5.0)^2)`
     - Immediately shrinks back upon station departure anchor (`session_id` increment) or GPS recovery!

### Historical Trajectory Interpolation (For Defect Localization!)
When localizing a rail impact at clock-corrected time `t_imp`:
1. **Bracketed by nearby GPS fixes (`t_before <= t_imp <= t_after`, gap `<= 5 s`):**
   - Linearly (or cubic Hermite with velocities) interpolate antenna `chainageM` at `t_imp`. Uncertainty ≈ `5–8 m`.
2. **Inside a GPS outage / tunnel segment (retroactive smoothing once segment ends!):**
   - We have exact **start anchor** `(t_start, s_start)` (either last GPS before outage OR `session_id` departure station `station[k].ChainageM`) and exact **end anchor** `(t_end, s_end)` (either first GPS after outage OR next station `station[k+1].ChainageM` when train arrives/departs with `session_id + 1`).
   - Integrate the RMS-derived speed curve $\hat{v}(t)$ across `[t_start, t_end]` (with stationary hold periods naturally having $\hat{v}(t) = 0$!).
   - Compute total raw integrated distance $D_{\text{raw}} = \int_{t_{\text{start}}}^{t_{\text{end}}} \hat{v}(t)\,dt$ and true anchor distance $D_{\text{true}} = |s_{\text{end}} - s_{\text{start}}|$.
   - **Normalize speed profile by scale factor** $\lambda = D_{\text{true}} / D_{\text{raw}}$:
     $$s_{\text{antenna}}(t_{\text{imp}}) = s_{\text{start}} + \text{dir} \cdot \lambda \int_{t_{\text{start}}}^{t_{\text{imp}}} \hat{v}(t)\,dt$$
   - Because every underground station in the 12.4 km Bosphorus tunnel (`Yenikapı`, `Sirkeci`, `Üsküdar`) is only ~2.4–3.5 km apart and has an exact `session_id` departure anchor, normalized RMS speed integration achieves **~5–15 m accuracy even in the middle of the 12.4 km GPS-denied tunnel**, and averaging across multiple passes brings the defect centroid right into **metre-level precision**!

---

## 4. Rail Defect Detection, Clustering & Confidence (`DefectDetector`)

### Step 1: Impact Candidate Detection (Per Rail Record)
Do **not** use a fixed raw threshold on `peak_raw_z`, because normal background vibration increases strongly with train speed!
Instead, compute speed-normalized impact features for each moving rail record (`rms_z > 0.015` or `speed > 1 m/s`):
1. **Expected background levels:**
   - Expected background peak in counts: `bgPeakZ = rms_z * 2048 * 3.8` (since normal background peak is ~2.8–4.5 × `rms * 2048`, and impacts inflate `rms_z` very little).
   - Better yet, estimate clean background RMS from `rms_x` & `rms_y` (or local median of `rms_z` over neighboring ±5 seconds) so a massive impact doesn't artificially raise `rms_z`:
     `cleanRmsZ = median_window(rms_z)` (fallback to `rms_z`).
2. **Primary anomaly metrics:**
   - **Excess Z Peak (counts):** `excessPeakZ = peak_raw_z - (cleanRmsZ * 2048 * 4.5)`
   - **Z Crest / Micro-RMS ratio:** `microRatioZ = max_micro_rms_z / max(cleanRmsZ, 0.012)` (normal background is `~1.3`; impacts spike well above `2.2+`!)
   - **Cross-axis time coincidence bonus:** Real physical wheel-rail impacts shake X, Y, and Z at almost the exact same millisecond (`|peak_offset_x - peak_offset_z| <= 10 ms` or `|peak_offset_y - peak_offset_z| <= 10 ms`), whereas random background peaks have independent uniform random offsets in `0..999 ms`!
   - **Saturation flag:** `(flags & 0x1) != 0` indicates an extreme impact (32767 clipped).
3. **Candidate trigger rule:**
   Flag as impact candidate if:
   - `(flags & 0x1) != 0`, OR
   - (`microRatioZ >= 2.1` AND `excessPeakZ >= 900`), OR
   - (`microRatioZ >= 1.85` AND `excessPeakZ >= 600` AND cross-axis offset coincidence within `<= 10 ms`).
   *(Exact thresholds will be validated and tuned via unit tests + simulator runs across mild severity `0.12` low-speed passes and background noise to achieve near-zero false positives and high recall!)*

### Step 2: Impact Localization
For each impact candidate:
1. Compute sensor-clock impact timestamp:
   `t_impact_sensor = payload.ts + TimeSpan.FromMilliseconds(rail_record.peak_offset_z)`
2. Convert to GPS UTC using current clock model:
   `t_impact_utc = clockSync.ToGpsUtc(t_impact_sensor)`
3. Interpolate GPS antenna chainage at `t_impact_utc` (from GPS trajectory or station-anchored smoothed tunnel trajectory).
   - If trajectory around `t_impact_utc` is not yet available (e.g., backlog pending or currently inside tunnel before reaching next anchor), mark measurement as **pending localization** and resolve once the anchor arrives!
4. Apply the **physical antenna-to-sensor offset** (always toward Halkalı in both directions):
   $$\text{chainage}_{\text{defect}} = \text{clamp}(\text{chainage}_{\text{antenna}} - 47.5,\ 0,\ \text{line.LengthM})$$

### Step 3: Spatial Clustering & Distinct Pass Counting
- Real defects are fixed points separated by at least hundreds of metres, while individual observations have localization error `σ_loc` (~3–10 m with GPS, ~10–25 m in tunnels).
- **Cluster matching radius:** Match an impact measurement to the nearest existing cluster within `max(35.0 m, 2.5 * measurement.uncertaintyM)` (capped at e.g. `65 m` in tunnels, tighter `30 m` in GPS zones). If none matches, create a new cluster.
- **Distinct `passCount`:**
  - Two impacts in the same cluster belong to the **same pass** if they occurred within a short time window (e.g., `< 60 s`) or same `(session_id, direction)`.
  - Each distinct transit over the defect (different trip/direction or separated by `> 120 s` / different session) increments `passCount`.
- **Weighted Centroid Estimation (Metre-Level Precision!):**
  - Compute defect `chainageM` as the **inverse-variance weighted average** (or Huber/trimmed weighted mean to resist one bad outlier) of all member measurements:
    $$w_i = \frac{1}{\max(\sigma_i, 3.0)^2}$$
    $$\hat{s}_{\text{defect}} = \frac{\sum w_i s_i}{\sum w_i}$$
  - Even better: if measurements exist in both directions (`→Gebze` and `→Halkalı`), equal-weight averaging of the forward mean and reverse mean cancels any tiny remaining symmetric clock bias!
  - Compute `(lat, lon) = railLine.PositionAt(chainageM)`.

### Step 4: Spurious Rejection & Confidence Scoring (`0.0 .. 1.0`)
- **Spurious rejection:** Single-pass hits (`passCount == 1`) are stored internally as **unconfirmed candidate clusters** (NOT exposed on `GET /api/defects`, or only exposed once `passCount >= 2` — wait: check PDF carefully!).
  - Let's check PDF Section 2 & 3.3:
    *"Buna karşılık balast, yabancı cisim veya ray ekleri gibi nedenlerle, kalıcı bir kusur bulunmayan noktalarda da tek seferlik darbeler ölçülebilir. Bu nedenle tek bir ölçüm, kusurun varlığını tek başına kanıtlamaz."*
    *"Gerçek kusurlar, tek seferlik ve tekrarlanmayan darbelerden ayırt edilmelidir."*
  - **Key rule:** Only report defects on `GET /api/defects` once observed on **at least 2 distinct passes (`passCount >= 2`)**! (Keep single-pass candidates in DB internally so when pass #2 arrives, it immediately promotes to a confirmed defect with `passCount = 2` and preserves `firstSeenUtc` from pass #1!)
  - *(Note: During short dev tests of < 1 round-trip, we can also optionally expose candidate clusters in a separate diagnostics view if helpful, while keeping `GET /api/defects` strictly clean of single-pass spurious false positives!)*
- **Confidence formula (`0.0` to `1.0`) for confirmed defects (`passCount >= 2`):**
  Combine:
  1. **Repeatability factor (`passCount`):** Monotonically increases with passes, e.g. `1 - exp(-0.65 * (passCount - 1))` scaled smoothly (2 passes ≈ 0.65–0.75, 3 passes ≈ 0.82–0.88, 4+ passes ≈ 0.90–0.98).
  2. **Spatial consistency factor:** Tighter standard deviation of member `estimated_chainage_m` increases confidence (e.g., `std <= 8 m` → full score; wide spread → penalized).
  3. **Bidirectional confirmation bonus:** Observed in both `"Gebze"` and `"Halkalı"` directions → `+0.05..0.10` boost (clamped ≤ 0.99).
  4. **Signal strength factor:** Mean normalized impact score / saturation frequency boosts confidence slightly for clear impacts vs borderline weak ones.
  - Clamp final `confidence` to `[0.05, 0.99]` (rounded to 2–3 decimal places).
