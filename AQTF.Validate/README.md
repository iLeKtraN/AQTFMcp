# AQTF.Validate — validate engine (C#) and the aqtf-mcp server shell

Port of `aqtf_validate_reference.py` (spec Draft 2, §5–§13). Implements V201–V205, V211, V212, V214, V301
and violation-set differencing with cause attribution. The Python file stays the test oracle.

Not yet implemented (all independent of the differencing engine): V001–V003, V101–V105, V210, V213, V302,
V401–V403, V501–V505, V601.

## Layout
```
src/Aqtf.Validate        library, no package dependencies (net10.0)
  Scripture.cs           reference grammar, body + index parsers, Contains/Overlaps/Covered
  Doc.cs                 headings, subtrees, top-level section lookup
  Analysis.cs            extraction (body refs, §21.1, §21.4, §21.2) and the violation set
  Differ.cs              new / resolved / inherited, cause attribution
  Comparison/            lists and tables of two versions (V303, compare_documents); scriptures, sources and §-references a revision dropped
  TermSweep.cs           V214 folded present/absent checks
  TextUtil.cs            fold, newline normalisation, Python-compatible repr
  OrderedMap.cs          insertion-ordered dictionary
  ValidationRunner.cs    Run(baseline, target) + text/JSON report, shared by the CLI and the MCP tool
src/Aqtf.Validate.Cli    aqtf-validate executable
src/Aqtf.Mcp             tools and vault (library; ModelContextProtocol.Core 2.3.0)
  Documents/DocumentStore.cs  the vault: document classification, "current", path confinement
  Documents/CompanionStore.cs the Studies folder, read-only: companion documents and their committed versions (git cat-file)
  Reading/               SectionIndex, LoadedDocument, TextSearch, ReferenceFinder
  Status/StatusService.cs     the STATUS document's "Last updated" line: drift check and byte-preserving update
  Tools/                 list_documents, validate, get_section, search, find_references, staging, status_check/status_header
  ToolInputException.cs  bad-argument error; derives from McpException so the model sees the message
src/Aqtf.Mcp.Host        aqtf-mcp executable (ModelContextProtocol 2.3.0 + Microsoft.Extensions.Hosting)
  ServerSetup.cs         AddAqtfMcpServer(): the one place tools are registered; tests use it too
  Program.cs             host builder, stdio transport, stderr logging
tests/Aqtf.Validate.Tests  fixture runner (plain console app, no packages)
tools/                   parity.py (differential fuzz against the Python oracle), dump_violations.py, smoke_stdio.py
```

## Use
```
dotnet build
dotnet run --project src/Aqtf.Validate.Cli -- BASELINE.md TARGET.md [--scope delta|full] [--absent TERM]... [--present TERM]... [--json] [--show N]
dotnet run --project src/Aqtf.Validate.Cli -- dump FILE.md
```
Exit code: 0 gate open, 2 at least one new failure, 1 usage or I/O error.

## Test
```
dotnet run --project tests/Aqtf.Validate.Tests
python tools/parity.py tests\Aqtf.Validate.Tests\Fixtures\v207.md --py-dir PATH\TO\AQTFMcp --cli src\Aqtf.Validate.Cli\bin\Debug\net10.0\aqtf-validate.dll --n 60 --seed 7
```

## Known, deliberate deviations from the Python oracle
* `Fold` removes Unicode category Mn marks (Python removes combining class ≠ 0) and handles ß and final sigma
  explicitly in place of `str.casefold`. Identical for every script in the framework.
* Integers saturate at 10^9 instead of being unbounded.
* Input newlines are normalised (CRLF and CR → LF) to match Python's text mode; a BOM is stripped by the reader.

## MCP server (aqtf-mcp)

