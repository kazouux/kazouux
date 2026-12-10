using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

public enum OutcomeKind
{
    Completed,       // l'agent a rendu un texte contenant (normalement) un résultat
    NeedsManual,     // relais manuel : la fiche attend d'être traitée dans la session de l'agent
    QuotaExhausted,  // quota inclus épuisé : pause, sans bascule vers un autre compte ou un autre mode
    AuthProblem,     // connexion absente ou expirée : pause, relais manuel proposé
    BillingRefused,  // signal de facturation à l'usage : automatisation coupée pour ce profil
    Interrupted,     // arrêt demandé par l'utilisateur
    TimedOut,
    Failed,
}

public sealed record AgentInvocation(Run Run, Mission Mission, AgentProfile Profile, string Prompt, string WorkDir, string LogFile, bool Resume, TimeSpan Timeout);

public sealed record AgentOutcome(OutcomeKind Kind, string Message, string? ResultText = null, string? QuotaResetText = null, DateTimeOffset? QuotaResetAt = null);

public interface IAgentRunner
{
    Task<AgentOutcome> RunAsync(AgentInvocation inv, CancellationToken ct);
}

/// <summary>Claude Code en mode non interactif (-p), avec le dossier de configuration du profil et un environnement nettoyé.</summary>
public sealed class ClaudeCodeRunner(Func<WorkshopConfig> config) : IAgentRunner
{
    public static IReadOnlyList<string> BuildArguments(AgentInvocation inv)
    {
        var tools = inv.Mission.Role == AgentRole.Qa ? "Read,Glob,Grep" : "Read,Edit,Write,Glob,Grep";
        var args = new List<string> { "-p", "--output-format", "json", "--permission-mode", "acceptEdits", "--allowedTools", tools };
        // Jamais --bare (clé API uniquement), jamais --allow-account-switch (pas de reprise avec un autre compte).
        if (inv.Resume && inv.Mission.SessionId != null) args.AddRange(new[] { "--resume", inv.Mission.SessionId });
        else if (inv.Mission.SessionId != null) args.AddRange(new[] { "--session-id", inv.Mission.SessionId });
        return args;
    }

    public async Task<AgentOutcome> RunAsync(AgentInvocation inv, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(new ProcessSpec
        {
            FileName = config().ClaudeExecutable,
            Arguments = BuildArguments(inv),
            WorkingDirectory = inv.WorkDir,
            StandardInput = inv.Prompt,
            Environment = ClaudeAuthVerifier.AgentEnvironment(inv.Profile),
            RemoveEnvironmentPrefixes = ClaudeAuthVerifier.RemovedPrefixes,
            Timeout = inv.Timeout,
            LogFile = inv.LogFile,
        }, ct);
        if (r.Cancelled) return new AgentOutcome(OutcomeKind.Interrupted, "Arrêt demandé : la session a été interrompue. Les fichiers déjà modifiés sont conservés.");
        if (r.TimedOut) return new AgentOutcome(OutcomeKind.TimedOut, $"Délai dépassé ({inv.Timeout.TotalMinutes:0} min). Les fichiers déjà modifiés sont conservés.");
        return Classify(r.ExitCode, r.Stdout, r.Stderr);
    }

    internal static AgentOutcome Classify(int exitCode, string stdout, string stderr)
    {
        string? resultText = null;
        bool isError = exitCode != 0;
        try
        {
            if (JsonNode.Parse(stdout.Trim()) is JsonObject o)
            {
                resultText = o["result"]?.GetValueKind() == JsonValueKind.String ? o["result"]!.GetValue<string>() : null;
                if (o["is_error"]?.GetValueKind() == JsonValueKind.True) isError = true;
            }
        }
        catch (JsonException) { }
        // En cas de succès, seul stderr est examiné : le texte de l'agent peut légitimement parler de quotas ou de clés.
        var stderrSignal = UsageSignals.Detect(stderr);
        if (stderrSignal.Kind is OutcomeKind.BillingRefused) return stderrSignal;
        if (isError || resultText == null)
        {
            var signal = UsageSignals.Detect(string.Join('\n', resultText ?? "", stdout, stderr));
            if (signal.Kind != OutcomeKind.Completed) return signal;
            return new AgentOutcome(OutcomeKind.Failed, "Claude Code a terminé en erreur (code " + exitCode + "). Consultez le journal de la mission.", resultText);
        }
        return new AgentOutcome(OutcomeKind.Completed, "Session terminée.", resultText);
    }
}

