# Changelog

## 1.3.11 - 2026-12-19

- Desktop update: the zip hash check is now required. If a release has no `GeminiPCCompanion-win-x64.zip.sha256` file, the update stops and changes nothing instead of skipping the check. The log says why.
- Settings → Updates: bold with double underscores (`__text__`) now needs a word boundary, like the other marks. Normal text like `x__y and done__` is no longer made bold; the underscores are removed instead.
- Windows app version 1.3.11; Android app 1.3.11 (version code 19).

## 1.3.10 - 2026-12-19

- README: new section **Screen burn-in protection and display look**. It says how the protection works and where to turn it off (Display → Themes & motion).
- Settings → Updates: release notes with an unmatched mark no longer damage normal text. A file name like `update_.txt` keeps its underscore, and a lone `*` between spaces (like `2 * 3`) is kept. Only marks that look like Markdown signs (`*word`, `word*`, a broken link, a single backtick) are removed.
- Burn-in protection: the picture position is written as `calc(50% - 5px)` (or `50%` at the center), not `calc(50% + -5px)`. The slow movement turns off with **Reduce motion** through the stylesheet, not an inline style.
- Windows app version 1.3.10; Android app 1.3.10 (version code 18).

## 1.3.9 - 2026-12-19

- Screen burn-in protection for the display (the PC display window and the phone): every minute the whole picture moves a few pixels in a slow loop around the center, so pixels that stay lit for hours do not burn into the screen. It is on by default.
- Turn it off in Display → Themes & motion → **Screen burn-in protection**. The layout editor preview does not move.
- Windows app version 1.3.9; Android app 1.3.9 (version code 17).

## 1.3.8 - 2026-12-19

- Desktop update: the companion now checks the SHA-256 hash of the downloaded release zip against the `GeminiPCCompanion-win-x64.zip.sha256` file in the release. If the hash does not match, it stops and changes nothing. Releases that have no hash file are not checked, and the log says so.
- Desktop update helper: before it copies the new files, it backs up the old app folder. If the file copy fails, it puts the old files back and says so in the failure notice. If the backup itself fails, nothing is copied.
- Settings → Updates: the new-commits list for `main` now asks GitHub for the newest 5 commits, so a long list (more than 250 commits) no longer hides them.
- Settings → Updates: release notes with an unmatched mark (`**bold`, a single backtick, a broken link) now show the plain text without the raw Markdown signs.
- Windows app version 1.3.8; Android app 1.3.8 (version code 16).

## 1.3.7 - 2026-12-19

- Phone over USB: the phone state and the phone APK update now pick the phone from the `adb devices -l` list itself, by model, and never use a VR headset as the phone. A Motorola phone is picked first; otherwise the first connected device that is not a headset. If only a Quest headset is connected, or the phone is asking to allow USB debugging, the app shows that notice instead of falling back to the headset.
- The auto-relaunch watch no longer writes a warning in the log when the Deck app is closed (the `pidof` check now succeeds with an empty answer).
- Windows app version 1.3.7; Android app 1.3.7 (version code 15).

## 1.3.6 - 2026-12-19

- Settings → Updates: during a Windows app update, the wait loop now stops as soon as the update helper reports a failed file copy. It shows the failure notice and turns the update button back on right away, instead of waiting about two minutes and then showing a timeout.
- Windows app version 1.3.6; Android app 1.3.6 (version code 14).

## 1.3.5 - 2026-12-19

- Phone USB display: new auto-relaunch watch. When the phone was set up with the USB cable and the Gemini Deck app is not running (for example after a crash), the companion opens the display again by itself. It checks every 10 seconds and waits 30 seconds between reopen tries. Settings stay the same.
- Windows app version 1.3.5; Android app 1.3.5 (version code 13).

## 1.3.4 - 2026-12-19

