using System.Text;
using Aqtf.Validate;

// Fixture runner (no external packages, so it builds offline). Mirrors test_validate_reference.py one-to-one.
// Usage: dotnet run --project tests/Aqtf.Validate.Tests [-- PATH_TO_v2_07.md]     (or set AQTF_FRAMEWORK)
// Default: Fixtures/v207.md, a frozen copy of framework v2.07 (SHA-256 b5c3d6a9…). The expectations are calibrated to
// that version's text and its inherited debt, so it must not be replaced by a later version of the framework.
// Each fixture is a string transformation of the real document, so a failure means the engine disagrees
// with the document's actual structure, not with a toy example.

var path = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("AQTF_FRAMEWORK") ?? Path.Combine(AppContext.BaseDirectory, "Fixtures", "v207.md");
if (!File.Exists(path)) { Console.Error.WriteLine($"framework file not found: {path}"); return 1; }
var text = File.ReadAllText(path, new UTF8Encoding(false));
var norm = TextUtil.NormalizeNewlines(text);
var baseAnalysis = new Analysis(text);

SortedDictionary<string, RelationDiff> Run(string staged) => Differ.Diff(baseAnalysis, new Analysis(staged));

string InsertInSection(string t, string num, string sentence)
{
    var d = new Doc(t);
    var (_, hi) = d.Subtree(num);
    var lines = d.L.ToList();
    lines.InsertRange(hi - 1, new[] { "", sentence });
    return string.Join("\n", lines);
}

var tests = new List<(string Name, Action Body)>();
void Test(string name, Action body) => tests.Add((name, body));
void True(bool c, string msg = "assertion failed") { if (!c) throw new Exception(msg); }
void Eq<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"expected {expected}, got {actual}"); }
void SeqEq(IEnumerable<string> expected, IEnumerable<string> actual) =>
    True(expected.SequenceEqual(actual), $"expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");

Test("F11 self baseline is clean", () =>
{
    var d = Run(text);
    Eq(0, d.Values.Sum(v => v.New.Count));
    Eq(0, d.Values.Sum(v => v.Resolved.Count));
});

Test("F12 deterministic", () =>
{
    var s = InsertInSection(norm, "8.10", "Psalm 119:105 is quoted here.");
    string Dump() => string.Join("\n", Run(s).SelectMany(kv => kv.Value.New.Select(x => $"{kv.Key}:{x.Key}:{x.Value.Msg}:{x.Value.Cause}")));
    Eq(Dump(), Dump());
});

Test("F3 containment counts as covered", () =>
{
    var d = Run(InsertInSection(norm, "8.10", "The builders spoke one language (Genesis 11:3)."));
    Eq(0, d["V201"].New.Count);
    Eq(0, d["V202"].New.Count);
});

Test("new uncovered reference fails both indexes", () =>
{
    var d = Run(InsertInSection(norm, "8.10", "Compare Psalm 119:105."));
    True(d["V201"].New.Keys.Any(k => k.Contains("Psalm 119:105")));
    True(d["V202"].New.Keys.Any(k => k.Contains("Psalm 119:105")));
});

Test("F2 redundant index entry", () =>
{
    var lines = norm.Split('\n');
    var i = Array.FindIndex(lines, l => l.StartsWith("**Babel and the Dispersion of Nations**", StringComparison.Ordinal));
    True(i >= 0, "Babel group not found");
    lines[i] = lines[i].TrimEnd() + "; 11:1-4";
    var d = Run(string.Join("\n", lines));
    True(d["V204"].New.Keys.Any(k => k.Contains("Genesis 11:1-4")));
});

Test("F1 orphaned bibliography entry", () =>
{
    var lines = norm.Split('\n');
    var victim = baseAnalysis.Entries.First(e => e.Keyed && e.L1.Count == 1 && !lines[e.L1[0]].StartsWith('#'));
    lines[victim.L1[0]] = "";
    var d = Run(string.Join("\n", lines));
    var key = $"V211|{victim.Key}";
    True(d["V211"].New.ContainsKey(key), $"{key} not reported");
    True(d["V211"].New[key].Cause!.Contains("Level 1 support removed"));
});

Test("index entry orphaned by body removal has a cause", () =>
{
    var lines = norm.Split('\n');
    (string G, Ref R, int Ln)? victim = null;
    foreach (var (g, r) in baseAnalysis.Idx1)
    {
        var ls = baseAnalysis.Body.Where(kv => Scripture.Overlaps(kv.Key, r)).SelectMany(kv => kv.Value.Select(o => o.Line)).Distinct().ToList();
        if (ls.Count == 1 && !lines[ls[0]].StartsWith('#')) { victim = (g, r, ls[0]); break; }
    }
    True(victim is not null, "no single-support 21.1 entry found; fixture needs a new victim");
    lines[victim!.Value.Ln] = "";
    var d = Run(string.Join("\n", lines));
    var key = $"V203|21.1|{victim.Value.G}|{Scripture.Format(victim.Value.R)}";
    True(d["V203"].New.ContainsKey(key), $"{key} not reported");
    True(!string.IsNullOrEmpty(d["V203"].New[key].Cause));
});

Test("back-reference to a section that does not cite", () =>
{
    var doc = baseAnalysis.D;
    foreach (var e in baseAnalysis.Entries)
    {
        if (!(e.Keyed && e.L1.Count > 0) || !e.Text.Contains("Supports §")) continue;
        foreach (var (_, n) in doc.Top)
        {
            var (lo, hi) = doc.Subtree(n);
            if (n == "21" || baseAnalysis.LinesSupport(e, lo, hi)) continue;
            var s = norm.Split('\n');
            s[e.Line] = e.Text[..e.Text.LastIndexOf("Supports §", StringComparison.Ordinal)] + $"Supports §{n}.";
            var d = Run(string.Join("\n", s));
            True(d["V212"].New.Keys.Any(k => k.StartsWith($"V212|{e.Label}|uncited|§{n}", StringComparison.Ordinal)));
            return;
        }
    }
    throw new Exception("no suitable entry/section pair found");
});

