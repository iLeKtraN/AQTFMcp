using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Reading;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class GetSectionTool(DocumentStore store)
{
    private const string DocParam =
        "Which document: 'current' (default; the highest-versioned framework), a framework version such as '2.07', " +
        "a kind (changelog, condensed, condensed-changelog, guidelines, condensed-guidelines, summary, unified, specification, status), or a file name.";

    [McpServerTool(Name = "get_section", Title = "Read a document section", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Read one section of a vault document by number ('8.10' or '§8.10'), by title text, or, for a changelog, by version ('2.07'). " +
                 "Omit 'section' to get an outline with line ranges and sizes, which is the cheap way to see what a document contains before reading any of it. " +
                 "Long sections are paged: the result says which 'offset' continues it.")]
    public CallToolResult GetSection(
        [Description("Section number, '§'-prefixed number, title text, or changelog version. Omit for the outline.")] string? section = null,
        [Description(DocParam)] string document = "current",
        [Description("Include the section's subsections. Default true.")] bool includeSubsections = true,
        [Description("Outline depth when 'section' is omitted: 1 = top-level only, 2 = plus subsections (default), 3 = plus sub-subsections.")] int depth = 2,
        [Description("Skip this many lines of the section before returning text, to continue a truncated read. Default 0.")] int offset = 0,
        [Description("Maximum characters of section text to return, 1000-100000. Default 20000.")] int maxChars = 20000,
        [Description("Prefix each returned line with its line number. Default false.")] bool lineNumbers = false)
    {
        if (depth is < 1 or > 4) throw new ToolInputException("'depth' must be between 1 and 4.");
        if (offset < 0) throw new ToolInputException("'offset' cannot be negative.");
        if (maxChars is < 1000 or > 100000) throw new ToolInputException("'maxChars' must be between 1000 and 100000.");

        var doc = store.Open(document);
        return string.IsNullOrWhiteSpace(section) ? Outline(doc, depth) : Read(doc, section, includeSubsections, offset, maxChars, lineNumbers);
    }

    private static CallToolResult Outline(LoadedDocument doc, int depth)
    {
        var nodes = doc.Sections.Nodes;
        var minLevel = nodes.Count > 0 ? nodes.Min(n => n.Level) : 1;
        // The document title (a single level-1 heading above everything) is not a section; start below it when it stands alone.
        var top = nodes.Count(n => n.Level == minLevel) == 1 && nodes.Count > 1 ? minLevel + 1 : minLevel;
        var shown = nodes.Where(n => n.Level >= top && n.Level < top + depth).ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"{doc.Name}: {doc.Lines.Length:N0} lines, {nodes.Count} headings{(doc.Info?.Kind == DocKind.Changelog ? " (version entries)" : "")}");
        var arr = new JsonArray();
        foreach (var n in shown)
        {
            var chars = 0;
            for (var i = n.Line; i < n.SubtreeEnd; i++) chars += doc.Lines[i].Length + 1;
            sb.AppendLine($"{new string(' ', 2 * Math.Max(0, n.Level - top))}{n.Label}  [lines {n.Line + 1}-{n.SubtreeEnd}, {chars / 1000.0:0.0}k chars]");
            arr.Add(new JsonObject
            {
                ["num"] = n.Num, ["title"] = n.Title, ["level"] = n.Level,
                ["startLine"] = n.Line + 1, ["endLine"] = n.SubtreeEnd, ["chars"] = chars,
            });
        }
        var deeper = nodes.Count(n => n.Level >= top + depth);
        if (deeper > 0) sb.AppendLine($"({deeper} deeper headings not shown; raise 'depth' to see them)");
        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject { ["document"] = doc.Name, ["sections"] = arr });
    }

    private static CallToolResult Read(LoadedDocument doc, string selector, bool includeSubsections, int offset, int maxChars, bool lineNumbers)
    {
        var node = doc.Sections.Resolve(selector);
        var start = node.Line;
        var end = includeSubsections ? node.SubtreeEnd : node.OwnEnd;
        var from = start + offset;
        if (from >= end) throw new ToolInputException($"'offset' {offset} is past the end of {node.Label} ({end - start} lines).");

        var sb = new StringBuilder();
        var next = from;
        for (; next < end; next++)
        {
            var piece = (lineNumbers ? $"{next + 1,5}  " : "") + doc.Lines[next] + "\n";
            if (sb.Length > 0 && sb.Length + piece.Length > maxChars) break;
            sb.Append(piece);
        }
        var truncated = next < end;

        var children = doc.Sections.Nodes.Where(n => n.Parent == node.Index).ToList();
        var header = $"{node.Label}  — {doc.Name}, lines {start + 1}-{end}" +
                     (offset > 0 ? $" (from line {from + 1})" : "") + (includeSubsections ? "" : ", subsections excluded");
        var body = sb.ToString().TrimEnd('\n');
        var text = new StringBuilder(header).Append("\n\n").Append(body);
        if (truncated) text.Append($"\n\n[truncated at line {next}; continue with offset={next - start}]");
        if (!includeSubsections && children.Count > 0)
            text.Append("\n\n[subsections: ").Append(string.Join("; ", children.Select(c => $"{c.Label} (line {c.Line + 1})"))).Append(']');

        var structured = new JsonObject
        {
            ["document"] = doc.Name,
            ["section"] = new JsonObject
            {
                ["num"] = node.Num, ["title"] = node.Title, ["level"] = node.Level,
                ["startLine"] = start + 1, ["endLine"] = end,
                ["returnedFromLine"] = from + 1, ["returnedToLine"] = next,
            },
            ["truncated"] = truncated,
            ["nextOffset"] = truncated ? next - start : null,
            // The section text is carried here as well as in the text content block: clients that receive
            // structured content (the Claude app among them) may show only that, and would otherwise get
            // the section's location without its text.
            ["text"] = body,
            ["subsections"] = new JsonArray(children.Select(c => (JsonNode)new JsonObject
                { ["num"] = c.Num, ["title"] = c.Title, ["startLine"] = c.Line + 1, ["endLine"] = c.SubtreeEnd }).ToArray()),
        };
        return ToolResults.Ok(text.ToString(), structured);
    }
}
