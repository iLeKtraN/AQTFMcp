using System.Text.RegularExpressions;

namespace Aqtf.Validate.Checks;

/// <summary>One sentence of the generated paragraph and what produced it (a check id, "diff", "author", ...).</summary>
public sealed record ParagraphSentence(string Text, string Source);

public sealed record ParagraphResult(string Text, IReadOnlyList<ParagraphSentence> Sentences, IReadOnlyList<string> Omitted);

/// <summary>
/// Spec §7.3: the mechanical part of a changelog entry's consistency-check paragraph. Every sentence is built from something the engine measured
/// on this pair of texts; a sentence whose measurement is not available is left out and listed in <see cref="ParagraphResult.Omitted"/>.
/// Judgements (no new framework position, why a choice was made) are never generated; the author supplies those as notes.
/// </summary>
public static class ConsistencyParagraph
{
    private static readonly Regex SourcesRe = new(@"^\*\*§(\d+)\.\s.*?\*\*\s—\s*Scripture:\s*(.*?)(?:\s\|\sSources:\s*(.*))?$", RegexOptions.CultureInvariant);
    private static readonly Regex FooterRe = new(@"^\*\*End of Framework Document — Version (\d+)\.(\d+)\*\*\s*$", RegexOptions.CultureInvariant);

    /// <param name="final">A final-phase validate result of the stage with the entry composed in; its gate must be open.</param>
    public static ParagraphResult Build(string baseText, string stagedText, string baseChangelog, ValidationResult final, string newVersion, IReadOnlyList<string>? notes)
    {
        var ba = new Analysis(baseText);
        var ta = new Analysis(stagedText);
        var baseVersion = StructureChecks.ReadHeaderVersion(baseText) ?? "?";
        var s = new List<ParagraphSentence>();
        var omitted = new List<string>();
        void Add(string text, string source) => s.Add(new ParagraphSentence(text, source));
        IEnumerable<Finding> New(string check) => final.Findings.Where(f => f.Check == check && f.IsNew);

        Add("Consistency check performed.", "intro");

        // Headings (V101)
        Add($"Heading structure diffed against v{baseVersion}: {HeadingDiff(ba.D, ta.D)}.", "V101");

        // Table of Contents (V102)
        var tocBase = Toc(ba.D);
        var tocNew = Toc(ta.D);
        if (tocBase is not null && tocNew is not null)
        {
            if (tocBase.SequenceEqual(tocNew, StringComparer.Ordinal)) Add("The Table of Contents was confirmed byte-identical.", "V102");
            else if (!New("V102").Any()) Add("The Table of Contents was updated and confirmed to match the headings.", "V102");
            else omitted.Add("Table of Contents: it changed and V102 reported differences, so no claim is made.");
        }
        else omitted.Add("Table of Contents: not found in one of the texts.");

        // §21 (diff + parsers)
        Section21(ba, ta, Add, omitted);

        // Scripture references in the body
        var added = ta.Body.Keys.Where(r => !ba.Body.ContainsKey(r)).Select(r => r.ToString()).ToList();
        var removed = ba.Body.Keys.Where(r => !ta.Body.ContainsKey(r)).Select(r => r.ToString()).ToList();
        if (added.Count == 0 && removed.Count == 0) Add("No scriptural references were added or removed in the body.", "diff");
        else
        {
            var parts = new List<string>();
            if (added.Count > 0) parts.Add($"added {Cap(added)}");
            if (removed.Count > 0) parts.Add($"removed {Cap(removed)}");
            Add($"Scriptural references in the body: {string.Join("; ", parts)}.", "diff");
        }

        // Citation relations (V201-V205, V211, V212, V214, V301)
        if (final.Diff.Values.All(d => d.New.Count == 0) && final.Sweep.Count == 0)
            Add("The citation relations were checked in both directions between the body and the index: no new failures.", "V2xx");
        else omitted.Add("Citation relations: new failures exist, so no claim is made.");

        // Version narration (V401)
        var narration = New("V401").Count();
        Add(narration == 0
            ? "The version-narration prohibition was checked programmatically against every changed line: zero hits."
            : $"The version-narration prohibition was checked programmatically against every changed line: {Words(narration)} hit{(narration == 1 ? "" : "s")}, reviewed and accepted.", "V401");

        // Acknowledged warnings
        foreach (var f in final.Findings.Where(f => f.IsNew && f.Severity == Severity.Warn && final.IsAcked(f) && f.Check != "V401"))
            Add($"Reviewed and accepted ({f.Check}): {f.Message.TrimEnd('.')}.", "ack");

        // Author notes, verbatim
        foreach (var n in notes ?? [])
            Add(n.Trim(), "author");

        // Version markers (V601)
        var header = StructureChecks.ReadHeaderVersion(stagedText);
        var footerOk = stagedText.Split('\n').Any(l => FooterRe.Match(l.TrimEnd('\r')) is { Success: true } m && $"{m.Groups[1].Value}.{m.Groups[2].Value}" == newVersion);
        if (header == newVersion && footerOk && !New("V601").Any(f => f.Severity is Severity.Fail or Severity.Warn or Severity.Error))
            Add($"Both version markers updated to {newVersion}.", "V601");
        else omitted.Add("Version markers: the header and footer do not both read the new version, so no claim is made.");

        // Predecessor intact (V501)
        var prev = ChangelogChecks.Entries(baseChangelog).LastOrDefault(e => e.Version is not null)?.Version;
        if (prev is { } pv && !New("V501").Any())
            Add($"The immediately preceding changelog entry (v{pv.Maj}.{pv.Min:00}) was confirmed intact before appending.", "V501");
        else omitted.Add("Preceding entry: no versioned entry in the changelog, or V501 reported a difference, so no claim is made.");

        return new ParagraphResult("*" + string.Join(" ", s.Select(x => x.Text)) + "*", s, omitted);
    }

