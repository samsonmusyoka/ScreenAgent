<#
.SYNOPSIS
    Downloads a Vosk speech recognition model into ScreenAgent's models folder.

.DESCRIPTION
    ScreenAgent uses Vosk for offline speech-to-text. The default model is the small English model
    (vosk-model-small-en-us-0.15, about 40 MB). Extract destination:
        %APPDATA%\ScreenAgent\models\<ModelName>

.PARAMETER ModelName
    Vosk model folder name from https://alphacephei.com/vosk/models. Defaults to vosk-model-small-en-us-0.15.

.PARAMETER Destination
    Optional destination root folder. Defaults to %APPDATA%\ScreenAgent\models.

.PARAMETER Force
    Re-download even if the target folder already exists.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\get-vosk-model.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\get-vosk-model.ps1 -ModelName vosk-model-small-en-gb-0.15
#>
[CmdletBinding()]
param(
    [string]$ModelName = "vosk-model-small-en-us-0.15",
    [string]$Destination = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $env:APPDATA "ScreenAgent\models"
}

$target = Join-Path $Destination $ModelName
if ((Test-Path -LiteralPath $target) -and -not $Force) {
    Write-Host "Vosk model already present: $target"
    Write-Host "No download needed. Use -Force to download it again."
    exit 0
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null

$url = "https://alphacephei.com/vosk/models/$ModelName.zip"
$zipPath = Join-Path ([System.IO.Path]::GetTempPath()) ("$ModelName-" + [System.Guid]::NewGuid().ToString("N") + ".zip")

Write-Host "Downloading $url"
try {
    $ProgressPreference = "SilentlyContinue"
    Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing
    Write-Host "Extracting to $Destination"
    if ($Force -and (Test-Path -LiteralPath $target)) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
    Expand-Archive -LiteralPath $zipPath -DestinationPath $Destination -Force
}
finally {
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
    }
}

if (-not (Test-Path -LiteralPath $target)) {
    Write-Warning "Extraction finished but the expected folder was not found: $target"
    Write-Host "Check the contents of $Destination and point 'Vosk model folder' in ScreenAgent Settings at the extracted folder."
    exit 1
}

Write-Host ""
Write-Host "Done. Model installed at:"
Write-Host "  $target"
Write-Host ""
Write-Host "Restart ScreenAgent or save Settings to reload voice. In Settings, keep 'Speech-to-text engine' set to 'vosk'."
Write-Host "Press Ctrl+Alt+Space to start listening; press it again to stop and send."
