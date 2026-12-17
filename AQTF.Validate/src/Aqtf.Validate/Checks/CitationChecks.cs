using System.Text.RegularExpressions;

namespace Aqtf.Validate.Checks;

/// <summary>V210 source_to_bibliography, V213 key_ambiguity, V302 compression_impact.</summary>
public static class CitationChecks
{
    private const string Name = @"\p{Lu}[\p{L}'’\-]+";
    private const string Names = Name + @"(?:(?:,\s+and\s+|,\s+|\s+and\s+|\s+&\s+)" + Name + ")*";
    private const string Year = @"(?:1[5-9]|20)\d\d[a-z]?";
    private static readonly Regex InlineRe = new($@"(?<names>{Names})(?:\s+et\s+al\.?)?\s+\((?<y>{Year})\)", RegexOptions.CultureInvariant);
    private static readonly Regex ParenRe = new(@"\(([^()]*)\)", RegexOptions.CultureInvariant);
    private static readonly Regex PieceRe = new($@"^\s*(?:(?:e\.g\.|see|cf\.|also)[,.]?\s+)?(?<names>{Names})(?:\s+et\s+al\.?)?,?\s+(?<y>{Year})\b", RegexOptions.CultureInvariant);
    private static readonly Regex SecTokRe = new(@"§(\d+(?:\.\d+)*)", RegexOptions.CultureInvariant);

    public sealed record Candidate(string Surname, string Year, int Line, string Shown)
    {
        public string Key => $"{TextUtil.Fold(Surname)}|{Year}";
    }

    public static List<Candidate> Candidates(Analysis a)
    {
        var res = new List<Candidate>();
        for (var i = a.D.B0; i < a.D.B1; i++)
        {
            var l = a.D.L[i];
            foreach (Match m in InlineRe.Matches(l)) Add(res, m, i);
            foreach (Match p in ParenRe.Matches(l))
                foreach (var piece in p.Groups[1].Value.Split(';'))
                {
                    var m = PieceRe.Match(piece);
                    if (m.Success) Add(res, m, i);
                }
        }
        return res;
    }

    private static void Add(List<Candidate> res, Match m, int line)
    {
        var first = Regex.Replace(Regex.Match(m.Groups["names"].Value, Name).Value, @"['’]s$", "");
        if (Generic.Contains(first, StringComparer.Ordinal)) return;
        res.Add(new Candidate(first, m.Groups["y"].Value, line + 1, $"{first} ({m.Groups["y"].Value})"));
    }

    private static readonly Regex EntryHeadRe = new(@"^-\s+(?<n>\p{L}[\p{L}'’\-]*(?:\s+\p{L}[\p{L}'’\-]*)*?)\s*[,(]", RegexOptions.CultureInvariant);
    private static readonly Regex EntryYearRe = new(@"\b(?<y>(?:1[5-9]|20)\d\d)(?<s>[a-z])?\b", RegexOptions.CultureInvariant);
    private static readonly string[] Generic = { "University", "Update", "Principle", "Institute", "College", "Society", "Press", "Journal", "Project", "Theory" };

    /// <summary>Entries by (folded surname words, year, suffix), including short-surname entries the engine does not key (for example "Li", "Ho").</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Analysis, List<(HashSet<string> Names, string Year, string Suffix, BibEntry E)>> HeadCache = new();

    private static List<(HashSet<string> Names, string Year, string Suffix, BibEntry E)> Heads(Analysis a) => HeadCache.GetValue(a, x =>
    {
        var res = new List<(HashSet<string>, string, string, BibEntry)>();
        foreach (var e in x.Entries)
        {
            var m = EntryHeadRe.Match(e.Text);
            var ym = EntryYearRe.Match(e.Text.Length > 300 ? e.Text[..300] : e.Text);
            if (!m.Success || !ym.Success) continue;
            var words = Regex.Matches(TextUtil.Fold(m.Groups["n"].Value), @"[^\W\d_]+").Select(w => w.Value).ToHashSet(StringComparer.Ordinal);
            res.Add((words, ym.Groups["y"].Value, ym.Groups["s"].Success ? ym.Groups["s"].Value : "", e));
        }
        return res;
    });

    private static IEnumerable<BibEntry> Resolve(Analysis a, Candidate c)
    {
        var fs = TextUtil.Fold(c.Surname);
        var suffix = char.IsLetter(c.Year[^1]) ? c.Year[^1].ToString() : "";
        var year = suffix.Length > 0 ? c.Year[..^1] : c.Year;
        return Heads(a).Where(h => h.Names.Contains(fs) && h.Year == year && (suffix.Length == 0 || h.Suffix == suffix)).Select(h => h.E);
    }

    private static Finding F(string check, string name, Severity sev, string code, string msg, string key, int? line = null, string? evidence = null) =>
        new() { Check = check, Name = name, Severity = sev, Code = code, Message = msg, Key = key, Line = line, Evidence = evidence };

    public static IEnumerable<Finding> Run(CheckInput c)
    {
        foreach (var f in SourceToBibliography(c)) yield return f;
        foreach (var f in KeyAmbiguity(c)) yield return f;
        foreach (var f in CompressionImpact(c)) yield return f;
    }

