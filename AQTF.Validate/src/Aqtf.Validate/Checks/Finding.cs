using System.Security.Cryptography;
using System.Text;

namespace Aqtf.Validate.Checks;

public enum Severity { Info, Warn, Fail, Error }

/// <summary>
/// One result of a catalog check (V0xx, V1xx, V210, V213, V302, V4xx, V5xx, V6xx). <see cref="Key"/> is the stable identity used for
/// set differencing and must not contain line numbers. <see cref="IsNew"/> is false for debt inherited from the baseline.
/// </summary>
public sealed class Finding
{
    public required string Check { get; init; }
    public required string Name { get; init; }
    public required Severity Severity { get; init; }
    public required string Code { get; init; }
    public required string Message { get; init; }
    public required string Key { get; init; }
    public int? Line { get; init; }
    public string? Section { get; init; }
    public string? Evidence { get; init; }
    public string? Cause { get; init; }
    public bool IsNew { get; init; } = true;

    /// <summary><c>V401:3fa91c0b2d</c>: check id plus the first 10 hex digits of sha256(key + evidence). Evidence change lapses an acknowledgement.</summary>
    public string Id
    {
        get
        {
            var h = SHA256.HashData(Encoding.UTF8.GetBytes(Key + "\n" + (Evidence ?? "")));
            return Check + ":" + Convert.ToHexString(h)[..10].ToLowerInvariant();
        }
    }

    public Finding AsInherited(Severity s) => new()
    {
        Check = Check, Name = Name, Severity = s, Code = Code, Message = Message, Key = Key, Line = Line,
        Section = Section, Evidence = Evidence, Cause = Cause, IsNew = false,
    };
}

/// <summary>Facts about the raw bytes of a file that the decoded string no longer carries (V001).</summary>
public sealed record FileFacts(bool HadBom = false, bool InvalidUtf8 = false, bool HasCr = false)
{
    public static FileFacts FromBytes(byte[] bytes)
    {
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var invalid = false;
        try { new UTF8Encoding(false, true).GetString(bytes); } catch (DecoderFallbackException) { invalid = true; }
        return new FileFacts(bom, invalid, Array.IndexOf(bytes, (byte)'\r') >= 0);
    }
}

/// <summary>What the author declares about the edit (spec §2.1 <c>expect</c>).</summary>
public sealed record Expectations(
    string? Version = null,
    IReadOnlyList<string>? HeadingsAdded = null,
    IReadOnlyList<string>? HeadingsRemoved = null,
    IReadOnlyList<(string From, string To)>? HeadingsRenamed = null)
{
    /// <summary>Heading changes are enforced only once the author has declared at least one of the three lists (an empty list means "none").</summary>
    public bool DeclaresHeadings => HeadingsAdded is not null || HeadingsRemoved is not null || HeadingsRenamed is not null;
}

/// <summary>Everything a catalog check can see.</summary>
public sealed class CheckInput
{
    public required Analysis Baseline { get; init; }
    public required Analysis Target { get; init; }
    public required string BaselineText { get; init; }
    public required string TargetText { get; init; }
    public string? BaselineChangelog { get; init; }
    public string? TargetChangelog { get; init; }
    public FileFacts BaselineFacts { get; init; } = new();
    public FileFacts TargetFacts { get; init; } = new();
    public required string Phase { get; init; }
    public required string Scope { get; init; }
    public required Expectations Expect { get; init; }
    /// <summary>The stage's declared operations; null when the target is not a stage (V002 is then not evaluated).</summary>
    public IReadOnlyList<Editing.EditOp>? Manifest { get; init; }
}

internal static class FindingSets
{
    /// <summary>new = staged − baseline (at <paramref name="newSev"/>); inherited = both (info, or <paramref name="inheritedSev"/> in full scope).</summary>
    public static IEnumerable<Finding> Diff(IEnumerable<Finding> baseline, IEnumerable<Finding> staged,
        Severity newSev, Severity inheritedSev, string scope)
    {
        var b = new HashSet<string>(baseline.Select(f => f.Key), StringComparer.Ordinal);
        foreach (var f in staged)
            yield return b.Contains(f.Key)
                ? f.AsInherited(scope == "full" ? inheritedSev : Severity.Info)
                : Rebadge(f, newSev);
    }

    private static Finding Rebadge(Finding f, Severity s) => f.Severity == s ? f : new Finding
    {
        Check = f.Check, Name = f.Name, Severity = s, Code = f.Code, Message = f.Message, Key = f.Key, Line = f.Line,
        Section = f.Section, Evidence = f.Evidence, Cause = f.Cause, IsNew = true,
    };

    public static string StripNumber(string headingText) =>
        System.Text.RegularExpressions.Regex.Replace(headingText, @"^\d+(?:\.\d+)*\.?\s+", "");
}
