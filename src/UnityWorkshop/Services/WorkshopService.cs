using System.Diagnostics;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

public sealed class WorkshopException(string message) : Exception(message);

/// <summary>
/// Cœur du Workshop : projet actif, import du plan, exécution séquentielle des missions,
/// pauses (quota, relais manuel, arrêt), reprise sans rejouer les missions terminées, vérifications Unity, intégration.
/// Une seule exécution active et un seul écrivain à la fois dans la copie de travail.
/// </summary>
public sealed class WorkshopService
{
    private readonly WorkshopStore _store;
    private readonly GitService _git = new();
    private readonly UnityLocator _locator;
    private readonly UnityBatchRunner _unity = new();
    private readonly ClaudeAuthVerifier _verifier;
    private readonly Func<AgentProfile, IAgentRunner> _runnerFactory;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly object _saveLock = new();

    private WorkshopConfig _config;
    private Task? _loop;
    private CancellationTokenSource? _loopCts;

    public string? DemoSource { get; }
    public string ScenariosRoot { get; }
    public WorkshopStore Store => _store;
    public Run? ActiveRun { get; private set; }
    public bool IsRunning => _loop is { IsCompleted: false };

    public WorkshopService(WorkshopStore store, string? repoRoot, UnityLocator? locator = null, Func<AgentProfile, IAgentRunner>? runnerFactory = null)
    {
        _store = store;
        _config = store.LoadConfig();
        _locator = locator ?? new UnityLocator();
        _verifier = new ClaudeAuthVerifier(() => _config);
        DemoSource = repoRoot != null && Directory.Exists(Path.Combine(repoRoot, "demo", "WorkshopDemo")) ? Path.Combine(repoRoot, "demo", "WorkshopDemo") : null;
        ScenariosRoot = repoRoot != null ? Path.Combine(repoRoot, "demo", "scenarios") : Path.Combine(store.DataDir, "scenarios");
        _runnerFactory = runnerFactory ?? (p => p.Mode switch
        {
            AgentMode.ClaudeCode => new ClaudeCodeRunner(() => _config),
            AgentMode.Simulated => new SimulatedRunner(ScenariosRoot),
            _ => new ManualRunner(),
        });
        RecoverAfterRestart();
    }

    public WorkshopConfig Config => _config;

    // ------------------------------------------------------------------ état et persistance

    /// <summary>Après un arrêt brutal du Workshop : les missions « en cours » deviennent « interrompues », rien n'est perdu.</summary>
    private void RecoverAfterRestart()
    {
        ActiveRun = _store.LoadAllRuns().LastOrDefault(r => r.Status != RunStatus.Archived);
        if (ActiveRun == null) return;
        var changed = false;
        foreach (var m in ActiveRun.Missions.Where(m => m.Status == MissionStatus.Running))
        {
            m.Status = MissionStatus.Interrupted;
            m.StatusDetail = "Interrompue : le Workshop s'est arrêté pendant la mission. Les fichiers modifiés sont conservés.";
            changed = true;
        }
        if (ActiveRun.Status == RunStatus.Running)
        {
            ActiveRun.Status = RunStatus.Paused;
            ActiveRun.StatusDetail = "Exécution interrompue par l'arrêt du Workshop : cliquez sur « Reprendre ».";
            ActiveRun.Log("Reprise après redémarrage : exécution mise en pause.");
            changed = true;
        }
        if (changed) Save(ActiveRun);
    }

    private void Save(Run run)
    {
        lock (_saveLock) _store.SaveRun(run);
    }

    public void SaveConfig() { lock (_saveLock) _store.SaveConfig(_config); }

    public T Read<T>(Func<T> reader) { lock (_saveLock) return reader(); }

    // ------------------------------------------------------------------ projet

    public async Task<ProjectSnapshot?> SnapshotAsync()
    {
        var path = _config.ActiveProjectPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return null;
        var unity = UnityProject.Read(path);
        var editor = _locator.Resolve(unity.Version, _config.UnityEditorPath);
        var git = await _git.StatusAsync(path);
        return new ProjectSnapshot(path, Path.GetFileName(path.TrimEnd('\\', '/')), unity, editor, git);
    }

    public async Task SelectProjectAsync(string path)
    {
        path = Path.GetFullPath(path.Trim().Trim('"'));
        if (!Directory.Exists(path)) throw new WorkshopException($"Dossier introuvable : {path}");
        var info = UnityProject.Read(path);
        if (!info.IsUnityProject) throw new WorkshopException(info.Error!);
        if (ActiveRun != null && !PathsEqual(ActiveRun.ProjectPath, path) && ActiveRun.Status is not (RunStatus.Completed or RunStatus.Archived))
            throw new WorkshopException("Une exécution est en cours sur un autre projet. Archivez-la avant de changer de projet.");
        await _mutex.WaitAsync();
        try
        {
            _config.ActiveProjectPath = path;
            SaveConfig();
        }
        finally { _mutex.Release(); }
    }

