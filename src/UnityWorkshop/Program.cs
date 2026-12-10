using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using UnityWorkshop.Models;
using UnityWorkshop.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<JsonOptions>(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = Json.Options.PropertyNamingPolicy;
    o.SerializerOptions.DefaultIgnoreCondition = Json.Options.DefaultIgnoreCondition;
    o.SerializerOptions.Encoder = Json.Options.Encoder;
    foreach (var c in Json.Options.Converters) o.SerializerOptions.Converters.Add(c);
});

var dataDir = builder.Configuration["DataDir"] ?? WorkshopStore.DefaultDataDir();
var repoRoot = RepoLocator.Find(builder.Environment.ContentRootPath, AppContext.BaseDirectory);
builder.Services.AddSingleton(new WorkshopStore(dataDir));
builder.Services.AddSingleton(sp => new WorkshopService(sp.GetRequiredService<WorkshopStore>(), repoRoot));

var app = builder.Build();

// Le Workshop n'écoute que sur la machine locale. Pour les écritures, l'en-tête X-Workshop est exigé :
// une page web tierce ne peut pas l'envoyer sans requête préalable CORS, que le Workshop n'autorise pas.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Workshop"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsJsonAsync(new { error = "Requête refusée (en-tête X-Workshop manquant)." });
        return;
    }
    try { await next(); }
    catch (Exception ex) when (ex is WorkshopException or GitException)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

api.MapGet("/state", async (WorkshopService ws) =>
{
    var snap = await ws.SnapshotAsync();
    var run = ws.ActiveRun;
    // Sérialisé sous verrou : la boucle d'exécution peut modifier l'exécution en parallèle.
    return Results.Text(ws.Read(() => JsonSerializer.Serialize(new
    {
        dataDir = ws.Store.DataDir,
        demoAvailable = ws.DemoSource != null,
        isRunning = ws.IsRunning,
        project = snap == null ? null : new
        {
            snap.Path,
            snap.Name,
            unity = snap.Unity,
            editor = new { snap.Editor.Path, snap.Editor.Version, snap.Editor.Match, snap.Editor.Message, installed = snap.Editor.Installed },
            git = new { snap.Git.IsRepo, snap.Git.Branch, snap.Git.Head, snap.Git.HeadShort, snap.Git.IsDirty, changes = snap.Git.Changes.Take(30), changeCount = snap.Git.Changes.Count, snap.Git.Error },
            openInEditor = UnityProject.IsOpenInEditor(snap.Path),
        },
        unityEditorPath = ws.Config.UnityEditorPath,
        agents = ws.Config.Agents.Values.Select(a => new
        {
            a.Role, a.Label, roleName = RoleInfo.Name(a.Role), a.Mode, a.ConfigDir, a.ExpectedAccount,
            a.ExtraUsageDisabledConfirmed, a.ConfirmedAt, a.SimulationScenario, a.LastCheck,
        }),
        run,
    }, Json.Compact)), "application/json; charset=utf-8");
});

api.MapPost("/project/select", async (WorkshopService ws, PathBody b) => { await ws.SelectProjectAsync(b.Path ?? ""); return Results.Ok(new { message = "Projet sélectionné." }); });
api.MapPost("/project/demo", async (WorkshopService ws) => Results.Ok(new { message = await ws.PrepareDemoAsync() }));
api.MapPost("/project/init-git", async (WorkshopService ws) => { await ws.InitGitAsync(); return Results.Ok(new { message = "Dépôt Git initialisé." }); });
api.MapPost("/unity/editor", (WorkshopService ws, PathBody b) => { ws.SetUnityEditor(b.Path); return Results.Ok(new { message = string.IsNullOrWhiteSpace(b.Path) ? "Détection automatique rétablie." : "Éditeur enregistré." }); });
api.MapPost("/unity/open", (WorkshopService ws, TargetBody b) => Results.Ok(new { message = ws.OpenInUnity(b.Target ?? "project") }));

api.MapGet("/lead/briefing", async (WorkshopService ws) =>
{
    var snap = await ws.SnapshotAsync() ?? throw new WorkshopException("Sélectionnez d'abord un projet.");
    return Results.Text(ws.Read(() => Reports.LeadBriefing(snap, ws.ActiveRun)), "text/plain; charset=utf-8");
});

api.MapPost("/plan/validate", async (WorkshopService ws, TextBody b) =>
{
    var v = await ws.ValidatePlanAsync(b.Text ?? "", b.Correction);
    return Results.Json(ValidationDto(v), Json.Compact);
});
api.MapPost("/plan/import", async (WorkshopService ws, TextBody b) =>
{
    if (b.Correction)
    {
        var vc = await ws.ImportCorrectionAsync(b.Text ?? "");
        return Results.Json(ValidationDto(vc), Json.Compact, statusCode: vc.Ok ? 200 : 422);
    }
    var (v, run) = await ws.ImportPlanAsync(b.Text ?? "");
    return Results.Json(ValidationDto(v), Json.Compact, statusCode: run != null ? 200 : 422);
});