- Phone over USB: when several USB devices are connected (for example the phone and a Quest headset), the companion now picks the Motorola phone instead of the first device. If no Motorola phone is found, it uses the first device as before. One-click phone setup, phone internet, the USB display link and the phone APK update all use the picked phone.
- Settings → Updates: the Phone app section shows the device that the phone update will use, with its model and serial number.
- Windows app version 1.3.4; Android app 1.3.4 (version code 12).

## 1.3.3 - 2026-12-19

- Gemini Deck phone app: the display no longer closes after a few minutes. The app now uses software rendering for its web view. This avoids a WebView GPU crash (SIGTRAP in the `Chrome_InProcGp` thread) that closed the app on some phones, including the Motorola edge.
- Windows app version 1.3.3; Android app 1.3.3 (version code 11).

## 1.3.2 - 2026-12-19

- Settings → Updates: release notes show with light formatting. Headings and **bold** text show as bold, *italic* as italic, code in a small box, bullets with `• `, and links are clickable. No raw Markdown signs are shown.
- Settings → Updates: the phone connected state is refreshed every time the tab is opened, every time **Check again** is clicked, and after a phone install. A running update check no longer blocks that refresh.
- Android build docs and script: the keystore path is `android/signing/deck.keystore` (already correct since 1.2.3; path style made consistent).
- Windows app version 1.3.2; Android app 1.3.2 (version code 10).

## 1.3.1 - 2026-12-19

- The update progress wait in Settings → Updates uses the normal cached check, so it no longer calls GitHub with `force=true` every few seconds. It started with 1.2.2; confirmed here.
- The desktop busy lock now stays set until the companion shuts down after an update is staged. A desktop or phone update cannot start during the restart.
- Leftover update files are deleted at startup: a zip or APK left behind by a crashed update, an unpacked `app` folder in the desktop or old top-level temp folder, plus the old top-level zip from before 1.2.2. The phone APK is also deleted when a phone install throws an error.
- Dead code removed: the unused `MainInfo` record is now a tuple, the update constants are private, and three unused fields are gone (`ApkSize`, `CheckedAt` on the update answer and `Restarting` on the update result).
- Windows app version 1.3.1; Android app 1.3.1 (version code 9).

## 1.3.0 - 2026-12-19

- Settings → Updates now also checks the `main` branch of the GitHub repo. When `main` has commits after the latest release, a notice shows how many, with the newest commit titles, dates and a link to the changes on GitHub.
- New code on `main` is only reported. It has no update button and the auto update ignores it, so unbuilt code is never installed. The update buttons still appear only when a built release is out.
- Windows app version 1.3.0; Android app 1.3.0 (version code 8).

## 1.2.3 - 2026-12-18

- Settings → Updates: release notes show as plain text, with the Markdown marks removed (`#`, `**`, backticks, link syntax). Bullets keep a simple `• ` mark.
- Desktop update: if the download or unpack step fails before the helper starts, the downloaded zip and unpacked files are now deleted from the temp folder too.
- The dead `--update-child` argument filter is removed; every launch argument is passed through as it is.
- Phone APK update: the success message shows the version that the phone reports for the installed app.
- Android docs: `android/README.md` now names the fixed signing key at `android/signing/deck.keystore` instead of the old debug-key text.
- Windows app version 1.2.3; Android app 1.2.3 (version code 7).

## 1.2.2 - 2026-12-18

- The update progress poll in Settings → Updates no longer asks GitHub with `force=true`. It uses the normal cached check, so waiting for a restart does not use up GitHub's rate limit.
- The desktop update helper now checks the robocopy exit code. If the file copy fails, it writes a warning to the companion log and an `update-result.json` file. The Updates tab shows that notice, so the old version no longer restarts without a word.
- Desktop and phone updates now share one busy flag. They cannot run at the same time, and each uses its own temp subfolder (`%TEMP%\GeminiPCCompanion-update\desktop` and `...\phone`).
- Windows app version 1.2.2; Android app 1.2.2 (version code 6).

## 1.2.1 - 2026-12-18

- Desktop updater: the restart now keeps launch arguments intact. Arguments with spaces or quotes (for example `--profile "My Profile"`) no longer split into pieces. They go to the helper as Base64 JSON and are quoted again for Windows.
- Windows app version 1.2.1; Android app 1.2.1 (version code 5).

