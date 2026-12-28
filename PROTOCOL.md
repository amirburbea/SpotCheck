# SpotCheck Wire Protocol

On-the-wire contract for **SpotCheck** between the primary phone (`SpotCheck.apk` in Spotter Mode), optional BTLE companion phones (the same app in Companion Mode), and the .NET 11 Brain (`SpotCheck.Brain`).

## 1. Transport & Framing

Every logical application message shares the same payload:

```text
[1 byte: MessageType][body...]
```

- **`MessageType`**: single-byte discriminant.
  - `1–100`: Client → Server control requests (Protobuf)
  - `101–200`: Server → Client control responses (Protobuf)
  - `201–255`: High-frequency binary frames or pushed server updates
- **Primary phone ↔ Brain**: Single **binary WebSocket** frame (`wss://`, Tailscale-friendly). The Brain sends a keepalive ping every 15 s and drops the connection if no reply arrives within 7 s.
- **Companion sensor ↔ Primary phone**: **BTLE GATT** notification using the same compact 310-byte `PoseFrame` body (MTU 517 requested so each frame fits in **1 single BLE notification**).

### Authentication

Non-browser clients authenticate on WebSocket upgrade using standard `Authorization: Bearer <jwt>` (provider-neutral OIDC/JWT validated against `authentication.providers`). The upgrade is refused with `401` if the token is missing or invalid, and `403` if the account isn't enrolled on the hub. The `AuthenticateRequest` (`1`) / `AuthenticateResponse` (`101`) prelude is reserved for browser clients or future TCP transports, so bearer tokens never appear in URL query strings; the Brain does not handle it yet.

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
| 8 | `EndSessionRequest` | C→S | Protobuf |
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
| 205 | `SaveStatus` | S→C | Protobuf |