    // ---------------------------------------------------------------- headings

    private static string HeadingDiff(Doc b, Doc t)
    {
        var bm = b.H.Where(h => h.Num is not null).GroupBy(h => h.Num!).ToDictionary(g => g.Key, g => g.Last().Title);
        var tm = t.H.Where(h => h.Num is not null).GroupBy(h => h.Num!).ToDictionary(g => g.Key, g => g.Last().Title);
        var addedNums = tm.Keys.Where(k => !bm.ContainsKey(k)).ToList();
        var removedNums = bm.Keys.Where(k => !tm.ContainsKey(k)).ToList();
        var renamed = tm.Keys.Where(k => bm.TryGetValue(k, out var old) && old != tm[k]).Select(k => "§" + k).ToList();
        var renumbered = new List<string>();
        foreach (var r in removedNums.ToList())
        {
            var title = bm[r];
            var to = addedNums.FirstOrDefault(a => tm[a] == title);
            if (to is null) continue;
            renumbered.Add($"§{r} to §{to}");
            removedNums.Remove(r);
            addedNums.Remove(to);
        }
        if (addedNums.Count == 0 && removedNums.Count == 0 && renamed.Count == 0 && renumbered.Count == 0) return "identical";

        var parts = new List<string>();
        var none = new List<string>();
        var first = true;
        void Cat(string verb, List<string> items)
        {
            if (items.Count == 0) { none.Add(verb); return; }
            var head = first ? $"{Words(items.Count)} heading{(items.Count == 1 ? "" : "s")} {verb}" : $"{Words(items.Count)} {verb}";
            parts.Add($"{head} ({string.Join(", ", items)})");
            first = false;
        }
        Cat("added", addedNums.Select(n => "§" + n).ToList());
        Cat("removed", removedNums.Select(n => "§" + n).ToList());
        Cat("renamed", renamed);
        Cat("renumbered", renumbered);
        var text = string.Join(", ", parts);
        if (none.Count > 0) text += ", none " + JoinOr(none);
        return text;
    }

