using System.Text.RegularExpressions;

namespace Aqtf.Validate;

public sealed record Heading(int Line, int Level, string? Num, string Title);

/// <summary>The framework document as lines plus its heading structure.</summary>
public sealed class Doc
{
    private static readonly Regex HeadRe = new(@"^(#{2,4})\s+(.*?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex NumRe = new(@"^(\d+(?:\.\d+)*)\.?\s+(.*)$", RegexOptions.CultureInvariant);

    public string[] L { get; }
    public List<Heading> H { get; } = new();
    public Dictionary<string, (int Line, int Level)> Pos { get; } = new(StringComparer.Ordinal);
    /// <summary>First line of §1 and first line of §21: the body is [B0, B1).</summary>
    public int B0 { get; }
    public int B1 { get; }
    /// <summary>Top-level (##) numbered headings, in document order.</summary>
    public List<(int Line, string Num)> Top { get; } = new();

    public Doc(string text)
    {
        L = TextUtil.NormalizeNewlines(text).Split('\n');
        for (var i = 0; i < L.Length; i++)
        {
            var m = HeadRe.Match(L[i]);
            if (!m.Success) continue;
            var n = NumRe.Match(m.Groups[2].Value);
            H.Add(new Heading(i, m.Groups[1].Length, n.Success ? n.Groups[1].Value : null, m.Groups[2].Value));
        }
        foreach (var h in H)
            if (h.Num is not null) Pos[h.Num] = (h.Line, h.Level);            // last duplicate wins
        if (!Pos.TryGetValue("1", out var p1) || !Pos.TryGetValue("21", out var p21))
            throw new InvalidDataException("Document has no heading numbered '1' and/or '21'; cannot locate the body.");
        B0 = p1.Line;
        B1 = p21.Line;
        foreach (var h in H)
            if (h.Level == 2 && h.Num is not null) Top.Add((h.Line, h.Num));
    }

    /// <summary>[start, end) of a numbered heading and everything beneath it.</summary>
    public (int Lo, int Hi) Subtree(string num)
    {
        if (!Pos.TryGetValue(num, out var p)) throw new KeyNotFoundException($"No heading numbered '{num}'.");
        foreach (var h in H)
            if (h.Line > p.Line && h.Level <= p.Level) return (p.Line, h.Line);
        return (p.Line, L.Length);
    }

    /// <summary>Number of the top-level section containing a line (null before the first).</summary>
    public string? TopOf(int line)
    {
        int lo = 0, hi = Top.Count;                                         // bisect_right on line numbers
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (line < Top[mid].Line) hi = mid; else lo = mid + 1;
        }
        return lo - 1 >= 0 ? Top[lo - 1].Num : null;
    }
}
