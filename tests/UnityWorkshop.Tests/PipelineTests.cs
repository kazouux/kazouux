using UnityWorkshop.Models;
using UnityWorkshop.Services;

namespace UnityWorkshop.Tests;

/// <summary>Parcours complet avec agents simulés : Git réel, copies de travail réelles, Unity indisponible (cloud).</summary>
[Collection("pipeline")]
public class PipelineTests
{
    [Fact]
    public async Task DashScenario_RunsAllRolesInOrder_RecordsResults_AndShowsDiff()
    {
        using var sb = new Sandbox();
        var project = await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated);
        var run = await sb.ImportDashPlanAsync();
        Assert.Equal(RunStatus.Ready, run.Status);

        await sb.RunToIdleAsync();

        run = sb.Service.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.All(run.Missions, m => Assert.Equal(MissionStatus.Done, m.Status));
        // Ordre des dépendances respecté : M1 avant M2, M3 en dernier.
        Assert.True(run.Missions[0].FinishedAt <= run.Missions[1].StartedAt);
        Assert.True(run.Missions[1].FinishedAt <= run.Missions[2].StartedAt);
        Assert.Equal(new[] { "WorkshopDemo.EditorTools.Workshop.DashSetup.Apply" }, run.Missions[1].Result!.EditorMethods);

        // Le projet d'origine n'est pas modifié tant que l'utilisateur n'a pas intégré.
        Assert.False(File.Exists(Path.Combine(project, "Assets", "Scripts", "PlayerDash.cs")));
        Assert.True(File.Exists(Path.Combine(run.WorktreePath!, "Assets", "Scripts", "PlayerDash.cs")));

        var diff = (await sb.Service.DiffAsync())!;
        Assert.Contains(diff.Files, f => f.Path == "Assets/Scripts/PlayerDash.cs" && f.Status == "ajouté");
        Assert.Contains(diff.Files, f => f.Path == "Assets/Scripts/DemoInput.cs" && f.Status == "modifié");
        Assert.Contains("+        public static bool DashPressed()", diff.Patch);

        // Vérifications : catégories distinctes, rien de présenté comme réussi sans avoir été exécuté.
        Assert.Equal(CheckStatus.Passed, run.Checks.Single(c => c.Category == CheckCategory.Files).Status);
        Assert.Equal(CheckStatus.Unavailable, run.Checks.Single(c => c.Category == CheckCategory.Compilation).Status);
        Assert.Equal(CheckStatus.Unavailable, run.Checks.Single(c => c.Category == CheckCategory.Tests).Status);
        Assert.Equal(CheckStatus.Todo, run.Checks.Single(c => c.Category == CheckCategory.ManualPlay).Status);
        Assert.Equal(CheckStatus.Passed, run.Checks.Single(c => c.Category == CheckCategory.AgentReview).Status);

        var report = await sb.Service.RunReportAsync();
        Assert.Contains("Compilation C# — [indisponible]", report);
        Assert.Contains("Essai en jeu — [à faire]", report);
        Assert.Contains("Assets/Scripts/PlayerDash.cs", report);
        Assert.Contains("Tentatives de correction : M1 : 2 restante(s)", report);

        // Persistance : un redémarrage relit l'exécution telle quelle.
        var reloaded = sb.Restart().ActiveRun!;
        Assert.Equal(RunStatus.Completed, reloaded.Status);
        Assert.Equal(3, reloaded.Missions.Count(m => m.Result != null));

