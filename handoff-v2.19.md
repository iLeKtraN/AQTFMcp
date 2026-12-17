# QTF handoff note (written Sat 31 Oct 2026, after v2.19)

## State
- Current framework: **v2.19** (`A Quantum-Theological Framework v2.19.md`). v2.18, v2.17, v2.16 and v2.07 sit alongside it in Docs.
- Changelog ends with the v2.19 entry. V003 passed at promote.
- **No stage is open.** s-0013 is archived in `.aqtf\archive\s-0013`; changelog backup in `.aqtf\backups\s-0013`.
- Vault / `AQTF_ROOT`: `D:\Projects\Programming\AQTFMcp\Docs`. Tooling: `D:\Projects\Programming\AQTFMcp\AQTF.Validate\`.
- Handoff notes live in the project root, `D:\Projects\Programming\AQTFMcp` (earlier: handoff-v2.16/v2.17/v2.18.md).
- Guidelines: **v5** governs. Spec: **Draft 5**.

## What v2.19 did
Sources reviewed (in `.sources`): `Theinformationtheoryofaging.pdf` (Lu, Tian & Sinclair 2023 — already cited in §8.8 since v1.48), `bmb-59-1-27.pdf` (Lee, Cho, Kim & Yang 2026, BMB Reports 59(1):27-39 — new), `quantum error correction in nLab.pdf` (nLab page; the PDF's text layer is garbled, read by OCR — referenced but never assessed at v1.48).
- §8.8: ITOA "backup copy" now stated as the paper's hypothesis (with its biological "observer"); new sentence separates that molecular store from the framework's identity model (§10.6-§10.7, relation not record).
- §10.6: no-cloning bullets gain "Redundant encoding is not duplication…"; label "Update (2025)" → "Island formula and approximate error correction".
- §18.2: label "Update (2025)" → "Measurement and temporal reference frames".
- §18.4 Posit 4: "at cosmological scale" → a feature of a model of quantum gravity in anti-de Sitter geometry (§10.6).
- Not adopted (recorded in changelog): Lee et al. 2026 (its causal claim rests on the disputed Yang 2023 experiment, same group, challenge not discussed; brain detail unused); nLab page (wiki, not cited; confirms the v1.48 decline). ER-100 interim Phase 1 data (company release, 27 Oct 2026, n=3 open-label) not added; **revisit condition now: peer-reviewed human efficacy data from a controlled study.**
- Colin decided not to add "Update (2025)" to the Guidelines' retired-phrase list (would invite tracking endless phrasings; the version-narration rule covers it in principle).

## Baseline at v2.19 (all inherited, none gating)
- V401: 13, V402: 3, V403: 22 (info). Everything else 0.
- Retired phrases, passed as `absent` on every stage: "non-local field", "quantum coherence with God", "entangled with God's presence".

## Pending
- **Condensed Companion Guidelines v1.2** reference Guidelines v3 and need their own update pass.
- Empty folder `Docs\.sources\.render-tmp` was created by mistake on 31 Oct; remove it by hand (Claude cannot delete without permission).

## Deferred on purpose
- **Condensed v0.3** not updated to the v2.17 entanglement definitions; Colin chose to wait.
- Summary, Unified Mechanism, Guidelines: no update for v2.19 (no change of position).

## Tooling
- Republish: quit the Claude desktop app, then `dotnet publish src/Aqtf.Mcp.Host -c Release -o publish`.
- Tests: `dotnet run --project tests/Aqtf.Validate.Tests` — 84 fixture tests (frozen v2.07) plus live L1-L4 on Docs.

## Open issues
- `list_documents` does not list the Summary or Unified Mechanism files; they are not in Docs. The Index Audit file is in Docs but not a recognised kind.

## Workflow reminders
- Claude proposes or assesses; Colin approves; then implement.
- Order: `stage_status`, `stage_edit` (dry run first), validate with declared headings and the retired phrases as `absent`, `bump_version`, `draft_consistency_check`, `append_changelog` (narrative and notes approved first; dry-run it), `promote` dry run, real promote with token after approval.
- The conversation must run linked to Colin's computer; otherwise the aqtf tools are absent.
