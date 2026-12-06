// Module UI chuyên dụng cho Auto Nhiệm Vụ Hàng Ngày Bò Mộng (Bảng Acc, Modal Vai Trò, X-Ray & Profile Editor)
window.MX = window.MX || {};

window.MX.DailyUI = (function () {
  function numOr(v, def) {
    return typeof v === 'number' && !Number.isNaN(v) ? v : def;
  }

  function intVal(id, def) {
    const el = document.getElementById(id);
    if (!el) return def;
    const n = parseInt(el.value, 10);
    return Number.isNaN(n) ? def : n;
  }

  function boolVal(id, def) {
    const el = document.getElementById(id);
    return el ? Boolean(el.checked) : Boolean(def);
  }

  function strVal(id, def) {
    const el = document.getElementById(id);
    return el ? String(el.value || '').trim() : def;
  }

  function fmtNum(n) {
    const v = Number(n || 0);
    if (v >= 1000000) return `${(v / 1000000).toFixed(v % 1000000 === 0 ? 0 : 1)}tr`;
    if (v >= 10000) return `${Math.round(v / 1000)}k`;
    return String(v);
  }

  function renderProgressBar(done, need, questType) {
    const n = Number(need || 0);
    if (n <= 0) return '';
    const d = Math.max(0, Math.min(n, Number(done || 0)));
    const pct = Math.max(0, Math.min(100, Math.round((d * 100) / n)));
    const cls = questType === 'gold' ? 'gold' : ((questType === 'kill' || questType === 'thief') ? 'kill' : '');
    return `<div class="dq-prog-wrap" title="Tiến trình nhiệm vụ: ${d.toLocaleString('vi-VN')} / ${n.toLocaleString('vi-VN')} (${pct}%)">` +
      `<div class="dq-prog-bar"><div class="dq-prog-fill ${cls}" style="width:${pct}%"></div></div>` +
      `<span class="dq-prog-txt">${fmtNum(d)}/${fmtNum(n)} (${pct}%)</span>` +
      `</div>`;
  }

  function roleBadge(role) {
    if (role === 1) return `<span class="badge b-sell" title="Acc phụ Nhả vàng">🪙 Nhả vàng</span>`;
    if (role === 2) return `<span class="badge b-buff" title="Acc phụ Clone hạ người">🥊 Clone</span>`;
    return `<span class="badge b-farm" title="Acc chính làm NV Bò Mộng">🐂 Làm NV</span>`;
  }

  function roleName(role) {
    if (role === 1) return 'Acc phụ Nhả vàng';
    if (role === 2) return 'Acc phụ Clone';
    return 'Acc chính Làm NV Bò Mộng';
  }

  function todayYMD() {
    const d = new Date();
    const pad = (x) => String(x).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  }

  function isAccountDoneToday(acc, ymd) {
    if (!acc) return false;
    const day = ymd || todayYMD();
    return Boolean(acc.done || (acc.daily_done_date && acc.daily_done_date === day));
  }

  function renderAccountCell(a, rt, inGame) {
    const esc = window.MX.esc;
    const priv = window.MX.privacy;
    const role = Number(a.daily_role || 0);
    const badge = roleBadge(role);

    if (role === 1 || role === 2) {
      const readyTag = inGame
        ? (rt.daily_ready
            ? ` <span class="text-green" style="font-size:11px;font-weight:700;">● Sẵn</span>`
            : ` <span class="text-gold" style="font-size:11px;">● Đang tới</span>`)
        : '';
      let sub = '';
      if (inGame && rt.daily_clients) {
        sub = `<span class="text-sky">🤝 ${esc(priv.maskText(rt.daily_clients))}</span>`;
      } else if (a.daily_serve_list && !a.daily_serve_all) {
        sub = `Riêng: ${esc(priv.maskText(a.daily_serve_list))}`;
      } else {
        sub = 'Phục vụ: Mọi acc cùng SV';
      }
      return `<div>${badge}${readyTag}</div><span class="small-sub cell-trunc" style="max-width:165px;" title="${esc(priv.maskText(rt.daily_clients || a.daily_serve_list || 'Mọi acc cùng SV'))}">${sub}</span>`;
    }

    const doneCnt = Number(rt.daily_done_count || 0);
    const cancelCnt = Number(rt.daily_cancel_count || 0);
    const cntHtml = (doneCnt > 0 || cancelCnt > 0)
      ? ` <span class="text-green" style="font-size:11px;font-weight:700;">✓${doneCnt}</span>${cancelCnt > 0 ? `<span class="text-red" style="font-size:11px;">/✕${cancelCnt}</span>` : ''}`
      : '';
    const isDoneToday = isAccountDoneToday(a);
    const maskedQuest = priv.maskText(rt.daily_quest || '');

    let sub = '';
    let barHtml = '';
    if (isDoneToday) {
      sub = `<span class="text-green">✓ Hết NV hôm nay</span>`;
    } else if (inGame && maskedQuest) {
      const peer = rt.daily_peer ? ` · 🤝${esc(priv.maskText(rt.daily_peer))}` : '';
      sub = `${esc(maskedQuest)}${peer}`;
      barHtml = renderProgressBar(rt.daily_prog_done, rt.daily_prog_need, rt.daily_type);
    } else if (inGame) {
      sub = `<span class="text-dim">Chờ nhận NV...</span>`;
    } else {
      sub = `<span class="text-dim">Chưa vào game</span>`;
    }

    return `<div>${badge}${cntHtml}</div><span class="small-sub cell-trunc" style="max-width:190px;" title="${esc(maskedQuest)}">${sub}</span>${barHtml}`;
  }

  function renderXRayExtra(a, rt) {
    const esc = window.MX.esc;
    const priv = window.MX.privacy;
    const role = Number(a.daily_role || 0);
    const progBar = renderProgressBar(rt.daily_prog_done, rt.daily_prog_need, rt.daily_type);
    const pairInfo = role === 0
      ? (rt.daily_peer ? `Đang ghép với: ${priv.maskText(rt.daily_peer)}` : 'Chưa ghép acc phụ')
      : (rt.daily_clients ? `Đang phục vụ: ${priv.maskText(rt.daily_clients)}` : (rt.daily_ready ? 'Sẵn sàng chờ khách' : 'Đang di chuyển tới điểm hẹn'));
    return `
      <div class="card" style="padding:10px;margin:0 0 10px 0;">
        <div style="font-weight:700;color:#fde68a;margin-bottom:6px;">🐂 Tiến Độ Nhiệm Vụ Bò Mộng &amp; Điều Phối Cặp</div>
        <div class="form-grid">
          <div class="small-sub"><b>Vai trò:</b> ${roleBadge(role)} (${esc(roleName(role))})</div>
          <div class="small-sub"><b>Hôm nay:</b> <span class="text-green">✓ Xong ${rt.daily_done_count || 0}</span> · <span class="text-red">✕ Hủy ${rt.daily_cancel_count || 0}</span> ${a.daily_done_date ? `· Chốt ngày: <b>${esc(a.daily_done_date)}</b>` : ''}</div>
          <div class="small-sub"><b>NV hiện tại:</b> ${esc(priv.maskText(rt.daily_quest || '—'))}${progBar}</div>
          <div class="small-sub"><b>Ghép cặp:</b> <span class="text-sky">${esc(pairInfo)}</span> ${rt.daily_spot ? `· Điểm hẹn: <code>${esc(priv.maskText(rt.daily_spot))}</code>` : ''}</div>
        </div>
      </div>
    `;
  }

  function renderRoleFields(prefix, acc, isBulkAssign) {
    const esc = window.MX.esc;
    const role = Number((acc && acc.daily_role) || 0);
    const serveList = (acc && acc.daily_serve_list) || '';
    const chk = isBulkAssign
      ? `<label class="check-row"><input type="checkbox" id="${prefix}-chk-drole" /> Đổi Vai trò Bò Mộng (áp dụng live!)</label>`
      : `<label>Vai trò Bò Mộng</label>`;
    return `
      <div class="field">
        ${chk}
        <select id="${prefix}-drole">
          <option value="0" ${role === 0 ? 'selected' : ''}>🐂 0 — Acc chính Làm NV Bò Mộng</option>
          <option value="1" ${role === 1 ? 'selected' : ''}>🪙 1 — Acc phụ Nhả vàng (chết rớt vàng)</option>
          <option value="2" ${role === 2 ? 'selected' : ''}>🥊 2 — Acc phụ Clone (bật cờ đen cho hạ)</option>
        </select>
      </div>
      <div class="field">
        <label>Acc phụ chỉ phục vụ acc (trống = mọi acc cùng SV)</label>
        <input type="text" id="${prefix}-dserve" value="${esc(serveList)}" placeholder="Vd: acc01, acc02 (để trống = phục vụ tất cả)" />
      </div>
    `;
  }

  function readRoleFields(prefix) {
    const role = intVal(`${prefix}-drole`, 0);
    const serveList = strVal(`${prefix}-dserve`, '');
    return {
      daily_role: role,
      daily_serve_all: serveList === '',
      daily_serve_list: serveList,
    };
  }

  function renderProfileCard(p) {
    const esc = window.MX.esc;
    const lvl = numOr(p.daily_level, 0);
    const goldWay = numOr(p.daily_gold_way, 0);
    const spotMode = numOr(p.daily_gold_spot_mode, 0);
    const zMode = numOr(p.daily_gold_zone_mode, 0);
    const waitMode = numOr(p.daily_wait_map_mode, 0);
    const onDone = p.daily_on_day_done || 'stand_still';
    return `
      <div class="card" style="border-color:rgba(245,158,11,0.45);">
        <div class="card-title">
          <span>🐂 Cấu Hình Auto Nhiệm Vụ Hàng Ngày Bò Mộng (20 NV/Ngày)</span>
          <label class="check-row" style="margin:0;">
            <input type="checkbox" id="d-en" ${p.daily_enabled !== false ? 'checked' : ''} />
            <b>Bật Auto NV Bò Mộng</b>
          </label>
        </div>

        <div class="chip-bar" id="d-quick-presets" style="margin-bottom:10px;">
          <span class="small-sub" style="align-self:center;color:#fde68a;font-weight:700;">⚡ Mốc chọn nhanh:</span>
          <button type="button" class="chip" data-dpreset="mob_only" title="Chỉ nhận Pem quái, hủy vàng/người/trộm">⚔️ Chỉ Pem Quái</button>
          <button type="button" class="chip" data-dpreset="solo_suicide" title="Chạy 1 acc: Pem quái + Tự sát nhặt vàng">🪙 Solo Tự Sát Vàng</button>
          <button type="button" class="chip" data-dpreset="solo_farmgold" title="Server không rơi vàng khi chết: Pem quái + Đánh quái nhặt vàng">🌾 Solo Đánh Quái Vàng</button>
          <button type="button" class="chip" data-dpreset="pair_full" title="Chạy dàn ghép cặp: Pem quái + Acc phụ Nhả vàng + Hạ Clone">🤝 Ghép Acc Phụ (Vàng+Clone)</button>
          <button type="button" class="chip" data-dpreset="all4" title="Nhận đủ cả 4 loại gồm Săn Ăn Trộm">🕵️ Full 4 Loại</button>
        </div>

        <div class="form-grid">
          <div class="field">
            <label>Mức độ nhiệm vụ nhận ở Bò Mộng</label>
            <select id="d-lvl">
              <option value="0" ${lvl === 0 ? 'selected' : ''}>Dễ (nhanh nhất, farm ngọc)</option>
              <option value="1" ${lvl === 1 ? 'selected' : ''}>Khó</option>
              <option value="2" ${lvl === 2 ? 'selected' : ''}>Siêu khó</option>
            </select>
          </div>
          <div class="field">
            <label>Khi hết 20 NV trong ngày</label>
            <select id="d-ondone">
              <option value="stand_still" ${onDone === 'stand_still' ? 'selected' : ''}>Đứng yên tại chỗ (tự mở lại sau 0h)</option>
              <option value="stop_rotate" ${onDone === 'stop_rotate' ? 'selected' : ''}>Đánh dấu Xong → Tắt tab → Xoay acc kế tiếp</option>
              <option value="auto_train" ${onDone === 'auto_train' ? 'selected' : ''}>Chuyển sang Auto Farm / Treo quái tiếp</option>
            </select>
          </div>
          <div class="field"><label>Map NPC Bò Mộng</label><input type="number" id="d-npcmap" value="${numOr(p.daily_npc_map, 47)}" min="0" /></div>
          <div class="field"><label>ID NPC Bò Mộng</label><input type="number" id="d-npcid" value="${numOr(p.daily_npc_id, 17)}" min="0" /></div>
        </div>

        <div class="check-grid" style="margin-top:10px;">
          <label class="check-row"><input type="checkbox" id="d-mob" ${p.daily_do_mob !== false ? 'checked' : ''} /> ⚔️ Nhận NV <b>Pem quái</b></label>
          <label class="check-row"><input type="checkbox" id="d-gold" ${p.daily_do_gold !== false ? 'checked' : ''} /> 🪙 Nhận NV <b>Nhặt vàng</b></label>
          <label class="check-row"><input type="checkbox" id="d-kill" ${p.daily_do_kill ? 'checked' : ''} /> 🥊 Nhận NV <b>Hạ người</b> (cần Acc Clone)</label>
          <label class="check-row"><input type="checkbox" id="d-thief" ${p.daily_do_thief !== false ? 'checked' : ''} /> 🕵️ Nhận NV <b>Săn Ăn Trộm</b></label>
        </div>

        <div style="margin-top:12px;border-top:1px solid var(--border);padding-top:10px;">
          <div class="small-sub" style="color:#fde68a;font-weight:700;margin-bottom:6px;">🪙 NV Nhặt Vàng &amp; Pem Quái</div>
          <div class="form-grid">
            <div class="field">
              <label>Cách làm NV Nhặt vàng</label>
              <select id="d-gway">
                <option value="0" ${goldWay === 0 ? 'selected' : ''}>0 — Tự sát để quái đánh rớt vàng rồi nhặt lại (solo)</option>
                <option value="1" ${goldWay === 1 ? 'selected' : ''}>1 — Gọi Acc phụ Nhả vàng cùng Server (nhanh nhất)</option>
                <option value="2" ${goldWay === 2 ? 'selected' : ''}>2 — Đánh quái nhặt vàng (server không rớt vàng khi chết)</option>
              </select>
            </div>
            <div class="field"><label>Map farm vàng cách 2 (-1 = tự chọn)</label><input type="number" id="d-gfarm" value="${numOr(p.daily_gold_farm_map, -1)}" min="-1" /></div>
            <div class="field">
              <label>Điểm hẹn Nhặt vàng / Hạ người</label>
              <select id="d-gspot">
                <option value="0" ${spotMode === 0 ? 'selected' : ''}>0 — Vách núi hành tinh (42/43/44)</option>
                <option value="1" ${spotMode === 1 ? 'selected' : ''}>1 — Làng nhà (0/7/14)</option>
                <option value="2" ${spotMode === 2 ? 'selected' : ''}>2 — Map tự chọn bên cạnh</option>
              </select>
            </div>
            <div class="field"><label>Map điểm hẹn (khi chọn Tự chọn)</label><input type="number" id="d-gspotmap" value="${numOr(p.daily_gold_spot_map, 1)}" min="0" /></div>
            <div class="field">
              <label>Khu điểm hẹn</label>
              <select id="d-gzmode">
                <option value="0" ${zMode === 0 ? 'selected' : ''}>0 — Tự chọn khu vắng (2–14)</option>
                <option value="1" ${zMode === 1 ? 'selected' : ''}>1 — Khu cố định bên cạnh</option>
              </select>
            </div>
            <div class="field"><label>Số Khu điểm hẹn cố định</label><input type="number" id="d-gzid" value="${numOr(p.daily_gold_zone_id, 5)}" min="0" max="99" /></div>
            <div class="field">
              <label>Khu khi Pem quái</label>
              <select id="d-mzmode">
                <option value="0" ${numOr(p.daily_mob_zone_mode, 0) === 0 ? 'selected' : ''}>0 — Tránh khu đông 0–1 (tự nhảy khu vắng)</option>
                <option value="1" ${numOr(p.daily_mob_zone_mode, 0) === 1 ? 'selected' : ''}>1 — Giữ nguyên khu hiện tại</option>
              </select>
            </div>
            <div class="field"><label>Đổi khu nếu không thấy quái (giây)</label><input type="number" id="d-nomob" value="${numOr(p.daily_no_mob_switch_sec, 15)}" min="5" max="120" /></div>
          </div>
          <div class="check-grid" style="margin-top:8px;">
            <label class="check-row"><input type="checkbox" id="d-mtdlt" ${p.daily_mob_use_tdlt ? 'checked' : ''} /> Dùng TDLT khi Pem quái (tắt để không tốn ngọc)</label>
            <label class="check-row"><input type="checkbox" id="d-mpick" ${p.daily_mob_pick_gold !== false ? 'checked' : ''} /> Nhặt vàng rơi trong lúc Pem quái</label>
          </div>
        </div>

        <div style="margin-top:12px;border-top:1px solid var(--border);padding-top:10px;">
          <div class="small-sub" style="color:#93c5fd;font-weight:700;margin-bottom:6px;">🕵️ Săn Ăn Trộm · ⛑️ Hồi Sinh · 🤝 Acc Phụ Đứng Chờ</div>
          <div class="form-grid">
            <div class="field"><label>Danh sách Map săn Ăn Trộm (vd: 84, 5)</label><input type="text" id="d-tmaps" value="${esc(p.daily_thief_maps || '84, 5')}" /></div>
            <div class="field"><label>Dải Khu quét Ăn Trộm (vd: 0-14)</label><input type="text" id="d-tzones" value="${esc(p.daily_thief_zones || '0-14')}" /></div>
            <div class="field"><label>Giây ở mỗi khu khi quét Ăn Trộm</label><input type="number" id="d-tzsec" value="${numOr(p.daily_thief_zone_sec, 11)}" min="3" max="60" /></div>
            <div class="field"><label>Giây đổi Map săn Ăn Trộm</label><input type="number" id="d-tmsec" value="${numOr(p.daily_thief_map_sec, 180)}" min="30" max="900" /></div>
            <div class="field">
              <label>Cách hồi sinh khi chết</label>
              <select id="d-revive">
                <option value="0" ${numOr(p.daily_revive_mode, 0) === 0 ? 'selected' : ''}>0 — Về nhà hồi sinh (miễn phí 0 ngọc)</option>
                <option value="1" ${numOr(p.daily_revive_mode, 0) === 1 ? 'selected' : ''}>1 — Hồi sinh tại chỗ (tốn ngọc)</option>
              </select>
            </div>
            <div class="field"><label>Chờ sau khi chết (giây)</label><input type="number" id="d-dwait" value="${numOr(p.daily_dead_wait_sec, 8)}" min="1" max="30" /></div>
            <div class="field"><label>% HP/KI ăn đậu Bò Mộng</label><input type="number" id="d-beanpct" value="${numOr(p.daily_bean_pct, 30)}" min="0" max="95" /></div>
            <div class="field"><label>Nghỉ khi server lag (giây)</label><input type="number" id="d-lag" value="${numOr(p.daily_lag_rest_sec, 60)}" min="5" max="300" /></div>
            <div class="field"><label>Chống kẹt NPC Bò Mộng (giây)</label><input type="number" id="d-npcstuck" value="${numOr(p.daily_npc_stuck_sec, 60)}" min="15" max="300" /></div>
            <div class="field"><label>Tự hủy NV nếu quá (phút, 0=tắt)</label><input type="number" id="d-maxmin" value="${numOr(p.daily_max_minutes, 30)}" min="0" max="180" /></div>
            <div class="field">
              <label>Chỗ Acc Phụ đứng chờ khách</label>
              <select id="d-wmode">
                <option value="0" ${waitMode === 0 ? 'selected' : ''}>0 — Vách núi hành tinh</option>
                <option value="1" ${waitMode === 1 ? 'selected' : ''}>1 — Làng nhà</option>
                <option value="2" ${waitMode === 2 ? 'selected' : ''}>2 — Map tự chọn bên dưới</option>
              </select>
            </div>
            <div class="field"><label>Map / Khu Acc Phụ chờ (Map · Khu)</label>
              <div style="display:flex;gap:6px;">
                <input type="number" id="d-wmap" value="${numOr(p.daily_wait_map_id, 1)}" min="0" style="flex:1;" title="Map ID" />
                <input type="number" id="d-wzone" value="${numOr(p.daily_wait_zone_id, 5)}" min="0" max="99" style="width:76px;" title="Khu" />
              </div>
            </div>
          </div>
          <div class="check-grid" style="margin-top:8px;">
            <label class="check-row"><input type="checkbox" id="d-tbean" ${p.daily_travel_bean !== false ? 'checked' : ''} /> Ăn 1 đậu khi về nhà còn cờ đen trước lúc bay đi</label>
            <label class="check-row"><input type="checkbox" id="d-wonly" ${p.daily_wait_only_when_client ? 'checked' : ''} /> Acc phụ chỉ chạy tới điểm hẹn khi có khách gọi</label>
          </div>
        </div>
      </div>
    `;
  }

  function readProfilePayload(cur) {
    return {
      daily_enabled: boolVal('d-en', cur.daily_enabled),
      daily_level: intVal('d-lvl', cur.daily_level || 0),
      daily_do_mob: boolVal('d-mob', cur.daily_do_mob),
      daily_do_gold: boolVal('d-gold', cur.daily_do_gold),
      daily_do_kill: boolVal('d-kill', cur.daily_do_kill),
      daily_do_thief: boolVal('d-thief', cur.daily_do_thief),
      daily_on_day_done: strVal('d-ondone', cur.daily_on_day_done || 'stand_still'),
      daily_npc_map: Math.max(0, intVal('d-npcmap', 47)),
      daily_npc_id: Math.max(0, intVal('d-npcid', 17)),
      daily_revive_mode: intVal('d-revive', 0),
      daily_dead_wait_sec: Math.max(1, intVal('d-dwait', 8)),
      daily_travel_bean: boolVal('d-tbean', true),
      daily_lag_rest_sec: Math.max(5, intVal('d-lag', 60)),
      daily_bean_pct: Math.max(0, intVal('d-beanpct', 30)),
      daily_no_mob_switch_sec: Math.max(5, intVal('d-nomob', 15)),
      daily_npc_stuck_sec: Math.max(15, intVal('d-npcstuck', 60)),
      daily_max_minutes: Math.max(0, intVal('d-maxmin', 30)),
      daily_mob_zone_mode: intVal('d-mzmode', 0),
      daily_mob_use_tdlt: boolVal('d-mtdlt', false),
      daily_mob_pick_gold: boolVal('d-mpick', true),
      daily_gold_way: intVal('d-gway', 0),
      daily_gold_farm_map: intVal('d-gfarm', -1),
      daily_gold_spot_mode: intVal('d-gspot', 0),
      daily_gold_spot_map: Math.max(0, intVal('d-gspotmap', 1)),
      daily_gold_zone_mode: intVal('d-gzmode', 0),
      daily_gold_zone_id: Math.max(0, intVal('d-gzid', 5)),
      daily_thief_maps: strVal('d-tmaps', '84, 5') || '84, 5',
      daily_thief_zone_sec: Math.max(3, intVal('d-tzsec', 11)),
      daily_thief_map_sec: Math.max(30, intVal('d-tmsec', 180)),
      daily_thief_zones: strVal('d-tzones', '0-14') || '0-14',
      daily_wait_map_mode: intVal('d-wmode', 0),
      daily_wait_map_id: Math.max(0, intVal('d-wmap', 1)),
      daily_wait_zone_id: Math.max(0, intVal('d-wzone', 5)),
      daily_wait_only_when_client: boolVal('d-wonly', false),
    };
  }

  function bindProfileCardEvents() {
    const bar = document.getElementById('d-quick-presets');
    if (!bar) return;
    const setChk = (id, v) => { const el = document.getElementById(id); if (el) el.checked = Boolean(v); };
    const setVal = (id, v) => { const el = document.getElementById(id); if (el) el.value = String(v); };
    bar.addEventListener('click', (e) => {
      const btn = e.target.closest('button[data-dpreset]');
      if (!btn) return;
      const k = btn.dataset.dpreset;
      setChk('d-en', true);
      if (k === 'mob_only') {
        setChk('d-mob', true); setChk('d-gold', false); setChk('d-kill', false); setChk('d-thief', false);
      } else if (k === 'solo_suicide') {
        setChk('d-mob', true); setChk('d-gold', true); setChk('d-kill', false); setChk('d-thief', false);
        setVal('d-gway', 0);
      } else if (k === 'solo_farmgold') {
        setChk('d-mob', true); setChk('d-gold', true); setChk('d-kill', false); setChk('d-thief', false);
        setVal('d-gway', 2);
      } else if (k === 'pair_full') {
        setChk('d-mob', true); setChk('d-gold', true); setChk('d-kill', true); setChk('d-thief', false);
        setVal('d-gway', 1);
      } else if (k === 'all4') {
        setChk('d-mob', true); setChk('d-gold', true); setChk('d-kill', true); setChk('d-thief', true);
      }
      bar.querySelectorAll('button[data-dpreset]').forEach((b) => b.classList.toggle('active', b === btn));
      window.MX.toast(`Đã chọn mốc "${btn.textContent.trim()}" — bấm 💾 Lưu & Đồng Bộ Live để áp xuống tab!`, 'ok');
    });
  }

  return {
    todayYMD,
    isAccountDoneToday,
    roleBadge,
    renderProgressBar,
    renderAccountCell,
    renderXRayExtra,
    renderRoleFields,
    readRoleFields,
    renderProfileCard,
    bindProfileCardEvents,
    readProfilePayload,
  };
})();
