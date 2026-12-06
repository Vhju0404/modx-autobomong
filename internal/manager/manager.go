package manager

import (
	"context"
	"fmt"
	"hteam/modx-autobomong/internal/launcher"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/notify"
	"hteam/modx-autobomong/internal/protocol"
	"hteam/modx-autobomong/internal/store"
	"sync"
	"time"
)

const maxLogEntries = 500

// Manager là bộ não điều phối đa tab, vòng đời tiến trình, Proxy, Watchdog & Telegram.
type Manager struct {
	store    *store.Store
	hub      *protocol.Hub
	telegram *notify.TelegramClient
	swarm    *launcher.SwarmDaemon

	mu                 sync.RWMutex
	runtimes           map[string]*model.AccountRuntime
	desiredRunning     map[string]bool        // Giữ 24/7: mọi tab đã bấm Chạy tự mở lại khi tắt/lag/crash cho tới khi bấm Dừng!
	restartTimes       map[string][]time.Time // Circuit breaker: đếm số lần restart trong 10 phút
	fatalErrors        map[string]string      // Chặn auto-reopen khi sai mật khẩu / bị khóa acc
	knownLootCounts    map[string]map[string]int
	ramHighSince       map[string]time.Time // Mốc bắt đầu vượt ngưỡng RAM liên tục (chốt chặn 3 phút chống tắt oan)
	ramLastTrimAt      map[string]time.Time // Mốc gần nhất đã xả RAM nhẹ cho tab
	headlessLastTrimAt map[string]time.Time // Mốc gần nhất trim nhẹ WorkingSet cho tab Headless (mỗi 90s)
	launchModeOverride   map[string]string // Ghi đè tạm chế độ mở tab: "headless" | "visible" (giữ xuyên Watchdog tới khi bấm Dừng)
	launching            map[string]bool   // Khóa chống mở trùng 2 tiến trình cho cùng 1 acc (double-click / chuyển chế độ / Watchdog)
	dailyDispatch        *DailyDispatcher
	lastSentDailyPeer    map[string]string
	lastSentDailyClients map[string]string
	dailyPairsActive     int
	dailyHelpersReady    int
	lastRamSampleAt      time.Time
	autoRunning        bool
	autoRunMode        string
	inMaintenance      bool
	outsideSchedule    bool
	maintReason        string
	dynamicMaintActive bool
	dynamicMaintUntil  time.Time
	lastMaintProbeAt   time.Time
	nextLaunchAt       time.Time
	logs               []model.LogEntry
	onStateChanged     func()

	ctx    context.Context
	cancel context.CancelFunc
}

func New(st *store.Store, onStateChanged func()) *Manager {
	ctx, cancel := context.WithCancel(context.Background())
	m := &Manager{
		store:              st,
		telegram:           notify.NewTelegramClient(),
		runtimes:           make(map[string]*model.AccountRuntime),
		desiredRunning:     make(map[string]bool),
		restartTimes:       make(map[string][]time.Time),
		fatalErrors:        make(map[string]string),
		knownLootCounts:    make(map[string]map[string]int),
		ramHighSince:       make(map[string]time.Time),
		ramLastTrimAt:      make(map[string]time.Time),
		headlessLastTrimAt: make(map[string]time.Time),
		launchModeOverride:   make(map[string]string),
		launching:            make(map[string]bool),
		dailyDispatch:        NewDailyDispatcher(),
		lastSentDailyPeer:    make(map[string]string),
		lastSentDailyClients: make(map[string]string),
		logs:                 make([]model.LogEntry, 0, maxLogEntries),
		onStateChanged:     onStateChanged,
		ctx:                ctx,
		cancel:             cancel,
	}

	cfg := st.GetSettings()
	m.swarm = launcher.NewSwarmDaemon(m.onSwarmAccountExit)
	m.hub = protocol.NewHub(cfg.SocketPort, protocol.Handlers{
		CanAcceptHello: m.canAcceptHello,
		OnHello:        m.handleHello,
		OnTelemetry:    m.handleTelemetry,
		OnEvent:        m.handleEvent,
		OnCaptcha:      m.handleCaptcha,
		OnDisconnect:   m.handleDisconnect,
	})
	return m
}

func (m *Manager) Start() error {
	if err := m.hub.Start(m.ctx); err != nil {
		m.addLog("ERROR", "SYSTEM", err.Error())
		return err
	}
	cfg := m.store.GetSettings()
	m.addLog("INFO", "SYSTEM", fmt.Sprintf("Socket NDJSON sẵn sàng tại 127.0.0.1:%d", cfg.SocketPort))
	go m.supervisorLoop()
	return nil
}

