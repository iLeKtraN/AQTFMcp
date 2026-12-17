namespace Aqtf.Validate;

/// <summary>V214: folded (accent- and case-insensitive) presence/absence checks on the staged text.</summary>
public static class TermSweep
{
    public static List<(string Severity, string Message)> Run(string text, IEnumerable<string> absent, IEnumerable<string> present)
    {
        var lines = TextUtil.NormalizeNewlines(text).Split('\n');
        var folded = lines.Select(TextUtil.Fold).ToArray();
        var result = new List<(string, string)>();

        foreach (var t in absent)
        {
            var ft = TextUtil.Fold(t);
            var hits = new List<int>();
            for (var i = 0; i < folded.Length; i++)
                if (folded[i].Contains(ft, StringComparison.Ordinal)) hits.Add(i + 1);
            if (hits.Count > 0)
                result.Add(("fail", $"term {TextUtil.PyRepr(t)} still present at lines {TextUtil.PyList(hits.Take(8))}{(hits.Count > 8 ? "…" : "")}"));
        }
        foreach (var t in present)
        {
            var ft = TextUtil.Fold(t);
            if (!folded.Any(l => l.Contains(ft, StringComparison.Ordinal)))
                result.Add(("fail", $"required term {TextUtil.PyRepr(t)} not found"));
        }
        return result;
    }
}
