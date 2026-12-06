package store

import (
	"hteam/modx-autobomong/internal/model"
	"strings"
)

// DefaultOfficialServers nạp sẵn toàn bộ cụm Server NRO chính Teamobi theo NRlink2 chuẩn gốc (có thể chỉnh tay trong tab Cài Đặt).
func DefaultOfficialServers() []model.ServerConfig {
	return []model.ServerConfig{
		{ID: "sv1", Name: "Vũ trụ 1", Host: "dragon1.teamobi.com", Port: 14445},
		{ID: "sv2", Name: "Vũ trụ 2", Host: "dragon2.teamobi.com", Port: 14445},
		{ID: "sv3", Name: "Vũ trụ 3", Host: "dragon3.teamobi.com", Port: 14445},
		{ID: "sv4", Name: "Vũ trụ 4", Host: "dragon4.teamobi.com", Port: 14445},
		{ID: "sv5", Name: "Vũ trụ 5", Host: "dragon5.teamobi.com", Port: 14445},
		{ID: "sv6", Name: "Vũ trụ 6", Host: "dragon6.teamobi.com", Port: 14445},
		{ID: "sv7", Name: "Vũ trụ 7", Host: "dragon7.teamobi.com", Port: 14445},
		{ID: "sv8", Name: "Vũ trụ 8", Host: "dragon10.teamobi.com", Port: 14446},
		{ID: "sv9", Name: "Vũ trụ 9", Host: "dragon10.teamobi.com", Port: 14447},
		{ID: "sv10", Name: "Vũ trụ 10", Host: "dragon10.teamobi.com", Port: 14445},
		{ID: "sv11", Name: "Vũ trụ 11", Host: "dragon11.teamobi.com", Port: 14445},
		{ID: "sv12", Name: "Vũ trụ 12", Host: "dragon12.teamobi.com", Port: 14445},
		{ID: "sv13", Name: "Vũ trụ 13", Host: "dragon13.teamobi.com", Port: 14446},
		{ID: "sv14", Name: "Vũ trụ 14", Host: "dragon14.teamobi.com", Port: 18001},
		{ID: "sv15", Name: "Vũ trụ 15", Host: "dragon15.teamobi.com", Port: 14445},
		{ID: "super1", Name: "Super 1", Host: "dragon11.teamobi.com", Port: 14446},
		{ID: "super2", Name: "Super 2", Host: "dragonsuper.teamobi.com", Port: 17001},
		{ID: "super3", Name: "Super 3", Host: "dragonsuper3.teamobi.com", Port: 17001},
		{ID: "vip2", Name: "VIP 2", Host: "dragon11.teamobi.com", Port: 18001},
		{ID: "u1", Name: "Universe 1", Host: "dragon.indonaga.com", Port: 14445},
		{ID: "naga", Name: "Naga", Host: "dragon.indonaga.com", Port: 14446},
	}
}

func (s *Store) syncOfficialServersLocked() bool {
	defs := DefaultOfficialServers()
	legacyBroken := map[string]struct {
		host string
		port int
	}{
		"sv8":    {host: "dragon8.teamobi.com", port: 14445},
		"sv9":    {host: "dragon9.teamobi.com", port: 14445},
		"sv13":   {host: "dragon13.teamobi.com", port: 14445},
		"sv14":   {host: "dragon14.teamobi.com", port: 14445},
		"super1": {host: "super1.teamobi.com", port: 14445},
		"super2": {host: "super2.teamobi.com", port: 14445},
	}
	defByID := make(map[string]model.ServerConfig, len(defs))
	for _, d := range defs {
		defByID[d.ID] = d
	}
	dirty := false
	seenID := make(map[string]bool, len(s.Servers))
	for i := range s.Servers {
		seenID[s.Servers[i].ID] = true
		if leg, ok := legacyBroken[s.Servers[i].ID]; ok {
			if strings.EqualFold(s.Servers[i].Host, leg.host) && s.Servers[i].Port == leg.port {
				if d, okD := defByID[s.Servers[i].ID]; okD {
					s.Servers[i].Host = d.Host
					s.Servers[i].Port = d.Port
					dirty = true
				}
			}
		}
	}
	for _, d := range defs {
		if !seenID[d.ID] {
			s.Servers = append(s.Servers, d)
			seenID[d.ID] = true
			dirty = true
		}
	}
	return dirty
}

