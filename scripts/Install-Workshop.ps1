<#
.SYNOPSIS
  Installe ce qu'il faut pour Unity Workshop sur Windows 11 et crée un raccourci sur le Bureau.

.DESCRIPTION
  Tout ce qui est installé est gratuit :
    - Git et le SDK .NET 10 (obligatoires), via winget ;
    - Unity Hub (facultatif, demandé), via winget ; l'éditeur Unity 6 s'installe ensuite depuis Unity Hub ;
    - Claude Code (facultatif, demandé), avec l'installateur officiel d'Anthropic. Il n'est utile que pour
      automatiser les agents ; il fonctionne avec vos abonnements Claude, sans clé API.
  Le script ne touche à aucun compte ni abonnement et n'écrit rien dans le dépôt.
  Il peut être relancé sans risque : ce qui est déjà installé est ignoré.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\scripts\Install-Workshop.ps1
  powershell -ExecutionPolicy Bypass -File .\scripts\Install-Workshop.ps1 -Yes      # sans questions (Git, .NET, raccourci)
#>
[CmdletBinding()]
param(
    [switch]$Yes,
    [switch]$NoShortcut
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Write-Step([string]$Text) { Write-Host ""; Write-Host "» $Text" -ForegroundColor Cyan }
function Ask([string]$Question, [bool]$Default = $true) {
    if ($Yes) { return $Default }
    $hint = if ($Default) { '[O/n]' } else { '[o/N]' }
    $answer = Read-Host "$Question $hint"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $Default }
    return $answer.Trim().ToLowerInvariant().StartsWith('o') -or $answer.Trim().ToLowerInvariant().StartsWith('y')
}
function Update-SessionPath {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}
function Install-WithWinget([string]$Id, [string]$Name) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Host "winget est introuvable. Installez « App Installer » depuis le Microsoft Store, ou installez $Name manuellement." -ForegroundColor Yellow
        return $false
    }
    Write-Host "Installation de $Name (winget install $Id)…"
    & winget install --id $Id --exact --source winget --accept-package-agreements --accept-source-agreements
    $ok = $LASTEXITCODE -eq 0
    Update-SessionPath
    if (-not $ok) { Write-Host "winget a renvoyé le code $LASTEXITCODE pour $Name." -ForegroundColor Yellow }
    return $ok
}

$summary = [ordered]@{}

# 1. Git
Write-Step "Git"
if (Get-Command git -ErrorAction SilentlyContinue) { $summary['Git'] = 'déjà installé' }
elseif (Install-WithWinget 'Git.Git' 'Git') { $summary['Git'] = 'installé' }
else { $summary['Git'] = 'À INSTALLER (https://git-scm.com)' }

# 2. SDK .NET 10
Write-Step "SDK .NET 10"
$hasSdk = (Get-Command dotnet -ErrorAction SilentlyContinue) -and @(& dotnet --list-sdks 2>$null | Where-Object { $_ -match '^10\.' }).Count -gt 0
if ($hasSdk) { $summary['.NET 10'] = 'déjà installé' }
elseif (Install-WithWinget 'Microsoft.DotNet.SDK.10' 'SDK .NET 10') { $summary['.NET 10'] = 'installé' }
else { $summary['.NET 10'] = 'À INSTALLER (https://dotnet.microsoft.com/download/dotnet/10.0)' }

# 3. Unity Hub
Write-Step "Unity Hub"
$hubPaths = @("$env:ProgramFiles\Unity Hub\Unity Hub.exe", "${env:ProgramFiles(x86)}\Unity Hub\Unity Hub.exe")
if ($hubPaths | Where-Object { $_ -and (Test-Path -LiteralPath $_) }) { $summary['Unity Hub'] = 'déjà installé' }
elseif (Ask "Unity Hub est introuvable. L'installer (gratuit) ?") {
    if (Install-WithWinget 'Unity.UnityHub' 'Unity Hub') { $summary['Unity Hub'] = 'installé : ouvrez-le et installez un éditeur Unity 6 (6000.0.x)' }
    else { $summary['Unity Hub'] = 'À INSTALLER (https://unity.com/download)' }
}
else { $summary['Unity Hub'] = 'ignoré' }

# 4. Claude Code (facultatif)
Write-Step "Claude Code (facultatif : automatisation des agents)"
if (Get-Command claude -ErrorAction SilentlyContinue) { $summary['Claude Code'] = 'déjà installé' }
elseif (Ask "Installer Claude Code avec l'installateur officiel (claude.ai/install.ps1) ? Inutile si vous restez en relais manuel." $false) {
    try {
        Invoke-RestMethod -Uri 'https://claude.ai/install.ps1' | Invoke-Expression
        Update-SessionPath
        $localBin = Join-Path $env:USERPROFILE '.local\bin'
        if ((Test-Path $localBin) -and ($env:Path -notlike "*$localBin*")) { $env:Path += ";$localBin" }
        $summary['Claude Code'] = if (Get-Command claude -ErrorAction SilentlyContinue) { 'installé' } else { 'installé : ouvrez un nouveau terminal pour l''utiliser' }
    }
    catch { $summary['Claude Code'] = "échec de l'installation : $($_.Exception.Message)" }
}
else { $summary['Claude Code'] = 'ignoré (relais manuel)' }

# 5. Raccourci sur le Bureau
if (-not $NoShortcut) {
    Write-Step "Raccourci sur le Bureau"
    $desktop = [Environment]::GetFolderPath('Desktop')
    $lnk = Join-Path $desktop 'Unity Workshop.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $sc = $shell.CreateShortcut($lnk)
    $sc.TargetPath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $sc.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$repo\scripts\Start-Workshop.ps1`""
    $sc.WorkingDirectory = $repo
    $sc.Description = 'Démarre Unity Workshop et ouvre le navigateur'
    $sc.IconLocation = Join-Path $env:SystemRoot 'System32\shell32.dll,43'
    $sc.Save()
    $summary['Raccourci'] = $lnk
}

# 6. Profils Claude (connexion aux abonnements)
if ((Get-Command claude -ErrorAction SilentlyContinue) -and -not $Yes) {
    Write-Step "Profils Claude"
    if (Ask "Connecter maintenant les comptes Claude des trois agents (un compte par agent) ?" $false) {
        foreach ($role in 'gameplay', 'integration', 'qa') {
            if (Ask "  Connecter le profil « $role » ?") {
                & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'New-ClaudeProfile.ps1') -Role $role
            }
        }
        $summary['Profils Claude'] = "voir ci-dessus ; puis, dans le Workshop : Connexions > Associer les sessions Claude"
    }
}

Write-Step "Récapitulatif"
foreach ($k in $summary.Keys) { Write-Host ("  {0,-15} {1}" -f $k, $summary[$k]) }
Write-Host ""
Write-Host "Pour démarrer : double-cliquez sur « Unity Workshop » (Bureau) ou sur « Unity Workshop.cmd » dans le dossier du dépôt." -ForegroundColor Green
