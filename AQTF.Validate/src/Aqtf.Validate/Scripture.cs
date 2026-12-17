using System.Text.RegularExpressions;

namespace Aqtf.Validate;

/// <summary>
/// A scripture reference as (book, (chapter, verse), (chapter, verse)).
/// Chapter-only references are (c,0)-(c,999). Value equality gives set semantics for free.
/// </summary>
public readonly record struct Ref(int Book, int C1, int V1, int C2, int V2)
{
    public bool IsChapterOnly => V1 == 0 && V2 == 999;
    public override string ToString() => Scripture.Format(this);
}

public static class Scripture
{
    public static readonly string[] Books =
    {
        "Genesis", "Exodus", "Leviticus", "Numbers", "Deuteronomy", "Joshua", "Judges", "Ruth",
        "1 Samuel", "2 Samuel", "1 Kings", "2 Kings", "1 Chronicles", "2 Chronicles", "Ezra",
        "Nehemiah", "Esther", "Job", "Psalm", "Proverbs", "Ecclesiastes", "Song of Solomon",
        "Isaiah", "Jeremiah", "Lamentations", "Ezekiel", "Daniel", "Hosea", "Joel", "Amos",
        "Obadiah", "Jonah", "Micah", "Nahum", "Habakkuk", "Zephaniah", "Haggai", "Zechariah",
        "Malachi", "Matthew", "Mark", "Luke", "John", "Acts", "Romans", "1 Corinthians",
        "2 Corinthians", "Galatians", "Ephesians", "Philippians", "Colossians", "1 Thessalonians",
        "2 Thessalonians", "1 Timothy", "2 Timothy", "Titus", "Philemon", "Hebrews", "James",
        "1 Peter", "2 Peter", "1 John", "2 John", "3 John", "Jude", "Revelation",
    };

    /// <summary>Books whose bare number is a verse of chapter 1.</summary>
    public static readonly HashSet<string> Single = new() { "Obadiah", "Philemon", "2 John", "3 John", "Jude" };

    private static readonly Dictionary<string, int> Canon;
    private static readonly Regex RefRe;
    private static readonly Regex ContRe;
    private static readonly Regex IndexBookRe;
    private static readonly Regex StartsWithBookRe;
    private static readonly Regex ParenRe = new(@"\([^)]*\)", RegexOptions.CultureInvariant);
    private static readonly Regex CvRe = new(@"^(\d+):(\d+)(?:\s*[-–]\s*(?:(\d+):)?(\d+))?$", RegexOptions.CultureInvariant);
    private static readonly Regex NumRe = new(@"^(\d+)(?:\s*[-–]\s*(\d+))?$", RegexOptions.CultureInvariant);

    static Scripture()
    {
        Canon = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < Books.Length; i++) Canon[Books[i]] = i;
        Canon["Psalms"] = Canon["Psalm"];
        Canon["Song of Songs"] = Canon["Song of Solomon"];

