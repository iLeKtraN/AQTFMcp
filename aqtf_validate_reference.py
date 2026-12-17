#!/usr/bin/env python3
"""
AQTF validate - reference implementation of the delta engine (spec Draft 1, sections 4-5).

Implemented checks : V201 V202 V203 V204 V205 V211 V212 V214 V301
Not implemented    : V001-V003, V101-V105, V210, V213, V302, V401-V403, V501-V505, V601
                     (every one of those is independent of the differencing engine)
Purpose            : test oracle for the C# port. Not a replacement for it.

Usage:  python aqtf_validate_reference.py BASELINE.md TARGET.md [--scope delta|full]
                 [--absent TERM]... [--present TERM]... [--json] [--show N]
Exit :  0 gate open, 2 at least one new failure.
"""
import re, sys, json, argparse, unicodedata
from bisect import bisect_right
from collections import defaultdict

# ----------------------------------------------------------------- scripture grammar
BOOKS = ["Genesis", "Exodus", "Leviticus", "Numbers", "Deuteronomy", "Joshua", "Judges", "Ruth",
         "1 Samuel", "2 Samuel", "1 Kings", "2 Kings", "1 Chronicles", "2 Chronicles", "Ezra",
         "Nehemiah", "Esther", "Job", "Psalm", "Proverbs", "Ecclesiastes", "Song of Solomon",
         "Isaiah", "Jeremiah", "Lamentations", "Ezekiel", "Daniel", "Hosea", "Joel", "Amos",
         "Obadiah", "Jonah", "Micah", "Nahum", "Habakkuk", "Zephaniah", "Haggai", "Zechariah",
         "Malachi", "Matthew", "Mark", "Luke", "John", "Acts", "Romans", "1 Corinthians",
         "2 Corinthians", "Galatians", "Ephesians", "Philippians", "Colossians", "1 Thessalonians",
         "2 Thessalonians", "1 Timothy", "2 Timothy", "Titus", "Philemon", "Hebrews", "James",
         "1 Peter", "2 Peter", "1 John", "2 John", "3 John", "Jude", "Revelation"]
CANON = {b: i for i, b in enumerate(BOOKS)}
CANON["Psalms"] = CANON["Psalm"]
CANON["Song of Songs"] = CANON["Song of Solomon"]
SINGLE = {"Obadiah", "Philemon", "2 John", "3 John", "Jude"}          # bare number = verse
BK = "|".join(sorted((re.escape(b) for b in CANON), key=len, reverse=True))

REF_RE = re.compile(
    r"(?<![\w§])(" + BK + r")\s+(\d+)"
    r"(?:(?::(\d+)(?:\s*[-–]\s*(?:(\d+):)?(\d+))?)|(?:\s*[-–]\s*(\d+)))?(?!\w)")
NUMBERED_TAIL = r"(?!\s+(?:Samuel|Kings|Chronicles|Corinthians|Thessalonians|Timothy|Peter|John)\b)"
CONT_RE = re.compile(
    r"\s*(?:,|;|\band\b)\s*(?:"
    r"(\d{1,3}):(\d{1,3})(?:\s*[-–]\s*(?:(\d{1,3}):)?(\d{1,3}))?(?!\w)"
    r"|(\d{1,3})(?:\s*[-–]\s*(\d{1,3}))?(?![\d:\w])" + NUMBERED_TAIL + r"(?!\s+(?!and\b|or\b)[a-z]))")


def verse(book, c, v1, v2=None, c2=None):
    return (CANON[book], (c, v1), (c2 or c, v2 if v2 else v1))


def chapters(book, c1, c2=None):
    return (CANON[book], (c1, 0), (c2 or c1, 999))


def is_chapter_only(r):
    return r[1][1] == 0 and r[2][1] == 999


def fmt(r):
    b, (c1, v1), (c2, v2) = r
    n = BOOKS[b]
    if is_chapter_only(r):
        return f"{n} {c1}" if c1 == c2 else f"{n} {c1}-{c2}"
    if (c1, v1) == (c2, v2):
        return f"{n} {c1}:{v1}"
    return f"{n} {c1}:{v1}-{v2}" if c1 == c2 else f"{n} {c1}:{v1}-{c2}:{v2}"


