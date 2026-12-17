using Aqtf.Mcp.Documents;
using Aqtf.Validate;
using Aqtf.Validate.Checks;
using Aqtf.Validate.Editing;

namespace Aqtf.Mcp.Staging;

public sealed record OpReport(int Seq, string Kind, string? Section, int Line, int Removed, int Added, int Normalised);

public sealed class EditReport
{
    public required StageInfo? Stage { get; init; }
    public required bool Created { get; init; }
    public required bool DryRun { get; init; }
    public required IReadOnlyList<OpReport> Ops { get; init; }
    public required string BaseText { get; init; }
    public required string NewText { get; init; }
    public required string BaseLabel { get; init; }
    public IReadOnlyList<EditOp>? Manifest { get; init; }
    public string? BaseChangelog { get; init; }
    public string? NewChangelog { get; init; }
}

/// <summary>Stage operations shared by the stage tools and by <c>validate</c>. One stage may be open at a time.</summary>
public sealed class StageService(DocumentStore documents, bool writeEnabled)
{
    private readonly StageStore _store = new(documents.Root);
    private readonly object _gate = new();

    public bool WriteEnabled { get; } = writeEnabled;

    /// <summary>Test seam: runs between writing the files and verifying them, so a test can corrupt what was written and watch the rollback.</summary>
    public Action? TestHookAfterWrite { get; set; }
    public DocumentStore Documents { get; } = documents;

    public StageInfo? Open() { lock (_gate) return _store.Open(); }

    public StageInfo RequireOpen() => Open() ?? throw new ToolInputException("No stage is open. Call stage_edit to start one.");

    public void RequireWrite()
    {
        if (!WriteEnabled)
            throw new ToolInputException("Writing is disabled on this server. Start aqtf-mcp with AQTF_WRITE=1 (or --write) to enable the staging tools.");
    }


    /// <summary>Applies operations to the open stage, creating it first if necessary. All operations apply or none do.</summary>
    public EditReport Edit(IReadOnlyList<EditOp> ops, bool dryRun, string? baseSelector, IReadOnlyCollection<string>? ack)
    {
        if (ops.Count == 0) throw new ToolInputException("'ops' must contain at least one operation.");
        if (ops.Count > 50) throw new ToolInputException("At most 50 operations per call.");
        if (!dryRun) RequireWrite();
        lock (_gate)
        {
            var stage = _store.Open();
            var created = false;
            string baseText, workText, label;
            string? baseCl = null, clPath = null, basePath = null, baseVersionText = null;
            List<EditOp> history;
            if (stage is not null)
            {
                if (baseSelector is not null) throw new ToolInputException($"Stage {stage.Id} is already open on {stage.M.BaseFramework}; 'baseVersion' only applies when starting a stage. Discard the stage to start over.");
                baseText = StageStore.ReadText(stage.BaseFramework);
                workText = StageStore.ReadText(stage.Framework);
                label = stage.M.BaseFramework;
                history = stage.M.Ops.ToList();
                if (stage.HasChangelog) baseCl = StageStore.ReadText(stage.BaseChangelog);
            }
            else
            {
                var path = Documents.Resolve(baseSelector);
                var info = Documents.List().FirstOrDefault(d => d.FullPath == path);
                if (info is not { Kind: DocKind.Framework })
                    throw new ToolInputException("'baseVersion' must name a framework document (for example '2.07'); the default is the current version.");
                baseText = TextUtil.NormalizeNewlines(Documents.ReadText(path)).TrimStart('﻿');
                workText = baseText;
                label = info.FileName;
                history = new();
                clPath = TryResolve("changelog");
                if (clPath is not null) baseCl = TextUtil.NormalizeNewlines(Documents.ReadText(clPath));
                basePath = path;
                baseVersionText = info.Version ?? "";
            }

            var reports = new List<OpReport>();
            var applied = new List<EditOp>();
            var seq = history.Count;
            var text = workText;
            var normalisedTotal = 0;
            for (var i = 0; i < ops.Count; i++)
            {
                var op = TextEdits.Canonical(ops[i] with { Seq = 0, Via = null }, out var normalised);
                normalisedTotal += normalised;
                EditOutcome o;
                try { o = TextEdits.Apply(text, op); }
                catch (EditException ex)
                {
                    throw new ToolInputException($"op {i + 1} ({op.Kind}{(op.Section is null ? "" : " §" + op.Section.TrimStart('§'))}): {ex.Message} Nothing was applied.");
                }
                GuardMarkers(text, o.Text, i + 1);
                text = o.Text;
                var withSeq = op with { Seq = ++seq };
                applied.Add(withSeq);
                reports.Add(new OpReport(withSeq.Seq, op.Kind, op.Section, o.Line, o.Removed, o.Added, normalised));
            }

            if (!dryRun)
            {
                if (stage is null)
                {
                    stage = _store.Create(basePath!, baseVersionText!, clPath);       // only once every operation is known to apply
                    created = true;
                }
                StageStore.WriteText(stage.Framework, text);
                stage.M.Ops.AddRange(applied);
                foreach (var a in ack ?? []) if (!stage.M.Acked.Contains(a)) stage.M.Acked.Add(a);
                _store.Save(stage);
                _store.Log(stage, "edit", new { ops = reports, normalised = normalisedTotal });
            }
            return new EditReport
            {
                Stage = stage, Created = created, DryRun = dryRun, Ops = reports, BaseText = baseText, NewText = text, BaseLabel = label,
                Manifest = dryRun ? null : stage!.M.Ops, BaseChangelog = baseCl, NewChangelog = stage is { HasChangelog: true } ? StageStore.ReadText(stage.Changelog) : baseCl,
            };
        }
    }

