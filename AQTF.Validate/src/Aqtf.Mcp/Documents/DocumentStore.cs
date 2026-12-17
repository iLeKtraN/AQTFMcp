using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Aqtf.Mcp.Reading;
using Aqtf.Mcp.Staging;

namespace Aqtf.Mcp.Documents;

public enum DocKind { Framework, Changelog, Guidelines, Summary, Unified, Condensed, Specification, Status }

public sealed record DocInfo(DocKind Kind, string FileName, string FullPath, string? Version, long Bytes, DateTime ModifiedUtc, bool IsCurrent);

/// <summary>
/// The vault: a single root directory holding the QTF documents. Everything the server reads goes through
/// <see cref="Resolve"/>, which confines paths to the root and to .md files.
/// </summary>
public sealed class DocumentStore
{
    private static readonly Regex VersionedFramework =
        new(@"Framework[ _\-]*v(\d+)[._](\d+)\.md$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex VersionSelector = new(@"^v?(\d+)[._](\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NameVersion = new(@"(?<![\p{L}\p{N}])v(\d+(?:\.\d+)*)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, (DocKind Kind, bool Condensed)> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["changelog"] = (DocKind.Changelog, false),
        ["condensed-changelog"] = (DocKind.Changelog, true),
        ["guidelines"] = (DocKind.Guidelines, false),
        ["condensed-guidelines"] = (DocKind.Guidelines, true),
        ["summary"] = (DocKind.Summary, false),
        ["unified"] = (DocKind.Unified, false),
        ["condensed"] = (DocKind.Condensed, true),
        ["specification"] = (DocKind.Specification, false),
        ["spec"] = (DocKind.Specification, false),
        ["status"] = (DocKind.Status, false),
    };

    /// <summary>Selectors for the open stage's files (see the staging tools).</summary>
    private static readonly Dictionary<string, string> StageSelectors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stage"] = "framework.md",
        ["stage-changelog"] = "changelog.md",
        ["stage-base"] = Path.Combine("base", "framework.md"),
        ["stage-base-changelog"] = Path.Combine("base", "changelog.md"),
    };

    private readonly ConcurrentDictionary<string, (long Length, long Ticks, LoadedDocument Doc)> _cache = new(StringComparer.Ordinal);

    public string Root { get; }

    public DocumentStore(string root)
    {
        var full = Path.GetFullPath(root);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"Vault root does not exist: {full}");
        Root = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public IReadOnlyList<DocInfo> List()
    {
        var found = new List<(DocKind Kind, FileInfo File, string? Ver, (int Major, int Minor)? FrameworkVer)>();
        foreach (var path in Directory.EnumerateFiles(Root, "*.md", SearchOption.TopDirectoryOnly))
        {
            var fi = new FileInfo(path);
            var name = fi.Name;
            var vm = VersionedFramework.Match(name);
            var nv = NameVersion.Match(name);
            string? lit = nv.Success ? nv.Groups[1].Value : null;
            if (name.Contains("changelog", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Changelog, fi, lit, null));
            else if (vm.Success) found.Add((DocKind.Framework, fi, null, (int.Parse(vm.Groups[1].Value), int.Parse(vm.Groups[2].Value))));
            else if (name.Contains("guidelines", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Guidelines, fi, lit, null));
            else if (name.Contains("unified", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Unified, fi, lit, null));
            else if (name.Contains("summary", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Summary, fi, lit, null));
            else if (name.Contains("condensed", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Condensed, fi, lit, null));
            else if (name.Contains("specification", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Specification, fi, lit, null));
            else if (name.Contains("status", StringComparison.OrdinalIgnoreCase)) found.Add((DocKind.Status, fi, lit, null));
        }
        var current = found.Where(f => f.Kind == DocKind.Framework).OrderByDescending(f => f.FrameworkVer).FirstOrDefault().File?.FullName;
        return found
            .OrderBy(f => f.Kind).ThenByDescending(f => f.FrameworkVer).ThenBy(f => f.File.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new DocInfo(f.Kind, f.File.Name, f.File.FullName,
                f.FrameworkVer is { } v ? $"{v.Major}.{v.Minor:D2}" : f.Ver, f.File.Length, f.File.LastWriteTimeUtc,
                f.File.FullName == current))
            .ToList();
    }

    /// <summary>
    /// "current" (or empty) = highest-versioned framework; "2.07" / "v2_07" = that framework version;
    /// a kind alias (changelog, condensed-changelog, guidelines, condensed-guidelines, summary, unified, condensed,
    /// specification, status) = the most recently modified document of that kind; anything else = a .md file name or path inside the vault.
    /// </summary>
    public string Resolve(string? selector)
    {
        selector = selector?.Trim();
        if (string.IsNullOrEmpty(selector) || selector.Equals("current", StringComparison.OrdinalIgnoreCase))
            return List().FirstOrDefault(d => d.IsCurrent)?.FullPath
                   ?? throw new ToolInputException("No versioned framework document was found in the vault.");

        if (StageSelectors.TryGetValue(selector, out var stageFile))
        {
            var dir = StagePaths.FindOpenDir(Root) ?? throw new ToolInputException("No stage is open.");
            var path = Path.Combine(dir, stageFile);
            return File.Exists(path) ? path : throw new ToolInputException($"The open stage has no {stageFile}.");
        }

        if (Aliases.TryGetValue(selector, out var alias))
            return List()
                       .Where(d => d.Kind == alias.Kind && d.FileName.Contains("condensed", StringComparison.OrdinalIgnoreCase) == alias.Condensed)
                       .OrderByDescending(d => d.ModifiedUtc).FirstOrDefault()?.FullPath
                   ?? throw new ToolInputException($"No '{selector}' document in the vault. Call list_documents to see what is available.");

        var vm = VersionSelector.Match(selector);
        if (vm.Success)
        {
            var want = $"{int.Parse(vm.Groups[1].Value)}.{int.Parse(vm.Groups[2].Value):D2}";
            return List().FirstOrDefault(d => d.Kind == DocKind.Framework && d.Version == want)?.FullPath
                   ?? throw new ToolInputException($"No framework version {want} in the vault.");
        }

        string full;
        try { full = Path.GetFullPath(Path.Combine(Root, selector)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new ToolInputException($"Invalid path: {selector}"); }

        if (!IsInside(full)) throw new ToolInputException("Path is outside the vault.");
        if (!string.Equals(Path.GetExtension(full), ".md", StringComparison.OrdinalIgnoreCase))
            throw new ToolInputException("Only .md files can be read.");
        if (!File.Exists(full)) throw new ToolInputException($"File not found in the vault: {selector}");
        if (new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true) is { } target && !IsInside(target.FullName))
            throw new ToolInputException("Path is outside the vault.");
        return full;
    }

    public string ReadText(string fullPath) => File.ReadAllText(fullPath, new UTF8Encoding(false));

    public string Display(string fullPath) => Path.GetRelativePath(Root, fullPath);

    /// <summary>Loads (and caches until the file changes) the document a selector resolves to.</summary>
    public LoadedDocument Open(string? selector) => Load(Resolve(selector));

    /// <summary>Every classified vault document.</summary>
    public IReadOnlyList<LoadedDocument> OpenAll() => List().Select(d => Load(d.FullPath)).ToList();

    private LoadedDocument Load(string fullPath)
    {
        var fi = new FileInfo(fullPath);
        var key = fi.FullName;
        if (_cache.TryGetValue(key, out var hit) && hit.Length == fi.Length && hit.Ticks == fi.LastWriteTimeUtc.Ticks) return hit.Doc;
        var info = List().FirstOrDefault(d => d.FullPath == key) ?? StageInfoFor(fi);
        var doc = new LoadedDocument(info, key, Display(key), ReadText(key));
        _cache[key] = (fi.Length, fi.LastWriteTimeUtc.Ticks, doc);
        return doc;
    }

    /// <summary>Documents inside .aqtf/stages are not listed, but are classified by file name so the read tools treat them like the real thing.</summary>
    private DocInfo? StageInfoFor(FileInfo fi)
    {
        if (!fi.FullName.Contains(Path.DirectorySeparatorChar + StagePaths.FolderName + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        DocKind? kind = fi.Name == "framework.md" ? DocKind.Framework : fi.Name == "changelog.md" ? DocKind.Changelog : null;
        return kind is null ? null : new DocInfo(kind.Value, fi.Name, fi.FullName, null, fi.Length, fi.LastWriteTimeUtc, false);
    }

    private bool IsInside(string full)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(Root + Path.DirectorySeparatorChar, cmp);
    }
}
