using System.Text;
using System.Text.Json;
using Aqtf.Validate;
using Aqtf.Validate.Editing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>Phase 1 of staging: the edit engine, stage_edit, stage_status, stage_discard, and V002.</summary>
internal static class StageTests
{
    private static Task<CallToolResult> Tool(McpClient c, string name, Dictionary<string, object?> args) => McpTests.Call(c, name, args);
    private static JsonElement Sc(CallToolResult r) => r.StructuredContent!.Value;
    private static string Txt(CallToolResult r) => McpTests.Text(r);
    private static Dictionary<string, object?> Op(string kind, string? section = null, string? old = null, string? @new = null, string? anchor = null, string? text = null, string? position = null) =>
        new() { ["kind"] = kind, ["section"] = section, ["old"] = old, ["new"] = @new, ["anchor"] = anchor, ["text"] = text, ["position"] = position };
    private static Dictionary<string, object?> Edit(params Dictionary<string, object?>[] ops) => new() { ["ops"] = ops };

    private static Dictionary<string, object?> With(this Dictionary<string, object?> d, string key, object? value) { d[key] = value; return d; }

    private const string Anchor = "This framework does not propose that:";

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string fw)
    {
        var t0 = TextUtil.NormalizeNewlines(fw);
        T Run<T>(string vault, Func<McpClient, Task<T>> body) => McpTests.WithSession(vault, body, write: true);
        string StagePath(string vault, string rel) => Path.Combine(vault, ".aqtf", "stages", "s-0001", rel);

        test("T1 TextEdits: unique match, scope, ambiguity, not-found hints, insert, delete", () =>
        {
            string text = "# T\n\n## 1. A\n\nalpha beta\n\n## 2. B\n\nalpha gamma\n";
            // (the engine needs §1 and §21 for section scope, so scope tests use the real document below)
            isTrue(TextEdits.Apply(text, new EditOp { Kind = "replace", Old = "beta", New = "BETA" }).Text.Contains("alpha BETA"), "unique replace");
            try { TextEdits.Apply(text, new EditOp { Kind = "replace", Old = "alpha", New = "x" }); isTrue(false, "ambiguous must throw"); }
            catch (EditException ex) { isTrue(ex.Message.Contains("2 times") && ex.Message.Contains("lines 5, 9"), ex.Message); }
            try { TextEdits.Apply(text, new EditOp { Kind = "replace", Old = "alpha\nbeta", New = "x" }); isTrue(false, "must not find"); }
            catch (EditException ex) { isTrue(ex.Message.Contains("not found") && ex.Message.Contains("whitespace"), ex.Message); }
            var ins = TextEdits.Apply(text, new EditOp { Kind = "insert", Anchor = "beta", Text = " delta" });
            isTrue(ins.Text.Contains("alpha beta delta") && ins.Line == 5, "insert after");
            isTrue(TextEdits.Apply(text, new EditOp { Kind = "insert", Anchor = "beta", Text = "[", Position = "before" }).Text.Contains("alpha [beta"), "insert before");
            isTrue(!TextEdits.Apply(text, new EditOp { Kind = "delete", Old = " gamma" }).Text.Contains("gamma"), "delete");
            foreach (var bad in new[] { new EditOp { Kind = "replace", Old = "beta" }, new EditOp { Kind = "replace", Old = "beta", New = "beta" }, new EditOp { Kind = "delete", Old = "beta", New = "x" },
                                        new EditOp { Kind = "insert", Anchor = "beta" }, new EditOp { Kind = "frob", Old = "a" }, new EditOp { Kind = "insert", Anchor = "beta", Text = "x", Position = "middle" } })
            {
                try { TextEdits.Apply(text, bad); isTrue(false, "should reject " + bad.Kind); } catch (EditException) { }
            }
        });

        test("T2 TextEdits: section scope on the real document; canonical form", () =>
        {
            var phrase = "Genesis 11:1-4";                                     // occurs in §8.10 only among these
            var inSection = TextEdits.Apply(t0, new EditOp { Kind = "replace", Section = "8.10", Old = phrase, New = "Genesis 11:1-5" });
            isTrue(inSection.Line is >= 991 and <= 1009, $"line {inSection.Line} lies in §8.10");
            try { TextEdits.Apply(t0, new EditOp { Kind = "replace", Section = "8.9", Old = phrase, New = "x" }); isTrue(false, "wrong section"); }
            catch (EditException ex) { isTrue(ex.Message.Contains("elsewhere") && ex.Message.Contains("section"), ex.Message); }
            try { TextEdits.Apply(t0, new EditOp { Kind = "replace", Section = "99.9", Old = phrase, New = "x" }); isTrue(false, "no such section"); }
            catch (EditException ex) { isTrue(ex.Message.Contains("No heading numbered '99.9'"), ex.Message); }
            var c = TextEdits.Canonical(new EditOp { Kind = "insert", Anchor = "a\r\nb", Text = "Sümer" }, out var n);
            isTrue(c.Text == "Sümer" && c.Anchor == "a\nb" && n == 2, "NFC and LF, counted");
            var ops = new[] { new EditOp { Kind = "replace", Old = Anchor, New = Anchor + " X" }, new EditOp { Kind = "insert", Anchor = Anchor + " X", Text = "Y" } };
            isTrue(TextEdits.Replay(t0, ops).Contains(Anchor + " XY"), "replay applies in order");
        });

        test("T3 read-only by default: no write tools, stage_status explains", () =>
        {
            var v = McpTests.Vault(fw);
            McpTests.WithSession(v, async c =>
            {
                var names = (await c.ListToolsAsync()).Select(t => t.Name).ToList();
                isTrue(names.Contains("stage_status") && !names.Contains("stage_edit") && !names.Contains("stage_discard"), string.Join(",", names));
                var st = await Tool(c, "stage_status", new());
                isTrue(Txt(st).Contains("No stage is open") && Txt(st).Contains("AQTF_WRITE"), Txt(st));
                return 0;
            });
        });

        test("T4 stage_edit: dry run writes nothing; a real edit starts s-0001 and leaves live files alone", () =>
        {
            var v = McpTests.Vault(fw);
            var live = Path.Combine(v, "A_Quantum-Theological_Framework_v2_07.md");
            var before = File.ReadAllBytes(live);
            Run(v, async c =>
            {
                var names = (await c.ListToolsAsync()).Select(t => t.Name).ToList();
                isTrue(names.Contains("stage_edit") && names.Contains("stage_discard"), "write tools present");
                var dry = await Tool(c, "stage_edit", Edit(Op("replace", "8.10", old: "Genesis 11:1-4", @new: "Genesis 11:1-5")).With("dryRun", true));
                isTrue(Txt(dry).StartsWith("DRY RUN") && !Directory.Exists(Path.Combine(v, ".aqtf")), "dry run leaves no stage");
                var r = await Tool(c, "stage_edit", Edit(Op("replace", "8.10", old: "Genesis 11:1-4", @new: "Genesis 11:1-5")));
                isTrue(r.IsError != true && Txt(r).Contains("Started stage s-0001 from A_Quantum-Theological_Framework_v2_07.md"), Txt(r));
                isTrue(Sc(r).GetProperty("created").GetBoolean() && Sc(r).GetProperty("ops")[0].GetProperty("seq").GetInt32() == 1, "structured result");
                isTrue(Txt(r).Contains("GATE"), "validate summary is included");
                var staged = File.ReadAllText(StagePath(v, "framework.md"));
                isTrue(staged.Contains("Genesis 11:1-5") && !staged.Contains("Genesis 11:1-4"), "stage changed");
                isTrue(File.ReadAllBytes(live).SequenceEqual(before), "live file untouched");
                isTrue(File.ReadAllBytes(StagePath(v, Path.Combine("base", "framework.md"))).SequenceEqual(before), "base is a byte copy");
                var r2 = await Tool(c, "stage_edit", Edit(Op("insert", "8.10", anchor: "Genesis 11:1-5", text: " (see also Genesis 10)")));
                isTrue(r2.IsError != true && Txt(r2).Contains("Stage s-0001") && Sc(r2).GetProperty("ops")[0].GetProperty("seq").GetInt32() == 2, "second call appends");
                var st = await Tool(c, "stage_status", new());
                isTrue(Sc(st).GetProperty("open").GetBoolean() && Sc(st).GetProperty("operations").GetInt32() == 2 && Sc(st).GetProperty("liveFrameworkUnchanged").GetBoolean(), "status");
                isTrue(Txt(st).Contains("op 2: insert"), "status lists operations");
                var again = await Tool(c, "stage_edit", Edit(Op("delete", old: "x")).With("baseVersion", "2.07"));
                isTrue(again.IsError == true && Txt(again).Contains("already open"), "baseVersion refused once a stage is open");
                return 0;
            });
        });

        test("T5 stage_edit is atomic: a failing operation applies nothing and leaves no stage behind", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                var bad = await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X"), Op("replace", old: "text that is not in the document at all", @new: "y")));
                isTrue(bad.IsError == true && Txt(bad).Contains("op 2") && Txt(bad).Contains("Nothing was applied"), Txt(bad));
                isTrue(!Directory.Exists(Path.Combine(v, ".aqtf", "stages", "s-0001")), "no stage left by a failed first call");
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var staged1 = File.ReadAllText(StagePath(v, "framework.md"));
                var bad2 = await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor + " X", @new: Anchor + " Z"), Op("delete", old: "nonexistent text")));
                isTrue(bad2.IsError == true && File.ReadAllText(StagePath(v, "framework.md")) == staged1, "an existing stage is unchanged by a failed call");
                var st = await Tool(c, "stage_status", new());
                isTrue(Sc(st).GetProperty("operations").GetInt32() == 1, "manifest unchanged");
                return 0;
            });
        });

        test("T6 version markers are protected; inserted text is normalised to NFC and the report says so", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                var marker = await Tool(c, "stage_edit", Edit(Op("replace", old: "**Version 2.07 —", @new: "**Version 2.08 —")));
                isTrue(marker.IsError == true && Txt(marker).Contains("bump_version"), Txt(marker));
                var footer = await Tool(c, "stage_edit", Edit(Op("replace", old: "End of Framework Document — Version 2.07", @new: "End of Framework Document — Version 2.08")));
                isTrue(footer.IsError == true, "footer protected too");
                var nfd = await Tool(c, "stage_edit", Edit(Op("insert", anchor: Anchor, text: " Sümer is discussed.")));
                isTrue(nfd.IsError != true && Txt(nfd).Contains("normalised to NFC"), Txt(nfd));
                var staged = File.ReadAllText(StagePath(v, "framework.md"));
                isTrue(staged.Contains("Sümer is discussed") && !staged.Contains("Sümer"), "stored composed");
                isTrue(Sc(nfd).GetProperty("validation").GetProperty("checks").TryGetProperty("V001", out _) == false, "no V001 finding for normalised text");
                return 0;
            });
        });

        test("T7 V002: a hand-edited stage is caught; declared edits are clean", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var ok = await Tool(c, "validate", new() { ["target"] = "stage" });
                isTrue(ok.IsError != true && !Txt(ok).Contains("V002"), Txt(ok));
                var p = StagePath(v, "framework.md");
                File.WriteAllText(p, File.ReadAllText(p).Replace("Foundational Principles", "Foundational Principals"));
                var bad = await Tool(c, "validate", new() { ["target"] = "stage" });
                isTrue(Sc(bad).GetProperty("gate").GetString() == "closed" && Txt(bad).Contains("V002") && Txt(bad).Contains("outside stage_edit"), Txt(bad));
                return 0;
            });
        });

        test("T8 validate 'stage' compares with the stage's own base, and the gate reacts to what was staged", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                var none = await Tool(c, "validate", new() { ["target"] = "stage" });
                isTrue(none.IsError == true && Txt(none).Contains("No stage is open"), "no stage");
                var good = await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                isTrue(Sc(good).GetProperty("validation").GetProperty("gate").GetString() == "open", "benign edit leaves the gate open");
                var narr = await Tool(c, "stage_edit", Edit(Op("insert", anchor: Anchor + " X", text: " The framework now explains more.")));
                var val = Sc(narr).GetProperty("validation");
                isTrue(val.GetProperty("gate").GetString() == "closed" && val.GetProperty("checks").GetProperty("V401").GetProperty("fail").GetInt32() == 1, "Tier A closes the gate in the stage_edit result itself");
                var id = val.GetProperty("findings").EnumerateArray().First(f => f.GetProperty("check").GetString() == "V401").GetProperty("id").GetString()!;
                isTrue(id.StartsWith("V401:"), id);
                return 0;
            });
        });

        test("T9 acknowledgements are remembered by the stage", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                var r = await Tool(c, "stage_edit", Edit(Op("insert", anchor: Anchor, text: " It was formerly held.")));
                var id = Sc(r).GetProperty("validation").GetProperty("findings").EnumerateArray().First(f => f.GetProperty("check").GetString() == "V401").GetProperty("id").GetString()!;
                isTrue(Sc(r).GetProperty("validation").GetProperty("gate").GetString() == "closed", "Tier B warn gates");
                await Tool(c, "stage_edit", Edit(Op("insert", anchor: "formerly held.", text: " More.")).With("ack", new[] { id }));
                var st = await Tool(c, "stage_status", new());
                isTrue(Sc(st).GetProperty("acknowledged").GetArrayLength() == 1, "stored");
                var val = await Tool(c, "validate", new() { ["target"] = "stage" });
                isTrue(Sc(val).GetProperty("gate").GetString() == "open", "later validate honours the stored acknowledgement");
                return 0;
            });
        });

        test("T10 the read tools can read the stage; list_documents does not list it", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", "8.10", old: "Genesis 11:1-4", @new: "Genesis 11:1-5")));
                var sec = await Tool(c, "get_section", new() { ["section"] = "8.10", ["document"] = "stage", ["maxChars"] = 100000 });
                isTrue(Txt(sec).Contains("Genesis 11:1-5") && !Txt(sec).Contains("Genesis 11:1-4"), "get_section sees the staged text");
                var baseSec = await Tool(c, "get_section", new() { ["section"] = "8.10", ["document"] = "stage-base", ["maxChars"] = 100000 });
                isTrue(Txt(baseSec).Contains("Genesis 11:1-4"), "stage-base is the original");
                var s = await Tool(c, "search", new() { ["query"] = "Genesis 11:1-5", ["document"] = "stage" });
                isTrue(Sc(s).GetProperty("totalHits").GetInt32() == 1, "search");
                var list = Txt(await Tool(c, "list_documents", new()));
                isTrue(!list.Contains(".aqtf") && !list.Contains("s-0001"), "stage files are not vault documents");
                var noStage = Directory.Exists(Path.Combine(v, ".aqtf"));
                isTrue(noStage, "stage folder exists");
                return 0;
            });
        });

        test("T11 stage_discard needs the right id, removes only the stage, and unblocks the next stage", () =>
        {
            var v = McpTests.Vault(fw);
            var live = Path.Combine(v, "A_Quantum-Theological_Framework_v2_07.md");
            var before = File.ReadAllBytes(live);
            Run(v, async c =>
            {
                var noStage = await Tool(c, "stage_discard", new() { ["confirm"] = "s-0001" });
                isTrue(noStage.IsError == true && Txt(noStage).Contains("No stage is open"), "nothing to discard");
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var wrong = await Tool(c, "stage_discard", new() { ["confirm"] = "s-0002" });
                isTrue(wrong.IsError == true && Directory.Exists(Path.Combine(v, ".aqtf", "stages", "s-0001")), "wrong id deletes nothing");
                var ok = await Tool(c, "stage_discard", new() { ["confirm"] = "s-0001" });
                isTrue(ok.IsError != true && !Directory.Exists(Path.Combine(v, ".aqtf", "stages", "s-0001")), Txt(ok));
                isTrue(File.ReadAllBytes(live).SequenceEqual(before), "live file untouched");
                var st = await Tool(c, "stage_status", new());
                isTrue(!Sc(st).GetProperty("open").GetBoolean(), "no stage open");
                var next = await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " Y")));
                isTrue(Txt(next).Contains("Started stage s-0002"), "ids are never reused: " + Txt(next).Split('\n')[0]);
                return 0;
            });
        });

        test("T12 status notices when the live files change under a stage", () =>
        {
            var v = McpTests.Vault(fw);
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                File.AppendAllText(Path.Combine(v, "A_Quantum-Theological_Framework_CHANGELOG.md"), "\nedited elsewhere\n");
                var st = await Tool(c, "stage_status", new());
                isTrue(Sc(st).GetProperty("liveFrameworkUnchanged").GetBoolean() && !Sc(st).GetProperty("liveChangelogUnchanged").GetBoolean() && Txt(st).Contains("CHANGED"), Txt(st));
                return 0;
            });
        });

        const string Log = "# Changelog\n\n---\n\n*Version 2.06: earlier entry*\n\n*Consistency check performed.*\n\n---\n\n*Version 2.07: latest entry*\n\n*Consistency check performed.*";
        string LogVault() => McpTests.Vault(fw, ("A_Quantum-Theological_Framework_CHANGELOG.md", Log));
        const string Entry = "*Version 2.08: a small clarification in the closing section.*\n\n*Consistency check performed. Both version markers updated to 2.08.*";

        test("U1 bump_version: default successor, both markers, recorded ops, V002 still clean", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                var none = await Tool(c, "bump_version", new());
                isTrue(none.IsError == true && Txt(none).Contains("No stage is open"), "needs a stage");
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var dry = await Tool(c, "bump_version", new() { ["dryRun"] = true });
                isTrue(Txt(dry).StartsWith("DRY RUN") && File.ReadAllText(StagePath(v, "framework.md")).Contains("**Version 2.07 "), "dry run writes nothing");
                var r = await Tool(c, "bump_version", new());
                isTrue(r.IsError != true && Txt(r).Contains("version 2.07 → 2.08") && Sc(r).GetProperty("to").GetString() == "2.08", Txt(r));
                var staged = File.ReadAllText(StagePath(v, "framework.md"));
                isTrue(staged.Contains("**Version 2.08 —") && staged.Contains("End of Framework Document — Version 2.08**") && !staged.Contains("Version 2.07"), "both markers");
                var val = await Tool(c, "validate", new() { ["target"] = "stage" });
                isTrue(!Txt(val).Contains("V002") && Sc(val).GetProperty("gate").GetString() == "open", "manifest still explains the staged text");
                var st = await Tool(c, "stage_status", new());
                isTrue(Sc(st).GetProperty("bumpedTo").GetString() == "2.08" && Txt(st).Contains("bumped 2.07 → 2.08"), "status shows it");
                var again = await Tool(c, "bump_version", new());
                isTrue(again.IsError == true && Txt(again).Contains("already bumped"), "once per stage");
                var edit = await Tool(c, "stage_edit", Edit(Op("replace", old: "**Version 2.08 —", @new: "**Version 2.09 —")));
                isTrue(edit.IsError == true && Txt(edit).Contains("bump_version"), "markers still protected from stage_edit");
                var later = await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor + " X", @new: Anchor + " Y")));
                isTrue(later.IsError != true, "content edits after the bump are allowed");
                return 0;
            });
        });

        test("U2 bump_version refusals: gate, jump, direction, format", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("insert", anchor: Anchor, text: " The framework now explains more.")));
                var closed = await Tool(c, "bump_version", new());
                isTrue(closed.IsError == true && Txt(closed).Contains("gate is closed") && Txt(closed).Contains("V401"), Txt(closed));
                isTrue(File.ReadAllText(StagePath(v, "framework.md")).Contains("**Version 2.07 "), "nothing written");
                await Tool(c, "stage_edit", Edit(Op("delete", old: " The framework now explains more.")));
                var jump = await Tool(c, "bump_version", new() { ["version"] = "2.10" });
                isTrue(jump.IsError == true && Txt(jump).Contains("allowJump") && Txt(jump).Contains("2.08"), Txt(jump));
                var back = await Tool(c, "bump_version", new() { ["version"] = "2.06" });
                isTrue(back.IsError == true && Txt(back).Contains("must be greater"), "direction");
                var bad = await Tool(c, "bump_version", new() { ["version"] = "2.8" });
                isTrue(bad.IsError == true && Txt(bad).Contains("2.08"), "format");
                var ok = await Tool(c, "bump_version", new() { ["version"] = "2.10", ["allowJump"] = true });
                isTrue(ok.IsError != true && File.ReadAllText(StagePath(v, "framework.md")).Contains("**Version 2.10 "), "allowJump");
                return 0;
            });
        });

        test("U3 append_changelog: needs a bump; appends after a separator; the base prefix is byte-exact; live files untouched", () =>
        {
            var v = LogVault();
            var liveCl = Path.Combine(v, "A_Quantum-Theological_Framework_CHANGELOG.md");
            var liveBefore = File.ReadAllBytes(liveCl);
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var early = await Tool(c, "append_changelog", new() { ["entry"] = Entry });
                isTrue(early.IsError == true && Txt(early).Contains("Bump the version first"), "needs a bump");
                await Tool(c, "bump_version", new());
                var dry = await Tool(c, "append_changelog", new() { ["entry"] = Entry, ["dryRun"] = true });
                isTrue(dry.IsError != true && Txt(dry).StartsWith("DRY RUN") && File.ReadAllText(StagePath(v, "changelog.md")) == Log, "dry run writes nothing");
                var r = await Tool(c, "append_changelog", new() { ["entry"] = "\n\n" + Entry + "\n\n" });
                isTrue(r.IsError != true && Txt(r).Contains("entry for version 2.08 appended") && Txt(r).Contains("Previous tail"), Txt(r));
                var cl = File.ReadAllText(StagePath(v, "changelog.md"));
                isTrue(cl == Log + "\n\n---\n\n" + Entry, "base + separator + entry, nothing else changed");
                isTrue(File.ReadAllBytes(liveCl).SequenceEqual(liveBefore), "live changelog untouched");
                var val = await Tool(c, "validate", new() { ["target"] = "stage", ["phase"] = "final", ["expectVersion"] = "2.08" });
                isTrue(Sc(val).GetProperty("gate").GetString() == "open", "final-phase validate of the finished stage is open: " + Txt(val));
                var second = await Tool(c, "append_changelog", new() { ["entry"] = Entry });
                isTrue(second.IsError == true && Txt(second).Contains("already has its changelog entry"), "one entry per stage");
                var st = await Tool(c, "stage_status", new());
                isTrue(Sc(st).GetProperty("changelogAppended").GetBoolean() && Txt(st).Contains("changelog entry: appended"), "status");
                return 0;
            });
        });

        test("U4 append_changelog refuses entries the final-phase checks reject, and honours acknowledgements", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                await Tool(c, "bump_version", new());
                var wrongVersion = await Tool(c, "append_changelog", new() { ["entry"] = "*Version 2.09: wrong.*\n\n*Consistency check performed.*" });
                isTrue(wrongVersion.IsError == true && Txt(wrongVersion).Contains("V503") && Txt(wrongVersion).Contains("Nothing was written"), Txt(wrongVersion));
                var noCheck = await Tool(c, "append_changelog", new() { ["entry"] = "*Version 2.08: no paragraph.*" });
                isTrue(noCheck.IsError == true && Txt(noCheck).Contains("V504"), "framework changed, no consistency paragraph");
                isTrue(File.ReadAllText(StagePath(v, "changelog.md")) == Log, "nothing was written by either refusal");
                var id = System.Text.RegularExpressions.Regex.Match(Txt(noCheck), @"id (V504:[0-9a-f]{10})").Groups[1].Value;
                isTrue(id.Length == 15, "the refusal prints the id to acknowledge: " + id);
                var ok = await Tool(c, "append_changelog", new() { ["entry"] = "*Version 2.08: no paragraph.*", ["ack"] = new[] { id } });
                isTrue(ok.IsError != true, "acknowledged warning lets it through: " + Txt(ok));
                var hasSep = await Tool(c, "append_changelog", new() { ["entry"] = "---\n*Version 2.08: x.*" });
                isTrue(hasSep.IsError == true, "already appended or separator in the entry");
                return 0;
            });
        });

        test("U5 append_changelog protects the base: a damaged stage is refused", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                await Tool(c, "bump_version", new());
                File.AppendAllText(StagePath(v, "changelog.md"), "\nsneaky");
                var r = await Tool(c, "append_changelog", new() { ["entry"] = Entry });
                isTrue(r.IsError == true && Txt(r).Contains("not identical to its base"), Txt(r));
                File.WriteAllText(StagePath(v, "changelog.md"), Log);
                File.AppendAllText(StagePath(v, Path.Combine("base", "changelog.md")), "tampered");
                var r2 = await Tool(c, "append_changelog", new() { ["entry"] = Entry });
                isTrue(r2.IsError == true && Txt(r2).Contains("no longer matches"), Txt(r2));
                return 0;
            });
        });

        test("U6 read-only servers do not offer the new tools", () =>
        {
            McpTests.WithSession(LogVault(), async c =>
            {
                var names = (await c.ListToolsAsync()).Select(t => t.Name).ToList();
                isTrue(!names.Contains("bump_version") && !names.Contains("append_changelog"), string.Join(",", names));
                return 0;
            });
        });
        // ---------------------------------------------------------------- phase 3: promote and V003
        string Promoted(string v, string suffix) => Path.Combine(v, suffix);
        async Task<string> ReadyStage(McpClient c)
        {
            await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
            await Tool(c, "bump_version", new());
            var ap = await Tool(c, "append_changelog", new() { ["entry"] = Entry });
            isTrue(ap.IsError != true, Txt(ap));
            var dry = await Tool(c, "promote", new() { ["dryRun"] = true });
            isTrue(dry.IsError != true, Txt(dry));
            return Sc(dry).GetProperty("token").GetString()!;
        }

        test("P1 promote: dry run shows the plan and a token; the real run needs the exact token; files, backup and archive are right", () =>
        {
            var v = LogVault();
            var oldFw = File.ReadAllBytes(Path.Combine(v, "A_Quantum-Theological_Framework_v2_07.md"));
            File.WriteAllText(Path.Combine(v, "AQTF - STATUS.md"), "# Status\n\n*Last updated: 2020-01-01, at framework v2.07.*\n");
            var liveCl = Path.Combine(v, "A_Quantum-Theological_Framework_CHANGELOG.md");
            Run(v, async c =>
            {
                var early = await Tool(c, "promote", new() { ["dryRun"] = true });
                isTrue(early.IsError == true && Txt(early).Contains("No stage is open"), "needs a stage");
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var noBump = await Tool(c, "promote", new() { ["dryRun"] = true });
                isTrue(noBump.IsError == true && Txt(noBump).Contains("Bump the version first"), Txt(noBump));
                await Tool(c, "bump_version", new());
                var noEntry = await Tool(c, "promote", new() { ["dryRun"] = true });
                isTrue(noEntry.IsError == true && Txt(noEntry).Contains("Append the changelog entry first"), Txt(noEntry));
                await Tool(c, "append_changelog", new() { ["entry"] = Entry });
                var st = await Tool(c, "stage_status", new());
                isTrue(Txt(st).Contains("Ready for promote"), "status says so");

                var dry = await Tool(c, "promote", new() { ["dryRun"] = true });
                isTrue(dry.IsError != true && Txt(dry).StartsWith("DRY RUN") && Txt(dry).Contains("A_Quantum-Theological_Framework_v2_08.md"), Txt(dry));
                var token = Sc(dry).GetProperty("token").GetString()!;
                isTrue(System.Text.RegularExpressions.Regex.IsMatch(token, @"^s-0001:[0-9a-f]{8}-[0-9a-f]{8}$"), token);
                isTrue(!File.Exists(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md")) && File.ReadAllText(liveCl) == Log, "dry run writes nothing");

                var none = await Tool(c, "promote", new());
                isTrue(none.IsError == true && Txt(none).Contains("confirm") && Txt(none).Contains("Nothing was written"), Txt(none));
                var wrong = await Tool(c, "promote", new() { ["confirm"] = "s-0001" });
                isTrue(wrong.IsError == true && Txt(wrong).Contains(token), "a bare stage id is not enough");
                isTrue(!File.Exists(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md")), "still nothing written");

                var stagedFw = File.ReadAllBytes(StagePath(v, "framework.md"));
                var r = await Tool(c, "promote", new() { ["confirm"] = token });
                isTrue(r.IsError != true && Txt(r).Contains("V003 promotion_integrity: passed"), Txt(r));
                isTrue(Txt(r).Contains("STATUS still says Last updated: 2020-01-01, at framework v2.07.") && Txt(r).Contains("status_header") && Txt(r).Contains("v2.08"), "promote reminds about the STATUS header: " + Txt(r));
                isTrue(File.ReadAllBytes(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md")).SequenceEqual(stagedFw), "new framework = staged text, byte for byte");
                isTrue(File.ReadAllBytes(Path.Combine(v, "A_Quantum-Theological_Framework_v2_07.md")).SequenceEqual(oldFw), "old version untouched");
                isTrue(File.ReadAllText(liveCl) == Log + "\n\n---\n\n" + Entry, "changelog = old + separator + entry");
                isTrue(File.ReadAllText(Path.Combine(v, ".aqtf", "backups", "s-0001", "A_Quantum-Theological_Framework_CHANGELOG.md")) == Log, "backup is the old changelog");
                isTrue(!Directory.Exists(Path.Combine(v, ".aqtf", "stages", "s-0001")) && File.Exists(Path.Combine(v, ".aqtf", "archive", "s-0001", "manifest.json")), "stage archived");
                isTrue(File.ReadAllText(Path.Combine(v, ".aqtf", "archive", "s-0001", "manifest.json")).Contains("\"state\": \"promoted\""), "archived manifest says promoted");
                var status = await Tool(c, "stage_status", new());
                isTrue(!Sc(status).GetProperty("open").GetBoolean(), "no stage is open afterwards");
                var docs = await Tool(c, "list_documents", new());
                isTrue(Txt(docs).Contains("v2_08"), "the read tools see the new version");
                var again = await Tool(c, "promote", new() { ["confirm"] = token });
                isTrue(again.IsError == true, "a promoted stage cannot be promoted twice");
                var next = await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor + " X", @new: Anchor + " Y")));
                isTrue(next.IsError != true && Sc(next).GetProperty("stage").GetString() == "s-0002" && Txt(next).Contains("v2_08"), "the next stage starts from 2.08 with a new id: " + Txt(next));
                return 0;
            });
        });

        test("P2 promote refuses when the live files moved, the target exists, or the gate is closed", () =>
        {
            var v = LogVault();
            var liveCl = Path.Combine(v, "A_Quantum-Theological_Framework_CHANGELOG.md");
            Run(v, async c =>
            {
                var token = await ReadyStage(c);
                File.AppendAllText(liveCl, "\nedited elsewhere\n");
                var moved = await Tool(c, "promote", new() { ["confirm"] = token });
                isTrue(moved.IsError == true && Txt(moved).Contains("changelog changed since the stage began"), Txt(moved));
                File.WriteAllText(liveCl, Log);
                File.WriteAllText(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md"), "someone else's file");
                var exists = await Tool(c, "promote", new() { ["confirm"] = token });
                isTrue(exists.IsError == true && Txt(exists).Contains("already exists") && File.ReadAllText(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md")) == "someone else's file", Txt(exists));
                File.Delete(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md"));
                File.AppendAllText(StagePath(v, "framework.md"), "\nSneaky line outside the manifest.\n");
                var sneaky = await Tool(c, "promote", new() { ["dryRun"] = true });
                isTrue(sneaky.IsError == true && Txt(sneaky).Contains("V002") && Txt(sneaky).Contains("Nothing was written"), "a hand-edited stage cannot be promoted: " + Txt(sneaky));
                isTrue(File.ReadAllText(liveCl) == Log && !File.Exists(Promoted(v, "A_Quantum-Theological_Framework_v2_08.md")), "nothing written by any refusal");
                return 0;
            });
        });

        test("P3 promote rolls back when V003 finds a difference, and can be retried", () =>
        {
            var v = LogVault();
            var liveCl = Path.Combine(v, "A_Quantum-Theological_Framework_CHANGELOG.md");
            var newFw = Promoted(v, "A_Quantum-Theological_Framework_v2_08.md");
            var store = new Aqtf.Mcp.Documents.DocumentStore(v);
            var svc = new Aqtf.Mcp.Staging.StageService(store, true);
            svc.Edit([new EditOp { Kind = "replace", Old = Anchor, New = Anchor + " X" }], false, null, null);
            svc.Bump(null, false, false, null, 8);
            svc.AppendChangelog(Entry, false, null, 8);
            var token = svc.Promote(null, true, null, 8).Token;
            svc.TestHookAfterWrite = () => File.AppendAllText(newFw, "corrupted");
            try { svc.Promote(token, false, null, 8); isTrue(false, "should fail"); }
            catch (Exception ex) { isTrue(ex.Message.Contains("V003") && ex.Message.Contains("NEW_FRAMEWORK_DIFFERS") && ex.Message.Contains("rolled back"), ex.Message); }
            isTrue(!File.Exists(newFw) && File.ReadAllText(liveCl) == Log, "new file removed, changelog restored");
            isTrue(svc.Open() is { Id: "s-0001" } && svc.Open()!.M.State == "open", "the stage is still open");
            svc.TestHookAfterWrite = () => File.WriteAllText(liveCl, "damaged");
            try { svc.Promote(token, false, null, 8); isTrue(false, "should fail"); }
            catch (Exception ex) { isTrue(ex.Message.Contains("CHANGELOG_DIFFERS") && ex.Message.Contains("CHANGELOG_PREFIX_LOST"), ex.Message); }
            isTrue(!File.Exists(newFw) && File.ReadAllText(liveCl) == Log, "second rollback");
            svc.TestHookAfterWrite = null;
            var ok = svc.Promote(token, false, null, 8);
            isTrue(File.Exists(newFw) && File.ReadAllText(liveCl) == Log + "\n\n---\n\n" + Entry && ok.ArchivedTo is not null, "retry succeeds");
        });

        test("P4 V003 on its own: every way the disk can differ from the stage", () =>
        {
            byte[] B(string s) => System.Text.Encoding.UTF8.GetBytes(s);
            var good = new Aqtf.Validate.Checks.PromoteEvidence(B("new fw"), B("new fw"), B("old fw"), B("old fw"), B("cl\n---\nentry"), B("cl\n---\nentry"), B("cl"), B("cl"));
            isTrue(Aqtf.Validate.Checks.PromoteCheck.Run(good).Count == 0, "clean");
            string Codes(Aqtf.Validate.Checks.PromoteEvidence e) => string.Join(",", Aqtf.Validate.Checks.PromoteCheck.Run(e).Select(f => f.Code).OrderBy(x => x));
            isTrue(Codes(good with { LiveNewFramework = null }) == "NEW_FRAMEWORK_MISSING", "missing");
            isTrue(Codes(good with { LiveNewFramework = B("new fX") }) == "NEW_FRAMEWORK_DIFFERS", "differs");
            isTrue(Codes(good with { LiveOldFramework = B("old fx") }) == "OLD_FRAMEWORK_CHANGED", "old changed");
            isTrue(Codes(good with { LiveChangelog = B("cl\n---\nentrY") }) == "CHANGELOG_DIFFERS", "tail differs");
            isTrue(Codes(good with { LiveChangelog = B("Cl\n---\nentry") }) == "CHANGELOG_DIFFERS,CHANGELOG_PREFIX_LOST", "prefix lost");
            isTrue(Codes(good with { Backup = B("c") }) == "BACKUP_DIFFERS", "backup");
            isTrue(Aqtf.Validate.Checks.PromoteCheck.Run(good with { LiveNewFramework = B("new f") }).Single().Message.Contains("shorter is a prefix"), "length message");
        });

        test("P5 promote keeps the changelog's BOM and CRLF, byte for byte", () =>
        {
            var crlfLog = Log.Replace("\n", "\r\n");
            var v = McpTests.Vault(fw);
            var liveCl = Path.Combine(v, "A_Quantum-Theological_Framework_CHANGELOG.md");
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(new System.Text.UTF8Encoding(false).GetBytes(crlfLog)).ToArray();
            File.WriteAllBytes(liveCl, bytes);
            Run(v, async c =>
            {
                var token = await ReadyStage(c);
                var r = await Tool(c, "promote", new() { ["confirm"] = token });
                isTrue(r.IsError != true, Txt(r));
                var after = File.ReadAllBytes(liveCl);
                var expectedTail = new System.Text.UTF8Encoding(false).GetBytes(("\n\n---\n\n" + Entry).Replace("\n", "\r\n"));
                isTrue(after.AsSpan().StartsWith(bytes) && after.AsSpan(bytes.Length).SequenceEqual(expectedTail), "BOM kept, old bytes first, CRLF entry after");
                return 0;
            });
            var v2 = McpTests.Vault(fw, ("A_Quantum-Theological_Framework_CHANGELOG.md", "# c\r\n---\n\n*Version 2.07: x*"));
            Run(v2, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                await Tool(c, "bump_version", new());
                await Tool(c, "append_changelog", new() { ["entry"] = Entry });
                var r = await Tool(c, "promote", new() { ["dryRun"] = true });
                isTrue(r.IsError == true && Txt(r).Contains("mixed line endings"), "mixed endings are refused, not guessed: " + Txt(r));
                return 0;
            });
        });

        test("P6 read-only servers do not offer promote", () =>
        {
            McpTests.WithSession(LogVault(), async c =>
            {
                var names = (await c.ListToolsAsync()).Select(t => t.Name).ToList();
                isTrue(!names.Contains("promote"), string.Join(",", names));
                return 0;
            });
            McpTests.WithSession(LogVault(), async c =>
            {
                var p = (await c.ListToolsAsync()).Single(t => t.Name == "promote");
                isTrue(p.ProtocolTool.Annotations?.DestructiveHint == true, "promote is flagged destructive");
                return 0;
            }, write: true);
        });
        // ---------------------------------------------------------------- spec §7.3: the generated consistency paragraph
        async Task<CallToolResult> Ready(McpClient c, params Dictionary<string, object?>[] ops)
        {
            await Tool(c, "stage_edit", Edit(ops.Length == 0 ? [Op("replace", old: Anchor, @new: Anchor + " X")] : ops));
            return await Tool(c, "bump_version", new());
        }

        test("C1 draft_consistency_check: a small edit yields the measured sentences, in order, and writes nothing", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                var early = await Tool(c, "draft_consistency_check", new());
                isTrue(early.IsError == true && Txt(early).Contains("No stage is open"), "needs a stage");
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                var unbumped = await Tool(c, "draft_consistency_check", new());
                isTrue(unbumped.IsError == true && Txt(unbumped).Contains("Bump the version first"), Txt(unbumped));
                await Tool(c, "bump_version", new());
                var r = await Tool(c, "draft_consistency_check", new());
                isTrue(r.IsError != true, Txt(r));
                var para = Sc(r).GetProperty("paragraph").GetString()!;
                isTrue(para.StartsWith("*Consistency check performed. Heading structure diffed against v2.07: identical. ") && para.EndsWith("*"), para);
                isTrue(para.Contains("The Table of Contents was confirmed byte-identical."), "TOC");
                isTrue(para.Contains("§21.1, §21.2, §21.3, and §21.4 diffed and confirmed byte-identical."), "§21 identical: " + para);
                isTrue(para.Contains("No scriptural references were added or removed in the body."), "refs");
                isTrue(para.Contains("checked in both directions") && para.Contains("no new failures"), "relations");
                isTrue(para.Contains("every changed line: zero hits."), "V401");
                isTrue(para.EndsWith("Both version markers updated to 2.08. The immediately preceding changelog entry (v2.07) was confirmed intact before appending.*"), "closing sentences: " + para);
                var sources = Sc(r).GetProperty("sentences").EnumerateArray().Select(x => x.GetProperty("source").GetString()).ToList();
                isTrue(sources.First() == "intro" && sources.Last() == "V501" && sources.Contains("V101") && sources.Contains("V601"), string.Join(",", sources));
                isTrue(File.ReadAllText(StagePath(v, "changelog.md")) == Log, "nothing written");
                return 0;
            });
        });

        test("C2 the paragraph reports what changed: a new heading, an index listing, notes verbatim before the closing sentences", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                await Ready(c,
                    Op("insert", anchor: "## 9. Death, Consciousness, and the Intermediate State", text: "### 8.11 A Test Subsection\n\nA short test paragraph.\n\n", position: "before"),
                    Op("replace", section: "21.4", old: "Genesis 11:10-11; Genesis 11:12-13; ", @new: ""));
                var r = await Tool(c, "draft_consistency_check", new() { ["notes"] = new[] { "No new framework-specific position was established.", "Checked explicitly rather than assumed." } });
                isTrue(r.IsError != true, Txt(r));
                var para = Sc(r).GetProperty("paragraph").GetString()!;
                isTrue(para.Contains("Heading structure diffed against v2.07: one heading added (§8.11), none removed, renamed, or renumbered."), para);
                isTrue(para.Contains("The Table of Contents was confirmed byte-identical."), "top-level TOC unchanged by a subsection");
                isTrue(para.Contains("§21.1, §21.2, and §21.3 diffed and confirmed byte-identical.") && para.Contains("§21.4's §8 listing lost Genesis 11:10-11 and Genesis 11:12-13."), para);
                var i1 = para.IndexOf("No new framework-specific position was established. Checked explicitly rather than assumed.", StringComparison.Ordinal);
                var i2 = para.IndexOf("Both version markers", StringComparison.Ordinal);
                isTrue(i1 > 0 && i2 > i1, "notes verbatim, before the closing sentences");
                var nl = await Tool(c, "draft_consistency_check", new() { ["notes"] = new[] { "two\nlines" } });
                isTrue(nl.IsError == true && Txt(nl).Contains("single paragraph line"), "multi-line notes refused");
                return 0;
            });
        });

        test("C3 {{consistency_check}} in append_changelog is replaced by a fresh paragraph; misuse is refused", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                await Ready(c);
                var noPh = await Tool(c, "append_changelog", new() { ["entry"] = Entry, ["notes"] = new[] { "x" } });
                isTrue(noPh.IsError == true && Txt(noPh).Contains("only with the {{consistency_check}} line"), Txt(noPh));
                var twice = await Tool(c, "append_changelog", new() { ["entry"] = "*Version 2.08: a.*\n\n{{consistency_check}}\n\n{{consistency_check}}" });
                isTrue(twice.IsError == true && Txt(twice).Contains("exactly once"), Txt(twice));
                var inline = await Tool(c, "append_changelog", new() { ["entry"] = "*Version 2.08: a.* {{consistency_check}}" });
                isTrue(inline.IsError == true && Txt(inline).Contains("a line of its own"), Txt(inline));
                isTrue(File.ReadAllText(StagePath(v, "changelog.md")) == Log, "refusals wrote nothing");

                var entry = "*Version 2.08: a small clarification in the closing section.*\n\n{{consistency_check}}";
                var dry = await Tool(c, "append_changelog", new() { ["entry"] = entry, ["dryRun"] = true });
                isTrue(dry.IsError != true && Txt(dry).Contains("Generated consistency paragraph:"), Txt(dry));
                isTrue(File.ReadAllText(StagePath(v, "changelog.md")) == Log, "dry run writes nothing");
                var r = await Tool(c, "append_changelog", new() { ["entry"] = entry, ["notes"] = new[] { "Author note kept." } });
                isTrue(r.IsError != true, Txt(r));
                var cl = File.ReadAllText(StagePath(v, "changelog.md"));
                isTrue(!cl.Contains("{{") && cl.StartsWith(Log + "\n\n---\n\n*Version 2.08: a small clarification in the closing section.*\n\n*Consistency check performed. Heading structure diffed against v2.07: identical."), cl);
                isTrue(cl.Contains("Author note kept. Both version markers updated to 2.08."), "note placed before the closing sentences");
                isTrue(cl.EndsWith("confirmed intact before appending.*"), "ends with the predecessor sentence");
                var val = await Tool(c, "validate", new() { ["target"] = "stage", ["phase"] = "final", ["expectVersion"] = "2.08" });
                isTrue(Sc(val).GetProperty("gate").GetString() == "open", "final gate open with the generated paragraph: " + Txt(val));
                var late = await Tool(c, "draft_consistency_check", new());
                isTrue(late.IsError == true && Txt(late).Contains("already has its changelog entry"), "no draft after the append");
                return 0;
            });
        });

        test("C4 the paragraph does not claim what failed: a closed gate refuses, nothing is generated", () =>
        {
            var v = LogVault();
            Run(v, async c =>
            {
                await Tool(c, "stage_edit", Edit(Op("replace", old: Anchor, @new: Anchor + " X")));
                await Tool(c, "bump_version", new());
                await Tool(c, "stage_edit", Edit(Op("insert", anchor: Anchor + " X", text: " In this version the framework now says more.")));
                var r = await Tool(c, "draft_consistency_check", new());
                isTrue(r.IsError == true && Txt(r).Contains("Cannot generate the consistency paragraph") && Txt(r).Contains("V401"), Txt(r));
                var a = await Tool(c, "append_changelog", new() { ["entry"] = "*Version 2.08: a.*\n\n{{consistency_check}}" });
                isTrue(a.IsError == true && Txt(a).Contains("Nothing was written") && File.ReadAllText(StagePath(v, "changelog.md")) == Log, "append refuses too");
                return 0;
            });
        });

    }
}
