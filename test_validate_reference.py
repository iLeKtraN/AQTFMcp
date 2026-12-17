#!/usr/bin/env python3
"""
Fixtures for aqtf_validate_reference.py (spec Draft 1, section 9).
Pinned to the v2.07 framework: set AQTF_FRAMEWORK to its path (default ./v207.md).
Each fixture is a string transformation of the real document, so a failure here means the
engine disagrees with the document's actual structure, not with a toy example.
"""
import os, re, json, unicodedata, unittest
import aqtf_validate_reference as R

PATH = os.environ.get("AQTF_FRAMEWORK", "v207.md")
TEXT = open(PATH, encoding="utf-8").read()


def run(staged, base=TEXT):
    return R.diff(R.Analysis(base), R.Analysis(staged))


def new(D, rel):
    return D[rel]["new"]


def insert_in_section(text, section_num, sentence):
    """Append a paragraph at the end of a section's subtree (before the next heading)."""
    d = R.Doc(text)
    lo, hi = d.subtree(section_num)
    L = text.split("\n")
    L[hi - 1:hi - 1] = ["", sentence]
    return "\n".join(L)


class Fixtures(unittest.TestCase):
    def test_F11_self_baseline_is_clean(self):
        D = run(TEXT)
        self.assertEqual(sum(len(v["new"]) for v in D.values()), 0)
        self.assertEqual(sum(len(v["resolved"]) for v in D.values()), 0)

    def test_F12_deterministic(self):
        s = insert_in_section(TEXT, "8.10", "Psalm 119:105 is quoted here.")
        a = json.dumps(run(s), sort_keys=True, default=str)
        b = json.dumps(run(s), sort_keys=True, default=str)
        self.assertEqual(a, b)

    def test_F3_containment_counts_as_covered(self):
        # Genesis 11:3 lies inside the indexed range 11:1-9 (21.1 and the 21.4 section line)
        s = insert_in_section(TEXT, "8.10", "The builders spoke one language (Genesis 11:3).")
        D = run(s)
        self.assertEqual(len(new(D, "V201")), 0)
        self.assertEqual(len(new(D, "V202")), 0)

    def test_new_uncovered_reference_fails_both_indexes(self):
        s = insert_in_section(TEXT, "8.10", "Compare Psalm 119:105.")
        D = run(s)
        self.assertTrue(any("Psalm 119:105" in k for k in new(D, "V201")))
        self.assertTrue(any("Psalm 119:105" in k for k in new(D, "V202")))

    def test_F2_redundant_index_entry(self):
        # 11:1-4 beside 11:1-9 in the same 21.1 group
        d = R.Doc(TEXT)
        L = TEXT.split("\n")
        i = next(k for k, l in enumerate(L) if l.startswith("**Babel and the Dispersion of Nations**"))
        L[i] = L[i].rstrip() + "; 11:1-4"
        D = run("\n".join(L))
        self.assertTrue(any("Genesis 11:1-4" in k for k in new(D, "V204")))

    def test_F1_orphaned_bibliography_entry(self):
        base = R.Analysis(TEXT)
        victim = next(e for e in base.entries if e["keyed"] and len(e["l1"]) == 1
                      and not TEXT.split("\n")[e["l1"][0]].startswith("#"))
        L = TEXT.split("\n")
        L[victim["l1"][0]] = ""
        D = run("\n".join(L))
        key = f"V211|{victim['key']}"
        self.assertIn(key, new(D, "V211"))
        self.assertIn("Level 1 support removed", new(D, "V211")[key]["cause"])

    def test_index_entry_orphaned_by_body_removal_has_cause(self):
        # find a 21.1 entry whose only supporting body line is a single non-heading line, then blank that line
        base = R.Analysis(TEXT)
        L = TEXT.split("\n")
        victim = None
        for g, r in base.idx1:
            lines = {ln for br, occ in base.body.items() if R.overlaps(br, r) for ln, _ in occ}
            if len(lines) == 1 and not L[next(iter(lines))].startswith("#"):
                victim = (g, r, next(iter(lines)))
                break
        self.assertIsNotNone(victim, "no single-support 21.1 entry found; fixture needs a new victim")
        g, r, ln = victim
        L[ln] = ""
        D = run("\n".join(L))
        key = f"V203|21.1|{g}|{R.fmt(r)}"
        self.assertIn(key, new(D, "V203"))
        self.assertTrue(new(D, "V203")[key].get("cause"))

    def test_back_reference_to_section_that_does_not_cite(self):
        base = R.Analysis(TEXT)
        d = base.d
        # a keyed entry with Level 1 support, and a top-level section whose subtree does not cite it
        for e in base.entries:
            if not (e["keyed"] and e["l1"]) or "Supports §" not in e["text"]:
                continue
            for _, n in d.top:
                lo, hi = d.subtree(n)
                if n not in ("21",) and not base._lines_support(e, lo, hi):
                    s = TEXT.split("\n")
                    tail = e["text"].rsplit("Supports §", 1)
                    s[e["line"]] = tail[0] + f"Supports §{n}."
                    D = run("\n".join(s))
                    self.assertTrue(any(k.startswith(f"V212|{e['label']}|uncited|§{n}") for k in new(D, "V212")))
                    return
        self.fail("no suitable entry/section pair found")

    def test_dangling_section_reference(self):
        s = insert_in_section(TEXT, "8.10", "See §99.9 for detail.")
        D = run(s)
        self.assertIn("V301|§99.9", new(D, "V301"))

    def test_F8_decomposed_name_is_still_found_by_sweep(self):
        nfd = unicodedata.normalize("NFD", TEXT)
        self.assertTrue(R.sweep(nfd, ["Sümer"], []))          # folded matching finds it
        self.assertFalse(R.sweep(TEXT, ["Zzyzx"], []))

    def test_parser_hazards(self):
        f = lambda s: [R.fmt(r) for r in R.body_refs(s)]
        self.assertEqual(f("(Ephesians 6:12, 2 Corinthians 11:14-15)"), ["Ephesians 6:12", "2 Corinthians 11:14-15"])
        self.assertEqual(f("(Jude 9; 1 Thessalonians 4:16)"), ["Jude 1:9", "1 Thessalonians 4:16"])
        self.assertEqual(f("John 10:30 and 17:20-26: One"), ["John 10:30", "John 17:20-26"])
        self.assertEqual(f("Numbers 13:30, 14:6-9"), ["Numbers 13:30", "Numbers 14:6-9"])
        self.assertEqual(f("Jude 14-15"), ["Jude 1:14-15"])
        self.assertEqual(f("Genesis 10 records"), ["Genesis 10"])
        r, bad = R.parse_index("Genesis 1:1-2:4; 2:7, 15-17; Jude 6, 9")
        self.assertEqual([R.fmt(x) for x in r], ["Genesis 1:1-2:4", "Genesis 2:7", "Genesis 2:15-17", "Jude 1:6", "Jude 1:9"])
        self.assertEqual(bad, [])


if __name__ == "__main__":
    unittest.main(verbosity=2)
