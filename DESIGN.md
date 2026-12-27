# SpotCheck — System Design Document

## 1. Overview & Goals

**SpotCheck** is a privacy-first, multi-camera personal training AI designed for real-world shared gyms (e.g., apartment building gyms with unreliable WiFi or cellular-only access).

### Core Product Principles
1. **Privacy by architecture:** No raw video is ever displayed, cached, recorded, or transmitted. Android camera pipelines bind `ImageAnalysis` only (never `Preview` or `VideoCapture`), rendering a **wireframe-only** skeleton on the primary phone and a **pure OLED-black telemetry screen** on companion sensors.
2. **Real-time determinism + conversational AI:** All live form checks, rep counting, tempo, and camera handoffs run deterministically in C# (`< 5 ms`, zero hallucinations). The local LLM (`Qwen4-35B-A3B`) runs *only* on the warm path (between sets, debriefs, equipment substitutions, push-to-talk Q&A).
3. **Optional `N`-camera sensor pool:** Works cleanly with **1 phone** (`SpotCheck.apk`) out of the box, and scales seamlessly to `1 + N` cameras when optional silent companion phones (`SpotCheckCompanion.apk`) connect over **BTLE**.
4. **Multi-user & multi-gym:** Supports multiple concurrent lifters on one Brain and multiple gyms with per-gym equipment inventory, out-of-order tracking, session-only busy skips, and automatic WiFi/GPS gym selection.
5. **Clean standalone codebase:** Zero external trading/legacy dependencies; segregated by language (`dotnet/`, `kotlin/`, `proto/`, `db/`, `exercises/`, `deploy/`, future `typescript/`), with **LF line endings** across all text/code files.

---

## 2. Target Hardware & Deployment Topology

| Role | Hardware / OS | Responsibilities |
|---|---|---|
| **Brain (Production)** | Headless Debian Linux · Ryzen 7 5700X3D · 32 GB DDR4-3600 · RTX 3060 Ti (8 GB VRAM) · WD Black SN750 NVMe | `SpotCheck.Brain` (.NET 11), PostgreSQL 18, `llama-server` (`Qwen4-35B-A3B` split across 8 GB VRAM + 32 GB RAM + NVMe mmap), CPU `faster-whisper` (STT) + `Piper` (TTS) |
| **Primary App (`SpotCheck.apk`)** | Pixel 10 Pro Fold (Android 17; `minSdk = 34`) | Hub/gateway to Brain over Tailscale `wss://` (WiFi or cellular), Rear Display Mode (rear 1x camera + wireframe on outer OLED screen), BTLE central for companion sensors, BT headphones (Audio Focus `DUCK`/`PAUSE` with Spotify/YT Music), optional BT shutter remote (`onKeyDown`), one-shot GPS / WiFi SSID gym auto-select |
| **Companion App (`SpotCheckCompanion.apk`)** | Spare Pixel 5 (Android 14 / API 34; no SIM, no WiFi, no OIDC) | Silent headless-style sensor node, pure `#000000` OLED HUD (FPS, BLE rate, lock state, battery/temp), MediaPipe Lite @ `640×480` / 15–20 fps, sleeps (`IDLE`) between sets |
| **Daily Development** | Windows laptop (`D:\SpotCheck` on ReFS Dev Drive) | `.NET 11 SDK (11.0.101)`, Android Studio (`D:\Android\Sdk`, API 34 + API 37), Docker Desktop (local PostgreSQL 18), pointing at Debian `llama-server` or mock responder |

