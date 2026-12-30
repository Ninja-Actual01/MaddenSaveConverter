# Football Save Editor — Generation Handoff (from FAE.RosterBuilder)

Date: 2026-12-26
Status: planning handoff (no code ported into this repo yet)

## Why this exists
The FAE plugin (`FAE.RosterBuilder`) was prototyping roster/draft generation + UI inside Football Asset Editor. Direction changed:

- **Football Save Editor (this repo, formerly "Madden Save Converter")** owns generation/editing of save data: roster / draft class / recruit class / franchise-dynasty setup, year selection, historical/era data, portrait *selection/matching*, and any web-source ingestion.
- **FAE plugin** owns game-asset work against the loaded FAE project: read generated saves, auto-import portraits with correct IDs, duplicate/create generic unique heads so meshes/textures can be imported, and (later) create-a-coach / create-a-player asset wiring.

**FAE plugin must not contain scrapers.** Do not move scraping into the FAE plugin; keep it here (or in side tools this editor invokes).

This document is the "don't trash it" map: where the proven code/knowledge lives, and what this editor needs to expose so the FAE plugin can consume its output.

## What already exists (source of truth / reuse, do not re-invent)

| Capability | Where it lives now | Notes |
|---|---|---|
| M27 `CAREERDRAFT-*` format + read/write/validate/set-position/remove/fix-LS | `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder\tools\m27-draft-class.mjs` | Proven on real 2018-2025 WII drafts. Port to C# service or Node engine command. |
| Canonical M27 draft constants/encoder/writer/verifier | `E:\Game stuff\mods\Repos\Repos\roster-to-draft\src\constants.mjs`, `lib.mjs`, `build.mjs`, `index.mjs` | Reference implementation; `m27-draft-class.mjs` mirrors these constants. |
| M27 roster/draft class roster-format reference | `E:\Game stuff\mods\Repos\Repos\FAE_PLUGIN_HANDOFF.md` | Roster/CAREERDRAFT naming, FBCHUNKS, CRC notes. |
| M27 capability probe (tables/fields/rules/visual/uniform/stadium hooks) | `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder\tools\probe-m27-capabilities.mjs` + `out/m27-capabilities.json` | Read-only; copies live saves to temp. Confirms year/rules/visual fields. |
| Visual portrait/facescan matching index (SQLite, reproducible) | `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder\tools\build-visual-index.mjs` → `out/visual-index.db` (gitignored) | 29,962 people / 13,028 portrait-cache entries / 54 sources. Query: `node tools/build-visual-index.mjs query "Name" --year YYYY`. |
| Portrait BC7 conversion/validation | `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder\tools\convert-portraits-to-bc7.ps1` | Player 512x512 BC7_UNORM 1-mip; coach needs 256x256 + 512x512. |
| M20->M27 career patcher (field mapping, coach/roster/visual rules) | `E:\Game stuff\mods\Repos\Repos\M20ToM27Career\tools\patch-career.mjs` (+ inspect/verify tools), reports in `out/` | Proven for 2019; contains real field-mapping decisions. Not a generic converter. |
| Franchise engine (madden-franchise 4.3.6) already in this repo | `FranchiseEngine/engine.mjs`, `Franchise/FranchiseEngineClient.cs` | Extend with generation commands; keep warmSchemas() caveat. |
| Roster conversion (M26<->M27) | existing `Convert/`, `convert_*.js/.mjs` | Keep; generation should compose with this. |

## Data contracts the FAE plugin will rely on

### File naming (game-readable)
- `ROSTER-<name>`, `CAREER-<name>`, `CAREERDRAFT-<name>` — **exactly one hyphen** (the one after the prefix). Extra hyphens break in-game display/loading.
- Backups must also use a single-hyphen-safe name (existing convention: append `backup`, e.g. `CAREERDRAFT-2021WIIbackup`).

### M27 CAREERDRAFT-* (flat FBCHUNKS, no zlib, no checksum recompute)
- File size 2,673,650 bytes; header 0x46; count u16 LE @0x42; header appearance @0x46 (5,632 bytes); records @0x1646 stride 5,876; 454 full slots.
- Record: first name @0 (21), last name @21 (49), stats @70 (`PPOS` @78, `POVR` @85), asset @160 (32), appearance JSON @244 (5,632).
- PPOS: QB=0 HB=1 FB=2 WR=3 TE=4 LT=5 LG=6 C=7 RG=8 RT=9 LE=10 DT=11 RE=12 LOLB=13 MLB=14 CB=15 FS=16 SS=17 K=19 P=20 LS=21.
- Appearance alignment: header appearance = prospect 0; record N appearance = prospect N+1. Remove shifts whole 5,876-byte records down, zeros vacated last active slot, decrements count @0x42. No resize/checksum.
- `madden-franchise` 4.3.6 cannot open standalone draft flatfiles (`incorrect header check`); use the binary reader/writer.

