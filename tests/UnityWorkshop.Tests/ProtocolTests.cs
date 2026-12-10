using System.Text.Json.Nodes;
using UnityWorkshop.Models;
using UnityWorkshop.Services;

namespace UnityWorkshop.Tests;

public class ProtocolTests
{
    private const string Head = "0123456789abcdef0123456789abcdef01234567";

    private static JsonObject Plan() => JsonNode.Parse(Sandbox.DashPlan(Head)[(Sandbox.DashPlan(Head).IndexOf('{'))..(Sandbox.DashPlan(Head).LastIndexOf('}') + 1)])!.AsObject();

    private static PlanValidation Validate(JsonObject plan, string? head = Head, Run? run = null) =>
        Protocol.ValidatePlan("```json\n" + plan.ToJsonString() + "\n```", head, run);

    [Fact]
    public void ValidPlan_IsAccepted_WithRolesAndDependencies()
    {
        var v = Validate(Plan());
        Assert.True(v.Ok, string.Join("; ", v.Errors.Select(e => e.Message)));
        Assert.Equal(new[] { "M1", "M2", "M3" }, v.Missions.Select(m => m.Id));
        Assert.Equal(AgentRole.Integration, v.Missions[1].Role);
        Assert.Equal(new[] { "M1", "M2" }, v.Missions[2].DependsOn);
    }

    [Fact]
    public void PlanEmbeddedInProse_IsExtracted()
    {
        var v = Protocol.ValidatePlan(Sandbox.DashPlan(Head), Head, null);
        Assert.True(v.Ok);
    }

    [Fact]
    public void MissingFields_AreReported_WithTheirPath()
    {
        var plan = Plan();
        var m1 = plan["missions"]![0]!.AsObject();
        m1.Remove("acceptance");
        m1.Remove("role");
        m1.Remove("dependsOn");
        plan.Remove("objective");
        var v = Validate(plan);
        Assert.False(v.Ok);
        Assert.Contains(v.Errors, e => e.Path == "objective");
        Assert.Contains(v.Errors, e => e.Path.EndsWith("(M1).acceptance"));
        Assert.Contains(v.Errors, e => e.Path.EndsWith("(M1).role"));
        Assert.Contains(v.Errors, e => e.Path.EndsWith("(M1).dependsOn"));
    }

    [Fact]
    public void UnknownDependency_SelfDependency_AndCycle_AreRejected()
    {
        var plan = Plan();
        plan["missions"]![0]!["dependsOn"] = new JsonArray("M3");          // cycle M1 → M3 → M1
        plan["missions"]![1]!["dependsOn"] = new JsonArray("M9", "M2");    // inconnue + auto-référence
        var v = Validate(plan);
        Assert.Contains(v.Errors, e => e.Message.Contains("« M9 » n'existe pas"));
        Assert.Contains(v.Errors, e => e.Message.Contains("elle-même"));
        Assert.Contains(v.Errors, e => e.Message.StartsWith("Dépendances circulaires"));
    }

    [Fact]
    public void DuplicateIds_UnknownRole_AndBadFormat_AreRejected()
    {
        var plan = Plan();
        plan["format"] = "autre@2";
        plan["missions"]![1]!["id"] = "M1";
        plan["missions"]![2]!["role"] = "artiste";
        var v = Validate(plan);
        Assert.Contains(v.Errors, e => e.Path == "format");
        Assert.Contains(v.Errors, e => e.Message.Contains("en double"));
        Assert.Contains(v.Errors, e => e.Message.Contains("Rôle « artiste » inconnu"));
    }

    [Fact]
    public void PlanForAnotherVersion_GivesWarning()
    {
        var v = Validate(Plan(), head: "fedcba9876543210fedcba9876543210fedcba98");
        Assert.True(v.Ok);
        Assert.Contains(v.Warnings, w => w.Path == "baseCommit");
    }

    [Fact]
    public void NotJson_IsRejected()
    {
        var v = Protocol.ValidatePlan("Je vais réfléchir au plan.", Head, null);
        Assert.False(v.Ok);
    }

