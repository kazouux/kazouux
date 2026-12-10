using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UnityWorkshop.Models;

namespace UnityWorkshop.Services;

public sealed record UnityProjectInfo(bool IsUnityProject, string? Version, string? Revision, string? Error);

public sealed record UnityEditorCandidate(string Version, string Path, string Source);

public sealed record EditorResolution(string? Path, string? Version, string Match, string Message, IReadOnlyList<UnityEditorCandidate> Installed);

public static partial class UnityProject
{
    /// <summary>Lit ProjectSettings/ProjectVersion.txt (m_EditorVersion et m_EditorVersionWithRevision).</summary>
    public static UnityProjectInfo Read(string projectDir)
    {
        var path = Path.Combine(projectDir, "ProjectSettings", "ProjectVersion.txt");
        if (!Directory.Exists(Path.Combine(projectDir, "Assets")))
            return new UnityProjectInfo(false, null, null, "Dossier « Assets » absent : ce n'est pas un projet Unity.");
        if (!File.Exists(path))
            return new UnityProjectInfo(true, null, null, "ProjectSettings/ProjectVersion.txt introuvable.");
        string? version = null, revision = null;
        foreach (var line in File.ReadAllLines(path))
        {
            var m = VersionLine().Match(line);
            if (!m.Success) continue;
            if (m.Groups[1].Value == "m_EditorVersion") version = m.Groups[2].Value.Trim();
            else revision = m.Groups[2].Value.Trim();
        }
        return new UnityProjectInfo(true, version, revision, version == null ? "Version introuvable dans ProjectVersion.txt." : null);
    }

    /// <summary>« 6000.0.23f1 » → « 6000.0 » (branche majeure.mineure).</summary>
    public static string? Stream(string? version)
    {
        if (version == null) return null;
        var parts = version.Split('.');
        return parts.Length >= 2 ? parts[0] + "." + parts[1] : null;
    }

