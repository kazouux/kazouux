using System.Text.Json;
using System.Text.Json.Nodes;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

/// <summary>
/// Garde-fou « 0 € » pour Claude Code.
/// - Construit l'environnement de chaque agent : CLAUDE_CONFIG_DIR propre au profil, et suppression de toute
///   variable héritée qui pourrait remplacer la connexion à l'abonnement (clé API, jeton, autre fournisseur, autre URL).
/// - Inspecte les fichiers de réglages pouvant fournir une clé (apiKeyHelper, env, primaryApiKey…), sans jamais en lire la valeur.
/// - Interroge « claude auth status --json » (commande officielle) avec cet environnement.
/// Toute incertitude laisse l'automatisation désactivée : le relais manuel est proposé à la place.
/// </summary>
public sealed class ClaudeAuthVerifier
{
    /// <summary>Préfixes retirés de l'environnement hérité de chaque agent.</summary>
    public static readonly string[] RemovedPrefixes =
    {
        "ANTHROPIC_",          // ANTHROPIC_API_KEY, ANTHROPIC_AUTH_TOKEN, ANTHROPIC_BASE_URL, Vertex/Bedrock/Foundry…
        "CLAUDE_",             // CLAUDE_CODE_OAUTH_TOKEN, CLAUDE_CODE_USE_BEDROCK/VERTEX/FOUNDRY, CLAUDE_CONFIG_DIR hérité…
        "CLAUDECODE",          // marqueur de session parente
        "AWS_BEARER_TOKEN_BEDROCK",
        "VERTEX_",
        "CLOUD_ML_REGION",
    };

    /// <summary>Variables qui, si elles existent dans l'environnement du Workshop, signalent un chemin de facturation à l'usage.</summary>
    public static readonly string[] SensitiveVariables =
    {
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN",
        "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "AWS_BEARER_TOKEN_BEDROCK",
        "ANTHROPIC_FOUNDRY_API_KEY", "CLAUDE_CODE_API_KEY_HELPER_TTL_MS",
    };

    private static readonly string[] SubscriptionAuthMethods = { "claude.ai", "claudeai", "claude_ai", "oauth", "oauth_token", "subscription" };

    private readonly Func<WorkshopConfig> _config;

    public ClaudeAuthVerifier(Func<WorkshopConfig> config) => _config = config;

    public static IReadOnlyDictionary<string, string?> AgentEnvironment(AgentProfile profile) => new Dictionary<string, string?>
    {
        ["CLAUDE_CONFIG_DIR"] = profile.ConfigDir,
        // Pas de mise à jour automatique pendant une mission.
        ["DISABLE_AUTOUPDATER"] = "1",
    };

    public async Task<AuthCheck> VerifyAsync(AgentProfile profile, string? projectDir, CancellationToken ct = default)
    {
        var check = new AuthCheck();
        if (profile.Mode == AgentMode.Manual)
            return Done(check, AuthState.NotApplicable, "Relais manuel : aucune session lancée par le Workshop.");
        if (profile.Mode == AgentMode.Simulated)
        {
            if (profile.SimulationScenario == "facturation-inconnue")
            {
                check.Findings.Add("Simulation : la CLI ne communique pas de mode d'authentification reconnu.");
                return Done(check, AuthState.Unverified, "Mode de facturation inconnu (simulation) : automatisation désactivée, relais manuel proposé.");
            }
            return Done(check, AuthState.Verified, "Agent simulé : aucune connexion réelle, aucun quota consommé.");
        }

        if (string.IsNullOrWhiteSpace(profile.ConfigDir))
            return Done(check, AuthState.NotConfigured, "Dossier de configuration Claude non défini pour cet agent.");
        var configDir = Path.GetFullPath(profile.ConfigDir);
        if (!Directory.Exists(configDir))
            return Done(check, AuthState.NotConfigured, $"Dossier de configuration introuvable : {configDir}. Créez le profil avec scripts\\New-ClaudeProfile.ps1.");

        // 1. Isolation : chaque agent doit avoir son propre dossier.
        var cfg = _config();
        foreach (var other in cfg.Agents.Values.Where(a => a.Role != profile.Role && a.Mode == AgentMode.ClaudeCode && !string.IsNullOrWhiteSpace(a.ConfigDir)))
        {
            if (SameDirectory(other.ConfigDir!, configDir))
            {
                check.Findings.Add($"[Vérifié] Le dossier est partagé avec {other.Label} ({RoleInfo.Name(other.Role)}).");
                return Done(check, AuthState.Refused, "Deux agents utilisent le même dossier de configuration : l'association à un abonnement distinct n'est pas garantie.");
            }
        }

        // 2. Variables présentes dans l'environnement du Workshop (retirées pour l'agent, mais signalées).
        foreach (var name in SensitiveVariables.Where(n => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(n))))
            check.Findings.Add($"[Vérifié] {name} est définie dans l'environnement du Workshop. Elle est retirée de l'environnement de l'agent.");