func (m *Manager) Stop() {
	m.SetAutoRunning(false)
	m.StopAllTabs()
	if m.swarm != nil {
		m.swarm.Shutdown()
	}
	m.cancel()
	m.hub.Close()
}

func (m *Manager) isSwarmPID(pid int) bool {
	if pid <= 0 || m.swarm == nil {
		return false
	}
	spid := m.swarm.PID()
	return spid > 0 && pid == spid
}

func (m *Manager) onSwarmAccountExit(accountID, reason string) {
	m.mu.Lock()
	delete(m.lastSentDailyPeer, accountID)
	delete(m.lastSentDailyClients, accountID)
	rt, ok := m.runtimes[accountID]
	if ok && rt.Running && rt.Headless {
		rt.Running = false
		rt.Connected = false
		rt.DailyReady = false
		rt.DailyPeer = ""
		rt.DailyClients = ""
		rt.PID = 0
		rt.HWND = 0
		rt.RamMB = 0
		if rt.FSMState != "DONE" && rt.FSMState != "ERROR" {
			rt.FSMState = "IDLE"
			rt.StatusText = "Phiên ẩn đã dừng"
		}
	}
	m.mu.Unlock()
	go m.runDailyDispatch()
	m.notifyUI()
}

func (m *Manager) SetAutoRunning(on bool) {
	m.SetAutoRunningWithMode(on, "")
}

func (m *Manager) SetAutoRunningWithMode(on bool, mode string) {
	m.mu.Lock()
	m.autoRunning = on
	if on {
		if mode == "headless" || mode == "visible" {
			m.autoRunMode = mode
		} else {
			m.autoRunMode = ""
		}
	} else {
		m.autoRunMode = ""
	}
	m.nextLaunchAt = time.Time{}
	m.mu.Unlock()
	if on {
		tag := ""
		if mode == "headless" {
			tag = " (👻 Ẩn tab · Rust Multi-Session)"
		} else if mode == "visible" {
			tag = " (👁 Hiện tab · NroClient250)"
		}
		m.addLog("INFO", "SYSTEM", "Bật chế độ tự động quản lý & xoay vòng dàn acc"+tag)
	} else {
		m.addLog("INFO", "SYSTEM", "Tạm dừng tự động mở thêm tab")
	}
	m.notifyUI()
}

func (m *Manager) IsAutoRunning() bool {
	m.mu.RLock()
	defer m.mu.RUnlock()
	return m.autoRunning
}

// StartAccounts mở 1 hoặc nhiều tài khoản được chọn (giãn nhịp jitter trong goroutine, theo mặc định Profile).
func (m *Manager) StartAccounts(ids []string) {
	m.mu.Lock()
	for _, id := range ids {
		delete(m.launchModeOverride, id)
	}
	m.mu.Unlock()
	go func() {
		cfg := m.store.GetSettings()
		for i, id := range ids {
			if m.ctx.Err() != nil {
				return
			}
			if err := m.StartOne(id); err != nil {
				m.addLog("ERROR", id, err.Error())
			}
			if i < len(ids)-1 {
				delay := randomDelayMs(cfg.LoginDelayMinMs, cfg.LoginDelayMaxMs)
				select {
				case <-time.After(delay):
				case <-m.ctx.Done():
					return
				}
			}
		}
		if cfg.AutoArrangeGrid {
			select {
			case <-time.After(800 * time.Millisecond):
				m.ArrangeAllWindows()
			case <-m.ctx.Done():
			}
		}
	}()
}

// StartHeadless mở (hoặc chuyển từ có hình sang) 1 hoặc nhiều tài khoản ở chế độ TREO NGẦM KHÔNG CỬA SỔ (Headless VPS).
func (m *Manager) StartHeadless(ids []string) {
	go func() {
		cfg := m.store.GetSettings()
		for i, id := range ids {
			if m.ctx.Err() != nil {
				return
			}
			m.mu.Lock()
			if m.launching[id] {
				m.mu.Unlock()
				continue
			}
			m.launching[id] = true
			m.launchModeOverride[id] = "headless"
			rt, ok := m.runtimes[id]
			wasVisibleRunning := ok && rt.Running && !rt.Headless
			if wasVisibleRunning {
				// Tạm tắt desiredRunning trong lúc đổi chế độ để Watchdog không đua mở song song
				delete(m.desiredRunning, id)
			}
			m.mu.Unlock()

			func() {
				defer func() {
					m.mu.Lock()
					delete(m.launching, id)
					m.mu.Unlock()
				}()
				if wasVisibleRunning {
					m.stopOneInternal(id, "Đang chuyển sang treo ngầm Headless...", true)
					m.mu.Lock()
					delete(m.desiredRunning, id)
					m.mu.Unlock()
					// Chờ 2.5s để server NRO xả hẳn phiên đăng nhập cũ (tránh văng "đang đăng nhập ở máy khác")
					select {
					case <-time.After(2500 * time.Millisecond):
					case <-m.ctx.Done():
						return
					}
					m.mu.RLock()
					stillLaunching := m.launching[id]
					m.mu.RUnlock()
					if !stillLaunching {
						return
					}
				}
				m.ResetCircuitBreaker([]string{id})
				if err := m.startOneInternal(id, true); err != nil {
					m.addLog("ERROR", id, err.Error())
				}
			}()
			if i < len(ids)-1 {
				delay := randomDelayMs(cfg.LoginDelayMinMs, cfg.LoginDelayMaxMs)
				select {
				case <-time.After(delay):
				case <-m.ctx.Done():
					return
				}
			}
		}
	}()
}

