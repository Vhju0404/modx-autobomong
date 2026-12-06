# Spec: MOD X · H TEAM — Auto Nhiệm Vụ Bò Mộng v2.5.0 (Clean-Room Hybrid)

## 1. Provenance & Target Architecture
- **Clean-room stack (100% zero legacy 32-bit client / zero third-party skeletons):**
  - **Control Plane:** Go QLTK (`ModX_HTeam_AutoBoMong.exe`), Web UI `127.0.0.1:20289`, NDJSON Hub `127.0.0.1:20288`, `DailyDispatcher` 1-N pairing across same server, Tray 24/7, Watchdog, Smart Maintenance, Captcha Solver, Telegram Bot.
  - **Mode 1 (`👁 Chạy hiện tab`):** `.NET 10` Win32 `game\NroClient250.exe` (based on `nro-client-v250-base`) with `Mod\Daily\*` plugin, `--stdin-launch` JSON credential handoff (`extra.customIpc = "1"`), zero credentials on CLI.
  - **Mode 2 (`👻 Chạy ẩn tab`):** Single Rust Tokio IOCP multi-session process `game\nro-swarm.exe --daemon --assets <resDir>` handling hundreds of accounts (~1 MB RAM/acc, 0 windows, 0 GDI).
  - **UI Run Picker Modal:** Clicking Run opens `[1] 👁 Chạy hiện tab` vs `[2] 👻 Chạy ẩn tab (Siêu nhẹ)` — applies to both individual/bulk run and Auto Rotate mode.

## 2. Wire Protocol & Handshake Contract
- Hub listens on `127.0.0.1:20288` (NDJSON).
- Client -> Hub:
  - `hello`: `{"type":"hello","account_id","username","pid","sig"}` where `sig = fnv64a("MOD X:H TEAM:HX9#2026!HTEAM@MODX:C:" + account_id)`.
  - `telemetry`: wrapped `{"type":"telemetry","account_id","username","payload":{...}}` containing all `TelemetryPayload` fields including `daily_role`, `daily_type`, `daily_quest`, `daily_need`, `daily_ready`, `daily_spot`, `daily_done_count`, `daily_cancel_count`, `daily_done_day`, `daily_prog_done`, `daily_prog_need`, `daily_peer`, `daily_clients`.
  - `event`: `daily_log`, `daily_quest_done`, `daily_day_done` (`YYYY-MM-DD|done|cancel|endMode`), `login_status`, `login_heartbeat`, `maint_notice`, `server_maintenance`, `fatal_error`, `stuck`.
  - `captcha`: `{"type":"captcha","account_id","username","payload":{"request_id","image_b64","hint"}}`.
- Hub -> Client (`ServerCmd{cmd, data}`):
  - `session_sync`, `profile_update`, `daily_account_sync` (`daily_role`, `daily_done_date`), `daily_dispatch` (`peer`: `"map|zone|charId|name"`, `clients`: `"cid1,cid2"`), `set_privacy`, `pause`, `resume`, `switch_zone`, `force_sell`, `toggle_black_screen`, `toggle_mob_graphics`, `toggle_char_graphics`, `toggle_inventory_mode`, `toggle_fast_attack`, `captcha_answer`, `trim_memory`, `exit`.

## 3. Core FSM (3 Roles & 4 Quest Types)
- **Roles:**
  - `0 = Quest` (`ROLE_QUEST`): Go to Map 47 (Rừng Karin), talk to NPC 17 (Bò Mộng), open `Nhiệm vụ hàng ngày`, pick configured level (`0=Dễ`, `1=Khó`, `2=Siêu khó`) or `Chi tiết nhiệm vụ`, classify server text (`thief` > `mob` > `gold` > `kill`), cancel disabled/locked-map quests (with burst guard: 4 cancels/15s -> 30s backoff), claim reward on completion, mark `S_DAYDONE` on daily limit (`daily_day_done`), reset automatically at 00:00 local date.
  - `1 = Gold Helper` (`ROLE_GOLD`): Travel to configured wait map/zone (`DailyWaitMapMode`/`DailyWaitZoneId`), announce `daily_ready=true`, `daily_spot="map|zone"`, perform controlled self-drop gold flow when paired client is present (or always if `!DailyWaitOnlyWhenClient`), auto-detect no-drop servers (`super1`/`super2`/`super3` or 2 consecutive drops yielding 0 gold), stand down if gold < 50k.
  - `2 = Clone Helper` (`ROLE_CLONE`): Travel to wait map/zone, enable black flag (`cFlag=8` via `getFlag(1,8)`), announce `daily_ready=true` and `daily_spot`, revive and return cleanly after defeat.
- **4 Quest Types:**
  1. `mob`: Parse mob template + map from server text against live `arrMobTemplate`/`TileMap.mapNames` + 67-entry MobDb fallback; verify map unlock by `ctaskId` (Nappa `>=22`, Future `>=25`, Cold `>30`); navigate, pick quiet zone, farm matching mob template, switch zone via `openUIZone` (`cmd 29`) if no mob alive for `DailyNoMobSwitchSec`.
  2. `gold`: 3 modes (`0=SelfDrop`, `1=GoldHelper via daily_dispatch` with 30s/45s fallback, `2=MobFarmGold`), auto-fallback to `MobFarmGold` when low gold or no-drop server, smart item-pickup dedup/cooldown.
  3. `kill`: Wait for `daily_dispatch` Clone peer (45s timeout -> cancel), travel to peer map/zone, enable black flag (`cFlag=8`), attack Clone target (`sendPlayerAttack` / `attack_char`), wait 60s timeout if Clone missing.
  4. `thief`: Scan configured maps (`DailyThiefMaps`, default `84, 5` prioritizing 84), query `openUIZone` (`cmd 29`) and sort populated zones descending, attack negative-charID NPCs matching `"trom"`/`"thief"`, KI refill at home (`pickItem(-1)` + magic tree) when MP < 5% and beans == 0.
- **Safety & Watchdogs:**
  - NPC stuck watchdog (`DailyNpcStuckSec`), quest max duration (`DailyMaxMinutes`), lag-rest backoff (3 zero-damage hits or revive > 12s -> exponential rest), safe death wait (`DailyDeadWaitSec`) + revive/returnTown, post-revive 2s settle, `isSwarmPID` guards in Go manager so killing/stopping 1 headless account never kills shared `nro-swarm.exe`.

## 4. Verification Gates
- Tier 1: `.NET 10 --selftest | Out-Host` (`MODKIT_SELFTEST: ALL PASS`, `RC=0`), `cargo test` (MobDb, Vietnamese fold, quest classifier, fraction/gold parser, FSM transitions), `go test -count=1 ./...`, `node --check frontend/js/*.js`.
- Tier 2: Build 3 EXEs (`ModX_HTeam_AutoBoMong.exe`, `NroClient250.exe`, `nro-swarm.exe`) with zero path leaks; 6-gate clean-room source + 3-EXE binary scan = 0 hits; ZIP (`ModX_HTeam_AutoBoMong_v250_Public.zip`) `SENSITIVE=0`.
- Tier 3: Live TeaMobi read-only smoke test (`live_smoke`) verifying real TCP handshake, login, map/zone/HP/power telemetry (`LIVE_SMOKE_OK`).
