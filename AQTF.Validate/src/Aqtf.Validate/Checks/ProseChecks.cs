using System.Text.RegularExpressions;

namespace Aqtf.Validate.Checks;

/// <summary>V401 version_narration, V402 stauros_terminology, V403 translation_tags. They look only at sentences added by this edit.</summary>
public static class ProseChecks
{
    private static readonly RegexOptions Ci = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static readonly Regex Tier0Re = new(@"\b[vV]\d+\.\d+\b|\bVersion\s+\d", RegexOptions.CultureInvariant);
    private static readonly Regex TierARe = new(
        @"\bthe framework now\b|\bearlier framing\b|\breplaces an earlier\b|\bthis replaces\b|\bpreviously (?:stated|framed|described|held)\b|\bin place of the (?:earlier|prior)\b", Ci);
    private static readonly Regex TierBRe = new(
        @"\bpreviously\b|\bformerly\b|\bused to\b|\bno longer\b|\bnow (?:explains|states|reads|holds|treats|distinguishes|includes|addresses)\b|\bhas been (?:revised|corrected|updated|replaced)\b|\breplaces\b|\bsupersedes\b", Ci);
    private static readonly Regex QuoteRe = new("\"[^\"\\n]*\"|“[^”\\n]*”", RegexOptions.CultureInvariant);
    private static readonly Regex SentenceSplitRe = new(@"(?<=[.!?][""”’)*]*)\s+", RegexOptions.CultureInvariant);
    private static readonly Regex CrucifRe = new(@"\bcrucif\w*", Ci);
    private static readonly Regex CrossNounRe = new(
        @"(?<![\p{L}\-])(?:(?:the|a|an|this|his|her|their|our|my|your|its|on|upon|under|at|beneath|from|before|near|[\p{L}]+['’]s?)\s+)cross(?:es)?(?![\p{L}\-])", Ci);
    private static readonly Regex CrossAnyRe = new(@"(?<![\p{L}\-])cross(?:es|ed|ing)?(?![\p{L}\-])", Ci);
    private static readonly Regex TagRe = new(@"\b(?:NIV|NWT|ESV|KJV|NKJV|NASB|NRSV|CSB|HCSB|RSV|NLT|ASV|YLT|LSB|BSB|NET|WEB|LXX|MT|Amplified|Septuagint)\b", RegexOptions.CultureInvariant);

    public sealed record Sentence(string Region, string Text, int Line, int Offset);

    /// <summary>Every prose sentence, tagged with its region: preface, body sections, §21.2 entries, §21.3 cells, §21.4 introduction.</summary>
    public static List<Sentence> Sentences(Analysis a)
    {
        var d = a.D;
        var L = d.L;
        var res = new List<Sentence>();
        void AddLine(string region, int i)
        {
            var line = L[i];
            if (line.Trim().Length == 0 || line.Trim() == "---") return;
            var pos = 0;
            foreach (var part in SentenceSplitRe.Split(line))
            {
                var at = line.IndexOf(part, pos, StringComparison.Ordinal);
                if (at < 0) at = pos;
                pos = at + part.Length;
                if (part.Trim().Length > 0) res.Add(new Sentence(region, part.Trim(), i, at));
            }
        }

        var pref = Array.FindIndex(L, l => l.Trim() == "## Preface");
        if (pref >= 0) for (var i = pref + 1; i < d.B0; i++) AddLine("preface", i);
        for (var i = d.B0; i < d.B1; i++) AddLine("body:" + (d.TopOf(i) ?? "?"), i);
        if (d.Pos.ContainsKey("21.2")) { var (s, e) = d.Subtree("21.2"); for (var i = s + 1; i < e; i++) if (L[i].StartsWith("- ", StringComparison.Ordinal)) AddLine("21.2", i); }
        if (d.Pos.ContainsKey("21.3")) { var (s, e) = d.Subtree("21.3"); for (var i = s + 1; i < e; i++) if (L[i].StartsWith('|')) AddLine("21.3", i); }
        if (d.Pos.ContainsKey("21.4"))
        {
            var (s, e) = d.Subtree("21.4");
            for (var i = s + 1; i < e && !L[i].StartsWith("**§", StringComparison.Ordinal); i++) AddLine("21.4intro", i);
        }
        return res;
    }

    /// <summary>The multiset difference staged − baseline, per region.</summary>
    public static (List<Sentence> Added, List<Sentence> Unchanged) Delta(Analysis baseline, Analysis target)
    {
        var left = new Dictionary<(string, string), int>();
        foreach (var s in Sentences(baseline))
            left[(s.Region, s.Text)] = left.GetValueOrDefault((s.Region, s.Text)) + 1;
        var added = new List<Sentence>();
        var same = new List<Sentence>();
        foreach (var s in Sentences(target))
        {
            if (left.TryGetValue((s.Region, s.Text), out var n) && n > 0) { left[(s.Region, s.Text)] = n - 1; same.Add(s); }
            else added.Add(s);
        }
        return (added, same);
    }

