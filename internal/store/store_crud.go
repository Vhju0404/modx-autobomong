package store

import (
	"encoding/json"
	"errors"
	"fmt"
	"hteam/modx-autobomong/internal/model"
	"os"
	"path/filepath"
)

func (s *Store) GetAccounts() []model.Account {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.Account, len(s.Accounts))
	copy(out, s.Accounts)
	return out
}

func (s *Store) GetAccountByID(id string) (model.Account, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, a := range s.Accounts {
		if a.ID == id {
			return a, true
		}
	}
	return model.Account{}, false
}

func (s *Store) SaveAccounts(list []model.Account) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.Accounts = make([]model.Account, len(list))
	copy(s.Accounts, list)
	return s.persistAccountsLocked()
}

func (s *Store) UpdateAccount(acc model.Account) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID == acc.ID {
			if acc.Password == "" {
				acc.Password = s.Accounts[i].Password
			}
			s.Accounts[i] = acc
			return s.persistAccountsLocked()
		}
	}
	s.Accounts = append(s.Accounts, acc)
	return s.persistAccountsLocked()
}

func (s *Store) DeleteAccounts(ids []string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
		_ = os.Remove(filepath.Join(s.RuntimeDir(), fmt.Sprintf("profile_%s.json", id)))
	}
	kept := make([]model.Account, 0, len(s.Accounts))
	for _, a := range s.Accounts {
		if !del[a.ID] {
			kept = append(kept, a)
		}
	}
	s.Accounts = kept

	// Dọn luôn lịch sử loot của các acc vừa xóa để Kho SKH & tổng quan đồng bộ 100%
	if len(s.LootHistory) > 0 {
		keptHist := make([]model.LootHistoryEntry, 0, len(s.LootHistory))
		for _, h := range s.LootHistory {
			if !del[h.AccountID] {
				keptHist = append(keptHist, h)
			}
		}
		if len(keptHist) != len(s.LootHistory) {
			s.LootHistory = keptHist
			_ = writeJSONAtomic(filepath.Join(s.dataDir, "loot_history.json"), s.LootHistory)
		}
	}

	return s.persistAccountsLocked()
}

func (s *Store) DeleteLootHistoryByAccounts(ids []string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if len(ids) == 0 || len(s.LootHistory) == 0 {
		return nil
	}
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
	}
	kept := make([]model.LootHistoryEntry, 0, len(s.LootHistory))
	for _, h := range s.LootHistory {
		if !del[h.AccountID] {
			kept = append(kept, h)
		}
	}
	if len(kept) == len(s.LootHistory) {
		return nil
	}
	s.LootHistory = kept
	return writeJSONAtomic(filepath.Join(s.dataDir, "loot_history.json"), s.LootHistory)
}

func (s *Store) MarkAccountDone(id string, done bool, reason string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID == id {
			s.Accounts[i].Done = done
			s.Accounts[i].DoneReason = reason
			return s.persistAccountsLocked()
		}
	}
	return nil
}

// UpdateAccountDailyDoneDate lưu ngày hoàn thành hết NV Bò Mộng (YYYY-MM-DD) để qua 0h tự làm lại.
func (s *Store) UpdateAccountDailyDoneDate(id string, doneDate string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID == id {
			if s.Accounts[i].DailyDoneDate == doneDate {
				return nil
			}
			s.Accounts[i].DailyDoneDate = doneDate
			return s.persistAccountsLocked()
		}
	}
	return nil
}

// UpdateAccountTitleInfo lưu tên & mốc hết hạn danh hiệu xuống accounts.json để nhớ xuyên các lần mở lại game.
func (s *Store) UpdateAccountTitleInfo(id string, titleName string, expiryMs int64) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID == id {
			if s.Accounts[i].TitleName == titleName && s.Accounts[i].TitleExpiryMs == expiryMs {
				return nil
			}
			s.Accounts[i].TitleName = titleName
			s.Accounts[i].TitleExpiryMs = expiryMs
			return s.persistAccountsLocked()
		}
	}
	return nil
}

func (s *Store) persistAccountsLocked() error {
	disk := make([]model.Account, 0, len(s.Accounts))
	for _, a := range s.Accounts {
		enc, err := s.encrypt(a.Password)
		if err != nil {
			return err
		}
		copyAcc := a
		copyAcc.Password = ""
		copyAcc.PasswordEnc = enc
		disk = append(disk, copyAcc)
	}
	return writeJSONAtomic(filepath.Join(s.dataDir, "accounts.json"), disk)
}

func (s *Store) GetProfiles() []model.FarmProfile {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.FarmProfile, len(s.Profiles))
	copy(out, s.Profiles)
	return out
}

func (s *Store) GetProfileByID(id string) (model.FarmProfile, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, p := range s.Profiles {
		if p.ID == id {
			return p, true
		}
	}
	if len(s.Profiles) > 0 {
		return s.Profiles[0], true
	}
	return model.FarmProfile{}, false
}

