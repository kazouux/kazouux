using System.Text.Json.Nodes;
using UnityWorkshop.Models;
using UnityWorkshop.Services;

namespace UnityWorkshop.Tests;

/// <summary>
/// Le vrai lanceur Claude Code, piloté contre un faux exécutable « claude » (tests/fakes/fake-claude.mjs).
/// Vérifie l'isolation des profils, le nettoyage des variables sensibles et la gestion du quota.
/// </summary>
[Collection("pipeline")]
public class ClaudeCodeRunnerTests
{
    private static readonly string Fake = Path.Combine(Sandbox.RepoRoot, "tests", "fakes", "fake-claude.mjs");

    private static string Profile(Sandbox sb, AgentRole role, object behaviour)
    {
        var dir = Path.Combine(sb.Root, "profiles", role.ToString().ToLowerInvariant());
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "fake.json"), System.Text.Json.JsonSerializer.Serialize(behaviour));
        return dir;
    }

    private static void UseClaudeCode(Sandbox sb, Func<AgentRole, object> behaviour, bool confirm = true)
    {
        sb.Service.Config.ClaudeExecutable = Fake;
        foreach (var (role, p) in sb.Service.Config.Agents)
        {
            p.Mode = AgentMode.ClaudeCode;
            p.ConfigDir = Profile(sb, role, behaviour(role));
            p.ExtraUsageDisabledConfirmed = confirm;
            p.ConfirmedAt = DateTimeOffset.Now;
        }
        sb.Service.SaveConfig();
    }

    private static List<JsonObject> Calls(Sandbox sb, AgentRole role)
    {
        var path = Path.Combine(sb.Service.Config.Agents[role].ConfigDir!, "calls.jsonl");
        return File.Exists(path) ? File.ReadAllLines(path).Select(l => JsonNode.Parse(l)!.AsObject()).ToList() : new();
    }

    [Fact]
    public async Task EachAgentUsesItsOwnProfile_AndNeverReceivesApiKeys()
    {
        if (OperatingSystem.IsWindows()) return; // le faux exécutable est un script node à shebang
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        UseClaudeCode(sb, _ => new { authMethod = "claude.ai" });
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "sk-test-ne-doit-pas-passer");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN", "jeton-test-ne-doit-pas-passer");
        try
        {
            await sb.ImportDashPlanAsync();
            await sb.RunToIdleAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN", null);
        }

        var run = sb.Service.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);
        foreach (var role in Enum.GetValues<AgentRole>())
        {
            var calls = Calls(sb, role);
            Assert.NotEmpty(calls);
            Assert.All(calls, c => Assert.Empty(c["sensitive"]!.AsArray()));
            Assert.All(calls, c => Assert.Equal(sb.Service.Config.Agents[role].ConfigDir, c["configDir"]!.GetValue<string>()));
            var print = calls.Single(c => c["kind"]!.GetValue<string>() == "print");
            Assert.Equal(run.Missions.Single(m => m.Role == role).SessionId, print["sessionId"]!.GetValue<string>());
        }
        Assert.Contains(sb.Service.Config.Agents[AgentRole.Gameplay].LastCheck!.Findings, f => f.Contains("ANTHROPIC_API_KEY") && f.Contains("retirée"));
        Assert.True(File.Exists(Path.Combine(run.WorktreePath!, "Assets", "Scripts", "Fake_M1.cs")));
    }

    [Fact]
    public async Task QuotaFromCli_PausesWithProviderResetTime_ThenResumesSameSession()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        UseClaudeCode(sb, r => r == AgentRole.Gameplay ? new { modes = new[] { "quota", "ok" }, resetUnix = 1893456000 } : new { });
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();

        var m1 = sb.Service.ActiveRun!.Missions[0];
        Assert.Equal(MissionStatus.WaitingQuota, m1.Status);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), m1.QuotaResetAt);
        Assert.Empty(Calls(sb, AgentRole.Integration)); // aucun autre agent n'est utilisé à sa place

        await sb.RunToIdleAsync();
        var run = sb.Service.ActiveRun!;
        Assert.Equal(RunStatus.Completed, run.Status);
        var prints = Calls(sb, AgentRole.Gameplay).Where(c => c["kind"]!.GetValue<string>() == "print").ToList();
        Assert.Equal(2, prints.Count);
        Assert.False(prints[0]["resumed"]!.GetValue<bool>());
        Assert.True(prints[1]["resumed"]!.GetValue<bool>());
        Assert.Equal(prints[0]["sessionId"]!.GetValue<string>(), prints[1]["sessionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task BillingSignal_CutsAutomationForThatAgent()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        UseClaudeCode(sb, r => r == AgentRole.Gameplay ? new { mode = "billing" } : new { });
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();

        var m1 = sb.Service.ActiveRun!.Missions[0];
        Assert.Equal(MissionStatus.WaitingManual, m1.Status);
        var p = sb.Service.Config.Agents[AgentRole.Gameplay];
        Assert.False(p.ExtraUsageDisabledConfirmed);
        Assert.Equal(AuthState.Refused, p.LastCheck!.State);

        // Reprendre ne relance pas l'agent : la vérification préalable bloque désormais l'automatisation.
        await sb.RunToIdleAsync();
        Assert.Single(Calls(sb, AgentRole.Gameplay), c => c["kind"]!.GetValue<string>() == "print");
        Assert.Equal(MissionStatus.WaitingManual, sb.Service.ActiveRun!.Missions[0].Status);
    }

    [Fact]
    public async Task ApiKeyLogin_IsRefusedBeforeAnyLaunch()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        UseClaudeCode(sb, _ => new { authMethod = "api_key" });
        var check = await sb.Service.VerifyAgentAsync(AgentRole.Gameplay);
        Assert.Equal(AuthState.Refused, check.State);
        await sb.ImportDashPlanAsync();
        await sb.RunToIdleAsync();
        Assert.Equal(MissionStatus.WaitingManual, sb.Service.ActiveRun!.Missions[0].Status);
        Assert.DoesNotContain(Calls(sb, AgentRole.Gameplay), c => c["kind"]!.GetValue<string>() == "print");
    }

    [Fact]
    public async Task SharedProfileDirectory_IsRefused()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        UseClaudeCode(sb, _ => new { });
        sb.Service.Config.Agents[AgentRole.Qa].ConfigDir = sb.Service.Config.Agents[AgentRole.Gameplay].ConfigDir;
        var check = await sb.Service.VerifyAgentAsync(AgentRole.Qa);
        Assert.Equal(AuthState.Refused, check.State);
        Assert.Contains("même dossier", check.Summary);
    }

    [Fact]
    public async Task StopKillsTheAgentProcess_AndMarksMissionInterrupted()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sb = new Sandbox();
        await sb.PrepareDemoAsync();
        UseClaudeCode(sb, r => r == AgentRole.Gameplay ? new { modes = new[] { "hang", "ok" } } : new { });
        await sb.ImportDashPlanAsync();
        await sb.Service.StartAsync();
        await Sandbox.WaitUntilAsync(() => Calls(sb, AgentRole.Gameplay).Any(c => c["kind"]!.GetValue<string>() == "print"));
        await sb.Service.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(MissionStatus.Interrupted, sb.Service.ActiveRun!.Missions[0].Status);
        await sb.RunToIdleAsync();
        Assert.Equal(RunStatus.Completed, sb.Service.ActiveRun!.Status);
    }
}
