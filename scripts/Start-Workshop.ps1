<#
.SYNOPSIS
  Démarre Unity Workshop sur Windows et ouvre le navigateur.

.DESCRIPTION
  Compile puis lance l'application web locale (http://127.0.0.1:5178, accessible uniquement depuis ce PC).
  Les données privées (configuration, profils, journaux, copies de travail) sont stockées hors du dépôt,
  dans %LOCALAPPDATA%\UnityWorkshop, sauf si -DataDir est indiqué.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\scripts\Start-Workshop.ps1
#>
[CmdletBinding()]
param(
    [int]$Port = 5178,
    [string]$DataDir,
    [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Write-Step([string]$Text) { Write-Host "» $Text" -ForegroundColor Cyan }

# 1. SDK .NET 10 (gratuit)
Write-Step "Vérification du SDK .NET 10"
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$sdks = @()
if ($dotnet) { $sdks = @(& dotnet --list-sdks 2>$null | Where-Object { $_ -match '^10\.' }) }
if ($sdks.Count -eq 0) {
    Write-Host "SDK .NET 10 introuvable. Lancez l'installateur (gratuit) puis relancez ce script :" -ForegroundColor Yellow
    Write-Host "  powershell -ExecutionPolicy Bypass -File `"$repo\scripts\Install-Workshop.ps1`""
    exit 1
}

# 2. Git
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Host "Git est introuvable. Lancez l'installateur : scripts\Install-Workshop.ps1" -ForegroundColor Yellow
    exit 1
}

# 3. Variables qui pourraient remplacer la connexion à l'abonnement Claude
$sensitive = 'ANTHROPIC_API_KEY', 'ANTHROPIC_AUTH_TOKEN', 'ANTHROPIC_BASE_URL', 'CLAUDE_CODE_OAUTH_TOKEN',
             'CLAUDE_CODE_USE_BEDROCK', 'CLAUDE_CODE_USE_VERTEX', 'CLAUDE_CODE_USE_FOUNDRY', 'AWS_BEARER_TOKEN_BEDROCK'
foreach ($name in $sensitive) {
    if ([Environment]::GetEnvironmentVariable($name)) {
        Write-Warning "$name est définie sur ce PC. Le Workshop la retire de l'environnement des agents ; supprimez-la si vous ne l'utilisez pas (Paramètres Windows > Variables d'environnement)."
    }
}

if ($DataDir) { $env:UNITY_WORKSHOP_DATA = $DataDir }
$url = "http://127.0.0.1:$Port"

# Déjà démarré (par exemple double-clic répété) : ouvrir simplement le navigateur.
try {
    $probe = Invoke-WebRequest -Uri "$url/api/state" -UseBasicParsing -TimeoutSec 2
    if ($probe.StatusCode -eq 200) {
        Write-Step "Unity Workshop tourne déjà : $url"
        if (-not $NoBrowser) { Start-Process $url }
        exit 0
    }
} catch { }

Push-Location $repo
try {
    Write-Step "Compilation"
    & dotnet build (Join-Path 'src' 'UnityWorkshop') -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué (code $LASTEXITCODE)." }

    if (-not $NoBrowser) {
        Start-Job -ScriptBlock { param($u) Start-Sleep -Seconds 4; Start-Process $u } -ArgumentList $url | Out-Null
    }
    Write-Step "Unity Workshop : $url  (Ctrl+C pour arrêter)"
    & dotnet run --project (Join-Path 'src' 'UnityWorkshop') -c Release --no-build --no-launch-profile --urls $url
}
finally {
    Pop-Location
}
