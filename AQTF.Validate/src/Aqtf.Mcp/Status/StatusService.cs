using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Staging;

namespace Aqtf.Mcp.Status;

/// <summary>The STATUS document's header line, where it is, and how it compares with the vault.</summary>
public sealed record StatusHeader(
    string File, int Line, string LineText, string StatedDate, string StatedVersion,
    string? CurrentVersion, string ModifiedLocalDate, IReadOnlyList<string> Drift);

public sealed record StatusUpdate(StatusHeader Before, string NewLine, string NewDate, string NewVersion, bool Changed, bool DryRun, string? BackupPath);

/// <summary>
/// Reads and updates the "*Last updated: YYYY-MM-DD, at framework vX.YY.*" line of the STATUS document.
/// The update changes that one line and nothing else: the BOM, line endings and every other byte are kept, a backup is taken first,
/// and the file on disk is compared with the expected bytes afterwards (any difference restores the backup).
/// </summary>
public sealed class StatusService(DocumentStore documents, StageService stages, TimeProvider clock)
{
    public static readonly Regex HeaderRe = new(
        @"^\*Last updated: (?<date>\d{4}-\d{2}-\d{2}), at framework v(?<ver>\d+\.\d+)\.\*(?=[ \t]*\r?$)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex VersionArg = new(@"^v?(\d+)[._](\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private readonly object _gate = new();

    /// <summary>Test seam: runs between writing the file and verifying it.</summary>
    public Action<string>? TestHookAfterWrite { get; set; }

    public string Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public StatusHeader Check()
    {
        var path = StatusPath();
        var (_, body) = Decode(File.ReadAllBytes(path));
        return Inspect(path, body);
    }

    public StatusUpdate Update(string? date, string? version, bool dryRun)
    {
        if (!dryRun) stages.RequireWrite();
        lock (_gate)
        {
            var path = StatusPath();
            var bytes = File.ReadAllBytes(path);
            var (bom, body) = Decode(bytes);
            var before = Inspect(path, body);

            var today = Today();
            var newDate = string.IsNullOrWhiteSpace(date) ? today : date.Trim();
            if (!DateOnly.TryParseExact(newDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new ToolInputException($"'date' must be a date in the form YYYY-MM-DD, not '{date}'.");
            if (string.CompareOrdinal(newDate, today) > 0)
                throw new ToolInputException($"'date' {newDate} is later than today ({today}).");

            string newVersion;
            if (string.IsNullOrWhiteSpace(version))
                newVersion = before.CurrentVersion ?? throw new ToolInputException("No versioned framework document was found in the vault; pass 'version'.");
            else
            {
                var m = VersionArg.Match(version.Trim());
                if (!m.Success) throw new ToolInputException($"'version' must look like 2.19 or v2.19, not '{version}'.");
                newVersion = $"{int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)}.{int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture):D2}";
                if (!documents.List().Any(d => d.Kind == DocKind.Framework && d.Version == newVersion))
                    throw new ToolInputException($"There is no framework v{newVersion} in the vault.");
            }

            var newLine = $"*Last updated: {newDate}, at framework v{newVersion}.*";
            var changed = newLine != before.LineText;
            if (!changed || dryRun) return new StatusUpdate(before, newLine, newDate, newVersion, changed, dryRun, null);

            var match = HeaderRe.Match(body);
            var newBody = string.Concat(body.AsSpan(0, match.Index), newLine, body.AsSpan(match.Index + match.Length));
            byte[] expected = [.. bom ? Bom : [], .. new UTF8Encoding(false).GetBytes(newBody)];

            var backupDir = Path.Combine(documents.Root, StagePaths.FolderName, "backups", "status");
            Directory.CreateDirectory(backupDir);
            var stamp = clock.GetUtcNow().ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture);
            var backup = Path.Combine(backupDir, $"{stamp}-{Path.GetFileName(path)}");
            File.WriteAllBytes(backup, bytes);
            if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(bytes))
                throw new IOException("The backup of the STATUS document could not be verified; nothing was changed.");

            var tmp = path + ".status.tmp";
            File.WriteAllBytes(tmp, expected);
            try { File.Move(tmp, path, overwrite: true); }
            catch { try { File.Delete(tmp); } catch (IOException) { } throw; }

            TestHookAfterWrite?.Invoke(path);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
            {
                File.Copy(backup, path, overwrite: true);
                throw new IOException($"The STATUS document on disk did not match what was written, so it was restored from {documents.Display(backup)}.");
            }
            return new StatusUpdate(before, newLine, newDate, newVersion, true, false, documents.Display(backup));
        }
    }

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private string StatusPath()
    {
        try { return documents.Resolve("status"); }
        catch (ToolInputException) { throw new ToolInputException("There is no STATUS document in the vault (a .md file with 'status' in its name)."); }
    }

    private static (bool Bom, string Body) Decode(byte[] bytes)
    {
        var bom = bytes.AsSpan().StartsWith(Bom);
        try { return (bom, new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0))); }
        catch (DecoderFallbackException) { throw new ToolInputException("The STATUS document is not valid UTF-8, so its header cannot be edited byte for byte."); }
    }

    private StatusHeader Inspect(string path, string body)
    {
        var matches = HeaderRe.Matches(body);
        if (matches.Count != 1)
            throw new ToolInputException(matches.Count == 0
                ? "The STATUS document has no line of the form '*Last updated: YYYY-MM-DD, at framework vX.YY.*'. Add one by hand first."
                : $"The STATUS document has {matches.Count} 'Last updated' lines; it must have exactly one.");
        var m = matches[0];
        var line = 1 + body.AsSpan(0, m.Index).Count('\n');
        var stated = m.Groups["date"].Value;
        var statedVer = m.Groups["ver"].Value;
        var current = documents.List().FirstOrDefault(d => d.IsCurrent)?.Version;
        var modified = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero), clock.LocalTimeZone).DateTime)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var drift = new List<string>();
        if (current is not null && current != statedVer)
            drift.Add($"version: the header says v{statedVer}, but the current framework is v{current}");
        if (string.CompareOrdinal(modified, stated) > 0)
            drift.Add($"date: the file was last saved on {modified}, after the header's date {stated}");
        if (string.CompareOrdinal(stated, Today()) > 0)
            drift.Add($"date: the header's date {stated} is later than today ({Today()})");
        return new StatusHeader(documents.Display(path), line, m.Value, stated, statedVer, current, modified, drift);
    }
}