// StartVisible mở (hoặc khởi động lại từ Headless) 1 hoặc nhiều tài khoản ở chế độ CÓ CỬA SỔ để người dùng cầm tay.
func (m *Manager) StartVisible(ids []string) {
	go func() {
		cfg := m.store.GetSettings()
		for i, id := range ids {
			if m.ctx.Err() != nil {
				return
			}
			m.mu.Lock()
			if m.launching[id] {
				m.mu.Unlock()
				continue
			}
			m.launching[id] = true
			m.launchModeOverride[id] = "visible"
			rt, ok := m.runtimes[id]
			wasHeadlessRunning := ok && rt.Running && rt.Headless
			if wasHeadlessRunning {
				// Tạm tắt desiredRunning trong lúc đổi chế độ để Watchdog không đua mở song song
				delete(m.desiredRunning, id)
			}
			m.mu.Unlock()

			func() {
				defer func() {
					m.mu.Lock()
					delete(m.launching, id)
					m.mu.Unlock()
				}()
				if wasHeadlessRunning {
					m.stopOneInternal(id, "Đang chuyển sang chế độ có hình...", true)
					m.mu.Lock()
					delete(m.desiredRunning, id)
					m.mu.Unlock()
					// Chờ 2.5s để server NRO xả hẳn phiên đăng nhập cũ (tránh văng "đang đăng nhập ở máy khác")
					select {
					case <-time.After(2500 * time.Millisecond):
					case <-m.ctx.Done():
						return
					}
					m.mu.RLock()
					stillLaunching := m.launching[id]
					m.mu.RUnlock()
					if !stillLaunching {
						return
					}
				}
				m.ResetCircuitBreaker([]string{id})
				if err := m.startOneInternal(id, true); err != nil {
					m.addLog("ERROR", id, err.Error())
				}
			}()
			if i < len(ids)-1 {
				delay := randomDelayMs(cfg.LoginDelayMinMs, cfg.LoginDelayMaxMs)
				select {
				case <-time.After(delay):
				case <-m.ctx.Done():
					return
				}
			}
		}
		if cfg.AutoArrangeGrid {
			select {
			case <-time.After(800 * time.Millisecond):
				m.ArrangeAllWindows()
			case <-m.ctx.Done():
			}
		}
	}()
}

// StartOne khởi chạy 1 tab tài khoản cụ thể.
func (m *Manager) StartOne(accountID string) error {
	return m.startOneInternal(accountID, false)
}

