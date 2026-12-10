using System.Text.Json.Serialization;

namespace UnityWorkshop.Models;

/// <summary>Rôles des trois agents Claude. Le Lead (ChatGPT) n'est pas un rôle exécutable.</summary>
public enum AgentRole { Gameplay, Integration, Qa }

/// <summary>Mode d'exécution d'un agent.</summary>
public enum AgentMode
{
    /// <summary>Fiche copiable + import du résultat (mode par défaut, aucun lancement automatique).</summary>
    Manual,
    /// <summary>Claude Code en mode non interactif, avec un dossier de configuration dédié.</summary>
    ClaudeCode,
    /// <summary>Agent simulé, pour tester le pipeline sans consommer de quota.</summary>
    Simulated,
}

public enum MissionStatus
{
    Pending,        // En attente de ses dépendances
    Running,        // En cours
    Done,           // Terminée
    Blocked,        // Bloquée (dépendance échouée, authentification refusée, résultat incohérent…)
    WaitingQuota,   // En attente de quota
    WaitingManual,  // En attente du relais manuel
    Interrupted,    // Interrompue (arrêt ou redémarrage) : reprise possible
    Failed,         // Échouée (l'agent a rendu un échec)
    Cancelled,      // Annulée
}

public enum RunStatus
{
    Ready,          // Plan importé, pas encore lancé
    Running,
    Paused,         // Arrêtée par l'utilisateur ou en attente d'une action (relais manuel)
    WaitingQuota,
    Blocked,
    Completed,
    Archived,
}

public enum CheckStatus { Passed, Failed, NotRun, Unavailable, Todo, Blocked }

/// <summary>Catégories volontairement séparées : fichiers modifiés ≠ compilation ≠ tests exécutés ≠ essai en jeu.</summary>
public enum CheckCategory { Files, Compilation, EditorScripts, Tests, AgentReview, ManualPlay }

public enum AuthState
{
    NotApplicable,  // Agent en mode manuel ou simulé
    NotConfigured,
    Verified,       // Abonnement vérifié + réglages de facturation confirmés : automatisation autorisée
    Unverified,     // État incomplet : automatisation désactivée, relais manuel proposé
    Refused,        // Chemin de facturation à l'usage détecté : automatisation interdite
}

public sealed class WorkshopConfig
{
    public string? ActiveProjectPath { get; set; }
    /// <summary>Chemin de Unity.exe choisi manuellement (prioritaire sur la détection).</summary>
    public string? UnityEditorPath { get; set; }
    /// <summary>Exécutable Claude Code (« claude » par défaut, résolu via le PATH).</summary>
    public string ClaudeExecutable { get; set; } = "claude";
    public int AgentTimeoutMinutes { get; set; } = 30;
    public int UnityTimeoutMinutes { get; set; } = 20;
    /// <summary>Nombre maximal de lignes de diff transmises au Lead ou à l'agent QA.</summary>
    public int MaxDiffLinesInReport { get; set; } = 300;
    public Dictionary<AgentRole, AgentProfile> Agents { get; set; } = new()
    {
        [AgentRole.Gameplay] = new AgentProfile { Role = AgentRole.Gameplay, Label = "Claude 1" },
        [AgentRole.Integration] = new AgentProfile { Role = AgentRole.Integration, Label = "Claude 2" },
        [AgentRole.Qa] = new AgentProfile { Role = AgentRole.Qa, Label = "Claude 3" },
    };
}

public sealed class AgentProfile
{
    public AgentRole Role { get; set; }
    public string Label { get; set; } = "";
    public AgentMode Mode { get; set; } = AgentMode.Manual;
    /// <summary>Dossier CLAUDE_CONFIG_DIR propre à cet abonnement (hors du dépôt).</summary>
    public string? ConfigDir { get; set; }
    /// <summary>Adresse du compte attendue (stockée uniquement en local, jamais dans Git).</summary>
    public string? ExpectedAccount { get; set; }
    /// <summary>Déclaration de l'utilisateur : usage supplémentaire payant désactivé sur ce compte Claude.</summary>
    public bool ExtraUsageDisabledConfirmed { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    /// <summary>Scénario du mode simulé : normal, quota, quota-sans-heure, echec, interruption, facturation-inconnue.</summary>
    public string SimulationScenario { get; set; } = "normal";
    public AuthCheck? LastCheck { get; set; }
}

public sealed class AuthCheck
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public AuthState State { get; set; }
    public string Summary { get; set; } = "";
    /// <summary>Constats détaillés ; chacun indique s'il est vérifié par le Workshop ou déclaré par l'utilisateur.</summary>
    public List<string> Findings { get; set; } = new();
    public string? AuthMethod { get; set; }
    public string? ApiProvider { get; set; }
    public string? Account { get; set; }
    public string? Subscription { get; set; }
    public string? ConfigDirectoryReported { get; set; }
    [JsonIgnore] public bool AutomationAllowed => State == AuthState.Verified;
}

