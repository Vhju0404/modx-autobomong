package manager

import (
	"fmt"
	"hteam/modx-autobomong/internal/launcher"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/protocol"
	"hteam/modx-autobomong/internal/store"
	"time"
)

// --- Supervisor Loop (Watchdog + Auto Rotation + Maintenance Window) ---

func (m *Manager) supervisorLoop() {
	ticker := time.NewTicker(2 * time.Second)
	defer ticker.Stop()

	for {
		select {
		case <-m.ctx.Done():
			return
		case <-ticker.C:
			m.tickSupervisor()
		}
	}
}

func (m *Manager) tickSupervisor() {
	if !store.RuntimeIntegrityOK() {
		m.stopAllTabsInternal("Phát hiện bản cài đặt bị chỉnh sửa", false)
		return
	}
	cfg := m.store.GetSettings()
	launcher.CloseCrashDialogs()
	nowTime := time.Now()

	// 0. Tự mở khóa Done cho acc đã hết NV Bò Mộng ngày hôm qua khi bước sang ngày mới (treo 24/7!)
	todayStr := nowTime.Format("2006-01-02")
	unlockedAny := false
	m.mu.Lock()
	for _, rt := range m.runtimes {
		if rt.DailyCountDay != "" && rt.DailyCountDay != todayStr {
			rt.DailyCountDay = todayStr
			rt.DailyDoneCount = 0
			rt.DailyCancelCount = 0
			rt.DailyProgDone = 0
			rt.DailyProgNeed = 0
		}
	}
	m.mu.Unlock()
	for _, a := range m.store.GetAccounts() {
		if a.DailyDoneDate != "" && a.DailyDoneDate != todayStr {
			if a.Done {
				_ = m.store.MarkAccountDone(a.ID, false, "")
			}
			_ = m.store.UpdateAccountDailyDoneDate(a.ID, "")
			m.mu.Lock()
			if rt, ok := m.runtimes[a.ID]; ok {
				rt.DailyDoneDay = ""
				rt.DailyDoneCount = 0
				rt.DailyCancelCount = 0
				rt.DailyProgDone = 0
				rt.DailyProgNeed = 0
				if !rt.Running && rt.FSMState == "DONE" {
					rt.FSMState = "IDLE"
					rt.StatusText = "Sang ngày mới — sẵn sàng làm NV"
				}
			}
			m.mu.Unlock()
			if m.hub.IsConnected(a.ID) {
				_ = m.hub.SendTo(a.ID, protocol.ServerCmd{
					Cmd: "daily_account_sync",
					Data: map[string]interface{}{
						"daily_role":      a.DailyRole,
						"daily_done_date": "",
					},
				})
			}
			m.addLog("INFO", a.Username, "🌅 Sang ngày mới "+todayStr+" → tự mở khóa chạy lại NV Bò Mộng!")
			unlockedAny = true
		} else if !a.Done && a.DailyRole == 0 && a.DailyDoneDate == todayStr {
			if prof, ok := m.store.GetProfileByID(a.ProfileID); ok && prof.DailyEnabled && prof.DailyOnDayDone == "stop_rotate" {
				_ = m.store.MarkAccountDone(a.ID, true, "Xong NV Bò Mộng "+todayStr)
				m.mu.Lock()
				delete(m.desiredRunning, a.ID)
				m.mu.Unlock()
				unlockedAny = true
			}
		}
	}
	if unlockedAny {
		m.notifyUI()
	}
	m.runDailyDispatch()

	// 0.5. Kiểm tra Lịch Khung Giờ Chạy Tự Chọn (nhiều ca trong ngày)
	outsideSched := cfg.ScheduleEnabled && len(cfg.ScheduleWindows) > 0 && !IsInAnyTimeWindow(nowTime, cfg.ScheduleWindows)
	m.mu.Lock()
	prevOutSched := m.outsideSchedule
	m.outsideSchedule = outsideSched
	if outsideSched {
		m.maintReason = "Nghỉ ngoài khung giờ ca chạy"
	} else if prevOutSched && !m.inMaintenance {
		m.maintReason = ""
	}
	m.mu.Unlock()

	if outsideSched {
		if !prevOutSched {
			m.addLog("INFO", "SYSTEM", "Hết ca chạy theo khung giờ → tự đóng toàn bộ tab nghỉ & xả RAM (chờ ca kế tiếp)!")
			m.stopAllTabsInternal("Nghỉ ngoài khung giờ chơi", true)
			m.notifyUI()
		}
		return
	} else if prevOutSched {
		m.addLog("INFO", "SYSTEM", "⏰ Đến khung giờ ca chạy → tự động mở lại dàn acc!")
		m.notifyUI()
	}

	// 1. Bảo trì thông minh (khung định kỳ + bảo trì đột xuất + tự dò cổng TCP mỗi 60s trước khi mở lại)
	inSchedMaint := cfg.MaintenanceEnabled && isInTimeWindow(nowTime, cfg.MaintenanceStart, cfg.MaintenanceEnd)
	m.mu.Lock()
	prevMaint := m.inMaintenance
	dynActive := m.dynamicMaintActive
	dynUntil := m.dynamicMaintUntil
	lastProbe := m.lastMaintProbeAt
	m.mu.Unlock()

	if inSchedMaint {
		m.mu.Lock()
		m.inMaintenance = true
		m.maintReason = fmt.Sprintf("Nghỉ bảo trì định kỳ (%s–%s)", cfg.MaintenanceStart, cfg.MaintenanceEnd)
		m.mu.Unlock()
		if !prevMaint {
			m.addLog("WARN", "SYSTEM", fmt.Sprintf("Vào khung giờ nghỉ bảo trì (%s–%s) → tạm đóng tab xả RAM (hết giờ tự dò cổng mở lại)!", cfg.MaintenanceStart, cfg.MaintenanceEnd))
			m.stopAllTabsInternal("Nghỉ khung giờ bảo trì", true)
			m.notifyUI()
		}
		return
	}

	// Vừa hết khung bảo trì định kỳ hoặc đang trong trạng thái bảo trì đột xuất -> dò cổng TCP server NRO trước khi bung tab!
	if dynActive || prevMaint {
		if dynActive && nowTime.Before(dynUntil) {
			return
		}
		if prevMaint && !dynActive {
			// Vừa kết thúc khung giờ bảo trì định kỳ -> dò cổng ngay lập tức
			lastProbe = time.Time{}
		}
		if nowTime.Sub(lastProbe) < 60*time.Second {
			return
		}
		m.mu.Lock()
		m.lastMaintProbeAt = nowTime
		m.mu.Unlock()

		if !m.probeAnyServerPort() {
			m.mu.Lock()
			m.inMaintenance = true
			m.dynamicMaintActive = true
			m.maintReason = "Server NRO chưa mở (đã dò bắt tay) — thử lại sau 60s"
			m.mu.Unlock()
			m.addLog("WARN", "SYSTEM", "Dò bắt tay server NRO chưa mở → đợi tiếp 60s...")
			m.notifyUI()
			return
		}

		m.mu.Lock()
		m.inMaintenance = false
		m.dynamicMaintActive = false
		m.maintReason = ""
		m.mu.Unlock()
		m.addLog("INFO", "SYSTEM", "✅ Server NRO đã mở lại & bắt tay thành công → tự động bung lại dàn acc!")
		m.notifyUI()
	}

	// 2. Watchdog kiểm tra PID sống/chết, treo cửa sổ, timeout kết nối Socket & giám sát RAM 3 chốt chặn
	now := model.NowUnixMs()
	startupTimeoutMs := int64(cfg.StartupTimeoutSec) * 1000
	if startupTimeoutMs < 20000 {
		startupTimeoutMs = 45000
	}

	m.mu.Lock()
	shouldSampleRam := nowTime.Sub(m.lastRamSampleAt) >= 10*time.Second
	if shouldSampleRam {
		m.lastRamSampleAt = nowTime
	}
	m.mu.Unlock()

	var deadOrHung []string
	var exitedUnexpectedly []string
	var ramTrimTargets []struct {
		id  string
		pid int
		mb  int
	}
	var ramSoftRestartTargets []struct {
		id string
		mb int
	}
	var headlessTrimPIDs []int
	validAccs := make(map[string]bool)
	for _, a := range m.store.GetAccounts() {
		validAccs[a.ID] = true
	}
	m.mu.Lock()
	for id, rt := range m.runtimes {
		if !validAccs[id] {
			delete(m.runtimes, id)
			delete(m.desiredRunning, id)
			delete(m.restartTimes, id)
			delete(m.fatalErrors, id)
			delete(m.knownLootCounts, id)
			delete(m.ramHighSince, id)
			delete(m.ramLastTrimAt, id)
			delete(m.headlessLastTrimAt, id)
			delete(m.launchModeOverride, id)
			delete(m.launching, id)
			continue
		}
		if !rt.Running {
			rt.RamMB = 0
			delete(m.ramHighSince, id)
			continue
		}
		if rt.PID > 0 && ((m.isSwarmPID(rt.PID) && !m.swarm.IsAccountActive(id)) || !launcher.IsProcessAlive(rt.PID)) {
			rt.Running = false
			rt.Connected = false
			rt.DailyReady = false
			rt.DailyPeer = ""
			rt.DailyClients = ""
			rt.PID = 0
			rt.HWND = 0
			rt.RamMB = 0
			delete(m.ramHighSince, id)
			delete(m.lastSentDailyPeer, id)
			delete(m.lastSentDailyClients, id)
			if rt.FSMState == "DONE" {
				delete(m.desiredRunning, id)
			} else if rt.FSMState != "ERROR" {
				rt.FSMState = "IDLE"
				if m.desiredRunning[id] {
					rt.StatusText = "Tab vừa thoát — Watchdog chuẩn bị mở lại..."
					exitedUnexpectedly = append(exitedUnexpectedly, id)
				} else {
					rt.StatusText = "Tiến trình đã thoát"
				}
			}
			continue
		}
		// Kẹt lúc mới mở quá lâu không nối được socket
		if !rt.Connected && now-rt.StartedAt > startupTimeoutMs {
			deadOrHung = append(deadOrHung, id)
			continue
		}
		// Treo cửa sổ Win32 (bỏ qua với tab Headless không có cửa sổ)
		if !rt.Headless && rt.HWND != 0 && launcher.IsWindowHung(rt.HWND) && now-rt.LastHeartbeat > 25000 {
			deadOrHung = append(deadOrHung, id)
			continue
		}
		// Mất nhịp tim quá 75s
		if rt.Connected && now-rt.LastHeartbeat > 75000 {
			deadOrHung = append(deadOrHung, id)
			continue
		}

		// Trim nhẹ WorkingSet mỗi 90s cho tab Headless (tránh spam pagefile SSD, giữ RAM thực ~10-25MB)
		if rt.Headless && rt.Connected && rt.PID > 0 && !m.isSwarmPID(rt.PID) && now-rt.StartedAt > 15000 {
			if lastT := m.headlessLastTrimAt[id]; lastT.IsZero() || nowTime.Sub(lastT) >= 90*time.Second {
				m.headlessLastTrimAt[id] = nowTime
				headlessTrimPIDs = append(headlessTrimPIDs, rt.PID)
			}
		}

		// Giám sát RAM thật (psapi.dll) + 3 chốt chặn chống tắt oan
		if shouldSampleRam && rt.PID > 0 {
			if m.isSwarmPID(rt.PID) {
				mb := launcher.GetProcessMemoryMB(rt.PID)
				act := m.swarm.ActiveCount()
				if act < 1 {
					act = 1
				}
				if mb > 0 {
					perAcc := mb / act
					if perAcc < 1 {
						perAcc = 1
					}
					rt.RamMB = perAcc
				}
				continue
			}
			mb := launcher.GetProcessMemoryMB(rt.PID)
			if mb > 0 {
				rt.RamMB = mb
			}
			if cfg.MaxTabRamMB > 0 && rt.Connected {
				if rt.RamMB >= cfg.MaxTabRamMB {
					since, tracking := m.ramHighSince[id]
					if !tracking {
						m.ramHighSince[id] = nowTime
						since = nowTime
					}
					lastTrim := m.ramLastTrimAt[id]
					if nowTime.Sub(since) >= 3*time.Minute && !lastTrim.IsZero() && nowTime.Sub(lastTrim) >= 60*time.Second {
						// Chốt 2 (vượt ngưỡng liên tục >= 3p) + Chốt 3 (CHỈ restart khi đang FARM yên ổn, cấm cắt STORE/SELL/BUFF/TRAVEL!)
						if rt.FSMState == "FARM" {
							delete(m.ramHighSince, id)
							ramSoftRestartTargets = append(ramSoftRestartTargets, struct {
								id string
								mb int
							}{id: id, mb: rt.RamMB})
						}
					} else if nowTime.Sub(lastTrim) >= 90*time.Second {
						// Chốt 1: Thử xả RAM nhẹ trước (GC + Win32 EmptyWorkingSet)
						m.ramLastTrimAt[id] = nowTime
						ramTrimTargets = append(ramTrimTargets, struct {
							id  string
							pid int
							mb  int
						}{id: id, pid: rt.PID, mb: rt.RamMB})
					}
				} else if rt.RamMB < cfg.MaxTabRamMB-20 {
					delete(m.ramHighSince, id)
				}
			}
		}
	}
	m.mu.Unlock()

	for _, pid := range headlessTrimPIDs {
		launcher.TrimProcessWorkingSet(pid)
	}

	for _, t := range ramTrimTargets {
		_ = m.hub.SendTo(t.id, protocol.ServerCmd{Cmd: "trim_memory"})
		launcher.TrimProcessWorkingSet(t.pid)
		if acc, ok := m.store.GetAccountByID(t.id); ok {
			m.addLog("INFO", acc.Username, fmt.Sprintf("🧹 RAM đạt %dMB (>= %dMB) → đã xả rác nhẹ (chờ 60–90s đo lại)", t.mb, cfg.MaxTabRamMB))
		}
	}

	for _, t := range ramSoftRestartTargets {
		if acc, ok := m.store.GetAccountByID(t.id); ok {
			m.addLog("WARN", acc.Username, fmt.Sprintf("♻️ RAM %dMB vượt ngưỡng liên tục > 3 phút lúc FARM → restart mềm xả sạch 100%% RAM!", t.mb))
		}
		// Không gọi recordRestart -> không bao giờ làm bật Circuit Breaker!
		m.stopOneInternal(t.id, fmt.Sprintf("Restart mềm xả RAM (%dMB)", t.mb), true)
	}

	for _, id := range exitedUnexpectedly {
		m.recordRestart(id)
		if acc, ok := m.store.GetAccountByID(id); ok {
			m.addLog("WARN", acc.Username, "Phát hiện tab tự thoát / crash → Watchdog 24/7 sẽ mở lại!")
		}
		m.notifyUI()
	}

	for _, id := range deadOrHung {
		m.recordRestart(id)
		m.stopOneInternal(id, "Watchdog diệt tab treo / mất nhịp tim (sẽ mở lại)", true)
	}

	// 2.5. Watchdog 24/7 Auto-Reopen: mọi tab người dùng đã bấm Chạy mà bị tắt/lag/crash sẽ TỰ ĐỘNG MỞ LẠI!
	m.mu.RLock()
	canLaunchNow := !time.Now().Before(m.nextLaunchAt)
	desiredIDs := make([]string, 0, len(m.desiredRunning))
	for id, want := range m.desiredRunning {
		if want {
			desiredIDs = append(desiredIDs, id)
		}
	}
	m.mu.RUnlock()

	if canLaunchNow && len(desiredIDs) > 0 {
		for _, id := range desiredIDs {
			acc, exists := m.store.GetAccountByID(id)
			if !exists || acc.Done {
				m.mu.Lock()
				delete(m.desiredRunning, id)
				m.mu.Unlock()
				continue
			}
			m.mu.RLock()
			rt, ok := m.runtimes[id]
			isRunning := (ok && rt.Running) || m.launching[id]
			fatalReason, isFatal := m.fatalErrors[id]
			m.mu.RUnlock()
			if isRunning {
				continue
			}
			if isFatal {
				m.mu.Lock()
				delete(m.desiredRunning, id)
				r := m.getOrCreateRuntimeLocked(id)
				r.FSMState = "ERROR"
				r.LastError = fatalReason
				r.StatusText = fatalReason
				m.mu.Unlock()
				continue
			}
			if m.isCircuitOpen(id, cfg.MaxRestarts10Min) {
				m.mu.Lock()
				delete(m.desiredRunning, id)
				r := m.getOrCreateRuntimeLocked(id)
				r.FSMState = "ERROR"
				r.LastError = fmt.Sprintf("Tạm ngưng (tự mở lại quá %d lần/10p)", cfg.MaxRestarts10Min)
				r.StatusText = r.LastError
				m.mu.Unlock()
				m.addLog("ERROR", acc.Username, "Circuit breaker kích hoạt — dừng mở lại để tránh spam")
				m.notifyUI()
				continue
			}

			m.addLog("INFO", acc.Username, "🔄 Watchdog 24/7 tự mở lại tab...")
			if err := m.StartOne(id); err == nil {
				delay := randomDelayMs(cfg.LoginDelayMinMs, cfg.LoginDelayMaxMs)
				m.mu.Lock()
				m.nextLaunchAt = time.Now().Add(delay)
				m.mu.Unlock()
				if cfg.AutoArrangeGrid {
					go func() {
						time.Sleep(1200 * time.Millisecond)
						m.ArrangeAllWindows()
					}()
				}
			}
			return
		}
	}

	// 3. Nếu đang bật AutoRunning -> tự xoay vòng giữ đủ MaxTabs (có giãn nhịp jitter & Circuit Breaker)
	if !m.IsAutoRunning() {
		return
	}
	m.mu.RLock()
	if time.Now().Before(m.nextLaunchAt) {
		m.mu.RUnlock()
		return
	}
	runningCount := 0
	for _, rt := range m.runtimes {
		if rt.Running {
			runningCount++
		}
	}
	m.mu.RUnlock()

	if runningCount >= cfg.MaxTabs {
		return
	}

	accs := m.store.GetAccounts()
	for _, acc := range accs {
		if acc.Done {
			continue
		}
		m.mu.RLock()
		rt, exists := m.runtimes[acc.ID]
		isRunning := (exists && rt.Running) || m.launching[acc.ID]
		m.mu.RUnlock()
		if isRunning {
			continue
		}
		// Nếu acc dính lỗi đăng nhập chí mạng (sai mật khẩu / bị khóa) -> không tự mở lại
		m.mu.RLock()
		fatalReason, isFatal := m.fatalErrors[acc.ID]
		m.mu.RUnlock()
		if isFatal {
			m.mu.Lock()
			r := m.getOrCreateRuntimeLocked(acc.ID)
			r.FSMState = "ERROR"
			r.LastError = fatalReason
			r.StatusText = fatalReason
			m.mu.Unlock()
			continue
		}
		// Circuit breaker: quá MaxRestarts10Min lần trong 10 phút -> bỏ qua + báo lỗi đỏ
		if m.isCircuitOpen(acc.ID, cfg.MaxRestarts10Min) {
			m.mu.Lock()
			r := m.getOrCreateRuntimeLocked(acc.ID)
			r.FSMState = "ERROR"
			r.LastError = "Tạm ngưng (restart liên tiếp quá ngưỡng)"
			r.StatusText = r.LastError
			m.mu.Unlock()
			continue
		}

		// Mở đúng 1 tab mỗi nhịp để đảm bảo giãn cách jitter
		if err := m.StartOne(acc.ID); err == nil {
			delay := randomDelayMs(cfg.LoginDelayMinMs, cfg.LoginDelayMaxMs)
			m.mu.Lock()
			m.nextLaunchAt = time.Now().Add(delay)
			m.mu.Unlock()
			if cfg.AutoArrangeGrid {
				go func() {
					time.Sleep(1200 * time.Millisecond)
					m.ArrangeAllWindows()
				}()
			}
		}
		break
	}
}
