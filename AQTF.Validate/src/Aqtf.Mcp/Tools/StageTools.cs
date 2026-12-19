using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Mcp.Staging;
using Aqtf.Validate;
using Aqtf.Validate.Editing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

/// <summary>One text-level operation for <c>stage_edit</c>.</summary>
public sealed class StageOp
{
    [Description("'replace', 'insert' or 'delete'.")] public string Kind { get; set; } = "";
    [Description("Limit the search to this section and its subsections, such as '8.10'. Strongly recommended: it keeps the match unambiguous.")] public string? Section { get; set; }
    [Description("replace and delete: the exact existing text to find. It must occur exactly once in the section (or the document).")] public string? Old { get; set; }
    [Description("replace: the text to put in its place. May be empty.")] public string? New { get; set; }
    [Description("insert: exact existing text that occurs once; the new text goes next to it.")] public string? Anchor { get; set; }
    [Description("insert: the text to insert. Include the blank lines yourself when inserting a paragraph.")] public string? Text { get; set; }
    [Description("insert: 'after' (default) or 'before' the anchor.")] public string? Position { get; set; }
}

[McpServerToolType]
public sealed class StageEditTool(StageService stages)
{
    [McpServerTool(Name = "stage_edit", Title = "Edit the staged framework", ReadOnly = false, Idempotent = false, Destructive = false, OpenWorld = false)]
    [Description("Apply text-level edits to the STAGED copy of the framework, never to the live files. Starts a stage from the current framework (and changelog) if none is open; only one stage can be open. " +
                 "Each operation finds exact text that must occur exactly once (inside 'section' if given) and replaces, deletes or inserts beside it. All operations in one call apply together or not at all. " +
                 "Inserted text is converted to NFC and LF. Version markers cannot be changed here (bump_version owns them) and the changelog is not editable here. " +
                 "The result includes a validate summary of the stage against its base, so the consistency check runs after every edit. Use dryRun to preview.")]
    public CallToolResult StageEdit(
        [Description("The operations, applied in order.")] StageOp[] ops,
        [Description("Preview only: nothing is written and no stage is created.")] bool dryRun = false,
        [Description("Only when starting a stage: the framework version to start from, such as '2.07'. Default: the current version.")] string? baseVersion = null,
        [Description("Finding ids the author has reviewed and accepts (see validate); they are remembered by the stage.")] string[]? ack = null,
        [Description("Maximum findings listed per check in the validate summary, 1-50. Default 8.")] int show = 8)
    {
        if (ops is null || ops.Length == 0) throw new ToolInputException("'ops' must contain at least one operation.");
        if (show is < 1 or > 50) throw new ToolInputException("'show' must be between 1 and 50.");
        var list = ops.Select(o => new EditOp { Kind = (o.Kind ?? "").Trim().ToLowerInvariant(), Section = o.Section, Old = o.Old, New = o.New, Anchor = o.Anchor, Text = o.Text, Position = o.Position }).ToList();
        var report = stages.Edit(list, dryRun, baseVersion, ack);

        var options = new ValidationOptions("delta", [], [], show, Ack: ack ?? [], Manifest: report.Manifest);
        if (report.Stage is { } s) options = stages.StageOptions(s, options);
        else options = options with { BaselineChangelog = report.BaseChangelog, TargetChangelog = report.NewChangelog };
        var result = ValidationRunner.Run(report.BaseText, report.NewText, options, report.BaseLabel, report.Stage is null ? "(dry run)" : $"stage {report.Stage.Id}");

        var sb = new StringBuilder();
        sb.AppendLine(dryRun ? "DRY RUN: nothing was written."
            : report.Created ? $"Started stage {report.Stage!.Id} from {report.BaseLabel}." : $"Stage {report.Stage!.Id} (base {report.BaseLabel}).");
        foreach (var o in report.Ops)
            sb.AppendLine($"  op {o.Seq}: {o.Kind}{(o.Section is null ? "" : " §" + o.Section.TrimStart('§'))} at line {o.Line}: -{o.Removed} +{o.Added} chars" +
                          (o.Normalised > 0 ? $"; {o.Normalised} value(s) normalised to NFC/LF" : ""));
        sb.AppendLine();
        sb.Append(ValidationReport.ToText(result));

        var ops2 = new JsonArray(report.Ops.Select(o => (JsonNode)new JsonObject
            { ["seq"] = o.Seq, ["kind"] = o.Kind, ["section"] = o.Section, ["line"] = o.Line, ["removed"] = o.Removed, ["added"] = o.Added, ["normalised"] = o.Normalised }).ToArray());
        return ToolResults.Ok(sb.ToString(), new JsonObject
        {
            ["stage"] = report.Stage?.Id, ["created"] = report.Created, ["dryRun"] = dryRun, ["base"] = report.BaseLabel,
            ["ops"] = ops2, ["validation"] = ValidationReport.ToJson(result),
        });
    }
}

