<#
.SYNOPSIS
  Validation locale sous Windows : outils, tests du Workshop, détection d'Unity, profils Claude, compilation et tests de la démo.

.DESCRIPTION
  Chaque vérification est consignée comme « Réussi » uniquement si elle a réellement été exécutée et a réussi.
  Une vérification impossible est consignée « Non exécuté » avec la raison. Les étapes manuelles (essai du dash
  en jeu, association dans l'interface) sont listées à cocher.

  Le rapport est écrit dans %LOCALAPPDATA%\UnityWorkshop\validation (hors du dépôt, ne pas le pousser).
  Aucune session Claude n'est lancée par ce script : il lit seulement l'état de connexion de chaque profil.

.EXAMPLE
  .\scripts\Test-WorkshopWindows.ps1
  .\scripts\Test-WorkshopWindows.ps1 -UnityExe "C:\Program Files\Unity\Hub\Editor\6000.0.58f2\Editor\Unity.exe"
#>
[CmdletBinding()]
param(
    [string]$UnityExe,
    [string]$ProfilesRoot = (Join-Path $env:LOCALAPPDATA 'UnityWorkshop\claude-profiles'),
    [switch]$SkipDotnetTests,
    [switch]$SkipUnity
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$outDir = Join-Path $env:LOCALAPPDATA 'UnityWorkshop\validation'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$report = Join-Path $outDir "validation-$stamp.md"
$results = New-Object System.Collections.Generic.List[object]

function Add-Result([string]$Name, [string]$Status, [string]$Details) {
    $results.Add([pscustomobject]@{ Name = $Name; Status = $Status; Details = $Details })
    $color = switch ($Status) { 'Réussi' { 'Green' } 'Échec' { 'Red' } default { 'Yellow' } }
    Write-Host ("[{0}] {1} — {2}" -f $Status, $Name, $Details) -ForegroundColor $color
}

# ---------------------------------------------------------------- 1. Outils
$ps = $PSVersionTable.PSVersion.ToString()
Add-Result 'PowerShell' 'Réussi' "Version $ps"
if (Get-Command git -ErrorAction SilentlyContinue) { Add-Result 'Git' 'Réussi' ((& git --version) -join ' ') }
else { Add-Result 'Git' 'Échec' 'git introuvable (winget install Git.Git)' }
$sdk = @()
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $sdk = @(& dotnet --list-sdks | Where-Object { $_ -match '^10\.' }) }
if ($sdk.Count -gt 0) { Add-Result 'SDK .NET 10' 'Réussi' ($sdk[0]) } else { Add-Result 'SDK .NET 10' 'Échec' 'introuvable (winget install Microsoft.DotNet.SDK.10)' }
$claude = Get-Command claude -ErrorAction SilentlyContinue
if ($claude) { Add-Result 'Claude Code' 'Réussi' ("{0} ({1})" -f ((& claude --version) -join ' '), $claude.Source) }
else { Add-Result 'Claude Code' 'Non exécuté' 'claude introuvable : seul le relais manuel sera possible' }

# ---------------------------------------------------------------- 2. Tests du Workshop
if ($SkipDotnetTests) { Add-Result 'Tests du Workshop (dotnet test)' 'Non exécuté' 'ignorés (-SkipDotnetTests)' }
elseif ($sdk.Count -eq 0) { Add-Result 'Tests du Workshop (dotnet test)' 'Non exécuté' 'SDK .NET 10 absent' }
else {
    Push-Location $repo
    try {
        $log = Join-Path $outDir "dotnet-test-$stamp.log"
        & dotnet test --nologo 2>&1 | Tee-Object -FilePath $log | Out-Null
        $summary = (Select-String -Path $log -Pattern 'Passed!|Failed!|Réussi|Échec' | Select-Object -Last 1).Line
        if ($LASTEXITCODE -eq 0) { Add-Result 'Tests du Workshop (dotnet test)' 'Réussi' "$summary (les tests du faux claude sont ignorés sous Windows)" }
        else { Add-Result 'Tests du Workshop (dotnet test)' 'Échec' "$summary — journal : $log" }
    }
    finally { Pop-Location }
}

# ---------------------------------------------------------------- 3. Détection d'Unity
$demo = Join-Path $repo 'demo\WorkshopDemo'
$wanted = ((Get-Content (Join-Path $demo 'ProjectSettings\ProjectVersion.txt') | Where-Object { $_ -match '^m_EditorVersion:' }) -replace '^m_EditorVersion:\s*', '').Trim()
$roots = @(
    (Join-Path $env:ProgramFiles 'Unity\Hub\Editor')
)
$secondary = Join-Path $env:APPDATA 'UnityHub\secondaryInstallPath.json'
if (Test-Path $secondary) {
    try { $custom = Get-Content $secondary -Raw | ConvertFrom-Json; if ($custom) { $roots += [string]$custom } } catch { }
}
$found = @()
foreach ($r in $roots) {
    if (Test-Path $r) {
        Get-ChildItem -Directory $r | ForEach-Object {
            $exe = Join-Path $_.FullName 'Editor\Unity.exe'
            if (Test-Path $exe) { $found += [pscustomobject]@{ Version = $_.Name; Path = $exe } }
        }
    }
}
if ($found.Count -gt 0) { Add-Result 'Détection des éditeurs Unity' 'Réussi' (($found | ForEach-Object { $_.Version }) -join ', ') }
else { Add-Result 'Détection des éditeurs Unity' 'Échec' "aucun éditeur trouvé dans $($roots -join ' ; ')" }
if (-not $UnityExe) {
    $exact = $found | Where-Object { $_.Version -eq $wanted } | Select-Object -First 1
    $stream = ($wanted -split '\.')[0..1] -join '.'
    $near = $found | Where-Object { $_.Version -like "$stream.*" } | Select-Object -First 1
    if ($exact) { $UnityExe = $exact.Path; Add-Result "Éditeur de la démo ($wanted)" 'Réussi' $UnityExe }
    elseif ($near) { $UnityExe = $near.Path; Add-Result "Éditeur de la démo ($wanted)" 'Non exécuté' "version exacte absente ; utilisation de $($near.Version) (même branche $stream)" }
    else { Add-Result "Éditeur de la démo ($wanted)" 'Échec' "aucune version $stream installée : passez -UnityExe ou installez-la avec Unity Hub" }
}

# ---------------------------------------------------------------- 4. Profils Claude (lecture seule)
foreach ($role in 'gameplay', 'integration', 'qa') {
    $dir = Join-Path $ProfilesRoot $role
    $name = "Profil Claude « $role »"
    if (-not $claude) { Add-Result $name 'Non exécuté' 'Claude Code absent'; continue }
    if (-not (Test-Path $dir)) { Add-Result $name 'Non exécuté' "dossier absent : .\scripts\New-ClaudeProfile.ps1 -Role $role"; continue }
    $saved = @{}
    Get-ChildItem Env: | Where-Object { $_.Name -like 'ANTHROPIC_*' -or $_.Name -like 'CLAUDE_*' } | ForEach-Object { $saved[$_.Name] = $_.Value; Remove-Item -LiteralPath "Env:$($_.Name)" }
    $env:CLAUDE_CONFIG_DIR = $dir
    try { $st = (& claude auth status --json 2>$null) | ConvertFrom-Json } catch { $st = $null }
    Remove-Item Env:CLAUDE_CONFIG_DIR -ErrorAction SilentlyContinue
    foreach ($k in $saved.Keys) { Set-Item -LiteralPath "Env:$k" -Value $saved[$k] }
    if ($null -eq $st) { Add-Result $name 'Échec' 'état illisible'; continue }
    $okSub = $st.loggedIn -and ($st.apiProvider -eq 'firstParty') -and ([string]$st.authMethod -notmatch 'api|key|console')
    $sameDir = -not $st.configDirectory -or ((Resolve-Path $st.configDirectory -ErrorAction SilentlyContinue).Path -eq (Resolve-Path $dir).Path)
    $detail = "connecté=$($st.loggedIn), méthode=$($st.authMethod), fournisseur=$($st.apiProvider), dossier isolé=$sameDir, compte communiqué=$([bool]$st.email)"
    if ($okSub -and $sameDir) { Add-Result $name 'Réussi' $detail } else { Add-Result $name 'Échec' $detail }
}

# ---------------------------------------------------------------- 5. Démo Unity : scène, compilation, tests, script du dash
if ($SkipUnity) { Add-Result 'Démo Unity' 'Non exécuté' 'ignorée (-SkipUnity)' }
elseif (-not $UnityExe -or -not (Test-Path $UnityExe)) { Add-Result 'Démo Unity' 'Non exécuté' 'Unity.exe non disponible' }
else {
    $work = Join-Path $outDir "demo-$stamp"
    Copy-Item -Recurse -Path $demo -Destination $work
    $dash = Join-Path $repo 'demo\scenarios\dash'
    function Invoke-Unity([string]$Label, [string[]]$Extra, [switch]$NoQuit) {
        $log = Join-Path $outDir "unity-$Label-$stamp.log"
        $unityArgs = @('-batchmode', '-nographics', '-projectPath', $work, '-logFile', $log)
        if (-not $NoQuit) { $unityArgs += '-quit' }
        $unityArgs += $Extra
        $p = Start-Process -FilePath $UnityExe -ArgumentList ($unityArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -Wait -PassThru -NoNewWindow
        $errors = @()
        if (Test-Path $log) { $errors = @(Select-String -Path $log -Pattern 'error CS\d{4}' | Select-Object -First 5 | ForEach-Object { $_.Line.Trim() }) }
        return [pscustomobject]@{ Code = $p.ExitCode; Log = $log; Errors = $errors }
    }

    $r = Invoke-Unity 'scene' @('-executeMethod', 'WorkshopDemo.EditorTools.DemoSceneBuilder.Build')
    if ($r.Code -eq 0 -and $r.Errors.Count -eq 0) { Add-Result 'Démo : compilation C# + génération de la scène' 'Réussi' "code 0 — $($r.Log)" }
    else { Add-Result 'Démo : compilation C# + génération de la scène' 'Échec' "code $($r.Code) $($r.Errors -join ' | ') — $($r.Log)" }

    # Applique la solution de référence du dash (fichiers des agents simulés) puis vérifie.
    Copy-Item -Recurse -Force -Path (Join-Path $dash 'gameplay\files\*') -Destination $work
    Copy-Item -Recurse -Force -Path (Join-Path $dash 'integration\files\*') -Destination $work
    $r1 = Invoke-Unity 'dash-1' @('-executeMethod', 'WorkshopDemo.EditorTools.Workshop.DashSetup.Apply')
    if ($r1.Code -eq 0 -and $r1.Errors.Count -eq 0) { Add-Result 'Dash : compilation + ajout de PlayerDash au prefab' 'Réussi' "code 0 — $($r1.Log)" }
    else { Add-Result 'Dash : compilation + ajout de PlayerDash au prefab' 'Échec' "code $($r1.Code) $($r1.Errors -join ' | ') — $($r1.Log)" }
    $prefab = Join-Path $work 'Assets\Prefabs\Player.prefab'
    $before = if (Test-Path $prefab) { (Get-FileHash $prefab).Hash } else { '' }
    $r2 = Invoke-Unity 'dash-2' @('-executeMethod', 'WorkshopDemo.EditorTools.Workshop.DashSetup.Apply')
    $after = if (Test-Path $prefab) { (Get-FileHash $prefab).Hash } else { '' }
    if ($r2.Code -eq 0 -and $before -ne '' -and $before -eq $after) { Add-Result 'Dash : script Editor idempotent (2e exécution)' 'Réussi' 'prefab inchangé' }
    else { Add-Result 'Dash : script Editor idempotent (2e exécution)' 'Échec' "code $($r2.Code), prefab modifié=$($before -ne $after)" }

    $xml = Join-Path $outDir "tests-$stamp.xml"
    $rt = Invoke-Unity 'tests' @('-runTests', '-testPlatform', 'EditMode', '-testResults', $xml) -NoQuit
    if (Test-Path $xml) {
        [xml]$doc = Get-Content $xml
        $run = $doc.'test-run'
        $detail = "total=$($run.total), réussis=$($run.passed), échecs=$($run.failed)"
        if ([int]$run.failed -eq 0 -and [int]$run.total -gt 0) { Add-Result 'Dash : tests EditMode exécutés' 'Réussi' $detail } else { Add-Result 'Dash : tests EditMode exécutés' 'Échec' $detail }
    }
    else { Add-Result 'Dash : tests EditMode exécutés' 'Échec' "aucun résultat (code $($rt.Code)) — $($rt.Log)" }
    Write-Host "Projet de test conservé : $work (ouvrez-le dans Unity pour essayer le dash)."
}

# ---------------------------------------------------------------- Rapport
$lines = @(
    "# Validation Windows — Unity Workshop ($stamp)",
    "",
    "| Vérification | État | Détail |",
    "|---|---|---|"
)
foreach ($r in $results) { $lines += "| $($r.Name) | $($r.Status) | $($r.Details -replace '\|', '/') |" }
$lines += @(
    "",
    "## À faire manuellement (cochez seulement ce que vous avez réellement fait)",
    "",
    "- [ ] Lancer le Workshop (scripts\Start-Workshop.ps1) et voir le projet de démonstration avec sa version, l'éditeur détecté et l'état Git",
    "- [ ] Associer Claude 1, 2 et 3 dans l'interface et obtenir « Automatisation autorisée » pour chacun (ou garder le relais manuel)",
    "- [ ] Envoyer le résumé au Lead dans ChatGPT, importer son plan, lancer l'exécution",
    "- [ ] Ouvrir la copie de travail dans Unity, lancer Play, déclencher le dash avec Maj",
    "- [ ] Modifier le cooldown de PlayerDash dans l'Inspector et constater qu'un second dash est refusé avant la fin du délai",
    "- [ ] Intégrer le diff dans le projet et le relire avant de committer"
)
$lines | Set-Content -Path $report -Encoding UTF8
Write-Host ""
Write-Host "Rapport : $report" -ForegroundColor Cyan
