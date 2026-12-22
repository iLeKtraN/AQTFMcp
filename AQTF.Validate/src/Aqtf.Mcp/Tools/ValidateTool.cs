using System.ComponentModel;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Staging;
using Aqtf.Validate;
using Aqtf.Validate.Checks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Aqtf.Mcp.Tools;

[McpServerToolType]
public sealed class ValidateTool(DocumentStore store, StageService stages)
{
    [McpServerTool(Name = "validate", Title = "Validate framework edit", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("The mechanical consistency check for an edited framework document (and optionally its changelog), by comparing it with a baseline. " +
                 "Only NEW violations gate; pre-existing debt is reported as counts. The gate is open when there is no new fail or error and every new warn is acknowledged. " +
                 "Checks: V001 encoding; V101 headings, V102 TOC, V103 §21.4 roster, V104 epistemic markers, V105 posit count; " +
                 "V201–V205 scripture ↔ index coverage and redundancy, V210 body citations ↔ bibliography, V211/V212 bibliography support and back-references, V213 key ambiguity, V214 required/forbidden terms; " +
                 "V301 dangling §-references, V302 compression impact, V303 lost list items and table rows (info); V401 version narration, V402 stauros terminology, V403 quotation tags (info); " +
                 "V501 changelog append-only, V502 entry shape, V503 version sequence, V504 consistency paragraph, V505 watch-list form; V601 version markers. " +
                 "Reads files in the vault; never modifies anything. V002/V003 (stage manifest, promotion) need the staging tools and are not evaluated.")]
    public CallToolResult Validate(
        [Description("The edited document: a .md file name inside the vault, a framework version such as '2.08', or 'stage' for the open stage (compared with its own base, with its changelog and its edit manifest).")] string target,
        [Description("The document to compare against. Default 'current' (the highest-versioned framework). Also accepts a version such as '2.07' or a file name.")] string? baseline = null,
        [Description("'delta' (default) reports new failures; 'full' also lists inherited violations.")] string scope = "delta",
        [Description("'pre_bump' (default) runs before the version bump and changelog entry exist; 'final' requires both.")] string phase = "pre_bump",
        [Description("Terms that must NOT appear in the target (accent- and case-insensitive).")] string[]? absent = null,
        [Description("Terms that MUST appear in the target (accent- and case-insensitive).")] string[]? present = null,
        [Description("The edited changelog, if any: a file name in the vault. Default: the vault's changelog (unchanged, so the changelog checks only confirm nothing was touched).")] string? targetChangelog = null,
        [Description("The changelog to compare against. Default: the vault's changelog.")] string? baselineChangelog = null,
        [Description("The version this edit will carry, such as '2.08'. Used by V503 and, in phase 'final', V601.")] string? expectVersion = null,
        [Description("Headings the edit adds, as 'number title' or just the title, for example '8.10 Archaic Ancestry'. Supplying any of headingsAdded, headingsRemoved or headingsRenamed (an empty list means none) makes V101 fail on undeclared heading changes.")] string[]? headingsAdded = null,
        [Description("Headings the edit removes, in the same form.")] string[]? headingsRemoved = null,
        [Description("Headings the edit renames, each as 'old title => new title' (numbers optional).")] string[]? headingsRenamed = null,
        [Description("Finding ids (such as 'V302:3fa91c0b2d') the author has reviewed and accepts. An acknowledgement lapses if the finding's evidence changes.")] string[]? ack = null,
        [Description("Maximum findings listed per check, 1-200. Default 10.")] int show = 10)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new ToolInputException("'target' is required.");
        if (scope is not ("delta" or "full")) throw new ToolInputException("'scope' must be 'delta' or 'full'.");
        if (phase is not ("pre_bump" or "final")) throw new ToolInputException("'phase' must be 'pre_bump' or 'final'.");
        if (show is < 1 or > 200) throw new ToolInputException("'show' must be between 1 and 200.");
        if (expectVersion is not null && !System.Text.RegularExpressions.Regex.IsMatch(expectVersion, @"^\d+\.\d{2}$"))
            throw new ToolInputException("'expectVersion' must look like '2.08'.");
        var renamed = new List<(string, string)>();
        foreach (var r in headingsRenamed ?? [])
        {
            var parts = r.Split("=>", 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
                throw new ToolInputException($"headingsRenamed entry '{r}' must be 'old title => new title'.");
            renamed.Add((parts[0], parts[1]));
        }

        try
        {
            var expect = new Expectations(expectVersion,
                headingsAdded, headingsRemoved, headingsRenamed is null ? null : renamed);
            var isStage = target.Trim().Equals("stage", StringComparison.OrdinalIgnoreCase);
            var stage = isStage ? stages.RequireOpen() : null;
            var targetPath = stage?.Framework ?? store.Resolve(target);
            var baselinePath = baseline is null && stage is not null ? stage.BaseFramework : store.Resolve(baseline);
            string? bcl, tcl;
            if (stage is not null)
            {
                bcl = baselineChangelog is not null ? store.Resolve(baselineChangelog) : stage.HasChangelog ? stage.BaseChangelog : null;
                tcl = targetChangelog is not null ? store.Resolve(targetChangelog) : stage.HasChangelog ? stage.Changelog : null;
            }
            else
            {
                var vaultChangelog = TryResolve("changelog");
                bcl = baselineChangelog is null ? vaultChangelog : store.Resolve(baselineChangelog);
                tcl = targetChangelog is null ? bcl : store.Resolve(targetChangelog);
            }

            var options = new ValidationOptions(scope, absent ?? [], present ?? [], show, phase, expect, ack ?? [],
                bcl is null ? null : store.ReadText(bcl), tcl is null ? null : store.ReadText(tcl),
                FileFacts.FromBytes(File.ReadAllBytes(baselinePath)), FileFacts.FromBytes(File.ReadAllBytes(targetPath)));
            if (stage is not null && baseline is null) options = stages.StageOptions(stage, options) with
                { BaselineChangelog = bcl is null ? null : store.ReadText(bcl), TargetChangelog = tcl is null ? null : store.ReadText(tcl) };
            else if (stage is not null) options = options with { Manifest = null };
            var result = ValidationRunner.Run(store.ReadText(baselinePath), store.ReadText(targetPath), options,
                store.Display(baselinePath), stage is null ? store.Display(targetPath) : $"stage {stage.Id}");
            return ToolResults.Ok(ValidationReport.ToText(result), ValidationReport.ToJson(result));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new McpException(ex.Message, ex);              // file problems are the caller's to fix; surface the message
        }
    }

    private string? TryResolve(string selector)
    {
        try { return store.Resolve(selector); }
        catch (ToolInputException) { return null; }
    }
}
