namespace UnityWorkshop.Services;

public sealed record GitStatus(bool IsRepo, string? Branch, string? Head, string? HeadShort, IReadOnlyList<string> Changes, string? Error)
{
    public bool IsDirty => Changes.Count > 0;
}

public sealed record DiffFile(string Status, string Path);

public sealed record GitDiff(IReadOnlyList<DiffFile> Files, string Stat, string Patch);

/// <summary>Opérations Git utilisées par le Workshop. Aucune ne réécrit l'historique de l'utilisateur.</summary>
public sealed class GitService
{
    // Identité utilisée uniquement pour les commits du Workshop dans ses worktrees (adresse non routable).
    private static readonly string[] Identity = { "-c", "user.name=Unity Workshop", "-c", "user.email=workshop@localhost.invalid", "-c", "commit.gpgsign=false" };
    // Les fins de ligne suivent la configuration Git de l'utilisateur (core.autocrlf) pour TOUTES les commandes :
    // forcer une valeur pour les seuls commits ferait apparaître des fichiers intacts comme modifiés sous Windows.

    public async Task<ProcessResult> GitAsync(string dir, IEnumerable<string> args, CancellationToken ct = default, string? stdin = null, string? logFile = null)
    {
        var all = new List<string> { "-c", "core.quotepath=false" };
        all.AddRange(args);
        return await ProcessRunner.RunAsync(new ProcessSpec
        {
            FileName = "git",
            Arguments = all,
            WorkingDirectory = dir,
            StandardInput = stdin,
            Timeout = TimeSpan.FromMinutes(5),
            LogFile = logFile,
            Environment = new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0", ["LC_ALL"] = "C" },
        }, ct);
    }

    private async Task<string> Must(string dir, params string[] args)
    {
        var r = await GitAsync(dir, args);
        if (r.ExitCode != 0) throw new GitException($"git {string.Join(' ', args)} a échoué : {r.Stderr.Trim()}");
        return r.Stdout;
    }

    public async Task<GitStatus> StatusAsync(string dir)
    {
        if (!Directory.Exists(dir)) return new GitStatus(false, null, null, null, Array.Empty<string>(), "Dossier introuvable.");
        var top = await GitAsync(dir, new[] { "rev-parse", "--show-toplevel" });
        if (top.ExitCode != 0) return new GitStatus(false, null, null, null, Array.Empty<string>(), "Ce dossier n'est pas un dépôt Git.");
        var head = await GitAsync(dir, new[] { "rev-parse", "HEAD" });
        var branch = await GitAsync(dir, new[] { "rev-parse", "--abbrev-ref", "HEAD" });
        var status = await GitAsync(dir, new[] { "status", "--porcelain=v1", "--untracked-files=all" });
        var changes = status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
        var h = head.ExitCode == 0 ? head.Stdout.Trim() : null;
        return new GitStatus(true, branch.ExitCode == 0 ? branch.Stdout.Trim() : null, h, h?[..Math.Min(8, h.Length)], changes,
            h == null ? "Le dépôt n'a encore aucun commit." : null);
    }

    public async Task InitAsync(string dir, string message)
    {
        await Must(dir, "init");
        await CommitAllAsync(dir, message, allowEmpty: true);
    }

    /// <summary>Dossiers générés par Unity, jamais committés même si le projet n'a pas de .gitignore.</summary>
    public static readonly string[] UnityGeneratedDirs = { "Library", "Temp", "Logs", "obj", "Obj", "UserSettings", "Build", "Builds", ".vs" };

    private static IEnumerable<string> ExcludePathspecs() => UnityGeneratedDirs.Select(d => $":(exclude,top){d}");

    /// <summary>Indexe tout (hors dossiers générés par Unity) et committe. Retourne le hash, ou null si rien à committer.</summary>
    public async Task<string?> CommitAllAsync(string dir, string message, bool allowEmpty = false)
    {
        var add = await GitAsync(dir, new[] { "add", "-A", "--", "." }.Concat(ExcludePathspecs()));
        if (add.ExitCode != 0) throw new GitException("git add a échoué : " + add.Stderr.Trim());
        var diff = await GitAsync(dir, new[] { "diff", "--cached", "--quiet" });
        if (diff.ExitCode == 0 && !allowEmpty) return null;
        var args = new List<string>(Identity) { "commit", "-q", "-m", message };
        if (allowEmpty) args.Add("--allow-empty");
        var r = await GitAsync(dir, args);
        if (r.ExitCode != 0) throw new GitException($"Commit impossible : {r.Stderr.Trim()} {r.Stdout.Trim()}");
        return (await Must(dir, "rev-parse", "HEAD")).Trim();
    }

