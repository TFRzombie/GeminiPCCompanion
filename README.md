# Gemini PC Companion

A Windows companion app, a 1920×640 mini command-center display, and a Gemini voice/text assistant
that can see and control this PC through a reviewed, permission-checked set of tools.

## Download

Get the latest builds from the [Releases page](../../releases/latest):

- **GeminiPCCompanion-win-x64.zip**: the Windows app. Unzip it and run `GeminiPCCompanion.exe`
  (needs the .NET 9 Desktop Runtime). It includes the Android app at `android\GeminiDeck.apk` for
  one-click phone setup.
- **GeminiDeck.apk**: the Android mini-display app on its own. Sideload it on a phone or tablet.

## Run it

```powershell
.\Start-Companion.ps1
```

The first run builds the app (needs the .NET 9 SDK). The companion lives in the
system tray. Right-click the tray icon for:

- **Open main app**: settings, layout editor, chat, games, diagnostics, history.
- **Open display window**: the mini display in its own borderless window. Drag it onto the 6"×2"
  screen and press F11 for full screen.
- **Show pairing code**: a 6-digit code to pair a new browser or screen.

Everything runs at `http://127.0.0.1:8787`. Other devices on your Wi-Fi can't reach it unless you
turn on Settings → Network → "Allow other devices on Wi-Fi". It is never exposed to the internet.

## First-time setup

1. **Gemini API key**: get one at https://aistudio.google.com/apikey, then paste it in the main app
   under Settings → AI and press Save key, then Test connection. The key is encrypted with Windows
   DPAPI for your account and only ever sent to Google's Gemini API.
2. **Voice**: Tap to talk works right away with your default microphone. The wake word is off by
   default; turn it on in Settings → Voice. Detection runs offline with Windows speech recognition.
   "Hey Google" also wakes Google devices nearby, so a phrase like "hey computer" may work better.
3. **Spotify (optional)**: now playing, album art and play/pause/skip already work through Windows
   media controls. For playlists, create an app at https://developer.spotify.com/dashboard with
   redirect URI `http://127.0.0.1:8787/api/spotify/callback`, paste its Client ID in Media & Spotify,
   then Connect. Playback control through Spotify's API needs Premium.
4. **FPS (optional)**: FPS, 1% lows and frame times come from Intel PresentMon. Put `PresentMon.exe`
   in `%APPDATA%\GeminiPCCompanion\tools\` (or set its path in Settings → Games). Reading frame data
   needs the companion to run as administrator, or your account in the "Performance Log Users" group.
5. **Start with Windows**: Settings → Startup.

## What's in the project

```
src/Companion/
  Program.cs            host, security middleware, pairing, WebSocket, tray
  Api.cs                local REST API used by the display and main app
  Core/                 config + encrypted secrets, logs, execution history, hub, pairing
  Win/                  Windows native calls
  Monitoring/           CPU, RAM, disks, network, ping/jitter/loss, GPU (nvidia-smi), processes
  Games/                Steam/Epic/Xbox/folder library, launch, session tracking, PresentMon FPS
  Integrations/         media sessions + volume, Spotify Web API, Windows notifications, weather, Start menu apps
  Assistant/            Gemini client, tool registry with permissions/approvals, built-in tools
  Diagnostics/          read-only health checks with evidence, approved fixes with verification
  Voice/                wake word, recording, text-to-speech
  wwwroot/display/      mini display (widgets, expanded panels, clock, notifications)
  wwwroot/app/          main app
  wwwroot/shared/       shared client core, themes, icons
android/                Gemini Deck Android app (full-screen wrapper for the mini display)
```

Data lives in `%APPDATA%\GeminiPCCompanion\`: `config.json`, `secrets.dat` (encrypted),
`history.jsonl` (every tool run, approval and refusal), `companion.log`, `reports\`,
`approved-scripts\`, `tools\`.

## Safety model

- The assistant acts only through registered tools. It never runs free-form shell commands.
- Each tool is Safe, Confirm or Dangerous. Confirm tools ask before running when the assistant
  starts them; Dangerous tools (restart, shut down) always ask, with a 60-second cancel window.
  You can change any tool to always allow, always ask, or blocked in Tools & permissions.
- Approvals appear on the mini display and in the main app, and expire after 60 seconds.
- The assistant cannot edit the app, write scripts or install tools. It can run PowerShell scripts
  that you put in `approved-scripts\`, and each run asks first.
- When you ask for something no tool can do, it says so and logs the request under Tools &
  permissions → Missing capabilities.
- Audio goes to Gemini only after the wake word or Tap to talk; the display shows when the mic is on.

## Known limits

- CPU package temperature needs administrator rights; without them the display shows the ACPI
  thermal zone and labels it as such.
- FPS needs PresentMon (see above). Without it the FPS widget says unavailable.
- Notifications are read from Windows' own notification store, so only apps that post Windows
  notifications appear (Discord, Steam, Spotify and most others do). Apps with notifications turned
  off in Windows won't show.
- The Gemini Deck Android app lives in `android/` (build it with `android/build-apk.ps1`, or use the
  copy inside the Windows release zip). Any phone or tablet browser can also show the display once
  LAN access is on.
