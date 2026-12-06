package manager

import (
	"fmt"
	"hteam/modx-autobomong/internal/model"
	"hteam/modx-autobomong/internal/protocol"
	"strconv"
	"strings"
)

// DailyAccountView là snapshot gọn (thuần dữ liệu, không giữ lock) để DailyDispatcher tính ghép cặp 1-N.
type DailyAccountView struct {
	Key       string
	Name      string
	CharID    int
	ServerID  string
	Online    bool
	DailyOn   bool
	Role      int    // 0=Làm NV, 1=Acc nhả vàng, 2=Acc clone
	Need      string // "gold" | "kill" | ""
	Ready     bool
	Spot      string // "map|zone"
	ServeAll  bool
	ServeList string
}

// DailyDispatchLog sự kiện ghép cặp mới để ghi vào log QLTK.
type DailyDispatchLog struct {
	AccountKey string
	Message    string
}

// DailyDispatchResult kết quả ghép cặp cho toàn bộ dàn acc đang online.
type DailyDispatchResult struct {
	PeerByKey     map[string]string
	ClientsByKey  map[string]string
	ActivePairs   int
	HelpersReady  int
	Logs          []DailyDispatchLog
}

// DailyDispatcher port chuẩn 1-1 từ DailyDispatch.java:
// ghép acc Làm NV cần "gold"/"kill" với acc Phụ (Role 1/2) cùng server,
// giữ cặp cũ qua lastSpot kể cả lúc acc phụ chết về nhà bay lại, chọn acc phụ ít tải nhất.
type DailyDispatcher struct {
	pair     map[string]string // questKey -> helperKey
	lastSpot map[string]string // helperKey -> "map|zone"
}

func NewDailyDispatcher() *DailyDispatcher {
	return &DailyDispatcher{
		pair:     make(map[string]string),
		lastSpot: make(map[string]string),
	}
}