    [Fact]
    public void Correction_IsLimitedToTwoAttemptsPerMission()
    {
        var run = new Run { Id = "R1", BaseCommit = Head, Missions = Validate(Plan()).Missions };
        run.Missions[0].Status = MissionStatus.Failed;
        string Correction(string id, string corrects) => "```json\n" + new JsonObject
        {
            ["format"] = Protocol.PlanFormat, ["kind"] = "correction", ["baseCommit"] = Head, ["objective"] = "Corriger",
            ["missions"] = new JsonArray(new JsonObject
            {
                ["id"] = id, ["role"] = "gameplay", ["title"] = "Corriger", ["objective"] = "Corriger l'erreur", ["context"] = "",
                ["files"] = new JsonArray(), ["dependsOn"] = new JsonArray(), ["acceptance"] = new JsonArray("Compile"), ["corrects"] = corrects,
            }),
        }.ToJsonString() + "\n```";

        var first = Protocol.ValidatePlan(Correction("M1b", "M1"), Head, run);
        Assert.True(first.Ok, string.Join("; ", first.Errors.Select(e => e.Message)));
        run.Missions.AddRange(first.Missions);
        var second = Protocol.ValidatePlan(Correction("M1c", "M1b"), Head, run);
        Assert.True(second.Ok);
        run.Missions.AddRange(second.Missions);
        var third = Protocol.ValidatePlan(Correction("M1d", "M1"), Head, run);
        Assert.False(third.Ok);
        Assert.Contains(third.Errors, e => e.Message.Contains("Limite atteinte"));
    }

    [Fact]
    public void Result_FromAnotherMissionRunOrVersion_IsDetected()
    {
        var run = new Run { Id = "R1", BaseCommit = Head };
        var mission = new Mission { Id = "M1" };
        var (ok, errors) = Protocol.ParseResult(Sandbox.ResultJson(run, "M1"));
        Assert.Empty(errors);
        Assert.Empty(Protocol.CheckResultBelongs(ok!, run, mission));

        var (other, _) = Protocol.ParseResult(Sandbox.ResultJson(run, "M2", runId: "R0", baseCommit: "fedcba9876543210"));
        var issues = Protocol.CheckResultBelongs(other!, run, mission);
        Assert.Equal(new[] { "runId", "missionId", "baseCommit" }, issues.Select(i => i.Path));
    }

    [Fact]
    public void Result_WithMissingFields_IsRejected()
    {
        var (_, errors) = Protocol.ParseResult("```json\n{\"format\":\"unity-workshop/result@1\",\"status\":\"ok\"}\n```");
        Assert.Contains(errors, e => e.Path == "runId");
        Assert.Contains(errors, e => e.Path == "status");
        Assert.Contains(errors, e => e.Path == "summary");
    }
}

public class ConfigExampleTests
{
    [Fact]
    public void ExampleConfig_Loads_HasNoSecrets_AndKeepsAutomationOff()
    {
        var text = File.ReadAllText(Path.Combine(Sandbox.RepoRoot, "config", "workshop.example.json"));
        var cfg = System.Text.Json.JsonSerializer.Deserialize<WorkshopConfig>(text, Json.Options)!;
        Assert.Equal(3, cfg.Agents.Count);
        Assert.All(cfg.Agents.Values, a => Assert.Equal(AgentMode.Manual, a.Mode));
        Assert.All(cfg.Agents.Values, a => Assert.False(a.ExtraUsageDisabledConfirmed));
        Assert.Equal(3, cfg.Agents.Values.Select(a => a.ConfigDir).Distinct().Count());
        Assert.DoesNotMatch(@"sk-|apiKey|token|password|@", text);
    }
}

public class DocsTests
{
    [Fact]
    public void LeadGuide_ContainsExactInstructionsCopiedByTheUi()
    {
        var instructions = File.ReadAllText(Path.Combine(Sandbox.RepoRoot, "src", "UnityWorkshop", "wwwroot", "lead-instructions.txt")).Replace("\r\n", "\n").Trim();
        var doc = File.ReadAllText(Path.Combine(Sandbox.RepoRoot, "docs", "LEAD-CHATGPT.md")).Replace("\r\n", "\n");
        Assert.Contains("```text\n" + instructions + "\n```", doc);
        // Les instructions décrivent les formats réellement acceptés par le Workshop.
        Assert.Contains(Protocol.PlanFormat, instructions);
        Assert.Contains("\"kind\": \"correction\"", instructions);
        Assert.Contains($"Au plus {Protocol.MaxCorrectionsPerMission} corrections", instructions);
        foreach (var role in new[] { "gameplay", "integration", "qa" }) Assert.Contains($"\"{role}\"", instructions);
    }

    [Fact]
    public void ExamplePlan_IsValidAgainstTheProtocol()
    {
        var plan = File.ReadAllText(Path.Combine(Sandbox.RepoRoot, "demo", "scenarios", "dash", "plan.example.json"));
        var v = Protocol.ValidatePlan(plan, currentHead: null, activeRun: null);
        Assert.True(v.Ok, string.Join("; ", v.Errors.Select(e => e.Message)));
    }
}
