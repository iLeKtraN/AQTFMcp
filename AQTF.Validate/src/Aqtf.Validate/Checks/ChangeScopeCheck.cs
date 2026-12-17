using Aqtf.Validate.Editing;

namespace Aqtf.Validate.Checks;

/// <summary>V002 change_scope: with a stage manifest, the staged framework must equal the base with exactly the declared operations replayed.</summary>
public static class ChangeScopeCheck
{
    public static IEnumerable<Finding> Run(CheckInput c)
    {
        if (c.Manifest is null) yield break;
        string? replayed = null, failure = null;
        try { replayed = TextEdits.Replay(TextUtil.NormalizeNewlines(c.BaselineText), c.Manifest); }
        catch (EditException ex) { failure = ex.Message; }
        if (replayed is null)
        {
            yield return F("OP_DOES_NOT_APPLY", $"a declared operation no longer applies to the base: {failure}", "replay", failure ?? "");
            yield break;
        }
        var staged = TextUtil.NormalizeNewlines(c.TargetText);
        if (string.Equals(replayed, staged, StringComparison.Ordinal)) yield break;
        var a = replayed.Split('\n');
        var b = staged.Split('\n');
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        yield return F("CHANGE_OUTSIDE_MANIFEST", $"the staged framework differs from base + declared operations, first at line {i + 1}; it was edited outside stage_edit",
            "scope", b.ElementAtOrDefault(i) ?? "", i + 1);
    }

    private static Finding F(string code, string msg, string key, string evidence, int? line = null) => new()
    {
        Check = "V002", Name = "change_scope", Severity = Severity.Fail, Code = code, Message = msg, Key = key, Evidence = evidence, Line = line,
    };
}
