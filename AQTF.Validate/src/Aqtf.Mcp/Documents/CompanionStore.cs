using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Aqtf.Mcp.Documents;

/// <summary>
/// Read-only access to the .md files of the Studies repository (AQTF_STUDIES), where the companion documents live, and to
/// their committed versions. Paths are confined to that folder. Nothing here writes, and git is only asked for file contents.
/// </summary>
public sealed class CompanionStore
{
    private static readonly Regex RevisionRe = new(@"^[A-Za-z0-9][A-Za-z0-9._/~^\-]{0,99}$", RegexOptions.CultureInvariant);
    private static readonly string[] SkippedFolders = [".git", ".obsidian", "Archive"];

    /// <summary>Null when no Studies folder is configured; compare_documents then reads the vault only.</summary>
    public string? Root { get; }

    public CompanionStore(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return;
        var full = Path.GetFullPath(root);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"AQTF_STUDIES folder does not exist: {full}");
        Root = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>A path relative to the folder, or a bare file name that occurs once (the Archive folder needs its path). Null when nothing matches.</summary>
    public string? Find(string selector)
    {
        if (Root is null) return null;
        string full;
        try { full = Path.GetFullPath(Path.Combine(Root, selector)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { throw new ToolInputException($"Invalid path: {selector}"); }
        if (IsInside(full) && File.Exists(full)) return Checked(full);
        if (selector.AsSpan().ContainsAny('/', '\\')) return null;

        var hits = Files(Root).Where(f => string.Equals(Path.GetFileName(f), selector, StringComparison.OrdinalIgnoreCase)).Take(6).ToList();
        if (hits.Count > 1) throw new ToolInputException($"'{selector}' matches several files; give the path: {string.Join("; ", hits.Select(Display))}");
        return hits.Count == 1 ? Checked(hits[0]) : null;
    }

    public string Display(string full) => Path.GetRelativePath(Root!, full).Replace('\\', '/');

    /// <summary>The file's text at a git revision.</summary>
    public string ReadRevision(string full, string revision)
    {
        if (!RevisionRe.IsMatch(revision) || revision.Contains("..")) throw new ToolInputException($"'{revision}' is not a revision such as HEAD, HEAD~1, a tag or a commit id.");
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root!, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,      // stdin and stdout carry the MCP protocol
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in new[] { "cat-file", "blob", $"{revision}:./{Display(full)}" }) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi) ?? throw new ToolInputException("git could not be started.");
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { p.Kill(true); throw new ToolInputException("git did not answer within 15 seconds."); }
            if (p.ExitCode != 0) throw new ToolInputException($"No committed version of {Display(full)} at {revision}: {error.Result.Trim()}");
            return output.Result.TrimStart('\uFEFF');
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new ToolInputException($"git could not be started ({ex.Message}); pass 'original' instead."); }
    }

    private string Checked(string full)
    {
        if (!string.Equals(Path.GetExtension(full), ".md", StringComparison.OrdinalIgnoreCase)) throw new ToolInputException("Only .md files can be read.");
        if (new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true) is { } target && !IsInside(target.FullName))
            throw new ToolInputException("Path is outside the Studies folder.");
        return full;
    }

    private static IEnumerable<string> Files(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*.md")) yield return f;
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (!SkippedFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                foreach (var f in Files(d)) yield return f;
    }

    private bool IsInside(string full) =>
        full.StartsWith(Root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