        // Intégration : diff appliqué dans le projet, sans commit.
        var msg = await sb.Service.IntegrateAsync();
        Assert.Contains("non committées", msg);
        Assert.True(File.Exists(Path.Combine(project, "Assets", "Scripts", "PlayerDash.cs")));
        var status = await new GitService().StatusAsync(project);
        Assert.True(status.IsDirty);
        Assert.Equal(run.BaseCommit, status.Head);
    }

    [Fact]
    public async Task QuotaExhausted_PausesMission_KeepsWork_AndResumesWithoutReplayingDoneMissions()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated, only: AgentRole.Integration, onlyScenario: "quota");
        await sb.ImportDashPlanAsync();

        await sb.RunToIdleAsync();
        var run = sb.Service.ActiveRun!;
        var (m1, m2, m3) = (run.Missions[0], run.Missions[1], run.Missions[2]);
        Assert.Equal(MissionStatus.Done, m1.Status);
        Assert.Equal(MissionStatus.WaitingQuota, m2.Status);
        Assert.Equal(MissionStatus.Pending, m3.Status);
        Assert.Equal(RunStatus.WaitingQuota, run.Status);
        Assert.NotNull(m2.QuotaResetText);
        Assert.Contains("En attente de quota", run.StatusDetail);
        Assert.Contains("Aucun autre compte", m2.StatusDetail);
        var m1Commit = m1.CommitAfter;

        // Redémarrage du Workshop pendant l'attente : l'état est conservé.
        sb.Restart();
        Assert.Equal(MissionStatus.WaitingQuota, sb.Service.ActiveRun!.Missions[1].Status);

        await sb.RunToIdleAsync();
        run = sb.Service.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal(1, run.Missions[0].Launches);            // M1 n'est pas rejouée
        Assert.Equal(m1Commit, run.Missions[0].CommitAfter);
        Assert.Equal(2, run.Missions[1].Launches);            // M2 reprise une fois
        Assert.Null(run.Missions[1].QuotaResetText);
    }

    [Fact]
    public async Task QuotaExhausted_WithoutProviderResetTime_ShowsNoInventedTime()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated, only: AgentRole.Gameplay, onlyScenario: "quota-sans-heure");
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();
        var m1 = sb.Service.ActiveRun!.Missions[0];
        Assert.Equal(MissionStatus.WaitingQuota, m1.Status);
        Assert.Null(m1.QuotaResetText);
        Assert.Null(m1.QuotaResetAt);
        Assert.Contains("non communiquée", sb.Service.ActiveRun!.StatusDetail);
    }

    [Fact]
    public async Task UnknownBillingMode_DisablesAutomation_AndManualRelayCompletesTheMission()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated, only: AgentRole.Gameplay, onlyScenario: "facturation-inconnue");
        var run = await sb.ImportDashPlanAsync();

        await sb.RunToIdleAsync();
        run = sb.Service.ActiveRun!;
        var m1 = run.Missions[0];
        Assert.Equal(MissionStatus.WaitingManual, m1.Status);
        Assert.Contains("Automatisation désactivée", m1.StatusDetail);
        Assert.Equal(0, m1.Launches); // aucun lancement automatique
        Assert.Equal(AuthState.Unverified, sb.Service.Config.Agents[AgentRole.Gameplay].LastCheck!.State);
        Assert.Equal(RunStatus.Paused, run.Status);

        // La fiche et la commande de session sont disponibles.
        Assert.Contains("\"missionId\": \"M1\"", sb.Service.MissionSheet("M1"));
        Assert.Contains("CLAUDE_CODE_*", sb.Service.SessionCommand("M1"));

        // Résultat d'une autre version : refusé, rien n'est intégré.
        var refused = await sb.Service.SubmitManualResultAsync("M1", Sandbox.ResultJson(run, "M1", baseCommit: "deadbeefdeadbeef"));
        Assert.Contains(refused, i => i.Path == "baseCommit");
        Assert.Equal(MissionStatus.WaitingManual, run.Missions[0].Status);

        // Relais manuel : la session de l'agent écrit dans la copie de travail, puis le résultat est collé.
        var src = Path.Combine(Sandbox.RepoRoot, "demo", "scenarios", "dash", "gameplay", "files");
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(run.WorktreePath!, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, true);
        }
        var accepted = await sb.Service.SubmitManualResultAsync("M1", Sandbox.ResultJson(run, "M1"));
        Assert.Empty(accepted);
        await sb.Service.WaitIdleAsync().WaitAsync(TimeSpan.FromMinutes(1));

        run = sb.Service.ActiveRun!;
        Assert.Equal("relais manuel", run.Missions[0].Result!.Source);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Contains((await sb.Service.DiffAsync())!.Files, f => f.Path == "Assets/Scripts/PlayerDash.cs");
    }

    [Fact]
    public async Task InterruptedMission_KeepsPartialWork_AndResumes()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated, only: AgentRole.Gameplay, onlyScenario: "interruption");
        await sb.ImportDashPlanAsync();

        await sb.Service.StartAsync();
        string? partial = null;
        await Sandbox.WaitUntilAsync(() =>
        {
            var wt = sb.Service.ActiveRun?.WorktreePath;
            partial = wt == null ? null : Path.Combine(wt, "Assets", "Scripts", "WORKSHOP_PARTIAL.txt");
            return partial != null && File.Exists(partial);
        });
        await sb.Service.StopAsync();

        var run = sb.Service.ActiveRun!;
        Assert.Equal(MissionStatus.Interrupted, run.Missions[0].Status);
        Assert.Equal(RunStatus.Paused, run.Status);
        Assert.True(File.Exists(partial));
        Assert.Contains(run.Events, e => e.Message.Contains("travail partiel enregistré"));

        // Redémarrage simulé, puis reprise : la mission reprend (session réutilisée) et se termine.
        sb.Restart();
        await sb.RunToIdleAsync();
        run = sb.Service.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal(2, run.Missions[0].Launches);
        Assert.False(File.Exists(partial));
    }

    [Fact]
    public async Task CrashDuringMission_IsRecoveredAsInterrupted()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated);
        var run = await sb.ImportDashPlanAsync();
        run.Missions[0].Status = MissionStatus.Running;
        run.Status = RunStatus.Running;
        sb.Store.SaveRun(run);

        var recovered = sb.Restart().ActiveRun!;
        Assert.Equal(MissionStatus.Interrupted, recovered.Missions[0].Status);
        Assert.Equal(RunStatus.Paused, recovered.Status);
    }

    [Fact]
    public async Task ResultForAnotherMission_IsBlocked_NotIntegrated()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated, only: AgentRole.Gameplay, onlyScenario: "resultat-autre-mission");
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();
        var run = sb.Service.ActiveRun!;
        Assert.Equal(MissionStatus.Blocked, run.Missions[0].Status);
        Assert.Null(run.Missions[0].Result);
        Assert.Contains("AUTRE-MISSION", run.Missions[0].StatusDetail);
        Assert.Equal(MissionStatus.Blocked, run.Missions[1].Status);
        Assert.StartsWith("Dépend de M1", run.Missions[1].StatusDetail);
    }

    [Fact]
    public async Task FailedMission_BlocksDependents_UntilATargetedCorrectionSucceeds()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated, only: AgentRole.Gameplay, onlyScenario: "echec");
        var run = await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();
        run = sb.Service.ActiveRun!;
        Assert.Equal(MissionStatus.Failed, run.Missions[0].Status);
        Assert.Equal(RunStatus.Blocked, run.Status);

        sb.SetAgents(AgentMode.Simulated);
        var correction = """
            ```json
            {"format":"unity-workshop/plan@1","kind":"correction","baseCommit":"BASE","objective":"Corriger M1",
             "missions":[{"id":"M1b","role":"gameplay","title":"Corriger le dash","objective":"Corriger l'échec","context":"",
                          "files":[],"dependsOn":[],"acceptance":["Le dash compile"],"corrects":"M1"}]}
            ```
            """.Replace("BASE", run.BaseCommit);
        var v = await sb.Service.ImportCorrectionAsync(correction);
        Assert.True(v.Ok, string.Join("; ", v.Errors.Select(e => e.Message)));
        await sb.RunToIdleAsync();
        run = sb.Service.ActiveRun!;
        Assert.Equal(MissionStatus.Done, run.Missions.Single(m => m.Id == "M1b").Status);
        Assert.Equal(MissionStatus.Done, run.Missions.Single(m => m.Id == "M2").Status);
        Assert.Equal(RunStatus.Completed, run.Status);
    }

    [Fact]
    public async Task LocalChanges_AreKeptAsContext_ExcludedFromAgentDiff_AndPreservedOnIntegration()
    {
        using var sb = new Sandbox();
        var project = await sb.PrepareDemoAsync();
        var follow = Path.Combine(project, "Assets", "Scripts", "CameraFollow.cs");
        await File.AppendAllTextAsync(follow, "// modification locale de l'utilisateur\n");
        await File.WriteAllTextAsync(Path.Combine(project, "NOTES.txt"), "notes locales\n");
        sb.SetAgents(AgentMode.Simulated);
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();

        var run = sb.Service.ActiveRun!;
        Assert.NotNull(run.LocalChangesCommit);
        Assert.Contains("modification locale", await File.ReadAllTextAsync(Path.Combine(run.WorktreePath!, "Assets", "Scripts", "CameraFollow.cs")));
        var diff = (await sb.Service.DiffAsync())!;
        Assert.DoesNotContain(diff.Files, f => f.Path.EndsWith("CameraFollow.cs") || f.Path == "NOTES.txt");

        await sb.Service.IntegrateAsync();
        Assert.Contains("modification locale", await File.ReadAllTextAsync(follow));
        Assert.True(File.Exists(Path.Combine(project, "NOTES.txt")));
        Assert.True(File.Exists(Path.Combine(project, "Assets", "Scripts", "PlayerDash.cs")));
    }

    [Fact]
    public async Task OnlyOneRunAtATime()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        await sb.ImportDashPlanAsync();
        var v = await sb.Service.ValidatePlanAsync(Sandbox.DashPlan(sb.Service.ActiveRun!.BaseCommit), correction: false);
        Assert.Contains(v.Errors, e => e.Message.Contains("une exécution à la fois"));
        await sb.Service.ArchiveAsync();
        var again = await sb.Service.ValidatePlanAsync(Sandbox.DashPlan(sb.Service.ActiveRun?.BaseCommit ?? await sb.HeadAsync(sb.Service.Config.ActiveProjectPath!)), correction: false);
        Assert.True(again.Ok);
    }

    [Fact]
    public async Task ManualMode_IsTheDefault_AndNeverLaunchesAnything()
    {
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        Assert.All(sb.Service.Config.Agents.Values, a => Assert.Equal(AgentMode.Manual, a.Mode));
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();
        var run = sb.Service.ActiveRun!;
        Assert.Equal(MissionStatus.WaitingManual, run.Missions[0].Status);
        Assert.Equal(0, run.Missions[0].Launches);
        Assert.Equal(MissionStatus.Pending, run.Missions[1].Status);
    }
}

