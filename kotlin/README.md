# SpotCheck Android (Kotlin)

Native Android multi-module workspace (`minSdk = 34` / Android 14 for Pixel 5 compatibility, targeting latest Android 17 for Pixel 10 Pro Fold).

## Planned Modules

- `core-protocol`: Protobuf control messages + compact 310-byte `PoseFrame` binary codec (mirrors `dotnet/src/SpotCheck.Protocol`).
- `core-pose`: CameraX (`ImageAnalysis`-only, **no `Preview` / no `VideoCapture`**) + MediaPipe Pose Landmarker + multi-person target lock + clothing HSV color check.
- `core-ble`: BTLE GATT peripheral (sensor) and central (coach hub) transport for single-packet 310-byte `PoseFrame` notifications (MTU 517).
- `app-coach`: Pixel 10 Pro Fold hub app — wireframe `Canvas`, Jetpack WindowManager **Rear Display Mode**, Audio Focus (`DUCK`/`PAUSE`) for Spotify/YT Music, BT shutter remote `onKeyDown`, push-to-talk, and Tailscale `wss://` uplink to `SpotCheck.Brain`.
- `app-sensor`: Pixel 5 silent companion app — pure `#000000` OLED status screen, no SIM / no WiFi / no OIDC, Lite pose model @ `640×480` / 15–20 fps, sleeps on `IDLE`.
