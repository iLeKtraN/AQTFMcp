using System.Text;
using System.Text.RegularExpressions;

namespace Aqtf.Validate.Checks;

/// <summary>V001 encoding, V101 headings, V102 toc, V103 index_roster, V104 markers, V105 posit_count, V601 version_markers.</summary>
public static class StructureChecks
{
    private static readonly Regex MarkerTailRe = new(@"\s*\*\((.*)\)\*\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex HeaderVersionRe = new(@"^\*\*Version (\d+)\.(\d+)\b(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex FooterRe = new(@"^\*\*End of Framework Document — Version (\d+)\.(\d+)\*\*\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex AnyVersionRe = new(@"\bVersion\s+\d+\.\d+", RegexOptions.CultureInvariant);
    private static readonly Regex Idx4TitleRe = new(@"^\*\*§(\d+)\.\s(.*?)\*\*\s—", RegexOptions.CultureInvariant);
    private static readonly Regex RosterRe = new(@"§(\d+)\s*[-–—]\s*§?(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex CanonicalMarkerRe = new(@"\*\((?:Reasoned Inference|Speculative(?: — [^)]*)?)\)\*", RegexOptions.CultureInvariant);
    private static readonly Regex MarkerLikeRe = new(@"\*\(\s*(?:Reasoned|Speculat|Inferen)[^)]*\)\*|\((?:Reasoned Inference|Speculative)\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16,
        ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20, ["twenty-one"] = 21, ["twenty-two"] = 22,
    };

    public static string HeadingTitle(Heading h) => MarkerTailRe.Replace(FindingSets.StripNumber(h.Title), "").Trim();
    public static string? HeadingMarker(Heading h) => MarkerTailRe.Match(h.Title) is { Success: true } m ? "*(" + m.Groups[1].Value + ")*" : null;

    private static Finding F(string check, string name, Severity sev, string code, string msg, string key, int? line = null,
        string? section = null, string? evidence = null, string? cause = null) =>
        new() { Check = check, Name = name, Severity = sev, Code = code, Message = msg, Key = key, Line = line, Section = section, Evidence = evidence, Cause = cause };

    public static IEnumerable<Finding> Run(CheckInput c)
    {
        foreach (var f in Encoding_(c)) yield return f;
        foreach (var f in Headings(c)) yield return f;
        foreach (var f in Toc(c)) yield return f;
        foreach (var f in Roster(c)) yield return f;
        foreach (var f in Markers(c)) yield return f;
        foreach (var f in PositCount(c)) yield return f;
        foreach (var f in VersionMarkers(c)) yield return f;
    }

    // ---------------------------------------------------------------- V001
    private static IEnumerable<Finding> Encoding_(CheckInput c)
    {
        const string id = "V001", nm = "encoding";
        if (c.TargetFacts.HadBom && !c.BaselineFacts.HadBom)
            yield return F(id, nm, Severity.Fail, "BOM", "target begins with a UTF-8 byte-order mark", "bom");
        if (c.TargetFacts.InvalidUtf8 && !c.BaselineFacts.InvalidUtf8)
            yield return F(id, nm, Severity.Fail, "INVALID_UTF8", "target is not valid UTF-8", "utf8");
        if (c.TargetFacts.HasCr != c.BaselineFacts.HasCr || (c.TargetText.Contains('\r') && !c.BaselineText.Contains('\r')))
            yield return F(id, nm, Severity.Fail, "LINE_ENDINGS", "line endings differ from the baseline (the framework uses LF)", "eol");

        var bt = c.BaselineText.Split('\n');
        var tt = c.TargetText.Split('\n');
        var baseTabs = bt.Count(l => l.Contains('\t'));
        var tgtTabs = tt.Count(l => l.Contains('\t'));
        if (tgtTabs > baseTabs)
            yield return F(id, nm, Severity.Fail, "TABS", $"{tgtTabs - baseTabs} line(s) with a tab character introduced", "tabs",
                evidence: (tgtTabs - baseTabs).ToString());

        var baseNfd = new HashSet<string>(bt.Where(IsNotNfc), StringComparer.Ordinal);
        for (var i = 0; i < tt.Length; i++)
        {
            if (!IsNotNfc(tt[i]) || baseNfd.Contains(tt[i])) continue;
            var at = FirstNonNfc(tt[i]);
            yield return F(id, nm, Severity.Fail, "NFD", $"decomposed (non-NFC) text introduced near {Escape(tt[i], at)}; name matching would silently break",
                "nfd:" + tt[i], line: i + 1, evidence: tt[i]);
        }
    }

    private static bool IsNotNfc(string s) => !s.IsNormalized(NormalizationForm.FormC);

    private static int FirstNonNfc(string s)
    {
        for (var i = 1; i <= s.Length; i++)
            if (!s[..i].IsNormalized(NormalizationForm.FormC)) return i - 1;
        return 0;
    }

    private static string Escape(string s, int at)
    {
        var from = Math.Max(0, at - 6);
        var piece = s.Substring(from, Math.Min(14, s.Length - from));
        var sb = new StringBuilder("'");
        foreach (var ch in piece) sb.Append(ch < 0x300 || ch > 0x36F ? ch.ToString() : $"\\u{(int)ch:x4}");
        return sb.Append('\'').ToString();
    }

    // ---------------------------------------------------------------- V101
    private static (List<Finding> Structural, Dictionary<string, string> Set) Shape(Analysis a)
    {
        var res = new List<Finding>();
        var set = new Dictionary<string, string>(StringComparer.Ordinal);       // "num title" → num
        var last = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var topTitles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var h in a.D.H.Where(x => x.Num is not null))
        {
            var num = h.Num!;
            var parts = num.Split('.');
            var parent = parts.Length == 1 ? "" : string.Join('.', parts[..^1]);
            var idx = int.Parse(parts[^1]);
            set[$"{num} {HeadingTitle(h)}"] = num;
            var sec = h.Level == 2 ? num : null;
            if (!seen.Add(num))
                res.Add(F("V101", "headings", Severity.Fail, "DUPLICATE_HEADING", $"heading number {num} appears more than once", "dup:" + num, h.Line + 1));
            else
            {
                var expected = last.TryGetValue(parent, out var p) ? p + 1 : 1;
                if (idx != expected)
                    res.Add(F("V101", "headings", Severity.Fail, "NUMBERING_GAP",
                        $"heading {num} follows {(expected == 1 ? "no earlier sibling" : parent.Length == 0 ? $"§{expected - 1}" : $"{parent}.{expected - 1}")}; expected {(parent.Length == 0 ? "" : parent + ".")}{expected}",
                        "seq:" + num, h.Line + 1));
                last[parent] = idx;
            }
            if (h.Level != parts.Length + 1)
                res.Add(F("V101", "headings", Severity.Warn, "LEVEL_DEPTH", $"heading {num} is level {h.Level} but has {parts.Length} number part(s)", "level:" + num, h.Line + 1));
            if (h.Level == 2)
            {
                var t = HeadingTitle(h).Replace(":", "");
                if (topTitles.TryGetValue(t, out var other))
                    res.Add(F("V101", "headings", Severity.Fail, "DUPLICATE_TOP_TITLE", $"top-level headings §{other} and §{num} are identical once colons are removed; wiki-link anchors would collide", "toptitle:" + t, h.Line + 1));
                else topTitles[t] = num;
            }
            _ = sec;
        }
        return (res, set);
    }

    internal static Dictionary<string, string> HeadingSet(Analysis a) => Shape(a).Set;

    private static bool Matches(string declared, string numTitle)
    {
        var d = declared.Trim().TrimStart('§').Trim();
        if (string.Equals(d, numTitle, StringComparison.Ordinal)) return true;
        var space = numTitle.IndexOf(' ');
        return string.Equals(d, numTitle[(space + 1)..], StringComparison.Ordinal);
    }

    private static IEnumerable<Finding> Headings(CheckInput c)
    {
        var (bs, bset) = Shape(c.Baseline);
        var (ts, tset) = Shape(c.Target);
        var sev = (Func<Finding, Severity>)(f => f.Severity);
        foreach (var f in FindingSets.Diff(bs.Where(x => x.Severity == Severity.Fail), ts.Where(x => x.Severity == Severity.Fail), Severity.Fail, Severity.Info, c.Scope)) yield return f;
        foreach (var f in FindingSets.Diff(bs.Where(x => x.Severity == Severity.Warn), ts.Where(x => x.Severity == Severity.Warn), Severity.Warn, Severity.Info, c.Scope)) yield return f;
        _ = sev;

        var added = tset.Keys.Where(k => !bset.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var removed = bset.Keys.Where(k => !tset.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var e = c.Expect;
        if (!e.DeclaresHeadings)
        {
            if (added.Count + removed.Count > 0)
                yield return F("V101", "headings", Severity.Info, "HEADINGS_CHANGED_UNDECLARED",
                    $"{added.Count} heading(s) added, {removed.Count} removed or renamed; declare them with headingsAdded / headingsRemoved / headingsRenamed to have V101 enforce them",
                    "undeclared-summary", evidence: string.Join("|", added.Concat(removed)));
            yield break;
        }

        var declAdd = (e.HeadingsAdded ?? []).ToList();
        var declRem = (e.HeadingsRemoved ?? []).ToList();
        var ren = (e.HeadingsRenamed ?? []).ToList();
        foreach (var k in added)
            if (!declAdd.Any(d => Matches(d, k)) && !ren.Any(r => Matches(r.To, k)))
                yield return F("V101", "headings", Severity.Fail, "UNDECLARED_HEADING_ADDED", $"heading added but not declared: {k}", "add:" + k, Line(c.Target, k));
        foreach (var k in removed)
            if (!declRem.Any(d => Matches(d, k)) && !ren.Any(r => Matches(r.From, k)))
                yield return F("V101", "headings", Severity.Fail, "UNDECLARED_HEADING_REMOVED", $"heading removed or renamed but not declared: {k}", "rem:" + k, Line(c.Baseline, k));
        foreach (var d in declAdd)
            if (!added.Any(k => Matches(d, k)))
                yield return F("V101", "headings", Severity.Fail, "DECLARED_ADD_ABSENT", $"declared as added but no such heading was added: {d}", "decl-add:" + d);
        foreach (var d in declRem)
            if (!removed.Any(k => Matches(d, k)))
                yield return F("V101", "headings", Severity.Fail, "DECLARED_REMOVE_ABSENT", $"declared as removed but no such heading was removed: {d}", "decl-rem:" + d);
        foreach (var (from, to) in ren)
        {
            if (!removed.Any(k => Matches(from, k)) || !added.Any(k => Matches(to, k)))
                yield return F("V101", "headings", Severity.Fail, "DECLARED_RENAME_ABSENT", $"declared rename did not happen: {from} → {to}", "decl-ren:" + from + ">" + to);
        }
    }

    private static int? Line(Analysis a, string numTitle)
    {
        var h = a.D.H.FirstOrDefault(x => x.Num is not null && $"{x.Num} {HeadingTitle(x)}" == numTitle);
        return h is null ? null : h.Line + 1;
    }

    // ---------------------------------------------------------------- V102
    private static List<Finding> TocViolations(Analysis a)
    {
        var res = new List<Finding>();
        var L = a.D.L;
        var start = Array.FindIndex(L, l => l.Trim() == "## Table of Contents");
        if (start < 0)
        {
            res.Add(F("V102", "toc", Severity.Fail, "NO_TOC", "no '## Table of Contents' heading", "toc-missing"));
            return res;
        }
        var end = start + 1;
        while (end < L.Length && L[end].Trim() != "---") end++;
        var actual = L[(start + 1)..end].Where(l => l.Trim().Length > 0).Select(l => l.TrimEnd()).ToList();
        var expected = new List<string> { "- [[#Preface]]" };
        foreach (var h in a.D.H.Where(x => x.Level == 2 && x.Num is not null))
        {
            var t = HeadingTitle(h);
            expected.Add($"{h.Num}. [[#{h.Num}. {t.Replace(":", "")}|{t}]]");
        }
        foreach (var m in expected.Except(actual, StringComparer.Ordinal))
            res.Add(F("V102", "toc", Severity.Fail, "TOC_MISSING", $"missing or wrong TOC line: {m}", "toc-missing:" + m, start + 1));
        foreach (var x in actual.Except(expected, StringComparer.Ordinal))
            res.Add(F("V102", "toc", Severity.Fail, "TOC_EXTRA", $"unexpected TOC line: {x}", "toc-extra:" + x, start + 1));
        if (res.Count == 0 && !expected.SequenceEqual(actual, StringComparer.Ordinal))
            res.Add(F("V102", "toc", Severity.Fail, "TOC_ORDER", "TOC lines are in a different order from the headings", "toc-order", start + 1));
        return res;
    }

    private static IEnumerable<Finding> Toc(CheckInput c) =>
        FindingSets.Diff(TocViolations(c.Baseline), TocViolations(c.Target), Severity.Fail, Severity.Info, c.Scope);

    // ---------------------------------------------------------------- V103
    private static (int Lo, int Hi)? RosterOf(Analysis a)
    {
        var (s, e) = a.D.Subtree("21.4");
        for (var i = s + 1; i < e && !a.D.L[i].StartsWith("**§", StringComparison.Ordinal); i++)
        {
            var m = RosterRe.Match(a.D.L[i]);
            if (m.Success) return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        }
        return null;
    }

    private static List<Finding> RosterViolations(Analysis a, (int Lo, int Hi) roster)
    {
        var res = new List<Finding>();
        var d = a.D;
        var order = new[] { "21.1", "21.2", "21.3", "21.4" };
        var lines = order.Select(n => d.Pos.TryGetValue(n, out var p) ? p.Line : -1).ToList();
        for (var i = 0; i < order.Length; i++)
            if (lines[i] < 0) res.Add(F("V103", "index_roster", Severity.Fail, "SECTION_MISSING", $"§{order[i]} is missing", "missing:" + order[i]));
        var present = lines.Where(x => x >= 0).ToList();
        if (!present.SequenceEqual(present.OrderBy(x => x)))
            res.Add(F("V103", "index_roster", Severity.Fail, "SECTION_ORDER", "§21.1–§21.4 are not in order", "order"));

        var (s, e) = d.Subtree("21.4");
        var titles = new Dictionary<int, (string Title, int Line)>();
        for (var i = s + 1; i < e; i++)
        {
            var m = Idx4TitleRe.Match(d.L[i]);
            if (m.Success) titles[int.Parse(m.Groups[1].Value)] = (m.Groups[2].Value.Trim(), i + 1);
        }
        foreach (var h in d.H.Where(x => x.Level == 2 && x.Num is not null))
        {
            var n = int.Parse(h.Num!);
            if (n < roster.Lo || n > roster.Hi) continue;
            if (!titles.TryGetValue(n, out var t))
                res.Add(F("V103", "index_roster", Severity.Fail, "ROSTER_LINE_MISSING", $"§{n} is in the §21.4 roster (§{roster.Lo}–§{roster.Hi}) but has no §21.4 line", "line-missing:" + n, h.Line + 1));
            else if (!string.Equals(t.Title, HeadingTitle(h), StringComparison.Ordinal))
                res.Add(F("V103", "index_roster", Severity.Fail, "ROSTER_TITLE", $"§21.4 line for §{n} is titled '{t.Title}' but the heading is '{HeadingTitle(h)}'", "title:" + n, t.Line));
        }
        foreach (var (n, t) in titles)
            if (!d.Pos.ContainsKey(n.ToString()))
                res.Add(F("V103", "index_roster", Severity.Fail, "ROSTER_LINE_ORPHAN", $"§21.4 has a line for §{n}, which does not exist", "line-orphan:" + n, t.Line));
        return res;
    }

    private static IEnumerable<Finding> Roster(CheckInput c)
    {
        if (RosterOf(c.Baseline) is not { } roster)
        {
            yield return F("V103", "index_roster", Severity.Error, "NO_ROSTER", "the baseline §21.4 introduction does not declare its roster (for example '§2-§18')", "no-roster");
            yield break;
        }
        foreach (var f in FindingSets.Diff(RosterViolations(c.Baseline, roster), RosterViolations(c.Target, roster), Severity.Fail, Severity.Info, c.Scope)) yield return f;
    }

    // ---------------------------------------------------------------- V104
    private static List<Finding> NonCanonical(Analysis a)
    {
        var res = new List<Finding>();
        for (var i = 0; i < a.D.L.Length; i++)
        {
            if (i < a.D.B0 && i < 30) continue;
            if (i >= a.D.B1) break;
            var l = a.D.L[i];
            var stripped = CanonicalMarkerRe.Replace(l, "");
            foreach (Match m in MarkerLikeRe.Matches(stripped))
                res.Add(F("V104", "markers", Severity.Warn, "NONCANONICAL_MARKER", $"non-canonical marker form {m.Value.Trim()}", "variant:" + m.Value.Trim() + "|" + l, i + 1, evidence: l));
        }
        return res;
    }

    private static IEnumerable<Finding> Markers(CheckInput c)
    {
        foreach (var f in FindingSets.Diff(NonCanonical(c.Baseline), NonCanonical(c.Target), Severity.Warn, Severity.Info, c.Scope)) yield return f;

        Dictionary<string, string?> Map(Analysis a) => a.D.H.Where(h => h.Num is not null).GroupBy(HeadingTitle)
            .ToDictionary(g => g.Key, g => HeadingMarker(g.First()), StringComparer.Ordinal);
        var b = Map(c.Baseline);
        var t = Map(c.Target);
        foreach (var (title, old) in b)
        {
            if (old is null || !t.TryGetValue(title, out var now)) continue;
            if (now != old)
                yield return F("V104", "markers", Severity.Warn, "MARKER_CHANGED",
                    now is null ? $"marker {old} removed from heading '{title}'; this changes its epistemic status" : $"marker on heading '{title}' changed from {old} to {now}",
                    "marker-changed:" + title, evidence: old + ">" + now);
        }
        foreach (var (title, now) in t)
            if (now is not null && b.TryGetValue(title, out var old) && old is null)
                yield return F("V104", "markers", Severity.Info, "MARKER_ADDED", $"marker {now} added to heading '{title}'", "marker-added:" + title);
    }

    // ---------------------------------------------------------------- V105
    private static IEnumerable<Finding> PositCount(CheckInput c)
    {
        const string id = "V105", nm = "posit_count";
        var a = c.Target;
        var (lo, hi) = a.D.Subtree("1");
        var idx = Enumerable.Range(lo, hi - lo).FirstOrDefault(i => a.D.L[i].Contains("Note on Scientific Posits", StringComparison.Ordinal), -1);
        var count = a.D.H.Count(h => h.Num is not null && h.Level == 3 && Regex.IsMatch(h.Num, @"^18\.\d+$") && Regex.IsMatch(FindingSets.StripNumber(h.Title), @"^Posit\s+\d+"));
        if (idx < 0)
        {
            yield return F(id, nm, Severity.Error, "NOTE_NOT_FOUND", "§1 has no 'Note on Scientific Posits' line to check the posit count against", "note-missing");
            yield break;
        }
        var m = Regex.Match(a.D.L[idx], @"\b(" + string.Join("|", NumberWords.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @")\b", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            yield return F(id, nm, Severity.Error, "NUMBER_WORD_MISSING", "the Note on Scientific Posits line contains no number word", "word-missing", idx + 1);
            yield break;
        }
        var said = NumberWords[m.Value];
        if (said != count)
            yield return F(id, nm, Severity.Fail, "POSIT_COUNT", $"§1 says {m.Value.ToLowerInvariant()} ({said}) scientific posits but §18 has {count} 'Posit N' headings", "count", idx + 1, evidence: $"{said}/{count}");
    }

    // ---------------------------------------------------------------- V601
    private static (int Maj, int Min)? ParseVer(Match m) => m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    /// <summary>The version in the header descriptor of a framework text, or null.</summary>
    public static string? ReadHeaderVersion(string text) => HeaderVersion(new Analysis(text)) is { } v ? Fmt(v) : null;

    internal static string Fmt((int Maj, int Min) v) => $"{v.Maj}.{v.Min:00}";

    internal static (int Maj, int Min)? HeaderVersion(Analysis a)
    {
        var toc = Array.FindIndex(a.D.L, l => l.Trim() == "## Table of Contents");
        var limit = toc < 0 ? Math.Min(a.D.L.Length, 30) : toc;
        for (var i = 0; i < limit; i++)
            if (ParseVer(HeaderVersionRe.Match(a.D.L[i])) is { } v) return v;
        return null;
    }

    private static IEnumerable<Finding> VersionMarkers(CheckInput c)
    {
        const string id = "V601", nm = "version_markers";
        var d = c.Target.D;
        var toc = Array.FindIndex(d.L, l => l.Trim() == "## Table of Contents");
        var limit = toc < 0 ? Math.Min(d.L.Length, 30) : toc;
        var headers = Enumerable.Range(0, limit).Where(i => HeaderVersionRe.IsMatch(d.L[i])).ToList();
        var footers = Enumerable.Range(0, d.L.Length).Where(i => FooterRe.IsMatch(d.L[i])).ToList();
        if (headers.Count != 1)
            yield return F(id, nm, Severity.Fail, "HEADER_COUNT", $"expected exactly one header version descriptor, found {headers.Count}", "header-count");
        if (footers.Count != 1)
            yield return F(id, nm, Severity.Fail, "FOOTER_COUNT", $"expected exactly one footer 'End of Framework Document — Version X.YY', found {footers.Count}", "footer-count");

        (int, int)? hv = headers.Count == 1 ? ParseVer(HeaderVersionRe.Match(d.L[headers[0]])) : null;
        (int, int)? fv = footers.Count == 1 ? ParseVer(FooterRe.Match(d.L[footers[0]])) : null;
        if (hv is { } h && fv is { } fo && h != fo)
            yield return F(id, nm, Severity.Fail, "MARKER_MISMATCH", $"header says {Fmt(h)} but footer says {Fmt(fo)}", "mismatch", headers[0] + 1, evidence: $"{Fmt(h)}/{Fmt(fo)}");

        // the descriptor sentence, apart from the number, must stay the static description it was
        if (headers.Count == 1 && c.Baseline.D.L.Length > 0 && HeaderVersion(c.Baseline) is not null)
        {
            var bl = c.Baseline.D.L.Take(limit + 5).FirstOrDefault(l => HeaderVersionRe.IsMatch(l));
            if (bl is not null)
            {
                var oldRest = HeaderVersionRe.Match(bl).Groups[3].Value;
                var newRest = HeaderVersionRe.Match(d.L[headers[0]]).Groups[3].Value;
                if (!string.Equals(oldRest, newRest, StringComparison.Ordinal))
                    yield return F(id, nm, Severity.Fail, "DESCRIPTOR_CHANGED", "the header descriptor sentence changed apart from its version number; it must stay a static description",
                        "descriptor", headers[0] + 1, evidence: newRest);
            }
        }

        var allowed = new HashSet<int>(headers.Concat(footers));
        var bAllowed = new HashSet<int>(Enumerable.Range(0, c.Baseline.D.L.Length).Where(i =>
            FooterRe.IsMatch(c.Baseline.D.L[i]) || (i < limit + 5 && HeaderVersionRe.IsMatch(c.Baseline.D.L[i]))));
        IEnumerable<Finding> Stray(Analysis a, HashSet<int> skip) => Enumerable.Range(0, a.D.L.Length)
            .Where(i => !skip.Contains(i) && AnyVersionRe.IsMatch(a.D.L[i]))
            .Select(i => F(id, nm, Severity.Fail, "STRAY_VERSION", $"a 'Version N.NN' token appears outside the header and footer: {AnyVersionRe.Match(a.D.L[i]).Value}",
                "stray:" + a.D.L[i], i + 1, evidence: a.D.L[i]));
        foreach (var f in FindingSets.Diff(Stray(c.Baseline, bAllowed), Stray(c.Target, allowed), Severity.Fail, Severity.Info, c.Scope)) yield return f;

        var baseV = HeaderVersion(c.Baseline);
        if (hv is not { } cur || baseV is not { } old) yield break;
        var curV = (cur.Item1, cur.Item2);
        if (c.Phase == "final")
        {
            if (c.Expect.Version is { } ev && ev != Fmt(curV))
                yield return F(id, nm, Severity.Fail, "VERSION_NOT_EXPECTED", $"final phase: markers say {Fmt(curV)} but expect.version is {ev}", "expect", evidence: $"{Fmt(curV)}/{ev}");
            if (curV.CompareTo(old) <= 0)
                yield return F(id, nm, Severity.Fail, "VERSION_NOT_BUMPED", $"final phase: version {Fmt(curV)} does not exceed the baseline's {Fmt(old)}", "not-bumped", evidence: $"{Fmt(curV)}/{Fmt(old)}");
        }
        else if (curV == old)
            yield return F(id, nm, Severity.Info, "BUMP_PENDING", $"version still {Fmt(curV)}; bump pending", "bump-pending");
    }
}