// DefaultFarmProfiles nạp sẵn 4 bộ Kịch Bản Auto Nhiệm Vụ Bò Mộng thuần chủng 24/7 (không dính SKH/Cỏ/Vé).
func DefaultFarmProfiles() []model.FarmProfile {
	base := func(id, name, desc string) model.FarmProfile {
		return model.FarmProfile{
			ID:                      id,
			Name:                    name,
			Description:             desc,
			FarmMode:                "sp_normal",
			DefaultMapTD:            -1,
			DefaultMapNM:            -1,
			DefaultMapXD:            -1,
			ZoneStrategy:            "empty",
			MaxPlayersInZone:        4,
			NoExpSwitchSec:          35,
			NoExpRestartSec:         95,
			AutoBuyTDLT:             false,
			AutoBuyLuckyGrass:       false,
			AutoBuyPrivateTicket:    false,
			AutoBuyGoldBar:          false,
			AutoGetTitle:            false,
			AutoBuyCharm:            false,
			AutoStoreHouse:          false,
			AutoBeanHP:              25,
			AutoBeanMP:              20,
			AutoPurpleGrape:         10,
			AutoAskClanBean:         true,
			AutoSellTrash:           true,
			PickItemIDs:             []int{76, 77, 188, 189, 190, 861},
			GameSpeed:               2.0,
			CharSpeed:               6,
			TargetFPS:               15,
			ShowMobGraphics:         true,
			ShowCharGraphics:        true,
			FastAttackNoAnim:        true,
			AttackSkillMode:         "punch_only",
			AttackSkillSlots:        []int{1},
			FreezeMobs:              true,
			DailyEnabled:            true,
			DailyLevel:              2,
			DailyDoMob:              true,
			DailyDoGold:             true,
			DailyDoKill:             false,
			DailyDoThief:            false,
			DailyOnDayDone:          "stand_still",
			DailyNpcMap:             47,
			DailyNpcId:              17,
			DailyReviveMode:         0,
			DailyDeadWaitSec:        5,
			DailyTravelBean:         true,
			DailyLagRestSec:         60,
			DailyBeanPct:            20,
			DailyNoMobSwitchSec:     20,
			DailyNpcStuckSec:        90,
			DailyMaxMinutes:         40,
			DailyMobZoneMode:        0,
			DailyMobUseTDLT:         false,
			DailyMobPickGold:        true,
			DailyGoldWay:            0,
			DailyGoldFarmMap:        -1,
			DailyGoldSpotMode:       0,
			DailyGoldSpotMap:        42,
			DailyGoldZoneMode:       0,
			DailyGoldZoneId:         7,
			DailyThiefMaps:          "84, 5",
			DailyThiefZoneSec:       11,
			DailyThiefMapSec:        180,
			DailyThiefZones:         "0-14",
			DailyWaitMapMode:        0,
			DailyWaitMapId:          42,
			DailyWaitZoneId:         7,
			DailyWaitOnlyWhenClient: true,
		}
	}

	pFull := base("prof_bm_full", "🐂 Bò Mộng Siêu Khó — Solo Toàn Diện (Tự Sát Vàng)", "Chạy 1 mình không cần acc phụ: Pem quái + Nhặt vàng tự sát (server không rơi vàng tự đổi đánh quái), hết NV đứng chờ sang ngày mới.")
	pFull.DailyOnDayDone = "stand_still"

	pHelperMode := base("prof_bm_pair", "🤝 Bò Mộng Siêu Khó — Ghép Acc Phụ (Nhả Vàng + Clone)", "Bật đủ Pem quái + Nhặt vàng acc phụ nhả + Hạ người (acc Clone cùng server), hết NV hôm nay tự thoát xoay acc kế tiếp.")
	pHelperMode.DailyGoldWay = 1
	pHelperMode.DailyDoKill = true
	pHelperMode.DailyOnDayDone = "stop_rotate"

	pHelper := base("prof_bm_helper", "🪙 Kịch Bản Acc Phụ (Nhả Vàng / Clone — Vách Núi K7)", "Dành cho acc đặt vai Nhả vàng hoặc Clone: đứng sẵn Vách núi gần nhà K7, chỉ tự sát khi có acc khách vào cùng khu.")
	pHelper.DailyWaitMapMode = 0
	pHelper.DailyWaitZoneId = 7
	pHelper.DailyWaitOnlyWhenClient = true

	pVps := base("prof_bm_vps", "👻 Bò Mộng VPS Siêu Nhẹ (Headless + Màn Đen)", "Tối ưu VPS yếu: treo ngầm Headless 0 cửa sổ, FPS 10, ẩn quái & nhân vật, hết NV tự xoay acc.")
	pVps.TargetFPS = 10
	pVps.BlackScreenVPS = true
	pVps.ShowMobGraphics = false
	pVps.ShowCharGraphics = false
	pVps.HeadlessMode = true
	pVps.DailyOnDayDone = "stop_rotate"

	return []model.FarmProfile{pFull, pHelperMode, pHelper, pVps}
}