func (s *Store) SaveProfile(p model.FarmProfile) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Profiles {
		if s.Profiles[i].ID == p.ID {
			s.Profiles[i] = p
			return writeJSONAtomic(filepath.Join(s.dataDir, "profiles.json"), s.Profiles)
		}
	}
	s.Profiles = append(s.Profiles, p)
	return writeJSONAtomic(filepath.Join(s.dataDir, "profiles.json"), s.Profiles)
}

func (s *Store) DeleteProfile(id string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if len(s.Profiles) <= 1 {
		return errors.New("cần giữ lại ít nhất 1 Profile")
	}
	kept := make([]model.FarmProfile, 0, len(s.Profiles))
	for _, p := range s.Profiles {
		if p.ID != id {
			kept = append(kept, p)
		}
	}
	s.Profiles = kept
	if err := writeJSONAtomic(filepath.Join(s.dataDir, "profiles.json"), s.Profiles); err != nil {
		return err
	}
	// Chuyển các tài khoản đang trỏ vào Profile vừa xóa sang Profile mặc định đầu tiên
	if len(s.Profiles) > 0 {
		fallbackID := s.Profiles[0].ID
		changed := false
		for i := range s.Accounts {
			if s.Accounts[i].ProfileID == id {
				s.Accounts[i].ProfileID = fallbackID
				changed = true
			}
		}
		if changed {
			_ = s.persistAccountsLocked()
		}
	}
	return nil
}

func (s *Store) GetProxies() []model.ProxyItem {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ProxyItem, len(s.Proxies))
	copy(out, s.Proxies)
	return out
}

func (s *Store) SaveProxies(list []model.ProxyItem) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.Proxies = make([]model.ProxyItem, len(list))
	copy(s.Proxies, list)
	return writeJSONAtomic(filepath.Join(s.dataDir, "proxies.json"), s.Proxies)
}

func (s *Store) GetServers() []model.ServerConfig {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ServerConfig, len(s.Servers))
	copy(out, s.Servers)
	return out
}

func (s *Store) GetServerByID(id string) (model.ServerConfig, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, sv := range s.Servers {
		if sv.ID == id {
			return sv, true
		}
	}
	if len(s.Servers) > 0 {
		return s.Servers[0], true
	}
	return model.ServerConfig{}, false
}

func (s *Store) SaveServers(list []model.ServerConfig) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.Servers = make([]model.ServerConfig, len(list))
	copy(s.Servers, list)
	return writeJSONAtomic(filepath.Join(s.dataDir, "servers.json"), s.Servers)
}

func (s *Store) GetSettings() model.AppSettings {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := s.Settings
	if len(s.Settings.ScheduleWindows) > 0 {
		out.ScheduleWindows = append([]model.TimeWindow(nil), s.Settings.ScheduleWindows...)
	}
	return out
}

func (s *Store) SaveSettings(cfg model.AppSettings) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if cfg.SocketPort <= 0 {
		cfg.SocketPort = 20288
	}
	if cfg.UIPort <= 0 || cfg.UIPort > 65535 {
		cfg.UIPort = 20289
	}
	if cfg.MaxTabs <= 0 {
		cfg.MaxTabs = 5
	}
	if cfg.MaxTabRamMB < 0 {
		cfg.MaxTabRamMB = 0
	}
	if cfg.WindowWidth < 180 {
		cfg.WindowWidth = 380
	} else if cfg.WindowWidth > 1920 {
		cfg.WindowWidth = 1920
	}
	if cfg.WindowHeight < 120 {
		cfg.WindowHeight = 240
	} else if cfg.WindowHeight > 1080 {
		cfg.WindowHeight = 1080
	}
	if len(cfg.ScheduleWindows) == 0 {
		cfg.ScheduleWindows = []model.TimeWindow{}
	} else {
		cfg.ScheduleWindows = append([]model.TimeWindow(nil), cfg.ScheduleWindows...)
	}
	s.Settings = cfg
	return writeJSONAtomic(filepath.Join(s.dataDir, "settings.json"), s.Settings)
}

func (s *Store) AppendLootHistory(entry model.LootHistoryEntry) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.LootHistory = append([]model.LootHistoryEntry{entry}, s.LootHistory...)
	if len(s.LootHistory) > 1000 {
		s.LootHistory = s.LootHistory[:1000]
	}
	return writeJSONAtomic(filepath.Join(s.dataDir, "loot_history.json"), s.LootHistory)
}

func (s *Store) GetLootHistory() []model.LootHistoryEntry {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.LootHistoryEntry, len(s.LootHistory))
	copy(out, s.LootHistory)
	return out
}

func readJSON(path string, target interface{}) error {
	b, err := os.ReadFile(path)
	if err != nil {
		return err
	}
	return json.Unmarshal(b, target)
}

func writeJSONAtomic(path string, v interface{}) error {
	b, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(path, b)
}

func atomicWriteFile(path string, data []byte) error {
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, data, 0o600); err != nil {
		return err
	}
	if err := os.Rename(tmp, path); err != nil {
		// Windows fallback nếu đích đang được mở đọc
		_ = os.Remove(path)
		if err2 := os.Rename(tmp, path); err2 != nil {
			_ = os.Remove(tmp)
			return fmt.Errorf("atomic rename failed: %w", err2)
		}
	}
	return nil
}