        var bk = string.Join("|", Canon.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape));

        RefRe = new Regex(
            @"(?<![\w§])(" + bk + @")\s+(\d+)" +
            @"(?:(?::(\d+)(?:\s*[-–]\s*(?:(\d+):)?(\d+))?)|(?:\s*[-–]\s*(\d+)))?(?!\w)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        const string numberedTail = @"(?!\s+(?:Samuel|Kings|Chronicles|Corinthians|Thessalonians|Timothy|Peter|John)\b)";
        ContRe = new Regex(
            @"\G\s*(?:,|;|\band\b)\s*(?:" +
            @"(\d{1,3}):(\d{1,3})(?:\s*[-–]\s*(?:(\d{1,3}):)?(\d{1,3}))?(?!\w)" +
            @"|(\d{1,3})(?:\s*[-–]\s*(\d{1,3}))?(?![\d:\w])" + numberedTail + @"(?!\s+(?!and\b|or\b)[a-z]))",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        IndexBookRe = new Regex(@"^(" + bk + @")\s+(.*)$", RegexOptions.CultureInvariant);
        StartsWithBookRe = new Regex(@"^(?:" + bk + @")\b", RegexOptions.CultureInvariant);
    }

    // ------------------------------------------------------------------ constructors / formatting
    // A zero (or absent) second chapter/verse means "same as the first", mirroring Python's `x or y`.
    public static Ref Verse(string book, int c, int v1, int v2 = 0, int c2 = 0) =>
        new(Canon[book], c, v1, c2 != 0 ? c2 : c, v2 != 0 ? v2 : v1);

    public static Ref Chapters(string book, int c1, int c2 = 0) =>
        new(Canon[book], c1, 0, c2 != 0 ? c2 : c1, 999);

    public static string Format(Ref r)
    {
        var n = Books[r.Book];
        if (r.IsChapterOnly) return r.C1 == r.C2 ? $"{n} {r.C1}" : $"{n} {r.C1}-{r.C2}";
        if (r.C1 == r.C2 && r.V1 == r.V2) return $"{n} {r.C1}:{r.V1}";
        return r.C1 == r.C2 ? $"{n} {r.C1}:{r.V1}-{r.V2}" : $"{n} {r.C1}:{r.V1}-{r.C2}:{r.V2}";
    }

    // ------------------------------------------------------------------ relations
    private static int Cmp(int c1, int v1, int c2, int v2) => c1 != c2 ? c1.CompareTo(c2) : v1.CompareTo(v2);

    /// <summary>a lies entirely inside b.</summary>
    public static bool Contains(Ref a, Ref b) =>
        a.Book == b.Book && Cmp(a.C1, a.V1, b.C1, b.V1) >= 0 && Cmp(a.C2, a.V2, b.C2, b.V2) <= 0;

    public static bool Overlaps(Ref a, Ref b) =>
        a.Book == b.Book && Cmp(a.C1, a.V1, b.C2, b.V2) <= 0 && Cmp(b.C1, b.V1, a.C2, a.V2) <= 0;

    /// <summary>Body-to-index coverage: containment for verse references, overlap for chapter-only ones.</summary>
    public static bool Covered(Ref r, IEnumerable<Ref> indexRefs)
    {
        var chapterOnly = r.IsChapterOnly;
        foreach (var i in indexRefs)
            if (chapterOnly ? Overlaps(r, i) : Contains(r, i)) return true;
        return false;
    }

    // ------------------------------------------------------------------ body parser
    /// <summary>All scripture references in one prose line, including continuation clusters.</summary>
    public static List<Ref> BodyRefs(string line)
    {
        var output = new List<Ref>();
        foreach (Match m in RefRe.Matches(line))
        {
            var book = m.Groups[1].Value;
            var c = TextUtil.ParseInt(m.Groups[2].Value);
            var v = m.Groups[3];
            int chap;
            if (v.Success)
            {
                chap = c;
                output.Add(Verse(book, c, TextUtil.ParseInt(v.Value),
                    m.Groups[5].Success ? TextUtil.ParseInt(m.Groups[5].Value) : 0,
                    m.Groups[4].Success ? TextUtil.ParseInt(m.Groups[4].Value) : 0));
            }
            else if (Single.Contains(book))
            {
                chap = 1;
                output.Add(Verse(book, 1, c, m.Groups[6].Success ? TextUtil.ParseInt(m.Groups[6].Value) : 0));
            }
            else
            {
                output.Add(Chapters(book, c, m.Groups[6].Success ? TextUtil.ParseInt(m.Groups[6].Value) : 0));
                continue;                                  // no continuation after a chapter-only reference
            }

            var pos = m.Index + m.Length;
            while (true)
            {
                var k = ContRe.Match(line, pos);
                if (!k.Success) break;
                if (k.Groups[1].Success)
                {
                    chap = TextUtil.ParseInt(k.Groups[1].Value);
                    output.Add(Verse(book, chap, TextUtil.ParseInt(k.Groups[2].Value),
                        k.Groups[4].Success ? TextUtil.ParseInt(k.Groups[4].Value) : 0,
                        k.Groups[3].Success ? TextUtil.ParseInt(k.Groups[3].Value) : 0));
                }
                else
                {
                    output.Add(Verse(book, chap, TextUtil.ParseInt(k.Groups[5].Value),
                        k.Groups[6].Success ? TextUtil.ParseInt(k.Groups[6].Value) : 0));
                }
                pos = k.Index + k.Length;
            }
        }
        return output;
    }

    // ------------------------------------------------------------------ user queries
    private static readonly Regex WordStartRe = new(@"(?<![\p{L}\p{N}])\p{L}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Parses a reference typed by a person or model ("john 3:16", "1 corinthians 15:51-52", "Genesis 6").
    /// Returns an empty list unless the text starts with a book name. Book-name case is forgiven.
    /// </summary>
    public static List<Ref> ParseQuery(string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return new();
        var cased = WordStartRe.Replace(q, m => m.Index > 0 && q.Substring(m.Index).StartsWith("of ", StringComparison.OrdinalIgnoreCase)
            ? m.Value : m.Value.ToUpperInvariant());
        foreach (var candidate in new[] { q, cased })
            if (StartsWithBookRe.IsMatch(candidate)) return BodyRefs(candidate);
        return new();
    }

    // ------------------------------------------------------------------ index parser
    /// <summary>Parse the reference list of a §21.1 group or a §21.4 line.</summary>
    public static (List<Ref> Refs, List<string> Unparsed) ParseIndex(string s)
    {
        s = ParenRe.Replace(s, "");
        var refs = new List<Ref>();
        var bad = new List<string>();
        string? book = null;
        int? chap = null;

        foreach (var raw in s.Split(';'))
        {
            var item = raw.Trim().TrimEnd('.').Trim();
            if (item.Length == 0) continue;

            var m = IndexBookRe.Match(item);
            string rest;
            if (m.Success)
            {
                book = m.Groups[1].Value;
                rest = m.Groups[2].Value;
                chap = Single.Contains(book) ? 1 : null;
            }
            else rest = item;

            if (book is null) { bad.Add(item); continue; }

            var first = true;
            foreach (var rawPart in rest.Split(','))
            {
                var part = rawPart.Trim();
                var mcv = CvRe.Match(part);
                var mn = NumRe.Match(part);
                if (mcv.Success)
                {
                    chap = TextUtil.ParseInt(mcv.Groups[1].Value);
                    refs.Add(Verse(book, chap.Value, TextUtil.ParseInt(mcv.Groups[2].Value),
                        mcv.Groups[4].Success ? TextUtil.ParseInt(mcv.Groups[4].Value) : 0,
                        mcv.Groups[3].Success ? TextUtil.ParseInt(mcv.Groups[3].Value) : 0));
                }
                else if (mn.Success && chap is not null)
                {
                    refs.Add(Verse(book, chap.Value, TextUtil.ParseInt(mn.Groups[1].Value),
                        mn.Groups[2].Success ? TextUtil.ParseInt(mn.Groups[2].Value) : 0));
                }
                else if (mn.Success && first && m.Success)
                {
                    refs.Add(Chapters(book, TextUtil.ParseInt(mn.Groups[1].Value),
                        mn.Groups[2].Success ? TextUtil.ParseInt(mn.Groups[2].Value) : 0));
                }
                else bad.Add(part);
                first = false;
            }
        }
        return (refs, bad);
    }
}