## 1.2.0 - 2026-12-18

- Settings → Updates: new **Update automatically** switch, on by default. The companion checks GitHub when it starts (after 45 seconds) and every 6 hours. When a newer Windows app release is out, it downloads the release zip, installs it and restarts by itself. Settings stay.
- Turn the switch off to keep updates manual. The **Update the Windows app** button still works either way.
- Windows app version 1.2.0; Android app 1.2.0 (version code 4).

## 1.1.1 - 2026-12-18

- Settings → Updates: the release notes show as headings, bullet points, bold text and inline code instead of raw `##` and `**` marks.
- The desktop update deletes the downloaded release zip from the temp folder when it finishes. The tiny helper script stays there until the next update.
- Windows app version 1.1.1; Android app 1.1.1 (version code 3).

## 1.1.0 - 2026-12-18

- Settings → Updates: checks the project's GitHub releases page for anything new, shows your version, the latest version and the release notes, and links to the release page. GitHub is checked when you open the tab and when you click **Check again**.
- Settings → Updates: **Update the Windows app** downloads the release zip, swaps the app files with a small helper after the companion closes, and starts it again with the same arguments. Settings and data stay.
- Settings → Updates: **Install phone APK on the phone** (or **Update phone APK**) downloads `GeminiDeck.apk` from the release and installs it on the USB phone through the same steps as one-click phone setup. If the old phone app was signed with a different key, it is removed first and the display is paired again.
- The Deck APK is now signed with the fixed key kept in the repo, so each release installs over the previous one. Android app version 1.1.0 (version code 2); Windows app version 1.1.0.

## 1.0.5 - 2026-12-18

- README: added screenshots of the mini display and the main app (dashboard, Deck control, assistant settings).
- Mini display: the Temperatures box in the default Command Center layout no longer overlaps its numbers when it sits in a short strip.
- `Start-Companion.ps1 -Publish` now copies the `docs` folder (screenshots) into `dist` too.

## 1.0.4 - 2026-12-18

- Install guide: Step 1 now installs both .NET 9 runtimes in one command (`winget install Microsoft.DotNet.SDK.9`) or links to both runtime downloads, and explains the black console window: leave it open, closing it quits the app.
- Install guide: the voice wake-word step now says to click **Save settings**; Wi-Fi setup uses the short address plus the 6-digit code; Samsung's Build number path is listed; Start with Windows notes that the folder path is remembered.
- Android README uses the real button name.

## 1.0.3 - 2026-12-18

- Rewrote the install guide as plain numbered steps with the exact button names: Windows app, phone over USB, phone over Wi-Fi, Gemini key, and optional extras (Start with Windows, PresentMon, voice, weather, Spotify, phone mobile data), plus a common-problems list.
- Added a no-build phone install section to the Android README.

## 1.0.2 - 2026-12-18

- Phone setup: adb errors are now caught, shown on the failed step (including stay-awake and rotation), and tied to that run, so the background phone refresh can't overwrite them. A failed command no longer reports OK.
- Phone setup: if Chrome is missing, the display opens in the default browser.
- `Start-Companion.ps1 -Publish` now clears `dist` first and copies the Android APK and docs into it, like the release zip.

## 1.0.1 - 2026-12-18

- Settings → Voice: choosing a microphone no longer breaks saving settings.
- Mini display: FIX buttons on the diagnosis panel now run the right fix, with a confirm step for risky fixes.
- Diagnostics: VRAM and C: drive warnings use the real numbers and no longer name a specific size or drive.
- Tools & permissions: dangerous tools (restart, shutdown) no longer show a dead "Always allow" option.
- Integrations: "Set up" links open the right page and Settings tab.
- Weather: city lookup understands every US state abbreviation, not just a few.
- Mini display: FPS help text points to the right place; the Screenshot button shows the file name.
- Removed unused code and old comments; release docs match what is published.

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
