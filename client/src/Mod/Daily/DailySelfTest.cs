using ModKit;

namespace Mod.Daily
{
    public static class DailySelfTest
    {
        public static void Register()
        {
            ModSelfTest.ExtraPluginTests += check =>
            {
                string fMob = DailyMobDb.FoldVietnamese("Nhiệm vụ cấp độ Siêu khó: Hạ 72 Khủng long mẹ. Địa điểm: Thung lũng tre. Phần thưởng: 2 ngọc");
                string fGold = DailyMobDb.FoldVietnamese("Nhiệm vụ: Nhặt 1.430.000 vàng. Phần thưởng: 1 ngọc");
                string fThief = DailyMobDb.FoldVietnamese("Nhiệm vụ: Hạ tên ăn trộm xuất hiện ở Siêu thị");
                string fKill = DailyMobDb.FoldVietnamese("Nhiệm vụ: Đánh bại 15 người chơi khác");
                check("Daily.FoldAndClassify",
                    DailyMobDb.ClassifyQuestText(fMob) == DailyMobDb.T_MOB &&
                    DailyMobDb.ClassifyQuestText(fGold) == DailyMobDb.T_GOLD &&
                    DailyMobDb.ParseGoldNeed(fGold) == 1430000L &&
                    DailyMobDb.ClassifyQuestText(fThief) == DailyMobDb.T_THIEF &&
                    DailyMobDb.ClassifyQuestText(fKill) == DailyMobDb.T_KILL);

                long[] fr = DailyMobDb.ParseFraction("Nhiệm vụ hàng ngày: Hạ được 13/72 Khủng long mẹ (18%)");
                int[] zs = DailyMobDb.ParseZoneRangeList("0-3, 7, 10-11");
                check("Daily.FractionAndRanges",
                    fr != null && fr[0] == 13 && fr[1] == 72 &&
                    zs.Length == 7 && zs[0] == 0 && zs[4] == 7 && zs[6] == 11 &&
                    DailyMobDb.Entries.Length == 67);

                string sig = DailyBridge.ComputeSessionSig("acc_test_1");
                check("Daily.SessionSigMatchesGo",
                    sig.Length == 16 && DailyBridge.ComputeSessionSig("acc_test_1") == sig);

                string fLiveKill = DailyMobDb.FoldVietnamese("Bạn đã hạ 3/25 Lính tai dài");
                long[] frLive = DailyMobDb.ParseFraction("Bạn đã hạ 3/25 Lính tai dài");
                check("Daily.LiveKillProgressWithoutKeyword",
                    DailyEngine.IsLiveProgressText(DailyMobDb.T_MOB, fLiveKill)
                    && frLive != null && frLive[0] == 3 && frLive[1] == 25);

                string fTaiBanner = DailyMobDb.FoldVietnamese("Nhiệm vụ hàng ngày: Hạ 17/20 Lính tai dài tại Đồi cây Fide");
                check("Daily.FlyingMobNoSnapAndSelfDropNoBean",
                    DailyEngine.ShouldSnapFloor(336, 336, 85)
                    && !DailyEngine.ShouldSnapFloor(276, 336, 85)
                    && !DailyEngine.ShouldSnapFloor(140, 336, 85)
                    && DailyMobDb.ClassifyQuestText(fTaiBanner) == DailyMobDb.T_MOB
                    && DailyEngine.ShouldEatBeanInTick(false, 15, 80, 20)
                    && !DailyEngine.ShouldEatBeanInTick(true, 15, 80, 20)
                    && DailyEngine.ShouldEatBeanInTick(true, 15, 3, 20));
            };
        }
    }
}
