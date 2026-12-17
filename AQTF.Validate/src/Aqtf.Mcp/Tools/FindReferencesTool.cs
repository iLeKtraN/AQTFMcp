using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Reading;
using Aqtf.Validate;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class FindReferencesTool(DocumentStore store)
{
    private static readonly Regex SectionQueryRe = new(@"^\s*(?:§\s*|section\s+)?\d+(?:\.\d+)*\.?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [McpServerTool(Name = "find_references", Title = "Find where something is cited", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find everywhere a scripture passage, a cited source, or a section is referenced, with line and section for each. " +
                 "scripture: 'Genesis 6:1-4' → every overlapping citation in the text (marked exact / narrower / broader / overlaps) plus the §21.1 and §21.4 index entries that cover it. " +
                 "source: 'Sümer 2025' → the §21.2 bibliography entry (with the sections it claims to support, and whether each really cites it) plus every body citation. " +
                 "section: '§8.10' → every cross-reference to that section (and, optionally, its subsections), which is the check to make before removing or compressing it. " +
                 "The kind is detected from the query; pass 'kind' to override.")]
    public CallToolResult FindReferences(
        [Description("A scripture reference ('John 3:16', 'Genesis 6'), an author and optional year ('Zhu 2025'), or a section ('§8.10').")] string query,
        [Description("'scripture', 'source' or 'section'. Default: detected from the query.")] string? kind = null,
        [Description("Which document: 'current' (default), a framework version, a kind such as changelog, or a file name.")] string document = "current",
        [Description("For kind=section: also count references to its subsections (for '§8', references to '§8.10'). Default true.")] bool includeSubsections = true,
        [Description("Maximum occurrences listed, 1-200. Default 40. Totals are always reported.")] int maxResults = 40)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolInputException("'query' is required.");
        if (maxResults is < 1 or > 200) throw new ToolInputException("'maxResults' must be between 1 and 200.");
        var doc = store.Open(document);

        var scripture = Scripture.ParseQuery(query);
        var k = (kind?.Trim().ToLowerInvariant()) switch
        {
            null or "" => SectionQueryRe.IsMatch(query) || query.TrimStart().StartsWith('§') ? "section" : scripture.Count > 0 ? "scripture" : "source",
            "scripture" or "section" or "source" => kind!.Trim().ToLowerInvariant(),
            _ => throw new ToolInputException("'kind' must be 'scripture', 'source' or 'section'."),
        };

        return k switch
        {
            "scripture" => Scripture_(doc, query, scripture, maxResults),
            "section" => Section_(doc, query, includeSubsections, maxResults),
            _ => Source_(doc, query, maxResults),
        };
    }

    private static string PerSection(IReadOnlyList<KeyValuePair<string, int>> per) =>
        string.Join(", ", per.Take(10).Select(kv => $"{kv.Key} ×{kv.Value}"));

    private static JsonArray PerSectionJson(IReadOnlyList<KeyValuePair<string, int>> per) =>
        new(per.Select(kv => (JsonNode)new JsonObject { ["section"] = kv.Key, ["count"] = kv.Value }).ToArray());

    private static CallToolResult Scripture_(LoadedDocument doc, string query, List<Ref> refs, int max)
    {
        if (refs.Count == 0) throw new ToolInputException($"'{query}' is not a scripture reference I can read. Use a form like 'Genesis 6:1-4' or 'John 3'.");
        var r = ReferenceFinder.FindScripture(doc, refs, max);
        var sb = new StringBuilder();
        sb.AppendLine($"{string.Join(", ", r.Query)} in {doc.Name}: {r.TotalBodyHits} citation{(r.TotalBodyHits == 1 ? "" : "s")}" +
                      (r.PerSection.Count > 0 ? $" — {PerSection(r.PerSection)}" : ""));
        foreach (var h in r.Hits) sb.AppendLine($"  {h.Section} · line {h.Line} · {h.Reference} ({h.Relation}){(h.InBody ? "" : " [outside the numbered body]")}");
        if (r.TotalBodyHits > r.Hits.Count) sb.AppendLine($"  … {r.TotalBodyHits - r.Hits.Count} more not listed");
        if (r.HasIndexes)
        {
            sb.AppendLine(r.IndexHits.Count == 0 ? "Index: not covered by any §21.1 group or §21.4 line." : "Index entries:");
            foreach (var i in r.IndexHits) sb.AppendLine($"  {i.Index} · {i.Where} · {i.Reference} ({i.Relation})");
        }
        else sb.AppendLine("(This document has no §21.1/§21.4 indexes.)");

        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject
        {
            ["kind"] = "scripture", ["document"] = doc.Name, ["query"] = new JsonArray(r.Query.Select(q => (JsonNode)q).ToArray()),
            ["totalCitations"] = r.TotalBodyHits, ["perSection"] = PerSectionJson(r.PerSection),
            ["citations"] = new JsonArray(r.Hits.Select(h => (JsonNode)new JsonObject
            {
                ["line"] = h.Line, ["section"] = h.Section, ["reference"] = h.Reference, ["relation"] = h.Relation,
                ["inNumberedBody"] = h.InBody, ["snippet"] = h.Snippet,
            }).ToArray()),
            ["indexEntries"] = new JsonArray(r.IndexHits.Select(i => (JsonNode)new JsonObject
                { ["index"] = i.Index, ["where"] = i.Where, ["reference"] = i.Reference, ["relation"] = i.Relation }).ToArray()),
        });
    }

    private static CallToolResult Source_(LoadedDocument doc, string query, int max)
    {
        var r = ReferenceFinder.FindSource(doc, query, max);
        var sb = new StringBuilder();
        sb.AppendLine($"{r.Surnames}{(r.Year is null ? "" : " " + r.Year)} in {doc.Name}: {r.Entries.Count} bibliography entr{(r.Entries.Count == 1 ? "y" : "ies")}, " +
                      $"{r.TotalCitations} citation line{(r.TotalCitations == 1 ? "" : "s")}" +
                      (r.PerSection.Count > 0 ? $" — {PerSection(r.PerSection)}" : ""));
        if (!r.HasBibliography) sb.AppendLine("(This document has no §21.2 bibliography.)");
        foreach (var e in r.Entries)
        {
            sb.AppendLine($"  §21.2 line {e.Line}: {e.Text}");
            if (e.Declared.Count > 0)
                sb.AppendLine("    declared sections: " + string.Join(", ", e.Declared.Select(s =>
                    $"§{s.Section}{(s.Cited is null ? "" : s.Cited == true ? " (cites it)" : " (does NOT cite it)")}")));
        }
        foreach (var h in r.Hits) sb.AppendLine($"  {h.Section} · line {h.Line}: {h.Snippet}");
        if (r.TotalCitations > r.Hits.Count) sb.AppendLine($"  … {r.TotalCitations - r.Hits.Count} more not listed");
        if (r.Entries.Count == 0 && r.TotalCitations == 0) sb.AppendLine("Nothing found. If this is not an author, use the search tool for the phrase.");

        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject
        {
            ["kind"] = "source", ["document"] = doc.Name, ["surnames"] = r.Surnames, ["year"] = r.Year,
            ["totalCitations"] = r.TotalCitations, ["perSection"] = PerSectionJson(r.PerSection),
            ["bibliographyEntries"] = new JsonArray(r.Entries.Select(e => (JsonNode)new JsonObject
            {
                ["line"] = e.Line, ["text"] = e.Text,
                ["declaredSections"] = new JsonArray(e.Declared.Select(s => (JsonNode)new JsonObject { ["section"] = s.Section, ["cited"] = s.Cited }).ToArray()),
            }).ToArray()),
            ["citations"] = new JsonArray(r.Hits.Select(h => (JsonNode)new JsonObject
                { ["line"] = h.Line, ["section"] = h.Section, ["snippet"] = h.Snippet }).ToArray()),
        });
    }

    private static CallToolResult Section_(LoadedDocument doc, string query, bool includeSubsections, int max)
    {
        var target = doc.Sections.Resolve(query);
        var r = ReferenceFinder.FindSectionReferences(doc, target, includeSubsections, max);
        var sb = new StringBuilder();
        sb.AppendLine($"{target.Label} in {doc.Name}: {r.External} reference{(r.External == 1 ? "" : "s")} from outside the section" +
                      (r.Total > r.External ? $", {r.Total - r.External} from inside it" : "") +
                      (r.PerSection.Count > 0 ? $" — {PerSection(r.PerSection)}" : ""));
        foreach (var h in r.Hits) sb.AppendLine($"  {h.Section} · line {h.Line} · {h.Kind}{(h.Internal ? " · inside the section" : "")}: {h.Snippet}");
        if (r.Total > r.Hits.Count) sb.AppendLine($"  … {r.Total - r.Hits.Count} more not listed");
        if (r.Total == 0) sb.AppendLine("No cross-references found.");

        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject
        {
            ["kind"] = "section", ["document"] = doc.Name,
            ["section"] = new JsonObject { ["num"] = target.Num, ["title"] = target.Title, ["startLine"] = target.Line + 1, ["endLine"] = target.SubtreeEnd },
            ["externalReferences"] = r.External, ["internalReferences"] = r.Total - r.External, ["perSection"] = PerSectionJson(r.PerSection),
            ["references"] = new JsonArray(r.Hits.Select(h => (JsonNode)new JsonObject
                { ["line"] = h.Line, ["section"] = h.Section, ["kind"] = h.Kind, ["internal"] = h.Internal, ["snippet"] = h.Snippet }).ToArray()),
        });
    }
}
