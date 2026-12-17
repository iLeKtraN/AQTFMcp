using System.Text.Json;
using Aqtf.Mcp;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Reading;
using Aqtf.Validate;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>get_section, search and find_references: unit tests on the reading layer plus tool-level tests on the real v2.07 text.</summary>
internal static class ReadingTests
{
    private static Task<CallToolResult> Tool(McpClient c, string name, Dictionary<string, object?> args) => McpTests.Call(c, name, args);
    private static JsonElement Sc(CallToolResult r) => r.StructuredContent!.Value;
    private static string Txt(CallToolResult r) => McpTests.Text(r);

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string fw)
    {
        string vault = McpTests.Vault(fw);
        T Run<T>(Func<McpClient, Task<T>> body) => McpTests.WithSession(vault, body);
        static IEnumerable<JsonElement> Arr(JsonElement e, string prop) => e.GetProperty(prop).EnumerateArray();

        // ------------------------------------------------------------------ SectionIndex / parsing units
        test("R0 SectionIndex: fences, entries, duplicates, preamble", () =>
        {
            var lines = new[] { "intro", "# T", "", "## 1. A", "text", "```", "## not a heading", "```", "### 1.1 B", "## 2. C", "*Version 9.9: first. second*" };
            var idx = SectionIndex.Build(lines, changelogEntries: false);
            isTrue(idx.Nodes.Count == 4, $"4 headings (fenced one ignored), got {idx.Nodes.Count}");
            isTrue(idx.At(0) is null && idx.LabelAt(0) == "(preamble)", "line before the first heading is preamble");
            isTrue(idx.FindByNumber("§1.1").Count == 1 && idx.Resolve("2").Title == "C", "number lookup with and without §");
            isTrue(idx.TopOf(idx.Resolve("1.1")).Num == "1", "TopOf(1.1) = 1");
            isTrue(idx.Resolve("1").SubtreeEnd == 9 && idx.Resolve("1").OwnEnd == 8, "subtree vs own extent");
            var withEntries = SectionIndex.Build(lines, changelogEntries: true);
            isTrue(withEntries.Nodes.Last().Label == "Version 9.9" && withEntries.Nodes.Last().Title == "first", "changelog entry node");
            try { SectionIndex.Build(new[] { "## 1. A", "## 1. A again" }, false).Resolve("1"); isTrue(false, "duplicate number must be ambiguous"); }
            catch (ToolInputException ex) { isTrue(ex.Message.Contains("matches 2"), ex.Message); }
        });

        test("R0b Scripture.ParseQuery forgives case and rejects non-references", () =>
        {
            string One(string q) => string.Join("|", Scripture.ParseQuery(q).Select(Scripture.Format));
            isTrue(One("john 3:16") == "John 3:16", One("john 3:16"));
            isTrue(One("1 corinthians 15:51-52") == "1 Corinthians 15:51-52", One("1 corinthians 15:51-52"));
            isTrue(One("song of solomon 2:1") == "Song of Solomon 2:1", One("song of solomon 2:1"));
            isTrue(One("Genesis 6") == "Genesis 6", One("Genesis 6"));
            isTrue(One("hello 3:16") == "" && One("Sümer 2025") == "" && One("Genesis") == "", "non-references are empty");
        });

        // ------------------------------------------------------------------ get_section
        test("R1 outline: 21 numbered sections plus Preface and TOC, no document-title entry", () => Run(async c =>
        {
            var r = await Tool(c, "get_section", new() { ["depth"] = 1 });
            var secs = Arr(Sc(r), "sections").ToList();
            isTrue(secs.All(s => s.GetProperty("level").GetInt32() == 2), "all level 2");
            isTrue(secs.Count(s => s.GetProperty("num").ValueKind == JsonValueKind.String) == 21, "21 numbered");
            isTrue(secs.Count == 23, $"23 entries, got {secs.Count}");
            isTrue(Txt(r).Contains("§8 The Flood: Mechanism and Purpose") && Txt(r).Contains("148 deeper headings"), "text outline");
            return 0;
        }));

        test("R2 get_section: by number, §number and title; paging reassembles the section", () => Run(async c =>
        {
            var byNum = await Tool(c, "get_section", new() { ["section"] = "8.10", ["maxChars"] = 100000 });
            var bySym = await Tool(c, "get_section", new() { ["section"] = "§8.10", ["maxChars"] = 100000 });
            var byTitle = await Tool(c, "get_section", new() { ["section"] = "Archaic Ancestry and the Post-Flood Dispersion", ["maxChars"] = 100000 });
            isTrue(Txt(byNum) == Txt(bySym) && Txt(byNum) == Txt(byTitle), "three ways in, same section");
            isTrue(Txt(byNum).StartsWith("§8.10 Archaic Ancestry and the Post-Flood Dispersion"), "header");
            var sec = Sc(byNum).GetProperty("section");
            isTrue(sec.GetProperty("startLine").GetInt32() == 991 && sec.GetProperty("endLine").GetInt32() == 1009, "extent");
            isTrue(!Sc(byNum).GetProperty("truncated").GetBoolean(), "not truncated");

            var p1 = await Tool(c, "get_section", new() { ["section"] = "8.10", ["maxChars"] = 1000 });
            isTrue(Sc(p1).GetProperty("truncated").GetBoolean(), "first page truncated");
            var next = Sc(p1).GetProperty("nextOffset").GetInt32();
            var p2 = await Tool(c, "get_section", new() { ["section"] = "8.10", ["maxChars"] = 100000, ["offset"] = next });
            isTrue(Sc(p2).GetProperty("section").GetProperty("returnedFromLine").GetInt32() == Sc(p1).GetProperty("section").GetProperty("returnedToLine").GetInt32() + 1, "pages are contiguous");
            isTrue(Txt(byNum).EndsWith(Txt(p2).Split("\n\n", 2)[1].TrimEnd()), "tail of page 2 is the tail of the section");

            // The section text must also be in the structured content, which some clients show in place of the text block.
            var scText = Sc(byNum).GetProperty("text").GetString()!;
            isTrue(scText.StartsWith("### 8.10 ") && scText.Length > 100, "structured text carries the section body");
            isTrue(Txt(byNum).EndsWith(scText), "structured text matches the text block's body");
            isTrue(scText.StartsWith(Sc(p1).GetProperty("text").GetString()!) && scText.EndsWith(Sc(p2).GetProperty("text").GetString()!), "structured pages are the head and tail of the section");
            return 0;
        }));

        test("R3 get_section: includeSubsections=false stops at the first child and lists the children", () => Run(async c =>
        {
            var full = await Tool(c, "get_section", new() { ["section"] = "7.5", ["maxChars"] = 100000 });
            var own = await Tool(c, "get_section", new() { ["section"] = "7.5", ["includeSubsections"] = false, ["maxChars"] = 100000 });
            isTrue(Sc(own).GetProperty("section").GetProperty("endLine").GetInt32() < Sc(full).GetProperty("section").GetProperty("endLine").GetInt32(), "shorter");
            var kids = Arr(Sc(own), "subsections").Select(k => k.GetProperty("num").GetString()).ToList();
            isTrue(kids.Contains("7.5.1") && kids.Contains("7.5.2"), string.Join(",", kids));
            isTrue(Txt(own).Contains("[subsections:") && !Txt(own).Contains("#### 7.5.1"), "children listed, not included");
            return 0;
        }));

        test("R4 get_section on the changelog by version", () =>
        {
            var dir = McpTests.Vault(fw, ("A_Quantum-Theological_Framework_CHANGELOG.md",
                "# Changelog\n\n---\n\n*Version 2.06: earlier*\n\n*Version 2.07: Added the finding from Sümer et al. (2025).*\n"));
            McpTests.WithSession(dir, async c =>
            {
            var a = await Tool(c, "get_section", new() { ["section"] = "2.07", ["document"] = "changelog" });
            var b = await Tool(c, "get_section", new() { ["section"] = "v2.07", ["document"] = "changelog" });
            isTrue(Txt(a).StartsWith("Version 2.07") && Txt(a).Contains("Sümer"), "entry text");
            isTrue(Txt(a) == Txt(b), "'v' prefix accepted");
            return 0;
            });
        });

        test("R5 get_section: ambiguity, absence and bad paging are tool errors that say what to do", () => Run(async c =>
        {
            var amb = await Tool(c, "get_section", new() { ["section"] = "Nephilim" });
            isTrue(amb.IsError == true && Txt(amb).Contains("matches") && Txt(amb).Contains("§7.4"), "ambiguous title lists candidates");
            var none = await Tool(c, "get_section", new() { ["section"] = "99.9" });
            isTrue(none.IsError == true && Txt(none).Contains("No section matches"), "absent");
            var past = await Tool(c, "get_section", new() { ["section"] = "8.10", ["offset"] = 500 });
            isTrue(past.IsError == true && Txt(past).Contains("past the end"), "offset past end");
            var badDepth = await Tool(c, "get_section", new() { ["depth"] = 9 });
            isTrue(badDepth.IsError == true, "depth range");
            var badDoc = await Tool(c, "get_section", new() { ["document"] = "../x.md" });
            isTrue(badDoc.IsError == true && Txt(badDoc).Contains("outside the vault"), "document is path-guarded");
            return 0;
        }));

        // ------------------------------------------------------------------ search
        test("R6 search: accent- and case-insensitive; wholeWord excludes 'Sumerian'; all_words ignores order", () => Run(async c =>
        {
            int Total(CallToolResult r) => Sc(r).GetProperty("totalHits").GetInt32();
            var a = Total(await Tool(c, "search", new() { ["query"] = "Sümer" }));
            var b = Total(await Tool(c, "search", new() { ["query"] = "SUMER" }));
            var w = Total(await Tool(c, "search", new() { ["query"] = "sumer", ["wholeWord"] = true }));
            isTrue(a == b && a == 9, $"accent/case-insensitive: {a} vs {b}");
            isTrue(w == 6, $"wholeWord excludes Sumerian: {w}");
            var x = Total(await Tool(c, "search", new() { ["query"] = "Neanderthal Denisovan", ["mode"] = "all_words" }));
            var y = Total(await Tool(c, "search", new() { ["query"] = "Denisovan Neanderthal", ["mode"] = "all_words" }));
            isTrue(x == y && x == 17, $"all_words order-insensitive: {x} vs {y}");
            return 0;
        }));

        test("R7 search: hits carry line and section; scope limits to a subtree; regex works and rejects bad patterns", () => Run(async c =>
        {
            var s = await Tool(c, "search", new() { ["query"] = "Babel", ["section"] = "8.10" });
            var hit = Arr(Sc(s).GetProperty("documents")[0], "hits").Single();
            isTrue(Sc(s).GetProperty("totalHits").GetInt32() == 1 && hit.GetProperty("line").GetInt32() == 997 && hit.GetProperty("section").GetString()!.StartsWith("§8.10"), "scoped hit");
            var rx = await Tool(c, "search", new() { ["query"] = @"Zhu\b.{0,60}2025", ["mode"] = "regex" });
            isTrue(Sc(rx).GetProperty("totalHits").GetInt32() == 2, "regex hits");
            var bad = await Tool(c, "search", new() { ["query"] = "(", ["mode"] = "regex" });
            isTrue(bad.IsError == true && Txt(bad).Contains("Invalid regular expression"), "bad regex");
            var none = await Tool(c, "search", new() { ["query"] = "qqqqzzzz" });
            isTrue(Sc(none).GetProperty("totalHits").GetInt32() == 0 && Txt(none).StartsWith("No matches"), "no matches says so");
            return 0;
        }));

        test("R8 search across the vault shares the listing between documents", () =>
        {
            var dir = McpTests.Vault(fw, ("A_Quantum-Theological_Framework_v2_08.md", fw.Replace("Babel", "Bábel")));
            McpTests.WithSession(dir, async c =>
            {
                var r = await Tool(c, "search", new() { ["query"] = "Babel", ["document"] = "all", ["maxResults"] = 6 });
                var docs = Arr(Sc(r), "documents").ToList();
                isTrue(docs.Count >= 2, "more than one document had hits");
                isTrue(docs.All(d => d.GetProperty("hits").GetArrayLength() >= 1), "every document with hits lists some");
                isTrue(docs.Sum(d => d.GetProperty("hits").GetArrayLength()) <= 6 + docs.Count * 3, "listing is capped");
                var both = await Tool(c, "search", new() { ["query"] = "Babel", ["document"] = "all", ["section"] = "8" });
                isTrue(both.IsError == true, "section + all is rejected");
                return 0;
            });
        });

        // ------------------------------------------------------------------ find_references
        test("R9 find_references scripture: relations are labelled from the asker's side; index coverage is reported", () => Run(async c =>
        {
            var r = await Tool(c, "find_references", new() { ["query"] = "Genesis 11:1-9", ["maxResults"] = 50 });
            isTrue(Sc(r).GetProperty("kind").GetString() == "scripture", "detected as scripture");
            var cites = Arr(Sc(r), "citations").ToList();
            string Rel(string reference) => cites.First(x => x.GetProperty("reference").GetString() == reference).GetProperty("relation").GetString()!;
            isTrue(Rel("Genesis 11:1-9") == "exact", "exact");
            isTrue(Rel("Genesis 11:1-4") == "narrower", "11:1-4 lies inside 11:1-9");
            isTrue(Rel("Genesis 11") == "broader", "the whole chapter contains 11:1-9");
            var idx = Arr(Sc(r), "indexEntries").ToList();
            isTrue(idx.Any(i => i.GetProperty("index").GetString() == "§21.1" && i.GetProperty("where").GetString() == "Babel and the Dispersion of Nations" && i.GetProperty("relation").GetString() == "exact"), "§21.1 group");
            isTrue(idx.Any(i => i.GetProperty("index").GetString() == "§21.4" && i.GetProperty("where").GetString() == "§8"), "§21.4 line");
            var lower = await Tool(c, "find_references", new() { ["query"] = "jude 9" });
            isTrue(Sc(lower).GetProperty("kind").GetString() == "scripture" && Sc(lower).GetProperty("totalCitations").GetInt32() == 3, "lower-case 'jude 9': 3 citations");
            var changelog = await Tool(c, "find_references", new() { ["query"] = "Genesis 6:4", ["document"] = "2.07", ["kind"] = "scripture" });
            isTrue(Sc(changelog).GetProperty("totalCitations").GetInt32() > 0, "explicit kind");
            return 0;
        }));

        test("R10 find_references source: bibliography entry, declared sections checked against the text, body citations", () => Run(async c =>
        {
            var r = await Tool(c, "find_references", new() { ["query"] = "Sümer 2025" });
            isTrue(Sc(r).GetProperty("kind").GetString() == "source", "detected as source");
            var entry = Arr(Sc(r), "bibliographyEntries").Single();
            var declared = Arr(entry, "declaredSections").ToDictionary(d => d.GetProperty("section").GetString()!, d => d.GetProperty("cited").ValueKind == JsonValueKind.True);
            isTrue(declared.Keys.OrderBy(x => x).SequenceEqual(new[] { "3.3", "7.5.1" }) && declared.Values.All(v => v), "both declared sections really cite it");
            isTrue(Arr(Sc(r), "citations").Any(x => x.GetProperty("section").GetString()!.StartsWith("§7.5.1")), "body citation in §7.5.1");
            isTrue(Sc(r).GetProperty("surnames").GetString() == "Sümer", "surname shown as typed");

            var li = await Tool(c, "find_references", new() { ["query"] = "Li 2024" });   // 'Li' is too short for the engine's own key
            var le = Arr(Sc(li), "bibliographyEntries").Single();
            isTrue(Arr(le, "declaredSections").Single().GetProperty("cited").ValueKind == JsonValueKind.True, "short-surname entry still checked");

            var none = await Tool(c, "find_references", new() { ["query"] = "Nobodyatall 1999", ["kind"] = "source" });
            isTrue(Sc(none).GetProperty("totalCitations").GetInt32() == 0 && Txt(none).Contains("Nothing found"), "nothing found says so");
            return 0;
        }));

        test("R11 find_references section: inbound cross-references, split by inside/outside", () => Run(async c =>
        {
            var r = await Tool(c, "find_references", new() { ["query"] = "§8.10" });
            isTrue(Sc(r).GetProperty("kind").GetString() == "section" && Sc(r).GetProperty("externalReferences").GetInt32() == 1, "one outside reference");
            var h = Arr(Sc(r), "references").Single();
            isTrue(h.GetProperty("line").GetInt32() == 777 && h.GetProperty("section").GetString()!.Contains("§7.8"), "from §7.8");
            var plain = await Tool(c, "find_references", new() { ["query"] = "8.10" });
            isTrue(Txt(plain) == Txt(r), "'8.10' and '§8.10' agree");

            var p = await Tool(c, "find_references", new() { ["query"] = "7.5", ["maxResults"] = 200 });
            var refs = Arr(Sc(p), "references").ToList();
            isTrue(refs.Any(x => x.GetProperty("internal").GetBoolean()) && refs.Any(x => !x.GetProperty("internal").GetBoolean()), "inside and outside both present");
            var direct = await Tool(c, "find_references", new() { ["query"] = "7.5", ["includeSubsections"] = false, ["maxResults"] = 200 });
            isTrue(Sc(direct).GetProperty("externalReferences").GetInt32() < Sc(p).GetProperty("externalReferences").GetInt32(), "excluding subsections lowers the count");
            return 0;
        }));

        test("R12 find_references: bad kind and empty query are tool errors", () => Run(async c =>
        {
            var bad = await Tool(c, "find_references", new() { ["query"] = "x", ["kind"] = "poem" });
            isTrue(bad.IsError == true && Txt(bad).Contains("'kind'"), "kind");
            var notRef = await Tool(c, "find_references", new() { ["query"] = "Sümer", ["kind"] = "scripture" });
            isTrue(notRef.IsError == true && Txt(notRef).Contains("not a scripture reference"), "forced scripture on a name");
            return 0;
        }));

        // ------------------------------------------------------------------ the vault as Colin keeps it
        test("R13 vault classification and kind aliases match the real file names", () =>
        {
            var dir = McpTests.Vault(fw,
                ("A Quantum-Theological Framework - Condensed v0.3.md", "# Condensed\n\n## 1. One\ntext\n"),
                ("AQTF_Condensed_CHANGELOG.md", "# c\n"),
                ("AQTF - Condensed Companion Guidelines v1.2.md", "# g\n"),
                ("AQTF - Guidelines v4.md", "# g4\n"),
                ("AQTF - validate Specification Draft2.md", "# s\n"),
                ("AQTF - STATUS.md", "# Status\n\n## Open\nnothing\n"));
            var store = new DocumentStore(dir);
            var by = store.List().ToDictionary(d => d.FileName);
            isTrue(by["A Quantum-Theological Framework - Condensed v0.3.md"].Kind == DocKind.Condensed && by["A Quantum-Theological Framework - Condensed v0.3.md"].Version == "0.3", "condensed edition, not mistaken for the framework");
            isTrue(!by["A Quantum-Theological Framework - Condensed v0.3.md"].IsCurrent && by["A_Quantum-Theological_Framework_v2_07.md"].IsCurrent, "current stays v2.07");
            isTrue(by["AQTF - Condensed Companion Guidelines v1.2.md"].Kind == DocKind.Guidelines && by["AQTF - Guidelines v4.md"].Version == "4", "guidelines and their versions");
            isTrue(by["AQTF - validate Specification Draft2.md"].Kind == DocKind.Specification, "specification");
            isTrue(by.TryGetValue("AQTF - STATUS.md", out var st) && st.Kind == DocKind.Status && !st.IsCurrent, "status document listed as its own kind");
            string Name(string alias) => Path.GetFileName(store.Resolve(alias));
            isTrue(Name("condensed") == "A Quantum-Theological Framework - Condensed v0.3.md", "alias condensed");
            isTrue(Name("guidelines") == "AQTF - Guidelines v4.md" && Name("condensed-guidelines") == "AQTF - Condensed Companion Guidelines v1.2.md", "guideline aliases keep the editions apart");
            isTrue(Name("changelog") == "A_Quantum-Theological_Framework_CHANGELOG.md" && Name("condensed-changelog") == "AQTF_Condensed_CHANGELOG.md", "changelog aliases keep the editions apart");
            isTrue(Name("status") == "AQTF - STATUS.md", "alias status");
            try { store.Resolve("summary"); isTrue(false, "summary is not in this vault"); }
            catch (ToolInputException ex) { isTrue(ex.Message.Contains("No 'summary' document"), ex.Message); }
            McpTests.WithSession(dir, async c =>
            {
                var r = await Tool(c, "get_section", new() { ["section"] = "1", ["document"] = "condensed" });
                isTrue(Txt(r).Contains("§1 One") && Txt(r).Contains("text"), "condensed edition readable by alias");
                return 0;
            });
        });
    }
}