/// <summary>Comportement avec la configuration par défaut de Git pour Windows (core.autocrlf=true).</summary>
[Collection("pipeline")]
public class LineEndingTests
{
    /// <summary>Fichier de configuration Git globale temporaire : même priorité que la configuration de Git pour Windows.</summary>
    private sealed class GitConfigOverride : IDisposable
    {
        private readonly string? _previous = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        private readonly string _file = Path.Combine(Path.GetTempPath(), "uw-gitconfig-" + Guid.NewGuid().ToString("N"));
        public GitConfigOverride(string section, string key, string value)
        {
            File.WriteAllText(_file, $"[{section}]\n\t{key} = {value}\n");
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", _file);
        }
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", _previous);
            try { File.Delete(_file); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task AutoCrlf_UntouchedFilesAreNeverCommittedAsChanged()
    {
        using var crlf = new GitConfigOverride("core", "autocrlf", "true");
        using var sb = new Sandbox();
        var git = new GitService();
        var project = Path.Combine(sb.Root, "p");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "A.cs"), "a\nb\nc\n");
        File.WriteAllText(Path.Combine(project, "B.cs"), "x\ny\n");
        await git.InitAsync(project, "base");
        var baseCommit = (await git.HeadAsync(project))!;
        var (wt, _, _) = await git.CreateIsolatedWorktreeAsync(project, Path.Combine(sb.Root, "wt"), "workshop/t", baseCommit);
        Assert.Contains("\r\n", File.ReadAllText(Path.Combine(wt, "B.cs")));

