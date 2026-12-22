using System.Diagnostics;
using System.Text.Json;
using Aqtf.Validate;
using Aqtf.Validate.Checks;
using Aqtf.Validate.Comparison;
using ModelContextProtocol.Protocol;

/// <summary>V303 and compare_documents: what a revision dropped, without mistaking rewording for loss.</summary>
internal static class ComparisonTests
{
    private const string Original = """
        # Part 6

        Satan lied (Genesis 3:1, 4, 5) and the dead are unaware (Ecclesiastes 9:5, 10). See §8.10 and §2.3.

        - **Love**: God endured heartache for the sake of future humans.
        - **Power**: God held his strength in reserve to sustain creation.
        - **Justice**: God let the accusation be answered in full.

        | Domain | Mechanism | Scripture |
        |---|---|---|
        | Body | Mutations accumulate | Romans 5:12 |
        | Mind | Conscience dulled | 1 Timothy 4:2 |

        Copying errors build up (genetic entropy—Sanford, 2014; Lynch, 2016). Sümer et al. (2025) agree. Written in June 2025.
        """;

    private static BlockChange? Of(ComparisonResult r, BlockKind k) => r.Structure.SingleOrDefault(b => b.Original.Kind == k);
    private static JsonElement Sc(CallToolResult r) => r.StructuredContent!.Value;

