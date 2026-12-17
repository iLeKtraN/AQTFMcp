using System.Text;

namespace Aqtf.Validate.Editing;

/// <summary>An edit that cannot be applied. The message says what to change in the request.</summary>
public sealed class EditException(string message) : Exception(message);

/// <summary>
/// One text-level operation on the framework document. <c>replace</c> and <c>delete</c> locate <see cref="Old"/>; <c>insert</c> locates
/// <see cref="Anchor"/>. The located text must occur exactly once inside the scope (the named section's subtree, or the whole document).
/// </summary>
public sealed record EditOp
{
    public int Seq { get; init; }
    public string Kind { get; init; } = "";
    public string? Section { get; init; }
    public string? Old { get; init; }
    public string? New { get; init; }
    public string? Anchor { get; init; }
    public string? Text { get; init; }
    /// <summary>insert only: "after" (default) or "before" the anchor.</summary>
    public string? Position { get; init; }
    /// <summary>null for stage_edit; the owning tool for derived operations (for example "bump_version"), which may touch version markers.</summary>
    public string? Via { get; init; }
}

public sealed record EditOutcome(string Text, int Line, int Removed, int Added);

public static class TextEdits
{
    public static readonly string[] Kinds = { "replace", "insert", "delete" };

    private static string Clean(string s) => TextUtil.NormalizeNewlines(s).Normalize(NormalizationForm.FormC);

    /// <summary>NFC and LF for every text field of the operation; <paramref name="changed"/> counts the fields that were altered.</summary>
    public static EditOp Canonical(EditOp op, out int changed)
    {
        var n = 0;
        string? C(string? s)
        {
            if (s is null) return null;
            var c = Clean(s);
            if (!string.Equals(c, s, StringComparison.Ordinal)) n++;
            return c;
        }
        var res = op with { Old = C(op.Old), New = C(op.New), Anchor = C(op.Anchor), Text = C(op.Text) };
        changed = n;
        return res;
    }

    public static EditOutcome Apply(string text, EditOp op)
    {
        if (!Kinds.Contains(op.Kind, StringComparer.Ordinal))
            throw new EditException($"kind must be one of {string.Join(", ", Kinds)}, not '{op.Kind}'.");
        var (lo, hi) = Scope(text, op.Section);
        string find, replacement;
        int at;
        switch (op.Kind)
        {
            case "replace":
            case "delete":
                if (string.IsNullOrEmpty(op.Old)) throw new EditException($"{op.Kind} needs a non-empty 'old' (the exact text to find).");
                if (op.Kind == "replace" && op.New is null) throw new EditException("replace needs 'new' (use an empty string to delete, or kind 'delete').");
                if (op.Kind == "delete" && op.New is not null) throw new EditException("delete takes no 'new'.");
                find = op.Old;
                replacement = op.Kind == "delete" ? "" : op.New!;
                if (string.Equals(find, replacement, StringComparison.Ordinal)) throw new EditException("'old' and 'new' are identical; nothing would change.");
                at = Locate(text, find, lo, hi, op.Section, "old");
                return Splice(text, at, find.Length, replacement);
            default:   // insert
                if (string.IsNullOrEmpty(op.Anchor)) throw new EditException("insert needs a non-empty 'anchor' (exact text that occurs once).");
                if (string.IsNullOrEmpty(op.Text)) throw new EditException("insert needs non-empty 'text'.");
                var pos = op.Position ?? "after";
                if (pos is not ("after" or "before")) throw new EditException("'position' must be 'after' or 'before'.");
                at = Locate(text, op.Anchor, lo, hi, op.Section, "anchor");
                return pos == "after" ? Splice(text, at + op.Anchor.Length, 0, op.Text) : Splice(text, at, 0, op.Text);
        }
    }

    /// <summary>Applies operations in order; used both to stage an edit and to replay the manifest (V002).</summary>
    public static string Replay(string baseText, IEnumerable<EditOp> ops)
    {
        var t = baseText;
        foreach (var op in ops) t = Apply(t, op).Text;
        return t;
    }

    private static EditOutcome Splice(string text, int at, int remove, string insert)
    {
        var line = 1;
        for (var i = 0; i < at && i < text.Length; i++) if (text[i] == '\n') line++;
        return new EditOutcome(text.Remove(at, remove).Insert(at, insert), line, remove, insert.Length);
    }

    private static (int Lo, int Hi) Scope(string text, string? section)
    {
        if (string.IsNullOrWhiteSpace(section)) return (0, text.Length);
        var num = section.Trim().TrimStart('§').Trim().TrimEnd('.');
        Doc d;
        try { d = new Doc(text); }
        catch (InvalidDataException) { throw new EditException("The document has no §1/§21 structure, so 'section' cannot be used."); }
        if (!d.Pos.ContainsKey(num)) throw new EditException($"No heading numbered '{num}'; 'section' takes a number such as '8.10'.");
        var (a, b) = d.Subtree(num);
        var starts = new List<int>(d.L.Length + 1) { 0 };
        foreach (var l in d.L) starts.Add(starts[^1] + l.Length + 1);
        return (starts[a], b >= d.L.Length ? text.Length : starts[b]);
    }

    private static int Locate(string text, string find, int lo, int hi, string? section, string what)
    {
        var hits = new List<int>();
        for (var i = text.IndexOf(find, lo, hi - lo, StringComparison.Ordinal); i >= 0 && hits.Count < 6;
             i = i + 1 < hi ? text.IndexOf(find, i + 1, hi - i - 1, StringComparison.Ordinal) : -1)
            hits.Add(i);
        if (hits.Count == 1) return hits[0];
        var where = string.IsNullOrWhiteSpace(section) ? "the document" : $"§{section.Trim().TrimStart('§')}";
        if (hits.Count > 1)
        {
            var lines = hits.Select(h => text.AsSpan(0, h).Count('\n') + 1);
            throw new EditException($"'{what}' occurs {(hits.Count >= 6 ? "6 or more" : hits.Count.ToString())} times in {where} (lines {string.Join(", ", lines)}); " +
                                    "lengthen it until it is unique, or narrow it with 'section'.");
        }
        var outside = (lo > 0 || hi < text.Length) && text.Contains(find, StringComparison.Ordinal);
        if (outside) throw new EditException($"'{what}' was not found in {where}, but it does occur elsewhere in the document; check 'section'.");
        var squashed = System.Text.RegularExpressions.Regex.Replace(find, @"\s+", " ");
        var near = !string.Equals(squashed, find, StringComparison.Ordinal)
                   && System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Contains(squashed, StringComparison.Ordinal);
        throw new EditException($"'{what}' was not found in {where}." + (near ? " It matches if whitespace or line breaks are ignored; copy the text exactly." : " Copy it exactly from get_section output."));
    }
}
