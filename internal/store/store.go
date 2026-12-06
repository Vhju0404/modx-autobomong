package store

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/rand"
	"encoding/base64"
	"errors"
	"hteam/modx-autobomong/internal/model"
	"io"
	"os"
	"path/filepath"
	"strings"
	"sync"
)

// Store quản lý toàn bộ dữ liệu bền vững dạng JSON atomic trong thư mục data/.
type Store struct {
	mu      sync.RWMutex
	dataDir string
	aead    cipher.AEAD

	Accounts    []model.Account          `json:"-"`
	Profiles    []model.FarmProfile      `json:"-"`
	Proxies     []model.ProxyItem        `json:"-"`
	Servers     []model.ServerConfig     `json:"-"`
	Settings    model.AppSettings        `json:"-"`
	LootHistory []model.LootHistoryEntry `json:"-"`
}

// New mở hoặc khởi tạo thư mục data/ với cấu hình mặc định chuẩn NRO chính.
func New(dataDir string) (*Store, error) {
	if err := os.MkdirAll(filepath.Join(dataDir, "runtime"), 0o755); err != nil {
		return nil, err
	}
	aead, err := loadOrCreateKey(filepath.Join(dataDir, ".vault.key"))
	if err != nil {
		return nil, err
	}

	s := &Store{
		dataDir: dataDir,
		aead:    aead,
	}
	if err := s.LoadAll(); err != nil {
		return nil, err
	}
	return s, nil
}

func (s *Store) DataDir() string {
	return s.dataDir
}

func (s *Store) RuntimeDir() string {
	return filepath.Join(s.dataDir, "runtime")
}

func loadOrCreateKey(path string) (cipher.AEAD, error) {
	var rawKey []byte
	if b, err := os.ReadFile(path); err == nil && len(b) == 32 {
		rawKey = b
	} else {
		rawKey = make([]byte, 32)
		if _, err := io.ReadFull(rand.Reader, rawKey); err != nil {
			return nil, err
		}
		if err := atomicWriteFile(path, rawKey); err != nil {
			return nil, err
		}
	}
	block, err := aes.NewCipher(rawKey)
	if err != nil {
		return nil, err
	}
	return cipher.NewGCM(block)
}

func (s *Store) encrypt(plain string) (string, error) {
	if plain == "" {
		return "", nil
	}
	nonce := make([]byte, s.aead.NonceSize())
	if _, err := io.ReadFull(rand.Reader, nonce); err != nil {
		return "", err
	}
	ct := s.aead.Seal(nonce, nonce, []byte(plain), nil)
	return base64.StdEncoding.EncodeToString(ct), nil
}

func (s *Store) decrypt(enc string) (string, error) {
	if enc == "" {
		return "", nil
	}
	raw, err := base64.StdEncoding.DecodeString(enc)
	if err != nil {
		return "", err
	}
	ns := s.aead.NonceSize()
	if len(raw) < ns {
		return "", errors.New("ciphertext quá ngắn")
	}
	pt, err := s.aead.Open(nil, raw[:ns], raw[ns:], nil)
	if err != nil {
		return "", err
	}
	return string(pt), nil
}

