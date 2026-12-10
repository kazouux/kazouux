using System.Text.Json.Nodes;
using UnityWorkshop.Models;
using UnityWorkshop.Services;

namespace UnityWorkshop.Tests;

public class AuthAndSignalsTests
{
    private static AuthCheck Interpret(string json, AgentProfile? profile = null, string configDir = "/tmp/profil-a")
    {
        profile ??= new AgentProfile { Mode = AgentMode.ClaudeCode, ConfigDir = configDir, ExtraUsageDisabledConfirmed = true, ConfirmedAt = DateTimeOffset.Now };
        return ClaudeAuthVerifier.Interpret(new AuthCheck(), JsonNode.Parse(json), profile, configDir);
    }

    [Fact]
    public void SubscriptionLogin_WithConfirmedSettings_AllowsAutomation()
    {
        var c = Interpret("""{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","configDirectory":"/tmp/profil-a"}""");
        Assert.Equal(AuthState.Verified, c.State);
        Assert.True(c.AutomationAllowed);
    }

    [Fact]
    public void ConfigDirectory_IsComparedAfterNormalization()
    {
        Assert.True(ClaudeAuthVerifier.SameDirectory("/tmp/profil-a/", "/tmp/profil-a"));
        Assert.False(ClaudeAuthVerifier.SameDirectory("/tmp/profil-a", "/tmp/profil-b"));
        if (OperatingSystem.IsWindows())
        {
            // La CLI peut rapporter des barres obliques ou une autre casse que celles saisies dans le Workshop.
            Assert.True(ClaudeAuthVerifier.SameDirectory(@"C:\Users\Moi\AppData\Local\UnityWorkshop\claude-profiles\qa", "c:/users/moi/AppData/Local/UnityWorkshop/claude-profiles/qa/"));
            var c = Interpret("""{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","configDirectory":"C:/Profils/qa"}""", configDir: @"C:\Profils\qa");
            Assert.Equal(AuthState.Verified, c.State);
        }
    }

    [Fact]
    public void SubscriptionLogin_WithoutExtraUsageConfirmation_StaysManual()
    {
        var profile = new AgentProfile { Mode = AgentMode.ClaudeCode, ConfigDir = "/tmp/profil-a" };
        var c = Interpret("""{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty"}""", profile);
        Assert.Equal(AuthState.Unverified, c.State);
        Assert.False(c.AutomationAllowed);
        Assert.Contains(c.Findings, f => f.StartsWith("[Non vérifiable par le Workshop]"));
    }

    [Theory]
    [InlineData("api_key")]
    [InlineData("console")]
    [InlineData("apiKeyHelper")]
    public void ApiKeyOrConsole_IsRefused(string method)
    {
        var c = Interpret($$"""{"loggedIn":true,"authMethod":"{{method}}","apiProvider":"firstParty"}""");
        Assert.Equal(AuthState.Refused, c.State);
    }

    [Fact]
    public void UnknownBillingMode_StaysUnverified()
    {
        var c = Interpret("""{"loggedIn":true,"authMethod":"mystere","apiProvider":"firstParty"}""");
        Assert.Equal(AuthState.Unverified, c.State);
        Assert.Contains("inconnu", c.Summary);
    }

    [Fact]
    public void ThirdPartyProvider_IsRefused()
    {
        var c = Interpret("""{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"bedrock"}""");
        Assert.Equal(AuthState.Refused, c.State);
    }

    [Fact]
    public void OtherConfigDirectory_OrOtherAccount_IsRefused()
    {
        Assert.Equal(AuthState.Refused, Interpret("""{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","configDirectory":"/tmp/autre"}""").State);
        var profile = new AgentProfile { Mode = AgentMode.ClaudeCode, ConfigDir = "/tmp/profil-a", ExpectedAccount = "a@exemple.invalid", ExtraUsageDisabledConfirmed = true };
        var c = Interpret("""{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","email":"b@exemple.invalid"}""", profile);
        Assert.Equal(AuthState.Refused, c.State);
    }

    [Fact]
    public void NotLoggedIn_StaysUnverified()
    {
        Assert.Equal(AuthState.Unverified, Interpret("""{"loggedIn":false}""").State);
    }

    [Fact]
    public void SettingsProvidingAnApiKey_AreDetected_WithoutReadingValues()
    {
        var dir = Directory.CreateTempSubdirectory("uw-settings").FullName;
        File.WriteAllText(Path.Combine(dir, "settings.json"), """{"apiKeyHelper":"secret-helper.sh","env":{"ANTHROPIC_API_KEY":"sk-ne-pas-lire","OTHER":"1"}}""");
        File.WriteAllText(Path.Combine(dir, ".claude.json"), """{"primaryApiKey":"sk-ne-pas-lire"}""");
        var issues = ClaudeAuthVerifier.ScanSettings(dir, null);
        Assert.Contains(issues, i => i.Contains("apiKeyHelper"));
        Assert.Contains(issues, i => i.Contains("ANTHROPIC_API_KEY"));
        Assert.Contains(issues, i => i.Contains("primaryApiKey"));
        Assert.DoesNotContain(issues, i => i.Contains("sk-ne-pas-lire") || i.Contains("secret-helper"));
    }

