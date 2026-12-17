namespace Aqtf.Validate;

/// <summary>One finding. <see cref="Key"/> is the stable identity used for differencing.</summary>
public sealed class Violation
{
    public required string Rel { get; init; }
    public required string Key { get; init; }
    public required string Msg { get; init; }
    public int? Line { get; init; }
    public string? Section { get; init; }
    public Ref? Ref { get; init; }
    public string? Where { get; init; }
    public bool? Level2 { get; init; }
    public string? Cause { get; set; }
}

public sealed class BibEntry
{
    public required int Line { get; init; }
    public required string Text { get; init; }
    public bool Keyed { get; set; }
    public string Surname { get; set; } = "";
    public string Year { get; set; } = "";
    public string Key { get; set; } = "";
    public List<string> Toks { get; set; } = new();
    public string Label { get; set; } = "";
    public List<int> L1 { get; set; } = new();
    public bool L2 { get; set; }
    internal System.Text.RegularExpressions.Regex? Support { get; set; }
}
