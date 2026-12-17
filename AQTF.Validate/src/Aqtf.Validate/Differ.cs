namespace Aqtf.Validate;

public sealed class RelationDiff
{
    public OrderedMap<string, Violation> New { get; } = new();
    public OrderedMap<string, Violation> Resolved { get; } = new();
    public OrderedMap<string, Violation> Inherited { get; } = new();
}

/// <summary>
/// Violation-set differencing: new = staged − baseline (these gate), resolved = baseline − staged,
/// inherited = in both. Because it compares the whole violation set it catches indirect effects exactly
/// (an index entry orphaned by a removed citation shows up as a new V203 with no special case).
/// </summary>
public static class Differ
{
    public static readonly string[] AlwaysReported = { "V201", "V202", "V203", "V204", "V205", "V211", "V212", "V301" };

    public static SortedDictionary<string, RelationDiff> Diff(Analysis baseline, Analysis staged)
    {
        var rels = new HashSet<string>(baseline.V.Keys, StringComparer.Ordinal);
        rels.UnionWith(staged.V.Keys);
        rels.UnionWith(AlwaysReported);

        var output = new SortedDictionary<string, RelationDiff>(StringComparer.Ordinal);
        foreach (var rel in rels)
        {
            baseline.V.TryGetValue(rel, out var b);
            staged.V.TryGetValue(rel, out var s);
            var rd = new RelationDiff();
            if (s is not null)
                foreach (var (k, v) in s)
                {
                    if (b is not null && b.ContainsKey(k)) rd.Inherited[k] = v;
                    else { v.Cause = Cause(rel, v, baseline, staged); rd.New[k] = v; }
                }
            if (b is not null)
                foreach (var (k, v) in b)
                    if (s is null || !s.ContainsKey(k)) rd.Resolved[k] = v;
            output[rel] = rd;
        }
        return output;
    }

    /// <summary>Explains a new violation that is an indirect effect of the edit.</summary>
    private static string? Cause(string rel, Violation v, Analysis baseline, Analysis staged)
    {
        if (rel == "V203" && v.Ref is { } r)
        {
            var gone = baseline.Body.Keys
                .Where(b => Scripture.Overlaps(b, r) && !staged.Body.ContainsKey(b))
                .Select(Scripture.Format).OrderBy(x => x, StringComparer.Ordinal).ToList();
            return gone.Count > 0 ? "body citation(s) removed in this edit: " + string.Join(", ", gone) : null;
        }
        if (rel == "V211")
        {
            var key = v.Key[(v.Key.IndexOf('|') + 1)..];
            var e = baseline.Entries.FirstOrDefault(x => x.Keyed && x.Key == key);
            return e is { L1.Count: > 0 }
                ? $"Level 1 support removed in this edit (baseline lines {TextUtil.PyList(e.L1.Take(3).Select(i => i + 1))})"
                : "entry has no body support";
        }
        return null;
    }
}
