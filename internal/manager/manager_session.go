package manager

import (
	"fmt"
	"hteam/modx-autobomong/internal/launcher"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/protocol"
	"hteam/modx-autobomong/internal/store"
	"strings"
	"time"
)

// --- Socket Handlers ---

func (m *Manager) canAcceptHello(accountID, username string, pid int, sig string) bool {
	acc, exists := m.store.GetAccountByID(accountID)
	if !exists || (username != "" && !strings.EqualFold(acc.Username, username)) {
		return false
	}
	if !store.RuntimeIntegrityOK() || !strings.EqualFold(strings.TrimSpace(sig), store.ComputeSessionSig(accountID)) {
		reason := "Phát hiện file client bị chỉnh sửa chữ ký — dừng auto"
		m.mu.Lock()
		delete(m.desiredRunning, accountID)
		m.fatalErrors[accountID] = reason
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.FSMState = "ERROR"
		rt.LastError = reason
		rt.StatusText = reason
		m.mu.Unlock()
		m.addLog("ERROR", acc.Username, reason)
		m.notifyUI()
		return false
	}

	m.mu.Lock()
	rt := m.getOrCreateRuntimeLocked(accountID)
	if m.isSwarmPID(pid) && (!rt.Headless || m.swarm == nil || !m.swarm.IsAccountActive(accountID)) {
		m.mu.Unlock()
		return false
	}
	if rt.Running && rt.PID > 0 && pid > 0 && rt.PID != pid && !m.isSwarmPID(pid) && launcher.IsProcessAlive(rt.PID) {
		keepPID := rt.PID
		m.mu.Unlock()
		go launcher.KillProcess(pid)
		m.addLog("WARN", acc.Username, fmt.Sprintf("Đã dọn tiến trình trùng PID=%d (giữ tab chính PID=%d)", pid, keepPID))
		return false
	}
	if m.launching[accountID] && rt.PID == 0 && pid > 0 && !m.isSwarmPID(pid) {
		m.mu.Unlock()
		go launcher.KillProcess(pid)
		return false
	}
	m.mu.Unlock()
	return true
}

func (m *Manager) handleHello(accountID, username string, pid int, sig string) {
	acc, exists := m.store.GetAccountByID(accountID)
	if !exists || (username != "" && !strings.EqualFold(acc.Username, username)) {
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{Cmd: "exit"})
		m.hub.Disconnect(accountID)
		return
	}

	// Xác thực chữ ký đồng bộ chéo Go EXE <-> C# DLL (chống gắn DLL bị chỉnh sửa / rebrand)
	if !store.RuntimeIntegrityOK() || !strings.EqualFold(strings.TrimSpace(sig), store.ComputeSessionSig(accountID)) {
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{Cmd: "pause"})
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{Cmd: "exit"})
		m.hub.Disconnect(accountID)
		return
	}

	m.mu.Lock()
	rt := m.getOrCreateRuntimeLocked(accountID)
	wasConnected := rt.Connected
	rt.Connected = true
	rt.Running = true
	if pid > 0 {
		rt.PID = pid
		if !rt.Headless && rt.HWND == 0 {
			rt.HWND = launcher.FindMainWindowByPID(pid)
		}
	}
	rt.LastHeartbeat = model.NowUnixMs()
	if !wasConnected {
		appendAccHistoryLocked(rt, fmt.Sprintf("[SOCKET] Client PID=%d đã kết nối", pid))
	}
	m.mu.Unlock()

	// Đẩy mã xác nhận phiên + Profile & trạng thái Che TK mới nhất xuống client
	_ = m.hub.SendTo(accountID, protocol.ServerCmd{
		Cmd: "session_sync",
		Data: map[string]string{
			"ack": store.ComputeServerAck(accountID),
			"tag": store.HudHeaderLabel(),
		},
	})
	cfg := m.store.GetSettings()
	if prof, ok2 := m.store.GetProfileByID(acc.ProfileID); ok2 {
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{Cmd: "profile_update", Data: prof})
	}
	_ = m.hub.SendTo(accountID, protocol.ServerCmd{
		Cmd:  "set_privacy",
		Data: map[string]bool{"enabled": cfg.PrivacyMode},
	})
	m.mu.RLock()
	todayStr := time.Now().Format("2006-01-02")
	doneCnt := 0
	cancelCnt := 0
	if rt, okCnt := m.runtimes[accountID]; okCnt && rt.DailyCountDay == todayStr {
		doneCnt = rt.DailyDoneCount
		cancelCnt = rt.DailyCancelCount
	}
	m.mu.RUnlock()
	_ = m.hub.SendTo(accountID, protocol.ServerCmd{
		Cmd: "daily_account_sync",
		Data: map[string]interface{}{
			"daily_role":         acc.DailyRole,
			"daily_done_date":    acc.DailyDoneDate,
			"daily_done_count":   doneCnt,
			"daily_cancel_count": cancelCnt,
		},
	})
	go m.runDailyDispatch()
	sv, _ := m.store.GetServerByID(acc.ServerID)
	m.mu.RLock()
	var hwnd uintptr
	if rt, ok3 := m.runtimes[accountID]; ok3 {
		hwnd = rt.HWND
	}
	m.mu.RUnlock()
	if hwnd != 0 {
		launcher.SetWindowTitle(hwnd, m.windowTitleForAccount(acc, sv, cfg.PrivacyMode))
	}
	m.addLog("INFO", acc.Username, "Client đã kết nối Socket NDJSON")
	m.notifyUI()
}