def contains(a, b):      # a inside b
    return a[0] == b[0] and a[1] >= b[1] and a[2] <= b[2]


def overlaps(a, b):
    return a[0] == b[0] and a[1] <= b[2] and b[1] <= a[2]


def covered(ref, index_refs):
    test = overlaps if is_chapter_only(ref) else contains
    return any(test(ref, i) for i in index_refs)


def body_refs(line):
    """All scripture references in one prose line (with continuation clusters)."""
    out = []
    for m in REF_RE.finditer(line):
        book, c, v, c2, v2, cr = m.groups()
        c = int(c)
        if v is not None:
            chap = c
            out.append(verse(book, c, int(v), int(v2) if v2 else None, int(c2) if c2 else None))
        elif book in SINGLE:
            chap = 1
            out.append(verse(book, 1, c, int(cr) if cr else None))
        else:
            chap = None
            out.append(chapters(book, c, int(cr) if cr else None))
            continue                                   # no continuation after a chapter-only ref
        pos = m.end()
        while True:
            k = CONT_RE.match(line, pos)
            if not k:
                break
            cc, vv, cc2, vv2, bare, bare2 = k.groups()
            if cc:
                chap = int(cc)
                out.append(verse(book, chap, int(vv), int(vv2) if vv2 else None, int(cc2) if cc2 else None))
            else:
                out.append(verse(book, chap, int(bare), int(bare2) if bare2 else None))
            pos = k.end()
    return out


def parse_index(s):
    """Parse the reference list of a 21.1 group or a 21.4 line. Returns (refs, unparsed_tokens)."""
    s = re.sub(r"\([^)]*\)", "", s)
    refs, bad, book, chap = [], [], None, None
    for item in s.split(";"):
        item = item.strip().rstrip(".").strip()
        if not item:
            continue
        m = re.match(r"^(" + BK + r")\s+(.*)$", item)
        if m:
            book, rest = m.group(1), m.group(2)
            chap = 1 if book in SINGLE else None
        else:
            rest = item
        if book is None:
            bad.append(item)
            continue
        first = True
        for part in rest.split(","):
            part = part.strip()
            mcv = re.match(r"^(\d+):(\d+)(?:\s*[-–]\s*(?:(\d+):)?(\d+))?$", part)
            mn = re.match(r"^(\d+)(?:\s*[-–]\s*(\d+))?$", part)
            if mcv:
                chap = int(mcv.group(1))
                refs.append(verse(book, chap, int(mcv.group(2)),
                                  int(mcv.group(4)) if mcv.group(4) else None,
                                  int(mcv.group(3)) if mcv.group(3) else None))
            elif mn and chap is not None:
                refs.append(verse(book, chap, int(mn.group(1)), int(mn.group(2)) if mn.group(2) else None))
            elif mn and first and m:
                refs.append(chapters(book, int(mn.group(1)), int(mn.group(2)) if mn.group(2) else None))
            else:
                bad.append(part)
            first = False
    return refs, bad


# ----------------------------------------------------------------- text helpers
def fold(s):
    return "".join(c for c in unicodedata.normalize("NFKD", s) if not unicodedata.combining(c)).casefold()


PARTICLES = {"von", "van", "de", "der", "den", "la", "le", "du", "di", "da", "del", "of"}
HEAD_RE = re.compile(r"^(#{2,4})\s+(.*?)\s*$")
NUM_RE = re.compile(r"^(\d+(?:\.\d+)*)\.?\s+(.*)$")


class Doc:
    def __init__(self, text):
        self.L = text.split("\n")
        self.H = []                                    # (line, level, num|None, title)
        for i, l in enumerate(self.L):
            m = HEAD_RE.match(l)
            if m:
                n = NUM_RE.match(m.group(2))
                self.H.append((i, len(m.group(1)), n.group(1) if n else None, m.group(2)))
        self.pos = {h[2]: (h[0], h[1]) for h in self.H if h[2]}
        self.b0, self.b1 = self.pos["1"][0], self.pos["21"][0]
        self.top = [(h[0], h[2]) for h in self.H if h[1] == 2 and h[2]]

    def subtree(self, num):
        i, lv = self.pos[num]
        for j, lv2, _, _ in self.H:
            if j > i and lv2 <= lv:
                return i, j
        return i, len(self.L)

    def top_of(self, line):
        k = bisect_right([t[0] for t in self.top], line) - 1
        return self.top[k][1] if k >= 0 else None


