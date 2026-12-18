ORMYN v1.0 STABLE — SIMPLE WINDOWS BUILD

1. Extract the complete folder.
2. Install the .NET 8 SDK on Windows.
3. Double-click build.bat.
4. The executable is written to publish\win-x64\Ormyn.exe.

The dependencies folder contains the NuGet packages used by the project. The build script restores from that folder first and uses NuGet.org as a fallback. The resulting executable is framework-dependent and requires the .NET 8 Desktop Runtime.

════════════════════════════════════════════════════════════════════════════════
SAFETY & PRIVACY (READ FIRST)
════════════════════════════════════════════════════════════════════════════════

This application is fully safe and 100% offline. It does NOT:

- Send any data to any server, cloud, or remote PC
- Collect telemetry, analytics, or usage statistics
- Create accounts, require login, or sync data
- Phone home or make outbound network requests of any kind

All PC stats (CPU, RAM, battery, network speed) are read from local Windows APIs
and displayed only on your screen. They live in memory only — nothing is written
to disk or transmitted.

The only data saved to your PC is in %APPDATA%\Ormyn\:
- settings.json — your preferences (theme, reveal duration, dock apps, etc.)
- games.txt — your game list for auto Do-Not-Disturb
- crash.log — written only if the app crashes, for local debugging

The "Start with Windows" option writes a single registry value under
HKCU\Software\Microsoft\Windows\CurrentVersion\Run (user-controlled, removable).

════════════════════════════════════════════════════════════════════════════════
CREDITS
════════════════════════════════════════════════════════════════════════════════

This project was made with the assistance of:
- Claude (Anthropic)
- Manus.im
- OpenCode

════════════════════════════════════════════════════════════════════════════════
