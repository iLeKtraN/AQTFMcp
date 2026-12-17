using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Mcp.Documents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class ListDocumentsTool(DocumentStore store)
{
    [McpServerTool(Name = "list_documents", Title = "List QTF documents", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the QTF documents in the vault (framework versions, changelog, guidelines, summary, unified document, specification, status) " +
                 "with kind, version, size and last-modified time. The framework marked current is what 'current' resolves to in other tools.")]
    public CallToolResult ListDocuments()
    {
        var docs = store.List();
        var arr = new JsonArray();
        var sb = new StringBuilder();
        foreach (var d in docs)
        {
            arr.Add(new JsonObject
            {
                ["kind"] = d.Kind.ToString().ToLowerInvariant(),
                ["file"] = d.FileName,
                ["version"] = d.Version,
                ["current"] = d.IsCurrent,
                ["bytes"] = d.Bytes,
                ["modifiedUtc"] = d.ModifiedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            });
            sb.AppendLine($"{d.Kind,-10} {d.FileName}  {d.Bytes:N0} bytes" +
                          (d.Version is null ? "" : $"  v{d.Version}") + (d.IsCurrent ? "  [current]" : ""));
        }
        if (docs.Count == 0) sb.Append("No QTF documents found in the vault.");
        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject { ["documents"] = arr });
    }
}
