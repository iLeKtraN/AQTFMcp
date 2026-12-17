namespace Aqtf.Validate.Checks;

/// <summary>The bytes V003 compares: what the stage said should be on disk, and what is on disk after promote wrote it.</summary>
public sealed record PromoteEvidence(
    byte[] ExpectedFramework, byte[]? LiveNewFramework,
    byte[] BaseFramework, byte[]? LiveOldFramework,
    byte[] ExpectedChangelog, byte[]? LiveChangelog,
    byte[] BaseChangelog, byte[]? Backup);

/// <summary>
/// V003 promotion_integrity: after promote has written, the files on disk must be exactly what the stage promised. The new framework equals the
/// staged text byte for byte, the old framework is untouched, the changelog is the old changelog followed only by the new entry, and the backup
/// is the old changelog. Any difference is a failure, and promote rolls back.
/// </summary>
public static class PromoteCheck
{
    public static IReadOnlyList<Finding> Run(PromoteEvidence e)
    {
        var list = new List<Finding>();
        void Add(string code, string msg, string key, string evidence) => list.Add(new Finding
        {
            Check = "V003", Name = "promotion_integrity", Severity = Severity.Fail, Code = code, Message = msg, Key = key, Evidence = evidence,
        });

        if (e.LiveNewFramework is null) Add("NEW_FRAMEWORK_MISSING", "the new framework file is not on disk", "framework", "missing");
        else if (!e.LiveNewFramework.AsSpan().SequenceEqual(e.ExpectedFramework))
            Add("NEW_FRAMEWORK_DIFFERS", $"the new framework file differs from the staged text {Where(e.ExpectedFramework, e.LiveNewFramework)}", "framework", Sha(e.LiveNewFramework));

        if (e.LiveOldFramework is null) Add("OLD_FRAMEWORK_MISSING", "the previous framework version is no longer on disk", "old-framework", "missing");
        else if (!e.LiveOldFramework.AsSpan().SequenceEqual(e.BaseFramework))
            Add("OLD_FRAMEWORK_CHANGED", "the previous framework version was modified", "old-framework", Sha(e.LiveOldFramework));

        if (e.LiveChangelog is null) Add("CHANGELOG_MISSING", "the changelog is not on disk", "changelog", "missing");
        else
        {
            if (!e.LiveChangelog.AsSpan().StartsWith(e.BaseChangelog))
                Add("CHANGELOG_PREFIX_LOST", "the changelog no longer begins with its previous content, byte for byte (it is append-only)", "changelog-prefix", Sha(e.LiveChangelog));
            if (!e.LiveChangelog.AsSpan().SequenceEqual(e.ExpectedChangelog))
                Add("CHANGELOG_DIFFERS", $"the changelog differs from the staged changelog {Where(e.ExpectedChangelog, e.LiveChangelog)}", "changelog", Sha(e.LiveChangelog));
        }

        if (e.Backup is null) Add("BACKUP_MISSING", "the changelog backup is not on disk", "backup", "missing");
        else if (!e.Backup.AsSpan().SequenceEqual(e.BaseChangelog))
            Add("BACKUP_DIFFERS", "the changelog backup is not the previous changelog", "backup", Sha(e.Backup));
        return list;
    }

    private static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b))[..12].ToLowerInvariant();

    private static string Where(byte[] expected, byte[] actual)
    {
        var n = Math.Min(expected.Length, actual.Length);
        var i = 0;
        while (i < n && expected[i] == actual[i]) i++;
        var line = 1;
        for (var k = 0; k < i; k++) if (expected[k] == (byte)'\n') line++;
        return i == n && expected.Length != actual.Length
            ? $"(lengths {expected.Length} and {actual.Length}; the shorter is a prefix of the other)"
            : $"(first difference at byte {i}, line {line})";
    }
}
