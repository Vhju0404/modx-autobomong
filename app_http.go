package main

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"hteam/modx-autobomong/internal/model"
	"io/fs"
	"net/http"
	"strings"
	"time"
)

// --- HTTP + SSE Local Web UI Server (Zero WebView2, Win 2012 R2 -> Win 11) ---

type rpcRequest struct {
	Args []json.RawMessage `json:"args"`
}

type rpcResponse struct {
	Result interface{} `json:"result,omitempty"`
	Error  string      `json:"error,omitempty"`
}

func decodeArg[T any](args []json.RawMessage, idx int) (T, error) {
	var zero T
	if idx >= len(args) || len(args[idx]) == 0 || string(args[idx]) == "null" {
		return zero, nil
	}
	var out T
	if err := json.Unmarshal(args[idx], &out); err != nil {
		return zero, fmt.Errorf("tham số #%d không hợp lệ: %w", idx+1, err)
	}
	return out, nil
}

func writeJSONResp(w http.ResponseWriter, status int, resp rpcResponse) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(resp)
}

func (a *App) HTTPHandler(frontendFS fs.FS, faviconICO []byte) http.Handler {
	mux := http.NewServeMux()
	fileServer := http.FileServer(http.FS(frontendFS))

	mux.HandleFunc("/api/events", func(w http.ResponseWriter, r *http.Request) {
		flusher, ok := w.(http.Flusher)
		if !ok {
			http.Error(w, "streaming unsupported", http.StatusInternalServerError)
			return
		}
		w.Header().Set("Content-Type", "text/event-stream")
		w.Header().Set("Cache-Control", "no-cache")
		w.Header().Set("Connection", "keep-alive")
		w.Header().Set("X-Accel-Buffering", "no")

		ch, unsub := a.SubscribeSSE()
		defer unsub()

		if b, err := json.Marshal(a.GetLiveSnapshot()); err == nil {
			_, _ = fmt.Fprintf(w, "event: state_update\ndata: %s\n\n", b)
			flusher.Flush()
		}

		keepalive := time.NewTicker(20 * time.Second)
		defer keepalive.Stop()

		for {
			select {
			case <-r.Context().Done():
				return
			case msg, alive := <-ch:
				if !alive {
					return
				}
				_, _ = fmt.Fprintf(w, "event: state_update\ndata: %s\n\n", msg)
				flusher.Flush()
			case <-keepalive.C:
				_, _ = fmt.Fprint(w, ": ping\n\n")
				flusher.Flush()
			}
		}
	})

	mux.HandleFunc("/api/", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			writeJSONResp(w, http.StatusMethodNotAllowed, rpcResponse{Error: "chỉ hỗ trợ POST"})
			return
		}
		method := strings.TrimPrefix(r.URL.Path, "/api/")
		r.Body = http.MaxBytesReader(w, r.Body, 10<<20)

		var req rpcRequest
		if r.ContentLength != 0 {
			if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
				writeJSONResp(w, http.StatusBadRequest, rpcResponse{Error: "JSON đầu vào không hợp lệ: " + err.Error()})
				return
			}
		}

		res, err := a.dispatchAPI(method, req.Args)
		if err != nil {
			writeJSONResp(w, http.StatusBadRequest, rpcResponse{Error: err.Error()})
			return
		}
		writeJSONResp(w, http.StatusOK, rpcResponse{Result: res})
	})

	mux.HandleFunc("/favicon.ico", func(w http.ResponseWriter, r *http.Request) {
		if len(faviconICO) > 0 {
			w.Header().Set("Content-Type", "image/x-icon")
			w.Header().Set("Cache-Control", "public, max-age=3600")
			_, _ = w.Write(faviconICO)
			return
		}
		http.NotFound(w, r)
	})

	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "no-cache")
		fileServer.ServeHTTP(w, r)
	})

	return mux
}

