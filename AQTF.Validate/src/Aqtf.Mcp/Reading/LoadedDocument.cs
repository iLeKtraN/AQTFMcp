using Aqtf.Mcp.Documents;
using Aqtf.Validate;

namespace Aqtf.Mcp.Reading;

/// <summary>One vault document read into memory with its outline; folded text and index analysis are built on first use.</summary>
public sealed class LoadedDocument
{
    private readonly Lazy<string[]> _folded;
    private readonly Lazy<Analysis?> _analysis;

    public DocInfo? Info { get; }
    public string FullPath { get; }
    public string Name { get; }
    public string Text { get; }
    public string[] Lines { get; }
    public SectionIndex Sections { get; }

    public LoadedDocument(DocInfo? info, string fullPath, string displayName, string text)
    {
        Info = info;
        FullPath = fullPath;
        Name = displayName;
        Text = text;
        Lines = TextUtil.NormalizeNewlines(text).Split('\n');
        Sections = SectionIndex.Build(Lines, changelogEntries: info?.Kind == DocKind.Changelog);
        _folded = new Lazy<string[]>(() => Lines.Select(TextUtil.Fold).ToArray(), LazyThreadSafetyMode.ExecutionAndPublication);
        _analysis = new Lazy<Analysis?>(TryAnalyse, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Accent- and case-folded lines, index-aligned with <see cref="Lines"/>.</summary>
    public string[] Folded => _folded.Value;

    /// <summary>The engine's analysis (indexes, bibliography) when the document has the framework's §1/§21 structure; otherwise null.</summary>
    public Analysis? Analysis => _analysis.Value;

    private Analysis? TryAnalyse()
    {
        try { return new Analysis(Text); }
        catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException) { return null; }
    }
}