# ----------------------------------------------------------------- analysis
class Analysis:
    def __init__(self, text):
        d = self.d = Doc(text)
        L = d.L
        # body references: ref -> [(line, top section)]
        self.body = defaultdict(list)
        for i in range(d.b0, d.b1):
            for r in body_refs(L[i]):
                self.body[r].append((i, d.top_of(i)))
        # 21.1
        self.idx1, self.unparsed = [], []
        a, b = d.subtree("21.1")
        for i in range(a + 1, b):
            m = re.match(r"^\*\*(.+?)\*\*:\s*(.*)$", L[i])
            if m:
                refs, bad = parse_index(m.group(2))
                self.idx1 += [(m.group(1), r) for r in refs]
                self.unparsed += [("21.1/" + m.group(1), t) for t in bad]
        # 21.4
        self.idx4 = {}
        a, b = d.subtree("21.4")
        for i in range(a + 1, b):
            m = re.match(r"^\*\*§(\d+)\.\s.*?\*\*\s—\s*Scripture:\s*(.*?)(?:\s\|\sSources:\s*(.*))?$", L[i])
            if m:
                refs, bad = parse_index(m.group(2))
                self.idx4[m.group(1)] = refs
                self.unparsed += [("21.4/§" + m.group(1), t) for t in bad]
        # 21.2
        self.entries = []
        a, b = d.subtree("21.2")
        fl = {i: fold(L[i]) for i in range(d.b0, d.b1)}
        for i in range(a + 1, b):
            l = L[i]
            if not l.startswith("- "):
                continue
            e = dict(line=i, text=l, keyed=False)
            body = l[2:]
            m = re.match(r"^([^,(*]+?)\s*(?:,|\()", body) if not body.startswith("*") else None
            ym = re.search(r"\b(1[5-9]\d\d|20\d\d)([a-z])?\b", body[:300])
            if m and ym:
                sn = m.group(1).strip()
                toks = [t for t in re.findall(r"[^\W\d_]+", fold(sn)) if len(t) >= 3 and t not in PARTICLES]
                if toks:
                    e.update(keyed=True, surname=sn, year=ym.group(1), key=f"{fold(sn)}|{ym.group(1)}{ym.group(2) or ''}",
                             toks=toks)
            e["label"] = e.get("key") or fold(body)[:40]
            self.entries.append(e)
        for e in self.entries:
            if e["keyed"]:
                alt = "|".join(re.escape(t) for t in e["toks"])
                rx = re.compile(rf"\b(?:{alt})\b[^\n]{{0,160}}?\b{e['year']}[a-z]?\b")
                e["l1"] = [i for i in fl if rx.search(fl[i])]
                rx2 = re.compile(rf"\b(?:{alt})\b")
                e["l2"] = any(rx2.search(fl[i]) for i in fl)
        self.v = self._violations()

    def _lines_support(self, e, lo, hi):
        alt = "|".join(re.escape(t) for t in e["toks"])
        rx = re.compile(rf"\b(?:{alt})\b[^\n]{{0,160}}?\b{e['year']}[a-z]?\b")
        return any(rx.search(fold(self.d.L[i])) for i in range(lo, hi))

    def _violations(self):
        d, V = self.d, defaultdict(dict)
        idx1 = [r for _, r in self.idx1]
        bodyset = set(self.body)
        # V201 body -> 21.1
        for r, occ in self.body.items():
            if not covered(r, idx1):
                V["V201"][f"V201|{fmt(r)}"] = dict(msg=f"{fmt(r)} is cited in the body but not covered by §21.1",
                                                    line=occ[0][0] + 1, section=occ[0][1])
        # V202 body -> 21.4 (roster sections only)
        for r, occ in self.body.items():
            for sec in {s for _, s in occ}:
                if sec in self.idx4 and not covered(r, self.idx4[sec]):
                    ln = next(l for l, s in occ if s == sec)
                    V["V202"][f"V202|§{sec}|{fmt(r)}"] = dict(
                        msg=f"{fmt(r)} is cited in §{sec} but not covered by §21.4's §{sec} line", line=ln + 1, section=sec)
        # V203 index -> body (overlap)
        for g, r in self.idx1:
            if not any(overlaps(r, b) for b in bodyset):
                V["V203"][f"V203|21.1|{g}|{fmt(r)}"] = dict(msg=f"§21.1 '{g}' lists {fmt(r)} with no overlapping body citation",
                                                              ref=r, where="21.1")
        for n, refs in self.idx4.items():
            if n not in d.pos:
                continue
            lo, hi = d.subtree(n)
            sec_refs = {r for r, occ in self.body.items() if any(lo <= l < hi for l, _ in occ)}
            for r in refs:
                if not any(overlaps(r, b) for b in sec_refs):
                    V["V203"][f"V203|21.4|§{n}|{fmt(r)}"] = dict(
                        msg=f"§21.4 §{n} lists {fmt(r)} with no overlapping citation in §{n}", ref=r, where=f"21.4/§{n}", sec=n)
        # V204 redundancy inside one group / one line
        groups = defaultdict(list)
        for g, r in self.idx1:
            groups[("21.1", g)].append(r)
        for n, refs in self.idx4.items():
            groups[("21.4", "§" + n)] = list(refs)
        for (where, g), refs in groups.items():
            seen = set()
            for a in refs:
                if a in seen:
                    V["V204"][f"V204|{where}|{g}|{fmt(a)}|dup"] = dict(msg=f"{where} {g}: {fmt(a)} listed twice")
                seen.add(a)
            for a in set(refs):
                if any(b != a and contains(a, b) for b in set(refs)):
                    V["V204"][f"V204|{where}|{g}|{fmt(a)}"] = dict(
                        msg=f"{where} {g}: {fmt(a)} is contained by another entry in the same list")
        # V205 unparsed index tokens
        for where, t in self.unparsed:
            V["V205"][f"V205|{where}|{t}"] = dict(msg=f"unparsed token in {where}: {t!r}")
        # V211 / V212 bibliography
        for e in self.entries:
            if e["keyed"] and not e["l1"]:
                V["V211"][f"V211|{e['key']}"] = dict(
                    msg=f"§21.2 entry {e['surname']} ({e['year']}) has no Level 1 body support", line=e["line"] + 1,
                    level2=e["l2"])
            m = list(re.finditer(r"(Supports|Relevant to)\s+§", e["text"]))
            if not m:
                V["V212"][f"V212|{e['label']}|missing"] = dict(msg=f"§21.2 entry {e['label']} has no Supports/Relevant-to back-reference",
                                                               line=e["line"] + 1)
                continue
            for n in re.findall(r"§(\d+(?:\.\d+)*)", e["text"][m[-1].start():]):
                if n not in d.pos:
                    V["V212"][f"V212|{e['label']}|nosuch|§{n}"] = dict(msg=f"{e['label']}: back-reference §{n} does not exist", line=e["line"] + 1)
                elif e["keyed"] and not self._lines_support(e, *d.subtree(n)):
                    V["V212"][f"V212|{e['label']}|uncited|§{n}"] = dict(
                        msg=f"{e['label']}: §{n} does not cite this source", line=e["line"] + 1)
        # V301 section references
        bad = defaultdict(list)
        for i in range(d.b0, d.b1):
            line = d.L[i]
            for m in re.finditer(r"§(\d+(?:\.\d+)*)(?:\s*[-–]\s*§?(\d+))?", line):
                ends = [m.group(1)] + ([m.group(2)] if m.group(2) else [])
                for t in ends:
                    if t not in d.pos:
                        bad[t].append(i + 1)
        for t, lines in bad.items():
            V["V301"][f"V301|§{t}"] = dict(msg=f"§{t} is referenced but no such heading exists", line=lines[0])
        return V