        // Un agent modifie A.cs ; B.cs est seulement relu (date changée), comme le fait un éditeur ou Unity.
        File.WriteAllText(Path.Combine(wt, "A.cs"), "a\nb\nNEW\nc\n");
        File.SetLastWriteTimeUtc(Path.Combine(wt, "B.cs"), DateTime.UtcNow.AddMinutes(1));
        await git.CommitAllAsync(wt, "M1");

        var diff = await git.DiffAsync(wt, baseCommit);
        Assert.Equal(new[] { "A.cs" }, diff.Files.Select(f => f.Path).ToArray());
        var (ok, msg) = await git.ApplyPatchAsync(project, await git.BinaryPatchAsync(wt, baseCommit, "HEAD"), null);
        Assert.True(ok, msg);
        Assert.Contains("NEW", File.ReadAllText(Path.Combine(project, "A.cs")));
    }

    [Fact]
    public async Task AutoCrlf_OnlyAgentFilesAreInTheDiff_AndIntegrationApplies()
    {
        using var crlf = new GitConfigOverride("core", "autocrlf", "true");
        using var sb = new Sandbox();
        var project = await sb.PrepareDemoAsync();
        sb.SetAgents(AgentMode.Simulated);
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();
        var run = sb.Service.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);

        // La copie de travail est bien extraite en CRLF : le réglage est actif.
        Assert.Contains("\r\n", File.ReadAllText(Path.Combine(run.WorktreePath!, "Assets", "Scripts", "PlayerController.cs")));

        var diff = (await sb.Service.DiffAsync())!;
        Assert.DoesNotContain(diff.Files, f => f.Path == "Assets/Scripts/PlayerController.cs");
        Assert.DoesNotContain(diff.Files, f => f.Path == "Packages/manifest.json");
        Assert.Contains(diff.Files, f => f.Path == "Assets/Scripts/DemoInput.cs");

        var msg = await sb.Service.IntegrateAsync();
        Assert.Contains("non committées", msg);
        Assert.Contains("DashPressed", File.ReadAllText(Path.Combine(project, "Assets", "Scripts", "DemoInput.cs")));
        var status = await new GitService().StatusAsync(project);
        Assert.DoesNotContain(status.Changes, c => c.Contains("PlayerController.cs"));
    }
}