Test("dangling section reference", () =>
{
    var d = Run(InsertInSection(norm, "8.10", "See §99.9 for detail."));
    True(d["V301"].New.ContainsKey("V301|§99.9"));
});

Test("F8 decomposed name is still found by sweep", () =>
{
    var nfd = norm.Normalize(NormalizationForm.FormD);
    True(TermSweep.Run(nfd, new[] { "Sümer" }, Array.Empty<string>()).Count > 0, "folded matching should find Sümer");
    Eq(0, TermSweep.Run(norm, new[] { "Zzyzx" }, Array.Empty<string>()).Count);
    Eq(1, TermSweep.Run(norm, Array.Empty<string>(), new[] { "Zzyzx" }).Count);
});

Test("parser hazards", () =>
{
    static IEnumerable<string> F(string s) => Scripture.BodyRefs(s).Select(Scripture.Format);
    SeqEq(new[] { "Ephesians 6:12", "2 Corinthians 11:14-15" }, F("(Ephesians 6:12, 2 Corinthians 11:14-15)"));
    SeqEq(new[] { "Jude 1:9", "1 Thessalonians 4:16" }, F("(Jude 9; 1 Thessalonians 4:16)"));
    SeqEq(new[] { "John 10:30", "John 17:20-26" }, F("John 10:30 and 17:20-26: One"));
    SeqEq(new[] { "Numbers 13:30", "Numbers 14:6-9" }, F("Numbers 13:30, 14:6-9"));
    SeqEq(new[] { "Jude 1:14-15" }, F("Jude 14-15"));
    SeqEq(new[] { "Genesis 10" }, F("Genesis 10 records"));
    var (r, bad) = Scripture.ParseIndex("Genesis 1:1-2:4; 2:7, 15-17; Jude 6, 9");
    SeqEq(new[] { "Genesis 1:1-2:4", "Genesis 2:7", "Genesis 2:15-17", "Jude 1:6", "Jude 1:9" }, r.Select(Scripture.Format));
    Eq(0, bad.Count);
});

// ---- additions specific to the port
Test("P1 CRLF input gives the same violations as LF", () =>
{
    var crlf = new Analysis(norm.Replace("\n", "\r\n"));
    Eq(baseAnalysis.V.Sum(kv => kv.Value.Count), crlf.V.Sum(kv => kv.Value.Count));
    Eq(0, Differ.Diff(baseAnalysis, crlf).Values.Sum(v => v.New.Count));
});

Test("P2 relations are value-based (Ref equality)", () =>
{
    True(Scripture.Verse("Genesis", 11, 3) == Scripture.Verse("Genesis", 11, 3, 3));
    True(Scripture.Contains(Scripture.Verse("Genesis", 11, 3), Scripture.Verse("Genesis", 11, 1, 9)));
    True(!Scripture.Contains(Scripture.Verse("Genesis", 11, 10), Scripture.Verse("Genesis", 11, 1, 9)));
    True(Scripture.Overlaps(Scripture.Chapters("Genesis", 11), Scripture.Verse("Genesis", 11, 1, 9)));
    True(!Scripture.Covered(Scripture.Verse("Genesis", 12, 1), new[] { Scripture.Chapters("Genesis", 11) }));
});

Test("P3 known v2.07 inherited counts (calibration)", () =>
{
    var c = baseAnalysis.V.ToDictionary(kv => kv.Key, kv => kv.Value.Count);
    Eq(60, c["V201"]); Eq(36, c["V202"]); Eq(18, c["V203"]); Eq(24, c["V204"]);
    Eq(1, c["V205"]); Eq(7, c["V211"]); Eq(48, c["V212"]);
    True(!c.ContainsKey("V301"), "V301 should be empty on v2.07");
});

var v201Path = args.Length > 1 ? args[1] : Environment.GetEnvironmentVariable("AQTF_FRAMEWORK_V201");
McpTests.Register(Test, (c, m) => True(c, m), norm, v201Path is not null && File.Exists(v201Path) ? File.ReadAllText(v201Path, new UTF8Encoding(false)) : null);
ReadingTests.Register(Test, (c, m) => True(c, m), norm);
ChecksTests.Register(Test, (c, m) => True(c, m), norm);
StageTests.Register(Test, (c, m) => True(c, m), norm);
StatusTests.Register(Test, (c, m) => True(c, m), norm);
ComparisonTests.Register(Test, (c, m) => True(c, m), norm);

// Smoke tests against the live vault: registered only when one is found (AQTF_ROOT, or a Docs folder above the binary).
var liveVault = LiveTests.FindVault();
if (liveVault is not null) { Console.WriteLine($"live vault: {liveVault}"); LiveTests.Register(Test, (c, m) => True(c, m), liveVault); }
else Console.WriteLine("live smoke tests skipped: no vault found (set AQTF_ROOT, or build inside the AQTFMcp folder next to Docs)");

int failed = 0;
foreach (var (name, body) in tests)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try { body(); Console.WriteLine($"  ok    {name}  ({sw.ElapsedMilliseconds} ms)"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.Message}"); }
}
Console.WriteLine($"{tests.Count - failed}/{tests.Count} passed");
return failed == 0 ? 0 : 1;