    /// <summary>
    /// Crée une copie de travail isolée (git worktree) sur une branche dédiée, à partir de HEAD.
    /// Si le projet a des modifications locales, elles sont recopiées dans la copie et committées à part :
    /// les agents en ont le contexte, le projet d'origine n'est pas touché, et le diff des agents les exclut.
    /// </summary>
    public async Task<(string Path, string Branch, string? LocalChangesCommit)> CreateIsolatedWorktreeAsync(string projectDir, string worktreePath, string branch, string baseCommit)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(worktreePath)!);
        await Must(projectDir, "worktree", "add", "-b", branch, worktreePath, baseCommit);

        var status = await StatusAsync(projectDir);
        string? localCommit = null;
        if (status.IsDirty)
        {
            var patch = await GitAsync(projectDir, new[] { "diff", "HEAD", "--binary" });
            if (!string.IsNullOrWhiteSpace(patch.Stdout))
            {
                var apply = await GitAsync(worktreePath, new[] { "apply", "--whitespace=nowarn", "-" }, stdin: patch.Stdout);
                if (apply.ExitCode != 0) throw new GitException("Impossible de recopier les modifications locales dans la copie de travail : " + apply.Stderr.Trim());
            }
            var untracked = await GitAsync(projectDir, new[] { "ls-files", "--others", "--exclude-standard", "-z" });
            foreach (var rel in untracked.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (UnityGeneratedDirs.Any(d => rel.StartsWith(d + "/", StringComparison.Ordinal))) continue;
                var src = Path.Combine(projectDir, rel);
                var dst = Path.Combine(worktreePath, rel);
                if (!File.Exists(src)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, overwrite: true);
            }
            localCommit = await CommitAllAsync(worktreePath, "Workshop : modifications locales existantes (contexte, non produites par les agents)");
        }
        return (worktreePath, branch, localCommit);
    }

    public async Task<string?> HeadAsync(string dir)
    {
        var r = await GitAsync(dir, new[] { "rev-parse", "HEAD" });
        return r.ExitCode == 0 ? r.Stdout.Trim() : null;
    }

    /// <summary>Diff entre un commit de base et l'état courant (commits + fichiers non committés, y compris nouveaux fichiers).</summary>
    public async Task<GitDiff> DiffAsync(string dir, string baseCommit)
    {
        // Rend visibles les fichiers non suivis sans les indexer réellement (intent-to-add).
        var untracked = await GitAsync(dir, new[] { "ls-files", "--others", "--exclude-standard", "-z" });
        var newFiles = untracked.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(f => !UnityGeneratedDirs.Any(d => f.StartsWith(d + "/", StringComparison.Ordinal))).ToList();
        if (newFiles.Count > 0) await GitAsync(dir, new[] { "add", "-N", "--" }.Concat(newFiles));

        var names = await GitAsync(dir, new[] { "diff", "--name-status", baseCommit, "--", "." }.Concat(ExcludePathspecs()));
        var files = names.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r').Split('\t'))
            .Where(p => p.Length >= 2)
            .Select(p => new DiffFile(StatusLabel(p[0]), p[^1]))
            .ToList();
        var stat = await GitAsync(dir, new[] { "diff", "--shortstat", baseCommit, "--", "." }.Concat(ExcludePathspecs()));
        var patch = await GitAsync(dir, new[] { "diff", baseCommit, "--", "." }.Concat(ExcludePathspecs()));
        return new GitDiff(files, stat.Stdout.Trim(), patch.Stdout);
    }

    /// <summary>Patch binaire complet base → HEAD de la copie de travail, pour l'intégration.</summary>
    public async Task<string> BinaryPatchAsync(string dir, string baseCommit, string head)
    {
        var r = await GitAsync(dir, new[] { "diff", "--binary", baseCommit, head });
        if (r.ExitCode != 0) throw new GitException("Diff impossible : " + r.Stderr.Trim());
        return r.Stdout;
    }

    /// <summary>Vérifie puis applique un patch dans le projet, sans commit. Rien n'est écrit si la vérification échoue.</summary>
    public async Task<(bool Ok, string Message)> ApplyPatchAsync(string projectDir, string patch, string? logFile)
    {
        if (string.IsNullOrWhiteSpace(patch)) return (true, "Aucune modification à intégrer.");
        var check = await GitAsync(projectDir, new[] { "apply", "--check", "--3way", "--whitespace=nowarn", "-" }, stdin: patch, logFile: logFile);
        if (check.ExitCode != 0)
            return (false, "Le diff ne s'applique pas proprement sur l'état actuel du projet. Rien n'a été modifié. Détail : " + check.Stderr.Trim());
        var apply = await GitAsync(projectDir, new[] { "apply", "--3way", "--whitespace=nowarn", "-" }, stdin: patch, logFile: logFile);
        return apply.ExitCode == 0
            ? (true, "Modifications appliquées dans le projet (non committées : à relire puis committer vous-même).")
            : (false, "Application partielle ou en conflit : " + apply.Stderr.Trim());
    }

    public async Task<bool> CommitExistsAsync(string dir, string commit)
    {
        var r = await GitAsync(dir, new[] { "cat-file", "-e", commit + "^{commit}" });
        return r.ExitCode == 0;
    }

    private static string StatusLabel(string code) => code[0] switch
    {
        'A' => "ajouté",
        'M' => "modifié",
        'D' => "supprimé",
        'R' => "renommé",
        'C' => "copié",
        _ => code,
    };
}

public sealed class GitException(string message) : Exception(message);