    // ---------------------------------------------------------------- V210
    private static List<Finding> Unresolved(Analysis a) => Candidates(a)
        .Where(cand => !Resolve(a, cand).Any())
        .GroupBy(cand => cand.Key)
        .Select(g => F("V210", "source_to_bibliography", Severity.Fail, "UNRESOLVED_CITATION",
            $"body cites '{g.First().Shown}' (candidate) but §21.2 has no entry for it", "cand:" + g.Key, g.First().Line))
        .ToList();

    private static IEnumerable<Finding> SourceToBibliography(CheckInput c) =>
        FindingSets.Diff(Unresolved(c.Baseline), Unresolved(c.Target), Severity.Fail, Severity.Warn, c.Scope);

    // ---------------------------------------------------------------- V213
    private static IEnumerable<string> Collisions(Analysis a) => a.Entries.Where(e => e.Keyed).GroupBy(e => e.Key).Where(g => g.Count() > 1).Select(g => g.Key);

    private static IEnumerable<Finding> KeyAmbiguity(CheckInput c)
    {
        var before = new HashSet<string>(Collisions(c.Baseline), StringComparer.Ordinal);
        var now = Collisions(c.Target).ToList();
        foreach (var k in now)
        {
            if (before.Contains(k)) { yield return F("V213", "key_ambiguity", Severity.Info, "COLLISION", $"bibliography key {k} is shared by more than one entry", "collision:" + k).AsInherited(Severity.Info); continue; }
            yield return F("V213", "key_ambiguity", Severity.Warn, "NEW_COLLISION", $"a new bibliography entry shares the key {k} with an existing one; add an a/b suffix to both", "collision:" + k);
        }
        var oldCites = new HashSet<string>(Candidates(c.Baseline).Select(x => x.Key), StringComparer.Ordinal);
        var collided = new HashSet<string>(now, StringComparer.Ordinal);
        foreach (var cand in Candidates(c.Target).Where(x => !oldCites.Contains(x.Key) && !char.IsLetter(x.Year[^1])).GroupBy(x => x.Key).Select(g => g.First()))
        {
            var hits = Resolve(c.Target, cand).ToList();
            if (hits.Count > 1)
                yield return F("V213", "key_ambiguity", Severity.Warn, "AMBIGUOUS_CITATION", $"new citation '{cand.Shown}' matches {Math.Max(hits.Count, 2)} bibliography entries; use an a/b suffix", "cite:" + cand.Key, cand.Line);
        }
    }

    // ---------------------------------------------------------------- V302
    private static int Words(Analysis a, int lo, int hi)
    {
        var n = 0;
        for (var i = lo; i < hi; i++)
            n += Regex.Matches(a.D.L[i], @"\S+").Count;
        return n;
    }

    private static IEnumerable<Finding> CompressionImpact(CheckInput c)
    {
        var b = StructureChecks.HeadingSet(c.Baseline);
        var t = StructureChecks.HeadingSet(c.Target);
        foreach (var (numTitle, num) in b.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var (blo, bhi) = c.Baseline.D.Subtree(num);
            var before = Words(c.Baseline, blo, bhi);
            string code, what;
            int after;
            if (t.ContainsKey(numTitle))
            {
                var (tlo, thi) = c.Target.D.Subtree(num);
                after = Words(c.Target, tlo, thi);
                if (before < 50 || after >= before * 0.75) continue;
                code = "COMPRESSED";
                what = $"§{num} shrank from {before} to {after} words ({100 - 100 * after / before}% fewer)";
            }
            else
            {
                after = 0;
                var title = numTitle[(numTitle.IndexOf(' ') + 1)..];
                var moved = t.Keys.FirstOrDefault(k => k[(k.IndexOf(' ') + 1)..] == title);
                code = moved is null ? "REMOVED" : "RENUMBERED";
                what = moved is null ? $"heading §{numTitle} was removed or renamed" : $"heading '{title}' moved from §{num} to §{t[moved]}";
            }

            var inbound = new List<int>();
            var in20 = 0;
            var (s20lo, s20hi) = c.Target.D.Pos.ContainsKey("20") ? c.Target.D.Subtree("20") : (-1, -1);
            for (var i = 0; i < c.Target.D.L.Length; i++)
                foreach (Match m in SecTokRe.Matches(c.Target.D.L[i]))
                {
                    var tok = m.Groups[1].Value;
                    if (tok != num && !tok.StartsWith(num + ".", StringComparison.Ordinal)) continue;
                    inbound.Add(i + 1);
                    if (i >= s20lo && i < s20hi) in20++;
                    break;
                }

            var lost = c.Baseline.Body
                .Where(kv => kv.Value.All(o => o.Line >= blo && o.Line < bhi) && !c.Target.Body.Keys.Any(r => Scripture.Overlaps(r, kv.Key)))
                .Select(kv => Scripture.Format(kv.Key)).Take(8).ToList();
            var msg = $"{what}; {inbound.Count} line(s) in the staged framework cite it by §" +
                      (inbound.Count > 0 ? $" (e.g. lines {string.Join(", ", inbound.Take(6))}{(in20 > 0 ? $"; {in20} in §20" : "")})" : "") +
                      (lost.Count > 0 ? $"; citations whose only body support sat there: {string.Join(", ", lost)}" : "");
            yield return F("V302", "compression_impact", Severity.Warn, code, msg, "compress:" + numTitle, blo + 1,
                evidence: $"{before}>{after}|{inbound.Count}|{string.Join(",", lost)}");
        }
    }
}