    public void SetUnityEditor(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            path = path.Trim().Trim('"');
            if (!File.Exists(path)) throw new WorkshopException($"Fichier introuvable : {path}");
            var name = Path.GetFileName(path);
            if (!name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase))
                throw new WorkshopException("Sélectionnez l'exécutable de l'éditeur (Unity.exe), pas Unity Hub.");
        }
        _config.UnityEditorPath = string.IsNullOrWhiteSpace(path) ? null : path;
        SaveConfig();
    }

    /// <summary>Copie la démo dans le dossier de données, initialise Git et génère la scène si Unity est disponible.</summary>
    public async Task<string> PrepareDemoAsync(CancellationToken ct = default)
    {
        if (DemoSource == null) throw new WorkshopException("Projet de démonstration introuvable dans le dépôt (demo/WorkshopDemo).");
        var dest = Path.Combine(_store.ProjectsDir, "WorkshopDemo");
        var messages = new List<string>();
        if (!Directory.Exists(Path.Combine(dest, ".git")))
        {
            CopyDirectory(DemoSource, dest);
            var aligned = AlignDemoVersion(dest);
            if (aligned != null) messages.Add(aligned);
            await _git.InitAsync(dest, "Démo Unity Workshop : état initial");
            messages.Add($"Démo copiée dans {dest} et versionnée avec Git.");
        }
        else messages.Add($"Démo déjà présente dans {dest}.");
        await SelectProjectAsync(dest);

        if (File.Exists(Path.Combine(dest, "Assets", "Scenes", "Demo.unity")))
        {
            messages.Add("Scène de démo déjà générée.");
            return string.Join(' ', messages);
        }
        var snap = await SnapshotAsync();
        if (snap?.Editor.Path == null)
        {
            messages.Add("Scène non générée : Unity n'est pas disponible. Sélectionnez Unity.exe puis cliquez à nouveau sur « Préparer la démo ».");
            return string.Join(' ', messages);
        }
        var log = Path.Combine(_store.DataDir, "logs", $"demo-scene-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var r = await _unity.RunAsync(snap.Editor.Path, dest, new[] { "-executeMethod", "WorkshopDemo.EditorTools.DemoSceneBuilder.Build" }, log,
            TimeSpan.FromMinutes(_config.UnityTimeoutMinutes), quit: true, ct);
        if (r.ProjectLocked) { messages.Add(r.Tail); return string.Join(' ', messages); }
        if (r.ExitCode != 0)
        {
            messages.Add($"Génération de la scène échouée (code {r.ExitCode}). Journal : {log}");
            return string.Join(' ', messages);
        }
        await _git.CommitAllAsync(dest, "Démo Unity Workshop : scène et prefab du joueur générés par DemoSceneBuilder");
        messages.Add("Scène de démo générée par Unity en mode batch et committée.");
        return string.Join(' ', messages);
    }

    public async Task InitGitAsync()
    {
        var path = _config.ActiveProjectPath ?? throw new WorkshopException("Aucun projet actif.");
        var status = await _git.StatusAsync(path);
        if (status.IsRepo) throw new WorkshopException("Ce projet est déjà un dépôt Git.");
        var gi = Path.Combine(path, ".gitignore");
        if (!File.Exists(gi)) await File.WriteAllTextAsync(gi, UnityGitIgnore);
        await _git.InitAsync(path, "Unity Workshop : premier commit du projet");
    }

    // ------------------------------------------------------------------ plan

    public async Task<PlanValidation> ValidatePlanAsync(string text, bool correction)
    {
        var snap = await SnapshotAsync();
        var v = Protocol.ValidatePlan(text, snap?.Git.Head, ActiveRun);
        if (correction && !v.IsCorrection) v.Errors.Add(new Issue("kind", "Ce plan n'est pas un plan de correction (« kind »: « correction » attendu)."));
        if (!correction && v.IsCorrection) v.Errors.Add(new Issue("kind", "Plan de correction : utilisez « Importer une correction »."));
        if (!correction && ActiveRun != null && ActiveRun.Status != RunStatus.Archived)
            v.Errors.Add(new Issue("(exécution)", "Une exécution existe déjà. Archivez-la avant d'importer un nouveau plan (une exécution à la fois)."));
        if (snap == null) v.Errors.Add(new Issue("(projet)", "Sélectionnez d'abord un projet Unity."));
        else if (!snap.Git.IsRepo || snap.Git.Head == null) v.Errors.Add(new Issue("(projet)", "Le projet doit être un dépôt Git avec au moins un commit (bouton « Initialiser Git »)."));
        return v;
    }

    public async Task<(PlanValidation Validation, Run? Run)> ImportPlanAsync(string text)
    {
        var v = await ValidatePlanAsync(text, correction: false);
        if (!v.Ok) return (v, null);
        await _mutex.WaitAsync();
        try
        {
            var snap = (await SnapshotAsync())!;
            var run = new Run
            {
                Id = "R" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                ProjectPath = snap.Path,
                Objective = v.Objective,
                BaseCommit = snap.Git.Head!,
                Missions = v.Missions,
            };
            run.Log($"Plan importé : {run.Missions.Count} mission(s), base {Protocol.Short(run.BaseCommit)}.");
            if (snap.Git.IsDirty) run.Log($"Le projet contient {snap.Git.Changes.Count} modification(s) locale(s) : elles seront recopiées dans une copie de travail isolée, sans être modifiées.");
            ActiveRun = run;
            Save(run);
            return (v, run);
        }
        finally { _mutex.Release(); }
    }

    public async Task<PlanValidation> ImportCorrectionAsync(string text)
    {
        var v = await ValidatePlanAsync(text, correction: true);
        if (!v.Ok) return v;
        await _mutex.WaitAsync();
        try
        {
            var run = ActiveRun!;
            if (IsRunning) { v.Errors.Add(new Issue("(exécution)", "Arrêtez l'exécution en cours avant d'importer une correction.")); return v; }
            run.Missions.AddRange(v.Missions);
            foreach (var m in run.Missions.Where(m => m.Status == MissionStatus.Blocked && m.Result == null)) { m.Status = MissionStatus.Pending; m.StatusDetail = null; }
            run.Status = RunStatus.Paused;
            run.StatusDetail = "Correction importée : cliquez sur « Reprendre ».";
            run.Integrated = false;
            run.Log($"Correction importée : {string.Join(", ", v.Missions.Select(m => $"{m.Id} → {m.Corrects}"))}.");
            Save(run);
            return v;
        }
        finally { _mutex.Release(); }
    }

    public async Task ArchiveAsync()
    {
        if (IsRunning) throw new WorkshopException("Arrêtez l'exécution avant de l'archiver.");
        await _mutex.WaitAsync();
        try
        {
            if (ActiveRun == null) return;
            ActiveRun.Status = RunStatus.Archived;
            ActiveRun.Log("Exécution archivée. La copie de travail et sa branche sont conservées.");
            Save(ActiveRun);
            ActiveRun = null;
        }
        finally { _mutex.Release(); }
    }

    // ------------------------------------------------------------------ exécution

    /// <summary>Lance ou reprend l'exécution. Les missions terminées ne sont jamais rejouées.</summary>
    public async Task StartAsync()
    {
        await _mutex.WaitAsync();
        try
        {
            var run = ActiveRun ?? throw new WorkshopException("Aucun plan importé.");
            if (IsRunning) throw new WorkshopException("L'exécution est déjà en cours.");
            if (run.Status is RunStatus.Archived) throw new WorkshopException("Exécution archivée.");
            foreach (var m in run.Missions)
            {
                var retry = m.Status is MissionStatus.Interrupted or MissionStatus.WaitingQuota
                            || (m.Status == MissionStatus.WaitingManual && _config.Agents[m.Role].Mode != AgentMode.Manual)
                            || (m.Status == MissionStatus.Blocked && m.Result == null);
                if (!retry) continue;
                m.Status = MissionStatus.Pending;
                m.StatusDetail = m.Launches > 0 ? "Reprise prévue : le travail enregistré est conservé." : null;
                m.QuotaResetText = null;
                m.QuotaResetAt = null;
            }
            run.Status = RunStatus.Running;
            run.StatusDetail = null;
            run.Log("Exécution lancée.");
            Save(run);
            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _loop = Task.Run(() => LoopAsync(run, token));
        }
        finally { _mutex.Release(); }
    }

    public async Task StopAsync()
    {
        var loop = _loop;
        _loopCts?.Cancel();
        if (loop != null) await loop;
    }

    /// <summary>Attend la fin de la boucle (tests et arrêt propre).</summary>
    public Task WaitIdleAsync() => _loop ?? Task.CompletedTask;

    private async Task LoopAsync(Run run, CancellationToken ct)
    {
        string? fatal = null;
        try
        {
            await EnsureWorktreeAsync(run);
            while (!ct.IsCancellationRequested)
            {
                MarkBlockedDependents(run);
                var next = run.Missions.FirstOrDefault(m => m.Status == MissionStatus.Pending && m.DependsOn.All(d => IsSatisfied(run, d)));
                if (next == null) break;
                await ExecuteMissionAsync(run, next, ct);
                // Exécution strictement séquentielle : toute pause arrête la boucle.
                if (next.Status is MissionStatus.WaitingQuota or MissionStatus.WaitingManual or MissionStatus.Interrupted) break;
            }
            if (!ct.IsCancellationRequested && run.Missions.All(m => m.Status == MissionStatus.Done || IsSuperseded(run, m)))
            {
                var head = await _git.HeadAsync(run.WorktreePath!);
                if (run.ChecksForCommit != head) await RunChecksCoreAsync(run, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            fatal = "Erreur du Workshop : " + ex.Message;
        }
        finally
        {
            foreach (var m in run.Missions.Where(m => m.Status == MissionStatus.Running))
            {
                m.Status = MissionStatus.Interrupted;
                m.StatusDetail = ct.IsCancellationRequested ? "Arrêt demandé. Les fichiers modifiés sont conservés." : "Interrompue par une erreur du Workshop.";
            }
            ComputeRunStatus(run, ct.IsCancellationRequested);
            if (fatal != null)
            {
                run.Status = RunStatus.Blocked;
                run.StatusDetail = fatal;
                run.Log(fatal);
            }
            Save(run);
        }
    }

    private async Task EnsureWorktreeAsync(Run run)
    {
        if (run.WorktreePath != null && Directory.Exists(run.WorktreePath)) return;
        if (run.WorktreePath != null) throw new WorkshopException($"La copie de travail {run.WorktreePath} a disparu. Archivez l'exécution et réimportez le plan.");
        var path = Path.Combine(_store.WorktreesDir, run.Id);
        var branch = "workshop/" + run.Id;
        var (wt, br, local) = await _git.CreateIsolatedWorktreeAsync(run.ProjectPath, path, branch, run.BaseCommit);
        run.WorktreePath = wt;
        run.Branch = br;
        run.LocalChangesCommit = local;
        run.Log($"Copie de travail isolée créée : {wt} (branche {br}).{(local != null ? " Modifications locales recopiées comme contexte." : "")}");
        Save(run);
    }

    private async Task ExecuteMissionAsync(Run run, Mission m, CancellationToken ct)
    {
        var profile = _config.Agents[m.Role];
        m.Status = MissionStatus.Running;
        m.StartedAt = DateTimeOffset.Now;
        m.StatusDetail = $"{profile.Label} ({ModeLabel(profile.Mode)})";
        run.Log($"{m.Id} : démarrage ({RoleInfo.Name(m.Role)} · {profile.Label}).");
        Save(run);

        // 1. Vérification de l'authentification juste avant le lancement (jamais d'autre compte en secours).
        var check = await _verifier.VerifyAsync(profile, run.WorktreePath, ct);
        profile.LastCheck = check;
        SaveConfig();
        if (profile.Mode == AgentMode.Manual || !check.AutomationAllowed)
        {
            m.Status = MissionStatus.WaitingManual;
            m.StatusDetail = profile.Mode == AgentMode.Manual
                ? "Relais manuel : copiez la fiche dans la session de " + profile.Label + "."
                : $"Automatisation désactivée ({check.Summary}) Relais manuel proposé.";
            run.Log($"{m.Id} : {m.StatusDetail}");
            Save(run);
            return;
        }

        // 2. QA : le Workshop exécute d'abord les vérifications disponibles.
        string? qaMaterial = null;
        if (m.Role == AgentRole.Qa)
        {
            var head = await _git.HeadAsync(run.WorktreePath!);
            if (run.ChecksForCommit != head) await RunChecksCoreAsync(run, ct);
            var diff = await _git.DiffAsync(run.WorktreePath!, run.DiffBase);
            qaMaterial = Reports.QaMaterial(run, diff, _config.MaxDiffLinesInReport);
        }

        // 3. Lancement de l'agent.
        var resume = m.Launches > 0 && m.SessionId != null;
        m.Launches++;
        m.SessionId ??= Guid.NewGuid().ToString();
        var log = _store.NewLogPath(run.Id, $"{m.Id}-{m.Role}");
        m.Logs.Add(Path.GetFileName(log));
        Save(run);
        var prompt = Reports.MissionSheet(run, m, resume, qaMaterial);
        AgentOutcome outcome;
        try
        {
            outcome = await _runnerFactory(profile).RunAsync(
                new AgentInvocation(run, m, profile, prompt, run.WorktreePath!, log, resume, TimeSpan.FromMinutes(_config.AgentTimeoutMinutes)), ct);
        }
        catch (OperationCanceledException)
        {
            outcome = new AgentOutcome(OutcomeKind.Interrupted, "Arrêt demandé.");
        }

        switch (outcome.Kind)
        {
            case OutcomeKind.Completed:
                await ApplyResultAsync(run, m, outcome.ResultText ?? "", profile.Mode == AgentMode.Simulated ? "simulation" : "claude-code");
                break;
            case OutcomeKind.NeedsManual:
                SetStatus(run, m, MissionStatus.WaitingManual, outcome.Message);
                break;
            case OutcomeKind.QuotaExhausted:
                m.QuotaResetText = outcome.QuotaResetText;
                m.QuotaResetAt = outcome.QuotaResetAt;
                SetStatus(run, m, MissionStatus.WaitingQuota, outcome.Message + (outcome.QuotaResetText != null ? " " + outcome.QuotaResetText + "." : " Heure de réinitialisation non communiquée.") + " Aucun autre compte n'est utilisé.");
                await CommitPartialAsync(run, m, "en attente de quota");
                break;
            case OutcomeKind.AuthProblem:
                SetStatus(run, m, MissionStatus.WaitingManual, outcome.Message + " Relais manuel possible.");
                await CommitPartialAsync(run, m, "connexion à vérifier");
                break;
            case OutcomeKind.BillingRefused:
                profile.ExtraUsageDisabledConfirmed = false;
                profile.LastCheck = new AuthCheck { State = AuthState.Refused, Summary = outcome.Message };
                SaveConfig();
                SetStatus(run, m, MissionStatus.WaitingManual, outcome.Message);
                await CommitPartialAsync(run, m, "facturation à vérifier");
                break;
            case OutcomeKind.Interrupted:
            case OutcomeKind.TimedOut:
                SetStatus(run, m, MissionStatus.Interrupted, outcome.Message);
                await CommitPartialAsync(run, m, "interrompue");
                break;
            default:
                SetStatus(run, m, MissionStatus.Interrupted, outcome.Message + " Reprise possible.");
                await CommitPartialAsync(run, m, "erreur de session");
                break;
        }
        Save(run);
    }

    private void SetStatus(Run run, Mission m, MissionStatus status, string detail)
    {
        m.Status = status;
        m.StatusDetail = detail;
        if (status is MissionStatus.Done or MissionStatus.Failed) m.FinishedAt = DateTimeOffset.Now;
        run.Log($"{m.Id} : {Reports.MissionLabel(status)} — {detail}");
    }

    private async Task CommitPartialAsync(Run run, Mission m, string reason)
    {
        var c = await _git.CommitAllAsync(run.WorktreePath!, $"Mission {m.Id} ({RoleInfo.Name(m.Role)}) : travail partiel ({reason})");
        if (c != null) run.Log($"{m.Id} : travail partiel enregistré ({Protocol.Short(c)}).");
    }

    /// <summary>Enregistre le résultat d'un agent après avoir vérifié qu'il concerne bien cette mission et cette version.</summary>
    private async Task<List<Issue>> ApplyResultAsync(Run run, Mission m, string text, string source)
    {
        var (result, errors) = Protocol.ParseResult(text);
        if (result != null && errors.Count == 0) errors.AddRange(Protocol.CheckResultBelongs(result, run, m));
        if (result == null || errors.Count > 0)
        {
            SetStatus(run, m, MissionStatus.Blocked, "Résultat refusé : " + string.Join(" ", errors.Select(e => e.Message)));
            await CommitPartialAsync(run, m, "résultat refusé");
            return errors;
        }
        result.Source = source;
        m.Result = result;
        var commit = await _git.CommitAllAsync(run.WorktreePath!, $"Mission {m.Id} ({RoleInfo.Name(m.Role)}) : {m.Title}");
        m.CommitAfter = commit ?? await _git.HeadAsync(run.WorktreePath!);
        var status = result.Status switch { "done" => MissionStatus.Done, "failed" => MissionStatus.Failed, _ => MissionStatus.Blocked };
        SetStatus(run, m, status, result.Summary);
        if (m.Role == AgentRole.Qa && status == MissionStatus.Done)
        {
            var failed = result.Checks.Where(c => c.Status == "failed").ToList();
            run.Checks.RemoveAll(c => c.Category == CheckCategory.AgentReview);
            run.Checks.Add(new CheckResult
            {
                Category = CheckCategory.AgentReview,
                Label = $"Relecture par l'agent QA ({m.Id})",
                Status = failed.Count == 0 ? CheckStatus.Passed : CheckStatus.Failed,
                Details = failed.Count == 0 ? result.Summary : "Problèmes signalés : " + string.Join(" ; ", failed.Select(f => f.Name)),
                ExecutedAt = DateTimeOffset.Now,
            });
        }
        return new List<Issue>();
    }

    /// <summary>Relais manuel : le résultat collé est vérifié (mission, exécution, version) avant toute intégration.</summary>
    public async Task<List<Issue>> SubmitManualResultAsync(string missionId, string text)
    {
        await _mutex.WaitAsync();
        try
        {
            var run = ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
            if (IsRunning) throw new WorkshopException("Une mission est en cours : attendez sa fin ou arrêtez l'exécution avant d'importer ce résultat.");
            var m = run.Missions.FirstOrDefault(x => x.Id == missionId) ?? throw new WorkshopException($"Mission « {missionId} » introuvable.");
            if (m.Status is not (MissionStatus.WaitingManual or MissionStatus.Interrupted or MissionStatus.WaitingQuota or MissionStatus.Blocked))
                throw new WorkshopException($"La mission {m.Id} n'attend pas de résultat ({Reports.MissionLabel(m.Status)}).");
            if (!m.DependsOn.All(d => IsSatisfied(run, d)))
                throw new WorkshopException($"Les dépendances de {m.Id} ne sont pas terminées.");

            var (result, errors) = Protocol.ParseResult(text);
            if (result != null && errors.Count == 0) errors.AddRange(Protocol.CheckResultBelongs(result, run, m));
            if (errors.Count > 0)
            {
                run.Log($"{m.Id} : résultat collé refusé ({string.Join(" ", errors.Select(e => e.Message))}).");
                Save(run);
                return errors; // la mission garde son statut : rien n'est intégré
            }
            await EnsureWorktreeAsync(run);
            var log = _store.NewLogPath(run.Id, $"{m.Id}-relais-manuel");
            await File.WriteAllTextAsync(log, text);
            m.Logs.Add(Path.GetFileName(log));
            await ApplyResultAsync(run, m, text, "relais manuel");
            ComputeRunStatus(run, stopped: false);
            Save(run);
        }
        finally { _mutex.Release(); }

        // Poursuit automatiquement avec les missions suivantes.
        if (ActiveRun!.Missions.Any(x => x.Status == MissionStatus.Pending)) await StartAsync();
        return new List<Issue>();
    }

    private static bool IsSatisfied(Run run, string missionId)
    {
        var m = run.Missions.FirstOrDefault(x => x.Id == missionId);
        if (m == null) return false;
        if (m.Status == MissionStatus.Done) return true;
        // Une mission échouée est satisfaite si sa dernière correction a réussi.
        var latest = run.Missions.LastOrDefault(x => x.Corrects != null && RootId(run, x) == RootId(run, m));
        return latest?.Status == MissionStatus.Done;
    }

    private static bool IsSuperseded(Run run, Mission m) =>
        m.Status is MissionStatus.Failed or MissionStatus.Blocked && IsSatisfied(run, m.Id);

    private static string RootId(Run run, Mission m)
    {
        var cur = m;
        for (var i = 0; cur.Corrects != null && i < 20; i++)
            cur = run.Missions.FirstOrDefault(x => x.Id == cur.Corrects) ?? cur;
        return cur.Id;
    }

    /// <summary>Une correction de cette mission est encore à exécuter : ses dépendants doivent l'attendre, pas être bloqués.</summary>
    private static bool HasOpenCorrection(Run run, Mission m) =>
        run.Missions.Any(x => x.Corrects != null && RootId(run, x) == RootId(run, m)
                              && x.Status is MissionStatus.Pending or MissionStatus.Running or MissionStatus.WaitingQuota or MissionStatus.WaitingManual or MissionStatus.Interrupted);

    private static void MarkBlockedDependents(Run run)
    {
        bool changed;
        do
        {
            changed = false;
            foreach (var m in run.Missions.Where(m => m.Status == MissionStatus.Pending))
            {
                var bad = m.DependsOn.Select(d => run.Missions.FirstOrDefault(x => x.Id == d))
                    .FirstOrDefault(d => d != null && d.Status is MissionStatus.Failed or MissionStatus.Blocked or MissionStatus.Cancelled
                                         && !IsSatisfied(run, d.Id) && !HasOpenCorrection(run, d));
                if (bad == null) continue;
                m.Status = MissionStatus.Blocked;
                m.StatusDetail = $"Dépend de {bad.Id} ({Reports.MissionLabel(bad.Status).ToLowerInvariant()}).";
                changed = true;
            }
        } while (changed);
    }

    private static void ComputeRunStatus(Run run, bool stopped)
    {
        var ms = run.Missions;
        if (ms.All(m => m.Status == MissionStatus.Done || IsSuperseded(run, m)))
        { run.Status = RunStatus.Completed; run.StatusDetail = "Toutes les missions sont terminées."; }
        else if (stopped || ms.Any(m => m.Status == MissionStatus.Interrupted))
        { run.Status = RunStatus.Paused; run.StatusDetail = "Exécution arrêtée : cliquez sur « Reprendre » pour continuer sans rejouer les missions terminées."; }
        else if (ms.Any(m => m.Status == MissionStatus.WaitingQuota))
        {
            run.Status = RunStatus.WaitingQuota;
            var q = ms.First(m => m.Status == MissionStatus.WaitingQuota);
            run.StatusDetail = $"En attente de quota ({q.Id}). " + (q.QuotaResetText ?? "Heure de réinitialisation non communiquée.") + " Reprenez après le renouvellement inclus.";
        }
        else if (ms.Any(m => m.Status == MissionStatus.WaitingManual))
        { run.Status = RunStatus.Paused; run.StatusDetail = "En attente du relais manuel : " + string.Join(", ", ms.Where(m => m.Status == MissionStatus.WaitingManual).Select(m => m.Id)) + "."; }
        else if (ms.Any(m => m.Status is MissionStatus.Failed or MissionStatus.Blocked))
        { run.Status = RunStatus.Blocked; run.StatusDetail = "Des missions ont échoué ou sont bloquées : transmettez le compte rendu au Lead pour une correction ciblée."; }
        else
        { run.Status = RunStatus.Paused; run.StatusDetail = null; }
    }

    // ------------------------------------------------------------------ vérifications Unity

    public async Task RunChecksAsync(CancellationToken ct = default)
    {
        var run = ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
        if (IsRunning) throw new WorkshopException("Une exécution est en cours.");
        if (run.WorktreePath == null) throw new WorkshopException("L'exécution n'a pas encore démarré.");
        await _mutex.WaitAsync(ct);
        try
        {
            await RunChecksCoreAsync(run, ct);
            Save(run);
        }
        finally { _mutex.Release(); }
    }

    private async Task RunChecksCoreAsync(Run run, CancellationToken ct)
    {
        var wt = run.WorktreePath!;
        var checks = new List<CheckResult>();
        var now = DateTimeOffset.Now;
        run.Log("Vérifications : démarrage.");
        Save(run);

        var diff = await _git.DiffAsync(wt, run.DiffBase);
        checks.Add(new CheckResult
        {
            Category = CheckCategory.Files,
            Label = "Fichiers modifiés par les agents",
            Status = diff.Files.Count > 0 ? CheckStatus.Passed : CheckStatus.Failed,
            Details = diff.Files.Count > 0 ? $"{diff.Files.Count} fichier(s) — {diff.Stat}" : "Aucun fichier modifié.",
            ExecutedAt = now,
        });

        var unityInfo = UnityProject.Read(wt);
        var editor = _locator.Resolve(unityInfo.Version, _config.UnityEditorPath);
        if (editor.Path == null)
        {
            var why = "Unity non disponible sur cette machine : " + editor.Message;
            checks.Add(new CheckResult { Category = CheckCategory.Compilation, Label = "Compilation C# (Unity, mode batch)", Status = CheckStatus.Unavailable, Details = why });
            checks.Add(new CheckResult { Category = CheckCategory.EditorScripts, Label = "Scripts Editor (2 exécutions)", Status = CheckStatus.Unavailable, Details = why });
            checks.Add(new CheckResult { Category = CheckCategory.Tests, Label = "Tests EditMode", Status = CheckStatus.Unavailable, Details = why });
        }
        else
        {
            var timeout = TimeSpan.FromMinutes(_config.UnityTimeoutMinutes);
            var compileLog = _store.NewLogPath(run.Id, "unity-compilation");
            var compile = await _unity.RunAsync(editor.Path, wt, Array.Empty<string>(), compileLog, timeout, quit: true, ct);
            var compileOk = !compile.ProjectLocked && compile.ExitCode == 0 && !compile.TimedOut && compile.CompileErrors.Count == 0;
            checks.Add(new CheckResult
            {
                Category = CheckCategory.Compilation,
                Label = $"Compilation C# (Unity {editor.Version ?? "?"}, mode batch)",
                Status = compile.ProjectLocked ? CheckStatus.Blocked : compileOk ? CheckStatus.Passed : CheckStatus.Failed,
                Details = compile.ProjectLocked ? "Projet ouvert dans Unity : fermez-le puis relancez les vérifications."
                    : compile.TimedOut ? "Délai dépassé."
                    : compileOk ? "Compilation réussie (code de sortie 0, aucune erreur CS)."
                    : $"Code de sortie {compile.ExitCode}. " + (compile.CompileErrors.Count > 0 ? string.Join(" | ", compile.CompileErrors.Take(5)) : "Voir le journal."),
                ExitCode = compile.ExitCode,
                LogFile = Path.GetFileName(compileLog),
                ExecutedAt = DateTimeOffset.Now,
            });

            var methods = run.Missions.Where(m => m.Status == MissionStatus.Done && m.Result != null)
                .SelectMany(m => m.Result!.EditorMethods).Distinct().ToList();
            if (!compileOk)
                checks.Add(new CheckResult { Category = CheckCategory.EditorScripts, Label = "Scripts Editor (2 exécutions)", Status = CheckStatus.NotRun, Details = "Non exécutés : la compilation n'a pas réussi." });
            else if (methods.Count == 0)
                checks.Add(new CheckResult { Category = CheckCategory.EditorScripts, Label = "Scripts Editor (2 exécutions)", Status = CheckStatus.NotRun, Details = "Aucun script Editor déclaré par les agents." });
            else
                foreach (var method in methods) checks.Add(await RunEditorMethodTwiceAsync(run, editor.Path, method, timeout, ct));

            if (!compileOk)
                checks.Add(new CheckResult { Category = CheckCategory.Tests, Label = "Tests EditMode", Status = CheckStatus.NotRun, Details = "Non exécutés : la compilation n'a pas réussi." });
            else
                checks.Add(await RunTestsAsync(run, editor.Path, timeout, ct));

            // Fichiers générés par Unity (.meta des nouveaux scripts, scènes et prefabs modifiés par les scripts Editor).
            await _git.CommitAllAsync(wt, "Workshop : fichiers générés par Unity pendant les vérifications (.meta, scènes, prefabs)");
        }
        checks.Add(new CheckResult
        {
            Category = CheckCategory.ManualPlay,
            Label = "Essai en jeu",
            Status = CheckStatus.Todo,
            Details = "À faire par vous : ouvrez la copie de travail dans Unity, lancez Play et vérifiez les critères d'acceptation.",
        });

        var review = run.Checks.Where(c => c.Category == CheckCategory.AgentReview).ToList();
        run.Checks = checks.Concat(review).ToList();
        run.ChecksForCommit = await _git.HeadAsync(wt);
        run.Log("Vérifications : " + string.Join(", ", checks.Select(c => $"{Reports.CategoryLabel(c.Category)} {Reports.CheckLabel(c.Status)}")) + ".");
        Save(run);
    }

    private async Task<CheckResult> RunEditorMethodTwiceAsync(Run run, string unityExe, string method, TimeSpan timeout, CancellationToken ct)
    {
        var wt = run.WorktreePath!;
        var label = $"Script Editor {method} (2 exécutions)";
        if (!System.Text.RegularExpressions.Regex.IsMatch(method, @"^[A-Za-z_][A-Za-z0-9_.]*$"))
            return new CheckResult { Category = CheckCategory.EditorScripts, Label = label, Status = CheckStatus.Failed, Details = "Nom de méthode invalide." };
        var log1 = _store.NewLogPath(run.Id, "unity-editor-1");
        var r1 = await _unity.RunAsync(unityExe, wt, new[] { "-executeMethod", method }, log1, timeout, quit: true, ct);
        if (r1.ProjectLocked || r1.ExitCode != 0)
            return new CheckResult { Category = CheckCategory.EditorScripts, Label = label, Status = r1.ProjectLocked ? CheckStatus.Blocked : CheckStatus.Failed, Details = r1.ProjectLocked ? r1.Tail : $"1re exécution : code {r1.ExitCode}.", ExitCode = r1.ExitCode, LogFile = Path.GetFileName(log1), ExecutedAt = DateTimeOffset.Now };
        await _git.CommitAllAsync(wt, $"Workshop : application de {method}");
        var log2 = _store.NewLogPath(run.Id, "unity-editor-2");
        var r2 = await _unity.RunAsync(unityExe, wt, new[] { "-executeMethod", method }, log2, timeout, quit: true, ct);
        var st = await _git.StatusAsync(wt);
        var changedAssets = st.Changes.Where(c => c.Length > 3 && c[3..].TrimStart('"').StartsWith("Assets/", StringComparison.Ordinal)).ToList();
        var idempotent = r2.ExitCode == 0 && changedAssets.Count == 0;
        if (changedAssets.Count > 0) await _git.CommitAllAsync(wt, $"Workshop : seconde exécution de {method} (non idempotente)");
        return new CheckResult
        {
            Category = CheckCategory.EditorScripts,
            Label = label,
            Status = idempotent ? CheckStatus.Passed : CheckStatus.Failed,
            Details = idempotent ? "Exécuté deux fois : la seconde exécution n'a modifié aucun asset (idempotent)."
                : r2.ExitCode != 0 ? $"2e exécution : code {r2.ExitCode}." : "La seconde exécution modifie encore : " + string.Join(", ", changedAssets.Take(5)),
            ExitCode = r2.ExitCode,
            LogFile = Path.GetFileName(log2),
            ExecutedAt = DateTimeOffset.Now,
        };
    }

    private async Task<CheckResult> RunTestsAsync(Run run, string unityExe, TimeSpan timeout, CancellationToken ct)
    {
        var log = _store.NewLogPath(run.Id, "unity-tests");
        var xml = Path.ChangeExtension(log, ".xml");
        var r = await _unity.RunAsync(unityExe, run.WorktreePath!, new[] { "-runTests", "-testPlatform", "EditMode", "-testResults", xml }, log, timeout, quit: false, ct);
        var summary = UnityBatchRunner.ParseTestResults(xml);
        var c = new CheckResult { Category = CheckCategory.Tests, Label = "Tests EditMode (Unity Test Framework)", ExitCode = r.ExitCode, LogFile = Path.GetFileName(log), ExecutedAt = DateTimeOffset.Now };
        if (r.ProjectLocked) { c.Status = CheckStatus.Blocked; c.Details = r.Tail; }
        else if (summary == null) { c.Status = CheckStatus.NotRun; c.Details = $"Aucun résultat de test produit (code {r.ExitCode}) : test framework absent ou aucun test."; }
        else if (summary.Total == 0) { c.Status = CheckStatus.NotRun; c.Details = "Aucun test EditMode trouvé dans le projet."; }
        else if (summary.Failed > 0) { c.Status = CheckStatus.Failed; c.Details = $"{summary.Failed} échec(s) sur {summary.Total} : " + string.Join(", ", summary.FailedTests.Take(5)); }
        else { c.Status = CheckStatus.Passed; c.Details = $"{summary.Passed}/{summary.Total} tests réussis{(summary.Skipped > 0 ? $", {summary.Skipped} ignoré(s)" : "")}."; }
        return c;
    }

    // ------------------------------------------------------------------ diff, rapport, intégration

    public async Task<GitDiff?> DiffAsync()
    {
        var run = ActiveRun;
        if (run?.WorktreePath == null || !Directory.Exists(run.WorktreePath)) return null;
        if (IsRunning) return null; // la copie de travail est en cours d'écriture
        await _mutex.WaitAsync();
        try { return await _git.DiffAsync(run.WorktreePath, run.DiffBase); }
        finally { _mutex.Release(); }
    }

    public async Task<string> RunReportAsync()
    {
        var run = ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
        var diff = await DiffAsync();
        return Read(() => Reports.RunReport(run, diff, _config.MaxDiffLinesInReport));
    }

    public string MissionSheet(string missionId)
    {
        var run = ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
        var m = run.Missions.FirstOrDefault(x => x.Id == missionId) ?? throw new WorkshopException("Mission introuvable.");
        return Read(() => Reports.MissionSheet(run, m, m.Launches > 0));
    }

    /// <summary>Commande PowerShell pour ouvrir la session Claude de l'agent dans la copie de travail (relais manuel).</summary>
    public string SessionCommand(string missionId)
    {
        var run = ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
        var m = run.Missions.FirstOrDefault(x => x.Id == missionId) ?? throw new WorkshopException("Mission introuvable.");
        var p = _config.Agents[m.Role];
        var dir = run.WorktreePath ?? "(la copie de travail sera créée au lancement)";
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var lines = new List<string>
        {
            "# Session de " + p.Label + " (" + RoleInfo.Name(m.Role) + ") — abonnement de cet agent uniquement",
            "Get-ChildItem Env: | Where-Object { $_.Name -like 'ANTHROPIC_*' -or $_.Name -like 'CLAUDE_CODE_*' } | ForEach-Object { Remove-Item \"Env:$($_.Name)\" }",
        };
        if (!string.IsNullOrWhiteSpace(p.ConfigDir)) lines.Add("$env:CLAUDE_CONFIG_DIR = " + Q(p.ConfigDir));
        else lines.Add("# Aucun dossier de profil associé à " + p.Label + " : vérifiez ci-dessous que le compte affiché est bien celui de cet agent avant de continuer.");
        lines.Add("Set-Location -LiteralPath " + Q(dir));
        lines.Add("claude auth status --text");
        lines.Add("claude");
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> IntegrateAsync()
    {
        var run = ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
        if (IsRunning) throw new WorkshopException("Une exécution est en cours.");
        if (run.WorktreePath == null) throw new WorkshopException("Rien à intégrer.");
        if (run.Integrated) throw new WorkshopException("Ces modifications ont déjà été intégrées.");
        await _mutex.WaitAsync();
        try
        {
            var head = await _git.HeadAsync(run.WorktreePath) ?? throw new WorkshopException("Copie de travail illisible.");
            var patch = await _git.BinaryPatchAsync(run.WorktreePath, run.DiffBase, head);
            var log = _store.NewLogPath(run.Id, "integration");
            var patchFile = Path.ChangeExtension(log, ".patch");
            await File.WriteAllTextAsync(patchFile, patch);
            var projectStatus = await _git.StatusAsync(run.ProjectPath);
            var notes = new List<string>();
            if (projectStatus.Head != run.BaseCommit) notes.Add($"Le projet a changé depuis l'import ({Protocol.Short(run.BaseCommit)} → {projectStatus.HeadShort}) : application en 3 voies.");
            if (UnityProject.IsOpenInEditor(run.ProjectPath)) notes.Add("Le projet est ouvert dans Unity : l'éditeur va réimporter les fichiers modifiés.");
            var (ok, message) = await _git.ApplyPatchAsync(run.ProjectPath, patch, log);
            if (ok)
            {
                run.Integrated = true;
                run.Log("Intégration dans le projet : " + message);
            }
            else run.Log("Intégration refusée : " + message);
            Save(run);
            notes.Add(message);
            notes.Add($"Patch conservé : {patchFile}");
            if (!ok) throw new WorkshopException(string.Join(' ', notes));
            return string.Join(' ', notes);
        }
        finally { _mutex.Release(); }
    }

    public string OpenInUnity(string target)
    {
        var run = ActiveRun;
        var path = target == "worktree" ? run?.WorktreePath : _config.ActiveProjectPath;
        if (path == null || !Directory.Exists(path)) throw new WorkshopException("Projet introuvable.");
        var info = UnityProject.Read(path);
        var editor = _locator.Resolve(info.Version, _config.UnityEditorPath);
        if (editor.Path == null) throw new WorkshopException(editor.Message);
        if (UnityProject.IsOpenInEditor(path)) return "Ce projet est déjà ouvert dans Unity.";
        var psi = new ProcessStartInfo { FileName = editor.Path, UseShellExecute = false };
        psi.ArgumentList.Add("-projectPath");
        psi.ArgumentList.Add(path);
        Process.Start(psi);
        return $"Unity {editor.Version} s'ouvre sur {path}.";
    }

    // ------------------------------------------------------------------ agents

    public void UpdateAgent(AgentRole role, AgentProfile incoming)
    {
        if (IsRunning) throw new WorkshopException("Arrêtez l'exécution avant de modifier un agent.");
        var p = _config.Agents[role];
        var dirChanged = !string.Equals(p.ConfigDir, incoming.ConfigDir, StringComparison.Ordinal);
        p.Mode = incoming.Mode;
        p.ConfigDir = string.IsNullOrWhiteSpace(incoming.ConfigDir) ? null : incoming.ConfigDir.Trim().Trim('"');
        // Mode Claude Code sans dossier : dossier par défaut, celui que crée scripts\New-ClaudeProfile.ps1.
        if (p.Mode == AgentMode.ClaudeCode && p.ConfigDir == null) p.ConfigDir = DefaultProfileDir(role);
        p.ExpectedAccount = string.IsNullOrWhiteSpace(incoming.ExpectedAccount) ? null : incoming.ExpectedAccount.Trim();
        p.SimulationScenario = string.IsNullOrWhiteSpace(incoming.SimulationScenario) ? "normal" : incoming.SimulationScenario;
        // Changer de dossier (donc potentiellement de compte) impose de confirmer à nouveau les réglages de facturation.
        var confirmed = incoming.ExtraUsageDisabledConfirmed && !(dirChanged && p.ExtraUsageDisabledConfirmed);
        if (confirmed && !p.ExtraUsageDisabledConfirmed) p.ConfirmedAt = DateTimeOffset.Now;
        p.ExtraUsageDisabledConfirmed = confirmed;
        if (!confirmed) p.ConfirmedAt = null;
        p.LastCheck = null;
        SaveConfig();
    }

    public async Task<AuthCheck> VerifyAgentAsync(AgentRole role)
    {
        var p = _config.Agents[role];
        var check = await _verifier.VerifyAsync(p, ActiveRun?.WorktreePath ?? _config.ActiveProjectPath);
        p.LastCheck = check;
        SaveConfig();
        return check;
    }

    // ------------------------------------------------------------------ utilitaires

    public string DefaultProfileDir(AgentRole role) => Path.Combine(_store.ProfilesDir, role.ToString().ToLowerInvariant());

    /// <summary>
    /// Aligne la version de la démo sur le Unity 6 installé le plus récent, pour éviter l'avertissement
    /// de version à l'ouverture. Sans Unity 6 installé, la version d'origine est conservée.
    /// </summary>
    private string? AlignDemoVersion(string demoDir)
    {
        var current = UnityProject.Read(demoDir).Version;
        if (_config.UnityEditorPath != null || current == null) return null;
        var best = _locator.FindInstalled().FirstOrDefault(c => c.Version.StartsWith("6000.", StringComparison.Ordinal));
        if (best == null || best.Version == current) return null;
        File.WriteAllText(Path.Combine(demoDir, "ProjectSettings", "ProjectVersion.txt"), $"m_EditorVersion: {best.Version}\n");
        return $"Démo alignée sur Unity {best.Version}, installé sur ce PC.";
    }

    private static string ModeLabel(AgentMode mode) => mode switch
    {
        AgentMode.ClaudeCode => "Claude Code",
        AgentMode.Simulated => "simulé",
        _ => "relais manuel",
    };

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void CopyDirectory(string src, string dst)
    {
        foreach (var dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, dir);
            if (GitService.UnityGeneratedDirs.Any(g => rel == g || rel.StartsWith(g + Path.DirectorySeparatorChar))) continue;
            Directory.CreateDirectory(Path.Combine(dst, rel));
        }
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            if (GitService.UnityGeneratedDirs.Any(g => rel.StartsWith(g + Path.DirectorySeparatorChar))) continue;
            var target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        var gi = Path.Combine(dst, ".gitignore");
        if (!File.Exists(gi)) File.WriteAllText(gi, UnityGitIgnore);
    }

    public const string UnityGitIgnore = "/[Ll]ibrary/\n/[Tt]emp/\n/[Oo]bj/\n/[Bb]uild/\n/[Bb]uilds/\n/[Ll]ogs/\n/[Uu]ser[Ss]ettings/\n/.vs/\n*.csproj\n*.sln\n*.pidb\n*.suo\n*.user\n";
}