func DefaultScheduleWindows() []model.TimeWindow {
	return []model.TimeWindow{
		{Start: "04:30", End: "12:30"},
		{Start: "16:30", End: "00:30"},
	}
}

func DefaultAppSettings() model.AppSettings {
	return model.AppSettings{
		SocketPort:         20288,
		UIPort:             20289,
		GameExePath:        `game\NroClient250.exe`,
		MaxTabs:            5,
		WindowWidth:        380,
		WindowHeight:       240,
		AutoArrangeGrid:    true,
		LoginDelayMinMs:    2000,
		LoginDelayMaxMs:    4000,
		MaxAccPerProxy:     2,
		AutoRotateProxy:    true,
		StartupTimeoutSec:  45,
		MaxRestarts10Min:   5,
		MaxTabRamMB:        380,
		ScheduleEnabled:    false,
		ScheduleWindows:    DefaultScheduleWindows(),
		MaintenanceEnabled: false,
		MaintenanceStart:   "02:55",
		MaintenanceEnd:     "04:05",
		TelegramEnabled:    false,
		NotifyOnSKH:        true,
		NotifyOnFullSet:    true,
		NotifyOnBoxFull:    true,
		NotifyOnLowGem:     true,
		NotifyOnProxyDie:   true,
		CaptchaAutoSolve:   true,
	}
}

// PresetSKHMaps danh sách map farm SKH phổ biến trên NRO chính để hiển thị dropdown chọn nhanh.
type MapPreset struct {
	ID     int    `json:"id"`
	Name   string `json:"name"`
	Planet string `json:"planet"`
}

func PresetSKHMaps() []MapPreset {
	return []MapPreset{
		{ID: -1, Name: "Tự động theo Profile & Hành tinh", Planet: "ALL"},
		{ID: 0, Name: "0 — Làng Aru (Trái Đất)", Planet: "TĐ"},
		{ID: 1, Name: "1 — Đồi hoa cúc (Trái Đất)", Planet: "TĐ"},
		{ID: 2, Name: "2 — Thung lũng tre (Trái Đất)", Planet: "TĐ"},
		{ID: 3, Name: "3 — Rừng nấm (Trái Đất)", Planet: "TĐ"},
		{ID: 4, Name: "4 — Rừng xương (Trái Đất)", Planet: "TĐ"},
		{ID: 7, Name: "7 — Làng Mori (Namek)", Planet: "NM"},
		{ID: 8, Name: "8 — Đồi nấm tím (Namek)", Planet: "NM"},
		{ID: 9, Name: "9 — Thị trấn Moori (Namek)", Planet: "NM"},
		{ID: 11, Name: "11 — Thung lũng Maima (Namek)", Planet: "NM"},
		{ID: 12, Name: "12 — Vực Maima (Namek)", Planet: "NM"},
		{ID: 14, Name: "14 — Làng Kakarot (Xayda)", Planet: "XD"},
		{ID: 15, Name: "15 — Đồi hoang (Xayda)", Planet: "XD"},
		{ID: 16, Name: "16 — Làng Plant (Xayda)", Planet: "XD"},
		{ID: 17, Name: "17 — Rừng nguyên sinh (Xayda)", Planet: "XD"},
		{ID: 18, Name: "18 — Rừng thông Xayda (Xayda)", Planet: "XD"},
	}
}