api.MapPost("/run/start", async (WorkshopService ws) => { await ws.StartAsync(); return Results.Ok(new { message = "Exécution lancée." }); });
api.MapPost("/run/stop", async (WorkshopService ws) => { await ws.StopAsync(); return Results.Ok(new { message = "Exécution arrêtée. Le travail enregistré est conservé." }); });
api.MapPost("/run/archive", async (WorkshopService ws) => { await ws.ArchiveAsync(); return Results.Ok(new { message = "Exécution archivée." }); });
api.MapPost("/run/checks", async (WorkshopService ws) => { await ws.RunChecksAsync(); return Results.Ok(new { message = "Vérifications terminées." }); });
api.MapPost("/run/integrate", async (WorkshopService ws) => Results.Ok(new { message = await ws.IntegrateAsync() }));
api.MapGet("/run/report", async (WorkshopService ws) => Results.Text(await ws.RunReportAsync(), "text/plain; charset=utf-8"));
api.MapGet("/run/diff", async (WorkshopService ws) =>
{
    var d = await ws.DiffAsync();
    return d == null
        ? Results.Json(new { available = false, files = Array.Empty<object>(), stat = "", patch = "" }, Json.Compact)
        : Results.Json(new { available = true, files = d.Files, stat = d.Stat, patch = d.Patch }, Json.Compact);
});
api.MapGet("/run/mission/{id}/sheet", (WorkshopService ws, string id) => Results.Text(ws.MissionSheet(id), "text/plain; charset=utf-8"));
api.MapGet("/run/mission/{id}/command", (WorkshopService ws, string id) => Results.Text(ws.SessionCommand(id), "text/plain; charset=utf-8"));
api.MapPost("/run/mission/{id}/result", async (WorkshopService ws, string id, TextBody b) =>
{
    var issues = await ws.SubmitManualResultAsync(id, b.Text ?? "");
    return issues.Count == 0 ? Results.Ok(new { message = "Résultat enregistré." }) : Results.Json(new { errors = issues }, Json.Compact, statusCode: 422);
});
api.MapGet("/run/logs/{name}", (WorkshopService ws, string name) =>
{
    var run = ws.ActiveRun ?? throw new WorkshopException("Aucune exécution active.");
    var dir = ws.Store.RunLogDir(run.Id);
    var path = Path.GetFullPath(Path.Combine(dir, WorkshopStore.SafeName(name)));
    if (!path.StartsWith(Path.GetFullPath(dir), StringComparison.Ordinal) || !File.Exists(path)) return Results.NotFound();
    var text = File.ReadAllText(path);
    if (File.Exists(path + ".process.txt")) text += "\n\n# --- processus Unity ---\n" + File.ReadAllText(path + ".process.txt");
    return Results.Text(text.Length > 400_000 ? "…(début tronqué)…\n" + text[^400_000..] : text, "text/plain; charset=utf-8");
});

api.MapPost("/agents/{role}", (WorkshopService ws, string role, AgentProfile body) =>
{
    if (!RoleInfo.TryParse(role, out var r)) return Results.BadRequest(new { error = "Rôle inconnu." });
    ws.UpdateAgent(r, body);
    return Results.Ok(new { message = "Agent enregistré. Vérifiez sa connexion." });
});
api.MapPost("/agents/{role}/verify", async (WorkshopService ws, string role) =>
{
    if (!RoleInfo.TryParse(role, out var r)) return Results.BadRequest(new { error = "Rôle inconnu." });
    return Results.Json(await ws.VerifyAgentAsync(r), Json.Compact);
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    var ws = app.Services.GetRequiredService<WorkshopService>();
    ws.StopAsync().Wait(TimeSpan.FromSeconds(20));
});

app.Logger.LogInformation("Unity Workshop — données locales : {DataDir}", dataDir);
app.Run();

static object ValidationDto(PlanValidation v) => new
{
    ok = v.Ok,
    errors = v.Errors,
    warnings = v.Warnings,
    isCorrection = v.IsCorrection,
    objective = v.Objective,
    missions = v.Missions.Select(m => new { m.Id, m.Role, roleName = RoleInfo.Name(m.Role), m.Title, m.DependsOn, m.Corrects, m.Acceptance, m.Files }),
};

record PathBody(string? Path);
record TargetBody(string? Target);
record TextBody(string? Text, bool Correction = false);

static class RepoLocator
{
    /// <summary>Remonte les dossiers pour trouver la racine du dépôt (contenant demo/WorkshopDemo).</summary>
    public static string? Find(params string[] starts)
    {
        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; dir != null && i < 8; i++, dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "demo", "WorkshopDemo"))) return dir.FullName;
        }
        return null;
    }
}

public partial class Program;