    private static List<string>? Toc(Doc d)
    {
        var i = Array.FindIndex(d.L, l => l.Trim() == "## Table of Contents");
        if (i < 0) return null;
        var end = d.H.FirstOrDefault(h => h.Line > i)?.Line ?? d.L.Length;
        return d.L[i..end].ToList();
    }

    // ---------------------------------------------------------------- §21

    private static void Section21(Analysis b, Analysis t, Action<string, string> add, List<string> omitted)
    {
        var same = new List<string>();
        var changed = new List<string>();
        foreach (var n in new[] { "21.1", "21.2", "21.3", "21.4" })
        {
            if (!b.D.Pos.ContainsKey(n) || !t.D.Pos.ContainsKey(n)) { omitted.Add($"§{n}: heading missing in one of the texts."); continue; }
            var (bl, bh) = b.D.Subtree(n);
            var (tl, th) = t.D.Subtree(n);
            // the footer (version marker) lies inside the last subtree and changes with every bump, so it is not part of the comparison
            if (WithoutFooter(b.D.L[bl..bh]).SequenceEqual(WithoutFooter(t.D.L[tl..th]), StringComparer.Ordinal)) same.Add("§" + n); else changed.Add(n);
        }
        if (same.Count > 0) add($"{JoinAnd(same)} diffed and confirmed byte-identical.", "diff");

        foreach (var n in changed)
        {
            switch (n)
            {
                case "21.1":
                {
                    var bs = b.Idx1.Select(x => (x.Group, x.Ref)).ToHashSet();
                    var ts = t.Idx1.Select(x => (x.Group, x.Ref)).ToHashSet();
                    var gained = t.Idx1.Where(x => !bs.Contains((x.Group, x.Ref))).Select(x => $"{x.Ref} ({x.Group})").Distinct().ToList();
                    var lost = b.Idx1.Where(x => !ts.Contains((x.Group, x.Ref))).Select(x => $"{x.Ref} ({x.Group})").Distinct().ToList();
                    add(Listing("§21.1", gained, lost), "diff");
                    break;
                }
                case "21.2":
                {
                    var bl = b.Entries.Select(Label).ToList();
                    var tl = t.Entries.Select(Label).ToList();
                    var bTexts = b.Entries.Select(e => e.Text).ToHashSet();
                    var tTexts = t.Entries.Select(e => e.Text).ToHashSet();
                    var addedE = t.Entries.Where(e => !bTexts.Contains(e.Text)).Select(Label).ToList();
                    var removedE = b.Entries.Where(e => !tTexts.Contains(e.Text)).Select(Label).ToList();
                    var revised = addedE.Intersect(removedE).ToList();
                    addedE = addedE.Except(revised).ToList();
                    removedE = removedE.Except(revised).ToList();
                    var sb = new System.Text.StringBuilder($"§21.2 stands at {t.Entries.Count} entries");
                    sb.Append(t.Entries.Count != b.Entries.Count ? $", from {b.Entries.Count}" : ", unchanged in number");
                    if (addedE.Count > 0) sb.Append($"; gained {Cap(addedE)}");
                    if (revised.Count > 0) sb.Append($"; revised {Cap(revised)}");
                    if (removedE.Count > 0) sb.Append($"; lost {Cap(removedE)}");
                    add(sb + ".", "diff");
                    break;
                }
                case "21.4":
                    Index4(b, t, add);
                    break;
                default:
                    add($"§{n} changed.", "diff");
                    break;
            }
        }
    }

    private static IEnumerable<string> WithoutFooter(IEnumerable<string> lines) => lines.Where(l => !FooterRe.IsMatch(l));

    private static readonly Regex YearRe = new(@"\b(1[5-9]\d\d|20\d\d)[a-z]?\b", RegexOptions.CultureInvariant);