Stdio transport, local only. stdout carries protocol messages only; diagnostics go to stderr.
The server is **read-only by default**: it reads `.md` files inside one vault folder. Starting it with `AQTF_WRITE=1` (or `--write`) adds the staging tools, which write only inside `<vault>\.aqtf\` (see Staging below), except `promote` and `status_header`, which write live files after a backup.

| tool | purpose |
|---|---|
| `list_documents` | framework versions (with `current`), condensed edition, changelogs, guidelines, summary, unified, specification, status |
| `get_section` | `section` (number, `§number`, or title; changelog entries by version) from `document` (default `current`). Omit `section` for an outline (`depth` 1-6). `includeSubsections`, `offset`/`maxChars` paging (`nextOffset`), `lineNumbers` |
| `search` | exact text search, accent- and case-insensitive. `mode` phrase / all_words / regex; `document` a selector or `all`; `section` scope; `wholeWord`; every hit carries line and section |
| `find_references` | `query` auto-detected as scripture (relations exact/narrower/broader/overlaps, plus §21.1/§21.4 index coverage), source (bibliography entry, declared sections checked against the text, body citations) or section (inbound cross-references, inside vs outside); `kind` overrides |
| `stage_status` | the open stage (if any): base, operations, acknowledged ids, whether the live files changed since, and the validate gate. Always available |
| `stage_edit` | *write mode.* Text-level `replace` / `insert` / `delete` operations on the staged framework; all-or-nothing; NFC/LF normalisation reported; version markers protected; returns the validate summary. `dryRun` previews |
| `stage_discard` | *write mode.* Deletes the open stage's folder (`confirm` = its id). Never touches live files |
| `bump_version` | *write mode.* Sets the staged header and footer version (default: next minor; `version` to choose, `allowJump` for a non-successor). Needs an open stage and an open pre-bump gate; once per stage; `dryRun`, `ack`, `show` |
| `append_changelog` | *write mode.* Needs a bumped stage. Appends `entry` after a `---` separator to the staged changelog (once per stage), after validating the pair in the `final` phase against the staged version; nothing is written if the gate is closed. Returns the previous tail. `dryRun`, `ack`, `show` If the entry contains the line `{{consistency_check}}`, it is replaced by a freshly generated paragraph (see `draft_consistency_check`); `notes[]` apply only then |
| `draft_consistency_check` | Drafts the mechanical consistency-check paragraph of the changelog entry for a bumped stage: every sentence comes from a measurement (headings, Table of Contents, §21 diffs, scripture references, citation relations, version-narration hits, markers, the preceding entry); anything that cannot be backed is left out and listed. `notes[]` are the author's judgements, inserted verbatim. Read-only |
| `promote` | *write mode, destructive.* Writes the staged framework as a new versioned file (never overwriting) and replaces the changelog after a verified backup in `.aqtf\backups`; **V003** then compares the files on disk with the stage byte for byte and any difference rolls everything back. Needs a bumped stage with its changelog entry, an open final-phase gate and unchanged live files. Call with `dryRun` first: it prints the plan and a confirmation token, which the real call must pass as `confirm`. The stage is archived in `.aqtf\archive` |
| `status_check` | Reads the STATUS document's `*Last updated: YYYY-MM-DD, at framework vX.YY.*` line and reports drift: a version behind `current`, a file saved after the header's date, or a date in the future. Read-only; always available |
| `status_header` | *write mode.* Sets that line (default: today's local date and the current version; `date`, `version`, `dryRun`). Only that line changes: BOM, line endings and every other byte are kept. A backup goes to `.aqtf\backups\status` first and the file is verified after writing; a mismatch restores the backup. Refuses a future date, a version not in the vault, and a document with no header line or more than one |
| `compare_documents` | Lists what a revision dropped: scriptures (whole or some verses), cited sources, §-references, list items and table rows, plus scriptures it added. `revised` and `original` are vault selectors, or file names or paths in the Studies folder (`AQTF_STUDIES`); without `original`, the file is compared with its last committed version, or the one at `originalRevision`. Lists and tables are matched by position and count first, then wording, so rewording alone is not loss; heavily reworded items and heading rows are listed apart. For the companion documents, which `validate` cannot read. Read-only; never gates |
| `validate` | `target` (file name or version) against `baseline` (default `current`). Options: `scope` (delta/full), `phase` (pre_bump/final), `absent[]`/`present[]` (V214), `targetChangelog`/`baselineChangelog` (default: the vault changelog, unchanged), `expectVersion`, `headingsAdded[]`/`headingsRemoved[]`/`headingsRenamed[]` ("old => new"), `ack[]` (finding ids), `show`. Returns the text report plus `structuredContent` (`gate`, `summary`, per-check counts, new findings with ids and causes) |

Document selectors: `current`, a version (`2.07`), a kind alias (`changelog`, `condensed`, `condensed-changelog`,
`guidelines`, `condensed-guidelines`, `summary`, `unified`, `specification`, `status`) or a file name.

The vault is one folder (`--root` or `AQTF_ROOT`) containing the framework files. Paths are confined to it
(`..`, absolute paths outside it, non-`.md` files and symlinks that escape it are rejected).

### Staging (write mode)

One stage at a time, in `<vault>\.aqtf\stages\s-NNNN\`: `framework.md` and `changelog.md` (working copies), `base\` (byte copies of the live files when the stage began),
`manifest.json` (base hashes, the operation list, acknowledged finding ids), `log.jsonl`. `validate` with `target: "stage"` compares the stage with its own base
and adds **V002**: the staged framework must equal the base with exactly the declared operations replayed, so a hand-edited stage fails. The read tools see the
stage through the document selectors `stage`, `stage-base`, `stage-changelog` and `stage-base-changelog`; `list_documents` does not list it.

`bump_version` and `append_changelog` record their changes in the manifest (the bump as two operations owned by `bump_version`), so V002 still replays to the staged text.
The live changelog is never edited by these two tools; only `promote` replaces it.

### Install
```
dotnet publish src/Aqtf.Mcp.Host -c Release -o publish
claude mcp add aqtf -e AQTF_ROOT=D:\path\to\vault -- D:\Projects\Programming\AQTFMcp\AQTF.Validate\publish\aqtf-mcp.exe
```
Claude Desktop (`claude_desktop_config.json`):
```json
{ "mcpServers": { "aqtf": {
    "command": "D:\\Projects\\Programming\\AQTFMcp\\AQTF.Validate\\publish\\aqtf-mcp.exe",
    "env": { "AQTF_ROOT": "D:\\path\\to\\vault" } } } }