func (a *App) dispatchAPI(method string, args []json.RawMessage) (interface{}, error) {
	switch method {
	case "GetBootstrap":
		return a.GetBootstrap(), nil
	case "GetLiveSnapshot":
		return a.GetLiveSnapshot(), nil
	case "CheckProxyString":
		raw, err := decodeArg[string](args, 0)
		if err != nil {
			return nil, err
		}
		svID, err := decodeArg[string](args, 1)
		if err != nil {
			return nil, err
		}
		return a.CheckProxyString(raw, svID), nil
	case "AddAccountsBulk":
		req, err := decodeArg[BulkAddRequest](args, 0)
		if err != nil {
			return nil, err
		}
		return a.AddAccountsBulk(req)
	case "UpdateAccount":
		acc, err := decodeArg[model.Account](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.UpdateAccount(acc)
	case "BulkAssignAccounts":
		req, err := decodeArg[BulkAssignRequest](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.BulkAssignAccounts(req)
	case "DeleteAccounts":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.DeleteAccounts(ids)
	case "ResetDoneAccounts":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.ResetDoneAccounts(ids)
	case "ExportAccountsText":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		onlySKH, err := decodeArg[bool](args, 1)
		if err != nil {
			return nil, err
		}
		incPass, err := decodeArg[bool](args, 2)
		if err != nil {
			return nil, err
		}
		return a.ExportAccountsText(ids, onlySKH, incPass), nil
	case "ToggleAutoRun":
		on, err := decodeArg[bool](args, 0)
		if err != nil {
			return nil, err
		}
		a.ToggleAutoRun(on)
		return true, nil
	case "ToggleAutoRunWithMode":
		on, err := decodeArg[bool](args, 0)
		if err != nil {
			return nil, err
		}
		mode, err := decodeArg[string](args, 1)
		if err != nil {
			return nil, err
		}
		a.ToggleAutoRunWithMode(on, mode)
		return true, nil
	case "StartSelected":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		a.StartSelected(ids)
		return true, nil
	case "StartHeadless":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		a.StartHeadless(ids)
		return true, nil
	case "StartVisible":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		a.StartVisible(ids)
		return true, nil
	case "StopSelected":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		a.StopSelected(ids)
		return true, nil
	case "StopAllTabs":
		a.StopAllTabs()
		return true, nil
	case "RestartSelected":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		a.RestartSelected(ids)
		return true, nil
	case "SendHotCommand":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		cmd, err := decodeArg[string](args, 1)
		if err != nil {
			return nil, err
		}
		arg, err := decodeArg[string](args, 2)
		if err != nil {
			return nil, err
		}
		return a.SendHotCommand(ids, cmd, arg), nil
	case "FocusWindow":
		id, err := decodeArg[string](args, 0)
		if err != nil {
			return nil, err
		}
		a.FocusWindow(id)
		return true, nil
	case "ArrangeWindows":
		a.ArrangeWindows()
		return true, nil
	case "SaveProfile":
		prof, err := decodeArg[model.FarmProfile](args, 0)
		if err != nil {
			return nil, err
		}
		return a.SaveProfile(prof)
	case "DeleteProfile":
		id, err := decodeArg[string](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.DeleteProfile(id)
	case "ImportProxies":
		raw, err := decodeArg[string](args, 0)
		if err != nil {
			return nil, err
		}
		defType, err := decodeArg[string](args, 1)
		if err != nil {
			return nil, err
		}
		return a.ImportProxies(raw, defType)
	case "CheckAllProxies":
		return a.CheckAllProxies()
	case "DeleteDeadProxies":
		return a.DeleteDeadProxies()
	case "DeleteProxies":
		ids, err := decodeArg[[]string](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.DeleteProxies(ids)
	case "SaveServers":
		list, err := decodeArg[[]model.ServerConfig](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.SaveServers(list)
	case "ResetDefaultServers":
		return a.ResetDefaultServers()
	case "SaveSettings":
		cfg, err := decodeArg[model.AppSettings](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.SaveSettings(cfg)
	case "TogglePrivacyMode":
		on, err := decodeArg[bool](args, 0)
		if err != nil {
			return nil, err
		}
		return nil, a.TogglePrivacyMode(on)
	case "TestTelegram":
		return nil, a.TestTelegram()
	case "CheckCaptchaKey":
		rawURL, err := decodeArg[string](args, 0)
		if err != nil {
			return nil, err
		}
		apiKey, err := decodeArg[string](args, 1)
		if err != nil {
			return nil, err
		}
		return a.CheckCaptchaKey(rawURL, apiKey), nil
	case "ClearLogs":
		a.ClearLogs()
		return true, nil
	case "OpenDataFolder":
		a.OpenDataFolder()
		return true, nil
	case "ShutdownApp":
		a.ShutdownApp()
		return true, nil
	default:
		return nil, fmt.Errorf("không tìm thấy API: %s", method)
	}
}

func newID(prefix string) string {
	b := make([]byte, 5)
	_, _ = rand.Read(b)
	return fmt.Sprintf("%s_%s", prefix, hex.EncodeToString(b))
}