    private static readonly System.Text.RegularExpressions.Regex MarkerLine =
        new(@"^(\*\*Version \d|\*\*End of Framework Document)", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Multiline);

    private static void GuardMarkers(string before, string after, int opNo)
    {
        static List<string> Lines(string t) => t.Split('\n').Where(l => l.StartsWith("**Version ", StringComparison.Ordinal) || l.StartsWith("**End of Framework Document", StringComparison.Ordinal)).ToList();
        if (Lines(before).SequenceEqual(Lines(after), StringComparer.Ordinal)) return;
        throw new ToolInputException($"op {opNo}: version markers (the header descriptor and the footer) are changed only by bump_version. Nothing was applied.");
    }

    private string? TryResolve(string selector)
    {
        try { return Documents.Resolve(selector); }
        catch (ToolInputException) { return null; }
    }

    /// <summary>Removes the open stage. The caller supplies the id as confirmation.</summary>
    public StageInfo Discard(string confirm)
    {
        RequireWrite();
        lock (_gate)
        {
            var s = _store.Open() ?? throw new ToolInputException("No stage is open.");
            if (!string.Equals(confirm, s.Id, StringComparison.Ordinal))
                throw new ToolInputException($"'confirm' must be the open stage's id ({s.Id}). Nothing was deleted.");
            _store.Discard(s);
            return s;
        }
    }

    /// <summary>Whether the live files still match the bytes the stage started from (promote needs this).</summary>
    public (bool Framework, bool Changelog) LiveUnchanged(StageInfo s)
    {
        var fwLive = Path.Combine(Documents.Root, s.M.BaseFramework);
        var fw = File.Exists(fwLive) && StageStore.Sha(File.ReadAllBytes(fwLive)) == s.M.BaseFrameworkSha;
        var cl = true;
        if (s.M.BaseChangelog is not null)
        {
            var clLive = Path.Combine(Documents.Root, s.M.BaseChangelog);
            cl = File.Exists(clLive) && StageStore.Sha(File.ReadAllBytes(clLive)) == s.M.BaseChangelogSha;
        }
        return (fw, cl);
    }

    // ------------------------------------------------------------------ phase 2: bump_version, append_changelog

    public sealed record BumpReport(StageInfo Stage, string From, string To, bool DryRun, ValidationResult Gate);
    public sealed record AppendReport(StageInfo Stage, string Version, bool DryRun, ValidationResult Gate, string TailBefore, string ChangelogSha, ParagraphResult? Paragraph);
    public sealed record DraftReport(StageInfo Stage, string Version, ParagraphResult Paragraph, ValidationResult Gate);

    public const string Placeholder = "{{consistency_check}}";

