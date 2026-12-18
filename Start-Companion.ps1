# Builds (first time or after code changes) and starts Gemini PC Companion.
#   .\Start-Companion.ps1              build if needed, start, open the main app
#   .\Start-Companion.ps1 -Background  start in the tray only
#   .\Start-Companion.ps1 -Publish     make a standalone build in .\dist (no SDK needed to run it)
param([switch]$Background, [switch]$Publish, [switch]$Rebuild)
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'src\Companion\Companion.csproj'

if ($Publish) {
    $dist = Join-Path $PSScriptRoot 'dist'
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    dotnet publish $proj -c Release -r win-x64 --self-contained false -o $dist
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    Remove-Item (Join-Path $dist '*.pdb') -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $PSScriptRoot 'README.md'), (Join-Path $PSScriptRoot 'CHANGELOG.md') $dist
    $docs = Join-Path $PSScriptRoot 'docs'
    if (Test-Path $docs) { Copy-Item $docs $dist -Recurse }
    $apk = Join-Path $PSScriptRoot 'android\build\GeminiDeck.apk'
    if (Test-Path $apk) { New-Item -ItemType Directory -Force (Join-Path $dist 'android') | Out-Null; Copy-Item $apk (Join-Path $dist 'android\GeminiDeck.apk') }
    else { Write-Warning 'android\build\GeminiDeck.apk is missing: phone setup will open the display in a browser instead of installing the Deck app.' }
    Write-Host "Published to $dist\GeminiPCCompanion.exe"
    return
}

$exe = Join-Path $PSScriptRoot 'src\Companion\bin\Release\net9.0-windows10.0.19041.0\GeminiPCCompanion.exe'
if ($Rebuild -or -not (Test-Path $exe)) {
    if (Get-Process GeminiPCCompanion -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
        Write-Host 'Quit the companion from its tray icon first, then run this again.'; return
    }
    dotnet build $proj -c Release -nologo -v q
}
if ($Background) { Start-Process -FilePath $exe -ArgumentList '--background' -WorkingDirectory (Split-Path $exe) }
else { Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) }
Write-Host 'Gemini PC Companion started. It lives in the system tray (right-click it for the pairing code).'
