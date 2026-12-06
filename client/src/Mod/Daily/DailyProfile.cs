using System;
using System.IO;
using System.Text.Json;

namespace Mod.Daily
{
    /// <summary>
    /// Cấu hình kịch bản Auto Nhiệm Vụ Bò Mộng đồng bộ 1-1 với Go model.FarmProfile.
    /// </summary>
    public sealed class DailyProfile
    {
        public string Id = "prof_bm_full";
        public string Name = "Auto Bo Mong";
        public double GameSpeed = 2.0;
        public int TargetFps = 15;
        public bool BlackScreenVps = false;
        public bool ShowMobGraphics = true;
        public bool ShowCharGraphics = true;
        public bool FastAttackNoAnim = true;
        public bool DailyEnabled = true;
        public int DailyLevel = 2; // 0=De, 1=Kho, 2=SieuKho
        public bool DailyDoMob = true;
        public bool DailyDoGold = true;
        public bool DailyDoKill = false;
        public bool DailyDoThief = false;
        public string DailyOnDayDone = "stand_still"; // stand_still | stop_rotate | auto_train
        public int DailyNpcMap = 47;
        public int DailyNpcId = 17;
        public int DailyReviveMode = 0; // 0=ReturnTown, 1=ReviveHere
        public int DailyDeadWaitSec = 5;
        public bool DailyTravelBean = true;
        public int DailyLagRestSec = 60;
        public int DailyBeanPct = 20;
        public int DailyNoMobSwitchSec = 20;
        public int DailyNpcStuckSec = 90;
        public int DailyMaxMinutes = 40;
        public int DailyMobZoneMode = 0; // 0=AvoidBusy, 1=KeepZone
        public bool DailyMobUseTdlt = false;
        public bool DailyMobPickGold = true;
        public int DailyGoldWay = 0; // 0=SelfDrop, 1=GoldHelper, 2=MobFarmGold
        public int DailyGoldFarmMap = -1;
        public int DailyGoldSpotMode = 0; // 0=CliffNearHome, 1=HomeVillage, 2=CustomMap
        public int DailyGoldSpotMap = 42;
        public int DailyGoldZoneMode = 0; // 0=Random2..14, 1=Fixed
        public int DailyGoldZoneId = 7;
        public string DailyThiefMaps = "84, 5";
        public int DailyThiefZoneSec = 11;
        public int DailyThiefMapSec = 180;
        public string DailyThiefZones = "0-14";
        public int DailyWaitMapMode = 0;
        public int DailyWaitMapId = 42;
        public int DailyWaitZoneId = 7;
        public bool DailyWaitOnlyWhenClient = true;

        public static DailyProfile FromFile(string path)
        {
            var prof = new DailyProfile();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return prof;
            try
            {
                string json = File.ReadAllText(path);
                using var doc = JsonDocument.Parse(json);
                prof.ApplyJson(doc.RootElement);
            }
            catch { }
            return prof;
        }

        public void ApplyJson(JsonElement el)
        {
            if (el.ValueKind != JsonValueKind.Object) return;
            Id = Str(el, "id", Id);
            Name = Str(el, "name", Name);
            GameSpeed = Dbl(el, "game_speed", GameSpeed);
            TargetFps = Int(el, "target_fps", TargetFps);
            BlackScreenVps = Bool(el, "black_screen_vps", BlackScreenVps);
            ShowMobGraphics = Bool(el, "show_mob_graphics", ShowMobGraphics);
            ShowCharGraphics = Bool(el, "show_char_graphics", ShowCharGraphics);
            FastAttackNoAnim = Bool(el, "fast_attack_no_anim", FastAttackNoAnim);
            DailyEnabled = Bool(el, "daily_enabled", DailyEnabled);
            DailyLevel = Int(el, "daily_level", DailyLevel);
            DailyDoMob = Bool(el, "daily_do_mob", DailyDoMob);
            DailyDoGold = Bool(el, "daily_do_gold", DailyDoGold);
            DailyDoKill = Bool(el, "daily_do_kill", DailyDoKill);
            DailyDoThief = Bool(el, "daily_do_thief", DailyDoThief);
            DailyOnDayDone = Str(el, "daily_on_day_done", DailyOnDayDone);
            DailyNpcMap = Int(el, "daily_npc_map", DailyNpcMap);
            DailyNpcId = Int(el, "daily_npc_id", DailyNpcId);
            DailyReviveMode = Int(el, "daily_revive_mode", DailyReviveMode);
            DailyDeadWaitSec = Int(el, "daily_dead_wait_sec", DailyDeadWaitSec);
            DailyTravelBean = Bool(el, "daily_travel_bean", DailyTravelBean);
            DailyLagRestSec = Int(el, "daily_lag_rest_sec", DailyLagRestSec);
            DailyBeanPct = Int(el, "daily_bean_pct", DailyBeanPct);
            DailyNoMobSwitchSec = Int(el, "daily_no_mob_switch_sec", DailyNoMobSwitchSec);
            DailyNpcStuckSec = Int(el, "daily_npc_stuck_sec", DailyNpcStuckSec);
            DailyMaxMinutes = Int(el, "daily_max_minutes", DailyMaxMinutes);
            DailyMobZoneMode = Int(el, "daily_mob_zone_mode", DailyMobZoneMode);
            DailyMobUseTdlt = Bool(el, "daily_mob_use_tdlt", DailyMobUseTdlt);
            DailyMobPickGold = Bool(el, "daily_mob_pick_gold", DailyMobPickGold);
            DailyGoldWay = Int(el, "daily_gold_way", DailyGoldWay);
            DailyGoldFarmMap = Int(el, "daily_gold_farm_map", DailyGoldFarmMap);
            DailyGoldSpotMode = Int(el, "daily_gold_spot_mode", DailyGoldSpotMode);
            DailyGoldSpotMap = Int(el, "daily_gold_spot_map", DailyGoldSpotMap);
            DailyGoldZoneMode = Int(el, "daily_gold_zone_mode", DailyGoldZoneMode);
            DailyGoldZoneId = Int(el, "daily_gold_zone_id", DailyGoldZoneId);
            DailyThiefMaps = Str(el, "daily_thief_maps", DailyThiefMaps);
            DailyThiefZoneSec = Int(el, "daily_thief_zone_sec", DailyThiefZoneSec);
            DailyThiefMapSec = Int(el, "daily_thief_map_sec", DailyThiefMapSec);
            DailyThiefZones = Str(el, "daily_thief_zones", DailyThiefZones);
            DailyWaitMapMode = Int(el, "daily_wait_map_mode", DailyWaitMapMode);
            DailyWaitMapId = Int(el, "daily_wait_map_id", DailyWaitMapId);
            DailyWaitZoneId = Int(el, "daily_wait_zone_id", DailyWaitZoneId);
            DailyWaitOnlyWhenClient = Bool(el, "daily_wait_only_when_client", DailyWaitOnlyWhenClient);
        }

        private static string Str(JsonElement e, string k, string def)
            => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? def) : def;

        private static int Int(JsonElement e, string k, int def)
            => e.TryGetProperty(k, out var v) && v.TryGetInt32(out int n) ? n : def;

        private static double Dbl(JsonElement e, string k, double def)
            => e.TryGetProperty(k, out var v) && v.TryGetDouble(out double d) ? d : def;

        private static bool Bool(JsonElement e, string k, bool def)
            => e.TryGetProperty(k, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : def;
    }
}
