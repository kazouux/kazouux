using System.Text.Json;
using System.Text.Json.Serialization;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

public static class Json
{
    public static readonly JsonSerializerOptions Options = Create(indented: true);
    public static readonly JsonSerializerOptions Compact = Create(indented: false);

    private static JsonSerializerOptions Create(bool indented)
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = indented,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}

/// <summary>
/// Données locales du Workshop : configuration, exécutions, journaux, worktrees.
/// Le dossier est hors du dépôt (par défaut %LOCALAPPDATA%\UnityWorkshop) et ne doit jamais être poussé sur GitHub.
/// </summary>
public sealed class WorkshopStore
{
    private readonly object _gate = new();

    public string DataDir { get; }
    public string ConfigPath => Path.Combine(DataDir, "workshop.local.json");
    public string RunsDir => Path.Combine(DataDir, "runs");
    public string WorktreesDir => Path.Combine(DataDir, "worktrees");
    public string ProjectsDir => Path.Combine(DataDir, "projects");
    public string ProfilesDir => Path.Combine(DataDir, "claude-profiles");

    public WorkshopStore(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(RunsDir);
    }

    public static string DefaultDataDir()
    {
        var env = Environment.GetEnvironmentVariable("UNITY_WORKSHOP_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityWorkshop");
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var root = string.IsNullOrWhiteSpace(xdg)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
            : xdg;
        return Path.Combine(root, "UnityWorkshop");
    }

    public WorkshopConfig LoadConfig()
    {
        lock (_gate)
        {
            if (!File.Exists(ConfigPath)) return new WorkshopConfig();
            var cfg = JsonSerializer.Deserialize<WorkshopConfig>(File.ReadAllText(ConfigPath), Json.Options) ?? new WorkshopConfig();
            // Garantit la présence des trois rôles, avec un rôle cohérent pour chaque entrée.
            var defaults = new WorkshopConfig();
            foreach (var (role, profile) in defaults.Agents)
                if (!cfg.Agents.ContainsKey(role)) cfg.Agents[role] = profile;
            foreach (var (role, profile) in cfg.Agents) profile.Role = role;
            return cfg;
        }
    }

    public void SaveConfig(WorkshopConfig config)
    {
        lock (_gate) WriteAtomic(ConfigPath, JsonSerializer.Serialize(config, Json.Options));
    }

    public string RunDir(string runId) => Path.Combine(RunsDir, SafeName(runId));
    public string RunLogDir(string runId) => Path.Combine(RunDir(runId), "logs");

    public void SaveRun(Run run)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(RunDir(run.Id));
            WriteAtomic(Path.Combine(RunDir(run.Id), "run.json"), JsonSerializer.Serialize(run, Json.Options));
        }
    }

    public Run? LoadRun(string runId)
    {
        lock (_gate)
        {
            var path = Path.Combine(RunDir(runId), "run.json");
            return File.Exists(path) ? JsonSerializer.Deserialize<Run>(File.ReadAllText(path), Json.Options) : null;
        }
    }

    public IEnumerable<Run> LoadAllRuns()
    {
        if (!Directory.Exists(RunsDir)) yield break;
        foreach (var dir in Directory.GetDirectories(RunsDir).OrderBy(d => d))
        {
            Run? run = null;
            try { run = LoadRun(Path.GetFileName(dir)); } catch (JsonException) { /* exécution illisible : ignorée */ }
            if (run != null) yield return run;
        }
    }

    public string NewLogPath(string runId, string name)
    {
        var dir = RunLogDir(runId);
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(dir, $"{stamp}-{SafeName(name)}.log");
        var i = 1;
        while (File.Exists(path)) path = Path.Combine(dir, $"{stamp}-{SafeName(name)}-{i++}.log");
        return path;
    }

    public static string SafeName(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray();
        var s = new string(chars).Trim('.');
        return string.IsNullOrEmpty(s) ? "_" : s;
    }

    public static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}
