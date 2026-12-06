//go:build windows

package launcher

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unsafe"

	"hteam/modx-autobomong/internal/model"
)

var (
	kernel32                  = syscall.NewLazyDLL("kernel32.dll")
	procCreateMutexW          = kernel32.NewProc("CreateMutexW")
	psapi                     = syscall.NewLazyDLL("psapi.dll")
	procGetProcessMemoryInfo  = psapi.NewProc("GetProcessMemoryInfo")
	procEmptyWorkingSet       = psapi.NewProc("EmptyWorkingSet")
	user32                    = syscall.NewLazyDLL("user32.dll")
	procEnumWindows           = user32.NewProc("EnumWindows")
	procGetWindowThreadProcID = user32.NewProc("GetWindowThreadProcessId")
	procIsWindowVisible       = user32.NewProc("IsWindowVisible")
	procGetWindowTextW        = user32.NewProc("GetWindowTextW")
	procGetClassNameW         = user32.NewProc("GetClassNameW")
	procSetWindowTextW        = user32.NewProc("SetWindowTextW")
	procMoveWindow            = user32.NewProc("MoveWindow")
	procGetWindowRect         = user32.NewProc("GetWindowRect")
	procSetForegroundWindow   = user32.NewProc("SetForegroundWindow")
	procShowWindow            = user32.NewProc("ShowWindow")
	procSystemParametersInfoW = user32.NewProc("SystemParametersInfoW")
	procIsHungAppWindow       = user32.NewProc("IsHungAppWindow")
	procPostMessageW          = user32.NewProc("PostMessageW")
)

const (
	swRestore               = 9
	spiGetWorkArea          = 0x0030
	wmClose                 = 0x0010
	processQueryLimitedInfo = 0x1000
	processQueryInformation = 0x0400
	processVMRead           = 0x0010
	processSetQuota         = 0x0100
	processTerminate        = 0x0001
	errorAlreadyExists      = 183
)

type rect struct {
	Left, Top, Right, Bottom int32
}

type processMemoryCounters struct {
	CB                         uint32
	PageFaultCount             uint32
	PeakWorkingSetSize         uintptr
	WorkingSetSize             uintptr
	QuotaPeakPagedPoolUsage    uintptr
	QuotaPagedPoolUsage        uintptr
	QuotaPeakNonPagedPoolUsage uintptr
	QuotaNonPagedPoolUsage     uintptr
	PagefileUsage              uintptr
	PeakPagefileUsage          uintptr
}

type LaunchSpec struct {
	GameExePath      string
	RuntimeDir       string
	Account          model.Account
	Server           model.ServerConfig
	Profile          model.FarmProfile
	ProxyStr         string
	ProxyType        string
	SocketPort       int
	WindowWidth      int
	WindowHeight     int
	Headless         bool
	PrivacyMode      bool
	DisplayAlias     string
	TitlePrefix      string
	OnProcessStarted func(pid int)
}

type LaunchResult struct {
	PID   int
	HWND  uintptr
	Title string
}

func AcquireSingleInstance(name string) (uintptr, bool) {
	p, err := syscall.UTF16PtrFromString(name)
	if err != nil {
		return 0, true
	}
	h, _, lastErr := procCreateMutexW.Call(0, 0, uintptr(unsafe.Pointer(p)))
	if h == 0 {
		return 0, true
	}
	if errno, ok := lastErr.(syscall.Errno); ok && errno == errorAlreadyExists {
		_ = syscall.CloseHandle(syscall.Handle(h))
		return 0, false
	}
	return h, true
}

func ReleaseSingleInstance(h uintptr) {
	if h != 0 {
		_ = syscall.CloseHandle(syscall.Handle(h))
	}
}

