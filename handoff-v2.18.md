# QTF handoff note (written Fri 30 Oct 2026, after v2.18)

## State
- Current framework: **v2.18** (`A Quantum-Theological Framework v2.18.md`). v2.17, v2.16 and v2.07 sit alongside it in Docs.
- Changelog ends with the v2.18 entry. V003 passed at promote.
- **No stage is open.** s-0012 is archived in `.aqtf\archive\s-0012`; changelog backup in `.aqtf\backups\s-0012`.
- Vault / `AQTF_ROOT`: `D:\Projects\Programming\AQTFMcp\Docs`. Tooling: `D:\Projects\Programming\AQTFMcp\AQTF.Validate\`.
- Handoff notes live in the project root, `D:\Projects\Programming\AQTFMcp` (earlier notes: handoff-v2.16.md, handoff-v2.17.md).
- Guidelines: **v5** (`AQTF - Guidelines v5.md`) governs; it opens with the I/you/we definition (I = Colin, you = Claude). Spec: **Draft 5** (§16 covers tooling and tests after v2.16).

## What v2.18 did
Source reviewed: `.sources\Genesis Longevity Enoch and the Pre-Flood Crisis.md` (exploratory study, 22 Oct), assessed against §5.2.1, §7 and §8.
- §8.5: "Moses' era: 70-80 years" became "By Moses' time: an ordinary span of 70-80 years (Psalm 90:10), with named individuals still exceeding it (Deuteronomy 34:7; Numbers 33:39)".
- §8.5: "Pattern: Exponential decay…" became a steep, not strictly monotonic decline in a selected ancestral line; the decay model is attributed to the curve fit cited in §8.6 (Sanford et al. 2014b, not named in §8.5); the ~70-80 settling point is the framework's reading of Psalm 90:10.
- §7.9: conventional dating range corrected to roughly 40,000 to 430,000 years (covers Sima de los Huesos, §7.5.2).
- §21.1 Flood entry and §21.4 §8 listing gained Deuteronomy 34:7 and Numbers 33:39.
- Declined and recorded in the changelog: the lifespan reading of Genesis 6:3 (v2.04 stalemate stands); the Nephilim-in-Enoch's-lifetime chain (contingent: revisit only on a canonical text placing Genesis 6:1-4 within Enoch's lifetime); Josephus-derived ages of Joshua and Elishama; the social rationale for shorter lifespans.
- §5.2.1: no change (the study's staged moral decline parallels, but does not bear on, the ground-curse account).

## Baseline at v2.18 (all inherited, none gating)
- V401: 13, V402: 3, V403: 22 (info). Everything else 0.
- Retired phrases, passed as `absent` on every stage: "non-local field", "quantum coherence with God", "entangled with God's presence".

## Pending
- **Condensed Companion Guidelines v1.2** reference Guidelines v3 and need their own update pass.

## Deferred on purpose
- **Condensed v0.3** not updated to the v2.17 entanglement definitions; Colin chose to wait.
- Summary, Unified Mechanism, Guidelines: no update for v2.18 (no change of position).

## Tooling
- Server republished 28 Oct with the get_section fix; confirmed live. Republish: quit the Claude desktop app, then `dotnet publish src/Aqtf.Mcp.Host -c Release -o publish`.
- Tests: `dotnet run --project tests/Aqtf.Validate.Tests` — 84 fixture tests against the frozen v2.07 (`tests\Aqtf.Validate.Tests\Fixtures\v207.md`) plus live smoke tests L1-L4 on Docs; 88/88 at last run.
- Engine-change discipline: AQTF.Validate README ("Changing the engine or the server") and Spec Draft 5 §16.4.

## Open issues
- `list_documents` does not list the Summary or Unified Mechanism files; they are not in Docs. The Index Audit file is in Docs but not a recognised kind.

## Workflow reminders
- Claude proposes or assesses; Colin approves; then implement.
- Order: `stage_status`, `stage_edit` (dry run first), validate with declared headings and the retired phrases as `absent`, `bump_version`, `draft_consistency_check`, `append_changelog` (narrative and notes approved first; dry-run it), `promote` dry run, real promote with token after approval.
- The conversation must run linked to Colin's computer; otherwise the aqtf tools are absent.
