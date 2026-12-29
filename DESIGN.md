# SpotCheck — System Design Document

> **How to read this:** this document describes the design SpotCheck is building toward, so some of it is ahead of the code. [Section 17](#17-implementation-roadmap) lists what is built and what is designed but not built yet.

## 1. Overview & Goals

**SpotCheck** is a privacy-first, multi-camera personal training AI designed for real-world shared gyms (e.g., apartment building gyms with unreliable WiFi or cellular-only access).

### Core Product Principles
1. **Privacy by architecture:** No raw video is ever displayed, cached, recorded, or transmitted. Android camera pipelines bind `ImageAnalysis` only (never `Preview` or `VideoCapture`), rendering a **wireframe-only** skeleton on the primary phone and an **OLED-black telemetry screen** on companion sensors. **People nearby must be able to see this too:** every screen that uses the camera, on both phones, shows a large *"Motion tracking only. No video is recorded or sent"* banner (`PrivacyBanner.kt`). It is a promise, so any feature that would save or send camera images has to be rejected or redesigned.
2. **Real-time determinism + conversational AI:** All live form checks, rep counting, tempo, and camera handoffs run deterministically in C# (`< 5 ms`, zero hallucinations). The local LLM (`Qwen4-35B-A3B`) runs *only* on the warm path (between sets, debriefs, equipment substitutions, push-to-talk Q&A).
3. **Optional `N`-camera sensor pool:** Works cleanly with **1 phone** (`SpotCheck.apk`) out of the box, and scales seamlessly to `1 + N` cameras when optional silent companion phones (the same `SpotCheck.apk` in Companion Mode) connect over **BTLE**.
4. **Multi-user & multi-gym:** Supports multiple concurrent lifters on one Brain and multiple gyms with per-gym equipment inventory, out-of-order tracking, session-only busy skips, and automatic WiFi/GPS gym selection.
5. **Clean standalone codebase:** Zero external trading/legacy dependencies; segregated by language (`dotnet/`, `kotlin/`, `proto/`, `db/`, `exercises/`, `deploy/`, `typescript/`), with **LF line endings** across all text/code files.

---

## 2. Critical User Journeys (CUJs)

1. **CUJ 1 — Onboarding & Gym Setup (WebUI or Phone):** OIDC sign-in (with BiometricPrompt refresh-token save on Android), configure **Goal & Coaching Profile** (goals, injuries/mobility overrides, coaching tone, default duration), and add a shared `'hub'` or `'private'` gym + its machines in the Gymnasium Editor.
2. **CUJ 2 — Walk Into Gym & Start (~10 s):** Open `SpotCheck` → biometric unlock → auto-selects gym via WiFi SSID / one-shot GPS (or *"Pin GPS here?"* for WebUI-created gyms) → optional 1-tap duration chip (`30m / 45m / 60m ✓ / 90m / 2h / Open`) → pick planned day **or 1-tap Freestyle / One-Off session** → optional spare phone in **Companion Mode** (`+ Cam 2` over BTLE) → unfold into **Rear Display Mode** → **Start Workout**.
3. **CUJ 3 — Machine Setup, Alignment & Spontaneous One-Off Lifts (~5 s):** Coach proposes the next lift using *available* equipment at that gym, with per-exercise **`lb` / `kg` unit switching** (normalized to canonical `weight_kg` in Postgres 18 so gyms with mixed `lb` barbells and `kg` kettlebells compare cleanly) and an optional **"Watch demo & form cues"** sheet (built-in looping wireframe demo + slot for low-bitrate HEVC `.mp4` clips served by the Brain). 1-tap **Out of Order** (persists for everyone on the hub) or **In Use** (session-only swap). At any time (via Push-to-Talk *"I want to do pull-ups next"* or **+ Pick Exercise**), the lifter can insert a **one-off / ad-hoc exercise** off-agenda; if it's in `exercises/*.json` it gets full form tracking, otherwise it degrades cleanly to freeform weight/rep logging, and Qwen4 reconciles the remaining time budget (e.g., offering to drop an overlapping lift). Prop tripod(s) → **Alignment Mode** shows dual wireframe safe-zones + tripod level + auto `front`/`side` tagging + optional headphone cues until green.
4. **CUJ 4 — Live Set:** Click BT remote / **Start Set** → Companion wakes (`ACTIVE` @ 18 fps) → Spotify/YT Music keeps playing → deterministic rep count + **live Set Timer** (always visible alongside reps, even for weighted sets) + short ducked cues (*"Knees out"*, *"Deeper"*) + wireframe joint highlights (zero video). Network blips suppress stale (>1.5 s) cues and never jam Audio Focus.
5. **CUJ 5 — Between-Set Rest, Pacing & Conversational Coaching:** Click BT remote / **End Set** → Companion sleeps (`IDLE` @ 0 fps) → set/reps commit to Postgres 18 → brief paused-music debrief + **live adaptive Rest Timer** (handles early starts, long rests, concentric fatigue, and time-budget tweaks). Long-press BT remote or tap Push-to-Talk for Q&A or mid-workout pivots.
6. **CUJ 6 — Post-Workout Review & Dashboards (WebUI):** Open responsive web UI on laptop/phone → view session summary, progressive overload, depth/ROM & symmetry trends over time (Postgres 18 temporal queries), and edit gyms/equipment or training blocks.

---

## 3. Target Hardware & Deployment Topology

| Role | Hardware / OS | Responsibilities |
|---|---|---|
| **Brain (Production)** | Headless Debian Linux · Ryzen 7 5700X3D · 32 GB DDR4-3600 · RTX 3060 Ti (8 GB VRAM) · WD Black SN750 NVMe | `SpotCheck.Brain` (.NET 11), PostgreSQL 18, `llama-server` (`Qwen4-35B-A3B` split across 8 GB VRAM + 32 GB RAM + NVMe mmap), CPU `faster-whisper` (STT) + `Piper` (TTS) |
| **Spotter Mode (`SpotCheck.apk`)** | Pixel 10 Pro Fold (Android 17; `minSdk = 33`) | Hub/gateway to Brain over Tailscale `wss://` (WiFi or cellular), Rear Display Mode (rear 1x camera + gym-mirrored wireframe on outer OLED screen), BTLE central for `0..N` companions, BT headphones (Audio Focus `DUCK`/`PAUSE` with Spotify/YT Music), optional BT shutter remote (`onKeyDown`), one-shot GPS / WiFi SSID gym auto-select |
| **Companion Mode (`SpotCheck.apk`)** | Spare Pixel 5 (Android 14 / API 34; no SIM, no WiFi, no OIDC) | Silent headless-style sensor node, pure `#000000` OLED HUD (privacy banner, Bluetooth status, Mode, FPS, Tracking, Upload KB/s, Battery/Temp), front camera (so its screen faces the lifter), MediaPipe Lite @ `480×360` / 15–20 fps, sleeps (`IDLE · 0 fps`) between sets |
| **Daily Development** | Windows laptop (`D:\SpotCheck` on ReFS Dev Drive) | `.NET 11 SDK (11.0.101)`, Android Studio (`D:\Android\Sdk`, API 34 + API 37), Docker Desktop (local PostgreSQL 18), pointing at Debian `llama-server` or mock responder |

```mermaid
flowchart LR
    Comp["SpotCheck Companion (Pixel 5)<br/>Silent · OLED Black · No SIM/WiFi"] -- "BTLE GATT (~310B/frame @ 15-20 fps)" --> Main["SpotCheck (Pixel 10 Pro Fold)<br/>Rear Display Mode · Wireframe · BT Audio/Remote"]
    Main -- "Tailscale wss:// (WiFi or Cellular)<br/>Multiplexed N-camera PoseFrames + Protobuf" --> Brain["SpotCheck.Brain (.NET 11 on Debian)<br/>Multi-User SessionHub · ExerciseCatalog · Postgres 18"]
    Brain -- "CoachCue + Opus 24-32 kbps + SensorControl" --> Main
    Brain <--> LLM["llama-server (Qwen4-35B-A3B)<br/>8GB VRAM + 32GB RAM + SN750"]
    Brain <--> Speech["CPU faster-whisper + Piper TTS"]
    Web["Responsive Web UI (Angular 22)<br/>Gym Builder · Profile · Hub Admin · future Dashboards"] <--> Brain
```

---

## 4. UI Strategy: Native vs. Responsive Web

* **Native Android (Kotlin + Jetpack Compose, `minSdk = 33`):**
  * Live workout screen (wireframe `Canvas`, safe-zone framing border, joint-angle color highlights, Rear Display Mode via Jetpack WindowManager `WindowAreaController.transferActivityToWindowArea`).
  * 1-tap mid-workout controls (`Out of Order`, `In Use Right Now`, exercise swap, weight nudge, push-to-talk).
  * BTLE sensor pairing and the silent `#000000` OLED companion telemetry screen.
  * BT shutter remote key interception (`KEYCODE_VOLUME_UP/DOWN` consumed in `onKeyDown` so music volume isn't affected).
  * **Packaging & 5-Screen CUJ Flow (Unified Single APK):** One unified **`SpotCheck.apk`** with a 2-card first-launch picker (**Spotter Mode** vs. **Companion Mode**), remembered per device. Both modes expose a `☰` `ModalNavigationDrawer` on every screen after sign-in, including during a set, for **Brain status** (state, address, sets not saved yet), mode switching, **Light / System / Dark** theme selection, **Gym selection**, managing `0..N` BTLE companions (`+ Add Companion` with 10 s scan timeout + per-companion `✕` force-disconnect), Brain URL, and sign-out. Spotter Mode uses a dedicated **5-screen CUJ flow**:
    1. **Gym Lobby (`CUJ 2`)** — camera off, duration chips (`30m`–`2h`/`Open`), Today's Plan + Freestyle/One-Off, Companion status.
    2. **Up Next / Setup (`CUJ 3a`)** — session clock, load stepper with 1-tap **`lb`/`kg` toggle**, optional **Watch demo & form cues** modal, `In Use` / `Out of Order` / `+ Pick One-Off Exercise`.
    3. **Camera Alignment (`CUJ 3b`)** — `#000000` OLED single or dual Primary + Companion wireframe with auto `Front`/`Side` estimation and Rear Display toggle. *Full body locked* needs one side of the body visible from shoulder to ankle on every connected phone, and clears one second after a phone loses the lifter. The companion's own *Tracking* line uses the same whole-body rule. *Sign out* saves a set in progress, ends the workout, and clears all account and workout state, so the next person starts in the Gym Lobby.
    4. **Live Set (`CUJ 4`)** — `#000000` OLED glanceable wireframe with both big **Reps** and live **Set Timer** side-by-side + BT shutter remote.
    5. **Between-Set Rest & Coach (`CUJ 5`)** — live **Rest Timer** (counts up, turns amber on overtime), last-set summary & debrief, next-set load stepper, early-start support, and Push-to-Talk.
  * **Design System (Shared Web & Android):** Unified Google/Cobalt Blue (`#1A73E8` Light / `#2563EB` buttons & `#60A5FA` accents Dark) over neutral cool slate (`#0A0D10` / `#12171D`), **Montserrat** display headings/branding + **Google Sans** body text, Light/System/Dark theme support (while keeping Alignment, Live Set, and Companion screens true `#000000` OLED black), and the SpotCheck barbell+pose-node adaptive icon.
* **Responsive Web UI (`typescript/spotcheck-web/` — Angular 22 Zoneless + Angular Material 22 M3):**
  * Compact M3 density (`-2`), `color-scheme: light dark` with a Light/System/Dark `<mat-menu>` switcher, `matTooltip` + ellipsis on selects, and native `<dialog>` modals.
  * **Gym Builder (implemented):** Create/archive (soft-delete) shared `'hub'` or `'private'` gyms, configure Wi-Fi SSID and browser GPS pinning, alpha-sorted gyms/equipment/catalog, inline equipment edit/delete, default `lb`/`kg` unit hints, and 1-click Available/Out of Order toggles (if the Brain can't be reached when the page loads, it shows local preview data and edits made there are not saved).
  * **Upcoming:** Long-term progress dashboards & charts over PostgreSQL 18 temporal history and training block planner.
* **Planned move to .NET MAUI:** The Kotlin app described here is still the working app and gets bug fixes only. A C# replacement is planned in [`MAUI_PLAN.md`](MAUI_PLAN.md), so the phone and the Brain can share one engine. Both apps use the same wire contract (`.proto` + 310-byte `PoseFrame` + shared binary golden fixture), and the Brain stays platform-neutral.

---

## 5. Wire Protocol & Cross-Language Parity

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

## 6. Authentication & Multi-User Isolation

* **Production Auth:** Provider-neutral OIDC/JWT validation configured via `authentication.providers` JSON (compatible with OCI IAM Free Tier, Keycloak, Google, Okta). Each provider can have a `DisplayName`, which `GET /api/auth/config` passes on so the web page and the C# phone app can say "Sign in with …"; without one they show its `Scheme`. A hash of the validated token's issuer and `sub` gives a stable `account.account_id`.
  * **Biometric-protected rotating refresh token (Android):** After initial OIDC PKCE sign-in (`net.openid:appauth` Custom Tabs), offer to store the `refresh_token` in `BiometricTokenVault` using **RSA-2048 OAEP + AES-256-GCM envelope encryption** backed by Android Keystore (`setUserAuthenticationRequired(true)`, 15 s TEE auth window, `BIOMETRIC_STRONG | DEVICE_CREDENTIAL`). First Save prompts `BiometricPrompt` for explicit user confirmation; cold-start Unlock enforces hardware TEE decryption; and every single-use rotated refresh token returned by OCI IAM (on cold-start unlock and 50-minute mid-workout background refreshes) is silently re-sealed with the Keystore RSA public key so tokens are never consumed stale. Explicit **Sign out** clears the vault and passes `prompt=login` on the next sign-in so users can switch accounts cleanly.
  * Proactive token refresh before 60-minute `exp`; fingerprint-driven reconnects deferred until between sets (`IDLE`).
  * Companion phones never need OIDC—they pair directly with the primary phone over BTLE.
* **Authorization (RBAC & Invite-Only Enrollment):**
  * **Roles (`account.role`):** `owner` (admin++, protected so no rogue admin can downgrade or delete an owner), `admin` (can mint expiring single-use invite codes, promote/demote `user` ↔ `admin`, and delete other members), and `user` (standard lifter). A hub can have several owners, but nothing in the app or API can promote someone to owner: after the first-user bootstrap, that takes a manual SQL edit. Schema migration: [`db/003_account_roles_and_invites.sql`](db/003_account_roles_and_invites.sql).
  * **First-User Bootstrap & Invite Codes (`hub_invite`):** The very first user on an empty `account` table atomically bootstraps as `owner`. Every subsequent unenrolled OIDC user receives `403 ACCESS_DENIED` until they redeem a valid, unexpired single-use invite code (`POST /api/hub/invites/redeem` via `/enroll`), which enrolls them as `user`. Optional `Authentication:AllowedEmails` / `AllowedSubjects` optionally restricts sign-in to listed users; they still need an invite to enroll.
  * **Deleting Members (`DELETE /api/hub/members/{id}`):** owners and admins can permanently delete any other member except an owner. This removes their profile, workouts, private gyms and invites, and disconnects their phones. Shared gyms stay, and any owner can archive them. They can rejoin only with a new invite code, and start empty. Skeleton recordings are not removed yet; delete those files by hand.
  * **Per-Resource Ownership:** All workouts and profiles are scoped strictly to `caller.AccountId`. Private gyms (`visibility = 'private'`) enforce `created_by_account_id = caller` on every read, GPS pin, and equipment CRUD query in SQL; shared `'hub'` gyms allow any enrolled member to manage equipment/status while restricting **Archive** to the creator, or to any owner once the creator has been deleted.
* **Concurrency:** `SessionHub` isolates every active lifter in an independent `ManagedUserSession` (`WorkoutSessionContext` + `CameraFusion` + `RepStateMachine`). Shared `llama-server` calls serialize cleanly through an async queue.

---

## 7. Computer Vision, Multi-Person Locking & Camera Fusion

* **On-Device Pose (Android `:app`):**
  * MediaPipe Pose Landmarker (`Full` on Pixel 10 Pro Fold, `Lite` / 15–20 fps on Pixel 5), both analyzing at about `480×360` with `numPoses = 2`.
  * **Passerby rejection:** Lock onto the most central person when the camera starts; track across frames by torso-center proximity. *(Planned: a lightweight OpenCV HSV clothing histogram to re-identify the lifter after brief occlusions.)*
* **Server-Side `N`-Camera Fusion (`CameraFusion.cs`):**
  * Scores each camera per frame using required-joint visibility, on-device `targetScore`, edge-of-frame penalties, `EDGE_CLIPPED`, and `MULTI_PERSON` flags.
  * **Hysteresis** (e.g., 5 consecutive frames above margin) prevents flickering at frame borders; **immediate failover** switches to a backup camera the instant the active camera drops below usable confidence.
  * **Silent cameras:** a camera that sends no frames for 1 second (Bluetooth drop, dead battery) is ignored until it returns, so a remaining usable camera takes over rep counting mid-set. Frames during that first second are not counted.
  * **Per-rule camera choice:** the active camera counts reps, but each form rule judges the camera matching its `preferredAngle` (e.g., depth from the side) when that view is usable and under 500 ms old.

---

## 8. Clock Synchronization (2-Hop Monotonic Model)

Routing `SpotCheck Companion` phones through the primary `SpotCheck` phone over local BTLE simplifies multi-camera timing so the Brain only ever sees **one unified monotonic session clock**:

* **Capture-time monotonic stamping:** Every phone stamps `PoseFrame`s using `SystemClock.elapsedRealtime()` when **CameraX delivers the image, before inference** (never wall-clock `currentTimeMillis()`, and never post-inference—canceling out the ~20–25 ms inference-time gap between Pixel 5 and Pixel 10 Pro Fold).
* **Hop 1 — Companion ↔ Primary (BTLE) + Liveness Watchdog:** On BLE connect, Primary runs 5 quick `BleClockPing`/`BleClockPong` exchanges and selects the **minimum-RTT** sample to compute `bleOffsetMs`, then sends a heartbeat ping on `CLOCK_SYNC_RW` (**every 2.5 seconds** while idle, every 10 while streaming) (providing continuous drift correction + liveness with zero extra packet types). Android doesn't always report a closed link, so both sides also time out: after **8 seconds** of silence Primary drops the companion and starts looking for it, and after **25 seconds** Companion resets to `IDLE · 0 fps` + `Ready to pair`. Primary rewrites each incoming Companion `PoseFrame.tsDeltaMs` onto its own `elapsedRealtime()` clock (target alignment across all `N` cameras: **~5–15 ms**).
* **Bluetooth recovery:** Companion advertises again by itself whenever Bluetooth comes back on, and says so while it is off. Primary remembers each companion it paired and searches for a missing one for up to 15 minutes, including mid-set, without connecting to any other phone. A returning companion gets its camera slot back, repeats the clock sync, and resumes streaming if a set is active; its frames are ignored until the clock sync finishes. If only the companion app restarts, the Bluetooth link can stay up, so Primary looks up the app's services again instead of reconnecting. Companions are recognised by a random ID in their advertisement (see `PROTOCOL.md`), because a phone's Bluetooth address changes each time it advertises. Removing a companion in the menu ends the search.
* **Hop 2 — Primary ↔ Brain (`wss://`):** Uses `ClockSyncPing (3)` / `ClockSyncPong (105)` (best-of-3 minimum RTT) on every connect to estimate the Brain's clock. Before sending, Primary converts every frame, its own and its companions', to milliseconds since the Brain's `session_start_epoch_ms`. Set and workout times use the same estimate, so sets and reps share one timeline when stored as PostgreSQL 18 `tstzrange` columns.

---

## 9. Camera Alignment & Machine-Change UX

Moving between machines (5–8× per workout) must take **~5 seconds** without ever displaying raw video:

* **Dual wireframe view on `SpotCheck` (Pixel 10 Pro Fold):** Switching exercises or tapping **Align** renders side-by-side wireframe safe-zone boxes (`Cam 0 Main`, `Cam 1 Companion`, …) on the outer OLED screen using live local + BTLE `PoseFrame`s.
* **Directional & audio-guided cues:** Comparing the lifter's wireframe bounding box against the exercise's `requiredJoints` shows clear arrows (*"Tilt up"*, *"Step back — ankles clipped"*) and optional hands-free headphone cues (*"Companion: tilt down… locked"*) while adjusting the Pixel 5 tripod. The Pixel 5's own `#000000` OLED screen shows only dim status text (`TILT DOWN` → `READY ✓`).
* **Tripod level check:** Reads each phone's gravity/accelerometer sensor during Alignment Mode (Companion sends a tiny 2-byte `roll/pitch` BLE status packet only while aligning) to warn if a tripod is tilted >10°.
* **Auto `front` vs. `side` detection:** During the 1-second alignment lock, compares 2D shoulder span (`|leftShoulder.x - rightShoulder.x|`) to torso height in `imageLm` to auto-tag each camera as `front` or `side` without manual tapping. *(Today the estimate is only shown on screen: the phone always registers Primary as `front` and companions as side views, so place the phones that way.)*

---

## 10. User Goals, Coaching Profiles & Tracking Modes

SpotCheck never assumes goals based on gender or demographics. Every lifter explicitly configures a **Goal & Coaching Profile** (via the WebUI or a conversational onboarding flow with Qwen4), stored as account defaults on `account.preferences` and overridable per **`training_block.goal_profile`** so dashboards can correlate performance trends with each training phase:

* **Goal Weights / Priorities:** User-defined blend of `strength`, `hypertrophy`, `cardio_conditioning`, `fat_loss_recomp`, `mobility_longevity`, plus optional freeform targets (*"ski season quad endurance"*, *"half-marathon prep"*).
* **Modality Preferences:** Relative preference across free weights, machines/cables, bodyweight, and cardio/ergs.
* **Session Constraints:** Target session duration (e.g., 60 min), days/week, preferred split (`full_body`, `upper_lower`, `ppl`, `circuit`), rest-timer style.
* **Injuries & Mobility Overrides:** Feeds **both** Qwen4's exercise selection/substitutions *and* per-user `formRules` threshold overrides (e.g., relaxing squat depth cue from `95°` to `105°` for ankle/knee limitations).
* **Coaching Style:** Tone (`concise`, `encouraging`, `analytical`) and cue verbosity (`minimal`, `normal`, `detailed`).

### Measure and Protect vs. Coach Progress
The engine measures what happened and protects the lifter. The AI coach works on progress. A lifter who can't do a full pull-up yet is training, not failing, so the app must never treat partial range as bad form.

* **Safety and mechanics** (knees caving in, squatting a hinge, hard swinging): a live cue from C#.
* **Range and tempo** (squat depth, pull-up height, lowering time): saved for every rep as `min_angle`, `max_angle`, `eccentric_ms` and `concentric_ms`. Partial reps count, and live cues about them only encourage or help. *(Today this is true of `pull_up` only. `back_squat` and `romanian_deadlift` still cue depth against one fixed limit.)*
* **Personal targets** *(planned)*: range is compared with what this lifter does now and is working toward, not with a fixed ideal.
* **Trends** *(planned)*: between sets and across workouts, Qwen4 sees each rep's range and tempo plus recent sessions, so it can point out progress and suggest the next step. Today it gets only the rep count, the cues that fired, rest and fatigue.
* **Pull-up progression** *(planned)*: slow lowering, holds at the top, then band-assisted reps, toward a first full pull-up.

Limits to respect:
* **Rounded back:** the pose model has no points along the spine, so the app can't detect one and must not suggest that it does.
* **Noise:** a single rep's angle can be off by 10–20°. Judge progress on typical values over several sessions with a similar camera position.

### Non-Rep Exercise Tracking Modes
To support cardio- and mobility-heavy goals without awkward workarounds, every `ExerciseDefinition` declares a `trackingMode`:
* **`reps`** *(default)*: Standard phase-based rep state machine (squats, presses, rows, curls).
* **`duration`**: Isometric holds & mobility work (planks, wall sits, stretches) — tracks hold time + continuous posture rules (e.g., *"hips sagging"*) instead of rep cycles.
* **`cardio`**: Treadmill, rower, bike, HIIT intervals — tracks interval timers/rests and optional posture/cadence cues without forcing a rep counter.

---

## 11. Workout Pacing, Rest Timers & Fatigue Adaptation

SpotCheck uses **deterministic baselines + Qwen4 adaptation** so pacing feels like a real coach, never a nagging stopwatch:

* **Rest baselines (between sets):** C# seeds target rest from `(goal_profile, movementPattern, last_set_rpe)`—e.g., 2.5–4 min for heavy strength compounds, 1.5–2.5 min for hypertrophy compounds, 60–90 s for accessories, 30–60 s for circuits/conditioning.
* **Starting early (e.g., lifting after 60 s of a 2:00 rest):**
  * Immediately cancels the rest timer, wakes companion sensors (`SensorControl: ACTIVE`), and starts tracking—never blocks or lectures mid-setup.
  * Logs `actualRestSec` in `metrics_summary` (also directly derivable from Postgres 18 `exercise_set.set_period` gaps) *(planned: alongside the recommended rest)*.
  * **Adaptive feedback:** If the early set stayed crisp and fast, Qwen4 shortens future rest targets for the session; if early fatigue or form breakdown showed up, Qwen4 gently suggests taking closer to the full rest next set.
* **Resting longer (chatting, waiting for a rack, bathroom break):**
  * One soft chime/ducked cue at `0:00` (*"Ready when you are"*), optional single quiet reminder at `+60 s` (omitted when `verbosity == minimal`), then silence—never auto-starts a set. Companion phones stay asleep (`IDLE`).
  * **Session time-budget adaptation:** Pre-workout screen shows a 1-tap duration chip bar pre-selected to the account default (`[30m] [45m] [60m ✓] [90m] [2h] [Open]`, sent via `RegisterSessionRequest.target_duration_min` — `Open` is sent as `0`, which disables time pressure; an omitted value means 60 minutes). Brain tracks `target_duration_min - elapsed_min`, and if long rests or busy machines put the workout behind schedule, Qwen4 proactively offers between sets to superset remaining lifts, trim an accessory set, or run over.
* **Slower sets & fatigue detection:**
  * `RepStateMachine` never cuts off slow heavy lifters pausing 3–5 s between reps (e.g., deadlift resets); a set ends only on explicit `EndSet` (BT remote / button) or ~15–20 s of full inactivity / leaving frame.
  * A rep's lifting and lowering times are split at its deepest or highest point. `repCycle.concentricFirst` marks exercises that start with the lift, such as pull-ups.
  * Concentric slowdown across `exercise_rep.concentric_ms` (last rep at least 1.6× slower than the first, in sets of 3+) automatically flags `highFatigue` in `metrics_summary`, prompting Qwen4 to extend the next rest (+30–60 s) and hold weight steady.

---

## 12. Data-Driven Exercise Engine & Hot Reload

* Exercises live in [`exercises/*.json`](exercises/) (e.g., `back_squat.json`) defining `requiredEquipment`, `substituteGroup`, `requiredJoints`, geometric `metrics` (`angle3pt`, `angleToVertical`, `lateralOffset`, `symmetryDelta`), `repCycle` (`driver`, `topThreshold`, `bottomThreshold`, `concentricFirst`, `debounceFrames`, `minRepDurationMs`), and phase-aware `formRules` (`preferredAngle`, `cooldownMs`, `audioFocus`, `highlightJoints`).
* **`ExerciseCatalogWatcher`** (`IHostedService`) watches `exercises/*.json` with a **400 ms debounce**, brief `IOException` retry, atomic `Volatile` swap, and last-known-good preservation on invalid JSON. In-flight sets keep their snapshot; updated rules take effect on the next `StartSetRequest`.

---

## 13. Database Schema (PostgreSQL 18 Temporal Model)

Defined in [`db/`](db/) (`001_initial_schema.sql` plus migrations `002` and `003`). All table names are **singular** (`account`, `hub_invite`, `gym`, `account_gym`, `equipment_type`, `gym_equipment`, `training_block`, `workout_session`, `exercise_set`, `exercise_rep`) using `account_id` consistently.

* **Native PostgreSQL 18 Temporal Constraints (`btree_gist`):**
  * `training_block`: `PRIMARY KEY (account_id, block_period WITHOUT OVERLAPS)`
  * `workout_session`: `PRIMARY KEY (account_id, session_period WITHOUT OVERLAPS)`
  * `exercise_set`: `PRIMARY KEY (account_id, set_period WITHOUT OVERLAPS)` + `FOREIGN KEY (account_id, PERIOD set_period) REFERENCES workout_session`
  * `exercise_rep`: `PRIMARY KEY (account_id, rep_period WITHOUT OVERLAPS)` + `FOREIGN KEY (account_id, PERIOD rep_period) REFERENCES exercise_set`
  * *(Note: PostgreSQL 18 does not support `ON DELETE CASCADE` on `PERIOD` foreign keys; code that deletes workout history must delete reps, sets and sessions in that order.)*
* **Crash Recovery:** Live set/rep state stays in C# memory and commits atomically per completed set. Open `workout_session` rows track `last_heartbeat_at` (refreshed every minute while the phone is connected) so a startup/idle sweeper closes sessions idle for 15 minutes. If the Brain restarts mid-workout, saved sets are kept, the unfinished set is lost, and the next connection closes the old session and opens a new one.
* **Failed Saves:** each account has an ordered save queue (`WorkoutSaveQueue.cs`) that outlives the socket and the workout. If the database is unreachable, the Brain keeps finished sets and retries after 1 s, backing off to every 30 s. Retries never store a set twice, and a set that arrives after the sweeper closed its session reopens it. If the database refuses a set outright (such as a timestamp outside the workout), retrying can't help, so the Brain writes the full set to its log and moves on. The phone's Rest screen shows whether the set is saved, still being retried, or refused. **Unsaved sets are held in memory only, so restarting the Brain before the database recovers loses them.** A phone that disconnects during the outage can't reconnect until the database is back, because the Brain checks enrollment there; the saves carry on without it.
* **Shared Multi-Gym & Auto-Location (`gym` + `account_gym` + `gym_equipment`):**
  * `gym` is **shareable across users on the same Brain** (`visibility = 'hub'` by default, or `'private'` for personal/garage gyms), storing `created_by_account_id`, optional `wifi_ssid`, nullable `latitude` / `longitude`, `geofence_radius_m` (default `150 m`), and **`archived_at timestamptz`** (`db/002_gym_soft_delete.sql`) for soft-deletes so historical `workout_session` rows always preserve their gym reference. One person sets up One Rincon Gym and its machines once—everyone on the hub shares the inventory and live `out_of_order` status (`updated_by_account_id`).
  * **Canonical weight normalization:** All `exercise_set.weight_kg` rows store SI kilograms (`1 lb = 0.45359237 kg`), while Android and Web allow per-exercise / per-equipment `lb` vs `kg` display toggles so progression compares seamlessly across gyms with mixed units.
  * `account_gym` tracks per-user gym favorites, `last_visited_at`, and `personal_notes` without duplicating machines.
  * **Auto-select order:** `wifi_ssid` match → one-shot foreground GPS Haversine match → manual pick (offering a 1-tap *"Pin GPS here?"* prompt for WebUI-created gyms that have `latitude IS NULL`).
  * `gym_equipment` persists `available` vs. `out_of_order` (shared across hub users); temporary *"in use right now"* skips stay in-memory on each lifter's `WorkoutSessionContext.SessionSkippedEquipmentIds`.

### Skeleton Recordings
To tune thresholds and replay real sets, the Brain can record the raw pose frames it receives (`SkeletonRecorder.cs`). Recordings contain **skeleton coordinates only, never video**.
* **Contents:** one JSON Lines file per workout at `recordings/<UTC date>/<sessionId>.jsonl`: session and set markers, plus every `PoseFrame` from every camera, saved before processing with its arrival time.
* **Setting:** `Recording:Enabled` in `appsettings.json`, currently **on by default**. It should become opt-in before anyone else uses the hub, because movement data is sensitive.
* **Storage:** files stay on the Brain host, are gitignored, and are kept until deleted by hand.

---

## 14. Local LLM & Speech Boundary

* **LLM (`Qwen4-35B-A3B` via `llama-server`):** Split-memory MoE offload across RTX 3060 Ti (8 GB VRAM for attention/KV cache), 32 GB DDR4 (routed experts), and WD Black SN750 NVMe (`mmap` n-gram embedding table). Accessed over standard local OpenAI-compatible HTTP so models remain trivially swappable.
* **Guardrail & Tooling Boundary (Two-Tier + Optional External MCP):** Qwen4 never accesses Postgres directly. For low-latency live coaching, `SpotCheck.Brain` pre-loads a compact session snapshot (current gym's available equipment, user profile/goals/injuries, and active workout) into the system prompt and exposes in-process OpenAI-compatible function calling tools (`get_recent_history`, `update_next_set_weight`, `swap_exercise`, `mark_equipment_status`, `adjust_rule_threshold`) for on-demand lookups/mutations. An optional external **MCP server** (`ModelContextProtocol.AspNetCore`) can later wrap the exact same C# tool handlers for external AI assistants (e.g., training block authoring or log analysis).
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

## 15. Network Resilience & Offline Degradation

Gym WiFi and cellular connections frequently drop for 2–15 seconds (concrete walls, WiFi ↔ LTE handoffs). SpotCheck handles disconnects across three tiers without losing reps or leaving music stuck:

### Short Blip (1–5s jitter / packet drop)
* **Local UX unaffected:** Wireframe rendering on `SpotCheck.apk` and the local BTLE link from `SpotCheck Companion` run entirely on-device—never interrupt with modal dialogs. Every screen that uses the Brain shows a status light (green, amber, or red with an exclamation mark) that explains itself when tapped, and Live Set adds one line whenever reps aren't being counted.
* **Bounded replay + stale cue suppression:** Buffer only ~5–10s of recent `PoseFrame`s (~30–60 KB) so rep counting can catch up cleanly, while **suppressing any `CoachCue` whose `frame_ts_delta_ms` is >1.5s stale** (never speak *"Knees out!"* after the bar is racked).
* **Audio Focus safety valve:** If an `AudioCueChunk` Opus stream stalls for >1.5s before `FinalChunk`, discard the partial clip and immediately abandon Android Audio Focus so Spotify/YT Music never stays paused or ducked.

### Medium Drop (5–30s: WiFi ↔ LTE handoff or dead corner)
* **Immediate reconnect:** From *Start Workout* until *End Workout*, the phone reconnects by itself with jittered backoff (`0.5s → 1s → 2s → 4s → max 10s`), and at once when Android's `ConnectivityManager.NetworkCallback` reports a network. A 5-second ping notices a dead link within about 10 seconds. It stops only if the Brain refuses the account (`401`/`403`). If the Brain restarted during a set, the phone starts that set again there; reps counted before the restart are lost.
* **Lobby status:** The Gym Lobby checks `GET /health` every 10 seconds and shows *Brain ready* or *Can't reach Brain*. It does not connect, because connecting opens a workout.
* **Home-network permission:** Android 17 silently blocks local addresses for apps that target it, so the phone asks for `ACCESS_LOCAL_NETWORK` (the *Nearby devices* group) before using a local Brain address. A USB-forwarded `127.0.0.1` address does not need it.
* **Session resume:** `RegisterSessionRequest` reattaches the signed-in account to its in-memory `ManagedUserSession` if it was active within the last **15 minutes** (the same limit the stale-session sweeper uses); otherwise a new workout starts. A dropped socket never ends a workout; only `EndSessionRequest` or the idle limit does. After `EndSessionRequest`, the next `RegisterSessionRequest` starts a new workout with its own start time. *(`resume_session_id` is reserved in the protocol but not used yet.)*
* **Reliable control outbox:** State-changing requests (`StartSet`, `EndSet`) include `client_timestamp_ms` + `correlation_id`. The phone keeps each one until the Brain answers it and sends it again after a reconnect, so BT-remote presses during a dead zone still record accurate temporal ranges. The outbox is in memory only: ending the workout or closing the app while offline discards it.

### Extended Dead Zone (Minutes offline)
* Live wireframe framing and manual set/weight/RPE logging continue in a local Android outbox and sync when connectivity returns.
* *(Future v2 option: mirror the ~200-line deterministic `RepStateMachine` on-device as an offline fallback.)*

---

## 16. Runtime & Engineering Conventions

* **`.NET 11` Runtime Async:** All C# assemblies opt in via `<Features>$(Features);runtime-async=on</Features>` in `dotnet/Directory.Build.props` (allowing clean synchronous `async` stubs without `CS1998` overhead).
* **Strict C# Style (`.editorconfig` + `EnforceCodeStyleInBuild`):** Braces required on all control flow (`IDE0011:error`), no `var` (`IDE0008:error` — use explicit types, target-typed `new()`, collection expressions `[]`, or pattern destructuring), `this.` qualification on all instance members (`IDE0009:error`), primary constructors, and strongly typed `JsonStringEnumConverter<T>` enums instead of magic strings.
* **Angular 22 Hygiene (`typescript/spotcheck-web/`):** Zoneless change detection, **100% Signal Forms** (`@angular/forms/signals`, zero `FormsModule`/`ngModel`), TypeScript `6.0.3` with `private` template-bound component members (inputs/outputs remain `protected`/`public`) and `isolatedDeclarations` verification (`pnpm run typecheck` via `tsconfig.declarations.json`), conditional `NativeBridgeService` provided in `main.ts` only when `window.spotcheckHost` is present (`inject(..., { optional: true })`), and `SpotCheck.Brain` serving static `wwwroot/` in Release/Docker while `AngularDevProxyMiddleware` (`#if DEBUG`, excluded in Release via `<Compile Remove>`) proxies to `ng serve` in dev.
* **Line endings:** Strict `LF` across all code/config files (`.cs`, `.csproj`, `.slnx`, `.kt`, `.kts`, `.proto`, `.sql`, `.json`, `.md`, `.yml`) enforced via `.gitattributes` and `.editorconfig`.

---

## 17. Implementation Roadmap

1. **Completed (Alpha Foundation + Auth/RBAC + Onboarding + Embedded WebUI):**
   * Repo scaffold, `DESIGN.md`, `PROTOCOL.md`, Edition 2023 `control.proto` (`EXPLICIT`), 310-byte golden binary parity (C# + Kotlin `:core-protocol`).
   * `.NET 11` (`runtime-async=on`) Brain: `CameraFusion`, `RepStateMachine`, strongly typed `ExerciseDefinition` enums, `ExerciseCatalogWatcher` (400 ms hot-reload), multi-user `SessionHub`, `SpotCheck.Data` (PostgreSQL 18 `WITHOUT OVERLAPS` + `PERIOD` FKs, shared gyms with soft-delete `archived_at`, GPS Haversine auto-match, `StaleSessionSweeper`), explicit `EndSessionRequest`, session resume, save retries with status on the phone, `SkeletonRecorder`, full Gym & Equipment CRUD, Account Profile & Goals (`GET`/`PUT /api/account/me`), RBAC (`owner`/`admin`/`user`) + expiring single-use invite codes (`db/003_account_roles_and_invites.sql`, `HubAdminEndpoints`), public OIDC discovery (`GET /api/auth/config`), clean-room OIDC/JWT validator (`OidcTokenValidator` + `OidcAuthTests`), Debug-only `AngularDevProxyMiddleware`, and swappable `ICoachLlmClient`.
   * Unified Android **`SpotCheck.apk`** (`:core-protocol`, `:core-ble`, `:app`) verified live on Pixel 10 Pro Fold + Pixel 5: **Mode Picker → Pre-login Brain Setup (`GET /api/auth/config`) → OIDC PKCE (`net.openid:appauth`) + RSA-2048 OAEP / AES-GCM `BiometricTokenVault` → Hub Bootstrap (`GET /api/account/me` + `GET /api/gyms`, auto-routing `403 ACCESS_DENIED` to `/enroll`, zero hardcoded placeholder gyms)** with Companion Mode bypassing Brain setup & sign-in completely; embedded WebView (`EmbeddedWebScreen`) with origin-locked `WebViewCompat.addWebMessageListener("spotcheckHost")` token bridge, unified `☰` hamburger navigation (`gesturesEnabled = drawerState.isOpen` so the drawer never drags open accidentally), live route/theme switching, `BackHandler`, and cache-clearing Reload; 5-screen CUJ Spotter UI (with `lb`/`kg` unit toggle, set & rest timers, optional demo/instructions modal, dual Primary + Companion Alignment Mode), unified Cobalt Blue + Light/System/Dark theme, Montserrat + Google Sans typography, adaptive app icon, Rear Display Mode, privacy banner on all camera screens, BT shutter remote hook, and `0..N` BTLE companion hub with Scan Response naming + shared Brain session clock + 10 s / 25 s heartbeat watchdog.
   * **Angular 22 Zoneless + Angular Material 22 WebUI (`typescript/spotcheck-web/`):** 100% Signal Forms (`@angular/forms/signals`), `isolatedDeclarations` + `private` template bindings, real browser OIDC PKCE (`oidc-client-ts`) + `authGuard`, compact M3 (`density: -2`) Gym Builder (`/gyms`, with duplicate equipment guard & mobile responsive layout), Profile & Goals (`/profile`), Invite Enrollment (`/enroll`), and Hub Admin (`/admin`) with Light/System/Dark theme menu, `light-dark()` unclipped tooltips & snackbars (`matTooltipTouchGestures="off"` on `<mat-option>`s + `[matTooltipDisabled]="panelOpen"` on triggers), and circular Avatar menu.
   * **Designed, not built yet** (described above as part of the target design):
     * **Exercises:** `back_squat`, `romanian_deadlift` and `pull_up` have definitions. The last two were tested only on simulated movement. `plank` is a draft in `exercises/drafts/`, which the Brain doesn't read. Partial pull-ups count, and `min_angle` shows how high each one got. The `duration` and `cardio` tracking modes and freeform logging of undefined exercises are not implemented.
     * **Phone:** automatic gym selection by WiFi/GPS (the Brain's `/api/gyms/match` is ready), saving `Out of Order` / `In Use` from the workout screen, live workout plans, alignment arrows and headphone cues, tilt check, rep chimes, and recorded voice.
     * **Network:** frame replay (reps done while disconnected are not counted), stale-cue suppression, and an outbox that survives ending the workout or closing the app.
     * **HTTPS (known issue):** the Brain serves plain HTTP, although this document describes `wss://` over Tailscale. Browsers and the phone apps' web pages turn some features off on an HTTP page unless its address is `localhost`: *Pin GPS here*, *New gym* and *Add equipment* (`crypto.randomUUID`), copying an invite code, and web sign-in (`crypto.subtle`). Sign-in tokens also cross the network unencrypted.
       * Likely fix: `tailscale serve` in front of the Brain, or a reverse proxy with a certificate for an owned domain.
       * The new address must then be added to the provider's allowed redirect addresses and entered on each phone.
       * *Pin GPS here* also needs the phone apps to pass location permission on to the web page, which neither does yet.
     * **Progression coaching** (section 10): personal targets, passing each rep's range and tempo and past workouts to the coach, and the pull-up progression.
     * **Coaching:** using goals, injuries and coaching style in rules or prompts, calculated rest targets, ending a set after inactivity, LLM function calling, Opus/Piper speech, and speech-to-text.
2. **Next — End-to-End Live Workout & Voice Coaching:** Live dual-camera (tripods + BT remote) → Brain → Postgres 18 workout run; tripod tilt-level check in Alignment Mode; Push-to-Talk voice recording/STT + Opus 24–32 kb/s `AudioCueChunk` playback.
3. **Next — Web Dashboards & Program Planner (`typescript/spotcheck-web/`):** Postgres 18 temporal progress charts (e1RM, volume, depth/ROM, symmetry) and training block editor.
4. **Next — Local Debian AI Host:** Deploy `SpotCheck.Brain`, PostgreSQL 18, `llama-server` (`Qwen4-35B-A3B` with two-tier prompt context + in-process function calling, plus optional external MCP), and CPU `faster-whisper` + `Piper` TTS on the headless Debian server.