    [Fact]
    public void QuotaMessage_WithUnixReset_GivesResetTime()
    {
        var o = ClaudeCodeRunner.Classify(1, """{"type":"result","is_error":true,"result":"Claude AI usage limit reached|1893456000"}""", "");
        Assert.Equal(OutcomeKind.QuotaExhausted, o.Kind);
        Assert.NotNull(o.QuotaResetAt);
        Assert.StartsWith("Réinitialisation annoncée", o.QuotaResetText);
    }

    [Fact]
    public void QuotaMessage_WithTextReset_IsQuoted_AndWithoutReset_GivesNoTime()
    {
        var withText = ClaudeCodeRunner.Classify(1, """{"is_error":true,"result":"You've hit your limit · resets 3pm (Europe/Paris)"}""", "");
        Assert.Equal(OutcomeKind.QuotaExhausted, withText.Kind);
        Assert.Contains("3pm (Europe/Paris)", withText.QuotaResetText);
        var without = ClaudeCodeRunner.Classify(1, """{"is_error":true,"result":"Usage limit reached."}""", "");
        Assert.Equal(OutcomeKind.QuotaExhausted, without.Kind);
        Assert.Null(without.QuotaResetText);
        Assert.Null(without.QuotaResetAt);
    }

    [Fact]
    public void BillingAndAuthErrors_AreNeverTreatedAsSuccess()
    {
        Assert.Equal(OutcomeKind.BillingRefused, ClaudeCodeRunner.Classify(1, "", "Credit balance is too low").Kind);
        Assert.Equal(OutcomeKind.AuthProblem, ClaudeCodeRunner.Classify(1, "", "Not logged in · Please run /login").Kind);
        Assert.Equal(OutcomeKind.BillingRefused, ClaudeCodeRunner.Classify(0, """{"is_error":false,"result":"ok"}""", "Now using extra usage").Kind);
    }

    [Fact]
    public void SuccessfulResult_MentioningQuota_IsNotMisread()
    {
        var o = ClaudeCodeRunner.Classify(0, """{"is_error":false,"result":"J'ai ajouté une gestion de quota et de rate limit au jeu."}""", "");
        Assert.Equal(OutcomeKind.Completed, o.Kind);
    }

    [Fact]
    public void AgentArguments_NeverUseBareModeOrAccountSwitch()
    {
        var run = new Run { Id = "R1", BaseCommit = "abc" };
        var m = new Mission { Id = "M1", Role = AgentRole.Qa, SessionId = Guid.NewGuid().ToString() };
        var inv = new AgentInvocation(run, m, new AgentProfile(), "", ".", "log", Resume: true, TimeSpan.FromMinutes(1));
        var args = ClaudeCodeRunner.BuildArguments(inv);
        Assert.DoesNotContain("--bare", args);
        Assert.DoesNotContain("--allow-account-switch", args);
        Assert.Contains("--resume", args);
        Assert.Equal("Read,Glob,Grep", args[args.ToList().IndexOf("--allowedTools") + 1]);
    }
}

public class ProcessRunnerTests
{
    [Fact]
    public async Task StandardInput_IsSentAsUtf8WithoutBom_OnEveryPlatform()
    {
        // Hachage git des octets UTF-8 exacts : une autre page de code ou un BOM le changerait.
        var r = await ProcessRunner.RunAsync(new ProcessSpec
        {
            FileName = "git",
            Arguments = new[] { "hash-object", "--stdin" },
            StandardInput = "Déplacement : ZQSD ou flèches — été",
        });
        Assert.Equal(0, r.ExitCode);
        Assert.Equal("ed7fcf9c8d182da1e9334db446f7828f9da2d939", r.Stdout.Trim());
    }

    [Fact]
    public async Task StandardOutput_IsReturnedByteForByte_WithOriginalLineEndings()
    {
        // Sous Windows, une lecture ligne à ligne transformait chaque \n en \r\n (patchs refusés par git apply).
        var r = await ProcessRunner.RunAsync(new ProcessSpec
        {
            FileName = "node",
            Arguments = new[] { "-e", "process.stdout.write('a\\r\\nb\\nc é')" },
        });
        Assert.Equal(0, r.ExitCode);
        Assert.Equal("a\r\nb\nc é", r.Stdout);
    }
}
