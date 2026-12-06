package manager

import (
	"context"
	"fmt"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/proxy"
	"io"
	"math/rand"
	"net"
	"strings"
	"time"
)

func (m *Manager) resolveProxyItemForAccount(acc model.Account, cfg model.AppSettings) (model.ProxyItem, bool, string) {
	if strings.TrimSpace(acc.CustomProxy) != "" {
		if cp, err := proxy.ParseLine(acc.CustomProxy, "http"); err == nil {
			return cp, true, fmt.Sprintf("%s:%d (riêng)", cp.Host, cp.Port)
		}
	}
	if acc.ProxyID == "home" {
		return model.ProxyItem{}, false, "Home"
	}
	proxies := m.store.GetProxies()
	if len(proxies) == 0 {
		return model.ProxyItem{}, false, "Home"
	}

	// Nếu chỉ định proxy cố định
	if acc.ProxyID != "" && acc.ProxyID != "auto" {
		for _, p := range proxies {
			if p.ID == acc.ProxyID {
				if p.Status != "die" || !cfg.AutoRotateProxy {
					return p, true, fmt.Sprintf("%s:%d", p.Host, p.Port)
				}
				break
			}
		}
	}

	// Phân bổ tự động theo MaxAccPerProxy (ưu tiên proxy live hoặc unknown, bỏ qua proxy die)
	maxPer := cfg.MaxAccPerProxy
	if maxPer <= 0 {
		return model.ProxyItem{}, false, "Home"
	}
	candidates := make([]model.ProxyItem, 0, len(proxies))
	for _, p := range proxies {
		if p.Status != "die" {
			candidates = append(candidates, p)
		}
	}
	if len(candidates) == 0 {
		return model.ProxyItem{}, false, "Home (Hết proxy live)"
	}

	// Tìm vị trí acc trong danh sách để phân đều ổn định
	accs := m.store.GetAccounts()
	accIdx := 0
	for i, a := range accs {
		if a.ID == acc.ID {
			accIdx = i
			break
		}
	}
	chosen := candidates[(accIdx/maxPer)%len(candidates)]
	return chosen, true, fmt.Sprintf("%s:%d", chosen.Host, chosen.Port)
}

func (m *Manager) resolveProxyForAccount(acc model.Account, cfg model.AppSettings) (string, string, string) {
	item, ok, label := m.resolveProxyItemForAccount(acc, cfg)
	if !ok {
		return "home", "http", label
	}
	return proxy.FormatForClient(item), item.Type, label
}

func (m *Manager) recordRestart(accountID string) {
	m.mu.Lock()
	defer m.mu.Unlock()
	now := time.Now()
	cutoff := now.Add(-10 * time.Minute)
	var recent []time.Time
	for _, ts := range m.restartTimes[accountID] {
		if ts.After(cutoff) {
			recent = append(recent, ts)
		}
	}
	recent = append(recent, now)
	m.restartTimes[accountID] = recent
	rt := m.getOrCreateRuntimeLocked(accountID)
	rt.RestartCount = len(recent)
}

func (m *Manager) isCircuitOpen(accountID string, limit int) bool {
	if limit <= 0 {
		limit = 5
	}
	m.mu.RLock()
	defer m.mu.RUnlock()
	cutoff := time.Now().Add(-10 * time.Minute)
	cnt := 0
	for _, ts := range m.restartTimes[accountID] {
		if ts.After(cutoff) {
			cnt++
		}
	}
	return cnt >= limit
}

// ResetCircuitBreaker xóa bộ đếm lỗi để cho phép acc chạy lại.
func (m *Manager) ResetCircuitBreaker(ids []string) {
	m.mu.Lock()
	for _, id := range ids {
		delete(m.restartTimes, id)
		delete(m.fatalErrors, id)
		if rt, ok := m.runtimes[id]; ok {
			rt.RestartCount = 0
			rt.LastError = ""
			if rt.FSMState == "ERROR" {
				rt.FSMState = "IDLE"
				rt.StatusText = ""
			}
		}
	}
	m.mu.Unlock()
	m.notifyUI()
}

func (m *Manager) getOrCreateRuntimeLocked(accountID string) *model.AccountRuntime {
	rt, ok := m.runtimes[accountID]
	if !ok {
		rt = &model.AccountRuntime{AccountID: accountID, FSMState: "IDLE", LastExpSec: -1}
		m.runtimes[accountID] = rt
	}
	return rt
}