[McpServerToolType]
public sealed class BumpVersionTool(StageService stages)
{
    [McpServerTool(Name = "bump_version", Title = "Bump the staged version", ReadOnly = false, Idempotent = false, Destructive = false, OpenWorld = false)]
    [Description("Set the staged framework's header and footer version together. The default is the next minor version (2.07 → 2.08). Refused unless the stage's validate gate is open (acknowledge warnings with 'ack'), " +
                 "and a version that does not follow the current one needs allowJump. A stage is bumped once. Edits made after the bump are still allowed. Run it after the content edits and before append_changelog.")]
    public CallToolResult BumpVersion(
        [Description("The new version, such as '2.08'. Default: the next minor version.")] string? version = null,
        [Description("Permit a version that is not the next minor or next major. Default false.")] bool allowJump = false,
        [Description("Preview only: check and report, write nothing.")] bool dryRun = false,
        [Description("Finding ids the author has reviewed and accepts.")] string[]? ack = null,
        [Description("Maximum findings listed per check, 1-50. Default 8.")] int show = 8)
    {
        if (show is < 1 or > 50) throw new ToolInputException("'show' must be between 1 and 50.");
        var r = stages.Bump(version, allowJump, dryRun, ack, show);
        var text = $"{(dryRun ? "DRY RUN: nothing was written. " : "")}Stage {r.Stage.Id}: version {r.From} → {r.To} (header and footer).\n\n{ValidationReport.ToText(r.Gate)}";
        return ToolResults.Ok(text, new JsonObject { ["stage"] = r.Stage.Id, ["from"] = r.From, ["to"] = r.To, ["dryRun"] = dryRun, ["validation"] = ValidationReport.ToJson(r.Gate) });
    }
}

[McpServerToolType]
public sealed class AppendChangelogTool(StageService stages)
{
    [McpServerTool(Name = "append_changelog", Title = "Append the changelog entry", ReadOnly = false, Idempotent = false, Destructive = false, OpenWorld = false)]
    [Description("Add the version's changelog entry to the STAGED changelog, after a '---' separator. The entry is the author's text, beginning '*Version X.YY:'; the separator is added for you. " +
                 "Needs a bumped stage. Before anything is written the staged pair is validated in the final phase (V501 append-only, V502 shape, V503 sequence and agreement with the header, V504 consistency paragraph, V505 watch-list form, V601), " +
                 "and nothing is appended unless the gate is open. One entry per stage. The result shows the changelog's previous tail. " +
                 "To have the mechanical consistency-check paragraph generated, put the line {{consistency_check}} in the entry (after the author's narrative); it is replaced by the paragraph, built from the engine's measurements at append time. Use draft_consistency_check first to review it.")]
    public CallToolResult AppendChangelog(
        [Description("The complete entry text, without the leading '---'.")] string entry,
        [Description("Preview only: run the checks and report, write nothing.")] bool dryRun = false,
        [Description("Finding ids the author has reviewed and accepts.")] string[]? ack = null,
        [Description("Maximum findings listed per check, 1-50. Default 8.")] int show = 8,
        [Description("Author notes for the generated paragraph, one single-line sentence each, inserted verbatim. Only with the {{consistency_check}} line.")] string[]? notes = null)
    {
        if (show is < 1 or > 50) throw new ToolInputException("'show' must be between 1 and 50.");
        var r = stages.AppendChangelog(entry, dryRun, ack, show, notes);
        var text = $"{(dryRun ? "DRY RUN: nothing was written. " : "")}Stage {r.Stage.Id}: entry for version {r.Version} {(dryRun ? "would be appended" : "appended")} to the staged changelog.\n" +
                   $"Previous tail: …{r.TailBefore.Replace('\n', '⏎')}\n" +
                   (r.Paragraph is null ? "" : $"\nGenerated consistency paragraph:\n{r.Paragraph.Text}\n") + $"\n{ValidationReport.ToText(r.Gate)}";
        return ToolResults.Ok(text, new JsonObject { ["stage"] = r.Stage.Id, ["version"] = r.Version, ["dryRun"] = dryRun, ["tailBefore"] = r.TailBefore, ["changelogSha"] = r.ChangelogSha, ["validation"] = ValidationReport.ToJson(r.Gate) });
    }
}

