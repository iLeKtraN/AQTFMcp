using System.Text.RegularExpressions;

namespace Aqtf.Validate.Checks;

/// <summary>V501 append_only, V502 entry_shape, V503 version_sequence, V504 consistency_paragraph, V505 watchlist_form.</summary>
public static class ChangelogChecks
{
    private static readonly Regex SepRe = new(@"(?m)^---[ \t]*$", RegexOptions.CultureInvariant);
    private static readonly Regex VersionedRe = new(@"^\*Version (\d+)\.(\d+):", RegexOptions.CultureInvariant);
    private static readonly Regex AnyEntryStartRe = new(@"(?m)^\*Version (\d+)\.(\d+):", RegexOptions.CultureInvariant);

    public sealed record Entry(string Text, (int Maj, int Min)? Version);

    public static List<Entry> Entries(string changelog)
    {
        var parts = SepRe.Split(TextUtil.NormalizeNewlines(changelog));
        var list = new List<Entry>();
        for (var i = 1; i < parts.Length; i++)                         // chunk 0 is the file header
        {
            var t = parts[i].Trim();
            if (t.Length == 0) continue;
            var m = VersionedRe.Match(t);
            list.Add(new Entry(t, m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null));
        }
        return list;
    }

    private static Finding F(string check, string name, Severity sev, string code, string msg, string key, string? evidence = null) =>
        new() { Check = check, Name = name, Severity = sev, Code = code, Message = msg, Key = key, Evidence = evidence };

    private static string Fmt((int Maj, int Min) v) => $"{v.Maj}.{v.Min:00}";
    private static string Head(string t) => (t.Length > 60 ? t[..60] : t).Replace('\n', ' ');

