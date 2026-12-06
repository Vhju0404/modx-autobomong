using System;
using System.Collections.Generic;
using ModKit;

namespace Mod.Core
{
    /// <summary>
    /// Bộ kiểm chứng Contract + DST độc lập cho toàn bộ lõi Mod.Core
    /// (SessionGuard RMS sync & FSM, MapGraph full NRO topology, MapRouter portal physics, GameOps stepped move, SurvivalGuard).
    /// </summary>
    public static class CoreSelfTest
    {
        public static void Run(Action<string, bool> check)
        {
            // 1. SessionGuard.ClassifyNotice
            check("SessionGuard phan loai loi auth/baotri/cooldown",
                SessionGuard.ClassifyNotice("Tài khoản hoặc mật khẩu không chính xác!") == NoticeKind.FatalAuth
                && SessionGuard.ClassifyNotice("Server đang bảo trì định kỳ") == NoticeKind.Maintenance
                && SessionGuard.ClassifyNotice("Tài khoản đang online, vui lòng đợi") == NoticeKind.CooldownWait
                && SessionGuard.ClassifyNotice("Chào mừng tới Ngọc Rồng") == NoticeKind.None);

            // 2. SessionGuard callee contract: SyncCredentialsToRms ghi RAM Rms cho LoginScr.doLogin()
            ModConfig.ResetForTest();
            ModConfig.ManagedMode = true;
            ModConfig.Username = "acc_auto_01";
            ModConfig.Password = "";
            bool rejectEmptyPass = !SessionGuard.SyncCredentialsToRms();
            ModConfig.Password = "pass_auto_99";
            bool syncedOk = SessionGuard.SyncCredentialsToRms()
                && Rms.loadRMSString(Rms.RMS_acc) == "acc_auto_01"
                && Rms.loadRMSString(Rms.RMS_pass) == "pass_auto_99";
            check("SessionGuard SyncCredentialsToRms dung callee LoginScr.doLogin", rejectEmptyPass && syncedOk);

            // 3. SessionGuard DST backoff tang dan + FSM chuyen trang thai
            int b1 = SessionGuard.ComputeBackoffMs(1, 7);
            int b3 = SessionGuard.ComputeBackoffMs(3, 7);
            int b6 = SessionGuard.ComputeBackoffMs(6, 7);
            var sg = SessionGuard.Instance;
            sg.ResetForTest();
            sg.ScheduleBackoff(1000, "socket-lost", seed: 42);
            bool backoff1 = sg.Phase == SessionPhase.Backoff && sg.ConsecutiveFailures == 1 && sg.NextActionAtMs > 1000;
            sg.HandleNotice("Tài khoản đang online, vui lòng đợi", 5000);
            bool cdOk = sg.Phase == SessionPhase.Cooldown && sg.NextActionAtMs == 5000 + ModConfig.RelogCooldownSec * 1000;
            sg.HandleNotice("Máy chủ đang bảo trì", 10000);
            bool maintOk = sg.Phase == SessionPhase.Maintenance && sg.NextActionAtMs == 70000;
            sg.HandleNotice("Tài khoản bị khóa vĩnh viễn", 20000);
            bool fatalOk = sg.Phase == SessionPhase.Fatal;
            sg.ResetForTest();
            check("SessionGuard DST backoff + FSM chuyen trang thai", b1 >= 2000 && b3 > b1 && b6 <= 65000 && backoff1 && cdOk && maintOk && fatalOk);

            // 4. MapGraph Ground-Truth Namek: 9 -> 11 -> 12 -> 13 -> 10 (map 10 sau Dao Guru 13)
            var world = new MapGraph(loadDefaultNroMaps: true);
            var nmPath = world.FindPath(9, 10, 1000);
            bool namekOk = nmPath != null && nmPath.Count == 4
                && nmPath[0].ToMap == 11 && nmPath[1].ToMap == 12 && nmPath[2].ToMap == 13 && nmPath[3].ToMap == 10;
            check("MapGraph Ground-Truth Namek (9->11->12->13->10)", namekOk);

            // 5. MapGraph Ground-Truth Xayda: 17->18->20->19 va nhanh 17->35
            var xdMain = world.FindPath(17, 19, 1000);
            var xdBranch = world.FindPath(17, 35, 1000);
            bool xaydaOk = xdMain != null && xdMain.Count == 3
                && xdMain[0].ToMap == 18 && xdMain[1].ToMap == 20 && xdMain[2].ToMap == 19
                && xdBranch != null && xdBranch.Count == 1 && xdBranch[0].ToMap == 35;
            check("MapGraph Ground-Truth Xayda (17->18->20->19 & 17->35)", xaydaOk);

            // 6. MapGraph Than Dien -> Thap Karin -> Rung Karin dung DropCoord(100, 576)
            var karinDown = world.FindPath(45, 47, 1000);
            bool karinOk = karinDown != null && karinDown.Count == 2
                && karinDown[0].Kind == EdgeKind.DropCoord && karinDown[0].TargetX == 100 && karinDown[0].TargetY == 576
                && karinDown[1].Kind == EdgeKind.DropCoord && karinDown[1].ToMap == 47;
            check("MapGraph Than Dien xuong Karin dung DropCoord (100,576)", karinOk);

            // 7. MapGraph lien hanh tinh + Cold / Nappa / Tuong Lai / Doanh Trai / Sieu Thi loc planet
            var toCold = world.FindPath(21, 109, 1000, planet: 0);
            var toNappa = world.FindPath(21, 68, 1000, planet: 0);
            var toFuture = world.FindPath(21, 102, 1000, planet: 0);
            var toDt = world.FindPath(21, 53, 1000, planet: 0);
            var leaveMallNm = world.FindPath(84, 7, 1000, planet: 1);
            bool extendedOk = toCold != null && toCold.Exists(e => e.FromMap == 19 && e.ToMap == 109)
                && toNappa != null && toNappa.Exists(e => e.FromMap == 19 && e.ToMap == 68)
                && toFuture != null && toFuture.Exists(e => e.FromMap == 27 && e.ToMap == 102)
                && toDt != null && toDt.Exists(e => e.FromMap == 27 && e.ToMap == 53)
                && leaveMallNm != null && leaveMallNm[0].FromMap == 84 && leaveMallNm[0].ToMap == 25;
            check("MapGraph du vung Cold/Nappa/TuongLai/DoanhTrai + SieuThi theo planet", extendedOk);

            // 8. MapGraph phat canh ket -> tu dong di duong vong va phuc hoi
            var g = new MapGraph(loadDefaultNroMaps: false);
            g.RegisterEdge(new RouteEdge(1, 2, EdgeKind.Portal, 10));
            g.RegisterEdge(new RouteEdge(2, 4, EdgeKind.Portal, 10));
            g.RegisterEdge(new RouteEdge(1, 3, EdgeKind.Portal, 15));
            g.RegisterEdge(new RouteEdge(3, 4, EdgeKind.Portal, 15));
            var fast = g.FindPath(1, 4, 1000);
            g.PenalizeEdge(1, 2, 1000, 30000);
            var detour = g.FindPath(1, 4, 1500);
            var recovered = g.FindPath(1, 4, 35000);
            check("MapGraph tu ne canh ket va phuc hoi sau het phat",
                fast != null && fast.Count == 2 && fast[0].ToMap == 2
                && detour != null && detour.Count == 2 && detour[0].ToMap == 3
                && recovered != null && recovered[0].ToMap == 2);

            // 9. MapRouter.ComputePortalTarget: mep trai/phai (maxX-4 / minX+4 chuan Mod PC) + cong treo cao khong bi snapFloor lap vo han
            var leftPt = MapRouter.ComputePortalTarget(0, 200, 24, 360, false, false, 1200, 360);
            var rightPt = MapRouter.ComputePortalTarget(1176, 200, 1200, 360, false, false, 1200, 360);
            var airPt = MapRouter.ComputePortalTarget(500, 40, 560, 120, false, false, 1200, 360);
            check("MapRouter vat ly cong mep trai/phai & cong treo cao",
                leftPt.x == 20 && leftPt.y == 280 && rightPt.x == 1180 && airPt.y == 80 && airPt.y >= 40 && airPt.y <= 120);

            // 10. GameOps.ComputeStep chia buoc toi da 180px & hoi tu
            int cx = 100, cy = 300, hops = 0;
            bool arrived = false;
            while (!arrived && hops < 10)
            {
                var step = GameOps.ComputeStep(cx, cy, 1000, 300, 180);
                if (System.Math.Abs(step.nextX - cx) > 180) { hops = 99; break; }
                cx = step.nextX; cy = step.nextY; arrived = step.arrived; hops++;
            }
            check("GameOps.ComputeStep chia buoc <= 180px va hoi tu", arrived && hops == 6 && cx == 1000);

            // 11. SurvivalGuard uu tien ReviveHome > EatBean > None & ton trong canUseBean
            check("SurvivalGuard uu tien Revive > Bean > None",
                SurvivalGuard.DecideAction(true, 0, 0, true, 35, 20, true) == SurvivalAction.ReviveHome
                && SurvivalGuard.DecideAction(true, 0, 0, true, 35, 20, false) == SurvivalAction.None
                && SurvivalGuard.DecideAction(false, 30, 80, true, 35, 20, true, canUseBean: true) == SurvivalAction.EatBean
                && SurvivalGuard.DecideAction(false, 30, 80, true, 35, 20, true, canUseBean: false) == SurvivalAction.None
                && SurvivalGuard.DecideAction(false, 80, 15, true, 35, 20, true, canUseBean: true) == SurvivalAction.EatBean
                && SurvivalGuard.DecideAction(false, 80, 80, true, 35, 20, true, canUseBean: true) == SurvivalAction.None);

            // 12. Hoi quy Loi 1: ComputeStep(exact:true) chot sat hitbox cong [0..24] & ComputePortalTarget chan ty <= maxY
            var snapStep = GameOps.ComputeStep(35, 360, 12, 360, 180, exact: true);
            var exactDone = GameOps.ComputeStep(12, 360, 12, 360, 180, exact: true);
            var clampFloorPt = MapRouter.ComputePortalTarget(0, 200, 24, 360, false, false, 1200, floorY: 372);
            check("Hoi quy L1: exact snap vao hitbox cong & chan ty <= maxY",
                !snapStep.arrived && snapStep.nextX == 12 && snapStep.nextY == 360
                && exactDone.arrived && exactDone.nextX == 12
                && clampFloorPt.x >= 0 && clampFloorPt.x <= 24
                && clampFloorPt.y >= 200 && clampFloorPt.y <= 360);

            // 13. Hoi quy Loi 2: MapRouter.ComputeDropTarget tinh dong pxh-24 cho map tren khong (Char.cs:1698)
            var drop720 = MapRouter.ComputeDropTarget(100, 576, 1200, 720, isAirMap: true);
            var drop600 = MapRouter.ComputeDropTarget(100, 576, 1200, 600, isAirMap: true);
            var dropNonAir = MapRouter.ComputeDropTarget(100, 500, 1200, 720, isAirMap: false);
            check("Hoi quy L2: DropCoord map tren khong tinh dong pxh-24 >= pxh-48",
                drop720.x == 100 && drop720.y == 696 && drop720.y >= 720 - 48
                && drop600.y == 576 && dropNonAir.y == 500);

            // 14. Hoi quy Loi 3: EvaluateBeanReady (10s/CC/co dau) & AutoPick chay cung LeaseTier.Task nhung nhuong Nav/Critical
            bool beanCd = !GameOps.EvaluateBeanReady(false, false, true, 15000, 6000)
                && GameOps.EvaluateBeanReady(false, false, true, 16000, 6000)
                && !GameOps.EvaluateBeanReady(false, true, true, 20000, 6000)
                && !GameOps.EvaluateBeanReady(false, false, false, 20000, 6000)
                && !GameOps.EvaluateBeanReady(true, false, true, 20000, 6000);
            ControlLease.Reset();
            bool pickIdle = SurvivalGuard.CanAutoPick(1000);
            ControlLease.TryAcquire("task.farm", LeaseTier.Task, 5000, 1000);
            bool pickWithTask = SurvivalGuard.CanAutoPick(1000) && ControlLease.IsHeldBy("task.farm", 1000);
            ControlLease.TryAcquire("core.nav", LeaseTier.Navigation, 5000, 1000);
            bool pickYieldNav = !SurvivalGuard.CanAutoPick(1000);
            ControlLease.TryAcquire("core.session", LeaseTier.Critical, 5000, 1000);
            bool pickYieldCrit = !SurvivalGuard.CanAutoPick(1000);
            ControlLease.Reset();
            check("Hoi quy L3: bean 10s/CC/bag & AutoPick song song Task, nhuong Nav/Critical",
                beanCd && pickIdle && pickWithTask && pickYieldNav && pickYieldCrit);

            // 15. Hoi quy Loi 4: thoat Cold 109->19 qua 105<->80->68->19 & Doanh Trai 1 chieu vao NPC25 / ra 53->27
            var leaveCold = world.FindPath(109, 19, 1000);
            var enterCold = world.FindPath(19, 109, 1000);
            var enterDt = world.FindPath(27, 53, 1000);
            var leaveDt = world.FindPath(53, 27, 1000);
            var leaveDtDeep = world.FindPath(57, 27, 1000);
            bool coldAndDtOk = leaveCold != null
                && leaveCold.Exists(e => e.FromMap == 105 && e.ToMap == 80 && e.Kind == EdgeKind.Portal)
                && leaveCold[leaveCold.Count - 1].FromMap == 68 && leaveCold[leaveCold.Count - 1].ToMap == 19
                && enterCold != null && enterCold.Count == 1 && enterCold[0].Kind == EdgeKind.NpcMenu && enterCold[0].NpcId == 12
                && enterDt != null && enterDt.Count == 1 && enterDt[0].Kind == EdgeKind.NpcMenu && enterDt[0].NpcId == 25
                && leaveDt != null && leaveDt.Count == 1 && leaveDt[0].Kind == EdgeKind.Portal && leaveDt[0].Side == PortalSide.Left
                && leaveDtDeep != null && leaveDtDeep[leaveDtDeep.Count - 1].FromMap == 53 && leaveDtDeep[leaveDtDeep.Count - 1].ToMap == 27;
            check("Hoi quy L4: thoat Cold 109->19 (qua 105->80) & Doanh Trai 1 chieu 27<->53", coldAndDtOk);

            // 16. Hoi quy Loi 5: CaptchaSender xa gian nhip 150ms/ky tu & tu huy khi captcha no som
            var sender = new CaptchaSender();
            var emitted = new List<char>(8);
            bool enqOk = sender.EnqueueAnswer(" a7b2k ", requireActiveCaptcha: false) && sender.PendingCount == 5;
            bool c0 = sender.StepDrain(1000, true, c => emitted.Add(c), 150);
            bool tooEarly1 = !sender.StepDrain(1050, true, c => emitted.Add(c), 150);
            bool tooEarly2 = !sender.StepDrain(1149, true, c => emitted.Add(c), 150);
            bool c1 = sender.StepDrain(1150, true, c => emitted.Add(c), 150);
            bool c2 = sender.StepDrain(1300, true, c => emitted.Add(c), 150);
            bool abortOnExplode = !sender.StepDrain(1450, false, c => emitted.Add(c), 150) && sender.PendingCount == 0;
            bool captchaPacedOk = enqOk && c0 && tooEarly1 && tooEarly2 && c1 && c2 && abortOnExplode
                && emitted.Count == 3 && emitted[0] == 'a' && emitted[1] == '7' && emitted[2] == 'b';
            check("Hoi quy L5: CaptchaSender gian nhip 150ms/ky tu & xoa hang doi khi no", captchaPacedOk);

            // 17. Hoi quy atomic portal/drop: IsInsideWaypoint + 1 slot ActionChannel.Move + chan spam khi isChangingMap
            bool hitboxOk = MapRouter.IsInsideWaypoint(12, 360, 0, 200, 24, 360, 1, false)
                && !MapRouter.IsInsideWaypoint(35, 360, 0, 200, 24, 360, 1, false)
                && MapRouter.IsInsideWaypoint(150, 336, 120, 260, 180, 336, 21, false)
                && MapRouter.IsInsideWaypoint(530, 150, 500, 40, 560, 120, 47, false)
                && !MapRouter.IsInsideWaypoint(530, 180, 500, 40, 560, 120, 47, false);
            ActionGate.ResetDefaults();
            int simX = 35, simY = 360, changeCount = 0;
            bool simChanging = false;
            bool atomicFired = MapRouter.ExecuteAtomicTransition(
                simChanging,
                MapRouter.IsInsideWaypoint(simX, simY, 0, 200, 24, 360, 1, false),
                () =>
                {
                    if (!ActionGate.TryPass(ActionChannel.Move, 1000)) return false;
                    simX = 12; simY = 360;
                    return true;
                },
                () => MapRouter.IsInsideWaypoint(simX, simY, 0, 200, 24, 360, 1, false),
                () => ActionGate.TryPass(ActionChannel.Move, 1000),
                () => { },
                () => { changeCount++; simChanging = true; });
            bool blockedWhileChanging = !MapRouter.ExecuteAtomicTransition(
                simChanging, true, () => true, () => true,
                () => ActionGate.TryPass(ActionChannel.Move, 2000), () => { }, () => changeCount++);
            ActionGate.ResetDefaults();
            check("Hoi quy atomic portal/drop: 1 slot ActionGate & chan spam ischangingMap",
                hitboxOk && atomicFired && changeCount == 1 && blockedWhileChanging);

            // 18. Hoi quy co setChangingMapByRouter: Cancel khong pha co engine, qua han 5.5s tu xa co router
            bool savedChanging = Char.ischangingMap;
            try
            {
                var r = new MapRouter();
                Char.ischangingMap = true;
                r.Cancel();
                bool engineFlagPreserved = Char.ischangingMap && !r.TryRecoverStaleChangingMap(999999) && Char.ischangingMap;

                Char.ischangingMap = false;
                r.MarkChangingMapByRouter(1000);
                bool stillLockedBeforeTimeout = Char.ischangingMap && r.OwnsChangingMapFlag && !r.TryRecoverStaleChangingMap(6000);
                bool clearedOnTimeout = r.TryRecoverStaleChangingMap(7100) && !Char.ischangingMap && !r.OwnsChangingMapFlag;
                check("Hoi quy setChangingMapByRouter: giu co engine, tu xa co router sau timeout",
                    engineFlagPreserved && stillLockedBeforeTimeout && clearedOnTimeout);
            }
            finally { Char.ischangingMap = savedChanging; }

            // 19. Hoi quy menu 2 tang 48->45 (FallbackMenuSteps {3,0} + hint move) & lenh /npcs
            var kaioBack = world.FindPath(48, 45, 1000);
            bool kaio2StepOk = kaioBack != null && kaioBack.Count == 1
                && kaioBack[0].NpcId == 20
                && kaioBack[0].GetFallbackMenuIndex(0) == 3
                && kaioBack[0].GetFallbackMenuIndex(1) == 0
                && Array.IndexOf(kaioBack[0].MenuHints, "move") >= 0;
            bool npcsCmdOk = ModHost.OnChatCommand("/npcs");
            check("Hoi quy menu 2 tang 48->45 ({3,0} + move) & lenh chat /npcs", kaio2StepOk && npcsCmdOk);

            // 20. MapCapsule giai ma ten map (-91), phan biet Tram tau vu tru theo hanh tinh & chon duong ngan nhat
            string[] fakeMaps = new string[112];
            fakeMaps[1] = "Đồi hoa cúc";
            fakeMaps[5] = "Đảo Kame";
            fakeMaps[21] = "Nhà Gôhan";
            fakeMaps[23] = "Nhà Broly";
            fakeMaps[24] = "Trạm tàu vũ trụ";
            fakeMaps[25] = "Trạm tàu vũ trụ";
            fakeMaps[26] = "Trạm tàu vũ trụ";
            fakeMaps[47] = "Rừng Karin";
            fakeMaps[74] = "Đồi hoang";
            bool capResolveOk = MapCapsule.ResolveCapsuleMapId("Về chỗ cũ", "", fakeMaps, 2) == -1
                && MapCapsule.ResolveCapsuleMapId("Về nhà", "", fakeMaps, 2) == 23
                && MapCapsule.ResolveCapsuleMapId("Trạm tàu vũ trụ", "Trái đất", fakeMaps, 2) == 24
                && MapCapsule.ResolveCapsuleMapId("Trạm tàu vũ trụ", "Namếc", fakeMaps, 2) == 25
                && MapCapsule.ResolveCapsuleMapId("Trạm tàu vũ trụ", "Xayda", fakeMaps, 2) == 26
                && MapCapsule.ResolveCapsuleMapId("Rừng Karin", "Trái đất", fakeMaps, 2) == 47;
            string[] capEntries = { "Về chỗ cũ", "Về nhà", "Đảo Kame", "Trạm tàu vũ trụ", "Rừng Karin" };
            string[] capPlanets = { "", "", "Trái đất", "Trái đất", "Trái đất" };
            int directIdx = MapCapsule.SelectBestCapsuleIndex(capEntries, capPlanets, fakeMaps, 2, 99, 47, 12, world, 1000, out int directLand);
            int shortcutIdx = MapCapsule.SelectBestCapsuleIndex(
                new[] { "Về chỗ cũ", "Về nhà", "Trạm tàu vũ trụ" },
                new[] { "", "", "Trái đất" },
                fakeMaps, 2, 99, 47, 12, world, 1000, out int shortcutLand);
            fakeMaps[109] = "Rừng băng";
            int coldBlockedIdx = MapCapsule.SelectBestCapsuleIndex(
                new[] { "Về chỗ cũ", "Rừng băng" },
                new[] { "", "Hành tinh Cold" },
                fakeMaps, 2, 64, 74, 15, world, 1000, out _, 31);
            check("MapCapsule giai ma -91 + chon diem dap rut gon tuyen + ne Cold khi di Nappa",
                capResolveOk && directIdx == 4 && directLand == 47 && shortcutIdx == 2 && shortcutLand == 24 && coldBlockedIdx == -1);

            // 21. SessionGuard.EvaluateResourceGate: che do hien cua so cho tai du lieu, che do an bo qua ngay
            bool resGateOk = SessionGuard.EvaluateResourceGate(false, false, false, false, true, 0, 0) == 0
                && SessionGuard.EvaluateResourceGate(true, true, true, false, false, 100, 0) == 0
                && SessionGuard.EvaluateResourceGate(true, false, false, false, true, 200, 0) == 2
                && SessionGuard.EvaluateResourceGate(true, true, false, false, false, 500, 0) == 1
                && SessionGuard.EvaluateResourceGate(true, false, false, true, true, 2000, 3000) == 1
                && SessionGuard.EvaluateResourceGate(true, false, false, true, true, 30000, 26000) == 0;
            check("SessionGuard.EvaluateResourceGate chong man den thieu tai nguyen", resGateOk);

            // 22. Managed canvas layout + ParseLaunchJson windowWidth/windowHeight + MapRouter probe fallback
            var laySmall = Program.ComputeManagedCanvasLayout(380, 240, null);
            var layTiny = Program.ComputeManagedCanvasLayout(180, 120, null);
            var layFull = Program.ComputeManagedCanvasLayout(1024, 600, null);
            bool layoutOk = laySmall.zoom == 2 && laySmall.frameW >= 800 && laySmall.frameH >= 480
                && layTiny.zoom == 2 && layTiny.frameW >= 800 && layTiny.frameH >= 480
                && layFull.zoom == 2 && layFull.frameW >= 900 && layFull.frameH >= 520;
            ModConfig.ResetForTest();
            bool winJsonOk = ModConfig.ParseLaunchJson("{\"windowWidth\":380,\"windowHeight\":240}")
                && ModConfig.WindowWidth == 380 && ModConfig.WindowHeight == 240;
            var p0 = MapRouter.ComputePortalTarget(0, 260, 24, 336, false, false, 1200, 336, 0);
            var p1 = MapRouter.ComputePortalTarget(0, 260, 24, 336, false, false, 1200, 336, 1);
            var p2 = MapRouter.ComputePortalTarget(0, 260, 24, 336, false, false, 1200, 336, 2);
            var sky0 = MapRouter.ComputePortalTarget(1060, 0, 1108, 24, false, false, 1200, 360, 0);
            var sky1 = MapRouter.ComputePortalTarget(1060, 0, 1108, 24, false, false, 1200, 360, 1);
            var sky2 = MapRouter.ComputePortalTarget(1060, 0, 1108, 24, false, false, 1200, 360, 2);
            bool probeOk = p0.x == 20 && p0.y == 298 && p1.x == 20 && p1.y == 336 && p2.x == 12 && p2.y == 262
                && sky0.y == 12 && sky1.y == 22 && sky2.y == 2;
            check("Managed canvas layout + windowWidth/Height + MapRouter portal probe", layoutOk && winJsonOk && probeOk);

            // 23. Hoi quy zombie disconnect + TransportScr in-world + bounded vertical hop + khoa Cold/Nappa route
            bool disconnRejected = !SessionGuard.IsInWorldScreenState(true, false, true, false, isConnected: false)
                && SessionGuard.IsInWorldScreenState(true, false, true, false, isConnected: true)
                && !SessionGuard.IsInWorldScreenState(false, true, true, false, isConnected: false)
                && SessionGuard.IsInWorldScreenState(false, true, true, false, isConnected: true)
                && SessionGuard.IsInWorldScreenState(false, false, true, false, isConnected: true, isTransportScr: true)
                && !SessionGuard.IsInWorldScreenState(false, false, true, false, isConnected: false, isTransportScr: true);
            bool boundedHopOk = GameOps.ComputeBoundedStepY(1080, 860, 240, 220, false, false) == 860
                && GameOps.ComputeBoundedStepY(420, 360, 300, 220, false, false) == 300
                && GameOps.ComputeBoundedStepY(420, 100, 50, 220, false, false) == 200;
            bool waitNoticeOk = SessionGuard.ClassifyNotice("Vui lòng chờ 30 giây để đăng nhập lại") == NoticeKind.CooldownWait
                && SessionGuard.ClassifyNotice("Xin chờ 25 giây") == NoticeKind.CooldownWait
                && SessionGuard.ClassifyNotice("Tài khoản này đã bị tạm khóa 7 phút.") == NoticeKind.CooldownWait
                && SessionGuard.ParseWaitSeconds("Tài khoản này đã bị tạm khóa 7 phút.") == 435
                && SessionGuard.ParseWaitSeconds("Vui lòng chờ 30 giây") == 33;
            var toFideLowTask = world.FindPath(19, 74, 1000, planet: 2, taskId: 25);
            var toFideHighTask = world.FindPath(19, 74, 1000, planet: 2, taskId: 32);
            var coldLocked = world.FindPath(19, 109, 1000, planet: 2, taskId: 28);
            var coldOpen = world.FindPath(19, 109, 1000, planet: 2, taskId: 31);
            bool routeSafeOk = toFideLowTask != null && toFideLowTask[0].ToMap == 68 && !toFideLowTask.Exists(e => e.ToMap == 109)
                && toFideHighTask != null && toFideHighTask[0].ToMap == 68 && !toFideHighTask.Exists(e => e.ToMap == 109)
                && coldLocked == null && coldOpen != null && coldOpen[0].ToMap == 109;
            check("Hoi quy disconnect + TransportScr + bounded hop + cooldown + Nappa 19->74 ne Cold", disconnRejected && boundedHopOk && waitNoticeOk && routeSafeOk);

            // 24. TilePathfinder BFS vuot vach da / tang ngam (Map 69/71/73) khong dinh RESET_POINT
            const int bw = 40, bh = 20;
            int[] btypes = new int[bw * bh];
            for (int x = 0; x < bw; x++) btypes[19 * bw + x] = TileMap.T_TOP | TileMap.T_SOLIDGROUND;
            for (int y = 6; y <= 18; y++) btypes[y * bw + 20] = TileMap.T_SOLIDGROUND | TileMap.T_LEFT | TileMap.T_RIGHT;
            int pcx = 700, pcy = 456;
            bool bfsOk = true, bfsDone = false;
            for (int iter = 0; iter < 25; iter++)
            {
                if (!TilePathfinder.TryComputeNextHop(bw, bh, btypes, pcx, pcy, 24, 456, 180, out int pnx, out int pny, out bool pdone))
                { bfsOk = false; break; }
                if (System.Math.Abs(pnx - pcx) > 180 || System.Math.Abs(pny - pcy) > 180
                    || !TilePathfinder.IsSegmentClear(bw, bh, btypes, pcx, pcy, pnx, pny, true))
                { bfsOk = false; break; }
                pcx = pnx; pcy = pny;
                if (pdone) { bfsDone = true; break; }
            }
            check("TilePathfinder BFS vuot tuong cao Map 71 <=180px & khong cat tuong", bfsOk && bfsDone && pcx == 24 && pcy == 456);

            // 25. Hoi quy Map 63: TilePathfinder khong cat cheo goc vach da (chi merge truc X hoac Y)
            const int cw = 20, ch = 22;
            int[] ctypes = new int[cw * ch];
            for (int x = 0; x <= 9; x++)
                for (int y = 14; y < ch; y++)
                    ctypes[y * cw + x] = TileMap.T_SOLIDGROUND | TileMap.T_TOP;
            for (int x = 10; x < cw; x++) ctypes[18 * cw + x] = TileMap.T_TOP | TileMap.T_SOLIDGROUND;
            bool cliffOk = TilePathfinder.TryComputeNextHop(cw, ch, ctypes, 228, 336, 400, 432, 144, out int cnx, out int cny, out bool cdone)
                && !cdone && System.Math.Abs(cny - 336) <= 24 && cnx > 228;
            check("Hoi quy Map 63: BFS di ngang ra khoi mep vach truoc khi xuong, khong cat cheo", cliffOk);

            // 26. Hoi quy chong kick Map 63 (Visible C#): SuspendPhysics + ResetPoint backoff + ComputeClampedHop <= 96px
            GameOps.ResetMapMoveCounters();
            GameOps.SuspendPhysicsFor(260L, 1000L);
            bool physHoldOk = GameOps.IsPhysicsSuspended(1150L) && !GameOps.IsPhysicsSuspended(1300L);
            GameOps.NotifyResetPoint();
            bool rpSettleOk = GameOps.ResetPointCountOnMap == 1 && !GameOps.IsPhysicsSuspended(1150L);
            GameOps.ResetMapMoveCounters();
            var hop96 = GameOps.ComputeClampedHop(828, 144, 20, 336, 96, 1200, 600);
            bool hopClampOk = !hop96.arrived && hop96.nx == 732 && hop96.ny == 240;
            check("Hoi quy Map 63 Visible: SuspendPhysics chong roi sawtooth + ResetPoint + hop <=96px",
                physHoldOk && rpSettleOk && hopClampOk);
        }
    }
}