[McpServerToolType]
public sealed class DraftConsistencyTool(StageService stages)
{
    [McpServerTool(Name = "draft_consistency_check", Title = "Draft the consistency-check paragraph", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Generate the mechanical consistency-check paragraph for the open, bumped stage's changelog entry. Every sentence comes from something the engine measured (headings, Table of Contents, §21 diffs, scripture references, citation relations, version-narration hits, version markers, the preceding entry); a sentence that cannot be backed is left out and listed. " +
                 "Judgements (for example 'no new framework-specific position') are never generated: pass them as 'notes', which go in verbatim before the closing sentences. Writes nothing. " +
                 "To use it, put the line {{consistency_check}} in the entry given to append_changelog.")]
    public CallToolResult Draft(
        [Description("Author notes: single-line sentences inserted verbatim.")] string[]? notes = null,
        [Description("Finding ids the author has reviewed and accepts.")] string[]? ack = null,
        [Description("Maximum findings listed per check, 1-50. Default 8.")] int show = 8)
    {
        if (show is < 1 or > 50) throw new ToolInputException("'show' must be between 1 and 50.");
        var r = stages.Draft(notes, ack, show);
        var sb = new StringBuilder();
        sb.AppendLine($"Draft consistency paragraph for stage {r.Stage.Id} (version {r.Version}). Nothing was written.");
        sb.AppendLine();
        sb.AppendLine(r.Paragraph.Text);
        sb.AppendLine();
        sb.AppendLine("Sources: " + string.Join(", ", r.Paragraph.Sentences.Select(s => s.Source).Distinct()));
        foreach (var o in r.Paragraph.Omitted) sb.AppendLine("Left out: " + o);
        sb.AppendLine($"Use it by putting the line {StageService.Placeholder} in the entry for append_changelog.");
        return ToolResults.Ok(sb.ToString(), new JsonObject
        {
            ["stage"] = r.Stage.Id, ["version"] = r.Version, ["paragraph"] = r.Paragraph.Text,
            ["sentences"] = new JsonArray(r.Paragraph.Sentences.Select(x => (JsonNode)new JsonObject { ["text"] = x.Text, ["source"] = x.Source }).ToArray()),
            ["omitted"] = new JsonArray(r.Paragraph.Omitted.Select(x => (JsonNode)x).ToArray()),
        });
    }
}

