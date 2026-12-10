using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

public sealed record Issue(string Path, string Message);

public sealed class PlanValidation
{
    public List<Issue> Errors { get; } = new();
    public List<Issue> Warnings { get; } = new();
    public bool Ok => Errors.Count == 0;
    public bool IsCorrection { get; set; }
    public string Objective { get; set; } = "";
    public string? BaseCommit { get; set; }
    public List<Mission> Missions { get; } = new();
}

/// <summary>Formats échangés avec le Lead (ChatGPT) et les agents. Voir docs/FORMATS.md.</summary>
public static partial class Protocol
{
    public const string PlanFormat = "unity-workshop/plan@1";
    public const string ResultFormat = "unity-workshop/result@1";
    public const int MaxCorrectionsPerMission = 2;

    /// <summary>Extrait le premier objet JSON pertinent d'un texte collé (bloc ```json ou texte brut).</summary>
    public static JsonNode? ExtractJson(string text, string? expectedFormat = null)
    {
        var candidates = new List<string>();
        foreach (Match m in FencedBlock().Matches(text)) candidates.Add(m.Groups[1].Value);
        var first = text.IndexOf('{');
        var last = text.LastIndexOf('}');
        if (first >= 0 && last > first) candidates.Add(text[first..(last + 1)]);
        JsonNode? fallback = null;
        foreach (var c in candidates)
        {
            JsonNode? node;
            try { node = JsonNode.Parse(c, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
            catch (JsonException) { continue; }
            if (node is not JsonObject) continue;
            if (expectedFormat == null || (node["format"] as JsonValue)?.ToString() == expectedFormat) return node;
            fallback ??= node;
        }
        return fallback;
    }

    public static PlanValidation ValidatePlan(string text, string? currentHead, Run? activeRun)
    {
        var v = new PlanValidation();
        var root = ExtractJson(text, PlanFormat);
        if (root is not JsonObject obj)
        {
            v.Errors.Add(new Issue("(texte)", "Aucun objet JSON lisible. Collez la réponse du Lead contenant le bloc ```json du plan."));
            return v;
        }

        var format = S(obj, "format");
        if (format == null) v.Errors.Add(new Issue("format", $"Champ manquant : « format » doit valoir « {PlanFormat} »."));
        else if (format != PlanFormat) v.Errors.Add(new Issue("format", $"Format « {format} » non pris en charge (attendu : « {PlanFormat} »)."));

        v.IsCorrection = string.Equals(S(obj, "kind"), "correction", StringComparison.OrdinalIgnoreCase);
        v.Objective = S(obj, "objective") ?? "";
        if (string.IsNullOrWhiteSpace(v.Objective)) v.Errors.Add(new Issue("objective", "Champ manquant : « objective » (objectif global)."));

        v.BaseCommit = S(obj, "baseCommit");
        if (v.BaseCommit == null)
            v.Warnings.Add(new Issue("baseCommit", "« baseCommit » absent : impossible de vérifier que le plan a été préparé pour la version actuelle du projet."));
        else
        {
            var expected = v.IsCorrection ? activeRun?.BaseCommit : currentHead;
            if (expected != null && !SameCommit(v.BaseCommit, expected))
                (v.IsCorrection ? v.Errors : v.Warnings).Add(new Issue("baseCommit",
                    $"Le plan a été préparé pour la version {Short(v.BaseCommit)}, mais {(v.IsCorrection ? "l'exécution active part de" : "le projet est à")} {Short(expected)}. Renvoyez le résumé du projet au Lead si nécessaire."));
        }

        if (v.IsCorrection && activeRun == null)
            v.Errors.Add(new Issue("kind", "Plan de correction reçu, mais aucune exécution n'est active."));

        if (obj["missions"] is not JsonArray missions || missions.Count == 0)
        {
            v.Errors.Add(new Issue("missions", "Champ manquant ou vide : « missions » (liste des missions)."));
            return v;
        }

        var existingIds = activeRun?.Missions.Select(m => m.Id).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < missions.Count; i++)
        {
            var p = $"missions[{i}]";
            if (missions[i] is not JsonObject mo) { v.Errors.Add(new Issue(p, "Chaque mission doit être un objet JSON.")); continue; }
            var m = new Mission
            {
                Id = S(mo, "id") ?? "",
                Title = S(mo, "title") ?? "",
                Objective = S(mo, "objective") ?? "",
                Context = S(mo, "context") ?? "",
                Files = StrList(mo, "files"),
                DependsOn = StrList(mo, "dependsOn"),
                Acceptance = StrList(mo, "acceptance"),
                Corrects = S(mo, "corrects"),
            };
            var label = string.IsNullOrEmpty(m.Id) ? p : $"{p} ({m.Id})";

            if (string.IsNullOrWhiteSpace(m.Id)) v.Errors.Add(new Issue($"{p}.id", "Champ manquant : « id »."));
            else if (!IdPattern().IsMatch(m.Id)) v.Errors.Add(new Issue($"{p}.id", $"Identifiant « {m.Id} » invalide (lettres, chiffres, - et _ uniquement)."));
            else if (!ids.Add(m.Id) || existingIds.Contains(m.Id)) v.Errors.Add(new Issue($"{p}.id", $"Identifiant « {m.Id} » en double."));

            var roleText = S(mo, "role");
            if (roleText == null) v.Errors.Add(new Issue($"{label}.role", "Champ manquant : « role » (gameplay, integration ou qa)."));
            else if (!RoleInfo.TryParse(roleText, out var role)) v.Errors.Add(new Issue($"{label}.role", $"Rôle « {roleText} » inconnu (gameplay, integration ou qa)."));
            else m.Role = role;

            if (string.IsNullOrWhiteSpace(m.Title)) v.Errors.Add(new Issue($"{label}.title", "Champ manquant : « title »."));
            if (string.IsNullOrWhiteSpace(m.Objective)) v.Errors.Add(new Issue($"{label}.objective", "Champ manquant : « objective »."));
            if (mo["context"] == null) v.Errors.Add(new Issue($"{label}.context", "Champ manquant : « context » (peut être une chaîne courte)."));
            if (mo["files"] is not JsonArray) v.Errors.Add(new Issue($"{label}.files", "Champ manquant : « files » (liste, éventuellement vide)."));
            else if (m.Files.Count == 0) v.Warnings.Add(new Issue($"{label}.files", "Aucun fichier concerné indiqué."));
            if (mo["dependsOn"] is not JsonArray) v.Errors.Add(new Issue($"{label}.dependsOn", "Champ manquant : « dependsOn » (liste, éventuellement vide)."));
            if (m.Acceptance.Count == 0) v.Errors.Add(new Issue($"{label}.acceptance", "Champ manquant : « acceptance » (au moins un critère vérifiable)."));
            if (m.Files.Any(f => f.Contains("..") || Path.IsPathRooted(f)))
                v.Errors.Add(new Issue($"{label}.files", "Les chemins doivent être relatifs au projet, sans « .. »."));

            if (v.IsCorrection)
            {
                if (m.Corrects == null) v.Errors.Add(new Issue($"{label}.corrects", "Champ manquant : « corrects » (mission corrigée)."));
                else if (activeRun != null)
                {
                    var target = activeRun.Missions.FirstOrDefault(x => x.Id == m.Corrects);
                    if (target == null) v.Errors.Add(new Issue($"{label}.corrects", $"Mission « {m.Corrects} » inconnue dans l'exécution active."));
                    else
                    {
                        var origin = RootOf(activeRun, target);
                        var used = activeRun.Missions.Count(x => x.Corrects != null && RootOf(activeRun, x).Id == origin.Id)
                                   + v.Missions.Count(x => x.Corrects != null && activeRun.Missions.FirstOrDefault(y => y.Id == x.Corrects) is { } t && RootOf(activeRun, t).Id == origin.Id);
                        if (used >= MaxCorrectionsPerMission)
                            v.Errors.Add(new Issue($"{label}.corrects", $"Limite atteinte : déjà {MaxCorrectionsPerMission} tentatives de correction pour « {origin.Id} »."));
                    }
                }
            }
            else if (m.Corrects != null)
                v.Warnings.Add(new Issue($"{label}.corrects", "« corrects » ignoré : ce n'est pas un plan de correction."));
            v.Missions.Add(m);
        }

        // Dépendances : existence, auto-référence, cycles.
        var known = new HashSet<string>(ids.Concat(existingIds), StringComparer.Ordinal);
        foreach (var m in v.Missions)
            foreach (var d in m.DependsOn)
            {
                if (d == m.Id) v.Errors.Add(new Issue($"{m.Id}.dependsOn", "Une mission ne peut pas dépendre d'elle-même."));
                else if (!known.Contains(d)) v.Errors.Add(new Issue($"{m.Id}.dependsOn", $"Dépendance invalide : « {d} » n'existe pas."));
            }
        var cycle = FindCycle(v.Missions);
        if (cycle != null) v.Errors.Add(new Issue("missions", "Dépendances circulaires : " + string.Join(" → ", cycle) + "."));

        if (!v.IsCorrection && v.Missions.Count > 0 && v.Missions.All(m => m.Role != AgentRole.Qa))
            v.Warnings.Add(new Issue("missions", "Aucune mission QA : les vérifications du Workshop seront exécutées, sans relecture par l'agent QA."));
        return v;
    }

    private static Mission RootOf(Run run, Mission m)
    {
        var current = m;
        for (var guard = 0; current.Corrects != null && guard < 20; guard++)
        {
            var parent = run.Missions.FirstOrDefault(x => x.Id == current.Corrects);
            if (parent == null) break;
            current = parent;
        }
        return current;
    }

    internal static List<string>? FindCycle(IReadOnlyList<Mission> missions)
    {
        var byId = missions.Where(m => !string.IsNullOrEmpty(m.Id)).GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var state = new Dictionary<string, int>(); // 0 = non vu, 1 = en cours, 2 = fini
        var stack = new List<string>();
        List<string>? found = null;
        void Visit(string id)
        {
            if (found != null) return;
            state[id] = 1;
            stack.Add(id);
            foreach (var d in byId[id].DependsOn.Where(byId.ContainsKey))
            {
                var s = state.GetValueOrDefault(d);
                if (s == 1) { found = stack.Skip(stack.IndexOf(d)).Append(d).ToList(); return; }
                if (s == 0) Visit(d);
                if (found != null) return;
            }
            stack.RemoveAt(stack.Count - 1);
            state[id] = 2;
        }
        foreach (var id in byId.Keys) if (state.GetValueOrDefault(id) == 0) Visit(id);
        return found;
    }

    /// <summary>Lit le résultat d'un agent (sortie Claude Code ou texte collé en relais manuel).</summary>
    public static (AgentResult? Result, List<Issue> Errors) ParseResult(string text)
    {
        var errors = new List<Issue>();
        var root = ExtractJson(text, ResultFormat) as JsonObject;
        if (root == null)
        {
            errors.Add(new Issue("(texte)", $"Aucun bloc JSON « {ResultFormat} » trouvé dans le résultat."));
            return (null, errors);
        }
        AgentResult? r;
        try { r = root.Deserialize<AgentResult>(Json.Options); }
        catch (JsonException ex)
        {
            errors.Add(new Issue("(json)", "Résultat illisible : " + ex.Message));
            return (null, errors);
        }
        if (r == null) { errors.Add(new Issue("(json)", "Résultat vide.")); return (null, errors); }
        if (r.Format != ResultFormat) errors.Add(new Issue("format", $"« format » doit valoir « {ResultFormat} »."));
        if (string.IsNullOrWhiteSpace(r.RunId)) errors.Add(new Issue("runId", "Champ manquant : « runId »."));
        if (string.IsNullOrWhiteSpace(r.MissionId)) errors.Add(new Issue("missionId", "Champ manquant : « missionId »."));
        if (string.IsNullOrWhiteSpace(r.BaseCommit)) errors.Add(new Issue("baseCommit", "Champ manquant : « baseCommit »."));
        if (r.Status is not ("done" or "blocked" or "failed")) errors.Add(new Issue("status", "« status » doit valoir done, blocked ou failed."));
        if (string.IsNullOrWhiteSpace(r.Summary)) errors.Add(new Issue("summary", "Champ manquant : « summary »."));
        return (r, errors);
    }

    /// <summary>Détecte un résultat qui concerne une autre mission, une autre exécution ou une autre version du projet.</summary>
    public static List<Issue> CheckResultBelongs(AgentResult r, Run run, Mission mission)
    {
        var issues = new List<Issue>();
        if (r.RunId != run.Id)
            issues.Add(new Issue("runId", $"Ce résultat appartient à l'exécution « {r.RunId} », pas à « {run.Id} »."));
        if (r.MissionId != mission.Id)
            issues.Add(new Issue("missionId", $"Ce résultat concerne la mission « {r.MissionId} », pas « {mission.Id} »."));
        if (!SameCommit(r.BaseCommit, run.BaseCommit))
            issues.Add(new Issue("baseCommit", $"Ce résultat a été produit sur la version {Short(r.BaseCommit)} du projet, pas sur {Short(run.BaseCommit)}."));
        return issues;
    }

    public static bool SameCommit(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        a = a.Trim(); b = b.Trim();
        var n = Math.Min(a.Length, b.Length);
        return n >= 7 && string.Compare(a, 0, b, 0, n, StringComparison.OrdinalIgnoreCase) == 0;
    }

    public static string Short(string? commit) => string.IsNullOrEmpty(commit) ? "?" : commit[..Math.Min(8, commit.Length)];

    private static string? S(JsonObject o, string key)
    {
        var n = o[key];
        return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }

    private static List<string> StrList(JsonObject o, string key) =>
        o[key] is JsonArray a ? a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList() : new List<string>();

    [GeneratedRegex(@"```(?:json)?\s*\r?\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex IdPattern();
}