```mermaid
flowchart LR
    Comp["SpotCheck Companion (Pixel 5)<br/>Silent · OLED Black · No SIM/WiFi"] -- "BTLE GATT (~310B/frame @ 15-20 fps)" --> Main["SpotCheck (Pixel 10 Pro Fold)<br/>Rear Display Mode · Wireframe · BT Audio/Remote"]
    Main -- "Tailscale wss:// (WiFi or Cellular)<br/>Multiplexed N-camera PoseFrames + Protobuf" --> Brain["SpotCheck.Brain (.NET 11 on Debian)<br/>Multi-User SessionHub · ExerciseCatalog · Postgres 18"]
    Brain -- "CoachCue + Opus 24-32 kbps + SensorControl" --> Main
    Brain <--> LLM["llama-server (Qwen4-35B-A3B)<br/>8GB VRAM + 32GB RAM + SN750"]
    Brain <--> Speech["CPU faster-whisper + Piper TTS"]
    Web["Responsive Web UI (TypeScript, future)<br/>Dashboards · Gymnasium Editor · Programs"] <--> Brain
```

---

## 3. UI Strategy: Native vs. Responsive Web

* **Native Android (Kotlin + Jetpack Compose, `minSdk = 34`):**
  * Live workout screen (wireframe `Canvas`, safe-zone framing border, joint-angle color highlights, Rear Display Mode via Jetpack WindowManager `WindowAreaController.transferActivityToWindowArea`).
  * 1-tap mid-workout controls (`Out of Order`, `In Use Right Now`, exercise swap, weight nudge, push-to-talk).
  * BTLE sensor pairing and the entire `SpotCheck Companion` OLED status app.
  * BT shutter remote key interception (`KEYCODE_VOLUME_UP/DOWN` consumed in `onKeyDown` so music volume isn't affected).
* **Responsive Web UI (`typescript/`, later phase — gRPC-Web / Connect over `.proto`):**
  * Long-term progress dashboards & charts over PostgreSQL 18 temporal history (volume, e1RM, depth, tempo, symmetry).
  * **Gymnasium Editor** (bulk-adding/editing gyms and equipment on desktop/laptop or mobile browser).
  * Training block / program planner.
* **No .NET MAUI:** Core mobile requirements are deeply Android-native (CameraX, MediaPipe, Rear Display Mode, BLE GATT, Audio Focus). Future iOS support remains clean because the wire contract (`.proto` + 310-byte `PoseFrame` + shared binary golden fixture) and entire Brain are platform-neutral.

---

## 4. Wire Protocol & Cross-Language Parity

Full wire specification lives in [`PROTOCOL.md`](PROTOCOL.md).

* **Framing:** `[1 byte: MessageType][body...]` over binary WebSocket frames (and BTLE GATT for `PoseFrame`).
  * `1–100`: C→S control requests (**Protobuf Edition 2023**, native `EXPLICIT` field presence)
  * `101–200`: S→C control responses (**Protobuf Edition 2023**)
  * `201–255`: High-frequency binary frames (`PoseFrame = 201`, `AudioCueChunk = 204`) and pushed control updates (`CoachCue = 202`, `SensorControl = 203`)
* **Compact `PoseFrame` (`310 bytes` total):**
  * Canonical upright coordinates transformed on-device before encoding (Brain is agnostic to display rotation, mirroring, or foldable posture).
  * `imageLm`: `33 × (u8 x, u8 y, u8 vis)` = 99 bytes (framing, edge penalties, passerby horizontal velocity).
  * `worldLm`: `33 × (i16 x, i16 y, i16 z)` in millimeters = 198 bytes (aspect-ratio-independent 3D joint angles).
  * Fits inside **1 single BTLE GATT notification** (MTU 517) → `~4.6 KB/s` @ 15 fps, `~6.2 KB/s` @ 20 fps — keeping Bluetooth airtime clean alongside A2DP stereo headphones and cellular usage minimal.
* **Golden Binary Parity:** [`tests/fixtures/pose_frame_golden.bin`](tests/fixtures/pose_frame_golden.bin) is asserted byte-for-byte in both C# (`MathF.Round` half-to-even) and Kotlin (`kotlin.math.round` half-to-even).
* **Audio Tiers:**
  * **Tier 1 (0 bytes over cellular):** Short canned form cues (*"Knees out"*, *"A little deeper"*) cached locally / on-device TTS.
  * **Tier 2 (low-bandwidth dynamic coaching):** Brain synthesizes via CPU Piper → **Opus @ 24–32 kb/s** streamed in `AudioCueChunk` (`204`) frames.
  * **Android Audio Focus:** Short cues use `AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK`; debriefs/PTT use `AUDIOFOCUS_GAIN_TRANSIENT` (pause & resume); rep chimes request no focus.

---

## 5. Authentication & Multi-User Isolation

* **Production Auth:** Provider-neutral OIDC/JWT validation configured via `authentication.providers` JSON (compatible with OCI IAM Free Tier, Keycloak, Google, Okta). Validated JWT `sub` maps to `account.account_id`.
  * **Biometric-protected refresh token (Android):** After initial OIDC PKCE sign-in, offer to store the `refresh_token` encrypted via **Android Keystore (AES-256-GCM)** behind **`BiometricPrompt`** (`BIOMETRIC_STRONG | DEVICE_CREDENTIAL`, mirroring Windows DPAPI/Hello). Unlock once on cold start into in-memory `AuthSession` so the 50-minute proactive refresh during a workout stays completely silent.
  * Proactive token refresh before 60-minute `exp`; fingerprint-driven reconnects deferred until between sets (`IDLE`).
  * Companion phones never need OIDC—they pair directly with the primary phone over BTLE.
* **Development Auth:** Gated strictly to `appsettings.Development.json` (`Authentication:AllowDevToken = true`, default `false`), accepting `Authorization: Bearer spotcheck-dev-token` + optional `X-Dev-Account-Id` header for multi-user testing.
* **Concurrency:** `SessionHub` isolates every active lifter in an independent `ManagedUserSession` (`WorkoutSessionContext` + `CameraFusion` + `RepStateMachine`). Shared `llama-server` calls serialize cleanly through an async queue.

---

## 6. Computer Vision, Multi-Person Locking & Camera Fusion

* **On-Device Pose (Android `:core-pose`):**
  * MediaPipe Pose Landmarker (`Full` on Pixel 10 Pro Fold, `Lite` @ `640×480` / 15–20 fps on Pixel 5) with `numPoses = 2..3`.
  * **Passerby rejection:** Lock onto the lifter at set start; track across frames via torso bounding-box proximity + lightweight OpenCV HSV torso clothing histogram for rapid re-identification after brief occlusions.
* **Server-Side `N`-Camera Fusion (`CameraFusion.cs`):**
  * Scores each camera per frame using required-joint visibility, on-device `targetScore`, edge-of-frame penalties, `EDGE_CLIPPED`, and `MULTI_PERSON` flags.
  * **Hysteresis** (e.g., 5 consecutive frames above margin) prevents flickering at frame borders; **immediate failover** switches to a backup camera the instant the active camera drops below usable confidence.

---

## 7. Clock Synchronization (2-Hop Monotonic Model)

Routing `SpotCheck Companion` phones through the primary `SpotCheck` phone over local BTLE simplifies multi-camera timing so the Brain only ever sees **one unified monotonic session clock**:

* **Capture-time monotonic stamping:** Every phone stamps `PoseFrame`s using `SystemClock.elapsedRealtime()` at **CameraX image capture time** (never wall-clock `currentTimeMillis()`, and never post-inference—canceling out the ~20–25 ms inference-time gap between Pixel 5 and Pixel 10 Pro Fold).
* **Hop 1 — Companion ↔ Primary (BTLE):** On BLE connect and every ~5 minutes (crystal drift compensation), Primary runs 5 quick `BleClockPing`/`BleClockPong` exchanges and selects the **minimum-RTT** sample to compute `bleOffsetMs`. Primary rewrites each incoming Companion `PoseFrame.tsDeltaMs` into Primary's session-relative timeline before forwarding to the Brain, aligning all `N` cameras within **~5–15 ms**.
* **Hop 2 — Primary ↔ Brain (`wss://`):** Uses `ClockSyncPing (3)` / `ClockSyncPong (105)` (best-of-3 minimum RTT) on connect and reconnect to anchor `session_start_epoch_ms + tsDeltaMs` onto PostgreSQL 18 `tstzrange` columns.

---

## 8. Camera Alignment & Machine-Change UX

Moving between machines (5–8× per workout) must take **~5 seconds** without ever displaying raw video:

* **Dual wireframe view on `SpotCheck` (Pixel 10 Pro Fold):** Switching exercises or tapping **Align** renders side-by-side wireframe safe-zone boxes (`Cam 0 Main`, `Cam 1 Companion`, …) on the outer OLED screen using live local + BTLE `PoseFrame`s.
* **Directional & audio-guided cues:** Comparing the lifter's wireframe bounding box against the exercise's `requiredJoints` shows clear arrows (*"Tilt up"*, *"Step back — ankles clipped"*) and optional hands-free headphone cues (*"Companion: tilt down… locked"*) while adjusting the Pixel 5 tripod. The Pixel 5's own `#000000` OLED screen shows only dim status text (`TILT DOWN` → `READY ✓`).
* **Tripod level check:** Reads each phone's gravity/accelerometer sensor during Alignment Mode (Companion sends a tiny 2-byte `roll/pitch` BLE status packet only while aligning) to warn if a tripod is tilted >10°.
* **Auto `front` vs. `side` detection:** During the 1-second alignment lock, compares 2D shoulder span (`|leftShoulder.x - rightShoulder.x|`) to torso height in `imageLm` to auto-tag each camera as `front` or `side` without manual tapping.

---

## 9. User Goals, Coaching Profiles & Tracking Modes

SpotCheck never assumes goals based on gender or demographics. Every lifter explicitly configures a **Goal & Coaching Profile** (via the WebUI or a conversational onboarding flow with Qwen4), stored as account defaults on `account.preferences` and overridable per **`training_block.goal_profile`** so dashboards can correlate performance trends with each training phase:

* **Goal Weights / Priorities:** User-defined blend of `strength`, `hypertrophy`, `cardio_conditioning`, `fat_loss_recomp`, `mobility_longevity`, plus optional freeform targets (*"ski season quad endurance"*, *"half-marathon prep"*).
* **Modality Preferences:** Relative preference across free weights, machines/cables, bodyweight, and cardio/ergs.
* **Session Constraints:** Target session duration (e.g., 60 min), days/week, preferred split (`full_body`, `upper_lower`, `ppl`, `circuit`), rest-timer style.
* **Injuries & Mobility Overrides:** Feeds **both** Qwen4's exercise selection/substitutions *and* per-user `formRules` threshold overrides (e.g., relaxing squat depth cue from `95°` to `105°` for ankle/knee limitations).
* **Coaching Style:** Tone (`concise`, `encouraging`, `analytical`) and cue verbosity (`minimal`, `normal`, `detailed`).

### Non-Rep Exercise Tracking Modes
To support cardio- and mobility-heavy goals without awkward workarounds, every `ExerciseDefinition` declares a `trackingMode`:
* **`reps`** *(default)*: Standard phase-based rep state machine (squats, presses, rows, curls).
* **`duration`**: Isometric holds & mobility work (planks, wall sits, stretches) — tracks hold time + continuous posture rules (e.g., *"hips sagging"*) instead of rep cycles.
* **`cardio`**: Treadmill, rower, bike, HIIT intervals — tracks interval timers/rests and optional posture/cadence cues without forcing a rep counter.

---

## 10. Workout Pacing, Rest Timers & Fatigue Adaptation

SpotCheck uses **deterministic baselines + Qwen4 adaptation** so pacing feels like a real coach, never a nagging stopwatch:

* **Rest baselines (between sets):** C# seeds target rest from `(goal_profile, movementPattern, last_set_rpe)`—e.g., 2.5–4 min for heavy strength compounds, 1.5–2.5 min for hypertrophy compounds, 60–90 s for accessories, 30–60 s for circuits/conditioning.
* **Starting early (e.g., lifting after 60 s of a 2:00 rest):**
  * Immediately cancels the rest timer, wakes companion sensors (`SensorControl: ACTIVE`), and starts tracking—never blocks or lectures mid-setup.
  * Logs `actual_rest_sec` (also directly derivable from Postgres 18 `exercise_set.set_period` gaps) alongside `recommended_rest_sec`.
  * **Adaptive feedback:** If the early set stayed crisp and fast, Qwen4 shortens future rest targets for the session; if early fatigue or form breakdown showed up, Qwen4 gently suggests taking closer to the full rest next set.
* **Resting longer (chatting, waiting for a rack, bathroom break):**
  * One soft chime/ducked cue at `0:00` (*"Ready when you are"*), optional single quiet reminder at `+60 s` (omitted when `verbosity == minimal`), then silence—never auto-starts a set. Companion phones stay asleep (`IDLE`).
  * **Session time-budget adaptation:** Pre-workout screen shows a 1-tap duration chip bar pre-selected to the account default (`[30m] [45m] [60m ✓] [90m] [2h] [Open]`, sent via `RegisterSessionRequest.target_duration_min` — omitted/`Open` disables time pressure). Brain tracks `target_duration_min - elapsed_min`, and if long rests or busy machines put the workout behind schedule, Qwen4 proactively offers between sets to superset remaining lifts, trim an accessory set, or run over.
* **Slower sets & fatigue detection:**
  * `RepStateMachine` never cuts off slow heavy lifters pausing 3–5 s between reps (e.g., deadlift resets); a set ends only on explicit `EndSet` (BT remote / button) or ~15–20 s of full inactivity / leaving frame.
  * Concentric slowdown across `exercise_rep.concentric_ms` automatically flags `high_fatigue` in `metrics_summary`, prompting Qwen4 to extend the next rest (+30–60 s) and hold weight steady.

---

## 11. Data-Driven Exercise Engine & Hot Reload

* Exercises live in [`exercises/*.json`](exercises/) (e.g., `back_squat.json`) defining `requiredEquipment`, `substituteGroup`, `requiredJoints`, geometric `metrics` (`angle3pt`, `angleToVertical`, `lateralOffset`, `symmetryDelta`), `repCycle` (`driver`, `topThreshold`, `bottomThreshold`, `debounceFrames`, `minRepDurationMs`), and phase-aware `formRules` (`preferredAngle`, `cooldownMs`, `audioFocus`, `highlightJoints`).
* **`ExerciseCatalogWatcher`** (`IHostedService`) watches `exercises/*.json` with a **400 ms debounce**, brief `IOException` retry, atomic `Volatile` swap, and last-known-good preservation on invalid JSON. In-flight sets keep their snapshot; updated rules take effect on the next `StartSetRequest`.

---

## 12. Database Schema (PostgreSQL 18 Temporal Model)

Defined in [`db/001_initial_schema.sql`](db/001_initial_schema.sql). All table names are **singular** (`account`, `gym`, `account_gym`, `equipment_type`, `gym_equipment`, `training_block`, `workout_session`, `exercise_set`, `exercise_rep`) using `account_id` consistently.

* **Native PostgreSQL 18 Temporal Constraints (`btree_gist`):**
  * `training_block`: `PRIMARY KEY (account_id, block_period WITHOUT OVERLAPS)`
  * `workout_session`: `PRIMARY KEY (account_id, session_period WITHOUT OVERLAPS)`
  * `exercise_set`: `PRIMARY KEY (account_id, set_period WITHOUT OVERLAPS)` + `FOREIGN KEY (account_id, PERIOD set_period) REFERENCES workout_session`
  * `exercise_rep`: `PRIMARY KEY (account_id, rep_period WITHOUT OVERLAPS)` + `FOREIGN KEY (account_id, PERIOD rep_period) REFERENCES exercise_set`
  * *(Note: PostgreSQL 18 does not support `ON DELETE CASCADE` on `PERIOD` foreign keys; cascading deletes are handled explicitly in C#.)*
* **Crash Recovery:** Live set/rep state stays in C# memory and commits atomically per completed set. Open `workout_session` rows track `last_heartbeat_at` so a startup/idle sweeper closes abandoned sessions cleanly.
* **Shared Multi-Gym & Auto-Location (`gym` + `account_gym` + `gym_equipment`):**
  * `gym` is **shareable across users on the same Brain** (`visibility = 'hub'` by default, or `'private'` for personal/garage gyms), storing `created_by_account_id`, optional `wifi_ssid`, nullable `latitude` / `longitude`, and `geofence_radius_m` (default `150 m`). One person sets up One Rincon Gym and its machines once—everyone on the hub shares the inventory and live `out_of_order` status (`updated_by_account_id`).
  * `account_gym` tracks per-user gym favorites, `last_visited_at`, and `personal_notes` without duplicating machines.
  * **Auto-select order:** `wifi_ssid` match → one-shot foreground GPS Haversine match → manual pick (offering a 1-tap *"Pin GPS here?"* prompt for WebUI-created gyms that have `latitude IS NULL`).
  * `gym_equipment` persists `available` vs. `out_of_order` (shared across hub users); temporary *"in use right now"* skips stay in-memory on each lifter's `WorkoutSessionContext.SessionSkippedEquipmentIds`.

---

## 13. Local LLM & Speech Boundary

* **LLM (`Qwen4-35B-A3B` via `llama-server`):** Split-memory MoE offload across RTX 3060 Ti (8 GB VRAM for attention/KV cache), 32 GB DDR4 (routed experts), and WD Black SN750 NVMe (`mmap` n-gram embedding table). Accessed over standard local OpenAI-compatible HTTP so models remain trivially swappable.
* **Guardrail:** Qwen4 never accesses Postgres directly; C# exposes validated structured tools (`get_recent_history`, `update_next_set_weight`, `swap_exercise`, `mark_equipment_status`, `adjust_rule_threshold`).
* **Speech on CPU:** `faster-whisper` (`tiny`/`base`) + `Piper` TTS run on the 5700X3D CPU so all 8 GB VRAM stays dedicated to Qwen4.

### Hardware Tiers & Graceful Fallback (`ICoachLlmClient`)
`SpotCheck.Brain` stays model-agnostic via `appsettings.json` (`local`, `cloud` OpenAI-compatible API, or `disabled`) and degrades cleanly to deterministic-only cues if no LLM is reachable. Tier selection belongs in deployment profiles (`deploy/docker-compose.yml` + optional `detect-hardware.sh`), never inside server startup:

| Host Tier | Typical Spec | Recommended LLM Setup |
|---|---|---|
| **Enthusiast** | 8 GB VRAM + 32 GB RAM + NVMe | `Qwen4-35B-A3B` (split MoE offload via `llama-server`) |
| **Mid GPU** | 6–8 GB VRAM + 16 GB RAM | 7B–9B dense Q4_K_M (`Qwen3.5-9B`, etc.) |
| **CPU-Only / Mini PC** | 16 GB RAM, no GPU | 3B–4B dense Q4_K_M (plenty fast for between-set debriefs) |
| **Potato / Free-Tier VM** | 1–4 GB RAM, no GPU | Cloud OpenAI-compatible API, or `disabled` (deterministic coach + Postgres dashboards only) |

---

## 14. Network Resilience & Offline Degradation

Gym WiFi and cellular connections frequently drop for 2–15 seconds (concrete walls, WiFi ↔ LTE handoffs). SpotCheck handles disconnects across three tiers without losing reps or leaving music stuck:

### Short Blip (1–5s jitter / packet drop)
* **Local UX unaffected:** Wireframe rendering on `SpotCheck.apk` and the local BTLE link from `SpotCheck Companion` run entirely on-device—never interrupt with modal dialogs (show only a subtle corner `Reconnecting` dot).
* **Bounded replay + stale cue suppression:** Buffer only ~5–10s of recent `PoseFrame`s (~30–60 KB) so rep counting can catch up cleanly, while **suppressing any `CoachCue` whose `frame_ts_delta_ms` is >1.5s stale** (never speak *"Knees out!"* after the bar is racked).
* **Audio Focus safety valve:** If an `AudioCueChunk` Opus stream stalls for >1.5s before `FinalChunk`, discard the partial clip and immediately abandon Android Audio Focus so Spotify/YT Music never stays paused or ducked.

### Medium Drop (5–30s: WiFi ↔ LTE handoff or dead corner)
* **Immediate reconnect:** Android `ConnectivityManager.NetworkCallback` triggers reconnect on network changes with jittered backoff (`0.5s → 1s → 2s → 4s → max 10s`).
* **Idempotent session resume:** `RegisterSessionRequest.resume_session_id` reattaches to the existing in-memory `ManagedUserSession` instead of starting a duplicate workout. Brain keeps disconnected sessions warm for **~10 minutes** before the stale-session sweeper closes them.
* **Reliable control outbox:** State-changing requests (`StartSet`, `EndSet`, `EquipmentStatus`) include `client_timestamp_ms` + `correlation_id` and retry from a local outbox on reconnect so BT-remote presses during a dead zone still record accurate temporal ranges.

### Extended Dead Zone (Minutes offline)
* Live wireframe framing and manual set/weight/RPE logging continue in a local Android outbox and sync when connectivity returns.
* *(Future v2 option: mirror the ~200-line deterministic `RepStateMachine` on-device as an offline fallback.)*

---

## 15. Runtime & Engineering Conventions

* **`.NET 11` Runtime Async:** All C# assemblies opt in via `<Features>$(Features);runtime-async=on</Features>` in `dotnet/Directory.Build.props`.
* **Line endings:** Strict `LF` across all code/config files (`.cs`, `.csproj`, `.slnx`, `.kt`, `.kts`, `.proto`, `.sql`, `.json`, `.md`, `.yml`) enforced via `.gitattributes` and `.editorconfig`.

---

## 16. Implementation Roadmap

1. **Completed:** Repo scaffold, `PROTOCOL.md`, Edition 2023 `control.proto` (`EXPLICIT`), 310-byte golden binary parity (C# + Kotlin `:core-protocol`), `CameraFusion`, `RepStateMachine`, `ExerciseCatalogWatcher`, multi-user `/ws` dispatch, PostgreSQL 18 temporal schema verified in Docker.
2. **Next — Persistence & Gymnasium API (`SpotCheck.Brain`):** Npgsql/EF Core integration for `account`, `gym` (including GPS pinning & Haversine lookup), `gym_equipment`, `workout_session` / `exercise_set` / `exercise_rep`, and stale-session sweeper.
3. **Next — Android `SpotCheck` (`:core-pose` + `:app`):** CameraX `ImageAnalysis`-only, MediaPipe Pose, multi-person tracker + HSV clothing lock, wireframe Compose `Canvas`, Rear Display Mode, BT shutter remote, Audio Focus, and live `wss://` streaming to Brain.
4. **Companion Sensor (`:core-ble` + `:app-companion`):** BTLE GATT single-packet 310-byte `PoseFrame` streaming from Pixel 5 to Pixel 10 Pro Fold + `ACTIVE`/`IDLE` power gating.
5. **AI & Voice (`SpotCheck.Brain` on Debian):** `llama-server` (`Qwen4-35B-A3B`) client + tool calling, CPU `faster-whisper` + `Piper` → Opus 32 kb/s `AudioCueChunk` streaming, OIDC/JWT production auth.
6. **Responsive Web UI (`typescript/`):** gRPC-Web dashboards, Gymnasium Editor, and training block planner.