[McpServerToolType]
public sealed class PromoteTool(StageService stages, Aqtf.Mcp.Status.StatusService status)
{
    [McpServerTool(Name = "promote", Title = "Publish the finished stage", ReadOnly = false, Idempotent = false, Destructive = true, OpenWorld = false)]
    [Description("Publish the open stage: write the staged framework as a NEW versioned file next to the old one (an existing file is never overwritten) and replace the changelog in place, after a verified backup in .aqtf/backups. " +
                 "Needs a bumped stage with its changelog entry, an open final-phase validate gate, and live files unchanged since the stage began. " +
                 "Afterwards V003 compares the files on disk with the stage byte for byte; any difference rolls everything back. " +
                 "Call it first with dryRun to see the plan and the confirmation token, show the author, and only on the author's approval call it again with 'confirm' set to that token. The stage is archived on success.")]
    public CallToolResult Promote(
        [Description("The token printed by the dry run (the stage id and the hashes of the finished files). Required unless dryRun.")] string? confirm = null,
        [Description("Preview only: check everything, print the plan and the token, write nothing.")] bool dryRun = false,
        [Description("Finding ids the author has reviewed and accepts.")] string[]? ack = null,
        [Description("Maximum findings listed per check, 1-50. Default 8.")] int show = 8)
    {
        if (show is < 1 or > 50) throw new ToolInputException("'show' must be between 1 and 50.");
        var r = stages.Promote(confirm, dryRun, ack, show);
        var sb = new StringBuilder();
        if (dryRun)
        {
            sb.AppendLine($"DRY RUN: nothing was written. Stage {r.Stage.Id} could be promoted ({r.From} → {r.To}).");
            sb.AppendLine($"Would write: {r.NewFile} ({r.FrameworkBytes} bytes), new; replace the changelog ({r.ChangelogBytes} bytes) after a backup; keep {r.Stage.M.BaseFramework} as it is.");
            sb.AppendLine($"Confirmation token: {r.Token}");
            sb.AppendLine("Show the author the staged changes, and on approval call promote again with confirm set to the token.");
        }
        else
        {
            sb.AppendLine($"Promoted stage {r.Stage.Id}: {r.NewFile} written ({r.FrameworkBytes} bytes); the changelog was replaced ({r.ChangelogBytes} bytes) after a backup at {r.BackupPath}.");
            sb.AppendLine($"V003 promotion_integrity: passed. The previous version {r.Stage.M.BaseFramework} is unchanged. Stage {(r.ArchivedTo is null ? "left in place (could not be archived)" : "archived at " + r.ArchivedTo)}.");
            try
            {
                var h = status.Check();
                if (h.StatedVersion != h.CurrentVersion)
                    sb.AppendLine($"STATUS still says {h.LineText.Trim('*')} Update it with status_header once the STATUS document reflects v{h.CurrentVersion}.");
            }
            catch (ToolInputException) { }
        }
        sb.AppendLine();
        sb.Append(ValidationReport.ToText(r.Gate));
        return ToolResults.Ok(sb.ToString(), new JsonObject
        {
            ["stage"] = r.Stage.Id, ["from"] = r.From, ["to"] = r.To, ["dryRun"] = dryRun, ["newFile"] = r.NewFile, ["token"] = r.Token,
            ["backup"] = r.BackupPath, ["archivedTo"] = r.ArchivedTo, ["v003"] = dryRun ? null : "passed", ["validation"] = ValidationReport.ToJson(r.Gate),
        });
    }
}