    private static (int Maj, int Min) ParseVersion(string v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v, @"^(\d+)\.(\d{2})$");
        if (!m.Success) throw new ToolInputException($"'{v}' is not a version of the form 2.08.");
        return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
    }

    private static string Fmt((int Maj, int Min) v) => $"{v.Maj}.{v.Min:D2}";

    private static string GateText(ValidationResult r, string what) =>
        $"{what}: the stage's validate gate is closed. Fix or acknowledge these first (ack takes the ids shown).\n\n{ValidationReport.ToText(r)}";

    /// <summary>Sets the header and footer version together, as two recorded operations owned by bump_version.</summary>
    public BumpReport Bump(string? version, bool allowJump, bool dryRun, IReadOnlyCollection<string>? ack, int show)
    {
        if (!dryRun) RequireWrite();
        lock (_gate)
        {
            var stage = _store.Open() ?? throw new ToolInputException("No stage is open. Call stage_edit first.");
            var baseText = StageStore.ReadText(stage.BaseFramework);
            var text = StageStore.ReadText(stage.Framework);
            var cur = Aqtf.Validate.Checks.StructureChecks.ReadHeaderVersion(text) ?? throw new ToolInputException("The staged framework has no header version descriptor.");
            if (stage.M.BumpedTo is not null)
                throw new ToolInputException($"The stage was already bumped ({stage.M.BumpedFrom} → {stage.M.BumpedTo}). Discard the stage to choose a different version.");
            var c = ParseVersion(cur);
            (int Maj, int Min) next = version is null ? (c.Maj, c.Min + 1) : ParseVersion(version);
            if (next.CompareTo(c) <= 0)
                throw new ToolInputException($"The new version {Fmt(next)} must be greater than the current {cur}.");
            var successor = next == (c.Maj, c.Min + 1) || next == (c.Maj + 1, 0);
            if (!successor && !allowJump)
                throw new ToolInputException($"{Fmt(next)} does not follow {cur} (expected {c.Maj}.{c.Min + 1:D2} or {c.Maj + 1}.00). Pass allowJump to confirm it is intended.");

            var options = StageOptions(stage, new ValidationOptions("delta", [], [], show, Ack: ack ?? []));
            var gate = ValidationRunner.Run(baseText, text, options, stage.M.BaseFramework, $"stage {stage.Id}");
            if (!gate.GateOpen) throw new ToolInputException(GateText(gate, "Cannot bump the version"));

            var ops = new[]
            {
                new EditOp { Kind = "replace", Old = $"**Version {cur} ", New = $"**Version {Fmt(next)} ", Via = "bump_version" },
                new EditOp { Kind = "replace", Old = $"Document — Version {cur}**", New = $"Document — Version {Fmt(next)}**", Via = "bump_version" },
            };
            string bumped = text;
            var applied = new List<EditOp>();
            try
            {
                foreach (var op in ops)
                {
                    bumped = TextEdits.Apply(bumped, op).Text;
                    applied.Add(op with { Seq = stage.M.Ops.Count + applied.Count + 1 });
                }
            }
            catch (EditException ex) { throw new ToolInputException($"Could not set the version markers: {ex.Message}"); }

            var after = ValidationRunner.Run(baseText, bumped, StageOptions(stage, options with { Manifest = null }) with { Manifest = stage.M.Ops.Concat(applied).ToList() },
                stage.M.BaseFramework, $"stage {stage.Id}");
            if (!dryRun)
            {
                StageStore.WriteText(stage.Framework, bumped);
                stage.M.Ops.AddRange(applied);
                stage.M.BumpedFrom = cur;
                stage.M.BumpedTo = Fmt(next);
                foreach (var a in ack ?? []) if (!stage.M.Acked.Contains(a)) stage.M.Acked.Add(a);
                _store.Save(stage);
                _store.Log(stage, "bump", new { from = cur, to = Fmt(next) });
            }
            return new BumpReport(stage, cur, Fmt(next), dryRun, after);
        }
    }

    /// <summary>
    /// Appends one entry to the staged changelog after a '---' separator. The staged changelog must still be the base, byte for byte,
    /// and the result must pass a final-phase validate before anything is written.
    /// </summary>
    public AppendReport AppendChangelog(string entry, bool dryRun, IReadOnlyCollection<string>? ack, int show, IReadOnlyList<string>? notes = null)
    {
        if (!dryRun) RequireWrite();
        lock (_gate)
        {
            var stage = _store.Open() ?? throw new ToolInputException("No stage is open. Call stage_edit first.");
            if (!stage.HasChangelog) throw new ToolInputException("No changelog was found when the stage began, so there is nothing to append to.");
            if (stage.M.BumpedTo is null) throw new ToolInputException("Bump the version first (bump_version); the changelog entry must carry the new version.");
            if (stage.M.ChangelogEntrySha is not null) throw new ToolInputException("This stage already has its changelog entry. Discard the stage to start over.");
            var text = TextEdits.Canonical(new EditOp { Kind = "replace", Old = entry ?? "" }, out _).Old!.Trim('\n', ' ', '\t', '\r');
            if (text.Length == 0) throw new ToolInputException("'entry' is empty.");
            if (text.Contains("\n---\n", StringComparison.Ordinal) || text.StartsWith("---", StringComparison.Ordinal))
                throw new ToolInputException("'entry' must be one entry; the '---' separator is added for you.");

            var baseBytes = File.ReadAllBytes(stage.BaseChangelog);
            if (StageStore.Sha(baseBytes) != stage.M.BaseChangelogSha)
                throw new ToolInputException("The stage's base changelog copy no longer matches the hash recorded when the stage began; the stage is damaged. Discard it.");
            var baseCl = StageStore.ReadText(stage.BaseChangelog);
            var current = StageStore.ReadText(stage.Changelog);
            if (!string.Equals(TextUtil.NormalizeNewlines(baseCl), current, StringComparison.Ordinal))
                throw new ToolInputException("The staged changelog is not identical to its base, so it is not safe to append. Discard the stage to start over.");

            var normalisedBase = TextUtil.NormalizeNewlines(baseCl);
            ParagraphResult? paragraph = null;
            if (text.Contains(Placeholder, StringComparison.Ordinal))
            {
                var lines = text.Split('\n');
                if (lines.Count(l => l.Contains(Placeholder, StringComparison.Ordinal)) != 1 || lines.Count(l => l.Trim() == Placeholder) != 1 || text.Split(Placeholder).Length != 2)
                    throw new ToolInputException($"{Placeholder} must appear exactly once, on a line of its own.");
                paragraph = BuildParagraph(stage, notes, ack, show, normalisedBase).Paragraph;
                text = string.Join("\n", lines.Select(l => l.Trim() == Placeholder ? paragraph.Text : l));
            }
            else if (notes is { Count: > 0 })
                throw new ToolInputException($"'notes' are used only with the {Placeholder} line in the entry.");
            var appended = ComposeChangelog(normalisedBase, text);
            var tail = normalisedBase.Length > 150 ? normalisedBase[^150..] : normalisedBase;

            var version = Aqtf.Validate.Checks.StructureChecks.ReadHeaderVersion(StageStore.ReadText(stage.Framework))!;
            var options = StageOptions(stage, new ValidationOptions("delta", [], [], show, "final", new Expectations(Version: version), ack ?? []))
                with { TargetChangelog = appended };
            var gate = ValidationRunner.Run(StageStore.ReadText(stage.BaseFramework), StageStore.ReadText(stage.Framework), options, stage.M.BaseFramework, $"stage {stage.Id}");
            if (!gate.GateOpen) throw new ToolInputException(GateText(gate, "Cannot append the changelog entry") + "\n\nNothing was written.");

            if (!dryRun)
            {
                StageStore.WriteText(stage.Changelog, appended);
                stage.M.ChangelogEntrySha = StageStore.Sha(text);
                foreach (var a in ack ?? []) if (!stage.M.Acked.Contains(a)) stage.M.Acked.Add(a);
                _store.Save(stage);
                _store.Log(stage, "append_changelog", new { version, entrySha = stage.M.ChangelogEntrySha, chars = text.Length });
            }
            return new AppendReport(stage, version, dryRun, gate, tail, StageStore.Sha(appended), paragraph);
        }
    }

    // ------------------------------------------------------------------ phase 3: promote (+ V003)

    public sealed record PromoteReport(StageInfo Stage, string From, string To, string NewFile, string Token, bool DryRun, ValidationResult Gate,
        IReadOnlyList<Finding> Verification, string? BackupPath, string? ArchivedTo, long FrameworkBytes, long ChangelogBytes);

    private static readonly System.Text.RegularExpressions.Regex NameVersionRe =
        new(@"(?<=[vV])(\d+)([._])(\d+)(?=\.md$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool HasBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;

    /// <summary>Encodes LF text the way the model file is written (BOM and CRLF kept as they are). Mixed line endings are refused: they cannot be reproduced byte for byte.</summary>
    private static byte[] Encode(string lfText, byte[] model, string what)
    {
        int lf = 0, crlf = 0, cr = 0;
        for (var i = 0; i < model.Length; i++)
        {
            if (model[i] == (byte)'\n') { lf++; if (i > 0 && model[i - 1] == (byte)'\r') crlf++; }
            else if (model[i] == (byte)'\r' && !(i + 1 < model.Length && model[i + 1] == (byte)'\n')) cr++;
        }
        if (cr > 0 || (crlf > 0 && crlf != lf))
            throw new ToolInputException($"The {what} uses mixed line endings, so promote cannot write it back byte for byte. Normalise its line endings first.");
        var body = new System.Text.UTF8Encoding(false).GetBytes(crlf > 0 ? lfText.Replace("\n", "\r\n") : lfText);
        return HasBom(model) ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    private static void WriteBytesAtomic(string path, byte[] bytes, bool overwrite)
    {
        var tmp = path + ".promote.tmp";
        File.WriteAllBytes(tmp, bytes);
        try { File.Move(tmp, path, overwrite); }
        catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
    }

    private static byte[]? TryRead(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    /// <summary>
    /// Publishes the finished stage: the new framework as a new versioned file next to the old one, and the changelog replaced in place after a backup.
    /// Everything is checked before anything is written; after writing, V003 compares the files on disk with the stage, and any failure rolls back.
    /// </summary>
    public PromoteReport Promote(string? confirm, bool dryRun, IReadOnlyCollection<string>? ack, int show)
    {
        if (!dryRun) RequireWrite();
        lock (_gate)
        {
            var stage = _store.Open() ?? throw new ToolInputException("No stage is open. Call stage_edit first.");
            if (stage.M.BumpedTo is null) throw new ToolInputException("Bump the version first (bump_version).");
            if (!stage.HasChangelog) throw new ToolInputException("No changelog was found when the stage began; promote needs one to append to.");
            if (stage.M.ChangelogEntrySha is null) throw new ToolInputException("Append the changelog entry first (append_changelog).");

            var (fwSame, clSame) = LiveUnchanged(stage);
            if (!fwSame || !clSame)
                throw new ToolInputException($"The live {(fwSame ? "" : "framework")}{(!fwSame && !clSame ? " and " : "")}{(clSame ? "" : "changelog")} changed since the stage began, so promoting would overwrite someone's work. Discard the stage and start again.");

            var stagedFw = StageStore.ReadText(stage.Framework);
            var stagedCl = StageStore.ReadText(stage.Changelog);
            var version = Aqtf.Validate.Checks.StructureChecks.ReadHeaderVersion(stagedFw) ?? "";
            if (version != stage.M.BumpedTo) throw new ToolInputException($"The staged header says {version} but the stage was bumped to {stage.M.BumpedTo}.");

            var options = StageOptions(stage, new ValidationOptions("delta", [], [], show, "final", new Expectations(Version: version), ack ?? []));
            var gate = ValidationRunner.Run(StageStore.ReadText(stage.BaseFramework), stagedFw, options, stage.M.BaseFramework, $"stage {stage.Id}");
            if (!gate.GateOpen) throw new ToolInputException(GateText(gate, "Cannot promote") + "\n\nNothing was written.");

            var m = NameVersionRe.Match(stage.M.BaseFramework);
            if (!m.Success)
                throw new ToolInputException($"Cannot derive the new file name from '{stage.M.BaseFramework}' (expected a version such as v2.07 before .md).");
            var (maj, min) = ParseVersion(version);
            var newName = NameVersionRe.Replace(stage.M.BaseFramework, $"{maj}{m.Groups[2].Value}{min:D2}", 1);
            var root = Documents.Root;
            var newPath = Path.Combine(root, newName);
            if (File.Exists(newPath)) throw new ToolInputException($"'{newName}' already exists; promote never overwrites a framework version. Nothing was written.");
            var oldPath = Path.Combine(root, stage.M.BaseFramework);
            var clPath = Path.Combine(root, stage.M.BaseChangelog!);

            var baseFwBytes = File.ReadAllBytes(stage.BaseFramework);
            var baseClBytes = File.ReadAllBytes(stage.BaseChangelog);
            var expectedFw = Encode(stagedFw, baseFwBytes, "framework");
            var expectedCl = Encode(stagedCl, baseClBytes, "changelog");
            if (!expectedCl.AsSpan().StartsWith(baseClBytes))
                throw new ToolInputException("The staged changelog does not begin with the live changelog byte for byte, so the append cannot be reproduced exactly. Nothing was written.");
            var token = $"{stage.Id}:{StageStore.Sha(expectedFw)[..8]}-{StageStore.Sha(expectedCl)[..8]}";

            if (dryRun)
                return new PromoteReport(stage, stage.M.BumpedFrom ?? "", version, newName, token, true, gate, [], null, null, expectedFw.Length, expectedCl.Length);

            if (!string.Equals(confirm, token, StringComparison.Ordinal))
                throw new ToolInputException($"'confirm' must be the token from a promote dry run for this exact stage: {token}. Nothing was written.");

            var backupDir = Path.Combine(root, StagePaths.FolderName, "backups", stage.Id);
            Directory.CreateDirectory(backupDir);
            var backupPath = Path.Combine(backupDir, stage.M.BaseChangelog!);
            File.WriteAllBytes(backupPath, baseClBytes);
            if (StageStore.Sha(File.ReadAllBytes(backupPath)) != stage.M.BaseChangelogSha)
                throw new ToolInputException($"The changelog backup could not be verified at {backupPath}. Nothing else was written.");

            bool fwWritten = false, clReplaced = false;
            IReadOnlyList<Finding> findings;
            try
            {
                if (StageStore.Sha(File.ReadAllBytes(clPath)) != stage.M.BaseChangelogSha) throw new IOException("the live changelog changed while promoting");
                WriteBytesAtomic(newPath, expectedFw, overwrite: false);
                fwWritten = true;
                WriteBytesAtomic(clPath, expectedCl, overwrite: true);
                clReplaced = true;
                TestHookAfterWrite?.Invoke();
                findings = Aqtf.Validate.Checks.PromoteCheck.Run(new Aqtf.Validate.Checks.PromoteEvidence(expectedFw, TryRead(newPath), baseFwBytes, TryRead(oldPath),
                    expectedCl, TryRead(clPath), baseClBytes, TryRead(backupPath)));
                if (findings.Count > 0)
                    throw new InvalidDataException("V003 failed:\n" + string.Join("\n", findings.Select(f => $"  {f.Code}: {f.Message}")));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                var problems = new List<string>();
                try { if (clReplaced) WriteBytesAtomic(clPath, baseClBytes, overwrite: true); } catch (Exception rex) { problems.Add($"could not restore the changelog ({rex.Message})"); }
                try { if (fwWritten) File.Delete(newPath); } catch (Exception rex) { problems.Add($"could not remove {newName} ({rex.Message})"); }
                var restored = problems.Count == 0 && TryRead(clPath) is { } cl && StageStore.Sha(cl) == stage.M.BaseChangelogSha && !File.Exists(newPath);
                _store.Log(stage, "promote_failed", new { error = ex.Message, rolledBack = restored, problems });
                throw new ToolInputException(
                    $"Promote failed and was {(restored ? "rolled back; the live files are as they were" : "NOT fully rolled back")}: {ex.Message}" +
                    (restored ? "" : $"\nManual recovery: restore the changelog from {backupPath} and delete {newName} if it exists. Problems: {string.Join("; ", problems)}") +
                    "\nThe stage is still open.");
            }

            stage.M.State = "promoted";
            stage.M.PromotedUtc = DateTime.UtcNow.ToString("o");
            stage.M.PromotedTo = newName;
            stage.M.BackupPath = backupPath;
            _store.Save(stage);
            _store.Log(stage, "promote", new { newFile = newName, frameworkSha = StageStore.Sha(expectedFw), changelogSha = StageStore.Sha(expectedCl), backup = backupPath });
            string? archived = null;
            try
            {
                var dest = Path.Combine(root, StagePaths.FolderName, "archive", stage.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                Directory.Move(stage.Dir, dest);
                archived = dest;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The live files are done and verified; a stage left behind in state "promoted" does no harm.
            }
            return new PromoteReport(stage, stage.M.BumpedFrom ?? "", version, newName, token, false, gate, findings, backupPath, archived, expectedFw.Length, expectedCl.Length);
        }
    }

    /// <summary>Base changelog + separator + entry, exactly as append_changelog writes it.</summary>
    private static string ComposeChangelog(string normalisedBase, string entry)
    {
        var endsNl = normalisedBase.EndsWith('\n');
        return normalisedBase + (endsNl ? "\n---\n\n" : "\n\n---\n\n") + entry + (endsNl ? "\n" : "");
    }

    private static IReadOnlyList<string> CleanNotes(IReadOnlyList<string>? notes)
    {
        var list = new List<string>();
        foreach (var n in notes ?? [])
        {
            var t = TextEdits.Canonical(new EditOp { Kind = "replace", Old = n ?? "" }, out _).Old!.Trim();
            if (t.Length == 0) continue;
            if (t.Contains('\n')) throw new ToolInputException("Each note must be a single paragraph line (no line breaks).");
            list.Add(t);
        }
        return list;
    }

    /// <summary>Runs a final-phase validate with a stub entry composed in (the paragraph's own facts do not depend on the entry text), then builds the paragraph from the result.</summary>
    private (ParagraphResult Paragraph, ValidationResult Gate) BuildParagraph(StageInfo stage, IReadOnlyList<string>? notes, IReadOnlyCollection<string>? ack, int show, string normalisedBase)
    {
        var clean = CleanNotes(notes);
        var stagedFw = StageStore.ReadText(stage.Framework);
        var version = StructureChecks.ReadHeaderVersion(stagedFw) ?? throw new ToolInputException("The staged framework has no header version descriptor.");
        var stub = $"*Version {version}: draft.*\n\n*Consistency check performed.*";
        var options = StageOptions(stage, new ValidationOptions("delta", [], [], show, "final", new Expectations(Version: version), ack ?? []))
            with { TargetChangelog = ComposeChangelog(normalisedBase, stub) };
        var baseFw = StageStore.ReadText(stage.BaseFramework);
        var gate = ValidationRunner.Run(baseFw, stagedFw, options, stage.M.BaseFramework, $"stage {stage.Id}");
        if (!gate.GateOpen) throw new ToolInputException(GateText(gate, "Cannot generate the consistency paragraph") + "\n\nNothing was written.");
        return (ConsistencyParagraph.Build(baseFw, stagedFw, normalisedBase, gate, version, clean), gate);
    }

    /// <summary>Drafts the consistency-check paragraph for the open, bumped stage. Read-only: nothing is written.</summary>
    public DraftReport Draft(IReadOnlyList<string>? notes, IReadOnlyCollection<string>? ack, int show)
    {
        lock (_gate)
        {
            var stage = _store.Open() ?? throw new ToolInputException("No stage is open. Call stage_edit first.");
            if (!stage.HasChangelog) throw new ToolInputException("No changelog was found when the stage began.");
            if (stage.M.BumpedTo is null) throw new ToolInputException("Bump the version first (bump_version); the paragraph states the new version.");
            if (stage.M.ChangelogEntrySha is not null) throw new ToolInputException("This stage already has its changelog entry.");
            var normalisedBase = TextUtil.NormalizeNewlines(StageStore.ReadText(stage.BaseChangelog));
            var (para, gate) = BuildParagraph(stage, notes, ack, show, normalisedBase);
            return new DraftReport(stage, stage.M.BumpedTo, para, gate);
        }
    }

    /// <summary>The options validate needs to compare a stage with its base.</summary>
    public ValidationOptions StageOptions(StageInfo s, ValidationOptions o) => o with
    {
        BaselineChangelog = s.HasChangelog ? StageStore.ReadText(s.BaseChangelog) : null,
        TargetChangelog = s.HasChangelog ? StageStore.ReadText(s.Changelog) : null,
        Manifest = s.M.Ops,
        Ack = (o.Ack ?? []).Concat(s.M.Acked).Distinct(StringComparer.Ordinal).ToArray(),
    };
}
