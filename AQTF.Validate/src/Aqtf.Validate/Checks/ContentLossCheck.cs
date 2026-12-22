using Aqtf.Validate.Comparison;

namespace Aqtf.Validate.Checks;

/// <summary>V303 content_loss: list items and table rows of the body that the edit removed. Info only, so it never gates.</summary>
public static class ContentLossCheck
{
    public static IEnumerable<Finding> Run(CheckInput c)
    {
        var b = c.Baseline.D;
        var t = c.Target.D;
        foreach (var x in StructureComparison.Compare(StructureComparison.Blocks(b.L, b.B0, b.B1), StructureComparison.Blocks(t.L, t.B0, t.B1)))
        {
            if (x.Lost.Count == 0) continue;
            var table = x.Original.Kind == BlockKind.Table;
            var section = b.H.LastOrDefault(h => h.Num is not null && h.Line < x.Original.Line)?.Num;
            var lost = string.Join("; ", x.Lost.Take(4).Select(i => $"'{Short(i.Text)}'")) + (x.Lost.Count > 4 ? $"; and {x.Lost.Count - 4} more" : "");
            yield return new Finding
            {
                Check = "V303", Name = "content_loss", Severity = Severity.Info, Code = table ? "TABLE_ROWS_LOST" : "LIST_ITEMS_LOST",
                Message = $"§{section}: a {(table ? "table" : "list")} of {x.Original.Items.Count} at baseline line {x.Original.Line} " +
                          (x.Revised is null ? "has no counterpart" : $"now has {x.Revised.Items.Count}") + $"; probably gone: {lost}",
                Key = $"loss:{x.Original.Kind}:{x.Original.Items[0].Text}", Line = x.Original.Line, Section = section,
                Evidence = string.Join("|", x.Lost.Select(i => i.Text)),
            };
        }
    }

    private static string Short(string s) => s.Length > 80 ? s[..80].TrimEnd() + "…" : s;
}
