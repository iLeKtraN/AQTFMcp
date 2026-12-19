using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Mcp.Status;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class StatusCheckTool(StatusService status)
{
    [McpServerTool(Name = "status_check", Title = "Check the STATUS header", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Read the STATUS document's '*Last updated: YYYY-MM-DD, at framework vX.YY.*' line and report drift: a version behind the current framework, " +
                 "a file saved after the header's date (edited without updating the header), or a date in the future. Call it at the start and end of a working conversation. Writes nothing.")]
    public CallToolResult StatusCheck()
    {
        var h = status.Check();
        var sb = new StringBuilder();
        sb.AppendLine($"{h.File}, line {h.Line}: {h.LineText}");
        sb.AppendLine($"Current framework: {(h.CurrentVersion is null ? "none found" : "v" + h.CurrentVersion)}. File last saved: {h.ModifiedLocalDate} (local).");
        if (h.Drift.Count == 0) sb.Append("No drift: the header matches the vault.");
        else
        {
            sb.AppendLine("Drift:");
            foreach (var d in h.Drift) sb.AppendLine("  - " + d);
            sb.Append("status_header updates the line (write mode).");
        }
        return ToolResults.Ok(sb.ToString().TrimEnd(), Json(h));
    }

    internal static JsonObject Json(StatusHeader h) => new()
    {
        ["file"] = h.File, ["line"] = h.Line, ["text"] = h.LineText, ["date"] = h.StatedDate, ["version"] = h.StatedVersion,
        ["currentVersion"] = h.CurrentVersion, ["modifiedLocalDate"] = h.ModifiedLocalDate,
        ["drift"] = new JsonArray(h.Drift.Select(d => (JsonNode)d).ToArray()),
    };
}

[McpServerToolType]
public sealed class StatusHeaderTool(StatusService status)
{
    [McpServerTool(Name = "status_header", Title = "Update the STATUS header", ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Set the STATUS document's '*Last updated: YYYY-MM-DD, at framework vX.YY.*' line. Only that line changes: encoding, BOM, line endings and every other byte are kept. " +
                 "A backup goes to .aqtf/backups/status first, and the file is verified after writing (a mismatch restores the backup). " +
                 "Defaults: today's local date and the current framework version. Call it after editing STATUS and after every promote, then run the Studies sync. Use dryRun to preview.")]
    public CallToolResult StatusHeader(
        [Description("The date to show, YYYY-MM-DD. Default: today (local time). Cannot be later than today.")] string? date = null,
        [Description("The framework version to show, such as '2.19'. It must exist in the vault. Default: the current framework.")] string? version = null,
        [Description("Preview only: nothing is written.")] bool dryRun = false)
    {
        var r = status.Update(date, version, dryRun);
        var sb = new StringBuilder();
        if (!r.Changed) sb.AppendLine($"No change: line {r.Before.Line} already reads {r.NewLine}");
        else
        {
            sb.AppendLine(dryRun ? "DRY RUN: nothing was written." : $"Updated {r.Before.File}; backup at {r.BackupPath}.");
            sb.AppendLine($"  line {r.Before.Line}:");
            sb.AppendLine($"  - {r.Before.LineText}");
            sb.AppendLine($"  + {r.NewLine}");
            if (!dryRun) sb.AppendLine("Next: run tools/sync_studies.py (dry run, then --apply) to carry it to Studies.");
        }
        return ToolResults.Ok(sb.ToString().TrimEnd(), new JsonObject
        {
            ["changed"] = r.Changed, ["dryRun"] = dryRun, ["old"] = r.Before.LineText, ["new"] = r.NewLine,
            ["date"] = r.NewDate, ["version"] = r.NewVersion, ["backup"] = r.BackupPath, ["before"] = StatusCheckTool.Json(r.Before),
        });
    }
}