    public static IEnumerable<Finding> Run(CheckInput c)
    {
        if (c.BaselineChangelog is null || c.TargetChangelog is null) yield break;
        var baseText = TextUtil.NormalizeNewlines(c.BaselineChangelog);
        var tgtText = TextUtil.NormalizeNewlines(c.TargetChangelog);

        // V501 — the baseline must be a byte-identical prefix of the staged changelog
        if (!tgtText.StartsWith(baseText, StringComparison.Ordinal))
        {
            var n = Math.Min(baseText.Length, tgtText.Length);
            var at = 0;
            while (at < n && baseText[at] == tgtText[at]) at++;
            var line = baseText.AsSpan(0, at).Count('\n') + 1;
            yield return F("V501", "append_only", Severity.Fail, "NOT_APPEND_ONLY",
                $"the baseline changelog is not an exact prefix of the staged one; the first difference is at line {line}. Existing entries must never change.",
                "prefix", evidence: line.ToString());
        }

        var be = Entries(c.BaselineChangelog);
        var te = Entries(c.TargetChangelog);
        var seen = be.GroupBy(e => e.Text, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var added = new List<Entry>();
        foreach (var e in te)
        {
            if (seen.TryGetValue(e.Text, out var left) && left > 0) { seen[e.Text] = left - 1; continue; }
            added.Add(e);
        }

        // V502
        foreach (var e in added)
        {
            var key = Head(e.Text);
            var starts = AnyEntryStartRe.Matches(e.Text);
            if (starts.Count > 1)
                yield return F("V502", "entry_shape", Severity.Warn, "MISSING_SEPARATOR", $"entry '{key}' contains {starts.Count} version leads; entries must be separated by '---'", "sep:" + key, e.Text);
            if (e.Version is null)
            {
                var first = e.Text.Length > 300 ? e.Text[..300] : e.Text;
                if (!first.Contains("not a framework version", StringComparison.OrdinalIgnoreCase)
                    && !first.Contains("no framework version change", StringComparison.OrdinalIgnoreCase))
                    yield return F("V502", "entry_shape", Severity.Warn, "ENTRY_SHAPE",
                        $"entry '{key}' neither begins '*Version X.YY:' nor states 'not a framework version' / 'no framework version change' in its first 300 characters",
                        "shape:" + key, e.Text);
            }
        }

        // V503
        var framework = StructureChecks.HeaderVersion(c.Target);
        var prev = be.LastOrDefault(e => e.Version is not null)?.Version;
        var expectV = c.Expect.Version;
        var allVersions = te.Where(e => e.Version is not null).GroupBy(e => e.Version!.Value).Where(g => g.Count() > 1).Select(g => g.Key);
        foreach (var d in allVersions)
            yield return F("V503", "version_sequence", Severity.Fail, "DUPLICATE_VERSION", $"version {Fmt(d)} appears in more than one entry", "dup:" + Fmt(d));
        foreach (var e in added.Where(x => x.Version is not null))
        {
            var v = e.Version!.Value;
            var ok = prev is null || (v.Maj == prev.Value.Maj && v.Min == prev.Value.Min + 1) || (v.Maj == prev.Value.Maj + 1 && v.Min == 0)
                     || (expectV is not null && expectV == Fmt(v));
            if (!ok)
                yield return F("V503", "version_sequence", Severity.Fail, "VERSION_SEQUENCE",
                    $"new entry {Fmt(v)} does not follow {(prev is null ? "(none)" : Fmt(prev.Value))} (expected {(prev is null ? "any" : $"{prev.Value.Maj}.{prev.Value.Min + 1:00} or {prev.Value.Maj + 1}.00")}{(expectV is null ? "" : $" or {expectV}")})",
                    "seq:" + Fmt(v), $"{(prev is null ? "" : Fmt(prev.Value))}>{Fmt(v)}");
            prev = v;
        }
        var lastNew = added.LastOrDefault(x => x.Version is not null)?.Version;
        if (c.Phase == "final" && lastNew is { } ln && framework is { } fw && ((ln.Maj, ln.Min) != (fw.Maj, fw.Min)))
            yield return F("V503", "version_sequence", Severity.Fail, "CHANGELOG_VS_HEADER", $"final phase: newest changelog entry is {Fmt(ln)} but the framework header says {Fmt(fw)}", "final", $"{Fmt(ln)}/{Fmt(fw)}");
        if (c.Phase == "final" && lastNew is null && added.Count == 0 && !AreSameBody(c))
            yield return F("V503", "version_sequence", Severity.Fail, "NO_NEW_ENTRY", "final phase: the framework changed but the changelog gained no entry", "no-entry");

        // V504
        var bodyChanged = !AreSameBody(c);
        foreach (var e in added.Where(x => x.Version is not null))
            if (bodyChanged && !e.Text.Contains("consistency check", StringComparison.OrdinalIgnoreCase))
                yield return F("V504", "consistency_paragraph", Severity.Warn, "NO_CONSISTENCY_PARAGRAPH",
                    $"entry {Fmt(e.Version!.Value)} follows a framework change but never says 'consistency check'", "cc:" + Fmt(e.Version!.Value), e.Text);

        // V505
        foreach (var e in added)
            if (e.Text.Contains("watch-list", StringComparison.OrdinalIgnoreCase)
                && !e.Text.Contains("revisit trigger", StringComparison.OrdinalIgnoreCase)
                && !e.Text.Contains("revisit condition", StringComparison.OrdinalIgnoreCase))
                yield return F("V505", "watchlist_form", Severity.Warn, "WATCHLIST_NO_TRIGGER",
                    $"entry '{Head(e.Text)}' mentions a watch-list but names no 'revisit trigger' or 'revisit condition'", "wl:" + Head(e.Text), e.Text);
    }

    /// <summary>True when the framework's content is unchanged, ignoring its two version-marker lines.</summary>
    internal static bool AreSameBody(CheckInput c)
    {
        static IEnumerable<string> Content(Analysis a) => a.D.L.Where(l =>
            !l.StartsWith("**Version ", StringComparison.Ordinal) && !l.StartsWith("**End of Framework Document", StringComparison.Ordinal));
        return Content(c.Baseline).SequenceEqual(Content(c.Target), StringComparer.Ordinal);
    }
}
