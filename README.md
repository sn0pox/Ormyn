# Ormyn — A Dynamic Island for Windows

Ormyn is a lightweight Dynamic Island for Windows. It lives at the top edge of your screen and shows music playback, system stats, notifications, and app shortcuts — without stealing focus.

## Releases

| Folder | Description |
|--------|-------------|
| `Ormyn v1.0 STABLE/` | Stable release. Bug-fixed, build-tested, ready for daily use. |
| `Ormyn v2.0/` | In development — modern redesign with neumorphistic UI, per-monitor islands, and Gemini AI voice integration. |

## Features

- **Music playback:** Spotify, YouTube Music, and other media apps via Windows Media Control
- **Top-edge backlight:** Gradient glow that matches your album art while music plays
- **System vitals:** CPU, RAM, battery, and network stats
- **App launcher dock:** Quick-launch your favorite apps from the island
- **Notifications:** Toast alerts for volume, brightness, clipboard, battery, and device connections
- **Game mode:** Auto Do Not Disturb when a fullscreen game is detected
- **Click-through:** The island never steals focus — clicks pass through to whatever is behind it
- **Single instance:** Only one copy runs at a time; old copies (DynamicIsland, Buddy, Natalya) are closed automatically

## Build

```cmd
cd "Ormyn v1.0 STABLE"
build.bat
```

Requires .NET 8 SDK. Output is written to `publish\win-x64\Ormyn.exe`.

## Safety & Privacy

This application is fully safe and 100% offline. It does NOT:

- Send any data to any server, cloud, or remote PC
- Collect telemetry, analytics, or usage statistics
- Create accounts, require login, or sync data
- Phone home or make outbound network requests of any kind

All PC stats (CPU, RAM, battery, network speed) are read from local Windows APIs and
displayed only on your screen. They live in memory only — nothing is written to disk
or transmitted.

The only data saved to your PC is in `%APPDATA%\Ormyn\`:
- `settings.json` — your preferences (theme, reveal duration, dock apps, etc.)
- `games.txt` — your game list for auto Do-Not-Disturb
- `crash.log` — written only if the app crashes, for local debugging

## Credits

This project was made with the assistance of:
- Claude (Anthropic)
- Manus.im
- OpenCode

## License

MIT License — see [LICENSE](LICENSE).
