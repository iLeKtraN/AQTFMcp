namespace Aqtf.Validate.Checks;

public static class CheckRunner
{
    public static IReadOnlyList<Finding> Run(CheckInput c)
    {
        var all = new List<Finding>();
        all.AddRange(ChangeScopeCheck.Run(c));
        all.AddRange(StructureChecks.Run(c));
        all.AddRange(CitationChecks.Run(c));
        all.AddRange(ContentLossCheck.Run(c));
        all.AddRange(ProseChecks.Run(c));
        all.AddRange(ChangelogChecks.Run(c));
        return all
            .OrderBy(f => f.Check, StringComparer.Ordinal)
            .ThenBy(f => f.Line ?? 0)
            .ThenBy(f => f.Key, StringComparer.Ordinal)
            .ToList();
    }
}
