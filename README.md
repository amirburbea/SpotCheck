# SpotCheck

Privacy-first, multi-camera personal training AI built around on-device pose estimation, a self-hosted C# (.NET 11) brain, PostgreSQL 18 temporal history, and optional local LLM coaching (`Qwen4-35B-A3B` via `llama-server`).

## Key Design Decisions

- **Privacy by architecture:** Android apps bind CameraX `ImageAnalysis` only (no `Preview`, no `VideoCapture`). Video frames are never displayed, cached, recorded, or uploaded—only wireframe skeletons.
- **Hub + optional sensors:**
  - **Primary phone (`app-coach`):** Runs on Pixel 10 Pro Fold (Android 14+ / `minSdk 34`), using Jetpack WindowManager **Rear Display Mode** (rear 1x camera + wireframe on outer OLED cover screen), Bluetooth headphones with Android Audio Focus (`DUCK` / `PAUSE`), optional BT shutter remote (`onKeyDown`), and single Tailscale `wss://` uplink to the brain.
  - **Optional companion sensors (`app-sensor`):** Silent, no-SIM, OLED-black nodes (e.g., Pixel 5) streaming compact 310-byte quantized `PoseFrame` packets to the primary phone over **BTLE GATT**.
- **Hybrid control & binary data plane:** `[1 byte: MessageType][body]` over binary WebSockets (see [`PROTOCOL.md`](PROTOCOL.md)). Protobuf for control plane; compact little-endian binary for high-frequency `PoseFrame` payloads.
- **Provider-neutral OIDC / JWT auth:** Clean-room validation via `authentication.providers` JSON config (works with OCI IAM Free Tier, Keycloak, Google, Okta, etc.).
- **Multi-user & multi-gym:** Isolated per-user session contexts in C#; PostgreSQL 18 `WITHOUT OVERLAPS` temporal primary keys + `PERIOD` foreign keys for clean workout history and dashboards.
- **Native + Responsive Web split:** Native Kotlin/Compose for live gym UX; responsive web pages (`typescript/` later) for progress dashboards, Gymnasium editor, and program planning.
- **Runtime Async:** All `.NET 11` projects opt in via `<Features>$(Features);runtime-async=on</Features>` in `dotnet/Directory.Build.props`.

## Repository Layout

```text
SpotCheck/
├── .gitattributes          # LF line endings everywhere (including .cs, .csproj, .slnx)
├── .editorconfig
├── .gitignore
├── global.json             # Pins .NET 11 SDK
├── README.md
├── PROTOCOL.md             # Wire framing, MessageType bands, and 310-byte PoseFrame layout
├── proto/                  # Shared protobuf definitions (buf.yaml + control.proto)
├── exercises/              # Data-driven exercise definitions & form rules (JSON)
├── db/                     # PostgreSQL 18 temporal schema & migrations
├── deploy/                 # Headless Debian docker-compose stack
├── dotnet/                 # .NET 11 solution (SpotCheck.slnx)
└── kotlin/                 # Native Android multi-module Gradle project (minSdk 34)
```

## Development Workflow

- **Windows (`D:\SpotCheck` on Dev Drive / ReFS):** Daily C# and Android development using `.NET 11 SDK` and Android Studio / `adb`.
- **Headless Debian:** Runs `llama-server` (`Qwen4-35B-A3B` split across 8 GB RTX 3060 Ti + 32 GB DDR4 + NVMe SSD), CPU `faster-whisper` + `Piper` TTS, PostgreSQL 18, and the deployed `SpotCheck.Brain` container.
