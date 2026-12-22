using System.Text.RegularExpressions;

namespace Aqtf.Validate.Comparison;

public enum BlockKind { List, Table }

/// <summary>One list item or one table row. <see cref="Line"/> is 1-based.</summary>
public sealed class BlockItem
{
    public required int Line { get; init; }
    public required string Text { get; set; }
    private HashSet<string>? _words;
    internal HashSet<string> Words => _words ??= StructureComparison.WordSet(Text);
}

/// <summary>A run of list items, or a table. A table's heading row is kept apart and never counted as a row.</summary>
public sealed class Block
{
    public required BlockKind Kind { get; init; }
    public required int Line { get; init; }
    public string? Header { get; set; }
    public List<BlockItem> Items { get; } = new();
    private HashSet<string>? _words;
    internal HashSet<string> Words => _words ??= Items.SelectMany(i => i.Words).ToHashSet(StringComparer.Ordinal);
    internal bool SameAs(Block o) => Kind == o.Kind && Header == o.Header && Items.Count == o.Items.Count && Items.Zip(o.Items).All(p => p.First.Text == p.Second.Text);
}

/// <summary>What became of one list or table. Lost items are those the count says are gone; Reworded ones are still there by position but share little wording.</summary>
public sealed record BlockChange(Block Original, Block? Revised, IReadOnlyList<BlockItem> Lost, IReadOnlyList<BlockItem> Reworded, bool HeaderReworded);

/// <summary>
/// Compares the lists and tables of two versions of a text. Blocks are paired in document order, by item count and wording;
/// inside a pair the counts decide first, so a list that kept all its items is never reported as losing one because it was reworded.
/// </summary>
public static class StructureComparison
{
    private const double SameItem = 0.5;        // an unpaired item this similar elsewhere has moved, not gone
    private const double SameBlock = 0.2;       // blocks with different counts pair only when they share this much wording
    private const double FewShared = 0.15;      // below this an item kept by position is worth a look