    /// <summary>"Surname (Year)" for a bibliography entry; entries the engine cannot key (short surnames, background lists) get the same form when it can be read off, else their opening words.</summary>
    private static string Label(BibEntry e)
    {
        if (e.Keyed) return $"{e.Surname} ({e.Year})";
        var body = e.Text.StartsWith("- ", StringComparison.Ordinal) ? e.Text[2..] : e.Text;
        var year = YearRe.Match(body.Length > 300 ? body[..300] : body);
        var cut = body.IndexOfAny([',', '(']);
        if (!body.StartsWith('*') && cut > 0 && year.Success) return $"{body[..cut].Trim()} ({year.Value})";
        var plain = body.Replace("*", "");
        return plain.Length > 50 ? plain[..50].TrimEnd() + "…" : plain;
    }

    private static Dictionary<string, List<string>> Sources(Analysis a)
    {
        var d = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var (lo, hi) = a.D.Subtree("21.4");
        for (var i = lo + 1; i < hi; i++)
        {
            var m = SourcesRe.Match(a.D.L[i]);
            if (m.Success && m.Groups[3].Success) d[m.Groups[1].Value] = m.Groups[3].Value.Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }
        return d;
    }

    private static void Index4(Analysis b, Analysis t, Action<string, string> add)
    {
        var bsrc = Sources(b);
        var tsrc = Sources(t);
        var nums = b.Idx4.Keys.Concat(t.Idx4.Keys).Concat(bsrc.Keys).Concat(tsrc.Keys).Distinct().OrderBy(x => int.TryParse(x, out var v) ? v : int.MaxValue).ToList();
        var any = false;
        foreach (var n in nums)
        {
            var br = b.Idx4.TryGetValue(n, out var x1) ? x1 : [];
            var tr = t.Idx4.TryGetValue(n, out var x2) ? x2 : [];
            var bs = bsrc.TryGetValue(n, out var y1) ? y1 : [];
            var ts = tsrc.TryGetValue(n, out var y2) ? y2 : [];
            var gained = tr.Where(r => !br.Contains(r)).Select(r => r.ToString()).Concat(ts.Except(bs)).ToList();
            var lost = br.Where(r => !tr.Contains(r)).Select(r => r.ToString()).Concat(bs.Except(ts)).ToList();
            if (gained.Count == 0 && lost.Count == 0) continue;
            add(Listing($"§21.4's §{n} listing", gained, lost), "diff");
            any = true;
        }
        if (!any) add("§21.4 changed.", "diff");
    }

    private static string Listing(string subject, List<string> gained, List<string> lost)
    {
        if (gained.Count == 0 && lost.Count == 0) return $"{subject} changed.";
        var parts = new List<string>();
        if (gained.Count > 0) parts.Add($"gained {Cap(gained)}");
        if (lost.Count > 0) parts.Add($"lost {Cap(lost)}");
        return $"{subject} {string.Join(" and ", parts)}.";
    }

    // ---------------------------------------------------------------- wording

    private static readonly string[] NumWords = ["no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];
    private static string Words(int n) => n < NumWords.Length ? NumWords[n] : n.ToString();
    private static string Capitalise(string t) => t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t[1..];

    private static string JoinAnd(IReadOnlyList<string> x) => x.Count switch { 0 => "", 1 => x[0], 2 => $"{x[0]} and {x[1]}", _ => string.Join(", ", x.Take(x.Count - 1)) + ", and " + x[^1] };
    private static string JoinOr(IReadOnlyList<string> x) => x.Count switch { 0 => "", 1 => x[0], 2 => $"{x[0]} or {x[1]}", _ => string.Join(", ", x.Take(x.Count - 1)) + ", or " + x[^1] };

    /// <summary>A list for prose, shortened after 12 items.</summary>
    private static string Cap(List<string> x) => x.Count <= 12 ? JoinAnd(x) : string.Join(", ", x.Take(12)) + $", and {x.Count - 12} more";
}