```

### Test
```
dotnet run --project tests/Aqtf.Validate.Tests                                         # engine fixtures + MCP tool tests (SDK client over in-memory pipes)
                                                                                       # + live smoke tests L1-L4 on the vault (AQTF_ROOT, else ..\Docs), read-only
python tools/smoke_stdio.py tests\Aqtf.Validate.Tests\Fixtures\v207.md src\Aqtf.Mcp.Host\bin\Debug\net10.0\aqtf-mcp.dll   # real process over stdio
```

### Notes
* Built on the official SDK (2.3.0). Tools are plain `[McpServerTool]` methods; schemas come from the method
  signatures and `[Description]` attributes. `WithToolsFromAssembly` is given the `Aqtf.Mcp` assembly explicitly
  because the tools do not live in the entry assembly.
* Bad arguments throw `ToolInputException` (an `McpException`), which the SDK returns as an `isError` result with the
  message. Any other exception reaches the model as a generic failure; details stay in the server log.
* Logging goes to stderr only (stdout is the protocol channel). Default level is Warning; set
  `Logging__LogLevel__Default=Information` for a trace.
* SDK 2.x negotiates protocol 2026-07-28 where the client supports it and falls back to the `initialize` handshake
  for older clients; `tools/` tests use the SDK client (new path) and `smoke_stdio.py` uses a 2025-06-18 handshake (legacy path).
* Checks implemented: V001, V101–V105, V201–V205, V210–V214, V301–V303, V401–V403, V501–V505, V601. V303 (list items and table rows lost from the body) is `info` and never gates. V002 runs when the target is a stage; V003 runs inside `promote`.
* Gate: open when there is no new `fail` or `error` and every new `warn` is acknowledged (`ack` takes the finding ids the report prints). Inherited
  debt never gates. `engineGate` in the JSON is the gate of the citation relations (V2xx/V301/V214) alone.
* V101 enforces heading changes only once at least one of `headingsAdded`/`headingsRemoved`/`headingsRenamed` is supplied (an empty list means
  "no heading changes"); otherwise changed headings are reported as `info`.
* Write tools exist only with `AQTF_WRITE=1` (or `--write`); add `"AQTF_WRITE": "1"` to the `env` block of the config to enable them.

## Changing the engine or the server
1. Change the code and add a test that fails without the change; run it once with the change reverted to confirm.
2. Run `dotnet run --project tests/Aqtf.Validate.Tests`. The fixture tests and the live smoke tests L1–L4 must all pass.
3. In the same pass, update the specification for any change to how a tool or check behaves. A Guidelines rule that changes a mechanical check needs the code, the spec and the rule's `[V…]` tag in the Guidelines updated together.
4. Quit the Claude desktop app (the running server locks the files in `publish`), run `dotnet publish src/Aqtf.Mcp.Host -c Release -o publish`, and reopen the app.
5. Confirm with a live tool call that the running server has the change.
6. Record the change in the vault's status document (`AQTF - STATUS.md`, alias `status`).

`tests/Aqtf.Validate.Tests/Fixtures/v207.md` is a frozen copy of framework v2.07, and the fixture expectations are calibrated to it. Never replace it with a later version; when the document format changes, add a newer fixture beside it.
