using System.Text.RegularExpressions;
using Aqtf.Validate;

namespace Aqtf.Mcp.Reading;

public sealed record ScriptureHit(int Line, string Section, string Reference, string Relation, bool InBody, string Snippet);
public sealed record ScriptureIndexHit(string Index, string Where, string Reference, string Relation);
public sealed record ScriptureReport(IReadOnlyList<string> Query, int TotalBodyHits, IReadOnlyList<ScriptureHit> Hits,
    IReadOnlyList<ScriptureIndexHit> IndexHits, IReadOnlyList<KeyValuePair<string, int>> PerSection, bool HasIndexes);

public sealed record BibliographyMatch(int Line, string Text, IReadOnlyList<DeclaredSection> Declared);
public sealed record DeclaredSection(string Section, bool? Cited);
public sealed record SourceHit(int Line, string Section, string Snippet);
public sealed record SourceReport(string Surnames, string? Year, IReadOnlyList<BibliographyMatch> Entries, int TotalCitations,
    IReadOnlyList<SourceHit> Hits, IReadOnlyList<KeyValuePair<string, int>> PerSection, bool HasBibliography);

public sealed record SectionRefHit(int Line, string Section, string Kind, bool Internal, string Snippet);
public sealed record SectionRefReport(SectionNode Target, int Total, int External, IReadOnlyList<SectionRefHit> Hits,
    IReadOnlyList<KeyValuePair<string, int>> PerSection);

