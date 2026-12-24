<#
.SYNOPSIS
    Publishes AI-Translate for Windows and packages a Velopack (.exe) installer plus portable .zip.
.PARAMETER Version
    SemVer version string (leading 'v' is stripped automatically, e.g. v0.1.0 -> 0.1.0).
.PARAMETER Runtime
    .NET runtime identifier (default: win-x64).
.PARAMETER Configuration
    Build configuration (default: Release).
.PARAMETER OutputDir
    Output directory relative to repository root or absolute path (default: dist/windows).
#>
[CmdletBinding()]
param(
    [string]$Version = "0.1.0",
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [string]$OutputDir = "dist/windows"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$cleanVersion = $Version.TrimStart('v', 'V')
if ($cleanVersion -notmatch '^\d+\.\d+\.\d+([-\+].+)?$') {
    throw "Invalid SemVer version '$Version'. Expected format like 0.1.0 or v0.1.0."
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$projectPath = Join-Path $repoRoot "src\AITranslate\AITranslate.Desktop\AITranslate.Desktop.csproj"
$resolvedOutput = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $repoRoot $OutputDir }
$stagingDir = Join-Path $repoRoot "dist\staging\$Runtime"

if (Test-Path $stagingDir) {
    Remove-Item -Recurse -Force $stagingDir
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
New-Item -ItemType Directory -Force -Path $resolvedOutput | Out-Null

Write-Host "==> Publishing AI-Translate $cleanVersion ($Runtime, $Configuration)..."
dotnet publish $projectPath `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:Version=$cleanVersion `
    -p:InformationalVersion=$cleanVersion `
    -o $stagingDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$mainExe = Join-Path $stagingDir "AITranslate.Desktop.exe"
if (-not (Test-Path $mainExe)) {
    throw "Expected executable not found: $mainExe"
}

# Optional code signing hook via environment variables
$signCertPath = $env:WINDOWS_SIGN_CERT_PATH
$signCertPassword = $env:WINDOWS_SIGN_CERT_PASSWORD
$vpkSignParams = $null

if (-not [string]::IsNullOrWhiteSpace($signCertPath)) {
    if (-not (Test-Path $signCertPath)) {
        throw "WINDOWS_SIGN_CERT_PATH is set but file does not exist: $signCertPath"
    }

    $signTool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($null -eq $signTool) {
        throw "WINDOWS_SIGN_CERT_PATH is set but signtool.exe was not found on PATH."
    }

    Write-Host "==> Signing AITranslate.Desktop.exe with certificate $signCertPath..."
    & $signTool.Source sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f $signCertPath /p $signCertPassword $mainExe
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe failed with exit code $LASTEXITCODE"
    }

    $vpkSignParams = "/fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f `"$signCertPath`" /p `"$signCertPassword`""
} else {
    Write-Host "==> WINDOWS_SIGN_CERT_PATH not set; producing unsigned build."
}

# Always emit portable zip fallback
$zipPath = Join-Path $resolvedOutput "AI-Translate-$cleanVersion-$Runtime-portable.zip"
if (Test-Path $zipPath) {
    Remove-Item -Force $zipPath
}
Write-Host "==> Creating portable archive: $zipPath"
Compress-Archive -Path (Join-Path $stagingDir "*") -DestinationPath $zipPath -Force

# Package Velopack installer (.exe) if vpk is installed
$vpkCmd = Get-Command vpk -ErrorAction SilentlyContinue
if ($null -ne $vpkCmd) {
    Write-Host "==> Packaging Velopack Windows installer via vpk..."
    $icoPath = Join-Path $repoRoot "src\AITranslate\AITranslate.Desktop\Assets\app-icon.ico"
    $vpkArgs = @(
        "pack",
        "--packId", "AI-Translate",
        "--packTitle", "AI-Translate",
        "--packAuthors", "EI-robot",
        "--packVersion", $cleanVersion,
        "--packDir", $stagingDir,
        "--mainExe", "AITranslate.Desktop.exe",
        "--outputDir", $resolvedOutput,
        "--runtime", $Runtime
    )
    if (Test-Path $icoPath) {
        $vpkArgs += @("--icon", $icoPath)
    }

    if (-not [string]::IsNullOrWhiteSpace($vpkSignParams)) {
        $vpkArgs += @("--signParams", $vpkSignParams)
    }

    & $vpkCmd.Source @vpkArgs
    if ($LASTEXITCODE -ne 0) {
        throw "vpk pack failed with exit code $LASTEXITCODE"
    }

    Write-Host "==> Velopack installer package complete in $resolvedOutput"
} else {
    Write-Warning "Velopack CLI (vpk) is not installed on PATH. Skipped .exe installer; portable .zip is available at $zipPath. Install via: dotnet tool install -g vpk"
}