/// <summary>Reconnaissance des messages de quota, de connexion et de facturation (formulations susceptibles d'évoluer).</summary>
public static partial class UsageSignals
{
    public static AgentOutcome Detect(string text)
    {
        if (BillingPattern().IsMatch(text))
            return new AgentOutcome(OutcomeKind.BillingRefused,
                "Signal de facturation hors abonnement détecté (clé API, crédits ou usage supplémentaire). L'automatisation de cet agent est coupée ; vérifiez ses réglages.");
        if (AuthPattern().IsMatch(text))
            return new AgentOutcome(OutcomeKind.AuthProblem, "La session Claude de cet agent n'est pas connectée ou a expiré. Reconnectez-la avec scripts\\New-ClaudeProfile.ps1 ; aucun autre compte n'est utilisé.");
        if (QuotaPattern().IsMatch(text))
        {
            var (resetText, resetAt) = ParseReset(text);
            return new AgentOutcome(OutcomeKind.QuotaExhausted, "Quota inclus épuisé pour cet agent.", null, resetText, resetAt);
        }
        return new AgentOutcome(OutcomeKind.Completed, "");
    }

    /// <summary>N'affiche une heure que si le fournisseur la communique.</summary>
    internal static (string? Text, DateTimeOffset? At) ParseReset(string text)
    {
        var unix = UnixReset().Match(text);
        if (unix.Success && long.TryParse(unix.Groups[1].Value, out var secs))
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(secs).ToLocalTime();
            return ("Réinitialisation annoncée : " + at.ToString("dddd d MMMM HH:mm", CultureInfo.GetCultureInfo("fr-FR")), at);
        }
        var m = ResetText().Match(text);
        if (m.Success) return ("Réinitialisation annoncée par Claude : " + m.Groups[1].Value.Trim(), null);
        return (null, null);
    }

    [GeneratedRegex(@"credit balance (is )?too low|invalid (x-)?api[ -]?key|insufficient (credits|balance)|now using extra usage|using extra usage|overage (is )?(enabled|charges?)|billed (at|per) (api|usage)", RegexOptions.IgnoreCase)]
    private static partial Regex BillingPattern();

    [GeneratedRegex(@"not logged in|please run /login|oauth token (has )?expired|authentication_error|invalid bearer token|login required", RegexOptions.IgnoreCase)]
    private static partial Regex AuthPattern();

    [GeneratedRegex(@"usage limit|hit your limit|limit reached|reached your (usage |session |weekly )?limit|rate[_ ]limit|out of usage|quota", RegexOptions.IgnoreCase)]
    private static partial Regex QuotaPattern();

    [GeneratedRegex(@"limit reached\|(\d{9,11})", RegexOptions.IgnoreCase)]
    private static partial Regex UnixReset();

    [GeneratedRegex(@"resets?\s+(?:at\s+|on\s+)?([^\r\n·|]{2,60})", RegexOptions.IgnoreCase)]
    private static partial Regex ResetText();
}

/// <summary>Relais manuel : le Workshop prépare une fiche et attend que le résultat soit collé.</summary>
public sealed class ManualRunner : IAgentRunner
{
    public Task<AgentOutcome> RunAsync(AgentInvocation inv, CancellationToken ct) =>
        Task.FromResult(new AgentOutcome(OutcomeKind.NeedsManual,
            "Relais manuel : copiez la fiche dans la session Claude de cet agent, puis collez son résultat ici."));
}

