using System.Text;
using System.Text.Json.Nodes;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

public sealed record ProjectSnapshot(string Path, string Name, UnityProjectInfo Unity, EditorResolution Editor, GitStatus Git);

/// <summary>Textes échangés avec le Lead (ChatGPT) et les agents : courts, sans transmettre le dépôt entier.</summary>
public static class Reports
{
    private static readonly string[] RoleDescriptions =
    {
        "gameplay — Claude 1 : mécaniques et systèmes de jeu en C# (scripts runtime). Réutilise l'input, les composants et les patterns existants.",
        "integration — Claude 2 : scènes, prefabs, composants et références, uniquement via des scripts Unity Editor idempotents (méthode statique exécutable en batch).",
        "qa — Claude 3 : relit le diff et les journaux des vérifications exécutées par le Workshop, signale erreurs et régressions, précise ce qui a réellement été testé.",
    };

    /// <summary>Résumé du projet + protocole, à copier dans la conversation ChatGPT du Lead.</summary>
    public static string LeadBriefing(ProjectSnapshot p, Run? activeRun)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Unity Workshop — résumé du projet pour le Lead");
        sb.AppendLine();
        sb.AppendLine("Tu es le Lead d'un atelier de développement Unity. Tu prépares des plans courts ; trois agents Claude les exécutent via le Workshop sur mon PC. Sollicite uniquement les rôles nécessaires.");
        sb.AppendLine();
        sb.AppendLine("## Projet");
        sb.AppendLine($"- Nom : {p.Name}");
        sb.AppendLine($"- Unity (ProjectVersion.txt) : {p.Unity.Version ?? "inconnue"} ; éditeur sur le PC : {(p.Editor.Path != null ? p.Editor.Version ?? "sélectionné" : "non disponible")}");
        sb.AppendLine($"- Git : branche {p.Git.Branch ?? "?"}, commit {p.Git.Head ?? "aucun"}{(p.Git.IsDirty ? $", {p.Git.Changes.Count} modification(s) locale(s) non commitée(s)" : ", propre")}");
        var packages = ReadPackages(p.Path);
        if (packages.Count > 0) sb.AppendLine("- Paquets notables : " + string.Join(", ", packages));
        sb.AppendLine("- Gestion de l'input : " + DetectInput(p.Path));
        var conventions = ReadConventions(p.Path);
        if (conventions != null) { sb.AppendLine(); sb.AppendLine("## Conventions du projet (extrait)"); sb.AppendLine(conventions); }
        sb.AppendLine();
        sb.AppendLine("## Scripts existants");
        foreach (var f in ListFiles(p.Path, "*.cs", 60)) sb.AppendLine("- " + f);
        var scenes = ListFiles(p.Path, "*.unity", 15).Concat(ListFiles(p.Path, "*.prefab", 25)).ToList();
        if (scenes.Count > 0) { sb.AppendLine(); sb.AppendLine("## Scènes et prefabs"); foreach (var f in scenes) sb.AppendLine("- " + f); }
        if (activeRun != null)
        {
            sb.AppendLine();
            sb.AppendLine($"## Exécution en cours : {activeRun.Id} ({activeRun.Missions.Count} mission(s), base {Protocol.Short(activeRun.BaseCommit)})");
        }
        sb.AppendLine();
        sb.AppendLine("## Rôles disponibles");
        foreach (var r in RoleDescriptions) sb.AppendLine("- " + r);
        sb.AppendLine();
        sb.AppendLine("## Comment me répondre");
        sb.AppendLine("1. Pose-moi les questions utiles si la consigne est ambiguë, puis propose un plan court.");
        sb.AppendLine("2. Termine par UN bloc ```json``` au format ci-dessous, que je collerai dans le Workshop :");
        sb.AppendLine("```json");
        sb.AppendLine(new JsonObject
        {
            ["format"] = Protocol.PlanFormat,
            ["baseCommit"] = p.Git.Head ?? "",
            ["objective"] = "Objectif global en une phrase",
            ["missions"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "M1", ["role"] = "gameplay", ["title"] = "Titre court",
                    ["objective"] = "Ce qui doit être fait", ["context"] = "Contexte utile, conventions à respecter",
                    ["files"] = new JsonArray("Assets/Scripts/Exemple.cs"), ["dependsOn"] = new JsonArray(),
                    ["acceptance"] = new JsonArray("Critère vérifiable 1", "Critère vérifiable 2"),
                },
                new JsonObject
                {
                    ["id"] = "M2", ["role"] = "integration", ["title"] = "…", ["objective"] = "…", ["context"] = "…",
                    ["files"] = new JsonArray(), ["dependsOn"] = new JsonArray("M1"), ["acceptance"] = new JsonArray("…"),
                }),
        }.ToJsonString(Json.Options));
        sb.AppendLine("```");
        sb.AppendLine("Champs obligatoires par mission : id, role (gameplay | integration | qa), title, objective, context, files, dependsOn, acceptance.");
        sb.AppendLine($"Après l'exécution, je te transmettrai un compte rendu. Pour une correction ciblée (au plus {Protocol.MaxCorrectionsPerMission} tentatives par mission), réponds avec le même format en ajoutant \"kind\": \"correction\" et, dans chaque mission, \"corrects\": \"<id de la mission corrigée>\".");
        return sb.ToString();
    }

    /// <summary>Fiche de mission : prompt des agents automatisés, ou texte à copier en relais manuel.</summary>
    public static string MissionSheet(Run run, Mission m, bool resume, string? qaMaterial = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Mission {m.Id} — {RoleInfo.Name(m.Role)} — {m.Title}");
        sb.AppendLine();
        sb.AppendLine(m.Role switch
        {
            AgentRole.Gameplay => "Tu es l'agent Gameplay d'un atelier Unity. Tu implémentes des mécaniques en C#. Avant d'écrire, lis les scripts existants : réutilise le système d'input, les composants et les conventions du projet. Ne modifie pas les fichiers .unity ou .prefab (rôle Intégration).",
            AgentRole.Integration => "Tu es l'agent Intégration Unity. Tu configures scènes, prefabs, composants et références UNIQUEMENT via un script Editor C# placé dans Assets/Editor/Workshop/. Il expose une méthode « public static void Apply() » exécutable en mode batch (-executeMethod), idempotente : la relancer ne doit rien changer. Charge les assets par chemin (AssetDatabase / PrefabUtility), ne crée pas de doublons, n'édite jamais le YAML des scènes à la main.",
            _ => "Tu es l'agent QA. Tu n'écris pas de code de production. Tu relis le diff et les journaux fournis, tu vérifies chaque critère d'acceptation et tu signales erreurs et régressions. Distingue strictement : fichiers relus, compilation exécutée par le Workshop, tests exécutés, essai en jeu (non réalisable par toi).",
        });
        sb.AppendLine("Ne modifie jamais les fichiers .meta existants ni leurs GUID. Ne crée pas de fichiers hors du périmètre de la mission. Le projet est une copie de travail isolée : n'exécute pas Unity, le Workshop s'en charge.");
        sb.AppendLine();
        if (resume)
        {
            sb.AppendLine("**Reprise** : cette mission a été interrompue. Les fichiers déjà modifiés sont présents dans la copie de travail. Vérifie l'état actuel et termine le travail sans le refaire.");
            sb.AppendLine();
        }
        sb.AppendLine($"## Objectif\n{m.Objective}");
        if (!string.IsNullOrWhiteSpace(m.Context)) sb.AppendLine($"\n## Contexte\n{m.Context}");
        if (m.Files.Count > 0) sb.AppendLine("\n## Fichiers concernés\n" + string.Join('\n', m.Files.Select(f => "- " + f)));
        sb.AppendLine("\n## Critères d'acceptation\n" + string.Join('\n', m.Acceptance.Select(a => "- " + a)));
        var deps = run.Missions.Where(x => m.DependsOn.Contains(x.Id) && x.Result != null).ToList();
        if (deps.Count > 0)
        {
            sb.AppendLine("\n## Comptes rendus des missions précédentes");
            foreach (var d in deps)
            {
                sb.AppendLine($"- {d.Id} ({RoleInfo.Name(d.Role)}) : {d.Result!.Summary}");
                if (d.Result.FilesChanged.Count > 0) sb.AppendLine("  Fichiers : " + string.Join(", ", d.Result.FilesChanged));
                if (d.Result.EditorMethods.Count > 0) sb.AppendLine("  Méthodes Editor : " + string.Join(", ", d.Result.EditorMethods));
            }
        }
        if (m.Corrects != null)
        {
            var target = run.Missions.FirstOrDefault(x => x.Id == m.Corrects);
            sb.AppendLine($"\n## Correction ciblée de {m.Corrects}");
            if (target?.Result != null) sb.AppendLine("Résultat précédent : " + target.Result.Summary);
            sb.AppendLine("Corrige uniquement les erreurs signalées, sans réécrire le reste.");
        }
        if (qaMaterial != null) sb.AppendLine("\n" + qaMaterial);
        sb.AppendLine();
        sb.AppendLine("## Réponse attendue");
        sb.AppendLine("Termine par un bloc ```json``` exactement de cette forme (garde runId, missionId et baseCommit tels quels) :");
        sb.AppendLine("```json");
        var example = new JsonObject
        {
            ["format"] = Protocol.ResultFormat,
            ["runId"] = run.Id,
            ["missionId"] = m.Id,
            ["baseCommit"] = run.BaseCommit,
            ["status"] = "done | blocked | failed",
            ["summary"] = "Ce qui a été fait, en 2 à 4 phrases",
            ["filesChanged"] = new JsonArray("Assets/…"),
            ["checks"] = new JsonArray(new JsonObject { ["name"] = "Ce que tu as réellement vérifié", ["status"] = "passed | failed | not_run", ["details"] = "…" }),
        };
        if (m.Role == AgentRole.Integration) example["editorMethods"] = new JsonArray("Espace.De.Noms.Classe.Apply");
        example["notes"] = "Points d'attention éventuels";
        sb.AppendLine(example.ToJsonString(Json.Options));
        sb.AppendLine("```");
        return sb.ToString();
    }

    /// <summary>Matériel transmis à l'agent QA : diff tronqué et résultats des vérifications du Workshop.</summary>
    public static string QaMaterial(Run run, GitDiff diff, int maxLines)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Vérifications exécutées par le Workshop");
        if (run.Checks.Count == 0) sb.AppendLine("- Aucune.");
        foreach (var c in run.Checks) sb.AppendLine($"- [{CheckLabel(c.Status)}] {c.Label} : {c.Details}");
        sb.AppendLine($"\n## Diff ({diff.Files.Count} fichier(s) ; {diff.Stat})");
        sb.AppendLine("```diff");
        sb.AppendLine(Truncate(diff.Patch, maxLines));
        sb.AppendLine("```");
        return sb.ToString();
    }

    /// <summary>Compte rendu de l'exécution, à copier dans la conversation du Lead.</summary>
    public static string RunReport(Run run, GitDiff? diff, int maxLines)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Compte rendu Unity Workshop — {run.Id}");
        sb.AppendLine($"Objectif : {run.Objective}");
        sb.AppendLine($"Base : {Protocol.Short(run.BaseCommit)} · État : {RunLabel(run.Status)}{(run.StatusDetail != null ? " — " + run.StatusDetail : "")}");
        sb.AppendLine();
        sb.AppendLine("## Missions");
        foreach (var m in run.Missions)
        {
            sb.Append($"- {m.Id} [{RoleInfo.Name(m.Role)}] {m.Title} : {MissionLabel(m.Status)}");
            if (m.StatusDetail != null && m.StatusDetail != m.Result?.Summary) sb.Append($" ({m.StatusDetail})");
            sb.AppendLine();
            if (m.Result != null)
            {
                sb.AppendLine($"  Résumé : {m.Result.Summary}");
                foreach (var c in m.Result.Checks) sb.AppendLine($"  - Déclaré par l'agent [{c.Status}] {c.Name}{(c.Details != null ? " : " + c.Details : "")}");
                if (!string.IsNullOrWhiteSpace(m.Result.Notes)) sb.AppendLine($"  Notes : {m.Result.Notes}");
            }
        }
        sb.AppendLine();
        sb.AppendLine("## Vérifications (exécutées par le Workshop sur le PC)");
        if (run.Checks.Count == 0) sb.AppendLine("- Aucune vérification exécutée pour l'instant.");
        foreach (var c in run.Checks) sb.AppendLine($"- {CategoryLabel(c.Category)} — [{CheckLabel(c.Status)}] {c.Label} : {c.Details}");
        if (diff != null)
        {
            sb.AppendLine();
            sb.AppendLine($"## Fichiers modifiés ({diff.Files.Count}) — {diff.Stat}");
            foreach (var f in diff.Files) sb.AppendLine($"- {f.Status} : {f.Path}");
            sb.AppendLine();
            sb.AppendLine("```diff");
            sb.AppendLine(Truncate(diff.Patch, maxLines));
            sb.AppendLine("```");
        }
        sb.AppendLine();
        var corrections = run.Missions.Where(m => m.Corrects == null).Select(m =>
            $"{m.Id} : {Protocol.MaxCorrectionsPerMission - run.Missions.Count(x => x.Corrects != null && Root(run, x) == m.Id)} restante(s)");
        sb.AppendLine("Tentatives de correction : " + string.Join(" ; ", corrections) + ".");
        sb.AppendLine("Relis le résultat et le diff. Si une erreur a été introduite, renvoie un plan de correction (\"kind\": \"correction\"). Sinon, résume-moi le résultat et ce que je dois essayer dans Unity.");
        return sb.ToString();
    }

    private static string Root(Run run, Mission m)
    {
        var cur = m;
        for (var i = 0; cur.Corrects != null && i < 20; i++)
            cur = run.Missions.FirstOrDefault(x => x.Id == cur.Corrects) ?? cur;
        return cur.Id;
    }

    public static string Truncate(string text, int maxLines)
    {
        var lines = text.Split('\n');
        return lines.Length <= maxLines ? text.TrimEnd() : string.Join('\n', lines.Take(maxLines)) + $"\n… ({lines.Length - maxLines} ligne(s) supplémentaire(s) visibles dans le Workshop)";
    }

    public static string MissionLabel(MissionStatus s) => s switch
    {
        MissionStatus.Pending => "En attente",
        MissionStatus.Running => "En cours",
        MissionStatus.Done => "Terminée",
        MissionStatus.Blocked => "Bloquée",
        MissionStatus.WaitingQuota => "En attente de quota",
        MissionStatus.WaitingManual => "En attente du relais manuel",
        MissionStatus.Interrupted => "Interrompue",
        MissionStatus.Failed => "Échouée",
        MissionStatus.Cancelled => "Annulée",
        _ => s.ToString(),
    };

    public static string RunLabel(RunStatus s) => s switch
    {
        RunStatus.Ready => "Prête à lancer",
        RunStatus.Running => "En cours",
        RunStatus.Paused => "En pause",
        RunStatus.WaitingQuota => "En attente de quota",
        RunStatus.Blocked => "Bloquée",
        RunStatus.Completed => "Terminée",
        RunStatus.Archived => "Archivée",
        _ => s.ToString(),
    };

    public static string CheckLabel(CheckStatus s) => s switch
    {
        CheckStatus.Passed => "réussi",
        CheckStatus.Failed => "échec",
        CheckStatus.NotRun => "non exécuté",
        CheckStatus.Unavailable => "indisponible",
        CheckStatus.Todo => "à faire",
        CheckStatus.Blocked => "bloqué",
        _ => s.ToString(),
    };

    public static string CategoryLabel(CheckCategory c) => c switch
    {
        CheckCategory.Files => "Modification de fichiers",
        CheckCategory.Compilation => "Compilation C#",
        CheckCategory.EditorScripts => "Scripts Editor",
        CheckCategory.Tests => "Tests exécutés",
        CheckCategory.AgentReview => "Relecture QA",
        CheckCategory.ManualPlay => "Essai en jeu",
        _ => c.ToString(),
    };

    public static List<string> ListFiles(string root, string pattern, int max)
    {
        var assets = Path.Combine(root, "Assets");
        if (!Directory.Exists(assets)) return new List<string>();
        return Directory.EnumerateFiles(assets, pattern, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Take(max)
            .ToList();
    }

    private static List<string> ReadPackages(string root)
    {
        var path = Path.Combine(root, "Packages", "manifest.json");
        if (!File.Exists(path)) return new List<string>();
        try
        {
            var deps = JsonNode.Parse(File.ReadAllText(path))?["dependencies"] as JsonObject;
            return deps?.Select(kv => kv.Key).Where(k => !k.StartsWith("com.unity.modules.")).Take(20).ToList() ?? new List<string>();
        }
        catch (System.Text.Json.JsonException) { return new List<string>(); }
    }

    private static string DetectInput(string root)
    {
        var scripts = ListFiles(root, "*.cs", 400);
        bool newInput = false, legacy = false;
        foreach (var rel in scripts)
        {
            var text = File.ReadAllText(Path.Combine(root, rel));
            newInput |= text.Contains("UnityEngine.InputSystem");
            legacy |= text.Contains("Input.GetKey") || text.Contains("Input.GetAxis") || text.Contains("Input.GetButton");
        }
        var wrapper = scripts.FirstOrDefault(s => Path.GetFileName(s).Contains("Input", StringComparison.OrdinalIgnoreCase));
        var kind = (newInput, legacy) switch
        {
            (true, true) => "Input System et Input Manager (compilation conditionnelle)",
            (true, false) => "Input System (nouveau)",
            (false, true) => "Input Manager (ancien)",
            _ => "non détectée",
        };
        return wrapper != null ? $"{kind} ; point d'entrée existant : {wrapper}" : kind;
    }

    private static string? ReadConventions(string root)
    {
        foreach (var name in new[] { "WORKSHOP.md", "CLAUDE.md", "CONVENTIONS.md" })
        {
            var path = Path.Combine(root, name);
            if (File.Exists(path)) return string.Join('\n', File.ReadLines(path).Take(40));
        }
        return null;
    }
}
