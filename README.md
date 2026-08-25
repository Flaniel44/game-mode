# Game Mode

Download and launch `publish/GameMode.exe`, or build the project from source using the commands below.

A small, manual Windows 11 tray utility that temporarily reduces selected background activity, enables Windows Game Mode, switches to the High Performance power plan, and monitors CPU/GPU thermal risk. Turning Game Mode off selects the Balanced power plan, restores other settings, and reopens only applications that Game Mode closed.

## Download and compatibility

Download `publish/GameMode.exe` and run it directly. The published Windows x64 build is self-contained and does not require a separate .NET installation. Windows may show a reputation warning because community builds are not code-signed.

- Windows 11 x64 is supported. Administrator permission is requested only while applying or restoring system changes.
- Rules whose processes and services are not detected are marked `(not detected)`, left unchecked, and safely ignored.
- NVIDIA telemetry requires an NVIDIA driver with NVML. Other GPUs can still use Game Mode, but GPU sensors and NVIDIA throttle reasons will be unavailable.
- Commander Core coolant and pump telemetry is optional and appears only on supported Corsair hardware when iCUE releases the HID interface.
- CPU temperature is intentionally unavailable because the app installs no kernel monitoring driver.

## Safety model

- Game Mode is always manually toggled and never tries to detect games.
- Discord, Spotify, Hue Sync, Steam, NVIDIA services, MSI Afterburner, RTSS, Windows audio/input/security, and hardware services are never targeted.
- Docker/WSL shutdown requires confirmation because active WSL sessions and containers are terminated.
- Stopped executable paths and service state are recorded before and during changes in `%LOCALAPPDATA%\GameMode\session.json`.
- The previous Windows Game Mode registry values are recorded and restored.
- If the app is interrupted, the next launch offers recovery.
- NVIDIA thermal notifications and clock-event reasons come directly from NVML.
- Metrics are aggregated every two seconds while a compact CSV row is written every six seconds to `%LOCALAPPDATA%\GameMode\logs`.
- Each completed session produces a human-readable `.summary.txt` beside its CSV, including averages, minimums, maximums, thermal-risk duration, and NVIDIA clock-event reasons.
- Hardware monitoring uses NVIDIA's user-mode NVML interface and a read-only user-mode HID connection to the detected Corsair Commander Core. It installs no kernel sensor driver. Commander telemetry is attempted only while Game Mode is active and the iCUE shutdown rule was selected.
- Commander Core telemetry includes coolant temperature and pump RPM, with a 45°C coolant warning and a sustained sub-200 RPM pump warning. The app never writes fan curves, pump modes, lighting, or firmware settings.
- Use **Mark slowdown now** in the tray menu during or immediately after a hitch. It saves a one-second process CPU, memory, and I/O snapshot beside the thermal logs.

## Build and run

```powershell
dotnet restore .\GameMode\GameMode.csproj
dotnet build .\GameMode\GameMode.csproj -c Release
dotnet run --project .\GameMode\GameMode.csproj -c Release
dotnet publish .\GameMode\GameMode.csproj -c Release -o .\publish
```

The tray and monitoring UI runs without elevation. Windows requests administrator permission only when applying or restoring system changes. A named mutex prevents duplicate tray instances.

## Default actions

- Switch to the built-in High Performance power plan.
- Switch to Balanced when Game Mode is turned off or an interrupted session is recovered.
- Enable Windows Game Mode for the current user.
- Close Docker Desktop, its user processes, and WSL.
- Close the iCUE UI (not Corsair services), LocalSend, Adobe collaboration sync, EA Desktop, BlueBubbles, and Parsec when present.
- Stop selected third-party services and restore only services that were running before Game Mode.
- Meta/Oculus and Logitech are selected for shutdown by default. Uncheck Meta/Oculus for VR and Logitech when using the racing wheel.
- Uncheck Parsec whenever remote access is needed.
- Normal, VR, and Racing presets persist their own checkbox selections.
- The tray provides action logs, latest-session summaries, slowdown snapshots, active preset/status, and an emergency restoration command.

Review the checkboxes before every session. Save WSL/container work before selecting Docker + WSL.