func appendAccHistoryLocked(rt *model.AccountRuntime, msg string) {
	if rt == nil || strings.TrimSpace(msg) == "" {
		return
	}
	if len(rt.RecentEvents) > 0 && strings.HasSuffix(rt.RecentEvents[0], " "+msg) {
		return
	}
	line := time.Now().Format("15:04:05") + " " + msg
	rt.RecentEvents = append([]string{line}, rt.RecentEvents...)
	if len(rt.RecentEvents) > 25 {
		rt.RecentEvents = rt.RecentEvents[:25]
	}
}

func (m *Manager) addLog(level, account, msg string) {
	entry := model.LogEntry{
		Time:      time.Now().Format("15:04:05"),
		Level:     level,
		Account:   account,
		Message:   msg,
		Timestamp: model.NowUnixMs(),
	}
	m.mu.Lock()
	m.logs = append([]model.LogEntry{entry}, m.logs...)
	if len(m.logs) > maxLogEntries {
		m.logs = m.logs[:maxLogEntries]
	}
	m.mu.Unlock()
}

func (m *Manager) notifyUI() {
	if m.onStateChanged != nil {
		m.onStateChanged()
	}
}

func lootItemSig(it model.LootItem) string {
	return fmt.Sprintf("%d|%s|%s|%d", it.TemplateID, it.SetName, it.Slot, it.Stars)
}

func countSKHBySig(items []model.LootItem) map[string]int {
	counts := make(map[string]int)
	for _, it := range items {
		if it.IsSKH {
			counts[lootItemSig(it)]++
		}
	}
	return counts
}

func collectNewlyDroppedSKH(maxSeen map[string]int, items []model.LootItem) []model.LootItem {
	curCounts := make(map[string]int)
	var newlyDropped []model.LootItem
	for _, it := range items {
		if !it.IsSKH {
			continue
		}
		sig := lootItemSig(it)
		curCounts[sig]++
		if curCounts[sig] > maxSeen[sig] {
			maxSeen[sig] = curCounts[sig]
			newlyDropped = append(newlyDropped, it)
		}
	}
	return newlyDropped
}

func randomDelayMs(minMs, maxMs int) time.Duration {
	if minMs < 500 {
		minMs = 1500
	}
	if maxMs < minMs {
		maxMs = minMs + 1000
	}
	delta := maxMs - minMs
	if delta == 0 {
		return time.Duration(minMs) * time.Millisecond
	}
	return time.Duration(minMs+rand.Intn(delta+1)) * time.Millisecond
}

// probeAnyServerPort dò nhẹ cổng TCP của máy chủ NRO đang được dàn acc dùng (hỗ trợ xuyên qua Proxy nếu IP gốc VPS bị chặn).
func (m *Manager) probeAnyServerPort() bool {
	type probeTarget struct {
		host     string
		port     int
		prx      model.ProxyItem
		useProxy bool
	}
	cfg := m.store.GetSettings()
	seen := make(map[string]bool)
	targets := make([]probeTarget, 0, 6)

	for _, acc := range m.store.GetAccounts() {
		sv, ok := m.store.GetServerByID(acc.ServerID)
		if !ok || sv.Host == "" {
			continue
		}
		port := sv.Port
		if port <= 0 {
			port = 14445
		}
		prxItem, hasPrx, _ := m.resolveProxyItemForAccount(acc, cfg)
		if hasPrx {
			key := fmt.Sprintf("%s:%d@%s:%d", sv.Host, port, prxItem.Host, prxItem.Port)
			if !seen[key] && len(targets) < 6 {
				seen[key] = true
				targets = append(targets, probeTarget{host: sv.Host, port: port, prx: prxItem, useProxy: true})
			}
		}
		directKey := fmt.Sprintf("direct|%s:%d", sv.Host, port)
		if !seen[directKey] && len(targets) < 8 {
			seen[directKey] = true
			targets = append(targets, probeTarget{host: sv.Host, port: port})
		}
	}
	if len(targets) == 0 {
		for _, sv := range m.store.GetServers() {
			if sv.Host != "" {
				port := sv.Port
				if port <= 0 {
					port = 14445
				}
				targets = append(targets, probeTarget{host: sv.Host, port: port})
				break
			}
		}
	}
	if len(targets) == 0 {
		return true
	}
	for _, t := range targets {
		if t.useProxy {
			if ProbeNROHandshakeViaProxy(t.prx, t.host, t.port, 5*time.Second) {
				return true
			}
		} else {
			addr := fmt.Sprintf("%s:%d", t.host, t.port)
			if ProbeNROHandshake(addr, 3500*time.Millisecond) {
				return true
			}
		}
	}
	return false
}