func OpenAppWindow(url string) {
	pf := os.Getenv("ProgramFiles")
	pf86 := os.Getenv("ProgramFiles(x86)")
	localApp := os.Getenv("LOCALAPPDATA")

	candidates := []string{
		filepath.Join(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(pf, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(pf86, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(localApp, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
	}
	for _, exe := range candidates {
		if exe == "" {
			continue
		}
		if _, err := os.Stat(exe); err == nil {
			cmd := exec.Command(exe,
				"--app="+url,
				"--window-size=1360,840",
				"--disable-extensions",
			)
			if err := cmd.Start(); err == nil {
				go func() { _ = cmd.Wait() }()
				return
			}
		}
	}
	cmd := exec.Command("rundll32.exe", "url.dll,FileProtocolHandler", url)
	if err := cmd.Start(); err == nil {
		go func() { _ = cmd.Wait() }()
	}
}

func FormatProxyURI(raw, proxyType string) string {
	s := strings.TrimSpace(raw)
	if s == "" || strings.EqualFold(s, "home") || strings.EqualFold(s, "direct") {
		return ""
	}
	if strings.Contains(s, "://") {
		return s
	}
	scheme := strings.ToLower(strings.TrimSpace(proxyType))
	if scheme != "socks5" {
		scheme = "http"
	}
	parts := strings.Split(s, ":")
	if len(parts) == 2 {
		return fmt.Sprintf("%s://%s:%s", scheme, parts[0], parts[1])
	}
	if len(parts) >= 4 {
		pass := strings.Join(parts[3:], ":")
		return fmt.Sprintf("%s://%s:%s@%s:%s", scheme, parts[2], pass, parts[0], parts[1])
	}
	return s
}

// StartGame mở NroClient250.exe (.NET 10 Win32) và truyền thông số qua --stdin-launch (không lộ mật khẩu trên CLI).
func StartGame(spec LaunchSpec) (LaunchResult, error) {
	exePath := spec.GameExePath
	if !filepath.IsAbs(exePath) {
		resolved := ""
		if wd, err := os.Getwd(); err == nil {
			cand := filepath.Join(wd, exePath)
			if _, err2 := os.Stat(cand); err2 == nil {
				resolved = cand
			}
		}
		if resolved == "" {
			if selfExe, err := os.Executable(); err == nil {
				cand := filepath.Join(filepath.Dir(selfExe), exePath)
				if _, err2 := os.Stat(cand); err2 == nil {
					resolved = cand
				}
			}
		}
		if resolved != "" {
			exePath = resolved
		} else if wd, err := os.Getwd(); err == nil {
			exePath = filepath.Join(wd, exePath)
		}
	}
	if _, err := os.Stat(exePath); err != nil {
		return LaunchResult{}, fmt.Errorf("không tìm thấy file game: %s", exePath)
	}

	profilePath := filepath.Join(spec.RuntimeDir, fmt.Sprintf("profile_%s.json", sanitizeFile(spec.Account.ID)))
	if b, err := json.Marshal(spec.Profile); err == nil {
		_ = os.WriteFile(profilePath, b, 0o600)
	}

	titleName := spec.Account.Username
	if spec.PrivacyMode {
		if strings.TrimSpace(spec.DisplayAlias) != "" {
			titleName = spec.DisplayAlias
		} else {
			titleName = "Acc ***"
		}
	}
	pfx := strings.TrimSpace(spec.TitlePrefix)
	if pfx == "" {
		pfx = "MODX"
	}
	title := fmt.Sprintf("%s | %s | %s", pfx, titleName, spec.Server.Name)

	ecoMode := "full"
	if spec.Headless || spec.Profile.BlackScreenVPS {
		ecoMode = "blackout"
	}
	fps := spec.Profile.TargetFPS
	if fps < 10 || fps > 60 {
		fps = 15
	}
	spd := spec.Profile.GameSpeed
	if spd < 1.0 || spd > 4.0 {
		spd = 2.0
	}

	payload, err := json.Marshal(map[string]interface{}{
		"accountId":   spec.Account.ID,
		"user":        spec.Account.Username,
		"pass":        spec.Account.Password,
		"customHost":  spec.Server.Host,
		"customPort":  spec.Server.Port,
		"proxy":       FormatProxyURI(spec.ProxyStr, spec.ProxyType),
		"ipcPort":     spec.SocketPort,
		"windowTitle": title,
		"hidden":      spec.Headless,
		"ecoMode":     ecoMode,
		"speed":       spd,
		"fps":         fps,
		"maskCred":    spec.PrivacyMode,
		"autoRelog":   true,
		"extra": map[string]string{
			"customIpc":     "1",
			"profileFile":   profilePath,
			"dailyRole":     strconv.Itoa(spec.Account.DailyRole),
			"dailyDoneDate": spec.Account.DailyDoneDate,
		},
	})
	if err != nil {
		return LaunchResult{}, fmt.Errorf("lỗi đóng gói launch config: %w", err)
	}
	payload = append(payload, '\n')

	cmd := exec.Command(exePath, "--stdin-launch")
	cmd.Dir = filepath.Dir(exePath)
	cmd.Stdin = bytes.NewReader(payload)
	if spec.Headless {
		cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	}
	if err := cmd.Start(); err != nil {
		return LaunchResult{}, fmt.Errorf("lỗi mở game: %w", err)
	}
	pid := cmd.Process.Pid
	if spec.OnProcessStarted != nil {
		spec.OnProcessStarted(pid)
	}
	go func() {
		_ = cmd.Wait()
	}()

	if spec.Headless {
		return LaunchResult{PID: pid, HWND: 0, Title: title}, nil
	}
	var hwnd uintptr
	deadline := time.Now().Add(1500 * time.Millisecond)
	for time.Now().Before(deadline) {
		hwnd = FindMainWindowByPID(pid)
		if hwnd != 0 {
			SetWindowTitle(hwnd, title)
			break
		}
		time.Sleep(120 * time.Millisecond)
	}
	if hwnd == 0 {
		go func(targetPID int, targetTitle string) {
			bgDeadline := time.Now().Add(8500 * time.Millisecond)
			for time.Now().Before(bgDeadline) {
				if !IsProcessAlive(targetPID) {
					return
				}
				if h := FindMainWindowByPID(targetPID); h != 0 {
					SetWindowTitle(h, targetTitle)
					return
				}
				time.Sleep(250 * time.Millisecond)
			}
		}(pid, title)
	}

	return LaunchResult{PID: pid, HWND: hwnd, Title: title}, nil
}

func IsProcessAlive(pid int) bool {
	if pid <= 0 {
		return false
	}
	h, err := syscall.OpenProcess(processQueryLimitedInfo, false, uint32(pid))
	if err != nil {
		return false
	}
	defer syscall.CloseHandle(h)
	var code uint32
	if err := syscall.GetExitCodeProcess(h, &code); err != nil {
		return false
	}
	return code == 259
}

func GetProcessMemoryMB(pid int) int {
	if pid <= 0 {
		return 0
	}
	h, err := syscall.OpenProcess(processQueryInformation|processVMRead, false, uint32(pid))
	if err != nil {
		h, err = syscall.OpenProcess(processQueryLimitedInfo, false, uint32(pid))
		if err != nil {
			return 0
		}
	}
	defer syscall.CloseHandle(h)
	var pmc processMemoryCounters
	pmc.CB = uint32(unsafe.Sizeof(pmc))
	r, _, _ := procGetProcessMemoryInfo.Call(uintptr(h), uintptr(unsafe.Pointer(&pmc)), uintptr(pmc.CB))
	if r == 0 {
		return 0
	}
	return int(pmc.WorkingSetSize / (1024 * 1024))
}

func TrimProcessWorkingSet(pid int) {
	if pid <= 0 {
		return
	}
	h, err := syscall.OpenProcess(processQueryInformation|processSetQuota, false, uint32(pid))
	if err != nil {
		return
	}
	defer syscall.CloseHandle(h)
	_, _, _ = procEmptyWorkingSet.Call(uintptr(h))
}

func KillProcess(pid int) error {
	if pid <= 0 {
		return nil
	}
	h, err := syscall.OpenProcess(processTerminate, false, uint32(pid))
	if err != nil {
		return nil
	}
	defer syscall.CloseHandle(h)
	return syscall.TerminateProcess(h, 1)
}

func IsWindowHung(hwnd uintptr) bool {
	if hwnd == 0 {
		return false
	}
	r, _, _ := procIsHungAppWindow.Call(hwnd)
	return r != 0
}

var (
	enumWinMu        sync.Mutex
	findWinTargetPID int
	findWinMain      uintptr
	findWinCallback  = syscall.NewCallback(enumFindMainWindowProc)
	crashDlgCallback = syscall.NewCallback(enumCloseCrashDialogsProc)
)

func enumFindMainWindowProc(hwnd uintptr, lparam uintptr) uintptr {
	vis, _, _ := procIsWindowVisible.Call(hwnd)
	if vis == 0 {
		return 1
	}
	var wpid uint32
	_, _, _ = procGetWindowThreadProcID.Call(hwnd, uintptr(unsafe.Pointer(&wpid)))
	if int(wpid) != findWinTargetPID {
		return 1
	}
	var clsBuf [64]uint16
	n, _, _ := procGetClassNameW.Call(hwnd, uintptr(unsafe.Pointer(&clsBuf[0])), uintptr(len(clsBuf)))
	cls := ""
	if n > 0 {
		cls = syscall.UTF16ToString(clsBuf[:n])
	}
	lowCls := strings.ToLower(cls)
	if strings.Contains(lowCls, "uac") || strings.Contains(lowCls, "ime") || strings.Contains(lowCls, "tooltip") {
		return 1
	}
	if findWinMain == 0 {
		var r rect
		if ok, _, _ := procGetWindowRect.Call(hwnd, uintptr(unsafe.Pointer(&r))); ok != 0 {
			if (r.Right-r.Left) >= 120 && (r.Bottom-r.Top) >= 100 {
				findWinMain = hwnd
				return 0
			}
		}
	}
	return 1
}

func FindMainWindowByPID(pid int) uintptr {
	if pid <= 0 {
		return 0
	}
	enumWinMu.Lock()
	defer enumWinMu.Unlock()
	findWinTargetPID = pid
	findWinMain = 0
	_, _, _ = procEnumWindows.Call(findWinCallback, 0)
	return findWinMain
}

func SetWindowTitle(hwnd uintptr, title string) {
	if hwnd == 0 {
		return
	}
	p, err := syscall.UTF16PtrFromString(title)
	if err != nil {
		return
	}
	_, _, _ = procSetWindowTextW.Call(hwnd, uintptr(unsafe.Pointer(p)))
}

func FocusWindow(hwnd uintptr) {
	if hwnd == 0 {
		return
	}
	_, _, _ = procShowWindow.Call(hwnd, swRestore)
	_, _, _ = procSetForegroundWindow.Call(hwnd)
}

func ArrangeGrid(hwnds []uintptr, targetW, targetH int) {
	valid := make([]uintptr, 0, len(hwnds))
	for _, h := range hwnds {
		if h != 0 {
			vis, _, _ := procIsWindowVisible.Call(h)
			if vis != 0 {
				valid = append(valid, h)
			}
		}
	}
	if len(valid) == 0 {
		return
	}
	sort.Slice(valid, func(i, j int) bool { return valid[i] < valid[j] })

	var wa rect
	_, _, _ = procSystemParametersInfoW.Call(spiGetWorkArea, 0, uintptr(unsafe.Pointer(&wa)), 0)
	areaW := int(wa.Right - wa.Left)
	if areaW <= 0 {
		areaW = 1920
	}

	x := int(wa.Left)
	y := int(wa.Top)
	rowMaxH := 0

	for _, h := range valid {
		w := targetW
		ht := targetH
		var r rect
		if ok, _, _ := procGetWindowRect.Call(h, uintptr(unsafe.Pointer(&r))); ok != 0 {
			rw := int(r.Right - r.Left)
			rh := int(r.Bottom - r.Top)
			if rw > 120 && rh > 100 {
				w = rw
				ht = rh
			}
		}
		if x > int(wa.Left) && x+w > int(wa.Right) {
			x = int(wa.Left)
			y += rowMaxH
			rowMaxH = 0
		}
		_, _, _ = procMoveWindow.Call(h, uintptr(x), uintptr(y), uintptr(w), uintptr(ht), 1)
		x += w
		if ht > rowMaxH {
			rowMaxH = ht
		}
	}
}

func enumCloseCrashDialogsProc(hwnd uintptr, lparam uintptr) uintptr {
	vis, _, _ := procIsWindowVisible.Call(hwnd)
	if vis == 0 {
		return 1
	}
	var buf [256]uint16
	n, _, _ := procGetWindowTextW.Call(hwnd, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	if n == 0 {
		return 1
	}
	title := strings.ToLower(syscall.UTF16ToString(buf[:n]))
	if strings.Contains(title, "fatal error") || strings.Contains(title, "nroclient250.exe") {
		var clsBuf [64]uint16
		cn, _, _ := procGetClassNameW.Call(hwnd, uintptr(unsafe.Pointer(&clsBuf[0])), uintptr(len(clsBuf)))
		cls := ""
		if cn > 0 {
			cls = syscall.UTF16ToString(clsBuf[:cn])
		}
		if cls == "#32770" || strings.Contains(title, "application error") || strings.Contains(title, "stopped working") {
			_, _, _ = procPostMessageW.Call(hwnd, wmClose, 0, 0)
		}
	}
	return 1
}

func CloseCrashDialogs() {
	enumWinMu.Lock()
	defer enumWinMu.Unlock()
	_, _, _ = procEnumWindows.Call(crashDlgCallback, 0)
}

func sanitizeFile(s string) string {
	var b strings.Builder
	for _, r := range s {
		if (r >= 'a' && r <= 'z') || (r >= 'A' && r <= 'Z') || (r >= '0' && r <= '9') || r == '_' || r == '-' {
			b.WriteRune(r)
		} else {
			b.WriteByte('_')
		}
	}
	return b.String()
}
