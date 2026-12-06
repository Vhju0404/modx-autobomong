package main

import (
	"encoding/json"
	"hteam/modx-autobomong/internal/loot"
	"hteam/modx-autobomong/internal/manager"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/store"
	"os"
	"path/filepath"
	"sync"
	"sync/atomic"
	"time"
)

type App struct {
	store        *store.Store
	mgr          *manager.Manager
	activeUIPort int

	emitMu      sync.Mutex
	emitPending bool
	started     atomic.Bool
	stateSeq    atomic.Uint64

	sseMu   sync.Mutex
	sseSubs map[chan []byte]struct{}
}

func NewApp() *App {
	return &App{
		sseSubs: make(map[chan []byte]struct{}),
	}
}

func resolveBaseDir() string {
	baseDir := "."
	if exe, err := os.Executable(); err == nil {
		exeDir := filepath.Dir(exe)
		if _, err2 := os.Stat(filepath.Join(exeDir, "game")); err2 == nil {
			baseDir = exeDir
		} else if _, err3 := os.Stat(filepath.Join(exeDir, "data")); err3 == nil {
			baseDir = exeDir
		}
	}
	return baseDir
}

func (a *App) startup() {
	baseDir := resolveBaseDir()
	dataDir := filepath.Join(baseDir, "data")

	st, err := store.New(dataDir)
	if err != nil {
		panic(err)
	}
	a.store = st
	a.mgr = manager.New(st, a.scheduleUIEmit)
	a.started.Store(true)
	_ = a.mgr.Start()
}

func (a *App) shutdown() {
	a.started.Store(false)
	a.sseMu.Lock()
	for ch := range a.sseSubs {
		delete(a.sseSubs, ch)
		close(ch)
	}
	a.sseMu.Unlock()
	if a.mgr != nil {
		a.mgr.Stop()
	}
}

// SubscribeSSE đăng ký nhận gói LiveSnapshot JSON realtime từ backend (khi đóng trình duyệt = 0 subscriber, 0% CPU).
func (a *App) SubscribeSSE() (chan []byte, func()) {
	ch := make(chan []byte, 4)
	a.sseMu.Lock()
	a.sseSubs[ch] = struct{}{}
	a.sseMu.Unlock()
	unsub := func() {
		a.sseMu.Lock()
		if _, ok := a.sseSubs[ch]; ok {
			delete(a.sseSubs, ch)
			close(ch)
		}
		a.sseMu.Unlock()
	}
	return ch, unsub
}

func (a *App) broadcastSnapshot(snap LiveSnapshot) {
	a.sseMu.Lock()
	subCount := len(a.sseSubs)
	a.sseMu.Unlock()
	if subCount == 0 {
		return
	}
	payload, err := json.Marshal(snap)
	if err != nil {
		return
	}
	a.sseMu.Lock()
	for ch := range a.sseSubs {
		select {
		case ch <- payload:
		default:
			select {
			case <-ch:
			default:
			}
			select {
			case ch <- payload:
			default:
			}
		}
	}
	a.sseMu.Unlock()
}

// scheduleUIEmit gom sự kiện cập nhật tối đa ~3 lần/giây để UI luôn mượt 60FPS kể cả khi 50 tab đẩy telemetry.
func (a *App) scheduleUIEmit() {
	if !a.started.Load() {
		return
	}
	a.stateSeq.Add(1)
	a.emitMu.Lock()
	if a.emitPending {
		a.emitMu.Unlock()
		return
	}
	a.emitPending = true
	a.emitMu.Unlock()

	go func() {
		time.Sleep(300 * time.Millisecond)
		a.emitMu.Lock()
		a.emitPending = false
		a.emitMu.Unlock()
		if a.started.Load() {
			a.broadcastSnapshot(a.GetLiveSnapshot())
		}
	}()
}

// bumpAndEmitNow tăng stateSeq ngay lập tức và phát snapshot mới nhất xuống UI sau các thao tác Thêm / Sửa / Xóa.
func (a *App) bumpAndEmitNow() {
	a.stateSeq.Add(1)
	if a.started.Load() {
		a.broadcastSnapshot(a.GetLiveSnapshot())
	}
}

// --- Bootstrap & Live Snapshot ---

type BootstrapPayload struct {
	StateSeq    uint64                   `json:"state_seq"`
	Layout      store.LayoutMeta         `json:"layout"`
	Summary     model.DashboardSummary   `json:"summary"`
	Rows        []model.AccountRow       `json:"rows"`
	Profiles    []model.FarmProfile      `json:"profiles"`
	Servers     []model.ServerConfig     `json:"servers"`
	Proxies     []model.ProxyItem        `json:"proxies"`
	Settings    model.AppSettings        `json:"settings"`
	LootReport  loot.LootReport          `json:"loot_report"`
	LootHistory []model.LootHistoryEntry `json:"loot_history"`
	Logs        []model.LogEntry         `json:"logs"`
	MapPresets  []store.MapPreset        `json:"map_presets"`
	SKHSets     []loot.SetMeta           `json:"skh_sets"`
}

type LiveSnapshot struct {
	StateSeq    uint64                   `json:"state_seq"`
	Summary     model.DashboardSummary   `json:"summary"`
	Rows        []model.AccountRow       `json:"rows"`
	LootReport  loot.LootReport          `json:"loot_report"`
	LootHistory []model.LootHistoryEntry `json:"loot_history"`
	Logs        []model.LogEntry         `json:"logs"`
}

func (a *App) GetBootstrap() BootstrapPayload {
	seq := a.stateSeq.Load()
	sum := a.mgr.GetSummary()
	if a.activeUIPort > 0 {
		sum.UIPort = a.activeUIPort
	}
	return BootstrapPayload{
		StateSeq:    seq,
		Layout:      store.GetLayoutMeta(),
		Summary:     sum,
		Rows:        a.mgr.GetAccountRows(),
		Profiles:    a.store.GetProfiles(),
		Servers:     a.store.GetServers(),
		Proxies:     a.store.GetProxies(),
		Settings:    a.store.GetSettings(),
		LootReport:  a.mgr.GetLootReport(),
		LootHistory: a.store.GetLootHistory(),
		Logs:        a.mgr.GetLogs(),
		MapPresets:  store.PresetSKHMaps(),
		SKHSets:     loot.AllSKHSets,
	}
}

func (a *App) GetLiveSnapshot() LiveSnapshot {
	seq := a.stateSeq.Load()
	sum := a.mgr.GetSummary()
	if a.activeUIPort > 0 {
		sum.UIPort = a.activeUIPort
	}
	return LiveSnapshot{
		StateSeq:    seq,
		Summary:     sum,
		Rows:        a.mgr.GetAccountRows(),
		LootReport:  a.mgr.GetLootReport(),
		LootHistory: a.store.GetLootHistory(),
		Logs:        a.mgr.GetLogs(),
	}
}