Field definitions live in [`control.proto`](proto/spotcheck/v1/control.proto). **Defined but not in use yet:** `AuthenticateRequest`, `AuthenticateResponse` and `EquipmentStatusRequest` (the Brain ignores the requests), `AudioCueChunk` (never sent), and `VoiceQueryRequest` (the Brain answers its `transcript` when an LLM is enabled, but ignores `opus_audio`, and the phone doesn't send it yet).

### Workout Lifecycle

1. **`RegisterSessionRequest`** starts a workout, or resumes the account's workout if it was active within the last 15 minutes and hasn't ended. The reply carries `session_id` and `session_start_epoch_ms`, the zero point for every `tsDeltaMs`. The phone sends it on connect, and again after alignment with each camera's angle. `resume_session_id` is reserved and ignored. An omitted `target_duration_min` means 60; `0` means no limit.
2. **`StartSetRequest`** returns `StartSetResponse`, then `SensorControl` for each companion. It returns `ErrorResponse` if the exercise is unknown or the workout has ended.
3. **`PoseFrame`s** are sent during the set. Each counted rep returns at least one `CoachCue` with the updated `rep_count`. If the rep triggers no form cue, that is a silent one: `rule_id = "rep_completed"`, empty `text`, no audio focus.
4. **`EndSetRequest`** saves the set and returns `AckResponse`, then `SensorControl`, then a debrief `CoachCue` if an LLM is enabled. The acknowledgement does not confirm that the set is stored; `SaveStatus` does.
5. **`EndSessionRequest`** closes the workout and returns `AckResponse`, then `SensorControl`. A set still in progress is discarded. The next `RegisterSessionRequest` starts a new workout.

**`SaveStatus`** can arrive at any time: after a registration, after each finished set, and when a retry settles. `pending_sets` counts sets the Brain still holds and is retrying, `failed_sets` counts sets of this workout the database refused, and both at `0` means everything is saved. Several quick changes may arrive as one message with the latest values.

Closing the socket does not end a workout or cancel a save.

## 3. Data Plane: Compact `PoseFrame` (Binary, Type `201`)

All multi-byte values are **little-endian**. Every phone transforms landmarks into **upright, unmirrored canonical coordinates** *before* encoding so the Brain never depends on display rotation, mirroring, or foldable posture.

### Layout (310 bytes total when `HAS_WORLD` is set)

| Offset | Field | Type | Bytes | Notes |
|---:|---|---|---:|---|
| 0 | `cameraSlot` | `u8` | 1 | `0` = primary phone, `1..N` = companion sensors |
| 1 | `frameSeq` | `u32` | 4 | Monotonic per camera (drop/reorder detection) |
| 5 | `tsDeltaMs` | `i32` | 4 | On `wss://`: milliseconds since the Brain's `session_start_epoch_ms`. On BLE: the companion's `elapsedRealtime()` (low 31 bits), converted by the primary phone |
| 9 | `flags` | `u8` | 1 | Bitmask (see below) |
| 10 | `targetScore` | `u8` | 1 | On-device lock confidence (`0..255` → `0.0..1.0`) |
| 11 | `aspectRatioX100` | `u8` | 1 | `round(width / height * 100)` (e.g., `75` = 3:4, `178` = 16:9) |
| 12 | `imageLm` | `33 × (u8, u8, u8)` | 99 | Normalized `x, y, visibility` quantized to `0..255` |
| 111 | `worldLm` | `33 × (i16, i16, i16)` | 198 | Hip-centered 3D `x, y, z` in **millimeters** (±32.7 m). Present when `flags & 0x02`. |
| **Total** | | | **309 B** | Fits in **1 BLE GATT notification** (`~4.6 KB/s` @ 15 fps, `~6.2 KB/s` @ 20 fps) |

*(Note: Total payload including the 1-byte `MessageType` prefix is **310 bytes** on the wire. Without `worldLm` it is 112 bytes, and the Brain does not count reps from such frames.)*

### `flags` Bitmask (`u8`)

| Bit | Name | Meaning |
|---:|---|---|
| `0x01` | `TARGET_LOCKED` | On-device multi-person tracker is locked onto the lifter |
| `0x02` | `HAS_WORLD` | `worldLm` (198 bytes) is present in this packet |
| `0x04` | `MULTI_PERSON` | Additional person(s) detected in frame (tighten outlier rejection) |
| `0x08` | `EDGE_CLIPPED` | One or more key joints near frame border (supported by the Brain; not set by the Android app yet) |
| `0x10` | `IS_MIRRORED` | Metadata hint only; coordinates are already canonical |

## 4. Audio Plane: `AudioCueChunk` (Binary, Type `204`)

- **Tier 1 (short form cues):** Rule cues (*"Knees out"*, *"A little deeper"*) arrive as `CoachCue` text and are spoken by the primary phone's on-device text-to-speech, so **no audio** is sent over cellular.
- **Tier 2 (dynamic LLM/Piper speech, planned):** Until this is built, LLM replies are also spoken by on-device text-to-speech. The frame format is defined and tested. Speech will be synthesized on the Brain CPU, encoded as **Opus @ 24–32 kb/s**, and streamed in `AudioCueChunk` frames:
  - Header (7 bytes, little-endian): `cueId (u32)`, `chunkIndex (u16)`, `flags (u8: 0x01 = final chunk)`, followed by raw Opus payload bytes.
  - Primary phone respects `CoachCue.audio_focus` (`NONE` / `DUCK` / `PAUSE`) via Android `AudioManager`.

## 5. Companion BTLE GATT Characteristics (`SpotCheck Companion` ↔ `SpotCheck`)

The companion phone advertises a custom SpotCheck GATT service, and the primary phone connects and requests MTU 517. All values are **little-endian**.

The advertisement also carries manufacturer data under company ID `0xFFFF` (reserved for uses without an assigned one): a **4-byte random companion ID**, kept across app restarts and replaced when advertising starts more than 12 hours after it was created. The primary phone uses it to recognise a paired companion that returns with a new Bluetooth address. It is not a secret and does not authenticate the companion. Companions that don't send it are recognised by address only.

| Name | UUID |
|---|---|
| Service | `5907c4ec-0001-4a5b-8d10-5907c4ec0001` |
| `POSE_FRAME_NOTIFY` | `5907c4ec-0002-4a5b-8d10-5907c4ec0001` |
| `SENSOR_CONTROL_WRITE` | `5907c4ec-0003-4a5b-8d10-5907c4ec0001` |
| `CLOCK_SYNC_RW` | `5907c4ec-0004-4a5b-8d10-5907c4ec0001` |
| `ALIGN_TILT_NOTIFY` *(planned)* | `5907c4ec-0005-4a5b-8d10-5907c4ec0001` |

* **`POSE_FRAME_NOTIFY` (Notify):** Streams the exact **310-byte `PoseFrame`** (`MessageType = 201`) in a single BLE notification. Primary assigns the `cameraSlot`, moves `tsDeltaMs` onto its own `elapsedRealtime()` clock, then converts it to the Brain's session time before forwarding.
* **`SENSOR_CONTROL_WRITE` (Write):** Receives 2 bytes: `mode (u8: 0 = IDLE, 1 = ACTIVE, 2 = ALIGNING)` and `targetFps (u8)`. The app currently uses `ACTIVE` at 15 fps while aligning; `ALIGNING` is reserved.
* **`CLOCK_SYNC_RW` (Write + Notify):** 12-byte `BleClockPing(seq: i32, primaryMonoMs: i64)` → 20-byte `BleClockPong(seq: i32, primaryMonoMs: i64, companionMonoMs: i64)` using `SystemClock.elapsedRealtime()`. Sent 5× on connect, then every 2.5 seconds while idle and every 10 seconds while streaming, which also serves as the heartbeat. Primary uses the minimum-RTT sample. The primary phone treats 8 seconds of silence as a lost connection, and the companion 25 seconds. While a companion should be streaming but isn't, the primary phone pings it about every 3 seconds.
* **`ALIGN_TILT_NOTIFY` (Notify, Alignment Mode only, planned):** The UUID is reserved but the companion doesn't expose it yet. Design: 2-byte signed `int8` (`rollDeg`, `pitchDeg`) at ~5 Hz while aligning so the primary phone can show tripod level status without enlarging live `PoseFrame`s.
