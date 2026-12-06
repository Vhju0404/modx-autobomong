package manager

import (
	"fmt"
	"hteam/modx-autobomong/internal/launcher"
	"hteam/modx-autobomong/internal/loot"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/protocol"
	"hteam/modx-autobomong/internal/store"
	"html"
	"strings"
	"time"
)

func (m *Manager) handleTelemetry(accountID string, t protocol.TelemetryPayload) {
	if _, exists := m.store.GetAccountByID(accountID); !exists {
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{Cmd: "exit"})
		m.hub.Disconnect(accountID)
		return
	}
	normLoot := loot.NormalizeItems(t.Loot)
	skhCount := 0
	starCount := 0
	for _, it := range normLoot {
		if it.IsSKH {
			skhCount++
		} else if it.Stars > 0 {
			starCount++
		}
	}

	planet := "TĐ"
	switch t.Gender {
	case 1:
		planet = "NM"
	case 2:
		planet = "XD"
	}

	m.mu.Lock()
	rt := m.getOrCreateRuntimeLocked(accountID)
	prevState := rt.FSMState
	prevStatus := rt.StatusText
	prevMap := rt.MapName
	prevPriv := rt.InPrivateMap
	prevTitleName := rt.TitleName
	prevTitleExp := rt.TitleExpiryMs
	prevDailySig := fmt.Sprintf("%d|%d|%s|%v|%s", rt.CharID, rt.DailyRole, rt.DailyNeed, rt.DailyReady, rt.DailySpot)
	rt.Connected = true
	rt.Running = true
	rt.CharID = t.CharID
	rt.CharName = t.CharName
	rt.Gender = t.Gender
	rt.Planet = planet
	rt.MapID = t.MapID
	rt.MapName = t.MapName
	rt.ZoneID = t.ZoneID
	rt.ZonePlayers = t.ZonePlayers
	rt.ZoneMax = t.ZoneMax
	rt.CX = t.CX
	rt.CY = t.CY
	rt.InPrivateMap = t.InPrivateMap
	rt.TicketRemain = t.TicketRemain
	rt.LastExpSec = t.LastExpSec
	rt.HitsPerMin = t.HitsPerMin
	rt.TotalHits = t.TotalHits
	rt.TargetMob = t.TargetMob
	rt.ActiveSkill = t.ActiveSkill
	rt.HP = t.HP
	rt.HPMax = t.HPMax
	rt.MP = t.MP
	rt.MPMax = t.MPMax
	rt.Power = t.Power
	rt.Gold = t.Gold
	rt.Gem = t.Gem
	rt.GemLock = t.GemLock
	rt.TDLTMinutes = t.TDLTMinutes
	rt.HasTDLTActive = t.HasTDLTActive
	rt.HasLuckyGrass = t.HasLuckyGrass
	rt.IsNewMember = t.IsNewMember
	rt.MamRemain = t.MamRemain
	rt.LuckPercent = t.LuckPercent
	rt.LuckDetail = t.LuckDetail
	rt.TitleName = t.TitleName
	rt.TitleRemain = t.TitleRemain
	rt.TitleExpiryMs = t.TitleExpiryMs
	rt.BagUsed = t.BagUsed
	rt.BagMax = t.BagMax
	rt.BoxUsed = t.BoxUsed
	rt.BoxMax = t.BoxMax
	rt.FSMState = t.FSMState
	rt.StatusText = t.StatusText
	rt.Paused = t.Paused
	rt.BlackScreen = t.BlackScreen
	if t.ActiveProxy != "" {
		rt.ActiveProxy = t.ActiveProxy
	}
	rt.Loot = normLoot
	rt.SKHCount = skhCount
	rt.StarCount = starCount
	rt.DailyRole = t.DailyRole
	rt.DailyType = t.DailyType
	rt.DailyQuest = t.DailyQuest
	rt.DailyNeed = t.DailyNeed
	rt.DailyReady = t.DailyReady
	rt.DailySpot = t.DailySpot
	todayStr := time.Now().Format("2006-01-02")
	if rt.DailyCountDay != todayStr {
		rt.DailyCountDay = todayStr
		rt.DailyDoneCount = t.DailyDoneCount
		rt.DailyCancelCount = t.DailyCancelCount
	} else {
		if t.DailyDoneCount > rt.DailyDoneCount {
			rt.DailyDoneCount = t.DailyDoneCount
		}
		if t.DailyCancelCount > rt.DailyCancelCount {
			rt.DailyCancelCount = t.DailyCancelCount
		}
	}
	rt.DailyDoneDay = t.DailyDoneDay
	rt.DailyProgDone = t.DailyProgDone
	rt.DailyProgNeed = t.DailyProgNeed
	if sentPeer, ok := m.lastSentDailyPeer[accountID]; ok {
		rt.DailyPeer = sentPeer
	} else {
		rt.DailyPeer = t.DailyPeer
	}
	if sentCls, ok := m.lastSentDailyClients[accountID]; ok {
		rt.DailyClients = sentCls
	} else {
		rt.DailyClients = t.DailyClients
	}
	rt.LastHeartbeat = model.NowUnixMs()
	newDailySig := fmt.Sprintf("%d|%d|%s|%v|%s", rt.CharID, rt.DailyRole, rt.DailyNeed, rt.DailyReady, rt.DailySpot)
	dailyChanged := prevDailySig != newDailySig
	titleChanged := t.TitleExpiryMs > 0 && (t.TitleName != prevTitleName || t.TitleExpiryMs != prevTitleExp)
	if prevState != t.FSMState || prevStatus != t.StatusText || prevMap != t.MapName || prevPriv != t.InPrivateMap {
		locTag := t.MapName
		if t.InPrivateMap {
			locTag += " (Map Riêng)"
		} else if t.MapName != "" {
			locTag += fmt.Sprintf(" K%d", t.ZoneID)
		}
		appendAccHistoryLocked(rt, fmt.Sprintf("[%s] %s · %s", t.FSMState, t.StatusText, locTag))
	}

	m.mu.Unlock()

	if titleChanged {
		_ = m.store.UpdateAccountTitleInfo(accountID, t.TitleName, t.TitleExpiryMs)
	}
	if dailyChanged {
		go m.runDailyDispatch()
	}
	m.notifyUI()
}

