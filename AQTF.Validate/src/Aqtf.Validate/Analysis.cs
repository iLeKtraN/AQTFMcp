using System.Text.RegularExpressions;

namespace Aqtf.Validate;

/// <summary>Everything extracted from one version of the document, plus its violation set.</summary>
public sealed class Analysis
{
    private static readonly string[] Particles = { "von", "van", "de", "der", "den", "la", "le", "du", "di", "da", "del", "of" };
    private static readonly Regex Idx1Re = new(@"^\*\*(.+?)\*\*:\s*(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex Idx4Re = new(
        @"^\*\*§(\d+)\.\s.*?\*\*\s—\s*Scripture:\s*(.*?)(?:\s\|\sSources:\s*(.*))?$", RegexOptions.CultureInvariant);
    private static readonly Regex SurnameRe = new(@"^([^,(*]+?)\s*(?:,|\()", RegexOptions.CultureInvariant);
    private static readonly Regex YearRe = new(@"\b(1[5-9]\d\d|20\d\d)([a-z])?\b", RegexOptions.CultureInvariant);
    private static readonly Regex TokRe = new(@"[^\W\d_]+", RegexOptions.CultureInvariant);
    private static readonly Regex BackRefStartRe = new(@"(Supports|Relevant to)\s+§", RegexOptions.CultureInvariant);
    private static readonly Regex SectionNumRe = new(@"§(\d+(?:\.\d+)*)", RegexOptions.CultureInvariant);
    private static readonly Regex SecRangeRe = new(@"§(\d+(?:\.\d+)*)(?:\s*[-–]\s*§?(\d+))?", RegexOptions.CultureInvariant);

    public Doc D { get; }
    /// <summary>Body references: ref → every (line, top section) where it occurs.</summary>
    public OrderedMap<Ref, List<(int Line, string? Top)>> Body { get; } = new();
    public List<(string Group, Ref Ref)> Idx1 { get; } = new();
    public OrderedMap<string, List<Ref>> Idx4 { get; } = new();
    public List<(string Where, string Token)> Unparsed { get; } = new();
    public List<BibEntry> Entries { get; } = new();
    /// <summary>rel → (key → violation).</summary>
    public Dictionary<string, OrderedMap<string, Violation>> V { get; }

    private readonly string?[] _fold;

    public Analysis(string text)
    {
        D = new Doc(text);
        var L = D.L;
        _fold = new string?[L.Length];

        for (var i = D.B0; i < D.B1; i++)
            foreach (var r in Scripture.BodyRefs(L[i]))
                Body.GetOrAdd(r, () => new()).Add((i, D.TopOf(i)));

        // §21.1
        var (a, b) = D.Subtree("21.1");
        for (var i = a + 1; i < b; i++)
        {
            var m = Idx1Re.Match(L[i]);
            if (!m.Success) continue;
            var (refs, bad) = Scripture.ParseIndex(m.Groups[2].Value);
            foreach (var r in refs) Idx1.Add((m.Groups[1].Value, r));
            foreach (var t in bad) Unparsed.Add(("21.1/" + m.Groups[1].Value, t));
        }

        // §21.4
        (a, b) = D.Subtree("21.4");
        for (var i = a + 1; i < b; i++)
        {
            var m = Idx4Re.Match(L[i]);
            if (!m.Success) continue;
            var (refs, bad) = Scripture.ParseIndex(m.Groups[2].Value);
            Idx4[m.Groups[1].Value] = refs;
            foreach (var t in bad) Unparsed.Add(("21.4/§" + m.Groups[1].Value, t));
        }

        // §21.2
        (a, b) = D.Subtree("21.2");
        for (var i = a + 1; i < b; i++)
        {
            var l = L[i];
            if (!l.StartsWith("- ", StringComparison.Ordinal)) continue;
            var e = new BibEntry { Line = i, Text = l };
            var body = l[2..];
            var m = body.StartsWith('*') ? Match.Empty : SurnameRe.Match(body);
            var ym = YearRe.Match(body.Length > 300 ? body[..300] : body);
            if (m.Success && ym.Success)
            {
                var sn = m.Groups[1].Value.Trim();
                var toks = TokRe.Matches(TextUtil.Fold(sn)).Select(t => t.Value)
                    .Where(t => t.Length >= 3 && !Particles.Contains(t)).ToList();
                if (toks.Count > 0)
                {
                    e.Keyed = true;
                    e.Surname = sn;
                    e.Year = ym.Groups[1].Value;
                    e.Key = $"{TextUtil.Fold(sn)}|{ym.Groups[1].Value}{(ym.Groups[2].Success ? ym.Groups[2].Value : "")}";
                    e.Toks = toks;
                }
            }
            if (e.Keyed) e.Label = e.Key;
            else { var f = TextUtil.Fold(body); e.Label = f.Length > 40 ? f[..40] : f; }
            Entries.Add(e);
        }
        foreach (var e in Entries.Where(x => x.Keyed))
        {
            var alt = string.Join("|", e.Toks.Select(Regex.Escape));
            e.Support = new Regex($@"\b(?:{alt})\b[^\n]{{0,160}}?\b{e.Year}[a-z]?\b", RegexOptions.CultureInvariant);
            var surnameOnly = new Regex($@"\b(?:{alt})\b", RegexOptions.CultureInvariant);
            for (var i = D.B0; i < D.B1; i++)
            {
                var f = FoldLine(i);
                if (e.Support.IsMatch(f)) e.L1.Add(i);
                if (!e.L2 && surnameOnly.IsMatch(f)) e.L2 = true;
            }
        }

        V = ComputeViolations();
    }