# ----------------------------------------------------------------- differencing
def diff(base, staged, scope="delta"):
    out = {}
    for rel in sorted(set(base.v) | set(staged.v) | {"V201", "V202", "V203", "V204", "V205", "V211", "V212", "V301"}):
        b, s = base.v.get(rel, {}), staged.v.get(rel, {})
        new = {k: s[k] for k in s if k not in b}
        resolved = {k: b[k] for k in b if k not in s}
        inherited = {k: s[k] for k in s if k in b}
        for k, info in new.items():                       # cause attribution
            info["cause"] = cause(rel, k, info, base, staged)
        out[rel] = dict(new=new, resolved=resolved, inherited=inherited)
    return out


def cause(rel, key, info, base, staged):
    if rel == "V203":
        gone = [fmt(r) for r in base.body if overlaps(r, info["ref"]) and r not in staged.body]
        return ("body citation(s) removed in this edit: " + ", ".join(sorted(gone))) if gone else None
    if rel == "V211":
        e = next((x for x in base.entries if x["keyed"] and x["key"] == key.split("|", 1)[1]), None)
        if e and e["l1"]:
            return f"Level 1 support removed in this edit (baseline lines {[i + 1 for i in e['l1'][:3]]})"
        return "entry has no body support"
    return None


def sweep(text, absent, present):
    L = text.split("\n")
    res = []
    fl = [fold(l) for l in L]
    for t in absent:
        hits = [i + 1 for i, l in enumerate(fl) if fold(t) in l]
        if hits:
            res.append(("fail", f"term {t!r} still present at lines {hits[:8]}{'…' if len(hits) > 8 else ''}"))
    for t in present:
        if not any(fold(t) in l for l in fl):
            res.append(("fail", f"required term {t!r} not found"))
    return res


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("baseline"); ap.add_argument("target")
    ap.add_argument("--scope", default="delta", choices=["delta", "full"])
    ap.add_argument("--absent", action="append", default=[]); ap.add_argument("--present", action="append", default=[])
    ap.add_argument("--json", action="store_true"); ap.add_argument("--show", type=int, default=10)
    a = ap.parse_args(argv)
    bt = open(a.baseline, encoding="utf-8").read()
    st = open(a.target, encoding="utf-8").read()
    base, staged = Analysis(bt), Analysis(st)
    D = diff(base, staged, a.scope)
    S = sweep(st, a.absent, a.present)
    nfail = sum(len(v["new"]) for v in D.values()) + len(S)
    if a.json:
        print(json.dumps({"gate": "closed" if nfail else "open", "relations": {
            r: {k: len(v[k]) for k in v} for r, v in D.items()},
            "new": {r: [dict(key=k, **{x: y for x, y in i.items() if x in ("msg", "line", "cause")}) for k, i in v["new"].items()]
                    for r, v in D.items() if v["new"]},
            "sweep": S}, ensure_ascii=False, indent=1, default=str))
    else:
        print(f"validate  {a.target} vs {a.baseline}  scope={a.scope}")
        print(f"GATE {'CLOSED' if nfail else 'OPEN'}   new failures: {nfail}")
        print(f"{'check':6} {'new':>5} {'resolved':>9} {'inherited':>10}")
        for r, v in D.items():
            print(f"{r:6} {len(v['new']):>5} {len(v['resolved']):>9} {len(v['inherited']):>10}")
        for r, v in D.items():
            for k, i in list(v["new"].items())[:a.show]:
                print(f"  FAIL {r}  {i['msg']}" + (f"  [line {i['line']}]" if i.get("line") else ""))
                if i.get("cause"):
                    print(f"        cause: {i['cause']}")
        for sev, m in S:
            print(f"  FAIL V214  {m}")
        if a.scope == "full":
            for r, v in D.items():
                for k, i in list(v["inherited"].items())[:a.show]:
                    print(f"  warn {r}  {i['msg']}")
    return 2 if nfail else 0


if __name__ == "__main__":
    sys.exit(main())