/// <summary>
/// Agent simulé : applique des fichiers prédéfinis (demo/scenarios/&lt;scénario&gt;/&lt;rôle&gt;/files) et rend un résultat.
/// Sert à tester le pipeline dans le cloud sans aucun abonnement ni quota.
/// </summary>
public sealed class SimulatedRunner(string scenariosRoot, string scenarioName = "dash") : IAgentRunner
{
    public async Task<AgentOutcome> RunAsync(AgentInvocation inv, CancellationToken ct)
    {
        var behaviour = inv.Profile.SimulationScenario;
        var firstLaunch = inv.Mission.Launches <= 1;
        var roleDir = Path.Combine(scenariosRoot, scenarioName, inv.Mission.Role.ToString().ToLowerInvariant());
        await File.AppendAllTextAsync(inv.LogFile, $"[simulation] {DateTimeOffset.Now:HH:mm:ss} mission {inv.Mission.Id}, scénario « {behaviour} », lancement n°{inv.Mission.Launches}, reprise={inv.Resume}\n", ct);

        switch (behaviour)
        {
            case "quota" when firstLaunch:
                var at = DateTimeOffset.Now.AddHours(5);
                return new AgentOutcome(OutcomeKind.QuotaExhausted, "Quota inclus épuisé pour cet agent (simulation).", null,
                    "Réinitialisation annoncée (simulation) : " + at.ToString("HH:mm"), at);
            case "quota-sans-heure" when firstLaunch:
                return UsageSignals.Detect("You've hit your usage limit.");
            case "interruption" when firstLaunch:
                // Écrit une partie du travail puis attend l'arrêt : la reprise doit conserver ce fichier.
                var partial = Path.Combine(inv.WorkDir, "Assets", "Scripts", "WORKSHOP_PARTIAL.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
                await File.WriteAllTextAsync(partial, $"Travail partiel de {inv.Mission.Id}\n", ct);
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { }
                return new AgentOutcome(OutcomeKind.Interrupted, "Arrêt demandé (simulation) : travail partiel conservé.");
        }

        if (behaviour == "interruption")
        {
            var partial = Path.Combine(inv.WorkDir, "Assets", "Scripts", "WORKSHOP_PARTIAL.txt");
            if (File.Exists(partial)) File.Delete(partial);
        }

        var filesDir = Path.Combine(roleDir, "files");
        var written = new List<string>();
        if (Directory.Exists(filesDir) && inv.Mission.Corrects == null)
        {
            foreach (var src in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(filesDir, src);
                var dst = Path.Combine(inv.WorkDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, overwrite: true);
                written.Add(rel.Replace('\\', '/'));
            }
        }

        var template = Path.Combine(roleDir, "result.json");
        JsonObject result;
        if (File.Exists(template) && inv.Mission.Corrects == null)
            result = (JsonNode.Parse(await File.ReadAllTextAsync(template, ct)) as JsonObject)!;
        else
            result = new JsonObject
            {
                ["status"] = "done",
                ["summary"] = $"Simulation : mission « {inv.Mission.Title} » traitée.",
                ["checks"] = new JsonArray(),
            };
        result["format"] = Protocol.ResultFormat;
        result["runId"] = inv.Run.Id;
        result["missionId"] = behaviour == "resultat-autre-mission" ? "AUTRE-MISSION" : inv.Mission.Id;
        result["baseCommit"] = inv.Run.BaseCommit;
        if (written.Count > 0 && result["filesChanged"] == null) result["filesChanged"] = new JsonArray(written.Select(w => (JsonNode)w!).ToArray());
        if (behaviour == "echec") { result["status"] = "failed"; result["summary"] = "Simulation : échec volontaire de la mission."; }

        var text = "Simulation terminée.\n```json\n" + result.ToJsonString(Json.Options) + "\n```";
        return new AgentOutcome(OutcomeKind.Completed, "Simulation terminée.", text);
    }
}
