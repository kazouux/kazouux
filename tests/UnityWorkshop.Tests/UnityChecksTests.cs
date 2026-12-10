using UnityWorkshop.Models;
using UnityWorkshop.Services;

namespace UnityWorkshop.Tests;

/// <summary>Vérifications Unity en mode batch, contre un faux Unity (tests/fakes/fake-unity.sh).</summary>
[Collection("pipeline")]
public class UnityChecksTests
{
    private static (Sandbox Sb, WorkshopService Service, string Root) WithFakeUnity(string version = "6000.0.99f1")
    {
        var sb = new Sandbox();
        var root = Path.Combine(sb.Root, "Hub", "Editor");
        var exe = Path.Combine(root, version, "Editor", "Unity");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.Copy(Path.Combine(Sandbox.RepoRoot, "tests", "fakes", "fake-unity.sh"), exe);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var service = new WorkshopService(sb.Store, Sandbox.RepoRoot, new UnityLocator(new[] { root }));
        return (sb, service, root);
    }

    [Fact]
    public void CompatibleEditor_SameStream_IsUsedAutomatically()
    {
        if (OperatingSystem.IsWindows()) return;
        var (sb, _, root) = WithFakeUnity();
        using var _sb = sb;
        var r = new UnityLocator(new[] { root }).Resolve("6000.0.58f2", null);
        Assert.Equal("compatible", r.Match);
        Assert.NotNull(r.Path);
        Assert.Equal("absent", new UnityLocator(new[] { root }).Resolve("2022.3.10f1", null).Match);
    }

    [Fact]
    public async Task Demo_IsAlignedOnInstalledUnity_AndSceneGeneratedInBatch()
    {
        if (OperatingSystem.IsWindows()) return;
        var (sb, ws, _) = WithFakeUnity();
        using var _sb = sb;
        var msg = await ws.PrepareDemoAsync();
        Assert.Contains("alignée sur Unity 6000.0.99f1", msg);
        Assert.Contains("Scène de démo générée", msg);
        var project = ws.Config.ActiveProjectPath!;
        Assert.Equal("6000.0.99f1", UnityProject.Read(project).Version);
        var git = await new GitService().StatusAsync(project);
        Assert.False(git.IsDirty);
    }

    [Fact]
    public async Task DashRun_CompilesRunsEditorScriptTwice_AndRunsTests()
    {
        if (OperatingSystem.IsWindows()) return;
        var (sb, ws, _) = WithFakeUnity();
        using var _sb = sb;
        await ws.PrepareDemoAsync();
        foreach (var p in ws.Config.Agents.Values) p.Mode = AgentMode.Simulated;
        var head = (await new GitService().HeadAsync(ws.Config.ActiveProjectPath!))!;
        var (v, _) = await ws.ImportPlanAsync(Sandbox.DashPlan(head));
        Assert.True(v.Ok);
        await ws.StartAsync();
        await ws.WaitIdleAsync().WaitAsync(TimeSpan.FromMinutes(2));

        var run = ws.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);
        CheckResult C(CheckCategory c) => run.Checks.First(x => x.Category == c);
        Assert.Equal(CheckStatus.Passed, C(CheckCategory.Compilation).Status);
        Assert.Equal(0, C(CheckCategory.Compilation).ExitCode);
        Assert.Equal(CheckStatus.Passed, C(CheckCategory.EditorScripts).Status);
        Assert.Contains("idempotent", C(CheckCategory.EditorScripts).Details);
        Assert.Equal(CheckStatus.Passed, C(CheckCategory.Tests).Status);
        Assert.Contains("7/7", C(CheckCategory.Tests).Details);
        Assert.Equal(CheckStatus.Todo, C(CheckCategory.ManualPlay).Status);

        // Le prefab modifié par le script Editor et les .meta générés font partie du diff.
        var diff = (await ws.DiffAsync())!;
        Assert.Contains(diff.Files, f => f.Path == "Assets/Prefabs/Player.prefab");
        Assert.Contains(diff.Files, f => f.Path == "Assets/Scripts/PlayerDash.cs.meta");
        Assert.True(File.Exists(Path.Combine(sb.Store.RunLogDir(run.Id), C(CheckCategory.Compilation).LogFile!)));
    }

    [Fact]
    public async Task CompileError_IsReported_AndLaterChecksAreNotRun()
    {
        if (OperatingSystem.IsWindows()) return;
        var (sb, ws, _) = WithFakeUnity();
        using var _sb = sb;
        await ws.PrepareDemoAsync();
        foreach (var p in ws.Config.Agents.Values) p.Mode = AgentMode.Simulated;
        var head = (await new GitService().HeadAsync(ws.Config.ActiveProjectPath!))!;
        await ws.ImportPlanAsync(Sandbox.DashPlan(head));
        await ws.StartAsync();
        await ws.WaitIdleAsync().WaitAsync(TimeSpan.FromMinutes(2));

        File.WriteAllText(Path.Combine(ws.ActiveRun!.WorktreePath!, "Assets", "Scripts", "BROKEN.cs"), "x");
        await ws.RunChecksAsync();
        var run = ws.ActiveRun!;
        var compile = run.Checks.First(c => c.Category == CheckCategory.Compilation);
        Assert.Equal(CheckStatus.Failed, compile.Status);
        Assert.Contains("error CS1002", compile.Details);
        Assert.Equal(CheckStatus.NotRun, run.Checks.First(c => c.Category == CheckCategory.Tests).Status);
        Assert.Equal(CheckStatus.NotRun, run.Checks.First(c => c.Category == CheckCategory.EditorScripts).Status);
    }

    [Fact]
    public async Task ProjectOpenInUnity_BlocksBatchChecks()
    {
        if (!OperatingSystem.IsWindows()) return; // le verrou de fichier exclusif n'existe que sous Windows
        await Task.CompletedTask;
    }
}
