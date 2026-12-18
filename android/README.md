# Gemini Deck (Android app)

A full-screen, always-on window onto the companion's mini display. It loads the display from the PC over
the USB cable (`http://localhost:8787/display/`, linked by the PC's **Set up phone** button) or from a home
network address you type in. It keeps the screen on, hides the system bars, and stays in landscape.
The microphone is only used when the display asks for it (tap to talk), and Android asks you first.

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

   The APK lands in `android\build\GeminiDeck.apk`, signed with a local debug key made on first build.

5. Plug the phone in and press **Deck control → Set up a phone with a USB cable → Set up** in the PC app.
   It finds the APK, installs it, and opens the display in it. (Or install by hand:
   `adb install -r android\build\GeminiDeck.apk`.)

## Build it with Android Studio or Gradle

Open the `android` folder in Android Studio, or run `gradle -p android assembleRelease` with Gradle 8.11.
Copy `android/app/build/outputs/apk/release/app-release.apk` to `android/build/GeminiDeck.apk` so the PC
app can find it.

## On GitHub

`.github/workflows/android.yml` builds the APK on every push that touches `android/` and attaches it to the
run as `GeminiDeck-apk`, so people can download it without building.
