# QTF handoff note (written Wed 28 Oct 2026, after v2.17)

## State
- Current framework: **v2.17** (`A Quantum-Theological Framework v2.17.md`). v2.16 and v2.07 sit alongside it in Docs; v2.08 to v2.15 and spec Drafts 2-3 were cleared from Docs on 28 Oct (stage bases remain in `.aqtf\archive`; s-0002's base is v2.07, hash b5c3d6a9…).
- Changelog ends with the v2.17 entry. V003 passed at promote.
- **No stage is open.** s-0011 is archived in `.aqtf\archive\s-0011`; changelog backup in `.aqtf\backups\s-0011`.
- Vault / `AQTF_ROOT`: `D:\Projects\Programming\AQTFMcp\Docs`. Tooling: `D:\Projects\Programming\AQTFMcp\AQTF.Validate\`.
- Handoff notes live in the project root, `D:\Projects\Programming\AQTFMcp`.
- The AQTF.Validate rebuild from the v2.16 note is done: the running server returns the new V403 message.

## What v2.17 did
Clarified entanglement terminology so the two named entanglements are not read as particle-level quantum entanglement.
- §1.3 Entanglement entry: three senses. (1) Unqualified = the physical correlation. (2) Material entanglement = a real physical relation (pattern's dependence on the living body), not a lasting bond between particular particles; body's matter carries no part of the person after death. (3) Transcendent entanglement = sustaining relation to God, analogical by necessity (God is not a quantum system; a physical correlation would make Him part of creation). Three carried-over features named: non-separability, no spatial signal, preservation (§10.6). §17.7 between-persons use is the same analogical sense.
- §2.2 qualifiers on both entanglements; "bond"/"bonding" → "relation"/"relating" in §2.2.2, §4.4, §6.6.
- Literal-sounding wording revised: §4.2 ("coherence of alignment with God"), §12.2 step 2, §19.8.
- §18.15 overclaim withdrawn: "science identifies non-local field" row replaced ("What sustains consciousness beyond the body | Cannot address…").
- Retired phrases confirmed absent; usable as V214 `absent` terms: "non-local field", "quantum coherence with God", "entangled with God's presence".
- Rationale: §1.1 already files entanglement-with-God in the explanatory-analogy register; no doctrine rested on a literal reading. Origin: Colin's question about particle reuse after death (chain-consumption problem); answer is that identity is held in God's keeping, not in matter.

## Baseline at v2.17 (all inherited, none gating)
- V401: 13, V402: 3, V403: 22 (info). Everything else 0.

## Guidelines v5 (29 Oct)
- `AQTF - Guidelines v5.md` saved beside v4 (v4 untouched); the `guidelines` alias resolves to v5.
- Changes: stale version references removed (opening and closing paragraphs; v1.84 marker history reduced to a CHANGELOG pointer); "attached" framing replaced; new section "Working through the aqtf tools" (read tools, staged workflow and approval points, validate as backstop); each mechanical rule tagged with its check ID ([V104], [V403], [V402], [V105], [V601], [V401], [V501, V502, V503], [V505], [V504], [V102], [V201–V205], [V301, V302], [V211, V212, V103], [V201–V205, V210]); register guardrail (§1.1 registers, §1.3 entanglement senses); changelog-content rule (only what changed, no closing or forward-looking notes); companion-document update rule.
- No mechanical rule changed, so no code change was needed. CHANGELOG version pointers kept.
- **Pending:** the Condensed Companion Guidelines v1.2 still reference Guidelines v3 and need their own update pass.
- Validate-process rules folded into v5: only Colin acknowledges warnings; declare heading changes on every stage (V101); retired phrases passed as `absent` on every stage (V214); new info findings reviewed before promotion; inherited counts reported at each promote; no vault file changes while a stage is open; sweep every use before redefining a term; non-staged documents saved as new versioned files after approval.
- Engine-change discipline added to `AQTF.Validate\README.md` ("Changing the engine or the server") and to **Spec Draft 5** (`Docs\AQTF_-_validate_Specification_Draft5.md`, beside Draft 4), new §16: get_section structured text, frozen fixture, live smoke tests L1-L4, change sequence, v2.17 baseline and retired phrases.

## Deferred on purpose
- **Condensed v0.3** (16 "entangl…" uses) not updated to the clarified definitions; Colin chose to wait.
- Summary, Unified Mechanism, Guidelines: no update (no reasoning change).

## Tool fix: get_section (28 Oct)
- Cause: `get_section` put the section text only in the text content block; its structured content held just the location. The Claude app shows structured content when present, so the text never arrived.
- Fix (in source, `src\Aqtf.Mcp\Tools\GetSectionTool.cs`): structured content now also carries `"text"` (the returned lines). Test R2 in `ReadingTests.cs` asserts it. 84/84 tests pass (built offline in the cloud against the publish DLLs, fixture = s-0002 base); R2 fails without the fix.
- Republished 28 Oct; confirmed live (get_section returns `text`, paging works). To republish in future: quit the Claude desktop app first (the publish DLLs are locked while the server runs), then `dotnet publish src/Aqtf.Mcp.Host -c Release -o publish`.
- Test fixture: frozen v2.07 copy at `AQTF.Validate\tests\Aqtf.Validate.Tests\Fixtures\v207.md` (SHA-256 b5c3d6a9…), copied to the build output; `dotnet run --project tests/Aqtf.Validate.Tests` needs no argument. 84/84 pass. Do not replace it with a later framework version (expectations are calibrated to v2.07); add newer fixtures alongside when the format changes.
- Live smoke tests L1-L4 (`LiveTests.cs`): read-only checks on the real vault (AQTF_ROOT, else the `Docs` folder above the test binary): one current framework and it is the highest; self-validate clean; every section reads back with text; newest changelog entry = current version. Skipped with a message when no vault is found. 88/88 pass against the current Docs.

## Open issues
- `list_documents` does not list the Summary or Unified Mechanism files; they are not in Docs. The Index Audit file is in Docs but not a recognised kind.

## Workflow reminders
- Claude proposes or assesses; Colin approves; then implement.
- Order: `stage_status`, `stage_edit` (dry run first), `bump_version`, `draft_consistency_check`, `append_changelog` (narrative and notes approved first; dry-run it), `promote` dry run, real promote with token after approval.
- The conversation must run linked to Colin's computer; otherwise the aqtf tools are absent.
