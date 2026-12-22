# AQTFMcp

Tooling for *A Quantum-Theological Framework*: a deterministic `validate` engine for the framework's mechanical rules, and **aqtf-mcp**, a local MCP server that gives Claude read access to the framework documents and a staged, validated way to change them.

The documents themselves are versioned in the companion repository **[iLeKtraN/QuantumTheologicalFramework](https://github.com/iLeKtraN/QuantumTheologicalFramework)**.

## Repository layout

```
AQTF.Validate/               C# solution (.NET 10): engine, CLI, MCP server, tests
  src/Aqtf.Validate          the validate engine (no package dependencies)
  src/Aqtf.Validate.Cli      aqtf-validate command-line tool
  src/Aqtf.Mcp               MCP tools and the vault (document store, reading, staging)
  src/Aqtf.Mcp.Host          aqtf-mcp executable (stdio transport)
  tests/Aqtf.Validate.Tests  fixture tests, MCP tool tests, live smoke tests L1–L4
  tools/                     parity fuzzing and smoke scripts (Python)
  README.md                  detailed reference: tools, staging, install, test, engine-change discipline
tools/sync_studies.py        one-way sync from the vault into the QuantumTheologicalFramework repository
aqtf_validate_reference.py   Python reference engine, kept as the test oracle for the C# port
test_validate_reference.py   tests for the reference engine
handoff-v2.17.md … v2.19.md  session handoff notes (history; replaced by the vault's status document)
Docs/                        the vault — not in this repository (see below)
```

## Requirements

- .NET 10 SDK
- Python 3.10 or later, for the reference engine, the parity tools and the sync script
- Git with SHA-256 repository support (Git 2.29 or later; used with Git for Windows 2.56)
- The Claude desktop app, to use the server from Claude

## Build, test, publish

From `AQTF.Validate/`:

```
dotnet run --project tests/Aqtf.Validate.Tests
dotnet publish src/Aqtf.Mcp.Host -c Release -o publish
```

The tests run the frozen v2.07 fixture tests, the MCP tool tests, and the live smoke tests L1–L4 against the vault (`AQTF_ROOT`, else the `Docs` folder above the test binary). The running server locks the files in `publish`, so quit the Claude desktop app before publishing and reopen it afterwards.

## Connecting the server to Claude

Add the server to `claude_desktop_config.json`:

```json
{ "mcpServers": { "aqtf": {
    "command": "D:\\Projects\\Programming\\AQTFMcp\\AQTF.Validate\\publish\\aqtf-mcp.exe",
    "env": { "AQTF_ROOT": "D:\\Projects\\Programming\\AQTFMcp\\Docs", "AQTF_WRITE": "1",
             "AQTF_STUDIES": "D:\\Projects\\Studies\\A Quantum-Theological Framework" } } } }
```

| Setting | Meaning |
|---|---|
| `AQTF_ROOT` (or `--root`) | The vault folder. Required. |
| `AQTF_WRITE=1` (or `--write`) | Enables the staging tools. Without it the server is read-only. Writes go only to `<vault>\.aqtf\` until `promote`. |
| `AQTF_STUDIES` (or `--studies`) | The QuantumTheologicalFramework folder. Optional and read-only: it lets `compare_documents` read the companion documents and their committed versions. |

The conversation must run in the desktop app on the machine that hosts the server; otherwise the aqtf tools are absent.

## The vault

The vault (`Docs/`) is the working copy of the documents. It is excluded from this repository because the documents are versioned in QuantumTheologicalFramework. Its folder is flat: `list_documents` classifies the `.md` files at the top level by name, and the first matching rule wins.

| Kind (alias) | File name rule | Example |
|---|---|---|
| `changelog` / `condensed-changelog` | contains "changelog" | `A_Quantum-Theological_Framework_CHANGELOG.md` |
| framework (`current`, `2.19`) | `… Framework vX.YY.md` | `A Quantum-Theological Framework v2.19.md` |
| `guidelines` / `condensed-guidelines` | contains "guidelines" | `AQTF - Guidelines v6.md` |
| `unified` | contains "unified" | |
| `summary` | contains "summary" | |
| `condensed` | contains "condensed" | `A Quantum-Theological Framework - Condensed v0.3.md` |
| `specification` (`spec`) | contains "specification" | `AQTF_-_validate_Specification_Draft7.md` |
| `status` | contains "status" | `AQTF - STATUS.md` |

The highest framework version is `current`. A kind alias resolves to the most recently modified file of that kind. Two subfolders are not documents: `.aqtf\` holds stages, backups and the archive of promoted stages, and `.sources\` holds the source papers reviewed for each version. Neither is synced anywhere.

## Working cycle

1. **Start a conversation:** `list_documents`, `stage_status`, `validate` against the expected baseline, then read the status document (`get_section` with document `status`) and run `status_check` to see whether its header has drifted.
2. **Change the framework** through the staging tools: `stage_edit` → `validate` → `bump_version` → `draft_consistency_check` → `append_changelog` → `promote`. Every step needs Colin's approval, as set out in the Guidelines.
3. **Change a non-staged document** (Guidelines, specification, condensed edition) by saving a new versioned file beside the old one in the vault, after approval.
4. **Revise a companion document** (Summary, Unified Mechanism, Extrapolations, Lens) in the Studies repository, then run `compare_documents` on it before committing and tell Colin about everything it lists that stays out.
5. **Sync** the vault into QuantumTheologicalFramework (below).
6. **Update the status document** before the conversation ends, then run `status_header` so its *Last updated* line shows today's date and the current framework version, and sync again. `promote` reminds you when the header names an older version.

## Syncing to QuantumTheologicalFramework

```
python tools/sync_studies.py                    # dry run: shows the commits it would make
python tools/sync_studies.py --apply            # copy, commit and tag
python tools/sync_studies.py --apply --push     # and push main and the new tags
```

The sync runs one way, from the vault to the Studies repository (`AQTF_STUDIES`, default `D:\Projects\Studies\A Quantum-Theological Framework`):

- Each document series is stored under a stable name: the framework, the condensed edition, the Guidelines, the Condensed Companion Guidelines and the specification.
- Every vault version newer than the series' newest tag becomes its own commit. The commit is dated by the vault file and tagged (`framework-v2.20`, `guidelines-v7`, `spec-draft7`, …). A changelog travels with the newest version of its series.
- The status document and the index audit are copied whenever they change.
- A released version that differs from its tagged copy is reported as drift and never overwritten.
- Vault files that match no rule are listed rather than skipped silently.
- The script refuses to run while a stage is open, when the Studies repository has uncommitted changes, or when it is not on `main`.

To add a document to the sync, add a `Series` entry (versioned) or a `FILES` entry (unversioned) at the top of the script.

## Changing the engine or the server

Follow the sequence in `AQTF.Validate/README.md` ("Changing the engine or the server") and the specification §16.4:
1. Make the change with a test that fails without it.
2. Run all tests.
3. Update the specification.
4. Publish.
5. Confirm with a live tool call.
6. Record the change in the status document.

## Documentation

- `AQTF.Validate/README.md`: the tools, staging, install and test details.
- The validate specification (vault: `spec`; QuantumTheologicalFramework: `tooling/AQTF - validate Specification.md`): the check catalog, the document model, calibration and the staging design.
- Guidelines (vault: `guidelines`): the editorial and workflow rules the tools enforce.