// LoadAll nạp dữ liệu từ đĩa, tự seed mặc định nếu chưa có file.
func (s *Store) LoadAll() error {
	s.mu.Lock()
	defer s.mu.Unlock()

	if err := readJSON(filepath.Join(s.dataDir, "servers.json"), &s.Servers); err != nil || len(s.Servers) == 0 {
		s.Servers = DefaultOfficialServers()
		_ = writeJSONAtomic(filepath.Join(s.dataDir, "servers.json"), s.Servers)
	} else if s.syncOfficialServersLocked() {
		_ = writeJSONAtomic(filepath.Join(s.dataDir, "servers.json"), s.Servers)
	}

	if err := readJSON(filepath.Join(s.dataDir, "profiles.json"), &s.Profiles); err != nil || len(s.Profiles) == 0 {
		s.Profiles = DefaultFarmProfiles()
		_ = writeJSONAtomic(filepath.Join(s.dataDir, "profiles.json"), s.Profiles)
	} else {
		// Chuẩn hóa AttackSkillMode mặc định & bổ sung 4 kịch bản mẫu nếu dữ liệu cũ chỉ mới có 1 profile
		dirtyProf := false
		if len(s.Profiles) == 1 && s.Profiles[0].ID == "prof_bm_full" {
			defs := DefaultFarmProfiles()
			for _, dp := range defs {
				if dp.ID != "prof_bm_full" {
					s.Profiles = append(s.Profiles, dp)
					dirtyProf = true
				}
			}
		}
		for i := range s.Profiles {
			if s.Profiles[i].AttackSkillMode == "" {
				s.Profiles[i].AttackSkillMode = "punch_only"
				if len(s.Profiles[i].AttackSkillSlots) == 0 {
					s.Profiles[i].AttackSkillSlots = []int{1}
				}
				dirtyProf = true
			}
			if s.Profiles[i].DailyNpcMap <= 0 {
				s.Profiles[i].DailyNpcMap = 47
				s.Profiles[i].DailyNpcId = 17
				dirtyProf = true
			}
		}
		if dirtyProf {
			_ = writeJSONAtomic(filepath.Join(s.dataDir, "profiles.json"), s.Profiles)
		}
	}

	if err := readJSON(filepath.Join(s.dataDir, "settings.json"), &s.Settings); err != nil || s.Settings.SocketPort == 0 {
		s.Settings = DefaultAppSettings()
		_ = writeJSONAtomic(filepath.Join(s.dataDir, "settings.json"), s.Settings)
	} else {
		dirty := false
		if s.Settings.UIPort <= 0 {
			s.Settings.UIPort = 20289
			if s.Settings.MaxTabRamMB == 0 {
				s.Settings.MaxTabRamMB = 380
			}
			dirty = true
		}
		if s.Settings.ScheduleWindows == nil {
			s.Settings.ScheduleWindows = DefaultScheduleWindows()
			dirty = true
		}
		if s.Settings.GameExePath == "" || !strings.HasSuffix(strings.ToLower(s.Settings.GameExePath), "nroclient250.exe") {
			s.Settings.GameExePath = `game\NroClient250.exe`
			dirty = true
		}
		if dirty {
			_ = writeJSONAtomic(filepath.Join(s.dataDir, "settings.json"), s.Settings)
		}
	}

	_ = readJSON(filepath.Join(s.dataDir, "proxies.json"), &s.Proxies)
	if s.Proxies == nil {
		s.Proxies = []model.ProxyItem{}
	}

	var diskAccounts []model.Account
	_ = readJSON(filepath.Join(s.dataDir, "accounts.json"), &diskAccounts)
	s.Accounts = make([]model.Account, 0, len(diskAccounts))
	for _, a := range diskAccounts {
		if a.PasswordEnc != "" {
			if pw, err := s.decrypt(a.PasswordEnc); err == nil {
				a.Password = pw
			}
		}
		s.Accounts = append(s.Accounts, a)
	}

	_ = readJSON(filepath.Join(s.dataDir, "loot_history.json"), &s.LootHistory)
	if s.LootHistory == nil {
		s.LootHistory = []model.LootHistoryEntry{}
	}
	s.pruneOrphanDataLocked()
	return nil
}

// pruneOrphanDataLocked dọn sạch file runtime/profile_*.json và lịch sử loot mồ côi của các acc đã xóa.
func (s *Store) pruneOrphanDataLocked() {
	validIDs := make(map[string]bool, len(s.Accounts))
	for _, a := range s.Accounts {
		validIDs[a.ID] = true
	}

	// Dọn loot_history của các acc không còn trong accounts.json
	if len(s.LootHistory) > 0 {
		keptHist := make([]model.LootHistoryEntry, 0, len(s.LootHistory))
		for _, h := range s.LootHistory {
			if h.AccountID == "" || validIDs[h.AccountID] {
				keptHist = append(keptHist, h)
			}
		}
		if len(keptHist) != len(s.LootHistory) {
			s.LootHistory = keptHist
			_ = writeJSONAtomic(filepath.Join(s.dataDir, "loot_history.json"), s.LootHistory)
		}
	}

	// Dọn data/runtime/profile_<deletedID>.json
	entries, err := os.ReadDir(s.RuntimeDir())
	if err == nil {
		for _, e := range entries {
			if e.IsDir() {
				continue
			}
			name := e.Name()
			if len(name) > len("profile_.json") && name[:8] == "profile_" && name[len(name)-5:] == ".json" {
				id := name[8 : len(name)-5]
				if !validIDs[id] {
					_ = os.Remove(filepath.Join(s.RuntimeDir(), name))
				}
			}
		}
	}
}
