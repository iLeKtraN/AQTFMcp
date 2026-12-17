using System.Text.RegularExpressions;
using Aqtf.Validate;

namespace Aqtf.Mcp.Reading;

public enum SearchMode { Phrase, AllWords, Regex }

public sealed record SearchHit(int Line, string Section, string TopSection, string Snippet);

public sealed record SearchResult(int TotalHits, IReadOnlyList<SearchHit> Hits, IReadOnlyList<KeyValuePair<string, int>> PerSection);

/// <summary>
/// Exact-match search with section attribution. Phrase and all-words modes are accent- and case-insensitive;
/// regex mode is case-insensitive on the raw text. Every hit says which section it is in, so results can be
/// weighed by where they occur rather than by similarity score.
/// </summary>
public static class TextSearch
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);
    public const int SnippetWidth = 240;

    public static SearchMode ParseMode(string? mode) => (mode ?? "phrase").Trim().ToLowerInvariant() switch
    {
        "phrase" => SearchMode.Phrase,
        "all_words" or "all-words" or "allwords" or "words" => SearchMode.AllWords,
        "regex" => SearchMode.Regex,
        _ => throw new ToolInputException("'mode' must be 'phrase', 'all_words' or 'regex'."),
    };

    /// <param name="lo">First line searched (0-based, inclusive).</param>
    /// <param name="hi">End line (exclusive).</param>
    public static SearchResult Run(LoadedDocument d, string query, SearchMode mode, int lo, int hi, int max, bool wholeWord = false)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolInputException("'query' is required.");
        lo = Math.Max(0, lo);
        hi = Math.Min(d.Lines.Length, hi);

        Func<int, (bool Hit, int Index)> test;
        switch (mode)
        {
            case SearchMode.Phrase:
            {
                var q = Spaces.Replace(TextUtil.Fold(query).Trim(), " ");
                var folded = d.Folded;
                if (wholeWord)
                {
                    var word = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(q) + @"(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
                    test = i => { var m = word.Match(folded[i]); return (m.Success, m.Index); };
                }
                else test = i => { var ix = folded[i].IndexOf(q, StringComparison.Ordinal); return (ix >= 0, ix); };
                break;
            }
            case SearchMode.AllWords:
            {
                var words = Spaces.Split(TextUtil.Fold(query).Trim()).Where(w => w.Length > 0).Distinct().ToArray();
                if (words.Length == 0) throw new ToolInputException("'query' has no words.");
                var folded = d.Folded;
                var wordRx = wholeWord
                    ? words.Select(w => new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(w) + @"(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)).ToArray()
                    : null;
                test = i =>
                {
                    var first = -1;
                    for (var k = 0; k < words.Length; k++)
                    {
                        var ix = wordRx is null ? folded[i].IndexOf(words[k], StringComparison.Ordinal) : wordRx[k] is var rx && rx.Match(folded[i]) is { Success: true } mm ? mm.Index : -1;
                        if (ix < 0) return (false, 0);
                        if (first < 0 || ix < first) first = ix;
                    }
                    return (true, first);
                };
                break;
            }
            default:
            {
                Regex rx;
                try { rx = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); }
                catch (ArgumentException ex) { throw new ToolInputException($"Invalid regular expression: {ex.Message}"); }
                test = i =>
                {
                    try { var m = rx.Match(d.Lines[i]); return (m.Success, m.Index); }
                    catch (RegexMatchTimeoutException) { throw new ToolInputException("The regular expression took too long; simplify it."); }
                };
                break;
            }
        }

        var hits = new List<SearchHit>();
        var per = new OrderedMap<string, int>();
        var total = 0;
        for (var i = lo; i < hi; i++)
        {
            var (hit, ix) = test(i);
            if (!hit) continue;
            total++;
            var top = d.Sections.TopLabelAt(i);
            per[top] = per.TryGetValue(top, out var c) ? c + 1 : 1;
            if (hits.Count < max)
                hits.Add(new SearchHit(i + 1, d.Sections.LabelAt(i), top, Snippet(d.Lines[i], ix)));
        }
        var ranked = per.OrderByDescending(kv => kv.Value).Take(15).ToList();
        return new SearchResult(total, hits, ranked);
    }

    public static string Snippet(string line, int matchIndex)
    {
        var s = line.Trim();
        var shift = line.Length - line.TrimStart().Length;
        if (s.Length <= SnippetWidth) return s;
        var at = Math.Clamp(matchIndex - shift, 0, s.Length - 1);
        var start = Math.Max(0, at - 80);
        var end = Math.Min(s.Length, start + SnippetWidth);
        start = Math.Max(0, end - SnippetWidth);
        var piece = s[start..end];
        return (start > 0 ? "…" : "") + piece.Trim() + (end < s.Length ? "…" : "");
    }
}
