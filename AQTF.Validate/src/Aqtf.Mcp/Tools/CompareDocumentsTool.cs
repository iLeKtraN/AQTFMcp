using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Mcp.Documents;
using Aqtf.Validate.Comparison;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class CompareDocumentsTool(DocumentStore store, CompanionStore companions)
{
    [McpServerTool(Name = "compare_documents", Title = "Compare two versions of a document", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List what a revision dropped from its original: scriptures (whole or some verses), cited sources, §-references, list items and table rows; and scriptures it added. " +
                 "Made for the companion documents (Summary, Unified Mechanism, Condensed, Extrapolations, Lens), which validate cannot check; for the framework itself use validate. " +
                 "Call it after revising one, and tell the author about everything that stays out. Without 'original', the file is compared with its last committed version. " +
                 "Lists and tables are matched by position and count first, so rewording alone is not reported as loss. Reads only; judges and gates nothing.")]
    public CallToolResult CompareDocuments(
        [Description("The revised document: a file name or path in the Studies folder (for example 'derivatives/AQTF - Summary.md'), or any vault selector (such as 'condensed' or 'current').")] string revised,
        [Description("The original document, in the same form. Default: the revised file itself, as committed at 'originalRevision'.")] string? original = null,
        [Description("Git revision to read the original at: 'HEAD' (the default when 'original' is omitted), 'HEAD~1', a tag or a commit id. Studies files only.")] string? originalRevision = null,
        [Description("Maximum entries listed per category, 1-200. Default 50. Totals are always given.")] int show = 50)
    {
        if (string.IsNullOrWhiteSpace(revised)) throw new ToolInputException("'revised' is required.");
        if (show is < 1 or > 200) throw new ToolInputException("'show' must be between 1 and 200.");
        try
        {
            var r = Resolve(revised);
            var o = string.IsNullOrWhiteSpace(original) ? r : Resolve(original);
            var revision = string.IsNullOrWhiteSpace(originalRevision) ? (string.IsNullOrWhiteSpace(original) ? "HEAD" : null) : originalRevision.Trim();
            if (revision is not null && !o.Companion)
                throw new ToolInputException("Only files in the Studies folder have committed versions to compare with; pass 'original' as another document.");
            var oText = revision is null ? store.ReadText(o.Path) : companions.ReadRevision(o.Path, revision);
            var rText = store.ReadText(r.Path);
            var oName = o.Name + (revision is null ? "" : $" at {revision}");
            var same = Aqtf.Validate.TextUtil.NormalizeNewlines(oText) == Aqtf.Validate.TextUtil.NormalizeNewlines(rText);
            var c = DocumentComparison.Compare(oText, rText);
            return ToolResults.Ok(ToText(c, r.Name, oName, same, show), ToJson(c, r.Name, oName, same));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new McpException(ex.Message, ex); }
    }

    /// <summary>Vault selectors win; anything the vault does not have is looked for in the Studies folder.</summary>
    private (string Path, string Name, bool Companion) Resolve(string selector)
    {
        selector = selector.Trim();
        try { var p = store.Resolve(selector); return (p, store.Display(p), false); }
        catch (ToolInputException notInVault)
        {
            if (companions.Find(selector) is { } p) return (p, companions.Display(p), true);
            if (companions.Root is null)
                throw new ToolInputException($"{notInVault.Message} No Studies folder is configured either: set AQTF_STUDIES to compare the companion documents.");
            throw new ToolInputException($"{notInVault.Message} It is not in the Studies folder either.");
        }
    }

    private static string ToText(ComparisonResult c, string revised, string original, bool same, int show)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"compare_documents  {revised}  vs original  {original}");
        if (same) sb.AppendLine("The two texts are identical. If the revision is already committed, compare with an earlier one (originalRevision 'HEAD~1').");
        sb.AppendLine($"Words: {c.OriginalWords:N0} -> {c.RevisedWords:N0}");

        void Section<T>(string title, IReadOnlyList<T> items, Func<T, string> line)
        {
            sb.AppendLine().AppendLine(title);
            foreach (var x in items.Take(show)) sb.AppendLine(line(x) is var l && l[0] == ' ' ? l : "  - " + l);
            if (items.Count > show) sb.AppendLine($"  … {items.Count - show} more (raise 'show')");
        }
        string At(IReadOnlyList<int> lines) => $"  [original line {string.Join(", ", lines.Take(5))}{(lines.Count > 5 ? ", …" : "")}]";

        Section($"Scriptures missing: {c.MissingScriptures.Count} of {c.Scriptures}", c.MissingScriptures, m => m.Reference + (m.Note is null ? "" : $": {m.Note}") + At(m.Lines));
        Section($"Sources missing: {c.MissingSources.Count} of {c.Sources}", c.MissingSources, m => m.Shown + At(m.Lines));
        Section($"§-references missing: {c.MissingSections.Count} of {c.Sections}", c.MissingSections, m => m.Shown + At(m.Lines));
        foreach (var (kind, noun, total) in new[] { (BlockKind.List, "List items", c.ListItems), (BlockKind.Table, "Table rows", c.TableRows) })
        {
            var blocks = c.Structure.Where(b => b.Original.Kind == kind).ToList();
            var lines = new List<string>();
            foreach (var b in blocks.Where(b => b.Lost.Count > 0))
            {
                lines.Add($"{(kind == BlockKind.List ? "list" : "table")} at original line {b.Original.Line}: {b.Original.Items.Count} -> {(b.Revised is null ? "no counterpart (removed, or turned into prose)" : $"{b.Revised.Items.Count} at line {b.Revised.Line}")}");
                lines.AddRange(b.Lost.Select(i => $"      probably gone: {Short(i.Text)}  [original line {i.Line}]"));
            }
            Section($"{noun} missing: {blocks.Sum(b => b.Lost.Count)} of {total}", lines, l => l);
        }
        var reworded = c.Structure.SelectMany(b => b.Reworded.Select(i => $"{Short(i.Text)}  [original line {i.Line}]")
            .Concat(b.HeaderReworded ? [$"table heading row at original line {b.Original.Line}: {Short(b.Original.Header ?? "(none)")}"] : [])).ToList();
        if (reworded.Count > 0) Section("Still in place but heavily reworded, so check the meaning survived:", reworded, l => l);
        if (c.AddedScriptures.Count > 0) Section($"Scriptures added: {c.AddedScriptures.Count}", c.AddedScriptures, m => $"{m.Shown}  [revised line {string.Join(", ", m.Lines.Take(5))}]");

        sb.AppendLine().Append("Not tracked: references without a book name (\"verse 7\"), abbreviated book names, and sources named without a year.");
        return sb.ToString();
    }

    private static string Short(string s) => s.Length > 110 ? s[..110].TrimEnd() + "…" : s;

    private static JsonObject ToJson(ComparisonResult c, string revised, string original, bool same)
    {
        static JsonArray Lines(IEnumerable<int> xs) => new(xs.Select(x => (JsonNode)x).ToArray());
        static JsonArray Citations(IEnumerable<MissingCitation> xs) =>
            new(xs.Select(x => (JsonNode)new JsonObject { ["reference"] = x.Shown, ["lines"] = Lines(x.Lines) }).ToArray());
        static JsonArray Items(IEnumerable<BlockItem> xs) =>
            new(xs.Select(x => (JsonNode)new JsonObject { ["line"] = x.Line, ["text"] = x.Text }).ToArray());
        return new JsonObject
        {
            ["revised"] = revised, ["original"] = original, ["identical"] = same,
            ["words"] = new JsonObject { ["original"] = c.OriginalWords, ["revised"] = c.RevisedWords },
            ["totals"] = new JsonObject
            {
                ["scriptures"] = c.Scriptures, ["sources"] = c.Sources, ["sections"] = c.Sections, ["listItems"] = c.ListItems, ["tableRows"] = c.TableRows,
            },
            ["missingScriptures"] = new JsonArray(c.MissingScriptures.Select(m => (JsonNode)new JsonObject
                { ["reference"] = m.Reference, ["note"] = m.Note, ["lines"] = Lines(m.Lines) }).ToArray()),
            ["missingSources"] = Citations(c.MissingSources),
            ["missingSections"] = Citations(c.MissingSections),
            ["structure"] = new JsonArray(c.Structure.Select(b => (JsonNode)new JsonObject
            {
                ["kind"] = b.Original.Kind.ToString().ToLowerInvariant(), ["line"] = b.Original.Line, ["items"] = b.Original.Items.Count,
                ["revisedLine"] = b.Revised?.Line, ["revisedItems"] = b.Revised?.Items.Count,
                ["lost"] = Items(b.Lost), ["reworded"] = Items(b.Reworded), ["headerReworded"] = b.HeaderReworded,
            }).ToArray()),
            ["addedScriptures"] = Citations(c.AddedScriptures),
        };
    }
}
