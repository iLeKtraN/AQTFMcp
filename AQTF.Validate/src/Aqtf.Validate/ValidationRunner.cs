using System.Text;
using System.Text.Json.Nodes;
using Aqtf.Validate.Checks;

namespace Aqtf.Validate;

public sealed record ValidationOptions(
    string Scope = "delta",
    IReadOnlyList<string>? Absent = null,
    IReadOnlyList<string>? Present = null,
    int Show = 10,
    string Phase = "pre_bump",
    Expectations? Expect = null,
    IReadOnlyCollection<string>? Ack = null,
    string? BaselineChangelog = null,
    string? TargetChangelog = null,
    FileFacts? BaselineFacts = null,
    FileFacts? TargetFacts = null,
    IReadOnlyList<Editing.EditOp>? Manifest = null);

public sealed class ValidationResult
{
    public required string BaselineLabel { get; init; }
    public required string TargetLabel { get; init; }
    public required ValidationOptions Options { get; init; }
    public required IReadOnlyDictionary<string, RelationDiff> Diff { get; init; }
    public required IReadOnlyList<(string Severity, string Message)> Sweep { get; init; }
    public IReadOnlyList<Finding> Findings { get; init; } = Array.Empty<Finding>();
    /// <summary>Failures from the citation engine plus the term sweep.</summary>
    public int NewFailures => Diff.Values.Sum(v => v.New.Count) + Sweep.Count;
    public IEnumerable<Finding> Gating => Findings.Where(f => f.IsNew && (f.Severity is Severity.Fail or Severity.Error || (f.Severity == Severity.Warn && !IsAcked(f))));
    public bool IsAcked(Finding f) => Options.Ack?.Contains(f.Id, StringComparer.Ordinal) == true;
    public int Count(Severity s) => Findings.Count(f => f.IsNew && f.Severity == s);
    public bool GateOpen => NewFailures == 0 && !Gating.Any();
}

/// <summary>Runs the engine on two texts. No I/O, so the CLI, the MCP tool and the tests share one path.</summary>
public static class ValidationRunner
{
    public static ValidationResult Run(string baselineText, string targetText, ValidationOptions options,
        string baselineLabel = "baseline", string targetLabel = "target")
    {
        if (options.Scope is not ("delta" or "full"))
            throw new ArgumentException($"scope must be 'delta' or 'full', not '{options.Scope}'.", nameof(options));
        if (options.Phase is not ("pre_bump" or "final"))
            throw new ArgumentException($"phase must be 'pre_bump' or 'final', not '{options.Phase}'.", nameof(options));
        var ba = new Analysis(baselineText);
        var ta = new Analysis(targetText);
        var diff = Differ.Diff(ba, ta);
        var findings = CheckRunner.Run(new CheckInput
        {
            Baseline = ba, Target = ta, BaselineText = TextUtil.NormalizeNewlines(baselineText) == baselineText ? baselineText : baselineText,
            TargetText = targetText, BaselineChangelog = options.BaselineChangelog, TargetChangelog = options.TargetChangelog,
            BaselineFacts = options.BaselineFacts ?? new FileFacts(), TargetFacts = options.TargetFacts ?? new FileFacts(),
            Phase = options.Phase, Scope = options.Scope, Expect = options.Expect ?? new Expectations(), Manifest = options.Manifest,
        });
        var sweep = TermSweep.Run(targetText, options.Absent ?? Array.Empty<string>(), options.Present ?? Array.Empty<string>());
        return new ValidationResult
        {
            BaselineLabel = baselineLabel, TargetLabel = targetLabel, Options = options, Diff = diff, Sweep = sweep, Findings = findings,
        };
    }
}

public static class ValidationReport
{
    private static string Sev(Severity s) => s switch { Severity.Fail => "FAIL", Severity.Warn => "WARN", Severity.Error => "ERROR", _ => "info" };

