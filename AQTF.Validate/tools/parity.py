#!/usr/bin/env python3
"""
Differential test: the C# port must agree with the Python oracle on mutated copies of a real document.

  python tools/parity.py FRAMEWORK.md --py-dir DIR_WITH_aqtf_validate_reference.py --cli path/to/aqtf-validate.dll [--n 60] [--seed 1]

For each mutation both implementations run the full delta pipeline (baseline = the unmutated document,
target = the mutated one) and the JSON reports are compared exactly: counts per relation, and for every
new failure its key, message, line and cause. A violation-set dump of the mutated document is compared too.
"""
import argparse, json, random, subprocess, sys, tempfile, os, re

ap = argparse.ArgumentParser()
ap.add_argument("framework"); ap.add_argument("--py-dir", default="."); ap.add_argument("--cli", required=True)
ap.add_argument("--n", type=int, default=60); ap.add_argument("--seed", type=int, default=1)
a = ap.parse_args()

sys.path.insert(0, a.py_dir)
import aqtf_validate_reference as R

text = open(a.framework, encoding="utf-8").read()
L = text.split("\n")
d = R.Doc(text)
rnd = random.Random(a.seed)

BOOKSAMPLE = ["Genesis 6:4", "Psalm 119:105", "John 3:16", "Jude 9", "Romans 8:28-30", "Isaiah 14:12-15", "Revelation 20:4, 6",
              "Daniel 7", "Genesis 11:3", "1 Corinthians 15:51-52", "Matthew 24:36; 25:13", "Obadiah 3", "Genesis 5:5", "Exodus 20:11"]


def body_line():
    return rnd.randrange(d.b0 + 1, d.b1)


def idx_lines(sec):
    lo, hi = d.subtree(sec)
    return [i for i in range(lo + 1, hi) if L[i].strip()]


def mutate(k):
    M = list(L)
    kind = rnd.choice(["del_body", "del_body", "add_ref", "add_ref", "add_idx_dup", "del_idx_token", "del_bib", "bad_backref",
                       "add_section_ref", "del_heading", "add_nested_idx", "blank_range"])
    desc = kind
    if kind == "del_body":
        for _ in range(rnd.randint(1, 4)):
            M[body_line()] = ""
    elif kind == "add_ref":
        i = body_line(); M[i] = M[i] + " " + rnd.choice(BOOKSAMPLE) + "."
    elif kind == "add_idx_dup":
        i = rnd.choice(idx_lines("21.1")); M[i] = M[i].rstrip() + "; " + rnd.choice(["1:1-3", "11:1-4", "3:16"])
    elif kind == "del_idx_token":
        i = rnd.choice(idx_lines("21.4")); parts = M[i].split(";")
        if len(parts) > 1: parts.pop(rnd.randrange(len(parts))); M[i] = ";".join(parts)
    elif kind == "del_bib":
        lo, hi = d.subtree("21.2"); c = [i for i in range(lo + 1, hi) if M[i].startswith("- ")]
        M[rnd.choice(c)] = ""
    elif kind == "bad_backref":
        lo, hi = d.subtree("21.2"); c = [i for i in range(lo + 1, hi) if "Supports §" in M[i]]
        i = rnd.choice(c); M[i] = M[i].rsplit("Supports §", 1)[0] + f"Supports §{rnd.choice(['3', '7.5', '99.9', '12'])}."
    elif kind == "add_section_ref":
        i = body_line(); M[i] = M[i] + f" See §{rnd.choice(['2.3', '88.1', '7.5.1', '40'])}-§{rnd.choice(['9', '99'])}."
    elif kind == "del_heading":
        c = [h[0] for h in d.H if h[1] >= 3 and h[0] < d.b1]; M[rnd.choice(c)] = ""
    elif kind == "add_nested_idx":
        i = rnd.choice(idx_lines("21.1")); M[i] = M[i].rstrip() + "; 1:1-31; 1:1-2:3"
    elif kind == "blank_range":
        s = body_line(); e = min(d.b1 - 1, s + rnd.randint(5, 40))
        for i in range(s, e): M[i] = ""
        desc += f"[{s}:{e}]"
    return "\n".join(M), desc


def run(cmd):
    p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8")
    return p.returncode, p.stdout, p.stderr


def norm_report(j):
    out = {"gate": j.get("engineGate", j["gate"]), "relations": j["relations"], "sweep": j["sweep"], "new": {}}
    for rel, items in j["new"].items():
        out["new"][rel] = sorted(({"key": x["key"], "msg": x["msg"], "line": x.get("line"), "cause": x.get("cause")} for x in items),
                                 key=lambda x: x["key"])
    return out


def py_dump(path):
    an = R.Analysis(open(path, encoding="utf-8").read())
    return {rel: {k: {"msg": v["msg"], "line": v.get("line")} for k, v in dd.items()} for rel, dd in an.v.items()}


tmp = tempfile.mkdtemp(); fails = 0
for k in range(a.n):
    mutated, desc = mutate(k)
    p = os.path.join(tmp, f"m{k}.md"); open(p, "w", encoding="utf-8", newline="").write(mutated)

    rc1, o1, e1 = run([sys.executable, os.path.join(a.py_dir, "aqtf_validate_reference.py"), a.framework, p, "--json",
                       "--absent", "Sümer", "--present", "Zzyzx"])
    rc2, o2, e2 = run(["dotnet", a.cli, a.framework, p, "--json", "--absent", "Sümer", "--present", "Zzyzx"])
    ok = rc1 == rc2
    if ok:
        ok = norm_report(json.loads(o1)) == norm_report(json.loads(o2))
    # dump comparison
    rc3, o3, e3 = run(["dotnet", a.cli, "dump", p])
    ok_dump = json.loads(o3) == json.loads(json.dumps(py_dump(p)))
    status = "ok" if ok and ok_dump else "MISMATCH"
    if status != "ok":
        fails += 1
        print(f"#{k:02d} {desc:28} {status}  rc py={rc1} cs={rc2} report_ok={ok} dump_ok={ok_dump}")
        if not ok:
            A, B = norm_report(json.loads(o1)), norm_report(json.loads(o2))
            for rel in sorted(set(A["new"]) | set(B["new"])):
                if A["new"].get(rel) != B["new"].get(rel):
                    print("   ", rel, "py:", [x["key"] for x in A["new"].get(rel, [])][:4], "cs:", [x["key"] for x in B["new"].get(rel, [])][:4])
            if A["relations"] != B["relations"]: print("    relations differ", A["relations"], B["relations"])
            if A["sweep"] != B["sweep"]: print("    sweep differs", A["sweep"], B["sweep"])
    else:
        newc = sum(v["new"] for v in json.loads(o2)["relations"].values())
        print(f"#{k:02d} {desc:28} ok   (gate {'closed' if rc2 else 'open'}, new failures {newc})")
print(f"\n{a.n - fails}/{a.n} mutations agree" )
sys.exit(1 if fails else 0)