    private static string Unquoted(string s) => QuoteRe.Replace(s, m => new string(' ', m.Length));
    private static bool InQuote(string s, int at) => QuoteRe.Matches(s).Any(m => at >= m.Index && at < m.Index + m.Length);
    private static string Where(Sentence s) => s.Region.StartsWith("body:") ? "§" + s.Region[5..] : s.Region;

    private static Finding F(string check, string name, Severity sev, string code, string msg, string key, Sentence s) =>
        new() { Check = check, Name = name, Severity = sev, Code = code, Message = msg, Key = key, Line = s.Line + 1, Section = Where(s), Evidence = s.Text };

    /// <summary>Findings for one sentence. Used for both added sentences (new) and unchanged ones (inherited debt).</summary>
    public static IEnumerable<Finding> Check(Sentence s, Analysis ctx)
    {
        var t = s.Text;
        var unq = Unquoted(t);

        // V401
        var m0 = Tier0Re.Match(t);
        if (m0.Success)
            yield return F("V401", "version_narration", Severity.Fail, "TIER0", $"version token '{m0.Value}' in prose ({Where(s)})", "t0:" + s.Region + "|" + t, s);
        else if (TierARe.Match(t) is { Success: true } ma)
            yield return F("V401", "version_narration", Severity.Fail, "TIER_A", $"version-narration phrase '{ma.Value}' in an added sentence ({Where(s)})", "ta:" + s.Region + "|" + t, s);
        else if (TierBRe.Match(unq) is { Success: true } mb)
            yield return F("V401", "version_narration", Severity.Warn, "TIER_B", $"possible version narration '{mb.Value}' in an added sentence ({Where(s)})", "tb:" + s.Region + "|" + t, s);

        // V402
        foreach (Match m in CrucifRe.Matches(t))
            yield return F("V402", "stauros_terminology", InQuote(t, m.Index) ? Severity.Warn : Severity.Fail, "CRUCIFY",
                $"'{m.Value}' — the framework uses stauros (stake), not crucifixion language ({Where(s)})", "cr:" + s.Region + "|" + m.Value + "|" + t, s);
        var nounHits = CrossNounRe.Matches(t).Select(m => m.Index + m.Length - 5).ToHashSet();    // start of 'cross' (or 'crosses')
        foreach (Match m in CrossNounRe.Matches(t))
        {
            var at = m.Index + m.Length - (m.Value.EndsWith("es", StringComparison.OrdinalIgnoreCase) ? 7 : 5);
            yield return F("V402", "stauros_terminology", InQuote(t, at) ? Severity.Warn : Severity.Fail, "CROSS_NOUN",
                $"'{m.Value.Trim()}' — noun sense of 'cross' where the framework uses 'stake' ({Where(s)})", "cn:" + s.Region + "|" + m.Value + "|" + t, s);
        }
        _ = nounHits;
        foreach (Match m in CrossAnyRe.Matches(t))
        {
            var overlapsNoun = CrossNounRe.Matches(t).Any(n => m.Index >= n.Index && m.Index < n.Index + n.Length);
            if (overlapsNoun) continue;
            yield return F("V402", "stauros_terminology", Severity.Warn, "CROSS_OTHER",
                $"bare '{m.Value}' — confirm this is not the stake ({Where(s)})", "cw:" + s.Region + "|" + m.Index + "|" + t, s);
        }

        // V403 (info only until calibrated)
        foreach (Match q in QuoteRe.Matches(t))
        {
            var words = Regex.Matches(q.Value, @"[\p{L}\p{N}'’\-]+").Count;
            if (words < 5) continue;
            var lineText = ctx.D.L[s.Line];
            var from = Math.Max(0, s.Offset + q.Index - 80);
            var to = Math.Min(lineText.Length, s.Offset + q.Index + q.Length + 80);
            var near = lineText[from..to];
            if (!Scripture.BodyRefs(near).Any()) continue;
            if (TagRe.IsMatch(t) || TagRe.IsMatch(near)) continue;
            yield return F("V403", "translation_tags", Severity.Info, "UNTAGGED_QUOTE",
                $"quoted passage of {words} words with a scripture reference and no translation tag ({Where(s)}): add a tag if the wording is distinctive to one version", "tq:" + s.Region + "|" + t, s);
        }
    }

    public static IEnumerable<Finding> Run(CheckInput c)
    {
        var (added, same) = Delta(c.Baseline, c.Target);
        foreach (var s in added)
            foreach (var f in Check(s, c.Target))
                yield return f;
        foreach (var s in same)
            foreach (var f in Check(s, c.Target))
                yield return f.AsInherited(Severity.Info);
    }
}
