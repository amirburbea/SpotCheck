# SpotCheck Wire Protocol

On-the-wire contract for **SpotCheck** between the primary Android Coach app (`app-coach`), optional BTLE companion sensors (`app-sensor`), and the .NET 11 Brain (`SpotCheck.Brain`).

## 1. Transport & Framing

Every logical application message shares the same payload:

```text
[1 byte: MessageType][body...]
```

- **`MessageType`**: single-byte discriminant.
  - `1–100`: Client → Server control requests (Protobuf)
  - `101–200`: Server → Client control responses (Protobuf)
  - `201–255`: High-frequency binary frames or pushed server updates
- **Primary phone ↔ Brain**: Single **binary WebSocket** frame (`wss://`, Tailscale-friendly). Ping/pong keepalives detect dropped gym WiFi/cellular peers.
- **Companion sensor ↔ Primary phone**: **BTLE GATT** notification using the same compact 310-byte `PoseFrame` body (MTU 517 negotiated so each frame fits in **1 single BLE notification**).

### Authentication

Non-browser clients authenticate on WebSocket upgrade using standard `Authorization: Bearer <jwt>` (provider-neutral OIDC/JWT validated against `authentication.providers`). Browser clients or future TCP transports may use the `AuthenticateRequest` (`1`) / `AuthenticateResponse` (`101`) prelude so bearer tokens never appear in URL query strings.

Companion sensors pair directly with the primary phone over BTLE and do **not** require their own OIDC login or Tailscale session.

## 2. `MessageType` Values

| Value | Name | Direction | Body Format |
|---:|---|---|---|
| 0 | *(reserved)* | — | — |
| 1 | `AuthenticateRequest` | C→S | Protobuf |
| 2 | `RegisterSessionRequest` | C→S | Protobuf |
| 3 | `ClockSyncPing` | C→S | Protobuf |
| 4 | `StartSetRequest` | C→S | Protobuf |
| 5 | `EndSetRequest` | C→S | Protobuf |
| 6 | `EquipmentStatusRequest` | C→S | Protobuf |
| 7 | `VoiceQueryRequest` | C→S | Protobuf |
| 101 | `AuthenticateResponse` | S→C | Protobuf |
| 102 | `ErrorResponse` | S→C | Protobuf |
| 103 | `AckResponse` | S→C | Protobuf |
| 104 | `RegisterSessionResponse` | S→C | Protobuf |
| 105 | `ClockSyncPong` | S→C | Protobuf |
| 106 | `StartSetResponse` | S→C | Protobuf |
| 201 | `PoseFrame` | C→S (and BLE) | **Binary (310 B compact)** |
| 202 | `CoachCue` | S→C | Protobuf |
| 203 | `SensorControl` | S→C | Protobuf |
| 204 | `AudioCueChunk` | S→C | **Binary** (Opus 24–32 kb/s) |

## 3. Data Plane: Compact `PoseFrame` (Binary, Type `201`)

All multi-byte values are **little-endian**. Every phone transforms landmarks into **upright, subject-facing canonical coordinates** *before* encoding so the Brain never depends on display rotation, mirroring, or foldable posture.

### Layout (310 bytes total when `HAS_WORLD` is set)

| Offset | Field | Type | Bytes | Notes |
|---:|---|---|---:|---|
| 0 | `cameraSlot` | `u8` | 1 | `0` = primary Coach phone, `1..N` = companion sensors |
| 1 | `frameSeq` | `u32` | 4 | Monotonic per camera (drop/reorder detection) |
| 5 | `tsDeltaMs` | `i32` | 4 | Milliseconds since session start (clock-sync adjusted) |
| 9 | `flags` | `u8` | 1 | Bitmask (see below) |
| 10 | `targetScore` | `u8` | 1 | On-device lock confidence (`0..255` → `0.0..1.0`) |
| 11 | `aspectRatioX100` | `u8` | 1 | `round(width / height * 100)` (e.g., `75` = 3:4, `178` = 16:9) |
| 12 | `imageLm` | `33 × (u8, u8, u8)` | 99 | Normalized `x, y, visibility` quantized to `0..255` |
| 111 | `worldLm` | `33 × (i16, i16, i16)` | 198 | Hip-centered 3D `x, y, z` in **millimeters** (±32.7 m). Present when `flags & 0x02`. |
| **Total** | | | **309 B** | Fits in **1 BLE GATT notification** (`~4.6 KB/s` @ 15 fps, `~6.2 KB/s` @ 20 fps) |

*(Note: Total payload including the 1-byte `MessageType` prefix is **310 bytes** on the wire.)*

### `flags` Bitmask (`u8`)

| Bit | Name | Meaning |
|---:|---|---|
| `0x01` | `TARGET_LOCKED` | On-device multi-person tracker is locked onto the lifter |
| `0x02` | `HAS_WORLD` | `worldLm` (198 bytes) is present in this packet |
| `0x04` | `MULTI_PERSON` | Additional person(s) detected in frame (tighten outlier rejection) |
| `0x08` | `EDGE_CLIPPED` | One or more key joints near frame border |
| `0x10` | `IS_MIRRORED` | Metadata hint only; coordinates are already canonical |

## 4. Audio Plane: `AudioCueChunk` (Binary, Type `204`)

- **Tier 1 (canned form cues):** Short rule cues (*"Knees out"*, *"A little deeper"*, *"Rep 5"*) are cached locally on the primary phone and played with **0 bytes** over cellular.
- **Tier 2 (dynamic LLM/Piper speech):** Synthesized on the Brain CPU, encoded as **Opus @ 24–32 kb/s**, and streamed in `AudioCueChunk` frames:
  - Header: `cueId (u32)`, `chunkIndex (u16)`, `flags (u8: 0x01 = final chunk)`, followed by raw Opus payload bytes.
  - Primary phone respects `CoachCue.audio_focus` (`NONE` / `DUCK` / `PAUSE`) via Android `AudioManager`.

## 5. Companion BTLE GATT Characteristics (`SpotCheck Companion` ↔ `SpotCheck`)

The companion phone exposes a custom SpotCheck GATT service (MTU 517 negotiated):

* **`POSE_FRAME_NOTIFY` (Notify):** Streams the exact **310-byte `PoseFrame`** (`MessageType = 201`) in a single BLE notification. Primary rewrites `tsDeltaMs` into its session-relative monotonic clock before forwarding to the Brain.
* **`SENSOR_CONTROL_WRITE` (Write):** Receives compact mode updates (`IDLE` / `ACTIVE` / `ALIGNING` + `targetFps`).
* **`CLOCK_SYNC_RW` (Write + Notify):** 16-byte little-endian `BleClockPing(seq: u32, primaryMonoMs: i64)` → `BleClockPong(seq: u32, primaryMonoMs: i64, companionMonoMs: i64)` using `SystemClock.elapsedRealtime()`. Run 5× on connect and every ~5 minutes; Primary uses the minimum-RTT sample.
* **`ALIGN_TILT_NOTIFY` (Notify, Alignment Mode only):** 2-byte signed `int8` (`rollDeg`, `pitchDeg`) at ~5 Hz while aligning so the primary phone can show tripod level status without enlarging live `PoseFrame`s.