// ProbeNROHandshakeViaProxy kiểm tra bắt tay cmd -27 của máy chủ NRO xuyên qua Proxy HTTP/SOCKS5.
func ProbeNROHandshakeViaProxy(p model.ProxyItem, host string, port int, timeout time.Duration) bool {
	if timeout <= 0 {
		timeout = 5 * time.Second
	}
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	conn, err := proxy.DialTarget(ctx, p, host, port, timeout)
	if err != nil {
		return false
	}
	defer conn.Close()
	return ProbeNROHandshakeOnConn(conn, timeout)
}

// ProbeNROHandshake kiểm tra TCP + bắt tay chuẩn giao thức NRO (cmd -27 = 0xE5 xin session key).
// Chỉ trả true khi máy chủ NRO thực sự đã khởi động xong và nhả khóa mã hóa (không bị đánh lừa khi cổng mở nhưng server chưa sẵn sàng).
func ProbeNROHandshake(addr string, timeout time.Duration) bool {
	conn, err := net.DialTimeout("tcp", addr, timeout)
	if err != nil {
		return false
	}
	defer conn.Close()
	return ProbeNROHandshakeOnConn(conn, timeout)
}

// ProbeNROHandshakeOnConn thực thi trao đổi gói cmd -27 trên 1 kết nối TCP/Tunnel đã mở sẵn.
func ProbeNROHandshakeOnConn(conn net.Conn, timeout time.Duration) bool {
	_ = conn.SetDeadline(time.Now().Add(timeout))

	// Gửi gói cmd -27 (GET_SESSION_ID): [0xE5, 0x00, 0x00]
	if _, err := conn.Write([]byte{0xE5, 0x00, 0x00}); err != nil {
		return false
	}

	var hdr [3]byte
	if _, err := io.ReadFull(conn, hdr[:]); err != nil {
		return false
	}
	if hdr[0] != 0xE5 {
		return false
	}
	bodyLen := int(hdr[1])<<8 | int(hdr[2])
	if bodyLen < 2 || bodyLen > 4096 {
		return false
	}
	body := make([]byte, bodyLen)
	if _, err := io.ReadFull(conn, body); err != nil {
		return false
	}
	keyLen := int(body[0])
	return keyLen >= 1 && keyLen <= bodyLen-1
}

// IsInAnyTimeWindow kiểm tra thời điểm hiện tại có nằm trong bất kỳ khung giờ ca chạy nào không.
func IsInAnyTimeWindow(now time.Time, windows []model.TimeWindow) bool {
	validAny := false
	for _, w := range windows {
		if _, ok1 := parseHHMM(w.Start); !ok1 {
			continue
		}
		if _, ok2 := parseHHMM(w.End); !ok2 {
			continue
		}
		validAny = true
		if isInTimeWindow(now, w.Start, w.End) {
			return true
		}
	}
	// Nếu người dùng bật lịch nhưng để trống/sai định dạng hết các ô -> cho chạy bình thường tránh khóa nhầm
	return !validAny
}

// isInTimeWindow kiểm tra giờ hiện tại có nằm trong khoảng HH:MM .. HH:MM (hỗ trợ cả qua nửa đêm).
func isInTimeWindow(now time.Time, startStr, endStr string) bool {
	sMin, ok1 := parseHHMM(startStr)
	eMin, ok2 := parseHHMM(endStr)
	if !ok1 || !ok2 || sMin == eMin {
		return false
	}
	cur := now.Hour()*60 + now.Minute()
	if sMin < eMin {
		return cur >= sMin && cur < eMin
	}
	return cur >= sMin || cur < eMin
}

func parseHHMM(s string) (int, bool) {
	parts := strings.Split(strings.TrimSpace(s), ":")
	if len(parts) != 2 {
		return 0, false
	}
	var h, m int
	if _, err := fmt.Sscanf(parts[0], "%d", &h); err != nil || h < 0 || h > 23 {
		return 0, false
	}
	if _, err := fmt.Sscanf(parts[1], "%d", &m); err != nil || m < 0 || m > 59 {
		return 0, false
	}
	return h*60 + m, true
}
