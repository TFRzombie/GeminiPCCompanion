# Gemini PC Companion

A Windows companion app, a 1920×640 mini command-center display, and a Gemini voice/text assistant
that can see and control this PC through a reviewed, permission-checked set of tools.

## What it looks like

**The mini display (1920×640)** in its default Command Center layout. On a phone it fills the
screen in landscape:

![Mini display in the Command Center layout](docs/screenshots/display.png)

**The main app:** the dashboard, Deck control for the phone, and the assistant settings.

![Main app: dashboard](docs/screenshots/app-dashboard.png)

| Deck control | Settings |
| --- | --- |
| ![Deck control: phone over USB, mobile data backup, one-click phone setup](docs/screenshots/app-deck-control.png) | ![Settings: Gemini API key, model, creativity](docs/screenshots/app-settings.png) |

*(Pictures are of a real PC. The Wi-Fi name and the Windows user name are hidden.)*

## Install it: step by step

Do the steps in order. You do not need to know how to code. Step 1 is the only step you must do.
Steps 2 to 4 show the display on a phone and turn on the assistant. Step 5 is optional extras.

**What you need:** a Windows 10 or 11 PC (64-bit). For the USB phone way (Step 2): an Android phone
and a USB cable that sends data. For the Wi-Fi phone way (Step 3): any phone or tablet with a web
browser, on the same home Wi-Fi as the PC. For the assistant (Step 4): a free Google account.

### Step 1: Install the Windows app