func (d *DailyDispatcher) Compute(accs []DailyAccountView) DailyDispatchResult {
	res := DailyDispatchResult{
		PeerByKey:    make(map[string]string),
		ClientsByKey: make(map[string]string),
	}

	helpers := make([]DailyAccountView, 0)
	byKey := make(map[string]DailyAccountView, len(accs))
	for _, a := range accs {
		byKey[a.Key] = a
		if a.Online {
			res.PeerByKey[a.Key] = ""
			res.ClientsByKey[a.Key] = ""
		}
		if !(a.Online && a.DailyOn && a.Role != 0) {
			delete(d.lastSpot, a.Key)
			continue
		}
		if a.Ready && a.CharID != 0 && dailySpotValid(a.Spot) {
			helpers = append(helpers, a)
			d.lastSpot[a.Key] = strings.TrimSpace(a.Spot)
		}
	}
	for k := range d.pair {
		if _, ok := byKey[k]; !ok {
			delete(d.pair, k)
		}
	}
	for k := range d.lastSpot {
		if _, ok := byKey[k]; !ok {
			delete(d.lastSpot, k)
		}
	}
	res.HelpersReady = len(helpers)

	load := make(map[string]int)
	clients := make(map[string][]string)
	clientSeen := make(map[string]map[string]bool)
	fresh := make([]DailyAccountView, 0)

	assign := func(q, h DailyAccountView) {
		spot := d.lastSpot[h.Key]
		if spot == "" {
			spot = h.Spot
		}
		sp := strings.Split(spot, "|")
		if len(sp) < 2 {
			return
		}
		res.PeerByKey[q.Key] = strings.TrimSpace(sp[0]) + "|" + strings.TrimSpace(sp[1]) + "|" + strconv.Itoa(h.CharID) + "|" + cleanDailyField(h.Name)
		load[h.Key]++
		res.ActivePairs++
		if q.CharID != 0 {
			cid := strconv.Itoa(q.CharID)
			if clientSeen[h.Key] == nil {
				clientSeen[h.Key] = make(map[string]bool)
			}
			if !clientSeen[h.Key][cid] {
				clientSeen[h.Key][cid] = true
				clients[h.Key] = append(clients[h.Key], cid)
			}
		}
	}

	// 1. Giữ cặp cũ còn sống trước (tránh giật acc nhặt chạy lung tung lúc acc phụ chết về nhà bay lại)
	for _, q := range accs {
		if !(q.Online && q.DailyOn && q.Role == 0) {
			delete(d.pair, q.Key)
			if q.Online && q.Role == 0 {
				res.PeerByKey[q.Key] = ""
			}
			continue
		}
		want := dailyWantRole(q.Need)
		if want == 0 {
			delete(d.pair, q.Key)
			res.PeerByKey[q.Key] = ""
			continue
		}
		hk, had := d.pair[q.Key]
		if had {
			h, exists := byKey[hk]
			if exists && d.lastSpot[h.Key] != "" && h.CharID != 0 && dailyHelperFits(h, q, want) {
				assign(q, h)
				continue
			}
			delete(d.pair, q.Key)
		}
		fresh = append(fresh, q)
	}

	// 2. Ghép mới: chọn acc phụ hợp lệ đang phục vụ ít acc nhất
	for _, q := range fresh {
		want := dailyWantRole(q.Need)
		bestIdx := -1
		bestLoad := int(^uint(0) >> 1)
		for i, h := range helpers {
			if !dailyHelperFits(h, q, want) {
				continue
			}
			l := load[h.Key]
			if l < bestLoad {
				bestLoad = l
				bestIdx = i
			}
		}
		if bestIdx < 0 {
			res.PeerByKey[q.Key] = ""
			continue
		}
		best := helpers[bestIdx]
		d.pair[q.Key] = best.Key
		roleLabel := "nhả vàng"
		if want == 2 {
			roleLabel = "clone"
		}
		res.Logs = append(res.Logs, DailyDispatchLog{
			AccountKey: q.Key,
			Message:    fmt.Sprintf("Ghép acc %s %s (%s)", roleLabel, best.Name, strings.ReplaceAll(best.Spot, "|", " K")),
		})
		assign(q, best)
	}

	for _, a := range accs {
		if !(a.Online && a.DailyOn && a.Role != 0) {
			continue
		}
		res.ClientsByKey[a.Key] = strings.Join(clients[a.Key], ",")
	}
	return res
}

func dailyWantRole(need string) int {
	switch strings.TrimSpace(strings.ToLower(need)) {
	case "gold":
		return 1
	case "kill":
		return 2
	default:
		return 0
	}
}

func dailyHelperFits(h, q DailyAccountView, want int) bool {
	if h.Role != want || h.Key == q.Key {
		return false
	}
	if strings.TrimSpace(h.ServerID) == "" || !strings.EqualFold(strings.TrimSpace(h.ServerID), strings.TrimSpace(q.ServerID)) {
		return false
	}
	if h.ServeAll {
		return true
	}
	nm := strings.ToLower(strings.TrimSpace(q.Name))
	if nm == "" {
		return false
	}
	parts := strings.FieldsFunc(h.ServeList, func(r rune) bool {
		return r == ',' || r == ';' || r == '|' || r == '\n' || r == '\r'
	})
	for _, p := range parts {
		if strings.ToLower(strings.TrimSpace(p)) == nm {
			return true
		}
	}
	return false
}

func dailySpotValid(spot string) bool {
	parts := strings.Split(strings.TrimSpace(spot), "|")
	if len(parts) < 2 {
		return false
	}
	m, err1 := strconv.Atoi(strings.TrimSpace(parts[0]))
	z, err2 := strconv.Atoi(strings.TrimSpace(parts[1]))
	return err1 == nil && err2 == nil && m >= 0 && z >= 0
}

func cleanDailyField(s string) string {
	s = strings.ReplaceAll(s, "|", " ")
	s = strings.ReplaceAll(s, "\n", " ")
	return strings.TrimSpace(s)
}