    /// <summary>
    /// Détecte si le projet est ouvert dans un Unity Editor. Sous Windows, Unity verrouille Temp/UnityLockfile
    /// tant que l'éditeur est ouvert ; un fichier présent mais non verrouillé est un reste d'une session précédente.
    /// </summary>
    public static bool IsOpenInEditor(string projectDir)
    {
        var lockFile = Path.Combine(projectDir, "Temp", "UnityLockfile");
        if (!File.Exists(lockFile)) return false;
        try
        {
            using var fs = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    [GeneratedRegex(@"^(m_EditorVersion|m_EditorVersionWithRevision):\s*(.+)$")]
    private static partial Regex VersionLine();
}

/// <summary>Recherche des éditeurs Unity installés (Unity Hub et emplacements usuels).</summary>
public sealed class UnityLocator
{
    private readonly IReadOnlyList<string> _extraRoots;

    public UnityLocator(IReadOnlyList<string>? extraRoots = null) => _extraRoots = extraRoots ?? Array.Empty<string>();

    public IReadOnlyList<UnityEditorCandidate> FindInstalled()
    {
        var found = new Dictionary<string, UnityEditorCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, source) in CandidateRoots())
        {
            if (!Directory.Exists(root)) continue;
            foreach (var versionDir in SafeDirs(root))
            {
                var exe = EditorExecutable(versionDir);
                if (exe != null) found.TryAdd(exe, new UnityEditorCandidate(Path.GetFileName(versionDir), exe, source));
            }
        }
        foreach (var c in FromHubEditorsFiles()) found.TryAdd(c.Path, c);
        return found.Values.OrderByDescending(c => c.Version, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public EditorResolution Resolve(string? projectVersion, string? manualPath)
    {
        var installed = FindInstalled();
        if (!string.IsNullOrWhiteSpace(manualPath))
        {
            if (File.Exists(manualPath))
                return new EditorResolution(manualPath, GuessVersion(manualPath), "manuel", "Éditeur choisi manuellement.", installed);
            return new EditorResolution(null, null, "introuvable", $"Le chemin choisi n'existe plus : {manualPath}", installed);
        }
        if (projectVersion == null)
            return new EditorResolution(null, null, "inconnu", "Version du projet inconnue : sélectionnez Unity.exe manuellement.", installed);
        var exact = installed.FirstOrDefault(c => string.Equals(c.Version, projectVersion, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return new EditorResolution(exact.Path, exact.Version, "exact", $"Unity {exact.Version} trouvé ({exact.Source}).", installed);
        var stream = UnityProject.Stream(projectVersion);
        var sameStream = installed.FirstOrDefault(c => UnityProject.Stream(c.Version) == stream);
        if (sameStream != null)
            // Même branche (ex. 6000.0.x) : mise à jour mineure sans risque, utilisée automatiquement.
            return new EditorResolution(sameStream.Path, sameStream.Version, "compatible",
                $"Unity {projectVersion} n'est pas installé : Unity {sameStream.Version} (même branche {stream}) est utilisé. Choisissez un autre Unity.exe si besoin.", installed);
        return new EditorResolution(null, null, "absent",
            installed.Count == 0
                ? $"Aucun éditeur Unity détecté. Installez Unity {projectVersion} avec Unity Hub ou sélectionnez Unity.exe."
                : $"Unity {projectVersion} n'est pas installé. Installez-le avec Unity Hub ou sélectionnez Unity.exe manuellement.", installed);
    }

    private IEnumerable<(string Root, string Source)> CandidateRoots()
    {
        foreach (var r in _extraRoots) yield return (r, "dossier configuré");
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var secondary = Path.Combine(appData, "UnityHub", "secondaryInstallPath.json");
            if (File.Exists(secondary))
            {
                string? custom = null;
                try { custom = JsonSerializer.Deserialize<string>(File.ReadAllText(secondary)); } catch (JsonException) { }
                if (!string.IsNullOrWhiteSpace(custom)) yield return (custom, "dossier d'installation Unity Hub");
            }
            foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                if (!string.IsNullOrEmpty(pf)) yield return (Path.Combine(pf, "Unity", "Hub", "Editor"), "Unity Hub");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return (Path.Combine(home, "Unity", "Hub", "Editor"), "Unity Hub");
            yield return ("/Applications/Unity/Hub/Editor", "Unity Hub");
        }
    }

    private static IEnumerable<UnityEditorCandidate> FromHubEditorsFiles()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var name in new[] { "editors-v2.json", "editors.json" })
        {
            var path = Path.Combine(appData, "UnityHub", name);
            if (!File.Exists(path)) continue;
            string text;
            try { text = File.ReadAllText(path); } catch (IOException) { continue; }
            // Format interne de Unity Hub, non documenté : lecture tolérante des chemins vers Unity.exe.
            foreach (Match m in Regex.Matches(text, @"""([^""]*?Unity\.exe)"""))
            {
                var exe = Regex.Unescape(m.Groups[1].Value);
                if (File.Exists(exe)) yield return new UnityEditorCandidate(GuessVersion(exe) ?? "?", exe, "éditeur ajouté dans Unity Hub");
            }
        }
    }

    private static string? EditorExecutable(string versionDir)
    {
        foreach (var rel in new[] { Path.Combine("Editor", "Unity.exe"), Path.Combine("Editor", "Unity"), Path.Combine("Unity.app", "Contents", "MacOS", "Unity") })
        {
            var p = Path.Combine(versionDir, rel);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string? GuessVersion(string exePath)
    {
        // …\Hub\Editor\6000.0.23f1\Editor\Unity.exe
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(exePath));
        var name = dir == null ? null : Path.GetFileName(dir);
        return name != null && Regex.IsMatch(name, @"^\d+\.\d+\.\d+[abfp]\d+") ? name : null;
    }

    private static IEnumerable<string> SafeDirs(string root)
    {
        try { return Directory.GetDirectories(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}

public sealed record UnityBatchResult(int ExitCode, bool TimedOut, bool Cancelled, bool ProjectLocked, string LogFile, IReadOnlyList<string> CompileErrors, string Tail);

public sealed record TestRunSummary(int Total, int Passed, int Failed, int Skipped, IReadOnlyList<string> FailedTests);

/// <summary>Lance Unity en mode batch. Les appels sont sérialisés : un seul Unity à la fois.</summary>
public sealed partial class UnityBatchRunner
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<UnityBatchResult> RunAsync(string unityExe, string projectDir, IEnumerable<string> extraArgs, string logFile, TimeSpan timeout, bool quit, CancellationToken ct)
    {
        if (UnityProject.IsOpenInEditor(projectDir))
            return new UnityBatchResult(-1, false, false, true, logFile, Array.Empty<string>(),
                "Le projet est ouvert dans Unity Editor. Fermez-le, puis relancez les vérifications.");

        await Gate.WaitAsync(ct);
        try
        {
            var args = new List<string> { "-batchmode", "-nographics", "-projectPath", projectDir, "-logFile", logFile };
            if (quit) args.Add("-quit");
            args.AddRange(extraArgs);
            var r = await ProcessRunner.RunAsync(new ProcessSpec
            {
                FileName = unityExe,
                Arguments = args,
                WorkingDirectory = projectDir,
                Timeout = timeout,
                LogFile = logFile + ".process.txt",
            }, ct);
            var log = File.Exists(logFile) ? await File.ReadAllTextAsync(logFile, CancellationToken.None) : r.Stdout + r.Stderr;
            var locked = log.Contains("another Unity instance is running", StringComparison.OrdinalIgnoreCase)
                         || log.Contains("Multiple Unity instances cannot open the same project", StringComparison.OrdinalIgnoreCase);
            var errors = CompileError().Matches(log).Select(m => m.Value.Trim()).Distinct().Take(50).ToList();
            var tail = string.Join('\n', log.Split('\n').TakeLast(40));
            return new UnityBatchResult(r.ExitCode, r.TimedOut, r.Cancelled, locked, logFile, errors, tail);
        }
        finally { Gate.Release(); }
    }

    public static TestRunSummary? ParseTestResults(string xmlPath)
    {
        if (!File.Exists(xmlPath)) return null;
        var doc = XDocument.Load(xmlPath);
        var run = doc.Root;
        if (run == null) return null;
        int Attr(string n) => int.TryParse(run.Attribute(n)?.Value, out var v) ? v : 0;
        var failed = doc.Descendants("test-case")
            .Where(tc => tc.Attribute("result")?.Value == "Failed")
            .Select(tc => tc.Attribute("fullname")?.Value ?? tc.Attribute("name")?.Value ?? "?")
            .ToList();
        return new TestRunSummary(Attr("total"), Attr("passed"), Attr("failed"), Attr("skipped"), failed);
    }

    [GeneratedRegex(@"[^\r\n]*error CS\d{4}[^\r\n]*")]
    private static partial Regex CompileError();
}