1. Open the [Releases page](https://github.com/TFRzombie/GeminiPCCompanion/releases/latest).
2. Under **Assets**, click **GeminiPCCompanion-win-x64.zip**. Your browser downloads the file.
3. Open your **Downloads** folder. Right-click the zip file and click **Extract All…**, then click
   **Extract**. Do not run the app from inside the zip.
4. Open the new folder (it is called `GeminiPCCompanion-win-x64`). You should see
   `GeminiPCCompanion.exe`, `README.md`, and the folders `wwwroot`, `android`, and `docs`.
   Tip: move this folder to where you will keep it (for example `Documents`) before you use
   **Start with Windows** in Step 5.
5. Double-click **GeminiPCCompanion.exe**.
   - If Windows shows **"Windows protected your PC"**: click **More info**, then **Run anyway**.
     The app has no paid certificate, so Windows asks once.
   - If a black window opens and closes at once, or you see a message about **.NET**: your PC is
     missing the free Microsoft .NET 9 runtimes. Press the Windows key, type `cmd`, press Enter.
     In the black window type this and press Enter:

     ```
     winget install Microsoft.DotNet.SDK.9
     ```

     Wait for it to finish. If `winget` is not found, open https://dotnet.microsoft.com/download/dotnet/9.0,
     download and install both **.NET Desktop Runtime 9** and **ASP.NET Core Runtime 9** (Windows x64).
     Then double-click `GeminiPCCompanion.exe` again.
6. Two things open on the PC:
   - A **black window** with a few lines of text, for example "Gemini PC Companion running at
     http://127.0.0.1:8787". This is the app's message window. Leave it open; you can minimize it.
     Closing the black window quits the app.
   - Your **web browser** with the main app. You can close the browser tab at any time; the app
     keeps running.
7. The app also puts an icon in the **system tray**: the small icons near the clock at the bottom
   right. If you do not see it, click the **^** arrow next to the clock.
8. Right-click the tray icon to open its menu. You will use it again:
   - **Open main app**: the page with all the settings.
   - **Open mini display window**: the 1920×640 display in its own window. Press **F11** for full screen.
   - **Show pairing code**: a 6-digit code, if a browser or phone asks for one.
   - **Open data folder**: where the app keeps its files.
   - **Quit**: closes the app (the black window closes too).
   Double-clicking the tray icon also opens the main app.

That is the whole Windows install. Nothing else to download for the PC.

### Step 2: Put the display on your phone with a USB cable (easiest for Android)

You need the PC app running (Step 1), an Android phone, and a USB data cable. The cable that came
with the phone usually works.

1. On the phone, open **Settings → About phone**. Tap **Build number** 7 times. (On Samsung phones
   it is under **Settings → About phone → Software information → Build number**.) If the phone
   asks for your PIN or pattern, type it. A small message says "You are now a developer".
2. On the phone, open **Settings → System → Developer options**. (The menu name is a little
   different on each phone; look under **System** or **Advanced**.) Turn on **USB debugging**.
3. Plug the phone into the PC with the USB cable. Look at the phone screen. A box asks
   **Allow USB debugging?** Tick **Always allow from this computer** and tap **Allow**.
   If no box shows up, pull down the phone's top bar, tap the "Charging this device via USB"
   message, and choose **File transfer** (not "Charging only").
4. On the PC, open the main app. In the left sidebar click **Deck control**. Find the box
   **Set up a phone with a USB cable**.
5. Click the button **Set up (your phone's name)**. If the button says **Waiting for a phone…**,
   the PC cannot see the phone yet. See the list below.
6. Wait about 10 seconds. Six green ✓ lines appear:
   - Phone connected by USB
   - Display link over the USB cable
   - Screen stays on while charging
   - Landscape, rotation locked
   - Deck app installed
   - Display opened and paired

   The phone now shows the display, turned sideways. The button did all of it: installed the
   Gemini Deck app from the `android` folder, linked the phone to the PC, set the screen to stay
   on, and paired it. Nothing goes over the internet.
7. Keep the cable plugged in while you use the display. The phone charges at the same time.

**If the phone is not found:**

- Unlock the phone and look at it. Tap **Allow** if it asks about USB debugging again.
- Try another USB cable or another USB port on the PC. Some cables only charge and cannot send data.
- On the phone, pull down the top bar, tap the USB message, and choose **File transfer**.
- The PC needs a free Google tool called **adb** to talk to the phone. If the **Deck control** page
  says adb is not installed: press the Windows key, type `cmd`, press Enter, type
  `winget install Google.PlatformTools` and press Enter. Then unplug the phone, plug it in again,
  and go back to step 4.
- If a line shows **!** with a reason, read the reason, fix it, and click **Set up** again.

### Step 3: Put the display on your phone over Wi-Fi (no cable)

Use this if you want the phone free of the cable. The phone and the PC must be on the same home
Wi-Fi. This only works on your own home network, never from the internet.

1. On the PC main app, click **Deck control** in the sidebar. Find the box
   **Or connect a phone over Wi-Fi**.
2. In **1 · Let your phone reach this PC**, click **Turn on Wi-Fi access**.
   - If Windows shows a firewall question, tick **Private networks** (not Public) and click
     **Allow access**.
   - The app restarts itself. The page comes back in about 5 seconds. The black window stays open
     during the restart.
3. In **2 · Open it on your phone** you now see a short address like
   `http://192.168.1.17:8787/display/` and a 6-digit code. The numbers will be different on your PC.
4. On the phone (on the same Wi-Fi), open **Chrome** (on an iPhone, **Safari**). Type the short
   address into the address bar and press Go. The page asks for a code: type the 6-digit code from
   box 2 and tap **Pair**. The display opens on the phone. (The longer link in box 2, with the code
   inside it, also works if you type all of it.)
5. Optional: tap the browser menu (**⋮**) → **Add to Home screen**. Open the icon from the home
   screen and turn the phone sideways. It fills the whole screen with no browser bars.
6. The code works once, and the code changes every 15 minutes. If it stops working, look at
   **Deck control** again for a new address and code.
7. To turn it off later: **Deck control** → **Turn Wi-Fi access off**. The app restarts again and
   only this PC can open the display.

### Step 4: Add your free Gemini key (for the assistant)

The display, the monitoring and the mini display tools work without a key. The assistant (the chat
page and voice commands) needs a free Google Gemini key.

1. In the main app sidebar, click **Keys & connections**.
2. In the **Google Gemini (the assistant)** box, click **Get a free key**. A new tab opens
   https://aistudio.google.com/apikey. Sign in with your Google account.
3. Click **Create API key**. If it asks for a project, pick one or choose to create one.
   Click the key text to copy it.
4. Go back to the main app tab. Paste the key into the box that says
   **Paste your Gemini API key**, then click **Save**.
5. Click **Test connection**. When it says **Working. … answered "…"** you are done.

The key is stored encrypted on this PC and is sent only to Google's Gemini API.

### Step 5: Optional extras (do any or none)

**Start with Windows**
1. First put the app folder where you will keep it for good, because Windows remembers the path
   to `GeminiPCCompanion.exe`.
2. Sidebar → **Settings** → tab **Startup**.
3. Tick **Start with Windows**. That is all; it saves by itself. Next time you sign in to Windows,
   the app starts by itself (a black window and the tray icon). Untick it to stop that.

**FPS numbers for games (PresentMon)** — free
1. Sidebar → **Diagnostics**.
2. Click **Run diagnostics** and wait for the report.
3. Find the PresentMon or FPS item and click **Install PresentMon**. It installs for you; no admin
   password is needed.
4. Start a game. FPS, 1% lows and frame times show on the display.
5. If the game runs and FPS still does not show: quit the app from the tray (**Quit**), then
   right-click `GeminiPCCompanion.exe` → **Run as administrator**. Windows only gives game frame
   data to admin apps.

**Voice (talking to the assistant)**
1. Tap to talk works right away with your normal microphone: sidebar → **Assistant** → click
   **Tap to talk** and speak. The display also has a mic button for it.
2. For hands-free: sidebar → **Settings** → tab **Voice** → tick **Listen for a wake phrase** →
   click **Save settings** at the top right of the page. (The **Test voice** button also saves.)
   Then say "hey computer" and watch the display: the assistant box shows **Listening…** while it
   hears you, then answers out loud. You can type your own phrase in **Wake phrases**. The default
   "hey google" may also wake Google speakers or phones nearby, so "hey computer" works better.
3. If the wrong microphone is used, pick yours in **Microphone**, then click **Save settings** again.

**Weather**
1. Sidebar → **Keys & connections**.
2. In the **Weather** box, type your city and click **Save**. No key is needed.

**Spotify (optional)**
1. Play, pause, skip and album art already work through Windows media controls, with nothing to set up.
2. For playlists: follow the short text in **Keys & connections → Spotify**. You make a free app on
   Spotify's developer page once, copy the Redirect URI shown there, paste the Client ID back, and
   click **Auto-connect Spotify**. Control from Spotify's API needs Spotify Premium.

**Screen burn-in protection and display look**
1. Screen burn-in protection is on by default. Every minute the whole picture on the display (the PC
   window and the phone) moves a few pixels in a slow loop, so pixels that stay lit for hours do not
   burn into the screen. The layout editor preview does not move.
2. To turn it off, open sidebar → **Display** → **Themes & motion** and clear **Screen burn-in
   protection**. Layout, theme, background, clock and other display settings are on the same page
   and in **Layout editor**.

**Updates for the Windows app and the phone app**
1. Sidebar → **Settings** → tab **Updates**. The app checks your GitHub releases page for anything new
   and shows the release notes. Click **Check again** to check once more. It also checks the `main`
   branch: new commits after the latest release are listed there, but they are not built yet, so the
   app only tells you about them and never installs them. Wait for a release to get that code.
2. **Update automatically** is on by default. The companion checks when it starts and every 6 hours,
   downloads a newer Windows app release and restarts to finish the update. Turn the switch off to
   keep updates manual.
3. If a newer version exists, click **Update the Windows app**: it downloads the release zip,
   replaces the app files and restarts the companion. Your settings stay.
4. To update the phone app, plug the phone in by USB and click **Install phone APK on the phone**
   (or **Update phone APK**): it downloads `GeminiDeck.apk` from the release and installs it on the
   phone, then opens and pairs the display again.

**Use your phone's mobile data on the PC (optional, Android over USB)**
1. Plug the phone in by USB and open **Deck control**.
2. In **Phone internet for the PC → Use the phone's mobile data**, click **Backup** (turns on by
   itself when your Wi-Fi internet goes down) or **Always on**.
3. This uses your phone plan's data. Some plans limit hotspot data.

### If something goes wrong

- **Double-clicking the exe does nothing, a black window flashes and closes, or Windows mentions
  .NET:** your PC is missing the .NET 9 runtimes. Install them as in Step 1
  (`winget install Microsoft.DotNet.SDK.9`, or both runtimes from the download page). Then
  double-click `GeminiPCCompanion.exe` again.
- **I closed the black window and the app is gone:** the black window is part of the app. Start
  `GeminiPCCompanion.exe` again and leave the black window open (minimize it).
- **I closed the main app page. How do I open it again?** Right-click the tray icon near the clock
  → **Open main app**. If the icon is hidden, click the **^** arrow next to the clock. You can also
  open http://127.0.0.1:8787 in your browser; it asks for a code, which is in the tray menu under
  **Show pairing code**.
- **The phone says "Waiting for a phone…":** see the list at the end of Step 2 (unlock the phone,
  tap **Allow**, try a data cable, install adb with `winget install Google.PlatformTools`). Then
  click **Set up** again.
- **The Wi-Fi link will not open on the phone:** check the phone is on the same Wi-Fi as the PC.
  On Windows, allow the app on **Private** networks: Windows Security → Firewall & network
  protection → Allow an app through firewall. Turn Wi-Fi access off and on again.
- **No FPS numbers:** install PresentMon from **Diagnostics** (see Step 5). If a game is running and
  FPS still does not show, start the app as administrator.
- **The assistant says it needs a key:** add your free key (Step 4).
- **The phone display stops when I unplug the cable:** that is how the USB way works. Plug the
  cable back in, click **Set up** again, or use the Wi-Fi way (Step 3).
- **The phone screen goes dark:** tap the phone once. It keeps the screen on while charging; check
  the cable is in and that Step 2 finished with all green ✓ lines.
- **How do I close the app?** Right-click the tray icon → **Quit**. To start it again, double-click
  `GeminiPCCompanion.exe`.

## Build from source (for developers)

If you have the .NET 9 SDK, run this in PowerShell in the project folder:

```powershell
.\Start-Companion.ps1
```

The first run builds the app. `.\Start-Companion.ps1 -Publish` makes a standalone copy in `.\dist`
(with the docs and `android\GeminiDeck.apk`) that runs without the SDK. `.\Start-Companion.ps1 -Background`
starts it in the tray only.

The Android app can be rebuilt with `android\build-apk.ps1`; see `android/README.md`.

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

Everything runs at `http://127.0.0.1:8787` on this PC. Other devices on your Wi-Fi can't reach it
unless you turn on Wi-Fi access (Step 3). It is never exposed to the internet.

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
- FPS needs PresentMon (see Step 5). Without it the FPS widget says unavailable.
- Notifications are read from Windows' own notification store, so only apps that post Windows
  notifications appear (Discord, Steam, Spotify and most others do). Apps with notifications turned
  off in Windows won't show.
- The app opens a small black console window while it runs; closing it stops the app.
- The Gemini Deck Android app lives in `android/` (build it with `android/build-apk.ps1`, or use the
  copy inside the Windows release zip). Any phone or tablet browser can also show the display once
  Wi-Fi access is on.
