package manager

import (
	"fmt"
	"hteam/modx-autobomong/internal/loot"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/proxy"
	"hteam/modx-autobomong/internal/store"
	"strings"
	"time"
)

// GetAccountRows trả danh sách đầy đủ Account + Runtime + Server/Profile/Proxy label cho bảng QLTK.
func (m *Manager) GetAccountRows() []model.AccountRow {
	accs := m.store.GetAccounts()
	servers := m.store.GetServers()
	profiles := m.store.GetProfiles()
	proxies := m.store.GetProxies()
	cfg := m.store.GetSettings()

	svMap := make(map[string]string, len(servers))
	for _, s := range servers {
		svMap[s.ID] = s.Name
	}
	profMap := make(map[string]string, len(profiles))
	for _, p := range profiles {
		profMap[p.ID] = p.Name
	}
	prxMap := make(map[string]model.ProxyItem, len(proxies))
	for _, prx := range proxies {
		prxMap[prx.ID] = prx
	}

	m.mu.RLock()
	defer m.mu.RUnlock()

	rows := make([]model.AccountRow, 0, len(accs))
	for _, a := range accs {
		var rt model.AccountRuntime
		if existing, ok := m.runtimes[a.ID]; ok {
			rt = *existing
			if len(existing.RecentEvents) > 0 {
				rt.RecentEvents = append([]string(nil), existing.RecentEvents...)
			}
			if len(existing.Loot) > 0 {
				rt.Loot = append([]model.LootItem(nil), existing.Loot...)
			}
		} else {
			rt = model.AccountRuntime{
				AccountID: a.ID,
				FSMState:  "IDLE",
			}
			if a.Done {
				rt.FSMState = "DONE"
				rt.StatusText = a.DoneReason
			}
		}

		// Ẩn mật khẩu khỏi payload trả định kỳ về bảng
		safeAcc := a
		safeAcc.Password = ""
		safeAcc.PasswordEnc = ""

		prxLabel := "Home"
		prxStatus := "live"
		if strings.TrimSpace(a.CustomProxy) != "" {
			if cp, err := proxy.ParseLine(a.CustomProxy, "http"); err == nil {
				prxLabel = fmt.Sprintf("%s:%d (riêng)", cp.Host, cp.Port)
			} else {
				prxLabel = "Proxy riêng (lỗi)"
				prxStatus = "die"
			}
		} else if a.ProxyID == "home" {
			prxLabel = "Home (IP gốc)"
		} else if a.ProxyID == "" || a.ProxyID == "auto" {
			if rt.ActiveProxy != "" {
				prxLabel = rt.ActiveProxy
			} else if len(proxies) > 0 && cfg.MaxAccPerProxy > 0 {
				prxLabel = "Tự động"
			} else {
				prxLabel = "Home"
			}
		} else if p, ok := prxMap[a.ProxyID]; ok {
			prxLabel = fmt.Sprintf("%s:%d", p.Host, p.Port)
			prxStatus = p.Status
		}

		rows = append(rows, model.AccountRow{
			Account:     safeAcc,
			Runtime:     rt,
			ServerName:  svMap[a.ServerID],
			ProfileName: profMap[a.ProfileID],
			ProxyLabel:  prxLabel,
			ProxyStatus: prxStatus,
		})
	}
	return rows
}

func (m *Manager) GetSummary() model.DashboardSummary {
	rows := m.GetAccountRows()
	report := loot.BuildReport(rows)
	proxies := m.store.GetProxies()
	cfg := m.store.GetSettings()

	livePrx := 0
	for _, p := range proxies {
		if p.Status == "live" {
			livePrx++
		}
	}

	running := 0
	done := 0
	warn := 0
	dailyDoneTotal := 0
	dailyCancelTotal := 0
	today := time.Now().Format("2006-01-02")
	for _, r := range rows {
		if r.Runtime.Running {
			running++
		}
		if r.Account.Done || r.Account.DailyDoneDate == today {
			done++
		}
		if r.Runtime.FSMState == "ERROR" || r.Runtime.LastError != "" || (r.ProxyStatus == "die") {
			warn++
		}
		dailyDoneTotal += r.Runtime.DailyDoneCount
		dailyCancelTotal += r.Runtime.DailyCancelCount
	}

	m.mu.RLock()
	autoRun := m.autoRunning
	inMaint := m.inMaintenance
	outSched := m.outsideSchedule
	mReason := m.maintReason
	helpersReady := m.dailyHelpersReady
	pairsActive := m.dailyPairsActive
	m.mu.RUnlock()

	return model.DashboardSummary{
		AutoRunning:       autoRun,
		InMaintenance:     inMaint,
		OutsideSchedule:   outSched,
		MaintReason:       mReason,
		UIPort:            cfg.UIPort,
		SyncLocked:        !store.RuntimeIntegrityOK(),
		PrivacyMode:       cfg.PrivacyMode,
		TotalAccounts:     len(rows),
		RunningTabs:       running,
		MaxTabs:           cfg.MaxTabs,
		DoneAccounts:      done,
		WarningAccounts:   warn,
		TotalSKHItems:     report.TotalSKH,
		TotalStarItems:    report.TotalStars,
		CompleteSets:      report.TotalCompleteSets,
		LiveProxies:       livePrx,
		TotalProxies:      len(proxies),
		DailyDoneTotal:    dailyDoneTotal,
		DailyCancelTotal:  dailyCancelTotal,
		DailyHelpersReady: helpersReady,
		DailyPairsActive:  pairsActive,
		ServerTimestamp:   model.NowUnixMs(),
	}
}

func (m *Manager) GetLootReport() loot.LootReport {
	return loot.BuildReport(m.GetAccountRows())
}

func (m *Manager) GetLogs() []model.LogEntry {
	m.mu.RLock()
	defer m.mu.RUnlock()
	out := make([]model.LogEntry, len(m.logs))
	copy(out, m.logs)
	return out
}

func (m *Manager) ClearLogs() {
	m.mu.Lock()
	m.logs = m.logs[:0]
	m.mu.Unlock()
	m.notifyUI()
}

func (m *Manager) TestTelegram() error {
	cfg := m.store.GetSettings()
	msg := fmt.Sprintf("<b>[%s]</b>\nKết nối Telegram thành công lúc %s!", store.NotifyHeaderText(), time.Now().Format("15:04:05 02/01/2006"))
	return m.telegram.Send(cfg.TelegramBotToken, cfg.TelegramChatID, "", 0, msg)
}