### Player visual IDs / portrait assets
- `Player.PLYR_PORTRAIT` is an int (e.g. `9474`) → portrait asset identity `plpo_id9474`; DDS files named like `09474.DDS` / `####.DDS` depending on source.
- Generic white-jersey portraits preferred over team-jersey portraits (traded-player depth-chart problem). Track `portraitVariant` (`generic` / `team-jersey`).
- `Player` visual fields: `PLYR_PORTRAIT`, `PLYR_GENERICHEAD`, `GenericHeadAssetName`, `SecondaryPortrait`, `GenericPortrait`, `PortraitSwappableLibraryPath`, `CharacterBodyType`, `CharacterVisuals`, `PLYR_ASSETNAME`.
- Coach portraits require both 256x256 and 512x512 BC7 DDS sets (M27 ManagementPortraits targets mixed sizes). `Coach.Portrait` + `GenericHeadAssetName` + `CharacterVisuals`.
- 82 `plpo` IDs failed import with "no CAS location" (missing M27 Res asset) — record as known-missing; never block generation.

### Rules (two layers)
- Save-level: `LeagueSetting` fields (QuarterLength, MinPlayClock, IsSalaryCapEnabled, IsInjuryEnabled, IsTradeDeadlineEnabled, MinRosterSize, GameStyle, SkillLevel, etc.).
- Game-level: AttribSys EBX (`Football/Gameplay/AttribSys/data/...`, e.g. `ballrules/ballrules/ballrules`). Historical rule bundles require ModProject asset overrides in FAE + `LeagueSetting` presets in save.

### Generation → FAE import manifest (required interface)
Football Save Editor should emit a machine-readable manifest alongside a generated save (JSON), so the FAE plugin can act without guessing:
- save type/path/year/mode.
- per-player: name, team, position, `PLYR_PORTRAIT` (int), portrait source file/path (or "none"), `portraitVariant`, `GenericHeadAssetName` / `PLYR_GENERICHEAD`, asset name, `visualConfidence`, `visualSource`.
- per-coach: name, team/role, portrait id/source, generic head asset.
- summary: matched / generic / placeholder counts; unresolved items.

FAE plugin consumes this manifest to import only the portraits actually used and to duplicate/create generic unique heads for unresolved players.

## What Football Save Editor needs to do (generation side)
1. **Draft class editor/generator core**: open/validate/inspect/edit/save M27 draft classes (port `m27-draft-class.mjs` logic); generate draft classes from source data.
2. **Roster/franchise generator**: year/team-scoped roster generation; apply to franchise/roster saves via `FranchiseEngine` (respect warmSchemas/copy-backup rules).
3. **Historical data ingestion** (no FAE dependency): scrape/import Pro-Football-Reference (or other approved sources) into a local DB; derive era-adjusted ratings.
4. **Visual matching**: resolve player/coach -> portrait/generic head/asset using the visual index; prefer generic white jersey; emit coverage report + import manifest.
5. **Era setup**: LeagueSetting presets per year/era; emit companion "rules/attribsys override" bundle metadata for FAE.
6. **One-click "Start in YYYY"**: orchestrate roster + draft/recruit classes + franchise setup + manifest.

## Guardrails / gotchas
- Never write originals; always copy/backup first (existing engine rule).
- `madden-franchise` 4.3.6: warm schemas (`readRecords()` on table 0) before reads; cannot open M27 `CAREERDRAFT-*` flatfiles or M27 `ROSTER-Official` (FrTk/zstd `incorrect header check`).
- Roster naming: one hyphen only.
- Do not bundle the 3.19 GB portrait DDS cache or 399 MB `portraits.AST`; keep external/opt-in, import only used portraits.
- Prefer generic white-jersey portraits; never block generation on missing visuals (use generic head + placeholder + report).
- M27 face textures bind through BRT bundles (do not blindly remap EBX texture refs) — FAE-plugin concern, but keep in mind when emitting asset names.

## Pointers
- FAE plugin repo: `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder` (paused; installed build set aside in `%LOCALAPPDATA%\FootballAssetEditor\Plugins-Disabled\RosterBuilderPlugin`).
- Handoff/format notes: `E:\Game stuff\mods\Repos\Repos\FAE_PLUGIN_HANDOFF.md`.
- Local visual DB (reproducible, gitignored): `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder\out\visual-index.db`.
- Capability report: `E:\Game stuff\mods\Repos\Repos\FAE.RosterBuilder\out\m27-capabilities.json`.
