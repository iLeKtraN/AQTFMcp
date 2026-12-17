using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace Aqtf.Mcp.Tools;

internal static class ToolResults
{
    /// <summary>Human-readable text plus machine-readable structured content.</summary>
    public static CallToolResult Ok(string text, JsonNode structured) => new()
    {
        Content = [new TextContentBlock { Text = text }],
        StructuredContent = JsonSerializer.SerializeToElement(structured),
    };
}