    private static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"git {string.Join(' ', args)}: {err}");
    }

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string fw)
    {
        test("D1 a text compared with itself has lost nothing", () =>
        {
            var r = DocumentComparison.Compare(Original, Original.Replace("\n", "\r\n"));
            isTrue(r.MissingScriptures.Count + r.MissingSources.Count + r.MissingSections.Count + r.Structure.Count + r.AddedScriptures.Count == 0, "nothing missing");
            isTrue(r.ListItems == 3 && r.TableRows == 2, $"3 items and 2 rows (heading row not counted), got {r.ListItems}/{r.TableRows}");
            isTrue(r.Sources == 3, $"Sanford, Lynch, Sümer and not 'June 2025', got {r.Sources}");
        });

        test("D2 rewording a list or table is not loss; a changed heading row is reported apart", () =>
        {
            var t = Original.Replace("**Love**: God endured heartache for the sake of future humans.", "He waited, because he cares about people not yet born.")
                .Replace("**Power**: God held his strength in reserve to sustain creation.", "He stayed calm.")
                .Replace("| Domain | Mechanism | Scripture |", "| Where we hurt | Why | Text |").Replace("Mutations accumulate", "Copying mistakes pile up");
            var r = DocumentComparison.Compare(Original, t);
            isTrue(r.Structure.All(b => b.Lost.Count == 0), "no item or row lost");
            isTrue(Of(r, BlockKind.List)!.Reworded.Count == 2, "both reworded items offered for a look");
            isTrue(Of(r, BlockKind.Table)!.HeaderReworded, "heading row");
        });

        test("D3 a dropped item and row are named; a list turned into prose has no counterpart; a moved item is not lost", () =>
        {
            var r = DocumentComparison.Compare(Original, Original.Replace("- **Power**: God held his strength in reserve to sustain creation.\n", "").Replace("| Body | Mutations accumulate | Romans 5:12 |\n", ""));
            isTrue(Of(r, BlockKind.List)!.Lost.Single().Text.StartsWith("**Power**"), "Power");
            isTrue(Of(r, BlockKind.Table)!.Lost.Single().Text.StartsWith("Body"), "Body row");
            isTrue(r.MissingScriptures.Single().Reference == "Romans 5:12", "and the scripture that sat in it");
            var prose = DocumentComparison.Compare(Original, Original.Replace("- **", "**"));
            isTrue(Of(prose, BlockKind.List) is { Revised: null, Lost.Count: 3 }, "prose");
            var item = "- **Justice**: God let the accusation be answered in full.\n";
            var moved = DocumentComparison.Compare(Original, Original.Replace(item, "") + "\n\nLater text.\n\n" + item);
            isTrue(Of(moved, BlockKind.List) is null, "moved");
        });

        test("D4 scriptures: whole, partial, chapter-only and covered by a wider range", () =>
        {
            string Note(string revised) => string.Join("|", DocumentComparison.Compare("Hebrews 2:17-18", revised).MissingScriptures.Select(m => m.Reference + ":" + m.Note));
            isTrue(Note("none") == "Hebrews 2:17-18:", Note("none"));
            isTrue(Note("Hebrews 2:18") == "Hebrews 2:17-18:only verse 17 missing", Note("Hebrews 2:18"));
            isTrue(Note("Hebrews 2") == "Hebrews 2:17-18:now cited only as Hebrews 2", Note("Hebrews 2"));
            isTrue(Note("Hebrews 2:14-18") == "" && Note("Hebrews 2:17 and **Hebrews 2:18**") == "", "covered");
            var added = DocumentComparison.Compare("Genesis 1:1", "Genesis 1:1; Psalm 19:1");
            isTrue(added.AddedScriptures.Single().Shown == "Psalm 19:1", "added");
        });

        test("D5 sources and §-references; an accent or another citation style does not hide a source", () =>
        {
            var r = DocumentComparison.Compare(Original, "Sumer and colleagues reported this in 2025. Lynch (2016). §8.10");
            isTrue(r.MissingSources.Single().Shown == "Sanford (2014)", string.Join(",", r.MissingSources.Select(m => m.Shown)));
            isTrue(r.MissingSections.Single().Shown == "§2.3", "§2.3");
        });

        test("D6 V303 names a list item lost from the framework, as info that leaves the gate open", () =>
        {
            var d = new Doc(fw);
            var block = StructureComparison.Blocks(d.L, d.B0, d.B1).First(b => b.Kind == BlockKind.List && b.Items.Count >= 4
                && b.Items.All(i => Scripture.BodyRefs(i.Text).Count == 0 && !i.Text.Contains('(')));
            var lines = d.L.ToList();
            lines.RemoveAt(block.Items[1].Line - 1);
            var r = ValidationRunner.Run(fw, string.Join("\n", lines), new ValidationOptions());
            var f = r.Findings.Single(x => x.Check == "V303");
            isTrue(f.Severity == Severity.Info && f.Code == "LIST_ITEMS_LOST" && f.Evidence == block.Items[1].Text, f.Message);
            isTrue(r.GateOpen, ValidationReport.ToText(r));
            isTrue(ValidationRunner.Run(fw, fw, new ValidationOptions()).Findings.All(x => x.Check != "V303"), "self baseline is silent");
        });

        test("D7 compare_documents: Studies files by name, against another file or the last commit; paths stay confined", () =>
        {
            var studies = Directory.CreateTempSubdirectory("aqtf-studies-").FullName;
            var dir = Directory.CreateDirectory(Path.Combine(studies, "derivatives")).FullName;
            var file = Path.Combine(dir, "Part 6 - Sümer.md");
            File.WriteAllText(file, Original);
            Git(studies, "init", "-q"); Git(studies, "add", "."); Git(studies, "commit", "-q", "-m", "x");
            File.WriteAllText(file, Original.Replace("Romans 5:12", "text"));
            File.WriteAllText(Path.Combine(dir, "draft.md"), "Nothing left.");
            var before = File.ReadAllBytes(file);
            McpTests.WithSession(McpTests.Vault("# x"), async c =>
            {
                Task<CallToolResult> Go(string revised, string? original = null, string? rev = null) =>
                    McpTests.Call(c, "compare_documents", new() { ["revised"] = revised, ["original"] = original, ["originalRevision"] = rev });
                var r = await Go("Part 6 - Sümer.md");
                isTrue(r.IsError != true, McpTests.Text(r));
                isTrue(Sc(r).GetProperty("missingScriptures").EnumerateArray().Single().GetProperty("reference").GetString() == "Romans 5:12", McpTests.Text(r));
                var two = await Go("derivatives/draft.md", "derivatives/Part 6 - Sümer.md");
                isTrue(McpTests.Text(two).Contains("List items missing: 3 of 3") && McpTests.Text(two).Contains("Table rows missing: 2 of 2"), McpTests.Text(two));
                foreach (var (sel, rev) in new[] { ("../secret.md", null), ("draft.md", "HEAD"), ("draft.md", "--help"), ("draft.md", "HEAD:x"), ("missing.md", null), ("changelog", null) })
                    isTrue((await Go(sel, rev: rev)).IsError == true, $"{sel} {rev} must be refused");
                return 0;
            }, studies: studies);
            isTrue(File.ReadAllBytes(file).SequenceEqual(before), "nothing written");
            McpTests.WithSession(McpTests.Vault("# x"), async c =>
            {
                var r = await McpTests.Call(c, "compare_documents", new() { ["revised"] = "draft.md" });
                isTrue(r.IsError == true && McpTests.Text(r).Contains("AQTF_STUDIES"), McpTests.Text(r));
                return 0;
            });
        });
    }
}
