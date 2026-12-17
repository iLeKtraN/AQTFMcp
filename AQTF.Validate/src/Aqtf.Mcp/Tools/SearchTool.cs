using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Reading;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class SearchTool(DocumentStore store)
{
    [McpServerTool(Name = "search", Title = "Search the documents", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Exact-text search with section attribution: every hit names the line and the section it is in, and the result summarises hits per top-level section. " +
                 "Matching is accent- and case-insensitive ('sumer' finds 'Sümer'). Modes: 'phrase' (default; the exact phrase), " +
                 "'all_words' (every word on the same line, any order), 'regex' (a regular expression on the raw text). " +
                 "Not a similarity search: it finds the words you give it, so try the author's name, the verse, or the distinctive term.")]
    public CallToolResult Search(
        [Description("The text to find.")] string query,
        [Description("Which document: 'current' (default), a framework version such as '2.07', a kind (changelog, condensed, guidelines, summary, unified, status, ...), a file name, or 'all' to search every document in the vault.")] string document = "current",
        [Description("'phrase' (default), 'all_words' or 'regex'.")] string mode = "phrase",
        [Description("Restrict the search to one section and its subsections (for example '7.5' or '§7.5'). Not combinable with document='all'.")] string? section = null,
        [Description("Maximum hits listed, 1-200. Default 20 (shared across documents when document='all'). The total count is always reported.")] int maxResults = 20,
        [Description("Match whole words only, so 'sumer' does not match 'Sumerian'. Applies to 'phrase' and 'all_words'. Default false.")] bool wholeWord = false)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolInputException("'query' is required.");
        if (maxResults is < 1 or > 200) throw new ToolInputException("'maxResults' must be between 1 and 200.");
        var m = TextSearch.ParseMode(mode);

        var all = document.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
        if (all && !string.IsNullOrWhiteSpace(section)) throw new ToolInputException("'section' cannot be combined with document='all'.");
        var docs = all ? store.OpenAll() : new[] { store.Open(document) };

        (int Lo, int Hi) Range(LoadedDocument d)
        {
            if (string.IsNullOrWhiteSpace(section)) return (0, d.Lines.Length);
            var node = d.Sections.Resolve(section);
            return (node.Line, node.SubtreeEnd);
        }

        // With several documents, share the listing fairly instead of letting the first one use it all.
        var perDocCap = maxResults;
        if (docs.Count > 1)
        {
            var withHits = docs.Count(d => TextSearch.Run(d, query, m, 0, d.Lines.Length, 0, wholeWord).TotalHits > 0);
            perDocCap = Math.Max(3, maxResults / Math.Max(1, withHits));
        }

        var sb = new StringBuilder();
        var perDoc = new JsonArray();
        var grand = 0;
        foreach (var d in docs)
        {
            var (lo, hi) = Range(d);
            var r = TextSearch.Run(d, query, m, lo, hi, perDocCap, wholeWord);
            grand += r.TotalHits;
            if (all && r.TotalHits == 0) continue;

            sb.AppendLine($"{d.Name}: {r.TotalHits} hit{(r.TotalHits == 1 ? "" : "s")}" +
                          (r.TotalHits > 0 ? $" in {r.PerSection.Count}{(r.PerSection.Count == 15 ? "+" : "")} top-level section(s): " +
                              string.Join(", ", r.PerSection.Take(8).Select(kv => $"{kv.Key} ×{kv.Value}")) : ""));
            foreach (var h in r.Hits) sb.AppendLine($"  {h.Section} · line {h.Line}: {h.Snippet}");
            if (r.TotalHits > r.Hits.Count) sb.AppendLine($"  … {r.TotalHits - r.Hits.Count} more not listed");

            perDoc.Add(new JsonObject
            {
                ["document"] = d.Name,
                ["totalHits"] = r.TotalHits,
                ["perSection"] = new JsonArray(r.PerSection.Select(kv => (JsonNode)new JsonObject { ["section"] = kv.Key, ["hits"] = kv.Value }).ToArray()),
                ["hits"] = new JsonArray(r.Hits.Select(h => (JsonNode)new JsonObject
                    { ["line"] = h.Line, ["section"] = h.Section, ["topSection"] = h.TopSection, ["snippet"] = h.Snippet }).ToArray()),
            });
        }
        if (grand == 0) sb.Clear().Append($"No matches for '{query}' ({m.ToString().ToLowerInvariant()}) in {(all ? "the vault" : docs[0].Name)}.");
        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject { ["query"] = query, ["mode"] = m.ToString(), ["totalHits"] = grand, ["documents"] = perDoc });
    }
}