/// <summary>
/// "Where is this used?" for the three things the framework cross-references: a scripture passage, a cited source,
/// and a section. Answers are positional (line + section), so an edit's blast radius can be read off directly.
/// </summary>
public static class ReferenceFinder
{
    private static readonly Regex SectionRefRe = new(@"§(\d+(?:\.\d+)*)(?:\s*[-–]\s*§?(\d+(?:\.\d+)*))?", RegexOptions.CultureInvariant);
    private static readonly Regex YearRe = new(@"\b(1[5-9]\d\d|20\d\d)([a-z])?\b", RegexOptions.CultureInvariant);
    private static readonly Regex WordRe = new(@"[^\W\d_]+", RegexOptions.CultureInvariant);
    private static readonly Regex BackRefRe = new(@"(Supports|Relevant to)\s+§", RegexOptions.CultureInvariant);
    private static readonly Regex SecNumRe = new(@"§(\d+(?:\.\d+)*)", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
        { "et", "al", "and", "the", "of", "in", "von", "van", "de", "der", "den", "la", "le", "du", "di", "da", "del" };

    // ------------------------------------------------------------------ scripture
    public static ScriptureReport FindScripture(LoadedDocument d, IReadOnlyList<Ref> query, int max)
    {
        var a = d.Analysis;
        var skip = new List<(int Lo, int Hi)>();                       // the two structured indexes are reported separately
        if (a is not null)
            foreach (var n in new[] { "21.1", "21.4" })
                if (a.D.Pos.ContainsKey(n)) skip.Add(a.D.Subtree(n));

        var hits = new List<ScriptureHit>();
        var per = new OrderedMap<string, int>();
        var total = 0;
        for (var i = 0; i < d.Lines.Length; i++)
        {
            if (skip.Any(s => i >= s.Lo && i < s.Hi)) continue;
            var seen = new HashSet<(Ref, string)>();
            foreach (var r in Scripture.BodyRefs(d.Lines[i]))
            {
                var q = query.FirstOrDefault(x => Scripture.Overlaps(r, x), default);
                if (q == default) continue;
                var rel = Relation(r, q);
                if (!seen.Add((r, rel))) continue;
                total++;
                var top = d.Sections.TopLabelAt(i);
                per[top] = per.TryGetValue(top, out var c) ? c + 1 : 1;
                if (hits.Count < max)
                    hits.Add(new ScriptureHit(i + 1, d.Sections.LabelAt(i), Scripture.Format(r), rel,
                        a is null || (i >= a.D.B0 && i < a.D.B1), TextSearch.Snippet(d.Lines[i], 0)));
            }
        }

        var idx = new List<ScriptureIndexHit>();
        if (a is not null)
        {
            foreach (var (g, r) in a.Idx1)
                if (query.FirstOrDefault(x => Scripture.Overlaps(r, x), default) is var q && q != default)
                    idx.Add(new ScriptureIndexHit("§21.1", g, Scripture.Format(r), Relation(r, q)));
            foreach (var (n, refs) in a.Idx4)
                foreach (var r in refs)
                    if (query.FirstOrDefault(x => Scripture.Overlaps(r, x), default) is var q && q != default)
                        idx.Add(new ScriptureIndexHit("§21.4", "§" + n, Scripture.Format(r), Relation(r, q)));
        }
        return new ScriptureReport(query.Select(Scripture.Format).ToList(), total, hits, idx,
            per.OrderByDescending(kv => kv.Value).Take(15).ToList(), a is not null);
    }

    /// <summary>How a reference found in the document relates to the passage asked about.</summary>
    private static string Relation(Ref found, Ref asked) =>
        found == asked ? "exact"
        : Scripture.Contains(found, asked) ? "narrower"          // Contains(a, b) = "a lies inside b": the found passage lies inside the one asked about
        : Scripture.Contains(asked, found) ? "broader"           // the passage asked about lies inside the found one, which therefore contains it
        : "overlaps";

    // ------------------------------------------------------------------ source
    public static SourceReport FindSource(LoadedDocument d, string query, int max)
    {
        var folded = TextUtil.Fold(query);
        var ym = YearRe.Match(folded);
        var year = ym.Success ? ym.Groups[1].Value : null;
        var toks = WordRe.Matches(folded).Select(m => m.Value).Where(t => t.Length >= 2 && !Stop.Contains(t)).Distinct().ToList();
        var shown = WordRe.Matches(query).Select(m => m.Value).Where(t => t.Length >= 2 && !Stop.Contains(TextUtil.Fold(t))).Distinct().ToList();
        if (toks.Count == 0) throw new ToolInputException("Give at least one author surname, optionally with a year (for example 'Sümer 2025').");
        var alt = string.Join("|", toks.Select(Regex.Escape));
        var l1 = new Regex($@"\b(?:{alt})\b[^\n]{{0,160}}?\b{year}[a-z]?\b", RegexOptions.CultureInvariant);
        var anyName = new Regex($@"\b(?:{alt})\b", RegexOptions.CultureInvariant);
        var citation = year is null ? anyName : l1;

        var a = d.Analysis;
        var entries = new List<BibliographyMatch>();
        (int Lo, int Hi)? bib = null;
        if (a is not null && a.D.Pos.ContainsKey("21.2"))
        {
            bib = a.D.Subtree("21.2");
            foreach (var e in a.Entries)
            {
                var head = TextUtil.Fold(e.Text.Length > 300 ? e.Text[..300] : e.Text);
                if (!anyName.IsMatch(head)) continue;
                if (year is not null && !Regex.IsMatch(head, $@"\b{year}[a-z]?\b")) continue;
                var tail = BackRefRe.Matches(e.Text) is { Count: > 0 } ms ? e.Text[ms[^1].Index..] : "";
                var declared = SecNumRe.Matches(tail).Select(m => m.Groups[1].Value).Distinct().Select(n =>
                {
                    bool? cited = null;
                    if (a.D.Pos.ContainsKey(n))
                    {
                        var (lo, hi) = a.D.Subtree(n);
                        if (e.Keyed) cited = a.LinesSupport(e, lo, hi);
                        else if ((year ?? YearRe.Match(head).Groups[1].Value) is { Length: > 0 } y)
                        {
                            // unkeyed entry: judge by the names in the query and the entry's own year
                            var rx = new Regex($@"\b(?:{alt})\b[^\n]{{0,160}}?\b{y}[a-z]?\b", RegexOptions.CultureInvariant);
                            cited = Enumerable.Range(lo, hi - lo).Any(i => rx.IsMatch(d.Folded[i]));
                        }
                    }
                    return new DeclaredSection(n, cited);
                }).ToList();
                entries.Add(new BibliographyMatch(e.Line + 1, e.Text.Length > 500 ? e.Text[..500] + "…" : e.Text, declared));
            }
        }

        var hits = new List<SourceHit>();
        var per = new OrderedMap<string, int>();
        var total = 0;
        for (var i = 0; i < d.Lines.Length; i++)
        {
            if (bib is { } b && i >= b.Lo && i < b.Hi) continue;      // the bibliography entries themselves are reported above
            if (!citation.IsMatch(d.Folded[i])) continue;
            total++;
            var top = d.Sections.TopLabelAt(i);
            per[top] = per.TryGetValue(top, out var c) ? c + 1 : 1;
            if (hits.Count < max)
            {
                var m = citation.Match(d.Folded[i]);
                hits.Add(new SourceHit(i + 1, d.Sections.LabelAt(i), TextSearch.Snippet(d.Lines[i], m.Index)));
            }
        }
        return new SourceReport(string.Join(" / ", shown.Count > 0 ? shown : toks), year, entries, total, hits,
            per.OrderByDescending(kv => kv.Value).Take(15).ToList(), bib is not null);
    }

    // ------------------------------------------------------------------ section
    public static SectionRefReport FindSectionReferences(LoadedDocument d, SectionNode target, bool includeSubsections, int max)
    {
        if (target.Num is null) throw new ToolInputException("Only numbered sections can be cross-referenced.");
        var num = target.Num;
        var hits = new List<SectionRefHit>();
        var per = new OrderedMap<string, int>();
        var total = 0;
        var external = 0;
        for (var i = 0; i < d.Lines.Length; i++)
        {
            if (i == target.Line) continue;
            string? kind = null;
            foreach (Match m in SectionRefRe.Matches(d.Lines[i]))
                foreach (var n in new[] { m.Groups[1].Value, m.Groups[2].Value })
                {
                    if (n.Length == 0) continue;
                    if (n == num) { kind = "direct"; break; }
                    if (includeSubsections && n.StartsWith(num + ".", StringComparison.Ordinal)) kind ??= "subsection";
                }
            if (kind is null) continue;
            var isInternal = i >= target.Line && i < target.SubtreeEnd;
            total++;
            if (!isInternal) external++;
            var top = d.Sections.TopLabelAt(i);
            if (!isInternal) per[top] = per.TryGetValue(top, out var c) ? c + 1 : 1;
            if (hits.Count < max)
            {
                var ix = d.Lines[i].IndexOf('§');
                hits.Add(new SectionRefHit(i + 1, d.Sections.LabelAt(i), kind, isInternal, TextSearch.Snippet(d.Lines[i], Math.Max(ix, 0))));
            }
        }
        return new SectionRefReport(target, total, external, hits, per.OrderByDescending(kv => kv.Value).Take(15).ToList());
    }
}