    private string FoldLine(int i) => _fold[i] ??= TextUtil.Fold(D.L[i]);

    /// <summary>True when some line in [lo, hi) cites the entry's source at Level 1 (surname within 160 chars of the year).</summary>
    public bool LinesSupport(BibEntry e, int lo, int hi)
    {
        for (var i = lo; i < hi; i++)
            if (e.Support!.IsMatch(FoldLine(i))) return true;
        return false;
    }

    private static void Add(Dictionary<string, OrderedMap<string, Violation>> v, Violation x) =>
        (v.TryGetValue(x.Rel, out var m) ? m : v[x.Rel] = new())[x.Key] = x;

    private Dictionary<string, OrderedMap<string, Violation>> ComputeViolations()
    {
        var d = D;
        var V = new Dictionary<string, OrderedMap<string, Violation>>(StringComparer.Ordinal);
        var idx1 = Idx1.Select(x => x.Ref).ToList();
        var bodyList = Body.Keys.ToList();

        // V201: body → §21.1
        foreach (var (r, occ) in Body)
            if (!Scripture.Covered(r, idx1))
                Add(V, new Violation
                {
                    Rel = "V201", Key = $"V201|{Scripture.Format(r)}",
                    Msg = $"{Scripture.Format(r)} is cited in the body but not covered by §21.1",
                    Line = occ[0].Line + 1, Section = occ[0].Top,
                });

        // V202: body → §21.4 (roster sections only)
        foreach (var (r, occ) in Body)
            foreach (var sec in occ.Select(o => o.Top).Where(s => s is not null).Distinct())
                if (Idx4.TryGetValue(sec!, out var secRefs) && !Scripture.Covered(r, secRefs))
                {
                    var ln = occ.First(o => o.Top == sec).Line;
                    Add(V, new Violation
                    {
                        Rel = "V202", Key = $"V202|§{sec}|{Scripture.Format(r)}",
                        Msg = $"{Scripture.Format(r)} is cited in §{sec} but not covered by §21.4's §{sec} line",
                        Line = ln + 1, Section = sec,
                    });
                }

        // V203: index → body (overlap)
        foreach (var (g, r) in Idx1)
            if (!bodyList.Any(b => Scripture.Overlaps(r, b)))
                Add(V, new Violation
                {
                    Rel = "V203", Key = $"V203|21.1|{g}|{Scripture.Format(r)}",
                    Msg = $"§21.1 '{g}' lists {Scripture.Format(r)} with no overlapping body citation",
                    Ref = r, Where = "21.1",
                });
        foreach (var (n, refs) in Idx4)
        {
            if (!d.Pos.ContainsKey(n)) continue;
            var (lo, hi) = d.Subtree(n);
            var secRefs = Body.Where(kv => kv.Value.Any(o => o.Line >= lo && o.Line < hi)).Select(kv => kv.Key).ToList();
            foreach (var r in refs)
                if (!secRefs.Any(b => Scripture.Overlaps(r, b)))
                    Add(V, new Violation
                    {
                        Rel = "V203", Key = $"V203|21.4|§{n}|{Scripture.Format(r)}",
                        Msg = $"§21.4 §{n} lists {Scripture.Format(r)} with no overlapping citation in §{n}",
                        Ref = r, Where = $"21.4/§{n}", Section = n,
                    });
        }

        // V204: redundancy inside one group / one line
        var groups = new OrderedMap<(string Where, string G), List<Ref>>();
        foreach (var (g, r) in Idx1) groups.GetOrAdd(("21.1", g), () => new()).Add(r);
        foreach (var (n, refs) in Idx4) groups[("21.4", "§" + n)] = new List<Ref>(refs);
        foreach (var ((where, g), refs) in groups)
        {
            var seen = new HashSet<Ref>();
            foreach (var a in refs)
            {
                if (seen.Contains(a))
                    Add(V, new Violation
                    {
                        Rel = "V204", Key = $"V204|{where}|{g}|{Scripture.Format(a)}|dup",
                        Msg = $"{where} {g}: {Scripture.Format(a)} listed twice",
                    });
                seen.Add(a);
            }
            var distinct = refs.Distinct().ToList();
            foreach (var a in distinct)
                if (distinct.Any(b => b != a && Scripture.Contains(a, b)))
                    Add(V, new Violation
                    {
                        Rel = "V204", Key = $"V204|{where}|{g}|{Scripture.Format(a)}",
                        Msg = $"{where} {g}: {Scripture.Format(a)} is contained by another entry in the same list",
                    });
        }

        // V205: unparsed index tokens
        foreach (var (where, t) in Unparsed)
            Add(V, new Violation { Rel = "V205", Key = $"V205|{where}|{t}", Msg = $"unparsed token in {where}: {TextUtil.PyRepr(t)}" });

        // V211 / V212: bibliography
        foreach (var e in Entries)
        {
            if (e.Keyed && e.L1.Count == 0)
                Add(V, new Violation
                {
                    Rel = "V211", Key = $"V211|{e.Key}",
                    Msg = $"§21.2 entry {e.Surname} ({e.Year}) has no Level 1 body support",
                    Line = e.Line + 1, Level2 = e.L2,
                });

            var ms = BackRefStartRe.Matches(e.Text);
            if (ms.Count == 0)
            {
                Add(V, new Violation
                {
                    Rel = "V212", Key = $"V212|{e.Label}|missing",
                    Msg = $"§21.2 entry {e.Label} has no Supports/Relevant-to back-reference", Line = e.Line + 1,
                });
                continue;
            }
            foreach (Match nm in SectionNumRe.Matches(e.Text[ms[^1].Index..]))
            {
                var n = nm.Groups[1].Value;
                if (!d.Pos.ContainsKey(n))
                    Add(V, new Violation
                    {
                        Rel = "V212", Key = $"V212|{e.Label}|nosuch|§{n}",
                        Msg = $"{e.Label}: back-reference §{n} does not exist", Line = e.Line + 1,
                    });
                else if (e.Keyed && !LinesSupport(e, d.Subtree(n).Lo, d.Subtree(n).Hi))
                    Add(V, new Violation
                    {
                        Rel = "V212", Key = $"V212|{e.Label}|uncited|§{n}",
                        Msg = $"{e.Label}: §{n} does not cite this source", Line = e.Line + 1,
                    });
            }
        }

        // V301: section references that resolve to no heading
        var bad = new OrderedMap<string, List<int>>();
        for (var i = d.B0; i < d.B1; i++)
            foreach (Match m in SecRangeRe.Matches(d.L[i]))
            {
                var ends = new List<string> { m.Groups[1].Value };
                if (m.Groups[2].Success) ends.Add(m.Groups[2].Value);
                foreach (var t in ends)
                    if (!d.Pos.ContainsKey(t)) bad.GetOrAdd(t, () => new()).Add(i + 1);
            }
        foreach (var (t, lines) in bad)
            Add(V, new Violation
            {
                Rel = "V301", Key = $"V301|§{t}", Msg = $"§{t} is referenced but no such heading exists", Line = lines[0],
            });

        return V;
    }
}
