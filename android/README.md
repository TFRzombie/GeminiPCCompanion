# Gemini Deck (Android app)

A full-screen, always-on window onto the companion's mini display. It loads the display from the PC over
the USB cable (`http://localhost:8787/display/`, linked by the PC's **Set up** button in **Deck control**) or from a home
network address you type in. It keeps the screen on, hides the system bars, and stays in landscape.
The microphone is only used when the display asks for it (tap to talk), and Android asks you first.
Screen burn-in protection is on by default: the whole picture moves a few pixels every minute. Turn it
off in the PC app under **Display → Themes & motion → Screen burn-in protection**.

## Install it on your phone (no building)

You do not need Android Studio or any developer tool to use the app. The release zip of the
Windows app already holds a built copy of the APK.

1. Unzip `GeminiPCCompanion-win-x64.zip` on the PC and double-click `GeminiPCCompanion.exe`.
2. On the phone, turn on **USB debugging**: **Settings → About phone** → tap **Build number**
   7 times, then **Settings → System → Developer options** → turn on **USB debugging**.
3. Plug the phone into the PC with a USB data cable. On the phone, tick **Always allow from this
   computer** and tap **Allow** when asked.
4. In the PC main app, click **Deck control** in the left sidebar, then click
   **Set up (your phone's name)** in the **Set up a phone with a USB cable** box.
5. Wait about 10 seconds. The PC installs the app, opens it, and the phone shows the display.

Keep the cable plugged in while you use it. If the PC says **Waiting for a phone…**, see the
"If the phone is not found" list in the main README.

## Build it on Windows (no Android Studio)

1. Install a JDK 17 or newer (`java -version` should work in a terminal).
2. Get the Android SDK command-line tools from
   https://developer.android.com/studio#command-line-tools-only and unzip them to
   `%LOCALAPPDATA%\Android\Sdk\cmdline-tools\latest` (so `...\latest\bin\sdkmanager.bat` exists).
3. In PowerShell, install the two pieces the build needs and accept the license:

   ```powershell
   & "$env:LOCALAPPDATA\Android\Sdk\cmdline-tools\latest\bin\sdkmanager.bat" "platforms;android-35" "build-tools;35.0.0"
   ```

4. Build:

   ```powershell
   powershell -ExecutionPolicy Bypass -File android\build-apk.ps1
   ```

   The APK lands in `android\build\GeminiDeck.apk`, signed with the fixed key kept in the repo at
   `android/signing/deck.keystore`, so each release installs over the old app.

5. Plug the phone in and press **Deck control → Set up a phone with a USB cable → Set up** in the PC app.
   It finds the APK, installs it, and opens the display in it. (Or install by hand:
   `adb install -r android\build\GeminiDeck.apk`.)

## Build it with Android Studio or Gradle

Open the `android` folder in Android Studio, or run `gradle -p android assembleRelease` with Gradle 8.11.
Copy `android/app/build/outputs/apk/release/app-release.apk` to `android/build/GeminiDeck.apk` so the PC
app can find it.

The release zip of the Windows app already holds a built copy at `android/GeminiDeck.apk`, so one-click
phone setup works without building anything.