        // 3. Réglages pouvant fournir une clé API ou un autre fournisseur.
        var settingsIssues = ScanSettings(configDir, projectDir);
        check.Findings.AddRange(settingsIssues.Select(i => "[Vérifié] " + i));
        if (settingsIssues.Count > 0)
            return Done(check, AuthState.Refused, "Un réglage peut remplacer la connexion à l'abonnement par une facturation à l'usage. Supprimez-le puis vérifiez à nouveau.");

        // 4. Statut officiel de la CLI, avec l'environnement exact de l'agent.
        var r = await ProcessRunner.RunAsync(new ProcessSpec
        {
            FileName = cfg.ClaudeExecutable,
            Arguments = new[] { "auth", "status", "--json" },
            WorkingDirectory = projectDir != null && Directory.Exists(projectDir) ? projectDir : configDir,
            Environment = AgentEnvironment(profile),
            RemoveEnvironmentPrefixes = RemovedPrefixes,
            Timeout = TimeSpan.FromSeconds(60),
        }, ct);
        if (r.ExitCode == -1 && !r.TimedOut)
            return Done(check, AuthState.Unverified, $"Claude Code introuvable ou impossible à lancer ({cfg.ClaudeExecutable}). Relais manuel proposé.");
        JsonNode? status;
        try { status = JsonNode.Parse(r.Stdout.Trim()); }
        catch (JsonException)
        {
            check.Findings.Add("[Vérifié] Réponse de « claude auth status --json » illisible.");
            return Done(check, AuthState.Unverified, "Impossible de lire l'état de connexion : automatisation désactivée, relais manuel proposé.");
        }
        return Interpret(check, status, profile, configDir);
    }

    /// <summary>Compare deux dossiers après normalisation (séparateurs, chemin complet ; casse ignorée sous Windows).</summary>
    internal static bool SameDirectory(string a, string b)
    {
        static string N(string p) => Path.GetFullPath(p.Trim()).TrimEnd('\\', '/');
        try
        {
            return string.Equals(N(a), N(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static AuthCheck Interpret(AuthCheck check, JsonNode? status, AgentProfile profile, string configDir)
    {
        var loggedIn = status?["loggedIn"]?.GetValueKind() == JsonValueKind.True;
        check.AuthMethod = Str(status, "authMethod");
        check.ApiProvider = Str(status, "apiProvider");
        check.ConfigDirectoryReported = Str(status, "configDirectory");
        check.Account = Str(status, "email") ?? Str(status, "emailAddress") ?? Str(status, "accountEmail") ?? Str(status?["account"], "email");
        check.Subscription = Str(status, "subscriptionType") ?? Str(status, "plan") ?? Str(status, "subscription");

        if (!loggedIn)
            return Done(check, AuthState.Unverified, "Session non connectée. Lancez scripts\\New-ClaudeProfile.ps1 pour cet agent (connexion avec l'abonnement).");

        if (!string.Equals(check.ApiProvider, "firstParty", StringComparison.OrdinalIgnoreCase))
        {
            check.Findings.Add($"[Vérifié] Fournisseur : {check.ApiProvider ?? "non communiqué"}.");
            return Done(check, check.ApiProvider == null ? AuthState.Unverified : AuthState.Refused,
                "Le fournisseur n'est pas la connexion directe à l'abonnement Claude.");
        }

        var method = check.AuthMethod?.ToLowerInvariant();
        if (method == null || !SubscriptionAuthMethods.Contains(method))
        {
            var payPerUse = method != null && (method.Contains("api") || method.Contains("key") || method.Contains("console"));
            check.Findings.Add($"[Vérifié] Méthode d'authentification : {check.AuthMethod ?? "non communiquée"}.");
            return Done(check, payPerUse ? AuthState.Refused : AuthState.Unverified,
                payPerUse ? "Authentification par clé API ou Console (facturation à l'usage) : automatisation interdite."
                          : "Mode d'authentification inconnu : automatisation désactivée, relais manuel proposé.");
        }
        check.Findings.Add($"[Vérifié] Connexion par abonnement Claude (méthode « {check.AuthMethod} », fournisseur « {check.ApiProvider} »).");

        if (check.ConfigDirectoryReported != null &&
            !SameDirectory(check.ConfigDirectoryReported, configDir))
        {
            check.Findings.Add($"[Vérifié] La CLI utilise {check.ConfigDirectoryReported} au lieu de {configDir}.");
            return Done(check, AuthState.Refused, "L'isolation du profil n'est pas effective.");
        }
        check.Findings.Add("[Vérifié] La CLI utilise bien le dossier de configuration de cet agent.");

        if (!string.IsNullOrWhiteSpace(profile.ExpectedAccount))
        {
            if (check.Account == null)
                check.Findings.Add("[Non vérifiable] La CLI ne communique pas l'adresse du compte : l'association repose sur le dossier de configuration.");
            else if (!string.Equals(check.Account, profile.ExpectedAccount.Trim(), StringComparison.OrdinalIgnoreCase))
                return Done(check, AuthState.Refused, "Le compte connecté n'est pas celui associé à cet agent. Aucun autre compte n'est utilisé à sa place.");
            else
                check.Findings.Add("[Vérifié] Le compte connecté correspond au compte associé.");
        }
        if (check.Subscription != null) check.Findings.Add($"[Vérifié] Abonnement communiqué par la CLI : {check.Subscription}.");

        if (!profile.ExtraUsageDisabledConfirmed)
        {
            check.Findings.Add("[Non vérifiable par le Workshop] Usage supplémentaire payant : à désactiver dans Claude (Paramètres → Utilisation) puis à confirmer ici.");
            return Done(check, AuthState.Unverified, "Connexion à l'abonnement vérifiée, mais l'usage supplémentaire n'est pas confirmé comme désactivé : automatisation désactivée.");
        }
        check.Findings.Add($"[Déclaré par vous le {profile.ConfirmedAt:dd/MM/yyyy}] Usage supplémentaire payant désactivé.");
        return Done(check, AuthState.Verified, "Abonnement vérifié : l'automatisation est autorisée pour cet agent.");
    }

    /// <summary>Recherche des clés de réglage dangereuses (noms seulement, les valeurs ne sont jamais lues ni journalisées).</summary>
    public static List<string> ScanSettings(string configDir, string? projectDir)
    {
        var issues = new List<string>();
        var files = new List<string>
        {
            Path.Combine(configDir, "settings.json"),
            Path.Combine(configDir, "settings.local.json"),
            Path.Combine(configDir, ".claude.json"),
        };
        if (projectDir != null)
        {
            files.Add(Path.Combine(projectDir, ".claude", "settings.json"));
            files.Add(Path.Combine(projectDir, ".claude", "settings.local.json"));
        }
        files.Add(OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ClaudeCode", "managed-settings.json")
            : OperatingSystem.IsMacOS() ? "/Library/Application Support/ClaudeCode/managed-settings.json" : "/etc/claude-code/managed-settings.json");

        foreach (var file in files.Where(File.Exists))
        {
            JsonNode? node;
            try { node = JsonNode.Parse(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is JsonException or IOException) { issues.Add($"{file} : fichier illisible, impossible d'écarter une clé API."); continue; }
            if (node is not JsonObject obj) continue;
            foreach (var key in new[] { "apiKeyHelper", "primaryApiKey", "awsAuthRefresh", "awsCredentialExport", "gcpAuthRefresh" })
                if (obj.ContainsKey(key)) issues.Add($"{file} : réglage « {key} » présent.");
            if (Str(obj, "forceLoginMethod") is { } flm && flm.Equals("console", StringComparison.OrdinalIgnoreCase))
                issues.Add($"{file} : « forceLoginMethod » impose la connexion Console (facturation à l'usage).");
            if (obj["env"] is JsonObject env)
                foreach (var (k, _) in env)
                    if (k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CLAUDE_CODE_USE_", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("CLAUDE_CODE_OAUTH_TOKEN", StringComparison.OrdinalIgnoreCase) || k.Equals("AWS_BEARER_TOKEN_BEDROCK", StringComparison.OrdinalIgnoreCase))
                        issues.Add($"{file} : variable « {k} » définie dans « env ».");
        }
        return issues;
    }

    private static string? Str(JsonNode? node, string key)
    {
        try { return node?[key]?.GetValueKind() == JsonValueKind.String ? node[key]!.GetValue<string>() : null; }
        catch (InvalidOperationException) { return null; }
    }

    private static AuthCheck Done(AuthCheck c, AuthState state, string summary)
    {
        c.State = state;
        c.Summary = summary;
        c.At = DateTimeOffset.Now;
        return c;
    }
}