    public static string ToText(ValidationResult r)
    {
        var sb = new StringBuilder();
        var o = r.Options;
        var fails = r.NewFailures + r.Count(Severity.Fail);
        var warns = r.Count(Severity.Warn);
        var acked = r.Findings.Count(f => f.IsNew && f.Severity == Severity.Warn && r.IsAcked(f));
        sb.AppendLine($"validate  {r.TargetLabel} vs {r.BaselineLabel}  phase={o.Phase}  scope={o.Scope}");
        sb.AppendLine($"GATE {(r.GateOpen ? "OPEN" : "CLOSED")}   fail {fails}   warn {warns}{(acked > 0 ? $" ({acked} acknowledged)" : "")}   error {r.Count(Severity.Error)}   info {r.Count(Severity.Info)}");
        sb.AppendLine($"{"check",-6} {"new",5} {"resolved",9} {"inherited",10}");
        foreach (var (rel, v) in r.Diff)
            sb.AppendLine($"{rel,-6} {v.New.Count,5} {v.Resolved.Count,9} {v.Inherited.Count,10}");
        foreach (var (_, v) in r.Diff)
            foreach (var (_, i) in v.New.Take(o.Show))
            {
                sb.AppendLine($"  FAIL {i.Rel}  {i.Msg}" + (i.Line is { } ln && ln != 0 ? $"  [line {ln}]" : ""));
                if (i.Cause is not null) sb.AppendLine($"        cause: {i.Cause}");
            }
        foreach (var (_, m) in r.Sweep) sb.AppendLine($"  FAIL V214  {m}");

        var perCheck = r.Findings.GroupBy(f => f.Check).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        if (perCheck.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"{"check",-6} {"name",-24} {"fail",4} {"warn",4} {"err",3} {"info",4} {"inherited",9}");
            foreach (var g in perCheck)
            {
                var n = g.Where(f => f.IsNew).ToList();
                sb.AppendLine($"{g.Key,-6} {g.First().Name,-24} {n.Count(f => f.Severity == Severity.Fail),4} {n.Count(f => f.Severity == Severity.Warn),4} " +
                              $"{n.Count(f => f.Severity == Severity.Error),3} {n.Count(f => f.Severity == Severity.Info),4} {g.Count(f => !f.IsNew),9}");
            }
        }
        foreach (var g in perCheck)
        {
            var shown = g.Where(f => f.IsNew && f.Severity != Severity.Info).Take(o.Show).ToList();
            foreach (var f in shown)
            {
                sb.AppendLine($"  {Sev(f.Severity)} {f.Check}  {f.Message}" + (f.Line is { } ln ? $"  [line {ln}]" : "") + (r.IsAcked(f) ? "  (acknowledged)" : "") + $"  id {f.Id}");
                if (f.Cause is not null) sb.AppendLine($"        cause: {f.Cause}");
            }
            var hidden = g.Count(f => f.IsNew && f.Severity != Severity.Info) - shown.Count;
            if (hidden > 0) sb.AppendLine($"  … {hidden} more {g.Key} finding(s) not listed (raise 'show')");
            foreach (var f in g.Where(f => f.IsNew && f.Severity == Severity.Info).Take(o.Show))
                sb.AppendLine($"  info {f.Check}  {f.Message}");
        }
        if (o.Scope == "full")
        {
            foreach (var (_, v) in r.Diff)
                foreach (var (_, i) in v.Inherited.Take(o.Show))
                    sb.AppendLine($"  warn {i.Rel}  {i.Msg}");
            foreach (var f in r.Findings.Where(f => !f.IsNew && f.Severity >= Severity.Warn).Take(o.Show * 4))
                sb.AppendLine($"  warn {f.Check}  {f.Message}");
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static JsonObject ToJson(ValidationResult r)
    {
        var relations = new JsonObject();
        var news = new JsonObject();
        foreach (var (rel, v) in r.Diff)
        {
            relations[rel] = new JsonObject { ["new"] = v.New.Count, ["resolved"] = v.Resolved.Count, ["inherited"] = v.Inherited.Count };
            if (v.New.Count == 0) continue;
            var arr = new JsonArray();
            foreach (var (k, i) in v.New)
            {
                var item = new JsonObject { ["key"] = k, ["msg"] = i.Msg };
                if (i.Line is not null) item["line"] = i.Line.Value;
                item["cause"] = i.Cause;
                arr.Add(item);
            }
            news[rel] = arr;
        }
        var sweep = new JsonArray();
        foreach (var (sev, m) in r.Sweep) sweep.Add(new JsonArray(sev, m));

        var findings = new JsonArray();
        foreach (var f in r.Findings.Where(f => f.IsNew))
        {
            var item = new JsonObject
            {
                ["id"] = f.Id, ["check"] = f.Check, ["name"] = f.Name, ["severity"] = f.Severity.ToString().ToLowerInvariant(),
                ["code"] = f.Code, ["message"] = f.Message,
            };
            if (f.Line is not null) item["line"] = f.Line.Value;
            if (f.Section is not null) item["section"] = f.Section;
            if (f.Cause is not null) item["cause"] = f.Cause;
            if (f.Severity == Severity.Warn) item["acknowledged"] = r.IsAcked(f);
            findings.Add(item);
        }
        var checks = new JsonObject();
        foreach (var g in r.Findings.GroupBy(f => f.Check).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var n = g.Where(f => f.IsNew).ToList();
            checks[g.Key] = new JsonObject
            {
                ["name"] = g.First().Name,
                ["fail"] = n.Count(f => f.Severity == Severity.Fail), ["warn"] = n.Count(f => f.Severity == Severity.Warn),
                ["error"] = n.Count(f => f.Severity == Severity.Error), ["info"] = n.Count(f => f.Severity == Severity.Info),
                ["inherited"] = g.Count(f => !f.IsNew),
            };
        }
        var acked = r.Findings.Count(f => f.IsNew && f.Severity == Severity.Warn && r.IsAcked(f));
        return new JsonObject
        {
            ["gate"] = r.GateOpen ? "open" : "closed",
            ["engineGate"] = r.NewFailures == 0 ? "open" : "closed",
            ["phase"] = r.Options.Phase,
            ["summary"] = new JsonObject
            {
                ["fail"] = r.NewFailures + r.Count(Severity.Fail), ["warn"] = r.Count(Severity.Warn), ["error"] = r.Count(Severity.Error),
                ["info"] = r.Count(Severity.Info), ["acked"] = acked,
            },
            ["relations"] = relations,
            ["new"] = news,
            ["sweep"] = sweep,
            ["checks"] = checks,
            ["findings"] = findings,
        };
    }
}
