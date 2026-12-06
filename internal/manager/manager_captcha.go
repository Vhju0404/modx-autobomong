package manager

import (
	"context"
	"fmt"
	"hteam/modx-autobomong/internal/captcha"
	"hteam/modx-autobomong/internal/protocol"
	"strings"
	"sync"
	"time"
)

type captchaGateState struct {
	mu       sync.Mutex
	inFlight map[string]bool
	lastAt   map[string]time.Time
	lastWarn map[string]time.Time
}

var globalCaptchaGate = &captchaGateState{
	inFlight: make(map[string]bool),
	lastAt:   make(map[string]time.Time),
	lastWarn: make(map[string]time.Time),
}

func (m *Manager) handleCaptcha(accountID string, req protocol.CaptchaPayload) {
	acc, hasAcc := m.store.GetAccountByID(accountID)
	if !hasAcc {
		return
	}
	uname := acc.Username
	cfg := m.store.GetSettings()

	if !cfg.CaptchaAutoSolve {
		return
	}

	apiKey := strings.TrimSpace(cfg.CaptchaAPIKey)
	apiURL := captcha.EffectiveURL(cfg.CaptchaURL)
	if apiKey == "" && strings.EqualFold(apiURL, captcha.DefaultAPIURL) {
		globalCaptchaGate.mu.Lock()
		shouldWarn := time.Since(globalCaptchaGate.lastWarn[accountID]) >= 15*time.Second
		if shouldWarn {
			globalCaptchaGate.lastWarn[accountID] = time.Now()
		}
		globalCaptchaGate.mu.Unlock()
		if shouldWarn {
			m.addLog("WARN", uname, "Gáº·p Captcha nhÆ°ng chÆ°a nháº­p API Key Captcha á»Ÿ tab CÃ i Äáº·t!")
		}
		_ = m.hub.SendTo(accountID, protocol.ServerCmd{
			Cmd:  "captcha_answer",
			Data: map[string]string{"request_id": req.RequestID, "error": "ChÆ°a nháº­p API Key Captcha"},
		})
		return
	}

	globalCaptchaGate.mu.Lock()
	if globalCaptchaGate.inFlight[accountID] || time.Since(globalCaptchaGate.lastAt[accountID]) < 2500*time.Millisecond {
		globalCaptchaGate.mu.Unlock()
		return
	}
	globalCaptchaGate.inFlight[accountID] = true
	globalCaptchaGate.lastAt[accountID] = time.Now()
	globalCaptchaGate.mu.Unlock()

	go func() {
		defer func() {
			globalCaptchaGate.mu.Lock()
			delete(globalCaptchaGate.inFlight, accountID)
			globalCaptchaGate.mu.Unlock()
		}()

		ctx, cancel := context.WithTimeout(m.ctx, 16*time.Second)
		defer cancel()

		ans, ms, err := captcha.SolveBase64(ctx, apiURL, apiKey, req.ImageB64)
		if err != nil {
			m.addLog("WARN", uname, fmt.Sprintf("Giáº£i Captcha lá»—i (%dms): %s", ms, err.Error()))
			_ = m.hub.SendTo(accountID, protocol.ServerCmd{
				Cmd:  "captcha_answer",
				Data: map[string]string{"request_id": req.RequestID, "error": err.Error()},
			})
			return
		}

		m.mu.Lock()
		rt := m.getOrCreateRuntimeLocked(accountID)
		appendAccHistoryLocked(rt, fmt.Sprintf("[CAPTCHA] ÄÃ£ giáº£i %s (%dms)", ans, ms))
		m.mu.Unlock()
		m.addLog("INFO", uname, fmt.Sprintf("ÄÃ£ giáº£i Captcha: %s (%dms)", ans, ms))

		_ = m.hub.SendTo(accountID, protocol.ServerCmd{
			Cmd:  "captcha_answer",
			Data: map[string]string{"request_id": req.RequestID, "answer": ans},
		})
		m.notifyUI()
	}()
}

// CheckCaptchaKey kiá»ƒm tra sá»‘ng/cháº¿t API Key Captcha trá»±c tiáº¿p tá»« QLTK.
func (m *Manager) CheckCaptchaKey(rawURL, apiKey string) captcha.CheckResult {
	ctx, cancel := context.WithTimeout(m.ctx, 10*time.Second)
	defer cancel()
	return captcha.CheckKey(ctx, rawURL, apiKey)
}
