<#
.SYNOPSIS
  Crée et connecte le profil Claude Code d'un agent (un abonnement par agent).

.DESCRIPTION
  Chaque agent a son propre dossier CLAUDE_CONFIG_DIR. La connexion se fait avec la commande officielle
  « claude auth login --claudeai » (abonnement Claude, jamais la Console à l'usage), dans une session
  PowerShell dont les variables ANTHROPIC_* et CLAUDE_CODE_* ont été retirées.

  Pendant la connexion, le navigateur s'ouvre : connectez-vous avec le compte Claude dédié à CET agent.
  Si le navigateur est déjà connecté à un autre compte, utilisez une fenêtre privée ou déconnectez-vous d'abord.

  Rien n'est écrit dans le dépôt. Les identifiants restent dans le dossier du profil.

.EXAMPLE
  .\scripts\New-ClaudeProfile.ps1 -Role gameplay
  .\scripts\New-ClaudeProfile.ps1 -Role integration -Email compte2@exemple.fr
  .\scripts\New-ClaudeProfile.ps1 -Role qa -StatusOnly
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('gameplay', 'integration', 'qa')]
    [string]$Role,
    [string]$Email,
    [string]$ProfilesRoot = (Join-Path $env:LOCALAPPDATA 'UnityWorkshop\claude-profiles'),
    [switch]$StatusOnly
)

$ErrorActionPreference = 'Stop'
$labels = @{ gameplay = 'Claude 1 (Gameplay)'; integration = 'Claude 2 (Intégration Unity)'; qa = 'Claude 3 (QA)' }
$dir = Join-Path $ProfilesRoot $Role

if (-not (Get-Command claude -ErrorAction SilentlyContinue)) {
    Write-Host "Claude Code est introuvable. Installez-le avec la méthode officielle (https://code.claude.com/docs), puis relancez ce script." -ForegroundColor Yellow
    exit 1
}

New-Item -ItemType Directory -Force -Path $dir | Out-Null

# Environnement propre pour cette session uniquement.
Get-ChildItem Env: | Where-Object { $_.Name -like 'ANTHROPIC_*' -or $_.Name -like 'CLAUDE_CODE_*' } |
    ForEach-Object { Remove-Item -LiteralPath "Env:$($_.Name)" }
$env:CLAUDE_CONFIG_DIR = $dir

if (-not $StatusOnly) {
    Write-Host ""
    Write-Host "Connexion de $($labels[$Role])" -ForegroundColor Cyan
    Write-Host "Dossier du profil : $dir"
    Write-Host "Le navigateur va s'ouvrir : connectez-vous avec le compte Claude réservé à cet agent." -ForegroundColor Yellow
    $loginArgs = @('auth', 'login', '--claudeai')
    if ($Email) { $loginArgs += @('--email', $Email) }
    & claude @loginArgs
    if ($LASTEXITCODE -ne 0) { Write-Host "La connexion n'a pas abouti (code $LASTEXITCODE)." -ForegroundColor Red; exit $LASTEXITCODE }
}

Write-Host ""
Write-Host "État de connexion (commande officielle « claude auth status ») :" -ForegroundColor Cyan
$json = & claude auth status --json 2>$null
try { $status = $json | ConvertFrom-Json } catch { $status = $null }
if ($null -eq $status) {
    Write-Host "Réponse illisible : l'automatisation restera désactivée pour cet agent." -ForegroundColor Yellow
}
else {
    $method = [string]$status.authMethod
    $provider = [string]$status.apiProvider
    Write-Host ("  Connecté          : {0}" -f $status.loggedIn)
    Write-Host ("  Méthode           : {0}" -f $method)
    Write-Host ("  Fournisseur       : {0}" -f $provider)
    Write-Host ("  Dossier utilisé   : {0}" -f $status.configDirectory)
    if ($status.email) { Write-Host ("  Compte            : {0}" -f $status.email) }
    if ($method -match 'api|key|console' -or ($provider -and $provider -ne 'firstParty')) {
        Write-Host "  ATTENTION : cette connexion n'est pas celle de l'abonnement. Déconnectez-la : claude auth logout" -ForegroundColor Red
    }
}

Write-Host ""
Write-Host "Étapes suivantes :" -ForegroundColor Cyan
Write-Host "  1. Sur claude.ai, avec CE compte : vérifiez que l'usage supplémentaire payant est désactivé (voir docs\FACTURATION.md)."
Write-Host "  2. Dans le Workshop > Connexions > Associer les sessions Claude, pour $($labels[$Role]) :"
Write-Host "     mode « Claude Code », dossier : $dir"
Write-Host "     cochez la confirmation de facturation, puis « Vérifier »."
