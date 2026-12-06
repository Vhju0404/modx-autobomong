package main

import (
	"context"
	"errors"
	"fmt"
	"hteam/modx-autobomong/internal/captcha"
	"hteam/modx-autobomong/internal/launcher"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/proxy"
	"hteam/modx-autobomong/internal/store"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

// --- Điều Khiển Chạy & Lệnh Nóng ---

func (a *App) ToggleAutoRun(on bool) {
	a.mgr.SetAutoRunning(on)
}

func (a *App) ToggleAutoRunWithMode(on bool, mode string) {
	a.mgr.SetAutoRunningWithMode(on, mode)
}

func (a *App) StartSelected(ids []string) {
	a.mgr.ResetCircuitBreaker(ids)
	a.mgr.StartAccounts(ids)
}

func (a *App) StartHeadless(ids []string) {
	a.mgr.StartHeadless(ids)
}

func (a *App) StartVisible(ids []string) {
	a.mgr.StartVisible(ids)
}

func (a *App) StopSelected(ids []string) {
	a.mgr.StopAccounts(ids)
}

func (a *App) StopAllTabs() {
	a.mgr.SetAutoRunning(false)
	a.mgr.StopAllTabs()
}

func (a *App) RestartSelected(ids []string) {
	a.mgr.RestartAccounts(ids)
}

func (a *App) SendHotCommand(ids []string, cmd string, arg string) int {
	var data interface{}
	if cmd == "switch_zone" && strings.TrimSpace(arg) != "" {
		if z, err := strconv.Atoi(strings.TrimSpace(arg)); err == nil {
			data = map[string]int{"zone_id": z}
		}
	}
	return a.mgr.SendHotCommand(ids, cmd, data)
}

func (a *App) FocusWindow(accountID string) {
	a.mgr.FocusAccountWindow(accountID)
}

func (a *App) ArrangeWindows() {
	a.mgr.ArrangeAllWindows()
}

// --- Farm Profiles ---

func (a *App) SaveProfile(prof model.FarmProfile) (model.FarmProfile, error) {
	if strings.TrimSpace(prof.Name) == "" {
		return model.FarmProfile{}, errors.New("tên Profile không được trống")
	}
	if prof.ID == "" {
		prof.ID = newID("prof")
	}
	if prof.GameSpeed < 1.0 {
		prof.GameSpeed = 1.0
	}
	if prof.TargetFPS < 8 {
		prof.TargetFPS = 13
	}
	if err := a.store.SaveProfile(prof); err != nil {
		return model.FarmProfile{}, err
	}
	a.mgr.PushProfileUpdate(prof)
	a.scheduleUIEmit()
	return prof, nil
}

func (a *App) DeleteProfile(id string) error {
	if err := a.store.DeleteProfile(id); err != nil {
		return err
	}
	a.scheduleUIEmit()
	return nil
}

// --- Proxy Manager ---

func (a *App) ImportProxies(rawText string, defaultType string) (int, error) {
	existing := a.store.GetProxies()
	seen := make(map[string]bool, len(existing))
	for _, p := range existing {
		seen[fmt.Sprintf("%s:%d:%s", p.Host, p.Port, p.Username)] = true
	}

	added := 0
	for _, line := range strings.Split(rawText, "\n") {
		p, err := proxy.ParseLine(line, defaultType)
		if err != nil {
			continue
		}
		k := fmt.Sprintf("%s:%d:%s", p.Host, p.Port, p.Username)
		if seen[k] {
			continue
		}
		seen[k] = true
		p.ID = newID("prx")
		existing = append(existing, p)
		added++
	}
	if err := a.store.SaveProxies(existing); err != nil {
		return 0, err
	}
	a.scheduleUIEmit()
	return added, nil
}

func (a *App) CheckAllProxies() ([]model.ProxyItem, error) {
	list := a.store.GetProxies()
	if len(list) == 0 {
		return list, nil
	}
	targetHost := "dragon1.teamobi.com"
	targetPort := 14445
	if svs := a.store.GetServers(); len(svs) > 0 {
		targetHost = svs[0].Host
		targetPort = svs[0].Port
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	checked := proxy.CheckBatch(ctx, list, targetHost, targetPort, 16)
	if err := a.store.SaveProxies(checked); err != nil {
		return nil, err
	}
	a.scheduleUIEmit()
	return checked, nil
}

func (a *App) DeleteDeadProxies() (int, error) {
	list := a.store.GetProxies()
	kept := make([]model.ProxyItem, 0, len(list))
	removed := 0
	for _, p := range list {
		if p.Status == "die" {
			removed++
			continue
		}
		kept = append(kept, p)
	}
	if err := a.store.SaveProxies(kept); err != nil {
		return 0, err
	}
	a.scheduleUIEmit()
	return removed, nil
}

func (a *App) DeleteProxies(ids []string) error {
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
	}
	list := a.store.GetProxies()
	kept := make([]model.ProxyItem, 0, len(list))
	for _, p := range list {
		if !del[p.ID] {
			kept = append(kept, p)
		}
	}
	if err := a.store.SaveProxies(kept); err != nil {
		return err
	}
	a.scheduleUIEmit()
	return nil
}

// --- Servers, Settings & Utils ---

func (a *App) SaveServers(list []model.ServerConfig) error {
	for i := range list {
		if list[i].ID == "" {
			list[i].ID = newID("sv")
		}
		if list[i].Port <= 0 {
			list[i].Port = 14445
		}
	}
	if err := a.store.SaveServers(list); err != nil {
		return err
	}
	a.scheduleUIEmit()
	return nil
}

func (a *App) ResetDefaultServers() ([]model.ServerConfig, error) {
	def := store.DefaultOfficialServers()
	if err := a.store.SaveServers(def); err != nil {
		return nil, err
	}
	a.scheduleUIEmit()
	return def, nil
}

func (a *App) SaveSettings(cfg model.AppSettings) error {
	prev := a.store.GetSettings()
	if err := a.store.SaveSettings(cfg); err != nil {
		return err
	}
	if prev.WindowWidth != cfg.WindowWidth || prev.WindowHeight != cfg.WindowHeight {
		go a.mgr.ArrangeAllWindows()
	}
	a.bumpAndEmitNow()
	return nil
}

func (a *App) TogglePrivacyMode(on bool) error {
	cfg := a.store.GetSettings()
	cfg.PrivacyMode = on
	if err := a.store.SaveSettings(cfg); err != nil {
		return err
	}
	a.mgr.SetPrivacyMode(on)
	return nil
}

func (a *App) TestTelegram() error {
	return a.mgr.TestTelegram()
}

func (a *App) CheckCaptchaKey(rawURL, apiKey string) captcha.CheckResult {
	return a.mgr.CheckCaptchaKey(rawURL, apiKey)
}

func (a *App) ClearLogs() {
	a.mgr.ClearLogs()
}

func (a *App) OpenDataFolder() {
	dir, _ := filepath.Abs(a.store.DataDir())
	cmd := exec.Command("explorer", dir)
	if err := cmd.Start(); err == nil {
		go func() { _ = cmd.Wait() }()
	}
}

func (a *App) ShutdownApp() {
	go func() {
		time.Sleep(150 * time.Millisecond)
		launcher.RequestTrayQuit()
	}()
}