public sealed class Mission
{
    public string Id { get; set; } = "";
    public AgentRole Role { get; set; }
    public string Title { get; set; } = "";
    public string Objective { get; set; } = "";
    public string Context { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public List<string> DependsOn { get; set; } = new();
    public List<string> Acceptance { get; set; } = new();
    /// <summary>Identifiant de la mission corrigée (tentative ciblée demandée par le Lead).</summary>
    public string? Corrects { get; set; }

    public MissionStatus Status { get; set; } = MissionStatus.Pending;
    public string? StatusDetail { get; set; }
    /// <summary>Texte de réinitialisation tel que communiqué par le fournisseur (jamais inventé).</summary>
    public string? QuotaResetText { get; set; }
    public DateTimeOffset? QuotaResetAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>Session Claude Code de la mission, pour reprendre sans rejouer le contexte.</summary>
    public string? SessionId { get; set; }
    public int Launches { get; set; }
    public AgentResult? Result { get; set; }
    /// <summary>Commit du worktree enregistré à la fin de la mission.</summary>
    public string? CommitAfter { get; set; }
    public List<string> Logs { get; set; } = new();
}

public sealed class AgentResult
{
    public string Format { get; set; } = "";
    public string RunId { get; set; } = "";
    public string MissionId { get; set; } = "";
    public string BaseCommit { get; set; } = "";
    /// <summary>done | blocked | failed</summary>
    public string Status { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> FilesChanged { get; set; } = new();
    public List<AgentCheck> Checks { get; set; } = new();
    /// <summary>Méthodes statiques Editor à exécuter en mode batch (rôle Intégration).</summary>
    public List<string> EditorMethods { get; set; } = new();
    public string? Notes { get; set; }
    public string Source { get; set; } = "";
}

public sealed class AgentCheck
{
    public string Name { get; set; } = "";
    /// <summary>passed | failed | not_run</summary>
    public string Status { get; set; } = "";
    public string? Details { get; set; }
}

public sealed class CheckResult
{
    public CheckCategory Category { get; set; }
    public string Label { get; set; } = "";
    public CheckStatus Status { get; set; }
    public string Details { get; set; } = "";
    public int? ExitCode { get; set; }
    public string? LogFile { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
}

public sealed class RunEvent
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public string Message { get; set; } = "";
}

public sealed class Run
{
    public string Id { get; set; } = "";
    public string ProjectPath { get; set; } = "";
    public string Objective { get; set; } = "";
    public string PlanSummary { get; set; } = "";
    /// <summary>Commit HEAD du projet au moment de l'import.</summary>
    public string BaseCommit { get; set; } = "";
    /// <summary>Commit du worktree qui reprend les modifications locales non commitées (contexte), s'il y en avait.</summary>
    public string? LocalChangesCommit { get; set; }
    public string? WorktreePath { get; set; }
    public string? Branch { get; set; }
    public RunStatus Status { get; set; } = RunStatus.Ready;
    public string? StatusDetail { get; set; }
    public List<Mission> Missions { get; set; } = new();
    public List<CheckResult> Checks { get; set; } = new();
    public string? ChecksForCommit { get; set; }
    public bool Integrated { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public List<RunEvent> Events { get; set; } = new();

    [JsonIgnore] public string DiffBase => LocalChangesCommit ?? BaseCommit;

    public void Log(string message)
    {
        Events.Add(new RunEvent { Message = message });
        if (Events.Count > 300) Events.RemoveRange(0, Events.Count - 300);
    }
}

public static class RoleInfo
{
    public static string Name(AgentRole role) => role switch
    {
        AgentRole.Gameplay => "Gameplay",
        AgentRole.Integration => "Intégration Unity",
        AgentRole.Qa => "QA",
        _ => role.ToString(),
    };

    public static bool TryParse(string? value, out AgentRole role)
    {
        role = AgentRole.Gameplay;
        switch (value?.Trim().ToLowerInvariant())
        {
            case "gameplay": role = AgentRole.Gameplay; return true;
            case "integration": case "intégration": case "integration-unity": case "unity": role = AgentRole.Integration; return true;
            case "qa": role = AgentRole.Qa; return true;
            default: return false;
        }
    }
}
