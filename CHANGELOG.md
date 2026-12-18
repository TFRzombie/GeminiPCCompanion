# Changelog

## 1.0.0 - 2026-12-18

First public release.

### Windows app (`GeminiPCCompanion-win-x64.zip`)

- Local companion server on `127.0.0.1:8787` with one-time code pairing and DPAPI-encrypted secrets.
- 1920×640 mini display: PC status, CPU/GPU/RAM/storage/network widgets, game sessions, FPS and frame times
  (Intel PresentMon), media controls, Windows notifications, weather, quick buttons, themes, idle clock and
  a layout editor with live preview.
- Gemini voice and text assistant: wake word (offline Windows speech recognition), tap-to-talk, spoken
  replies, and permission-checked tools for apps, games, files, media, power, scripts and diagnostics.
- Diagnostics: read-only health checks with evidence, missing-check reporting, and one-click fixes.
- Phone over USB (adb): battery, carrier and tethering status, phone-internet modes (off, backup, on), and
  one-click Gemini Deck setup with display link over the cable.
- Spotify Web API link (optional) for playlists and playlist playback; Windows media sessions work without it.
- Includes the Android app at `android/GeminiDeck.apk`, so one-click phone setup works from the unzipped release.

### Android app (`GeminiDeck.apk`)

- Full-screen, always-on WebView wrapper for the mini display. Loads the display over the USB cable
  (`adb reverse`) or a home network address.
- Keeps the screen awake, hides the system bars, stays in landscape, and asks before using the microphone.
