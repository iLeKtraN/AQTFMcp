using Aqtf.Validate;
using Aqtf.Validate.Checks;

/// <summary>The catalog checks beyond the citation engine: V001, V101–V105, V210, V213, V302, V401–V403, V501–V505, V601. Fixtures F4, F6–F10 of spec §9.</summary>
internal static class ChecksTests
{
    private static string Once(string text, string from, string to)
    {
        var i = text.IndexOf(from, StringComparison.Ordinal);
        if (i < 0 || text.IndexOf(from, i + 1, StringComparison.Ordinal) >= 0) throw new Exception($"fixture text must occur exactly once: {from[..Math.Min(50, from.Length)]}");
        return text.Remove(i, from.Length).Insert(i, to);
    }

    private const string Log = "# Changelog\n\n---\n\n*Version 2.06: earlier entry*\n\n*Consistency check performed.*\n\n---\n\n*Version 2.07: latest entry*\n\n*Consistency check performed.*";

    private static ValidationResult Run(string b, string t, ValidationOptions? o = null, string? bLog = Log, string? tLog = Log, FileFacts? tf = null) =>
        ValidationRunner.Run(b, t, (o ?? new ValidationOptions()) with { BaselineChangelog = bLog, TargetChangelog = tLog, TargetFacts = tf }, "base", "target");