func (m *Manager) accountDisplayAlias(accountID string) string {
	accs := m.store.GetAccounts()
	for i, a := range accs {
		if a.ID == accountID {
			return fmt.Sprintf("Acc #%d", i+1)
		}
	}
	return "Acc ***"
}

func (m *Manager) windowTitleForAccount(acc model.Account, sv model.ServerConfig, privacy bool) string {
	name := acc.Username
	if privacy {
		name = m.accountDisplayAlias(acc.ID)
	}
	return fmt.Sprintf("%s | %s | %s", store.WindowTitlePrefix(), name, sv.Name)
}

// SetPrivacyMode bật/tắt chế độ Che TK ngay lập tức trên tiêu đề mọi cửa sổ game và HUD trong game.
func (m *Manager) SetPrivacyMode(on bool) {
	accs := m.store.GetAccounts()
	accMap := make(map[string]model.Account, len(accs))
	aliasMap := make(map[string]string, len(accs))
	for i, a := range accs {
		accMap[a.ID] = a
		aliasMap[a.ID] = fmt.Sprintf("Acc #%d", i+1)
	}

	type targetWin struct {
		id   string
		hwnd uintptr
		pid  int
	}
	m.mu.RLock()
	targets := make([]targetWin, 0, len(m.runtimes))
	for id, rt := range m.runtimes {
		if rt.Running || rt.PID > 0 || m.hub.IsConnected(id) {
			h := rt.HWND
			p := rt.PID
			if rt.Headless {
				h = 0
				p = 0
			}
			targets = append(targets, targetWin{id: id, hwnd: h, pid: p})
		}
	}
	m.mu.RUnlock()

	for _, t := range targets {
		hwnd := t.hwnd
		if hwnd == 0 && t.pid > 0 {
			hwnd = launcher.FindMainWindowByPID(t.pid)
			if hwnd != 0 {
				m.mu.Lock()
				if rt, ok := m.runtimes[t.id]; ok {
					rt.HWND = hwnd
				}
				m.mu.Unlock()
			}
		}
		if acc, ok := accMap[t.id]; ok && hwnd != 0 {
			sv, _ := m.store.GetServerByID(acc.ServerID)
			name := acc.Username
			if on {
				name = aliasMap[t.id]
			}
			launcher.SetWindowTitle(hwnd, fmt.Sprintf("%s | %s | %s", store.WindowTitlePrefix(), name, sv.Name))
		}
		if m.hub.IsConnected(t.id) {
			_ = m.hub.SendTo(t.id, protocol.ServerCmd{
				Cmd:  "set_privacy",
				Data: map[string]bool{"enabled": on},
			})
		}
	}
	m.notifyUI()
}