    private static readonly Regex ItemRe = new(@"^\s*(?:[-*+]|\d{1,3}[.)])\s+(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex SeparatorRe = new(@"^\s*\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex RuleRe = new(@"^\s*(?:(?:\*\s*){3,}|(?:-\s*){3,}|(?:_\s*){3,})$", RegexOptions.CultureInvariant);
    private static readonly Regex QuoteRe = new(@"^(?:\s*>\s?)+", RegexOptions.CultureInvariant);
    private static readonly Regex WordRe = new(@"[\p{L}\p{N}]{3,}", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
        { "the", "and", "that", "this", "for", "with", "from", "are", "was", "were", "has", "have", "not", "but", "his", "its", "their", "they", "which", "who", "would", "can" };

    internal static HashSet<string> WordSet(string s) =>
        WordRe.Matches(TextUtil.Fold(s)).Select(m => m.Value).Where(w => !Common.Contains(w)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Lists and tables in lines [lo, hi).</summary>
    public static List<Block> Blocks(IReadOnlyList<string> lines, int lo, int hi)
    {
        var res = new List<Block>();
        Block? list = null, table = null;
        var pending = new List<BlockItem>();                                  // table rows seen before the separator row
        var fenced = false;
        var blank = false;

        void EndTable()
        {
            if (table is null) return;
            table.Items.InsertRange(0, pending);                              // no separator row: every line is a row
            pending.Clear();
            if (table.Items.Count > 0) res.Add(table);
            table = null;
        }
        void EndList() { if (list is not null) res.Add(list); list = null; }

        for (var i = lo; i < hi; i++)
        {
            var l = QuoteRe.Replace(lines[i], "");
            var t = l.Trim();
            if (t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal)) { fenced = !fenced; EndTable(); EndList(); continue; }
            if (fenced) continue;

            if (t.StartsWith('|'))
            {
                EndList();
                table ??= new Block { Kind = BlockKind.Table, Line = i + 1 };
                if (table.Header is null && table.Items.Count == 0 && pending.Count > 0 && SeparatorRe.IsMatch(t))
                {
                    table.Header = string.Join(" ", pending.Select(p => p.Text));
                    pending.Clear();
                }
                else if (table.Header is null) pending.Add(new BlockItem { Line = i + 1, Text = Row(t) });
                else table.Items.Add(new BlockItem { Line = i + 1, Text = Row(t) });
                continue;
            }
            EndTable();

            if (t.Length == 0) { blank = true; continue; }
            var m = RuleRe.IsMatch(l) ? Match.Empty : ItemRe.Match(l);
            if (m.Success)
            {
                list ??= new Block { Kind = BlockKind.List, Line = i + 1 };
                list.Items.Add(new BlockItem { Line = i + 1, Text = m.Groups[1].Value.Trim() });
            }
            else if (list is not null && t[0] != '#' && !RuleRe.IsMatch(l) && (!blank || char.IsWhiteSpace(l[0])))
                list.Items[^1].Text += " " + t;                               // continuation of the item above
            else EndList();
            blank = false;
        }
        EndTable();
        EndList();
        return res;
    }

    private static string Row(string t) => string.Join(" | ", t.Trim('|').Split('|').Select(c => c.Trim()));

    private static double Similarity(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return a.Count == b.Count ? 1 : 0;
        var (small, large) = a.Count <= b.Count ? (a, b) : (b, a);
        return 2.0 * small.Count(large.Contains) / (a.Count + b.Count);
    }

    /// <summary>Every original block that lost items, was reworded beyond easy recognition, or had its table heading reworded.</summary>
    public static List<BlockChange> Compare(IReadOnlyList<Block> original, IReadOnlyList<Block> revised)
    {
        var pairs = Pair(original, revised);
        var used = new HashSet<BlockItem>(ReferenceEqualityComparer.Instance);
        var draft = new List<(Block O, Block? R, List<BlockItem> Lost, List<BlockItem> Reworded)>();
        foreach (var (o, r) in pairs)
        {
            if (r is null) { draft.Add((o, null, o.Items.ToList(), [])); continue; }
            if (o.SameAs(r)) { used.UnionWith(r.Items); continue; }
            var match = MatchItems(o.Items, r.Items);
            used.UnionWith(match.Values.Select(v => v.Item));
            draft.Add((o, r, o.Items.Where(i => !match.ContainsKey(i)).ToList(),
                o.Items.Where(i => match.TryGetValue(i, out var v) && v.Similarity < FewShared).ToList()));
        }

        // Items that moved to another list or table of the same kind are not lost.
        var spare = revised.SelectMany(b => b.Items.Select(i => (b.Kind, Item: i))).Where(x => !used.Contains(x.Item)).ToList();
        var res = new List<BlockChange>();
        foreach (var (o, r, lost, reworded) in draft)
        {
            var gone = new List<BlockItem>();
            foreach (var item in lost)
            {
                var best = -1;
                var bestScore = SameItem;
                for (var k = 0; k < spare.Count; k++)
                    if (spare[k].Kind == o.Kind && Similarity(item.Words, spare[k].Item.Words) is var s && s >= bestScore) { best = k; bestScore = s; }
                if (best >= 0) spare.RemoveAt(best); else gone.Add(item);
            }
            var header = o.Kind == BlockKind.Table && r is not null && o.Header != r.Header;
            if (gone.Count > 0 || reworded.Count > 0 || header) res.Add(new BlockChange(o, r, gone, reworded, header));
        }
        return res;
    }

    /// <summary>Pairs min(count) items, most similar first and nearest position on a tie, so the number left over is exactly the number lost.</summary>
    private static Dictionary<BlockItem, (BlockItem Item, double Similarity)> MatchItems(List<BlockItem> o, List<BlockItem> r)
    {
        var res = new Dictionary<BlockItem, (BlockItem, double)>(ReferenceEqualityComparer.Instance);
        var taken = new bool[r.Count];
        var candidates = from i in Enumerable.Range(0, o.Count)
                         from j in Enumerable.Range(0, r.Count)
                         let s = Similarity(o[i].Words, r[j].Words)
                         orderby s < FewShared ? 0 : s descending, Math.Abs(i - j), i
                         select (i, j, s);
        foreach (var (i, j, s) in candidates)
        {
            if (taken[j] || res.ContainsKey(o[i])) continue;
            taken[j] = true;
            res[o[i]] = (r[j], s);
        }
        return res;
    }

    /// <summary>Order-preserving pairing of blocks that maximises shared wording and equal counts.</summary>
    private static List<(Block O, Block? R)> Pair(IReadOnlyList<Block> o, IReadOnlyList<Block> r)
    {
        var res = new List<(Block, Block?)>();
        int head = 0, tailO = o.Count, tailR = r.Count;
        while (head < tailO && head < tailR && o[head].SameAs(r[head])) { res.Add((o[head], r[head])); head++; }
        var tail = new List<(Block, Block?)>();
        while (tailO > head && tailR > head && o[tailO - 1].SameAs(r[tailR - 1])) { tailO--; tailR--; tail.Add((o[tailO], r[tailR])); }

        int n = tailO - head, m = tailR - head;
        var best = new double[n + 1, m + 1];
        var score = new double[n, m];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
            {
                score[i, j] = Score(o[head + i], r[head + j]);
                best[i, j] = Math.Max(best[i + 1, j], best[i, j + 1]);
                if (score[i, j] > 0) best[i, j] = Math.Max(best[i, j], score[i, j] + best[i + 1, j + 1]);
            }
        for (int i = 0, j = 0; i < n;)
        {
            if (j < m && score[i, j] > 0 && best[i, j] == score[i, j] + best[i + 1, j + 1]) { res.Add((o[head + i], r[head + j])); i++; j++; }
            else if (j < m && best[i, j] == best[i, j + 1]) j++;
            else { res.Add((o[head + i], null)); i++; }
        }
        tail.Reverse();
        res.AddRange(tail);
        return res;
    }

    private static double Score(Block o, Block r)
    {
        if (o.Kind != r.Kind) return 0;
        var s = Similarity(o.Words, r.Words);
        var equal = o.Items.Count == r.Items.Count;
        return equal || s >= SameBlock ? 2 * s + (equal ? 0.3 : 0) : 0;
    }
}