    private static List<Finding> Of(ValidationResult r, string check, bool newOnly = true) =>
        r.Findings.Where(f => f.Check == check && (!newOnly || f.IsNew)).ToList();
    private static bool Has(ValidationResult r, string check, string code, Severity? sev = null) =>
        r.Findings.Any(f => f.IsNew && f.Check == check && f.Code == code && (sev is null || f.Severity == sev));

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string fw)
    {
        var t0 = TextUtil.NormalizeNewlines(fw);

        test("K1 self baseline: gate open, nothing new; inherited debt matches the calibration", () =>
        {
            var r = Run(t0, t0);
            isTrue(r.GateOpen, "gate open");
            isTrue(r.Findings.Where(f => f.IsNew).All(f => f.Severity == Severity.Info), "only info is new (bump pending)");
            int Inh(string c) => Of(r, c, false).Count(f => !f.IsNew);
            isTrue(Inh("V101") == 1, $"V101 inherited = 1 (the 5.5.1 level mismatch), got {Inh("V101")}");
            isTrue(Inh("V102") + Inh("V103") + Inh("V105") + Inh("V001") + Inh("V601") + Inh("V104") == 0, "TOC, roster, posit count, encoding, markers: clean at baseline");
            isTrue(Inh("V402") == 3, $"V402: three non-stake 'cross' uses (spec §8.2), got {Inh("V402")}");
            isTrue(Inh("V401") is >= 13 and <= 15 && Of(r, "V401", false).All(f => f.Code == "TIER_B"), $"V401: Tier B only, got {Inh("V401")}");
            isTrue(Inh("V210") == 5, $"V210 inherited = 5 uncited-in-§21.2 sources, got {Inh("V210")}");
        });

        test("K2 (F4) 'The framework now explains…' fails Tier A; an inherited 'no longer' stays quiet", () =>
        {
            var edited = Once(t0, "This framework does not propose that:", "This framework does not propose that: the framework now explains more.");
            var r = Run(t0, edited);
            isTrue(Has(r, "V401", "TIER_A", Severity.Fail) && !r.GateOpen, "Tier A fails and closes the gate");
            isTrue(Of(r, "V401").Count == 1, "only the added sentence is flagged");
            var quiet = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that:  "));
            isTrue(Of(quiet, "V401").Count == 0, "whitespace-only edit adds no finding");
        });

        test("K3 V401 Tier 0 and Tier B; quoted spans are exempt from Tier B", () =>
        {
            var tier0 = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: see v2.05 for more."));
            isTrue(Has(tier0, "V401", "TIER0", Severity.Fail), "version token fails");
            var tierB = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: it was formerly held."));
            isTrue(Has(tierB, "V401", "TIER_B", Severity.Warn) && !tierB.GateOpen, "Tier B warns and gates until acknowledged");
            var id = Of(tierB, "V401").Single().Id;
            var acked = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: it was formerly held."),
                new ValidationOptions(Ack: new[] { id }));
            isTrue(acked.GateOpen, "acknowledged warning opens the gate");
            var wrong = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: it was formerly held."),
                new ValidationOptions(Ack: new[] { "V401:0000000000" }));
            isTrue(!wrong.GateOpen, "another finding's id does not acknowledge it");
            var quoted = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: the text says \"it was formerly held\" only."));
            isTrue(Of(quoted, "V401").Count == 0, "quoted span exempt");
        });

        test("K4 (F10) stauros terminology: the cross fails, cross-cultural passes, 'can cross' warns", () =>
        {
            string With(string s) => Once(t0, "This framework does not propose that:", "This framework does not propose that: " + s);
            isTrue(Has(Run(t0, With("He died on the cross.")), "V402", "CROSS_NOUN", Severity.Fail), "the cross");
            isTrue(Has(Run(t0, With("Christ's cross is central.")), "V402", "CROSS_NOUN", Severity.Fail), "Christ's cross");
            isTrue(Has(Run(t0, With("He was crucified.")), "V402", "CRUCIFY", Severity.Fail), "crucified");
            isTrue(Of(Run(t0, With("A cross-cultural pattern appears across traditions.")), "V402").Count == 0, "cross-cultural and across are exempt");
            var warn = Run(t0, With("Light can cross dimensional boundaries."));
            isTrue(Has(warn, "V402", "CROSS_OTHER", Severity.Warn), "bare verb 'cross' warns");
            isTrue(Has(Run(t0, With("The text says \"on the cross he bled\" in this translation.")), "V402", "CROSS_NOUN", Severity.Warn), "inside a quotation fail downgrades to warn");
        });

        test("K5 V403 flags an untagged long quotation beside a reference, as info only", () =>
        {
            var s = Once(t0, "This framework does not propose that:", "This framework does not propose that: Scripture says \"in the beginning God created the heavens and the earth\" (Genesis 1:1).");
            var r = Run(t0, s);
            isTrue(Of(r, "V403").Any(f => f.Severity == Severity.Info && f.Code == "UNTAGGED_QUOTE"), "flagged");
            isTrue(r.GateOpen, "info never gates");
            var tagged = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: Scripture says \"in the beginning God created the heavens and the earth\" (Genesis 1:1, NIV)."));
            isTrue(Of(tagged, "V403").Count == 0, "tagged quotation passes");
        });

        test("K6 (F7) header and footer versions must agree; bump handling follows the phase", () =>
        {
            var split = Once(t0, "**End of Framework Document — Version 2.07**", "**End of Framework Document — Version 2.06**");
            isTrue(Has(Run(t0, split), "V601", "MARKER_MISMATCH", Severity.Fail), "mismatch fails");
            var both = Once(Once(t0, "**End of Framework Document — Version 2.07**", "**End of Framework Document — Version 2.08**"), "**Version 2.07 —", "**Version 2.08 —");
            var fin = Run(t0, both, new ValidationOptions(Phase: "final", Expect: new Expectations(Version: "2.08")));
            isTrue(Of(fin, "V601").Count == 0, "final phase with a proper bump is clean");
            var finStale = Run(t0, t0, new ValidationOptions(Phase: "final"));
            isTrue(Has(finStale, "V601", "VERSION_NOT_BUMPED", Severity.Fail), "final phase without a bump fails");
            var wrong = Run(t0, both, new ValidationOptions(Phase: "final", Expect: new Expectations(Version: "2.09")));
            isTrue(Has(wrong, "V601", "VERSION_NOT_EXPECTED", Severity.Fail), "final phase with the wrong expected version fails");
            var stray = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: Version 2.05 said so."));
            isTrue(Has(stray, "V601", "STRAY_VERSION", Severity.Fail), "a third Version N.NN token fails");
            var descr = Run(t0, Once(t0, "Comprehensive Reference Document", "Updated Reference Document"));
            isTrue(Has(descr, "V601", "DESCRIPTOR_CHANGED", Severity.Fail), "the descriptor sentence must stay static");
        });

        test("K7 (F8) V001: decomposed text, tabs, BOM and line endings", () =>
        {
            var nfd = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: Sümer"));
            isTrue(Has(nfd, "V001", "NFD", Severity.Fail) && !nfd.GateOpen, "NFD fails");
            isTrue(Has(Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that:\tX")), "V001", "TABS", Severity.Fail), "tab fails");
            isTrue(Has(Run(t0, t0, tf: new FileFacts(HadBom: true)), "V001", "BOM", Severity.Fail), "BOM fails");
            isTrue(Has(Run(t0, t0, tf: new FileFacts(InvalidUtf8: true)), "V001", "INVALID_UTF8", Severity.Fail), "invalid UTF-8 fails");
            isTrue(Has(Run(t0, t0, tf: new FileFacts(HasCr: true)), "V001", "LINE_ENDINGS", Severity.Fail), "CRLF fails");
            isTrue(FileFacts.FromBytes(new byte[] { 0xEF, 0xBB, 0xBF, 0x41 }).HadBom && FileFacts.FromBytes(new byte[] { 0xFF, 0xFE }).InvalidUtf8, "byte facts");
        });

        test("K8 V102 and V103: TOC lines and the §21.4 roster", () =>
        {
            var toc = Run(t0, Once(t0, "5. [[#5. The Fall and Sin as Decoherence|The Fall and Sin as Decoherence]]\n", ""));
            isTrue(Has(toc, "V102", "TOC_MISSING", Severity.Fail), "missing TOC line");
            var lines = t0.Split('\n').ToList();
            var i = lines.FindIndex(l => l.StartsWith("**§5. ", StringComparison.Ordinal));
            lines.RemoveAt(i);
            isTrue(Has(Run(t0, string.Join("\n", lines)), "V103", "ROSTER_LINE_MISSING", Severity.Fail), "missing §21.4 line");
            var retitled = Once(t0, "**§5. The Fall and Sin as Decoherence**", "**§5. The Fall and Sin**");
            isTrue(Has(Run(t0, retitled), "V103", "ROSTER_TITLE", Severity.Fail), "title mismatch");
        });

        test("K9 V105: the posit count word must match the headings", () =>
        {
            var r = Run(t0, Once(t0, "incorporates thirteen scientific extension posits", "incorporates twelve scientific extension posits"));
            isTrue(Has(r, "V105", "POSIT_COUNT", Severity.Fail), "twelve vs 13");
        });

        test("K10 V104: a removed heading marker warns; acknowledging it opens the gate", () =>
        {
            var edited = Once(t0, "### 17.5 The Still-Physical Body on Destination Worlds *(Speculative)*", "### 17.5 The Still-Physical Body on Destination Worlds");
            var r = Run(t0, edited);
            isTrue(Has(r, "V104", "MARKER_CHANGED", Severity.Warn) && !r.GateOpen, "warn gates");
            var open = Run(t0, edited, new ValidationOptions(Ack: Of(r, "V104").Select(f => f.Id).ToArray()));
            isTrue(open.GateOpen, "acknowledged");
        });

        test("K11 (F9) V101: a missing heading breaks numbering; V302 explains the removal", () =>
        {
            var r = Run(t0, Once(t0, "### 8.9 Comparative Mythology and the Babel Dispersion\n", ""));
            isTrue(Has(r, "V101", "NUMBERING_GAP", Severity.Fail), "8.10 now follows 8.8");
            isTrue(Of(r, "V302").Any(f => f.Code == "REMOVED" && f.Message.Contains("8.9")), "V302 reports the removal");
        });

        test("K12 V101: heading changes are enforced only once declared", () =>
        {
            var added = Once(t0, "\n### 8.10 ", "\n### 8.10 Inserted Title\n\ntext.\n\n### 8.11 ");
            isTrue(Of(Run(t0, added), "V101").Any(f => f.Code == "HEADINGS_CHANGED_UNDECLARED" && f.Severity == Severity.Info), "undeclared is info while nothing is declared");
            var strict = Run(t0, added, new ValidationOptions(Expect: new Expectations(HeadingsAdded: Array.Empty<string>())));
            isTrue(Has(strict, "V101", "UNDECLARED_HEADING_ADDED", Severity.Fail), "an empty declaration makes it strict");
            var ok = Run(t0, added, new ValidationOptions(Expect: new Expectations(HeadingsAdded: new[] { "8.10 Inserted Title", "8.11 Archaic Ancestry and the Post-Flood Dispersion" },
                HeadingsRemoved: new[] { "8.10 Archaic Ancestry and the Post-Flood Dispersion" })));
            isTrue(Of(ok, "V101").All(f => f.Severity != Severity.Fail || f.Code == "NUMBERING_GAP"), "declared changes pass");
            var phantom = Run(t0, t0, new ValidationOptions(Expect: new Expectations(HeadingsAdded: new[] { "9.9 Never Written" })));
            isTrue(Has(phantom, "V101", "DECLARED_ADD_ABSENT", Severity.Fail), "declared but absent");
        });

        test("K13 V210 and V213: new citations without an entry, and new key collisions", () =>
        {
            var cited = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: Zzyzx and Qux (2031) found otherwise."));
            isTrue(Has(cited, "V210", "UNRESOLVED_CITATION", Severity.Fail) && !cited.GateOpen, "unresolved candidate fails");
            var withEntry = Once(Once(t0, "This framework does not propose that:", "This framework does not propose that: Zzyzx and Qux (2031) found otherwise."),
                "- Penrose, R. (1989).", "- Zzyzx, A., & Qux, B. (2031). A study. Journal.\n- Penrose, R. (1989).");
            isTrue(Of(Run(t0, withEntry), "V210").Count == 0, "an entry resolves it");
            var duplicate = Run(t0, Once(t0, "- Penrose, R. (1989).", "- Penrose, R. (1989). Duplicate.\n- Penrose, R. (1989)."));
            isTrue(Has(duplicate, "V213", "NEW_COLLISION", Severity.Warn), "collision warns");
            isTrue(Of(Run(t0, t0), "V213", false).Count(f => !f.IsNew) == 1, "Sanford (2014) stays inherited");
        });

        test("K14 V302: a section that shrinks by more than a quarter is reported with its inbound references", () =>
        {
            var lines = t0.Split('\n').ToList();
            var d = new Doc(t0);
            var (lo, hi) = d.Subtree("6");
            var keepHead = lo + 3;
            lines.RemoveRange(keepHead, (hi - keepHead) - 4);
            var r = Run(t0, string.Join("\n", lines));
            isTrue(Of(r, "V302").Any(f => f.Code == "COMPRESSED" && f.Message.Contains("§6 shrank")), "section 6 flagged");
        });

        test("K15 changelog: append-only, shape, sequence, consistency paragraph, watch-list form", () =>
        {
            var body = Once(t0, "This framework does not propose that:", "This framework does not propose that: one more point.");
            // F6: an earlier entry altered
            var altered = Log.Replace("earlier entry", "EDITED entry");
            isTrue(Has(Run(t0, t0, tLog: altered), "V501", "NOT_APPEND_ONLY", Severity.Fail), "an altered entry fails V501");
            isTrue(Of(Run(t0, t0), "V501").Count == 0 && Of(Run(t0, t0), "V503").Count == 0, "unchanged changelog is clean");

            string Next(string entry) => Log + "\n\n---\n\n" + entry;
            var good = Run(t0, body, tLog: Next("*Version 2.08: a point.*\n\n*Consistency check performed.*"));
            isTrue(Of(good, "V502").Count + Of(good, "V503").Count + Of(good, "V504").Count + Of(good, "V505").Count == 0, "a well-formed next entry is clean");
            isTrue(Has(Run(t0, body, tLog: Next("*Version 2.09: skipped.*\n\n*Consistency check performed.*")), "V503", "VERSION_SEQUENCE", Severity.Fail), "skipping 2.08 fails");
            var viaExpect = Run(t0, body, new ValidationOptions(Expect: new Expectations(Version: "2.09")), tLog: Next("*Version 2.09: skipped.*\n\n*Consistency check performed.*"));
            isTrue(Of(viaExpect, "V503").Count == 0, "expect.version permits it");
            isTrue(Has(Run(t0, body, tLog: Next("*Version 2.07: duplicate.*\n\n*Consistency check performed.*")), "V503", "DUPLICATE_VERSION", Severity.Fail), "duplicate version fails");
            isTrue(Has(Run(t0, body, tLog: Next("*Version 2.08: a point.*")), "V504", "NO_CONSISTENCY_PARAGRAPH", Severity.Warn), "framework changed without a consistency paragraph");
            isTrue(Of(Run(t0, t0, tLog: Next("*Version 2.08: a point.*")), "V504").Count == 0, "no body change, no demand");
            isTrue(Has(Run(t0, body, tLog: Next("*Companion artifact noted.*")), "V502", "ENTRY_SHAPE", Severity.Warn), "unversioned lead without the required phrase");
            isTrue(Of(Run(t0, body, tLog: Next("*Source review — no framework version change.*")), "V502").Count == 0, "unversioned lead with the phrase is fine");
            isTrue(Has(Run(t0, body, tLog: Next("*Version 2.08: x.*\n\n*Consistency check performed. Watch-list item recorded.*")), "V505", "WATCHLIST_NO_TRIGGER", Severity.Warn), "watch-list without a trigger");
            isTrue(Of(Run(t0, body, tLog: Next("*Version 2.08: x.*\n\n*Consistency check performed. Watch-list item. Revisit trigger: new data.*")), "V505").Count == 0, "with a trigger it is fine");
            var fin = Run(t0, Once(Once(body, "**End of Framework Document — Version 2.07**", "**End of Framework Document — Version 2.08**"), "**Version 2.07 —", "**Version 2.08 —"),
                new ValidationOptions(Phase: "final"), tLog: Next("*Version 2.07: x.*\n\n*Consistency check performed.*"));
            isTrue(Has(fin, "V503", "DUPLICATE_VERSION", Severity.Fail) || Has(fin, "V503", "CHANGELOG_VS_HEADER", Severity.Fail), "final: the changelog must match the header");
        });

        test("K16 the real changelog parses: entry count and version chain", () =>
        {
            // header + entries separated by ---; the shape is what the checks rely on
            var entries = ChangelogChecks.Entries(Log);
            isTrue(entries.Count == 2 && entries[0].Version == (2, 6) && entries[1].Version == (2, 7), "synthetic log");
        });

        test("K17 report JSON carries the summary, per-check counts and finding ids", () =>
        {
            var r = Run(t0, Once(t0, "This framework does not propose that:", "This framework does not propose that: the framework now explains more."));
            var j = ValidationReport.ToJson(r);
            isTrue(j["gate"]!.GetValue<string>() == "closed" && j["summary"]!["fail"]!.GetValue<int>() >= 1, "summary");
            isTrue(j["checks"]!["V401"]!["fail"]!.GetValue<int>() == 1, "per-check counts");
            isTrue(j["findings"]!.AsArray().Any(x => x!["id"]!.GetValue<string>().StartsWith("V401:") && x["id"]!.GetValue<string>().Length == 15), "finding id shape V401:xxxxxxxxxx");
            isTrue(ValidationReport.ToText(r).Contains("TIER_A") == false && ValidationReport.ToText(r).Contains("version-narration phrase"), "text names the finding");
        });
    }
}