[McpServerToolType]
public sealed class StageStatusTool(StageService stages)
{
    [McpServerTool(Name = "stage_status", Title = "Show the open stage", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Say whether a stage is open and what is in it: its base, its edit operations, acknowledged findings, whether the live files have changed since, and the current validate gate. " +
                 "Call this at the start of a session before staging anything. The staged files can be read with the read tools by passing document 'stage' (or 'stage-base', 'stage-changelog').")]
    public CallToolResult StageStatus([Description("Maximum findings listed per check, 1-50. Default 5.")] int show = 5)
    {
        if (show is < 1 or > 50) throw new ToolInputException("'show' must be between 1 and 50.");
        var s = stages.Open();
        if (s is null)
            return ToolResults.Ok("No stage is open." + (stages.WriteEnabled ? " stage_edit starts one." : " Writing is disabled on this server (start it with AQTF_WRITE=1 to enable staging)."),
                new JsonObject { ["open"] = false, ["writeEnabled"] = stages.WriteEnabled });

        var (fwSame, clSame) = stages.LiveUnchanged(s);
        var options = stages.StageOptions(s, new ValidationOptions("delta", [], [], show));
        var result = ValidationRunner.Run(StageStore.ReadText(s.BaseFramework), StageStore.ReadText(s.Framework), options, s.M.BaseFramework, $"stage {s.Id}");

        var sb = new StringBuilder();
        sb.AppendLine($"Stage {s.Id} is open on {s.M.BaseFramework} (version {s.M.BaseVersion}), started {s.M.CreatedUtc}.");
        sb.AppendLine($"Version: {(s.M.BumpedTo is null ? "not bumped" : $"bumped {s.M.BumpedFrom} → {s.M.BumpedTo}")}; changelog entry: {(s.M.ChangelogEntrySha is null ? "not appended" : "appended")}.");
        if (s.M.BumpedTo is not null && s.M.ChangelogEntrySha is not null)
            sb.AppendLine("Ready for promote: run it with dryRun to see the plan and the confirmation token.");
        sb.AppendLine($"{s.M.Ops.Count} operation(s); {s.M.Acked.Count} acknowledged finding(s). Live framework {(fwSame ? "unchanged" : "CHANGED since the stage began")}" +
                      (s.HasChangelog ? $"; live changelog {(clSame ? "unchanged" : "CHANGED since the stage began")}." : "; no changelog was found."));
        foreach (var o in s.M.Ops.TakeLast(15))
            sb.AppendLine($"  op {o.Seq}: {o.Kind}{(o.Section is null ? "" : " §" + o.Section.TrimStart('§'))} — {Preview(o)}");
        if (s.M.Ops.Count > 15) sb.AppendLine($"  … {s.M.Ops.Count - 15} earlier operation(s) not shown");
        sb.AppendLine();
        sb.Append(ValidationReport.ToText(result));

        var json = new JsonObject
        {
            ["open"] = true, ["writeEnabled"] = stages.WriteEnabled, ["stage"] = s.Id, ["base"] = s.M.BaseFramework, ["baseVersion"] = s.M.BaseVersion,
            ["created"] = s.M.CreatedUtc, ["operations"] = s.M.Ops.Count, ["bumpedTo"] = s.M.BumpedTo, ["changelogAppended"] = s.M.ChangelogEntrySha is not null, ["acknowledged"] = new JsonArray(s.M.Acked.Select(a => (JsonNode)a).ToArray()),
            ["liveFrameworkUnchanged"] = fwSame, ["liveChangelogUnchanged"] = clSame, ["validation"] = ValidationReport.ToJson(result),
        };
        return ToolResults.Ok(sb.ToString(), json);
    }

    private static string Preview(EditOp o)
    {
        static string Cut(string? t) => t is null ? "" : (t.Length > 60 ? t[..60] + "…" : t).Replace('\n', '⏎');
        return o.Kind switch
        {
            "replace" => $"'{Cut(o.Old)}' → '{Cut(o.New)}'",
            "delete" => $"'{Cut(o.Old)}'",
            _ => $"{o.Position ?? "after"} '{Cut(o.Anchor)}': '{Cut(o.Text)}'",
        };
    }
}

[McpServerToolType]
public sealed class StageDiscardTool(StageService stages)
{
    [McpServerTool(Name = "stage_discard", Title = "Discard the open stage", ReadOnly = false, Idempotent = false, Destructive = true, OpenWorld = false)]
    [Description("Abandon the open stage by deleting its folder (its working copies, base copies, manifest and log). Live documents are never touched. Pass the stage id as 'confirm'.")]
    public CallToolResult StageDiscard([Description("The id of the open stage, as stage_status reports it (for example 's-0001').")] string confirm)
    {
        var s = stages.Discard(confirm ?? "");
        return ToolResults.Ok($"Stage {s.Id} discarded. {s.M.Ops.Count} operation(s) were dropped; no live file was changed.",
            new JsonObject { ["discarded"] = s.Id, ["operations"] = s.M.Ops.Count });
    }
}