func (m *Manager) handleEvent(accountID string, e protocol.EventPayload) {
	acc, hasAcc := m.store.GetAccountByID(accountID)
	if !hasAcc {
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{Cmd: "exit"})
		m.hub.Disconnect(accountID)
		return
	}
	uname := acc.Username
	cfg := m.store.GetSettings()

	switch e.Kind {
	case "box_full":
		_ = m.store.MarkAccountDone(accountID, true, "Full rương nhà")
		m.mu.Lock()
		delete(m.desiredRunning, accountID)
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.FSMState = "DONE"
		rt.StatusText = "Full rương nhà"
		appendAccHistoryLocked(rt, "[DONE] Rương nhà đã đầy — đánh dấu hoàn thành")
		m.mu.Unlock()
		m.addLog("LOOT", uname, "Rương nhà đã đầy — đánh dấu hoàn thành!")
		if cfg.TelegramEnabled && cfg.NotifyOnBoxFull {
			go m.telegram.Send(cfg.TelegramBotToken, cfg.TelegramChatID, "boxfull_"+accountID, 10*time.Minute,
				fmt.Sprintf("<b>[%s]</b>\n📦 <b>Full Rương Nhà!</b>\nAcc: <code>%s</code>\n%s",
					html.EscapeString(store.NotifyHeaderText()), html.EscapeString(uname), html.EscapeString(e.Message)))
		}
	case "low_gem":
		m.mu.Lock()
		appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[WARN] "+e.Message)
		m.mu.Unlock()
		m.addLog("WARN", uname, e.Message)
		if cfg.TelegramEnabled && cfg.NotifyOnLowGem {
			go m.telegram.Send(cfg.TelegramBotToken, cfg.TelegramChatID, "lowgem_"+accountID, 30*time.Minute,
				fmt.Sprintf("<b>[%s]</b>\n💎 <b>Sắp hết Ngọc!</b>\nAcc: <code>%s</code>\n%s",
					html.EscapeString(store.NotifyHeaderText()), html.EscapeString(uname), html.EscapeString(e.Message)))
		}
	case "daily_log":
		if e.Message != "" {
			m.mu.Lock()
			appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[BÒ MỘNG] "+e.Message)
			m.mu.Unlock()
			m.addLog("INFO", uname, "🐂 "+e.Message)
		}
	case "daily_quest_done":
		m.mu.Lock()
		appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[DONE] "+e.Message)
		m.mu.Unlock()
		m.addLog("LOOT", uname, "✅ "+e.Message)
	case "daily_day_done":
		parts := strings.Split(e.Message, "|")
		doneDate := time.Now().Format("2006-01-02")
		doneCnt := ""
		cancelCnt := ""
		endMode := "stand_still"
		if len(parts) >= 1 && strings.TrimSpace(parts[0]) != "" {
			doneDate = strings.TrimSpace(parts[0])
		}
		if len(parts) >= 2 {
			doneCnt = strings.TrimSpace(parts[1])
		}
		if len(parts) >= 3 {
			cancelCnt = strings.TrimSpace(parts[2])
		}
		if len(parts) >= 4 && strings.TrimSpace(parts[3]) != "" {
			endMode = strings.TrimSpace(parts[3])
		}
		_ = m.store.UpdateAccountDailyDoneDate(accountID, doneDate)
		m.mu.Lock()
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.DailyDoneDay = doneDate
		if endMode == "stop_rotate" {
			delete(m.desiredRunning, accountID)
			rt.FSMState = "DONE"
			rt.StatusText = "Hết NV Bò Mộng " + doneDate
			appendAccHistoryLocked(rt, "[DONE] Đã hoàn thành hết NV Bò Mộng ngày "+doneDate+" -> xoay acc")
		}
		m.mu.Unlock()
		if endMode == "stop_rotate" {
			_ = m.store.MarkAccountDone(accountID, true, "Xong NV Bò Mộng "+doneDate)
			go func() {
				select {
				case <-time.After(2200 * time.Millisecond):
					m.StopOne(accountID, "Hết NV Bò Mộng "+doneDate)
				case <-m.ctx.Done():
				}
			}()
		}
		m.addLog("LOOT", uname, "🏆 Hết NV Bò Mộng ngày "+doneDate+" ("+endMode+")")
		if cfg.TelegramEnabled && cfg.NotifyOnBoxFull {
			go m.telegram.Send(cfg.TelegramBotToken, cfg.TelegramChatID, "daydone_"+accountID+"_"+doneDate, 12*time.Hour,
				fmt.Sprintf("<b>[%s]</b>\n🏆 <b>Hoàn Thành Hết NV Bò Mộng!</b>\nAcc: <code>%s</code>\nNgày: <b>%s</b> (Xong: %s · Hủy: %s)",
					html.EscapeString(store.NotifyHeaderText()), html.EscapeString(uname),
					html.EscapeString(doneDate), html.EscapeString(doneCnt), html.EscapeString(cancelCnt)))
		}
	case "stuck":
		m.mu.Lock()
		appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[STUCK] "+e.Message)
		m.mu.Unlock()
		m.addLog("WARN", uname, "Chống kẹt: "+e.Message)
		if cfg.TelegramEnabled && cfg.NotifyOnLowGem {
			go m.telegram.Send(cfg.TelegramBotToken, cfg.TelegramChatID, "stuck_"+accountID, 15*time.Minute,
				fmt.Sprintf("<b>[%s]</b>\n⚠️ <b>Cảnh Báo Chống Kẹt</b>\nAcc: <code>%s</code>\n%s",
					html.EscapeString(store.NotifyHeaderText()), html.EscapeString(uname), html.EscapeString(e.Message)))
		}
	case "login_status":
		m.mu.Lock()
		rt := m.getOrCreateRuntimeLocked(accountID)
		if rt.FSMState != "DONE" && rt.FSMState != "ERROR" {
			rt.FSMState = "LOGIN"
			rt.StatusText = e.Message
		}
		rt.LastHeartbeat = model.NowUnixMs()
		if e.Message != "" {
			appendAccHistoryLocked(rt, "[LOGIN] "+e.Message)
		}
		m.mu.Unlock()
		if e.Message != "" {
			m.addLog("WARN", uname, e.Message)
		}
	case "login_heartbeat":
		m.mu.Lock()
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.LastHeartbeat = model.NowUnixMs()
		if rt.FSMState != "DONE" && rt.FSMState != "ERROR" {
			rt.FSMState = "LOGIN"
			if e.Message != "" {
				rt.StatusText = e.Message
			}
		}
		m.mu.Unlock()
	case "title_acquired":
		m.mu.Lock()
		appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[TITLE] "+e.Message)
		m.mu.Unlock()
		m.addLog("LOOT", uname, "🏅 "+e.Message)
	case "maint_notice":
		if e.Message != "" {
			m.mu.Lock()
			appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[MAINT] "+e.Message)
			m.mu.Unlock()
			m.addLog("WARN", uname, "📢 Server thông báo bảo trì: "+e.Message+" → tiếp tục farm tới mốc ≤ 1 phút!")
		}
	case "server_maintenance":
		// Server báo còn <= 1 phút bảo trì HOẶC đang bảo trì -> đóng hết tab ngay (không cộng Circuit Breaker), tự dò bắt tay NRO mỗi 60s!
		rawMsg := strings.TrimSpace(e.Message)
		isImminent := strings.HasPrefix(rawMsg, "imminent|")
		dispMsg := strings.TrimPrefix(rawMsg, "imminent|")
		waitBeforeProbe := 60 * time.Second
		reasonText := "Server đang bảo trì — tự dò bắt tay NRO mỗi 60s"
		if isImminent {
			// Server vừa báo còn <= 1 phút nữa mới tắt -> chờ 2 phút cho server sập hẳn rồi mới bắt đầu dò mỗi 60s
			waitBeforeProbe = 2 * time.Minute
			reasonText = "Server bảo trì (≤ 1p) — đã đóng tab, bắt đầu dò mỗi 60s sau 2p"
		}
		m.mu.Lock()
		appendAccHistoryLocked(m.getOrCreateRuntimeLocked(accountID), "[MAINT] "+dispMsg)
		alreadyDyn := m.dynamicMaintActive
		m.dynamicMaintActive = true
		m.inMaintenance = true
		m.dynamicMaintUntil = time.Now().Add(waitBeforeProbe)
		m.lastMaintProbeAt = time.Time{}
		m.maintReason = reasonText
		m.mu.Unlock()
		if !alreadyDyn {
			if isImminent {
				m.addLog("WARN", uname, "⏰ Server báo bảo trì còn ≤ 1 phút ("+dispMsg+") → tự đóng toàn bộ tab nghỉ, bắt đầu dò bắt tay NRO mỗi 60s sau 2 phút!")
			} else {
				m.addLog("WARN", uname, "🌙 Server đang bảo trì ("+dispMsg+") → tự đóng toàn bộ tab cho VPS nghỉ, dò bắt tay NRO mỗi 60s!")
			}
			go m.stopAllTabsInternal("Server bảo trì (tự dò mở lại mỗi 60s)", true)
		}
	case "fatal_error":
		reason := strings.TrimSpace(e.Message)
		if reason == "" {
			reason = "Lỗi đăng nhập nghiêm trọng (sai mật khẩu / khóa acc)"
		}
		m.mu.Lock()
		delete(m.desiredRunning, accountID)
		m.fatalErrors[accountID] = reason
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.FSMState = "ERROR"
		rt.LastError = reason
		rt.StatusText = reason
		appendAccHistoryLocked(rt, "[ERROR] "+reason)
		m.mu.Unlock()
		m.addLog("ERROR", uname, "Dừng auto-relog: "+reason)
		if cfg.TelegramEnabled {
			go m.telegram.Send(cfg.TelegramBotToken, cfg.TelegramChatID, "fatal_"+accountID, 30*time.Minute,
				fmt.Sprintf("<b>[%s]</b>\n⛔ <b>Lỗi Đăng Nhập (Đã dừng tự relog)</b>\nAcc: <code>%s</code>\nLý do: %s",
					html.EscapeString(store.NotifyHeaderText()), html.EscapeString(uname), html.EscapeString(reason)))
		}
		go func() {
			time.Sleep(1500 * time.Millisecond)
			m.StopOne(accountID, reason)
		}()
	default:
		if e.Message != "" {
			m.addLog("INFO", uname, e.Message)
		}
	}
	m.notifyUI()
}

func (m *Manager) handleDisconnect(accountID string) {
	_, exists := m.store.GetAccountByID(accountID)
	m.mu.Lock()
	if !exists {
		delete(m.runtimes, accountID)
		delete(m.desiredRunning, accountID)
		delete(m.restartTimes, accountID)
		delete(m.fatalErrors, accountID)
		delete(m.knownLootCounts, accountID)
		delete(m.lastSentDailyPeer, accountID)
		delete(m.lastSentDailyClients, accountID)
	} else if rt, ok := m.runtimes[accountID]; ok {
		rt.Connected = false
		rt.DailyReady = false
		delete(m.lastSentDailyPeer, accountID)
		delete(m.lastSentDailyClients, accountID)
		if (m.isSwarmPID(rt.PID) && !m.swarm.IsAccountActive(accountID)) || !launcher.IsProcessAlive(rt.PID) {
			rt.Running = false
			rt.PID = 0
			rt.HWND = 0
			if rt.FSMState != "DONE" {
				rt.FSMState = "IDLE"
				rt.StatusText = "Đã ngắt kết nối"
			}
		}
	}
	m.mu.Unlock()
	go m.runDailyDispatch()
	m.notifyUI()
}