func (m *Manager) startOneInternal(accountID string, alreadyLockedLaunch bool) error {
	if !store.RuntimeIntegrityOK() {
		return fmt.Errorf("phát hiện bản cài đặt đã bị chỉnh sửa — dừng khởi chạy")
	}
	acc, ok := m.store.GetAccountByID(accountID)
	if !ok {
		return fmt.Errorf("không tìm thấy tài khoản %s", accountID)
	}
	m.mu.Lock()
	if !alreadyLockedLaunch {
		if m.launching[accountID] {
			m.mu.Unlock()
			return nil
		}
		m.launching[accountID] = true
		defer func() {
			m.mu.Lock()
			delete(m.launching, accountID)
			m.mu.Unlock()
		}()
	}
	rt := m.getOrCreateRuntimeLocked(accountID)
	if rt.Running && (m.isSwarmPID(rt.PID) || launcher.IsProcessAlive(rt.PID)) {
		m.mu.Unlock()
		return nil
	}
	modeOverride := m.launchModeOverride[accountID]
	autoMode := m.autoRunMode
	m.mu.Unlock()

	cfg := m.store.GetSettings()
	sv, _ := m.store.GetServerByID(acc.ServerID)
	prof, _ := m.store.GetProfileByID(acc.ProfileID)
	headless := prof.HeadlessMode
	if modeOverride == "headless" {
		headless = true
	} else if modeOverride == "visible" {
		headless = false
	} else if autoMode == "headless" {
		headless = true
	} else if autoMode == "visible" {
		headless = false
	}

	proxyStr, proxyType, proxyLabel := m.resolveProxyForAccount(acc, cfg)

	onStarted := func(pid int) {
		now := model.NowUnixMs()
		m.mu.Lock()
		delete(m.fatalErrors, accountID)
		m.desiredRunning[accountID] = true
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.Running = true
		rt.Connected = false
		rt.Headless = headless
		rt.PID = pid
		rt.HWND = 0
		rt.ActiveProxy = proxyLabel
		rt.StartedAt = now
		rt.LastHeartbeat = now
		rt.CharName = ""
		rt.MapID = 0
		rt.MapName = ""
		rt.ZoneID = 0
		rt.ZonePlayers = 0
		rt.ZoneMax = 0
		rt.CX = 0
		rt.CY = 0
		rt.InPrivateMap = false
		rt.TicketRemain = ""
		rt.LastExpSec = -1
		rt.HitsPerMin = 0
		rt.TotalHits = 0
		rt.TargetMob = ""
		rt.ActiveSkill = ""
		rt.HP = 0
		rt.HPMax = 0
		rt.MP = 0
		rt.MPMax = 0
		rt.BagUsed = 0
		rt.BagMax = 0
		rt.BoxUsed = 0
		rt.BoxMax = 0
		rt.RamMB = 0
		rt.DailyReady = false
		rt.DailyPeer = ""
		rt.DailyClients = ""
		rt.FSMState = "LOGIN"
		if headless {
			rt.StatusText = "👻 Đang kết nối ngầm Rust Multi-Session..."
			appendAccHistoryLocked(rt, "[SYSTEM] Mở phiên 👻 Ẩn tab Rust Multi-Session ("+sv.Name+" · "+prof.Name+")")
		} else {
			rt.StatusText = "Đang khởi động & đăng nhập..."
			appendAccHistoryLocked(rt, "[SYSTEM] Mở tab 👁 Có cửa sổ NroClient250 ("+sv.Name+" · "+prof.Name+")")
		}
		rt.LastError = ""
		delete(m.headlessLastTrimAt, accountID)
		delete(m.lastSentDailyPeer, accountID)
		delete(m.lastSentDailyClients, accountID)
		m.mu.Unlock()
	}

	launchSpec := launcher.LaunchSpec{
		GameExePath:      cfg.GameExePath,
		RuntimeDir:       m.store.RuntimeDir(),
		Account:          acc,
		Server:           sv,
		Profile:          prof,
		ProxyStr:         proxyStr,
		ProxyType:        proxyType,
		SocketPort:       cfg.SocketPort,
		WindowWidth:      cfg.WindowWidth,
		WindowHeight:     cfg.WindowHeight,
		Headless:         headless,
		PrivacyMode:      cfg.PrivacyMode,
		DisplayAlias:     m.accountDisplayAlias(acc.ID),
		TitlePrefix:      store.WindowTitlePrefix(),
		OnProcessStarted: onStarted,
	}

	if headless && m.swarm != nil && launcher.IsSwarmAvailable(cfg.GameExePath) {
		pid, err := m.swarm.StartAccount(launchSpec)
		if err != nil {
			m.mu.Lock()
			rt := m.getOrCreateRuntimeLocked(accountID)
			rt.LastError = err.Error()
			rt.FSMState = "ERROR"
			rt.StatusText = err.Error()
			m.mu.Unlock()
			m.notifyUI()
			return err
		}
		onStarted(pid)
		m.addLog("INFO", acc.Username, fmt.Sprintf("Mở phiên ẩn Rust PID=%d (%s · %s · Proxy: %s)", pid, sv.Name, prof.Name, proxyLabel))
		m.notifyUI()
		return nil
	}

	res, err := launcher.StartGame(launchSpec)
	if err != nil {
		m.mu.Lock()
		rt := m.getOrCreateRuntimeLocked(accountID)
		rt.LastError = err.Error()
		rt.FSMState = "ERROR"
		rt.StatusText = err.Error()
		m.mu.Unlock()
		m.notifyUI()
		return err
	}

	if res.HWND != 0 {
		m.mu.Lock()
		rt = m.getOrCreateRuntimeLocked(accountID)
		rt.HWND = res.HWND
		m.mu.Unlock()
	}

	modeTag := ""
	if headless {
		modeTag = " · 👻 Headless"
	}
	m.addLog("INFO", acc.Username, fmt.Sprintf("Mở tab PID=%d (%s · %s%s · Proxy: %s)", res.PID, sv.Name, prof.Name, modeTag, proxyLabel))
	m.notifyUI()
	return nil
}
