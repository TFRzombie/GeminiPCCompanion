<#
  Builds android/build/GeminiDeck.apk with the Android SDK command-line pieces (no Android Studio or Gradle).
  Needs: a JDK 17+ and an Android SDK with "platforms;android-35" and "build-tools;35.0.0".
  Set ANDROID_HOME, or it looks in %LOCALAPPDATA%\Android\Sdk.
  The APK is signed with the fixed key kept in the repo (android/signing/deck.keystore).
#>
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android\Sdk' }
$bt = Join-Path $sdk 'build-tools\35.0.0'
$jar = Join-Path $sdk 'platforms\android-35\android.jar'
if (-not (Test-Path $jar) -or -not (Test-Path $bt)) { throw "Android SDK pieces missing. Need $jar and $bt." }
$src = Join-Path $root 'app\src\main'
$out = Join-Path $root 'build'
$tmp = Join-Path $out 'tmp'
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory -Force $tmp, "$tmp\gen", "$tmp\classes", "$tmp\dex" | Out-Null

# Manifest with the package name (Gradle normally adds it from the namespace).
$man = (Get-Content "$src\AndroidManifest.xml" -Raw) -replace '<manifest ', '<manifest package="com.geminipc.deck" '
[IO.File]::WriteAllText("$tmp\AndroidManifest.xml", $man)

& "$bt\aapt2.exe" compile --dir "$src\res" -o "$tmp\res.zip"; if ($LASTEXITCODE) { throw 'aapt2 compile failed' }
& "$bt\aapt2.exe" link -I $jar --manifest "$tmp\AndroidManifest.xml" --min-sdk-version 24 --target-sdk-version 35 `
    --version-code 14 --version-name 1.3.6 --java "$tmp\gen" -o "$tmp\base.apk" "$tmp\res.zip"; if ($LASTEXITCODE) { throw 'aapt2 link failed' }

$java = Get-ChildItem "$src\java", "$tmp\gen" -Recurse -Filter *.java | ForEach-Object FullName
& javac -source 17 -target 17 -nowarn -classpath $jar -d "$tmp\classes" @java; if ($LASTEXITCODE) { throw 'javac failed' }
$classes = Get-ChildItem "$tmp\classes" -Recurse -Filter *.class | ForEach-Object FullName
& "$bt\d8.bat" --lib $jar --min-api 24 --output "$tmp\dex" @classes; if ($LASTEXITCODE) { throw 'd8 failed' }

Push-Location "$tmp\dex"; & jar uf "$tmp\base.apk" classes.dex; Pop-Location
& "$bt\zipalign.exe" -f -p 4 "$tmp\base.apk" "$tmp\aligned.apk"; if ($LASTEXITCODE) { throw 'zipalign failed' }

$ks = Join-Path $root 'signing\deck.keystore'  # android/signing/deck.keystore
if (-not (Test-Path $ks)) {
    New-Item -ItemType Directory -Force (Split-Path $ks) | Out-Null
    & keytool -genkeypair -keystore $ks -storepass android -keypass android -alias deck -keyalg RSA -keysize 2048 -validity 10000 -dname 'CN=Gemini Deck' | Out-Null
}
$apk = Join-Path $out 'GeminiDeck.apk'
& "$bt\apksigner.bat" sign --ks $ks --ks-pass pass:android --ks-key-alias deck --out $apk "$tmp\aligned.apk"; if ($LASTEXITCODE) { throw 'apksigner failed' }
Remove-Item $tmp -Recurse -Force
Write-Host "Built $apk"
