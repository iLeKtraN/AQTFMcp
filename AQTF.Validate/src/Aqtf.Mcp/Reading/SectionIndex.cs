using System.Text.RegularExpressions;
using Aqtf.Validate;

namespace Aqtf.Mcp.Reading;

/// <summary>A heading (or, in a changelog, a version entry) with the extent of the text it owns. Lines are 0-based.</summary>
public sealed record SectionNode(
    int Index, int Line, int Level, string? Num, string Title, string Label,
    int OwnEnd, int SubtreeEnd, int Parent, bool IsEntry);

/// <summary>
/// The outline of a markdown document. Headings are #..###### outside code fences; for changelogs, entries that
/// begin "*Version X.YY:" are treated as level-2 sections because the changelog has no headings of its own.
/// </summary>
public sealed class SectionIndex
{
    private static readonly Regex HeadRe = new(@"^(#{1,6})\s+(.*?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex NumRe = new(@"^§?(\d+(?:\.\d+)*)\.?\s+(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex EntryRe = new(@"^\*{1,2}Version\s+(\d+(?:\.\d+)+)\s*[:—–\-]?\s*(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex PrefixRe = new(@"^(?:version\s+|v(?=\d))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public IReadOnlyList<SectionNode> Nodes { get; }
    public int LineCount { get; }

    private SectionIndex(List<SectionNode> nodes, int lineCount) { Nodes = nodes; LineCount = lineCount; }

    public static SectionIndex Build(string[] lines, bool changelogEntries)
    {
        var raw = new List<(int Line, int Level, string? Num, string Title, bool Entry)>();
        var fenced = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            var t = l.TrimStart();
            if (t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal)) { fenced = !fenced; continue; }
            if (fenced) continue;

            var m = HeadRe.Match(l);
            if (m.Success)
            {
                var text = m.Groups[2].Value.Replace("**", "").Trim();
                var n = NumRe.Match(text);
                raw.Add((i, m.Groups[1].Length, n.Success ? n.Groups[1].Value : null, n.Success ? n.Groups[2].Value.Trim() : text, false));
            }
            else if (changelogEntries && EntryRe.Match(l) is { Success: true } e)
            {
                var title = e.Groups[2].Value.Trim().Trim('*').Trim();
                var cut = title.IndexOf(". ", StringComparison.Ordinal);
                if (cut is > 0 and < 120) title = title[..cut];
                else if (title.Length > 100) title = title[..100].TrimEnd() + "…";
                raw.Add((i, 2, e.Groups[1].Value, title, true));
            }
        }

        var nodes = new List<SectionNode>(raw.Count);
        var stack = new Stack<int>();
        for (var k = 0; k < raw.Count; k++)
        {
            var r = raw[k];
            while (stack.Count > 0 && raw[stack.Peek()].Level >= r.Level) stack.Pop();
            var parent = stack.Count > 0 ? stack.Peek() : -1;
            stack.Push(k);
            var ownEnd = k + 1 < raw.Count ? raw[k + 1].Line : lines.Length;
            var subEnd = lines.Length;
            for (var j = k + 1; j < raw.Count; j++)
                if (raw[j].Level <= r.Level) { subEnd = raw[j].Line; break; }
            var label = r.Entry ? $"Version {r.Num}" : r.Num is null ? r.Title : $"§{r.Num} {r.Title}";
            nodes.Add(new SectionNode(k, r.Line, r.Level, r.Num, r.Title, label, ownEnd, subEnd, parent, r.Entry));
        }
        return new SectionIndex(nodes, lines.Length);
    }

    /// <summary>The heading a line belongs to (the nearest one above it), or null before the first heading.</summary>
    public SectionNode? At(int line)
    {
        int lo = 0, hi = Nodes.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Nodes[mid].Line <= line) lo = mid + 1; else hi = mid;
        }
        return lo == 0 ? null : Nodes[lo - 1];
    }

    /// <summary>The top-level section containing a node (level 2 in the framework; the node itself if it has no parent).</summary>
    public SectionNode TopOf(SectionNode n)
    {
        while (n.Parent >= 0 && Nodes[n.Parent].Level >= 2) n = Nodes[n.Parent];
        return n;
    }

    public string TopLabelAt(int line) => At(line) is { } n ? TopOf(n).Label : "(preamble)";
    public string LabelAt(int line) => At(line)?.Label ?? "(preamble)";

    public static string NormalizeNumber(string q) => PrefixRe.Replace(q.Trim().TrimStart('§').Trim(), "").TrimEnd('.');

    public IReadOnlyList<SectionNode> FindByNumber(string q)
    {
        var num = NormalizeNumber(q);
        return Nodes.Where(n => n.Num == num).ToList();
    }

    /// <summary>Case- and accent-insensitive: exact title matches if there are any, otherwise titles containing the text.</summary>
    public IReadOnlyList<SectionNode> FindByTitle(string q)
    {
        var f = TextUtil.Fold(q).Trim();
        if (f.Length == 0) return Array.Empty<SectionNode>();
        var exact = Nodes.Where(n => TextUtil.Fold(n.Title).Trim() == f).ToList();
        return exact.Count > 0 ? exact : Nodes.Where(n => TextUtil.Fold(n.Title).Contains(f, StringComparison.Ordinal)).ToList();
    }

    /// <summary>Resolves "8.10", "§8.10", "v2.07" or a title fragment to exactly one section, or throws with the candidates.</summary>
    public SectionNode Resolve(string selector)
    {
        var byNum = FindByNumber(selector);
        var found = byNum.Count > 0 ? byNum : FindByTitle(selector);
        if (found.Count == 1) return found[0];
        if (found.Count == 0)
            throw new ToolInputException($"No section matches '{selector}'. Call get_section without 'section' for the outline.");
        throw new ToolInputException($"'{selector}' matches {found.Count} sections; use one of: " +
            string.Join("; ", found.Take(12).Select(n => $"{n.Label} (line {n.Line + 1})")) + (found.Count > 12 ? "; …" : ""));
    }
}
