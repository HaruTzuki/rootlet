# Rootlet

Windows overlay app for Genshin Impact that shows, in real time, how many upgrade materials
the player owns versus what a chosen character needs (e.g. "80/165"), for ascension and talents.

The user (Greek speaker) knows C# well and has NO Rust experience. Reply in Greek unless asked
otherwise. Keep the Rust part as small and simple as possible and explain it when you touch it.

## Architecture (decided)

1. **Rust core** (small, ~100-150 lines): depends on `auto-artifactarium` as a git dependency,
   captures packets, decodes them, prints JSON lines to stdout. Examples:
   `{"type":"snapshot", "items":[{"id":..,"count":..}], "avatars":[...]}` at login and
   `{"type":"item","id":..,"count":..}` on every inventory change.
2. **C# app (WPF)**: starts the core as a child process (the exe is `asInvoker` and relaunches itself elevated, see Program.cs;
   the child inherits elevation), reads stdout, owns the UI.
   - Local character database (SQLite): the user picks a character; the app computes
     needed vs owned for ascension and/or talents and shows "owned/needed".
   - Overlay: separate transparent, topmost, click-through window. No injection into the game.
     Usually not visible over exclusive fullscreen, so the game must run windowed/borderless.
3. **Database builder** (C# tool, offline): reads Dimbreath's AnimeGameData excel configs
   (ascension/promote costs, talent costs per character) and builds the SQLite DB.
   Everything is keyed by **item ID**, the same ID that appears in the packets, so no name matching.

Calculation: sum the costs of the remaining steps (ascension phases and/or talent levels),
subtract owned, display owned/needed. Level-up EXP books and mora are tracked separately
because of the many alternative books.

## Decisions (2026-12-14)

- **Database stays SQLite** (user decision, for future features), not JSON. FINAL schema (builder v1):
  `Meta(key,value)` (schema_version, source_commit, built_at), `Items(id,name,rarity)` (only items that
  appear in some cost), `Characters(id,name,rarity)`, `AscensionCosts(character_id,phase,item_id,count)`
  (cost to REACH phase 1..6), `TalentCosts(character_id,talent,level,item_id,count)` (talent =
  normal|skill|burst, cost to REACH level 2..10). Talent costs are denormalized per character on
  purpose (no shared cost groups; ~8.5k rows is nothing). Mora and EXP books are not stored (v1).
- **Distribution:** builder publishes `rootlet.db` as a GitHub Release asset. The app downloads
  `releases/latest/download/rootlet.db` to a temp file, checks `schema_version` (refuse if newer
  than it understands), then swaps it in. A bundled copy is the offline/first-run fallback.
- DB holds only IDs, names and numbers (no images/texts). Non-commercial hobby project.
- **v1 scope cuts:** core sends materials only (no avatar parsing; user picks "from phase X to Y"
  manually); EXP books and mora out; overlay last (first show numbers in a normal window).
- **Order:** A Rust core (first: confirm `7608` reaches our code), then B DB builder, then C WPF app.
- **One repo (monorepo)** with folders `core/` (Rust), `builder/`, `app/`, `spike/`: the JSON-lines
  contract is shared, one release process. Split later only if the core is open-sourced separately.
- Rust stable 1.100 installed via rustup (2026-12-14). Windows MSVC build uses the VS C++ tools.
- `core/keys/gi.json` is copied from konkers/irminsul (MIT, (c) Erik Gilling): keep attribution.
- Core status: `core/src/main.rs` written (pktmon capture, hand-written protobuf reader, consts
  `SNAPSHOT=20892`, `ITEM_CHANGE=7608`), unit test passes, release build OK. **Verified live 2026-12-14**: snapshot (~1800 items) at login, then `item` lines per change (101218: 124,125,126,127).
- Limitation: the session key is derived from the login handshake, so the core must be running BEFORE the game logs in (game restart or return to the title screen + login). Reading the key from game memory is out of scope (no process access, ban risk).

## Builder result (2026-12-14, RUN and checked against known in-game totals)

- Data source: GitLab `Dimbreath/animegamedata2` (the old GitHub `Dimbreath/AnimeGameData` is gone, 404),
  files `ExcelBinOutput/*.json` + `TextMap/TextMap_MediumEN.json`, fetched at the latest commit
  (API `https://gitlab.com/api/v4/projects/83871005/repository/commits`, raw `.../-/raw/<commit>/<path>`).
- Tables used: `AvatarExcelConfigData` (avatarPromoteId, skillDepotId, qualityType, nameTextMapHash),
  `AvatarPromoteExcelConfigData` (per avatarPromoteId, `promoteLevel`, `costItems` padded with `{}`),
  `AvatarSkillDepotExcelConfigData` (`skills[0]` normal, `skills[1]` skill, `energySkill` burst),
  `AvatarSkillExcelConfigData` (`proudSkillGroupId`), `ProudSkillExcelConfigData` (per group, `level`,
  `costItems`), `MaterialExcelConfigData` (name hash, `rankLevel`).
- Playable filter: id 10000002..10000899 with ascension costs and a burst skill. Excluded: test/NPC
  (11xxxxxx, Kate), duplicates 1000090x, Manekin (no costs), **Travelers** (depot depends on chosen
  element; add per-element support later). Result: 124 characters, 313 items.
- Verified: Kamisato Ayaka totals match the game (Sakura Bloom 168, Perpetual Heart 46, Shivada Jade
  1/9/9/6, talents 3 Teachings / 21 Guides / 38 Philosophies / 6 Bloodjade Branch / 1 Crown).
- Run: `cd builder && dotnet run -- <out.db> [dataDir]` (dataDir = folder with downloaded json + `ref.txt`).
- Obfuscated field names (e.g. `ENNDKMODGCO`) exist in the data and change per patch; the builder only
  uses readable ones. If a patch breaks it, the self-check at the end throws instead of shipping a bad db.

## App result (2026-12-14, window v1, overlay NOT started)

- `app/` = WPF (net10.0-windows), `tests/` = xunit (3 tests: cost range sums, schema version check,
  inventory semantics). `dotnet test tests`.
- Window: character combo + 4 goals (ascension phase 0..6, normal/skill/burst level 1..10, each "from -> to",
  needs everything after `from` up to `to`) -> grid "owned/needed", green when enough. Shows `?/N` until
  the login snapshot arrives (item changes before the snapshot are ignored).
- Files: `Catalog.cs` (reads rootlet.db, refuses another `schema_version`), `Inventory.cs` (applies core
  JSON lines), `MainWindow.xaml(.cs)` (UI, starts `rootlet-core.exe` as child, kills it on close).
- Dev mode without game/admin: `Rootlet.App.exe --feed tests/sample-feed.jsonl [--db path]`.
  `--core path` overrides the core exe. db and core exe are copied next to the app if they exist at
  `rootlet.db` (repo root, build with the builder) and `core/target/release/rootlet-core.exe`.
- Release relaunches itself with UAC (`runas`) if not admin (core needs it); Debug and `--feed`/`--db` do not. NOT `requireAdministrator` in the manifest: Velopack starts the app with CreateProcess, which fails with error 740 on such exes (seen on the first release).
- NOT verified: how the window looks (only checked that it starts and shows the title), and the real
  core-as-child flow (needs admin + the game). No overlay, no mora/EXP, no persistence of the selection.

## Overlay + avatars (2026-12-14)

- Overlay: `app/OverlayWindow.xaml(.cs)`, transparent/topmost/click-through (WS_EX_TRANSPARENT|NOACTIVATE|TOOLWINDOW).
  User tested the overlay over the game: works (windowed/borderless). One window per session, shown/hidden, so
  "Move overlay" (drag, click-through off) keeps its position. Header = character name + "Lv N (Asc M)".
- Global hotkey **Ctrl+Shift+O** toggles the overlay (RegisterHotKey, constants in `MainWindow.xaml.cs`).
  Not configurable in the UI yet.
- Core now also decodes command **20143** (AvatarDataNotify): `avatars: [{id, level, ascension}]` from
  `field 6 -> prop_map (field 3): key 4001 = level, 1002 = ascension (value in field 4, else 2)`.
  Checked against the real logged packet (54 avatars, plausible values). Read at login only: stale after an
  in-session level-up (an avatar update packet is not decoded yet).

## Search, settings, level-up hunt (2026-12-14)

- Character search = a TextBox filtering the combo (a single match is auto-selected). Settings window
  (`SettingsWindow`) records the overlay hotkey (press the combination), saved in
  `%APPDATA%\Rootlet\settings.json`, re-registered at once; a taken combination keeps the old one.
- Owned character: ascension goal auto-set to "current phase -> 6" (talents stay manual).
- **Level/ascension updates in-session: command `561` (FOUND via `--dump`, real level-up of a character).**
  Payload: `3: repeated { 1: prop key, 2: value }` (key `4001` = level, `1002` = ascension, `1001` = exp, ignored),
  `5: avatar guid`. It carries no avatar id, so the core keeps a guid -> id map built from the login packet
  `20143` (avatar field 2 = guid). Core emits `{"type":"avatar","id":..,"level":20|null,"ascension":1|null}`
  (null = unchanged); the app updates `Inventory.Avatars` and re-bases the ascension goal.
  Observed: level 1 -> 20 arrived as ONE packet (`{1001:0, 4001:20}`), the ascension to 1 as another (`{1002:1}`).
  Packet `27039` has the same props WITHOUT the guid (ignore). Only 2 real events seen: not verified for
  every case (e.g. a character obtained in-session is not in the guid map until the next login).

## UI theme + settings (2026-12-15)

- Character search is now the combo itself (editable, filters while typing, Enter/leaving picks the first match).
- Theme: WPF Fluent dark (`ThemeMode="Dark"` in App.xaml) + `app/Theme.xaml` (night-blue slate, gold headings in a
  serif face, parchment text, "card" borders). Materials are rows with a rarity colour strip (grey/green/blue/purple/gold
  from `Items.rarity`), owned/needed and a thin progress bar; ascension phase shown as diamonds. Inspired by the game's
  menus, not copied (no game assets). The overlay reuses the same row template.
- `AppSettings` (flat record in `%APPDATA%\Rootlet\settings.json`): hotkey + `ShowStatus` (the status line at the bottom;
  off hides ALL status messages, including errors like a taken hotkey).
- Dev flags for screenshots: `--maximize`, `--pick <name with _ for spaces>`, `--overlay`, `--settings` (with `--feed`).
  Pitfall found by screenshot: a ProgressBar has no natural width, so the overlay needed a fixed width (300) or it
  stretched across the whole screen.

- Custom title bar (2026-12-15): `WindowStyle=None` + `WindowChrome` (caption 40, resize border 6) and our
  `TitleBar` control (`app/TitleBar.cs` + style in `Theme.xaml`): gold title, extra content slot (the Settings button),
  min/max/close glyphs from Segoe Fluent Icons. Settings window uses it without min/max. Maximised: without the Windows frame a WPF window covers the taskbar, so
  `MainWindow` handles WM_GETMINMAXINFO (MaxPosition/MaxSize = monitor work area, MinTrackSize kept). Verified by
  measurement with `--maximize`: window rect == work area (3840x2088, taskbar visible below). Drag, edge-resize and Win+Arrow snap rely on WindowChrome
  (not verified by hand).

- Title-bar buttons must each carry `WindowChrome.IsHitTestVisibleInChrome="True"` (setting it on the parent panel is NOT
  enough: the Settings button was unclickable). Verified with real mouse clicks (A/B: old build no, new build opens).
- Overlay shows only while the game runs: box = "I want it", visible = box && game process (`GenshinImpact` / `YuanShen`,
  polled every 2 s) or "Move overlay" is on (to place it without the game). Verified with a fake process named
  GenshinImpact. Dev flags: `--overlay` (always show), `--overlay-checked` (only tick the box).
  NOT verified with the real game; if the exe has another name, edit `GameProcesses` in `MainWindow.xaml.cs`.

- App icon (2026-12-15): `app/app.ico` (7 sizes 16-256, PNG frames), generated by `tools/make-icon.ps1` (System.Drawing, no
  extra dependencies): gold gem with roots on night-blue slate; small sizes drop the roots. Used as `ApplicationIcon`
  (exe) and `Icon` of the main and settings windows (verified: exe icon extracted, window answers WM_GETICON).
  Re-run the script to regenerate after tweaking colours/shapes.

- Persistence + About (2026-12-15): `AppSettings` also stores last character, the 8 goal values, overlay on/off and overlay
  position; saved on window close, restored at start (position clamped to the virtual screen). NOT saved in `--feed` runs
  (so screenshots/tests don't overwrite real settings). Verified: close -> json written -> restart shows the same character.
  Goals are one set, not per character. `AboutWindow` (button in the title bar): author HaruTzuki, repo link, unofficial disclaimer.

- Repo (2026-12-15): first commit pushed to `main` (README, docs/ screenshots, issue forms, PR template, CODEOWNERS = owner).
  Ruleset `protect-main` (id 29528922): no direct push/delete/force-push on main, PR + 1 approval + code-owner review required;
  repo admin may bypass ONLY via a pull request (so the owner can merge their own PRs; GitHub never lets an author approve
  their own PR). Further changes go through a branch + PR. MIT LICENSE added (owner's decision). The owner allowed naming Genshin Impact in the
  repo description and README (still no "Genshin" in the project name, release names or app branding).

## What I verified by reading the code (not by running anything)

Reference repos (read-only, MIT-style, by konkers): `konkers/irminsul` v0.2.3,
`konkers/auto-artifactarium` (pinned rev `7dafbf0af0bfece23e46382dd3f991d39a5436ac` in Irminsul),
`konkers/anime-game-data` (pinned rev `dfc03cdb5e27807a876b8d4dff17b3f67a320f5c`).

- Irminsul captures packets with `pktmon` (Windows default) or `pcap`. It must start BEFORE the
  game, because the session key comes from the login handshake. Needs admin.
- `auto-artifactarium/src/lib.rs`: sniffs UDP ports 22101/22102, reassembles KCP, XOR-decrypts,
  brute-forces the session key from the seed. It only recognizes TWO command IDs:
  `AvatarDataNotify = 20143` and `PlayerStoreNotify = 20892`, plus an achievements packet.
  These are full snapshots sent at login.
- `irminsul/src/monitor.rs`: on each snapshot it REPLACES the whole list (`self.items = items`).
  There is no handling of incremental updates. So "live" counts need an incremental packet
  that nobody decodes yet.
- Protobuf definitions in `auto-artifactarium/protos/protos.proto` are obfuscated (`message Unk`)
  and only cover Item/Material/Equip/AvatarInfo etc. Command IDs and field numbers change on game
  patches, so expect maintenance after each version (bump the git rev, or fix IDs).
- `anime-game-data` only maps IDs to names (characters, materials, weapons, artifacts).
  It has NO ascension/talent costs. Those must be parsed from the raw excel configs.
- `irminsul/src/monitor.rs::log_command` can write every decoded command to
  `<eframe storage dir for APP_ID>/packet_log/<timestamp>-<command_id>.bin` (raw protobuf payload).
  This is how we find the incremental packet.
- Level/ascension of the character comes from the login snapshot only, so it goes stale if the
  player levels up in-session. Options: decode the avatar update packet too, or a manual
  "I updated the level" control.

## NOT verified (treat as hypotheses)

- Exact names of the excel config files for costs (likely AvatarPromote / AvatarSkill / ProudSkill
  / AvatarLevel related tables in AnimeGameData).
- That egui or WPF overlay options behave as described over the game window.
- Nothing was compiled or run. I had no access to the user's PC or to game traffic.

## Plan / order of work

1. **Spike (DONE, positive, see "Spike result"):** user runs Irminsul with packet logging on, farms a few
   items (e.g. flowers), then we compare which command IDs appear and decode the payload with
   `protoc --decode_raw`. If no usable incremental packet exists, the "live" goal needs a
   different approach; stop and discuss before building more.
   Tool to write: a small script that lists the packet_log files grouped by command ID with
   timestamps and sizes, and decodes payloads raw.
2. Rust core emitting JSON lines (snapshot + item deltas).
3. DB builder (C#, DONE v1: see Builder result) from AnimeGameData excel configs into SQLite.
4. C# WPF app (v1 window DONE, see App result; overlay still TODO): character picker, goal selection (ascension / talents), calculation, overlay.

## Spike result (2026-12-14, RUN on real game traffic): live updates ARE feasible

Tool: `spike/packetlog.py` (Python, throwaway; lists packet_log by command id, raw-decodes payloads).
Irminsul legacy build had no UI toggle for raw logging; set `log_raw_packets:true` in
`%APPDATA%\Irminsul\data\app.ron` (Irminsul closed). Files go to `...\Irminsul\data\packet_log\`,
named `<date>_<time>-<command_id>.bin`. Capture logs ~300 command ids, not only the 2 assumed.

- **`20892` = full inventory snapshot at login.** Repeated field `2: { 1: item_id, 2: guid, 5: { 1: count } }`.
- **`7608` = incremental inventory update.** `1: { 1: item_id, 2: guid, 5: { 1: NEW TOTAL count } }`.
  The count is ABSOLUTE (not a delta): core just replaces `inv[item_id] = count`.
- Verified against snapshot: 79->80->81 and 133->134 (gains), 681->676 (spent 5). Decreases work too.
- Sent together with `7608`, not needed yet: `5662`, `1891`, `20297`, `24196`, `7450`.

Still NOT verified: what happens when a stack reaches 0 (zero count in `7608`, or removal via
another packet); that `7608` covers every material type (tested on 3 item ids); whether
auto-artifactarium passes unknown command ids through to our code (Irminsul logs them, so likely
yes, but check when writing the core). Command ids change per game patch: expect to re-run
`packetlog.py` after updates.

## Notes

- Capture is passive (read-only); it does not touch the game process. It is still a third-party
  tool the game publisher has not approved. The README of Irminsul has no ToS statement.
  Do not publish anything that implies approval.
- Do not put "Genshin" in the project name, release names or branding.
- User's machine: Windows. Needs Npcap (for the pcap backend) or `pktmon`, plus admin rights.

## Release + auto-update (2026-12-17)

- Release = push tag `vX.Y.Z` -> `.github/workflows/release.yml` builds core, db, self-contained single-file app
  (`dotnet publish -r win-x64`), packs with **Velopack** (`vpk`, pinned 1.2.161, same as the NuGet package) and uploads
  Setup.exe / Portable.zip / update packages / `rootlet.db` to the GitHub Release. Manual run of the workflow = rebuild only
  `rootlet.db` and attach it to the latest release (after a game-data update).
- App (`Program.cs`): downloads a newer release in the background and applies it on exit (never restarts mid-game). Skipped
  when not installed by Velopack, and with `--feed`/`--db`.
- DB (`DbUpdater.cs`): at every start downloads `releases/latest/download/rootlet.db` (5 s timeout) to
  `%APPDATA%\Rootlet\rootlet.db`; swapped in only if it opens with a supported `schema_version`. Bundled db = fallback.
- The csproj copies `rootlet-core.exe` into publish with an explicit target (the SDK drops that .exe from single-file output).
- NOT verified: the workflow itself (never run), installing/updating via Velopack on a clean machine, the app starting from the
  published exe (Release relaunches elevated), SmartScreen/AV behaviour. Full packages only (~65 MB per update, no deltas).

## Artifacts spike + core (2026-12-21, branch `feat/artifacts`, NOT merged)

Feature: user-defined artifact rules ("Crown of the Befallen, main Crit Rate, wants these substats") that turn green when an
owned/new artifact matches, plus a real-time export in Genshin Optimizer's GOOD format. Checked on the real logs from 12-17
(command ids now `28546` snapshot, `21789` change, `3249` avatars: they changed with a patch since the first spike).

- Artifacts travel in the SAME packets as materials (snapshot field 14, change field 14), as items whose field 6 holds
  `1: { 1: level+1, 4: main prop id, 5: packed roll ids, 8: packed hidden roll ids }` and `3: 1` (probably "locked", unverified).
  Weapons have `6: { 2: ... }` instead. `5` lists EVERY roll (an upgrade adds one: a +20 artifact has 8-9 entries), so distinct
  substats = group by propType. `8` = the 4th substat of an artifact that started with 3 (426 cases, only below level 4).
- Ids resolve through `ExcelBinOutput`: `ReliquaryExcelConfigData` (item id -> `setId`, `equipType` EQUIP_BRACER/NECKLACE/SHOES/RING/DRESS,
  `rankLevel`, `mainPropDepotId`, `appendPropDepotId`), `ReliquaryMainPropExcelConfigData` (main id -> `propType`, `propDepotId`),
  `ReliquaryAffixExcelConfigData` (roll id -> `propType`, `propValue`, `depotId`), `ReliquarySetExcelConfigData` (`setId`, `containsList`).
  The allowed main stats per slot and substats per depot come from `propDepotId` / `depotId`. Set NAMES: via `equipAffixId` (not looked at yet).
- New drops arrive as level 0 in `21789` (67 seen, none re-sent). Level-ups / new substat unlocks are NOT in that packet: the packet
  that carries them is still to find (like `561` for avatars). Deleted/fed artifacts: not decoded either, so the list resets at login.
- Core emits `{"type":"artifacts","artifacts":[...]}` after the snapshot and `{"type":"artifact", guid,id,level,main,rolls,hidden,locked}`
  per drop. `guid` is ~3.4e18: fits a C# `long`, NOT a JS number. Unit test uses a real drop. Whole-snapshot decode checked only in Python.
- GOOD export needs `location` (which character wears it): comes from the avatar's equip guid list in `3249` (not decoded yet).

### Artifacts: builder + app model (2026-12-21, same branch)

- **Schema 2** (`Catalog.SchemaVersion` and builder): new tables `ArtifactSets(id,name)`, `ArtifactPieces(item_id,set_id,slot,rarity,name)`
  (slot = flower|plume|sands|goblet|circlet from EQUIP_BRACER|NECKLACE|SHOES|RING|DRESS), `ArtifactMainProps(id,stat)`,
  `ArtifactRolls(id,stat,value)`. Stats are `FIGHT_PROP_` names without the prefix. A schema-2 app refuses a schema-1 db (bundled db is the fallback);
  an OLD app will refuse the new db once it is published. Builder run on commit 69b2f473: 67 sets (1 skipped: no `equipAffixId`), 4305 pieces,
  old numbers unchanged (124 chars, 313 items, 8556 talent rows). Set name = `EquipAffixExcelConfigData` row with `id == equipAffixId`.
- **Allowed main stats per slot are hard-coded** in `ArtifactData` (the tables list a superset: no weights; e.g. flat HP / RES for sands).
  Checked against a real inventory: all 2054 artifacts resolve, observed (slot, main) pairs equal the hard-coded lists, and no artifact has its
  main stat as a substat.
- `app/Artifacts.cs`: `RawArtifact` (core line), `Artifact` (resolved; substats summed per stat), `ArtifactRule` (set/slot/main null = any,
  wanted subs, `MinSubs`, `MinRarity` default 5), `ArtifactData.Match` -> Yes / Maybe (only if the hidden 4th substat counts) / No,
  `ArtifactData.Problems` (impossible rules), `Stats.Display`. `Inventory.Artifacts` (by guid) + `ArtifactDropped` event (new drops only).
- Tests: 17 pass (10 new in `tests/ArtifactTests.cs`). A throwaway test also resolved the real snapshot with the real db (2054/2054).
- NOT done: rule editor UI and persistence of rules, the green highlight / overlay toast, in-session upgrades, GOOD export (+ `location`).

### Artifacts: rule editor window (2026-12-21, same branch)

- `ArtifactsWindow` (title-bar button "Artifacts", not modal, one at a time): left = rule list + editor (name, set, slot, main stat, substat
  checkboxes, "at least N of them", min stars), right = owned artifacts matching the selected rule (green strip = Yes, amber = Maybe because of
  the hidden substat, "✔" marks the wanted substats, max 300 rows). A rule with no set/slot/main/substat shows a hint instead of everything.
  Slot -> allowed main stats; main stat is never offered as a substat (checked by driving the real window with UI Automation).
- Rules live in `AppSettings.Rules` (`settings.json`), saved on every edit (verified: hard kill + restart keeps the rule); not saved in `--feed` runs.
  `Inventory.ArtifactsChanged` refreshes the window on the login list and on every drop.
- Builder now keeps only the affix depots that real pieces use (248 of 350 rolls, exactly the 10 real substats; before, debug stats like
  ADD_HURT showed up) and throws if the number of substat kinds is outside 8..12.
- Dev flag `--artifacts` opens the window; with `--feed` it seeds one example rule. 18 tests pass.
- PITFALL: `Environment.GetFolderPath(ApplicationData)` ignores the `APPDATA` env var, so a test run with a fake APPDATA still writes the REAL
  `%APPDATA%\Rootlet\settings.json` (I wrote a test rule there once and removed it). To test persistence safely, copy and restore the file.
- Still NOT done: green highlight/toast in the overlay, in-session upgrades, GOOD export (+ `location`), README mention.

### Artifacts: pop-up (toast) over the game (2026-12-21, same branch)

- `ToastWindow` (separate from the materials overlay, so it works without it): transparent, topmost, click-through, no focus
  (`WindowStyles.Apply`, now shared with `OverlayWindow`), top centre of the main screen, 440 wide. Shown by `MainWindow.OnArtifactDrop` when a
  NEW drop (`Inventory.ArtifactDropped`, not the login list) fits a rule (`ArtifactData.BestMatch`: Yes beats Maybe). Drops that arrive together
  stack (max 4, newest at the bottom); fades out 8 s after the last one. Also shown when the Artifacts window is closed.
- On/off checkbox + "Test pop-up" button in the Artifacts window; `AppSettings.ArtifactToasts` (default true). "Test" ignores the checkbox.
- The match-row template moved to `Theme.xaml` (shared by the list and the pop-up).
- Verified with the real window (feed with 2 matching drops): both rows shown (green 3/3, amber 1/3 +hidden), centred (offset 0 px), ex-styles
  transparent + noactivate + toolwindow + topmost, not the foreground window, visible 8.5 s incl. fade. 20 tests pass.
- NOT verified: over the real game (borderless), with the checkbox OFF and a real drop (only the flag is read; "Test" bypasses it), on a
  multi-monitor setup (it uses the PRIMARY screen's work area, not the game's monitor). No sound (could be an option).

### Artifacts: GOOD export for Genshin Optimizer (2026-12-21, same branch)

- Button "Export for Genshin Optimizer" in the Artifacts window's title bar -> save dialog -> GOOD file (`format:"GOOD", version:3,
  source:"Rootlet"`, artifacts ONLY: we see no weapons/characters builds). `GoodExport.Build` (pure, tested) + `MainWindow.ExportGood`.
- Fields: setKey, slotKey, level, rarity, mainStatKey, location, lock, substats, `unactivatedSubstats` (the hidden 4th substat). Values as the
  game shows them: flat = whole number, percent = one decimal in percent units (4.7, not 0.047). Keys checked against GO's own lists
  (`libs/gi/consts` + `libs/gi/schema`, fetched from github.com/frzyc/genshin-optimizer, MIT): `GoKey(name)` = no accents/apostrophes/punctuation,
  PascalCase; all 63 GO set keys are produced by the 67 db set names (4 db sets are unknown to GO). The 63 set keys are copied into
  `GoodExport.SetKeys`: UPDATE THEM when GO adds a set. Why a list: GO does NOT reject an unknown setKey, it silently uses the FIRST set of its
  list (`zodEnumWithDefault`), so unknown sets and 1-2 star artifacts (GO supports 3-5) are skipped and reported in the confirmation message.
  An unknown `location` becomes "" in GO (harmless), so no character list is bundled. Travelers (ids 10000005/10000007) -> "Traveler".
- `location`: the avatar packet (`3249`) field 5 is a packed list of guids of what the avatar wears (artifacts + weapon). Verified on the
  real login: 25 avatars x exactly 5 artifacts, 125 distinct, none shared. The core sends it as `equip` per avatar; `Inventory.Equipped` maps guid -> avatar id.
- Verified on the real inventory (2042 exported + 13 low-star skipped): ZERO violations of GO's schema rules (keys, main stat vs slot, distinct
  substats, locations, 4 substats at +4 for 5-star), 114 artifacts located on 24 characters. NOT verified: an actual import into GO; the `lock`
  field (`6.3`) is still only "probably locked".
- LIMITATION (stated in the confirmation dialog): the export is the login list + new drops. Upgrades (level, new substats) and re-equipping done
  in-session are NOT tracked yet, so "real time" is only true for new drops until the upgrade/equip packets are found (needs a `--dump` capture
  while upgrading an artifact; the 12-17 logs have none: `6295`/`23648` that mention artifact guids are world entities / login data).
- Test pitfall: a save dialog automated with SendKeys saved under the dialog's default name in the user's last folder (`Documents\bruno`);
  moved to the scratchpad. Prefer a throwaway test that calls `GoodExport` directly over driving the dialog.

### Artifacts: hunting the upgrade / equip / lock / delete packets (2026-12-21, capture NOT done yet)

- `spike/artifact_hunt.py DIR` (read-only): finds the login snapshot by structure (no hard-coded command ids), then lists every later
  packet that mentions a known artifact guid or carries an artifact-looking item (`1 id, 2 guid, 6{1{1 level+1, 4 main, 5 rolls, 8 hidden}, 3 locked}`),
  with a per-guid timeline (level / roll count / hidden / locked). `--show CMD` raw-decodes those packets. Tested on the 12-17 Irminsul logs:
  snapshot found (2054 artifacts), timeline empty = no upgrade in that data (3249 = login equip list, 6295/23648 = login data + world entities, 21789 = drops).
- Capture protocol (needs admin, Rootlet app CLOSED, core started BEFORE the game): `core\target\release\rootlet-core.exe --dump dump\upgrade > dump\upgrade.jsonl`,
  log in, then ~10 s apart: (A) enhance a 5-star with fodder artifacts (+4: unlocks the hidden substat; fodder consumed = delete packet),
  (B) enhance another one that already has 4 substats (+4: roll on an existing substat), (C) lock then unlock one (checks the `6.3` flag),
  (D) move an artifact to another character (equip change). Then `python -I spike/artifact_hunt.py dump\upgrade`.
- Release core rebuilt 2026-12-21 (the exe in `core/target/release` was from 12-17, before artifacts/equip).

### Artifacts: upgrade / delete / equip / lock packets FOUND (2026-12-21, real capture, `--dump`)

- Capture lesson: the core only gets the session key if it runs BEFORE the game connects. A re-login or a start with the game already
  open gave `[diag] decoded commands: 4` forever (raw packets keep rising). Working recipe: close the game completely, start the core,
  then start the game. The core now prints `[diag] raw packets / decoded commands` to stderr every 10 s and `capture ended: ...` on error.
- **Upgrade = the same packet as a drop (`21789`)**, now with the full new state (level+1 in `6.1.1`, `6.1.2` = exp, rolls, hidden gone after the
  4th substat unlocks, `6.3` = locked). Seen: goblet +0 -> +4, 3 rolls + 1 hidden -> 4 rolls, locked. `6.3` IS "locked" (the game showed the lock icon).
  The app replaces the entry by guid; it only raises `ArtifactDropped` (pop-up) for a guid it did not know.
- **Fodder = `24623`**: field 13 = list of removed guids (all 13 were artifacts in the snapshot; `6313` is the enhance response with the same list + target
  in 13). Core emits `artifacts_removed`. Not proven for non-artifact items (the app ignores unknown guids).
- **Equip = `29234`**: field 5 = artifact guid, 14 = guid of the avatar that now wears it (a swap sends one packet per artifact; checked: artifact worn by avatar A
  at login -> B, and B's -> A). Core emits `{"type":"equip","guid","avatar"}` (avatar id via the login guid map); `Inventory.Equipped` is updated.
  Unequipping without a replacement was NOT seen. `2171` has the same data for one artifact (not used).
- **Lock = `29103`**: the packet has TWO field 6 (first = timestamp, last = artifact guid), `13: 1` = locked, absent = unlocked (3 packets seen: unlock, lock, unlock). An unlock ALSO sends `21789` with the full artifact and `6.3` absent, so the two agree (checked: same guid, +0 5-star with hidden substat, not locked).
- Headers: every payload starts with fields 3 (counter) and 6 (timestamp) of its own; read the LAST occurrence when a field number collides.
- Tests: 8 core, 26 app. NOT verified: the new core running in the real app (exe rebuild was blocked by the running capture core), a real in-app upgrade
  updating the Artifacts window / GOOD export, and these command ids after the next game patch (they change per patch: re-run `--dump` + `artifact_hunt.py`).

### UI: sidebar layout (2026-12-21)

- The main window (default 1060x760, min 900x600) now has a left sidebar (`NavLevelUp`, `NavArtifacts`, style `NavButton` in `Theme.xaml`) and a right-hand
  content area that switches pages: **Level Up** (character + goals on the left, materials on the right) and **Artifacts**. The status line is at the bottom of the window
  for both pages. `ArtifactsWindow` became `ArtifactsPage` (a `UserControl`, built the first time it is opened; its Export button is in the page header). About and
  Settings stay in the title bar. Dev flag `--artifacts` selects the Artifacts page. Checked by screenshot of both pages; 26 tests pass.

### Live item updates "not working": what it really was (2026-12-21)

- The core WAS emitting `item` lines (checked: Damaged Flint 16 -> 19 in a standalone run). I misread it twice:
  1. `core.exe > file.jsonl` in PowerShell buffers in 4 KB blocks, so short lines appear late. Test with a pipe or read the file after the core exits.
  2. `--dump` writes one file per command INSIDE the capture loop; in 3 of 5 captures the server stream died ~2 s after login (the large login messages
     26811/28546 were lost), so those dumps cannot prove that a packet is missing. Always compare raw vs decoded commands per direction before concluding anything.
- Probable cause of the real symptom ("materials did not load, worked after re-login"): pktmon missed one UDP segment during the login burst; the KCP layer in
  auto-artifactarium waits forever for it, so server packets keep arriving but no server command is decoded (client commands still are, so `decoded commands` keeps rising).
  NOT confirmed: pktmon only reports missed packets through the `log` crate and the core has no logger.
- Added: the core derives the direction from the UDP source port (`from_server`), prints `from server: N packets / M commands` in the `[diag]` line, and emits
  `{"type":"stalled"}` when server packets arrive but no server command was decoded for 20 s (and `{"type":"recovered"}`). `Inventory.Stalled` + a status message
  in the app. A false alarm is possible during a very quiet 20 s. 9 core tests, 27 app tests. NOT verified in the real game.
