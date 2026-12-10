using System.Text.Json.Nodes;
using UnityWorkshop.Models;
using UnityWorkshop.Services;

namespace UnityWorkshop.Tests;

/// <summary>Environnement de test isolé : dossier de données temporaire et copie de la démo versionnée avec Git.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "uw-tests", Guid.NewGuid().ToString("N")[..10]);
    public WorkshopStore Store { get; }
    public WorkshopService Service { get; private set; }
    public static string RepoRoot { get; } = FindRepoRoot();

    public Sandbox()
    {
        Directory.CreateDirectory(Root);
        Store = new WorkshopStore(Path.Combine(Root, "data"));
        Service = NewService();
    }

    /// <summary>Simule un redémarrage du Workshop sur les mêmes données.</summary>
    public WorkshopService Restart() => Service = NewService();

    private WorkshopService NewService() => new(Store, RepoRoot, new UnityLocator(Array.Empty<string>()));

    public async Task<string> PrepareDemoAsync()
    {
        var msg = await Service.PrepareDemoAsync();
        Assert.Contains("Démo copiée", msg);
        return Service.Config.ActiveProjectPath!;
    }

    public void SetAgents(AgentMode mode, string scenario = "normal", AgentRole? only = null, string? onlyScenario = null)
    {
        foreach (var (role, p) in Service.Config.Agents)
        {
            p.Mode = mode;
            p.SimulationScenario = only == role && onlyScenario != null ? onlyScenario : scenario;
        }
        Service.SaveConfig();
    }

    public async Task<string> HeadAsync(string dir) => (await new GitService().HeadAsync(dir))!;

    public static string DashPlan(string? baseCommit)
    {
        var plan = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, "demo", "scenarios", "dash", "plan.example.json")))!.AsObject();
        if (baseCommit == null) plan.Remove("baseCommit"); else plan["baseCommit"] = baseCommit;
        return "Voici le plan :\n```json\n" + plan.ToJsonString() + "\n```\nBonne exécution.";
    }

    public async Task<Run> ImportDashPlanAsync()
    {
        var project = Service.Config.ActiveProjectPath!;
        var (v, run) = await Service.ImportPlanAsync(DashPlan(await HeadAsync(project)));
        Assert.True(v.Ok, string.Join("; ", v.Errors.Select(e => e.Path + " " + e.Message)));
        return run!;
    }

    public async Task RunToIdleAsync()
    {
        await Service.StartAsync();
        await Service.WaitIdleAsync().WaitAsync(TimeSpan.FromMinutes(2));
    }

    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 20000)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if ((DateTime.UtcNow - start).TotalMilliseconds > timeoutMs) throw new TimeoutException("Condition non atteinte.");
            await Task.Delay(50);
        }
    }

    public static string ResultJson(Run run, string missionId, string? baseCommit = null, string status = "done", string? runId = null) =>
        "Résultat :\n```json\n" + new JsonObject
        {
            ["format"] = Protocol.ResultFormat,
            ["runId"] = runId ?? run.Id,
            ["missionId"] = missionId,
            ["baseCommit"] = baseCommit ?? run.BaseCommit,
            ["status"] = status,
            ["summary"] = "Travail réalisé en relais manuel.",
            ["filesChanged"] = new JsonArray("Assets/Scripts/PlayerDash.cs"),
            ["checks"] = new JsonArray(),
        }.ToJsonString() + "\n```";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "demo", "WorkshopDemo"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Racine du dépôt introuvable.");
    }

    public void Dispose()
    {
        try { Service.StopAsync().Wait(TimeSpan.FromSeconds(10)); } catch { }
        try { ForceDelete(Root); } catch { }
    }

    private static void ForceDelete(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }
}
