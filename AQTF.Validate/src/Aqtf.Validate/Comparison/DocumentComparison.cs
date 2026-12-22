using System.Text.RegularExpressions;

namespace Aqtf.Validate.Comparison;

/// <summary>A citation of the original that the revision does not (fully) carry. Lines are 1-based lines of the original.</summary>
public sealed record MissingScripture(string Reference, IReadOnlyList<int> Lines, string? Note);
public sealed record MissingCitation(string Shown, IReadOnlyList<int> Lines);

public sealed record ComparisonResult(
    int OriginalWords, int RevisedWords,
    int Scriptures, IReadOnlyList<MissingScripture> MissingScriptures, IReadOnlyList<MissingCitation> AddedScriptures,
    int Sources, IReadOnlyList<MissingCitation> MissingSources,
    int Sections, IReadOnlyList<MissingCitation> MissingSections,
    int ListItems, int TableRows, IReadOnlyList<BlockChange> Structure);

/// <summary>
/// Lists what a revision dropped from its original: scriptures, cited sources, § references, list items and table rows.
/// Needs no index or bibliography, so it works on the companion documents. It reports; it never judges or gates.
/// </summary>
public static class DocumentComparison
{
    private const string Name = @"\p{Lu}[\p{L}'’\-]+";
    private const string Names = Name + @"(?:(?:,\s+and\s+|,\s+|\s+and\s+|\s+&\s+)" + Name + ")*";
    // Unlike V210's candidate pattern this is not anchored to the opening bracket, so "(genetic entropy—Sanford, 2014)" counts.
    private static readonly Regex SourceRe = new($@"(?<names>{Names})(?:\s+et\s+al\.?)?,?\s+\(?(?<y>(?:1[5-9]|20)\d\d[a-z]?)\b", RegexOptions.CultureInvariant);
    private static readonly Regex SectionRe = new(@"§(\d+(?:\.\d+)*)(?:\s*[-–]\s*§?(\d+(?:\.\d+)*))?", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> NotNames = new(StringComparer.Ordinal)
    {
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
        "In", "Since", "By", "Until", "From", "During", "After", "Before", "The", "Around", "About", "Between", "As", "Of", "Version", "Update",
    };

    public static ComparisonResult Compare(string original, string revised)
    {
        var o = TextUtil.NormalizeNewlines(original).Split('\n');
        var r = TextUtil.NormalizeNewlines(revised).Split('\n');

        var oRefs = Collect(o, l => Scripture.BodyRefs(l.Replace("*", "")));
        var rRefs = Collect(r, l => Scripture.BodyRefs(l.Replace("*", "")));
        var missing = new List<MissingScripture>();
        foreach (var (reference, lines) in oRefs)
            if (Missing(reference, rRefs.Keys) is { Gone: true } x) missing.Add(new(Scripture.Format(reference), lines, x.Note));
        var added = rRefs.Where(kv => !oRefs.Keys.Any(k => Scripture.Overlaps(k, kv.Key)))
            .Select(kv => new MissingCitation(Scripture.Format(kv.Key), kv.Value)).ToList();

        var oSources = Collect(o, Sources);
        var rFold = r.Select(TextUtil.Fold).ToArray();
        var missingSources = oSources.Where(kv => !Cites(rFold, kv.Key)).Select(kv => new MissingCitation($"{kv.Key.Name} ({kv.Key.Year})", kv.Value)).ToList();

        var oSections = Collect(o, SectionRefs);
        var rSections = Collect(r, SectionRefs);
        var missingSections = oSections.Where(kv => !rSections.ContainsKey(kv.Key)).Select(kv => new MissingCitation("§" + kv.Key, kv.Value)).ToList();

        var oBlocks = StructureComparison.Blocks(o, 0, o.Length);
        var rBlocks = StructureComparison.Blocks(r, 0, r.Length);
        int Count(BlockKind k) => oBlocks.Where(b => b.Kind == k).Sum(b => b.Items.Count);

        return new ComparisonResult(Words(o), Words(r), oRefs.Count, missing, added, oSources.Count, missingSources,
            oSections.Count, missingSections, Count(BlockKind.List), Count(BlockKind.Table), StructureComparison.Compare(oBlocks, rBlocks));
    }

    private static int Words(string[] lines) => lines.Sum(l => Regex.Count(l, @"[\p{L}\p{N}]\S*"));

    private static OrderedMap<T, List<int>> Collect<T>(string[] lines, Func<string, IEnumerable<T>> find) where T : notnull
    {
        var res = new OrderedMap<T, List<int>>();
        for (var i = 0; i < lines.Length; i++)
            foreach (var x in find(lines[i]).Distinct()) res.GetOrAdd(x, () => new()).Add(i + 1);
        return res;
    }

    private static (bool Gone, string? Note) Missing(Ref o, IEnumerable<Ref> revised)
    {
        var near = revised.Where(x => Scripture.Overlaps(x, o)).ToList();
        if (near.Count == 0) return (true, null);
        if (o.IsChapterOnly) return (false, null);
        var verses = near.Where(x => !x.IsChapterOnly).ToList();
        if (verses.Any(x => Scripture.Contains(o, x))) return (false, null);
        if (verses.Count == 0) return (true, $"now cited only as {Scripture.Format(near[0])}");
        if (o.C1 != o.C2) return (true, $"now cited only as {string.Join("; ", verses.Select(Scripture.Format))}");
        var gone = Enumerable.Range(o.V1, Math.Min(o.V2 - o.V1 + 1, 200))
            .Where(v => !verses.Any(x => Scripture.Contains(new Ref(o.Book, o.C1, v, o.C1, v), x))).ToList();
        return gone.Count == 0 ? (false, null) : (true, $"only {(gone.Count == 1 ? "verse" : "verses")} {string.Join(", ", gone)} missing");
    }

    private readonly record struct Source(string Name, string Year);

    private static IEnumerable<Source> Sources(string line)
    {
        foreach (Match m in SourceRe.Matches(line))
        {
            var first = Regex.Matches(m.Groups["names"].Value, Name).Select(x => x.Value).FirstOrDefault(x => !NotNames.Contains(x));
            if (first is not null) yield return new Source(Regex.Replace(first, @"['’]s$", ""), m.Groups["y"].Value);
        }
    }

    /// <summary>The same nearness rule as V211: the surname within 160 characters before the year, on one line, ignoring case and accents.</summary>
    private static bool Cites(string[] folded, Source s)
    {
        var rx = new Regex($@"\b{Regex.Escape(TextUtil.Fold(s.Name))}\b.{{0,160}}?\b{s.Year}{(char.IsLetter(s.Year[^1]) ? "" : "[a-z]?")}\b", RegexOptions.CultureInvariant);
        return folded.Any(rx.IsMatch);
    }

    private static IEnumerable<string> SectionRefs(string line)
    {
        foreach (Match m in SectionRe.Matches(line))
        {
            yield return m.Groups[1].Value;
            if (m.Groups[2].Success) yield return m.Groups[2].Value;
        }
    }
}