// runDailyDispatch gom snapshot runtime hiện tại, tính ghép cặp và CHỈ gửi gói TCP `daily_dispatch` khi có thay đổi.
func (m *Manager) runDailyDispatch() {
	accs := m.store.GetAccounts()
	profs := m.store.GetProfiles()
	profByID := make(map[string]model.FarmProfile, len(profs))
	for _, p := range profs {
		profByID[p.ID] = p
	}

	m.mu.RLock()
	views := make([]DailyAccountView, 0, len(accs))
	accUser := make(map[string]string, len(accs))
	for _, a := range accs {
		accUser[a.ID] = a.Username
		rt, ok := m.runtimes[a.ID]
		online := ok && rt.Connected && rt.Running
		p := profByID[a.ProfileID]
		charName := ""
		charID := 0
		need := ""
		ready := false
		spot := ""
		if ok {
			charName = rt.CharName
			charID = rt.CharID
			need = rt.DailyNeed
			ready = rt.DailyReady
			spot = rt.DailySpot
		}
		if charName == "" {
			charName = a.Username
		}
		views = append(views, DailyAccountView{
			Key:       a.ID,
			Name:      charName,
			CharID:    charID,
			ServerID:  a.ServerID,
			Online:    online,
			DailyOn:   p.DailyEnabled,
			Role:      a.DailyRole,
			Need:      need,
			Ready:     ready,
			Spot:      spot,
			ServeAll:  a.DailyServeAll || strings.TrimSpace(a.DailyServeList) == "",
			ServeList: a.DailyServeList,
		})
	}
	m.mu.RUnlock()

	type pendingCmd struct {
		accID   string
		peer    string
		clients string
	}
	var toSend []pendingCmd

	m.mu.Lock()
	if m.dailyDispatch == nil {
		m.dailyDispatch = NewDailyDispatcher()
	}
	res := m.dailyDispatch.Compute(views)
	stateChanged := m.dailyPairsActive != res.ActivePairs || m.dailyHelpersReady != res.HelpersReady
	m.dailyPairsActive = res.ActivePairs
	m.dailyHelpersReady = res.HelpersReady

	validKeys := make(map[string]bool, len(views))
	for _, v := range views {
		validKeys[v.Key] = true
		if !v.Online {
			delete(m.lastSentDailyPeer, v.Key)
			delete(m.lastSentDailyClients, v.Key)
			if rt, ok := m.runtimes[v.Key]; ok {
				if rt.DailyPeer != "" || rt.DailyClients != "" {
					rt.DailyPeer = ""
					rt.DailyClients = ""
					stateChanged = true
				}
			}
			continue
		}
		peer := res.PeerByKey[v.Key]
		cls := res.ClientsByKey[v.Key]
		prevPeer, okP := m.lastSentDailyPeer[v.Key]
		prevCls, okC := m.lastSentDailyClients[v.Key]
		if !okP || prevPeer != peer || !okC || prevCls != cls {
			m.lastSentDailyPeer[v.Key] = peer
			m.lastSentDailyClients[v.Key] = cls
			toSend = append(toSend, pendingCmd{accID: v.Key, peer: peer, clients: cls})
			stateChanged = true
		}
		if rt, ok := m.runtimes[v.Key]; ok {
			if rt.DailyPeer != peer || rt.DailyClients != cls {
				rt.DailyPeer = peer
				rt.DailyClients = cls
				stateChanged = true
			}
		}
	}
	for k := range m.lastSentDailyPeer {
		if !validKeys[k] {
			delete(m.lastSentDailyPeer, k)
		}
	}
	for k := range m.lastSentDailyClients {
		if !validKeys[k] {
			delete(m.lastSentDailyClients, k)
		}
	}
	m.mu.Unlock()

	for _, lg := range res.Logs {
		m.addLog("INFO", accUser[lg.AccountKey], "🤝 "+lg.Message)
		stateChanged = true
	}
	for _, cmd := range toSend {
		_ = m.hub.SendTo(cmd.accID, protocol.ServerCmd{
			Cmd: "daily_dispatch",
			Data: map[string]string{
				"peer":    cmd.peer,
				"clients": cmd.clients,
			},
		})
	}
	if stateChanged {
		m.notifyUI()
	}
}
