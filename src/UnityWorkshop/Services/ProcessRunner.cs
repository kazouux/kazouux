using System.Diagnostics;
using System.Text;

namespace UnityWorkshop.Services;

public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr, bool TimedOut, bool Cancelled)
{
    public bool Ok => ExitCode == 0 && !TimedOut && !Cancelled;
}

public sealed class ProcessSpec
{
    public required string FileName { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
    public string? WorkingDirectory { get; init; }
    public string? StandardInput { get; init; }
    /// <summary>Variables à définir (valeur non nulle) ou à supprimer (valeur nulle).</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();
    /// <summary>Préfixes de variables héritées à supprimer intégralement (ex. « ANTHROPIC_ »).</summary>
    public IReadOnlyList<string> RemoveEnvironmentPrefixes { get; init; } = Array.Empty<string>();
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Journal complet (commande, sorties, code de sortie). Les variables d'environnement n'y sont jamais écrites.</summary>
    public string? LogFile { get; init; }
}

/// <summary>Lance des processus sans shell (arguments passés un par un : chemins avec espaces gérés).</summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
    {
        var (file, args, raw) = ExecutableResolver.Prepare(spec.FileName, spec.Arguments);
        var psi = new ProcessStartInfo
        {
            FileName = file,
            WorkingDirectory = spec.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = spec.StandardInput != null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            // UTF-8 sans BOM : sinon Windows utilise la page de code de la console et abîme
            // les accents des patchs (git apply) et des consignes envoyées à Claude Code.
            StandardInputEncoding = spec.StandardInput != null ? new UTF8Encoding(false) : null,
        };
        if (raw != null) psi.Arguments = raw;
        else foreach (var a in args) psi.ArgumentList.Add(a);

        foreach (var key in psi.Environment.Keys.ToList())
            if (spec.RemoveEnvironmentPrefixes.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                psi.Environment.Remove(key);
        foreach (var (key, value) in spec.Environment)
        {
            if (value == null) psi.Environment.Remove(key);
            else psi.Environment[key] = value;
        }

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

        var started = DateTimeOffset.Now;
        try
        {
            proc.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            var msg = $"Impossible de lancer « {spec.FileName} » : {ex.Message}";
            WriteLog(spec, started, -1, "", msg, false, false);
            return new ProcessResult(-1, "", msg, false, false);
        }
        // Lecture brute, octet pour octet : une lecture ligne à ligne remplacerait les fins de ligne
        // par celles de la plateforme (\r\n sous Windows) et abîmerait les patchs produits par git diff.
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        if (spec.StandardInput != null)
        {
            await proc.StandardInput.WriteAsync(spec.StandardInput);
            proc.StandardInput.Close();
        }

        using var timeoutCts = new CancellationTokenSource(spec.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        bool timedOut = false, cancelled = false;
        try
        {
            await proc.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
            cancelled = ct.IsCancellationRequested;
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15)); } catch (TimeoutException) { }
        }
        var code = proc.HasExited ? proc.ExitCode : -1;
        // Un processus petit-enfant peut garder les tubes ouverts : on n'attend pas indéfiniment.
        var o = await ReadOrEmptyAsync(stdoutTask);
        var e2 = await ReadOrEmptyAsync(stderrTask);
        WriteLog(spec, started, code, o, e2, timedOut, cancelled);
        return new ProcessResult(code, o, e2, timedOut, cancelled);
    }

    private static async Task<string> ReadOrEmptyAsync(Task<string> read)
    {
        try { return await read.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { return ""; }
        catch (IOException) { return ""; }
    }

    private static void WriteLog(ProcessSpec spec, DateTimeOffset started, int code, string stdout, string stderr, bool timedOut, bool cancelled)
    {
        if (spec.LogFile == null) return;
        var sb = new StringBuilder();
        sb.AppendLine($"# Début      : {started:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"# Fin        : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"# Commande   : {spec.FileName} {string.Join(' ', spec.Arguments.Select(Quote))}");
        sb.AppendLine($"# Dossier    : {spec.WorkingDirectory}");
        sb.AppendLine($"# Code       : {code}{(timedOut ? " (délai dépassé)" : "")}{(cancelled ? " (arrêt demandé)" : "")}");
        sb.AppendLine("# --- stdout ---");
        sb.AppendLine(stdout);
        sb.AppendLine("# --- stderr ---");
        sb.AppendLine(stderr);
        Directory.CreateDirectory(Path.GetDirectoryName(spec.LogFile)!);
        File.AppendAllText(spec.LogFile, sb.ToString());
    }

    private static string Quote(string a) => a.Contains(' ') || a.Contains('"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;
}

/// <summary>
/// Résout un exécutable via le PATH (avec PATHEXT sous Windows). Les scripts .cmd/.bat
/// (ex. le shim npm de Claude Code) sont lancés via cmd.exe avec des arguments sans espaces.
/// </summary>
public static class ExecutableResolver
{
    public static string? Resolve(string fileName)
    {
        if (Path.IsPathRooted(fileName) || fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains('/'))
            return File.Exists(fileName) ? Path.GetFullPath(fileName) : null;
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var exts = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { "" };
        foreach (var dir in paths)
        {
            foreach (var ext in exts)
            {
                var candidate = Path.Combine(dir.Trim('"'), fileName + (Path.HasExtension(fileName) ? "" : ext.ToLowerInvariant()));
                if (File.Exists(candidate)) return candidate;
            }
            if (OperatingSystem.IsWindows() && Path.HasExtension(fileName))
            {
                var candidate = Path.Combine(dir.Trim('"'), fileName);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>Retourne (fichier, arguments, ligne brute éventuelle pour cmd.exe).</summary>
    public static (string File, IReadOnlyList<string> Args, string? Raw) Prepare(string fileName, IReadOnlyList<string> args)
    {
        var resolved = Resolve(fileName) ?? fileName;
        var ext = Path.GetExtension(resolved).ToLowerInvariant();
        if (OperatingSystem.IsWindows() && ext is ".cmd" or ".bat")
        {
            if (args.Any(a => a.Any(c => char.IsWhiteSpace(c) || c is '"' or '&' or '|' or '<' or '>' or '^' or '%')))
                throw new InvalidOperationException("Argument non sûr pour un script .cmd : utilisez l'installation native de Claude Code (claude.exe).");
            var raw = "/d /s /c \"\"" + resolved + "\" " + string.Join(' ', args) + "\"";
            return ("cmd.exe", Array.Empty<string>(), raw);
        }
        return (resolved, args, null);
    }
}
