// Tab 1: Bảng Quản Lý Tài Khoản Auto Nhiệm Vụ Bò Mộng (Live Telemetry + Bulk Actions + Menu Chuột Phải)
window.MX = window.MX || {};

window.MX.AccountsTab = (function () {
  const shared = (window.MX._acc = window.MX._acc || {});
  const ui = {
    filter: 'all', // all | running | pending | done | role_quest | role_gold | role_clone | warn
    search: '',
    serverFilter: '',
    tagFilter: '',
    profileFilter: '',
    selected: new Set(),
    xrayId: '',
    initialized: false,
  };

  let pointerDownInTbody = false;
  let pendingTableRender = false;
  let pointerDownTimer = null;

  function todayYMD() {
    if (window.MX.DailyUI && typeof window.MX.DailyUI.todayYMD === 'function') {
      return window.MX.DailyUI.todayYMD();
    }
    const d = new Date();
    const pad = (x) => String(x).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  }

  function isAccDoneToday(acc, ymd) {
    if (!acc) return false;
    const day = ymd || todayYMD();
    return Boolean(acc.done || (acc.daily_done_date && acc.daily_done_date === day));
  }

  function fmtGold(v) {
    const n = Number(v || 0);
    if (n >= 1000000000) return `${(n / 1000000000).toFixed(2)} tỷ`;
    if (n >= 1000000) return `${(n / 1000000).toFixed(1)} tr`;
    if (n >= 1000) return `${Math.round(n / 1000)}k`;
    return String(n);
  }

  function getFilteredRows() {
    const st = window.MX.state;
    const q = ui.search.trim().toLowerCase();
    const today = todayYMD();
    return (st.rows || []).filter((r) => {
      const a = r.account || {};
      const rt = r.runtime || {};
      const doneToday = isAccDoneToday(a, today);
      if (ui.filter === 'running' && !rt.running) return false;
      if (ui.filter === 'pending' && doneToday) return false;
      if (ui.filter === 'done' && !doneToday) return false;
      if (ui.filter === 'role_quest' && Number(a.daily_role || 0) !== 0) return false;
      if (ui.filter === 'role_gold' && Number(a.daily_role || 0) !== 1) return false;
      if (ui.filter === 'role_clone' && Number(a.daily_role || 0) !== 2) return false;
      if (ui.filter === 'warn' && !(rt.fsm_state === 'ERROR' || rt.last_error || r.proxy_status === 'die')) return false;
      if (ui.serverFilter && a.server_id !== ui.serverFilter) return false;
      if (ui.tagFilter && (a.tag || '') !== ui.tagFilter) return false;
      if (ui.profileFilter && a.profile_id !== ui.profileFilter) return false;
      if (q) {
        const hay = `${a.username || ''} ${rt.char_name || ''} ${a.note || ''} ${a.tag || ''} ${r.server_name || ''} ${r.profile_name || ''} ${rt.map_name || ''} ${rt.daily_quest || ''} ${rt.status_text || ''}`.toLowerCase();
        if (!hay.includes(q)) return false;
      }
      return true;
    });
  }

  function render() {
    const root = document.getElementById('tab-accounts');
    if (!ui.initialized) {
      root.innerHTML = `
        <div class="toolbar">
          <div class="toolbar-group">
            <input type="text" id="acc-search" placeholder="🔍 Tìm tài khoản, nhóm, map, NV Bò Mộng..." style="width:250px;" />
            <select id="acc-filter-sv"><option value="">Tất cả Server</option></select>
            <select id="acc-filter-prof"><option value="">Tất cả Kịch Bản</option></select>
            <select id="acc-filter-tag"><option value="">Tất cả Nhóm</option></select>
          </div>
          <div class="toolbar-group">
            <button class="btn btn-primary" id="btn-add-acc-bulk">＋ Thêm Acc</button>
            <button class="btn btn-secondary" id="btn-export-acc">⤓ Xuất Acc</button>
          </div>
        </div>

        <div class="chip-bar" id="acc-chips">
          <button class="chip active" data-f="all">Tất cả</button>
          <button class="chip" data-f="running">Đang chạy</button>
          <button class="chip" data-f="pending">Chưa xong</button>
          <button class="chip" data-f="done">Hết NV hôm nay</button>
          <button class="chip" data-f="role_quest">🐂 Acc Làm NV</button>
          <button class="chip" data-f="role_gold">🪙 Acc Nhả vàng</button>
          <button class="chip" data-f="role_clone">🥊 Acc Clone</button>
          <button class="chip" data-f="warn">Cảnh báo / Lỗi</button>
        </div>

        <div class="bulk-bar hidden" id="acc-bulk-bar">
          <strong id="bulk-count" class="text-gold">Đã chọn 0</strong>
          <button class="btn btn-xs btn-success" data-bulk="start">▶ Chạy</button>
          <button class="btn btn-xs btn-sky" data-bulk="start_headless" title="Mở ngầm không cửa sổ (0% GPU, ~0% CPU, giảm 3× RAM)">👻 Treo ngầm</button>
          <button class="btn btn-xs btn-secondary" data-bulk="open_visible" title="Mở lại có cửa sổ game để cầm tay">👁 Mở có hình</button>
          <button class="btn btn-xs btn-danger-ghost" data-bulk="stop">⏹ Dừng</button>
          <button class="btn btn-xs btn-secondary" data-bulk="restart">↻ Mở lại</button>
          <button class="btn btn-xs btn-secondary" data-bulk="assign">🏷️ Gán hàng loạt</button>
          <button class="btn btn-xs btn-success" data-bulk="role_quest" title="Đặt nhanh các acc chọn làm Acc Chính Bò Mộng (đồng bộ live)">🐂 Làm NV</button>
          <button class="btn btn-xs btn-sky" data-bulk="role_gold" title="Đặt nhanh các acc chọn làm Acc Phụ Nhả Vàng (đồng bộ live)">🪙 Nhả vàng</button>
          <button class="btn btn-xs btn-sky" data-bulk="role_clone" title="Đặt nhanh các acc chọn làm Acc Phụ Clone hạ người (đồng bộ live)">🥊 Clone</button>
          <button class="btn btn-xs btn-sky" data-bulk="switch_zone">🔀 Đổi khu vắng</button>
          <button class="btn btn-xs btn-sky" data-bulk="force_sell">💰 Ép bán rác</button>
          <button class="btn btn-xs btn-secondary" data-bulk="pause">⏸ Tạm dừng</button>
          <button class="btn btn-xs btn-secondary" data-bulk="resume">▶ Tiếp tục</button>
          <button class="btn btn-xs btn-secondary" data-bulk="toggle_mob">👾 Ẩn/Hiện quái</button>
          <button class="btn btn-xs btn-secondary" data-bulk="toggle_char">🧍 Ẩn/Hiện NV</button>
          <button class="btn btn-xs btn-secondary" data-bulk="toggle_inv">🎒 Túi Dọc/Ngang</button>
          <button class="btn btn-xs btn-secondary" data-bulk="toggle_fastatk">⚡ Xóa anim</button>
          <button class="btn btn-xs btn-secondary" data-bulk="black">🌑 Màn đen VPS</button>
          <button class="btn btn-xs btn-secondary" data-bulk="reset_done">↺ Reset ngày NV</button>
          <button class="btn btn-xs btn-danger" data-bulk="delete">🗑 Xóa</button>
        </div>

        <div class="table-wrap">
          <table class="data-table">
            <thead>
              <tr>
                <th style="width:26px;"><input type="checkbox" id="acc-check-all" /></th>
                <th style="width:26px;">#</th>
                <th>Nhóm</th>
                <th>Tài khoản / NV</th>
                <th>SV · Kịch bản</th>
                <th>Map · Khu</th>
                <th>Vàng · Ngọc</th>
                <th>Túi · RAM</th>
                <th>Vai Trò · NV Bò Mộng</th>
                <th>Proxy</th>
                <th>Trạng thái</th>
                <th class="col-actions" style="width:112px;">Thao tác</th>
              </tr>
            </thead>
            <tbody id="acc-tbody"></tbody>
          </table>
        </div>
      `;
      bindStaticEvents();
      ui.initialized = true;
    }

    syncDropdownFilters();
    renderTableBody();
    updateBulkBar();
    shared.refreshOpenXRayIfNeeded();
  }

  function bindStaticEvents() {
    document.getElementById('acc-search').oninput = (e) => {
      ui.search = e.target.value;
      renderTableBody();
    };
    document.getElementById('acc-filter-sv').onchange = (e) => {
      ui.serverFilter = e.target.value;
      renderTableBody();
    };
    document.getElementById('acc-filter-prof').onchange = (e) => {
      ui.profileFilter = e.target.value;
      renderTableBody();
    };
    document.getElementById('acc-filter-tag').onchange = (e) => {
      ui.tagFilter = e.target.value;
      renderTableBody();
    };
    document.getElementById('acc-chips').addEventListener('click', (e) => {
      const btn = e.target.closest('.chip');
      if (!btn) return;
      ui.filter = btn.dataset.f;
      document.querySelectorAll('#acc-chips .chip').forEach((c) => c.classList.toggle('active', c === btn));
      renderTableBody();
    });
    document.getElementById('acc-check-all').onchange = (e) => {
      const rows = getFilteredRows();
      if (e.target.checked) rows.forEach((r) => ui.selected.add(r.account.id));
      else rows.forEach((r) => ui.selected.delete(r.account.id));
      renderTableBody();
      updateBulkBar();
    };
    document.getElementById('btn-add-acc-bulk').onclick = () => shared.openBulkAddModal();
    document.getElementById('btn-export-acc').onclick = () => shared.openExportModal();

    document.getElementById('acc-bulk-bar').addEventListener('click', async (e) => {
      const btn = e.target.closest('button[data-bulk]');
      if (!btn) return;
      const ids = Array.from(ui.selected);
      if (ids.length === 0) return;
      await shared.executeBulkAction(btn.dataset.bulk, ids);
    });

    const tbody = document.getElementById('acc-tbody');
    const clearPointerHold = () => {
      if (!pointerDownInTbody) return;
      pointerDownInTbody = false;
      if (pointerDownTimer) {
        clearTimeout(pointerDownTimer);
        pointerDownTimer = null;
      }
      if (pendingTableRender) {
        pendingTableRender = false;
        setTimeout(() => renderTableBody(), 0);
      }
    };
    tbody.addEventListener('mousedown', () => {
      pointerDownInTbody = true;
      if (pointerDownTimer) clearTimeout(pointerDownTimer);
      pointerDownTimer = setTimeout(clearPointerHold, 550);
    });
    document.addEventListener('mouseup', clearPointerHold);

    tbody.addEventListener('change', (e) => {
      const chk = e.target.closest('.row-chk');
      if (!chk) return;
      const id = chk.dataset.id;
      if (chk.checked) ui.selected.add(id);
      else ui.selected.delete(id);
      const tr = chk.closest('tr');
      if (tr) tr.classList.toggle('selected', chk.checked);
      const rows = getFilteredRows();
      const chkAll = document.getElementById('acc-check-all');
      if (chkAll) {
        chkAll.checked = rows.length > 0 && rows.every((r) => ui.selected.has(r.account.id));
      }
      updateBulkBar();
    });

    tbody.addEventListener('click', async (e) => {
      const btn = e.target.closest('button[data-act]');
      if (btn) {
        e.stopPropagation();
        const id = btn.dataset.id;
        const act = btn.dataset.act;
        try {
          if (act === 'start') {
            await shared.executeBulkAction('start', [id]);
            return;
          }
          else if (act === 'start_headless') {
            await window.MX.api.StartHeadless([id]);
            window.MX.toast('👻 Đang mở tab Treo ngầm không cửa sổ (Headless VPS)...', 'ok');
          } else if (act === 'stop') await window.MX.api.StopSelected([id]);
          else if (act === 'focus') await window.MX.api.FocusWindow(id);
          else if (act === 'open_visible') {
            await window.MX.api.StartVisible([id]);
            window.MX.toast('👁 Đang mở lại tab ở chế độ có hình (cầm tay)...', 'ok');
          } else if (act === 'edit') shared.openEditAccountModal(id);
        } catch (err) {
          window.MX.toast(String(err), 'err');
        }
        return;
      }
      const xrayEl = e.target.closest('[data-xray]');
      if (xrayEl) {
        e.stopPropagation();
        shared.openAccountXRayModal(xrayEl.dataset.xray);
      }
    });

    tbody.addEventListener('contextmenu', (e) => {
      const tr = e.target.closest('tr[data-id]');
      if (!tr) return;
      e.preventDefault();
      const id = tr.dataset.id;
      if (!ui.selected.has(id)) {
        ui.selected.clear();
        ui.selected.add(id);
        renderTableBody();
        updateBulkBar();
      }
      shared.openContextMenu(e.clientX, e.clientY, Array.from(ui.selected));
    });
  }

  function syncDropdownFilters() {
    const st = window.MX.state;
    const svSel = document.getElementById('acc-filter-sv');
    const profSel = document.getElementById('acc-filter-prof');
    const tagSel = document.getElementById('acc-filter-tag');

    const svList = st.servers || [];
    const profList = st.profiles || [];
    const tags = Array.from(new Set((st.rows || []).map((r) => r.account.tag).filter(Boolean))).sort();

    if (ui.serverFilter && !svList.some((s) => s.id === ui.serverFilter)) ui.serverFilter = '';
    if (ui.profileFilter && !profList.some((p) => p.id === ui.profileFilter)) ui.profileFilter = '';
    if (ui.tagFilter && !tags.includes(ui.tagFilter)) ui.tagFilter = '';

    fillSelect(svSel, 'Tất cả Server', svList.map((s) => [s.id, s.name]), ui.serverFilter);
    fillSelect(profSel, 'Tất cả Kịch Bản', profList.map((p) => [p.id, p.name]), ui.profileFilter);
    const privOn = window.MX.privacy.isOn();
    fillSelect(tagSel, 'Tất cả Nhóm', tags.map((t, i) => [t, privOn ? `Nhóm #${i + 1}` : t]), ui.tagFilter);
  }

  function fillSelect(el, defaultLabel, items, curVal) {
    const sig = items.map((x) => x.join('=')).join('|');
    if (el.dataset.sig !== sig) {
      el.dataset.sig = sig;
      el.innerHTML = `<option value="">${window.MX.esc(defaultLabel)}</option>` +
        items.map(([v, l]) => `<option value="${window.MX.esc(v)}">${window.MX.esc(l)}</option>`).join('');
    }
    el.value = curVal;
  }

  function fsmBadge(rt, acc) {
    if (isAccDoneToday(acc) || rt.fsm_state === 'DONE') return `<span class="badge b-done">✓ XONG NGÀY</span>`;
    if (rt.paused) return `<span class="badge b-pause">⏸ TẠM DỪNG</span>`;
    switch (rt.fsm_state) {
      case 'QUEST':
        if (acc && acc.daily_role === 1) return `<span class="badge b-sell">🪙 NHẢ VÀNG</span>`;
        if (acc && acc.daily_role === 2) return `<span class="badge b-buff">🥊 CLONE</span>`;
        return `<span class="badge b-farm">🐂 BÒ MỘNG</span>`;
      case 'FARM': return `<span class="badge b-farm">⚔ TREO QUÁI</span>`;
      case 'SELL': return `<span class="badge b-sell">💰 BÁN RÁC</span>`;
      case 'BUFF': return `<span class="badge b-buff">⏳ CHỜ ỔN ĐỊNH</span>`;
      case 'TRAVEL':
      case 'ZONE': return `<span class="badge b-store">🧭 DI CHUYỂN</span>`;
      case 'LOGIN': return `<span class="badge b-buff">🔑 ĐĂNG NHẬP</span>`;
      case 'DEAD': return `<span class="badge b-err">💀 HỒI SINH</span>`;
      case 'ERROR': return `<span class="badge b-err">⚠ LỖI</span>`;
      default: return `<span class="badge b-idle">● NGHỈ</span>`;
    }
  }

  function planetBadge(planet) {
    if (planet === 'TĐ') return `<span class="badge b-td">TĐ</span>`;
    if (planet === 'NM') return `<span class="badge b-nm">NM</span>`;
    if (planet === 'XD') return `<span class="badge b-xd">XD</span>`;
    return '';
  }

  function buildRowCellsHtml(r, idx, checked) {
    const a = r.account || {};
    const rt = r.runtime || {};
    const esc = window.MX.esc;
    const inGame = rt.running && rt.connected && Boolean(rt.char_name) && rt.fsm_state !== 'LOGIN' && rt.fsm_state !== 'IDLE';

    const mapNameRaw = inGame ? (rt.map_name || ('Map ' + rt.map_id)) : '—';
    const mapText = inGame
      ? `<span class="cell-trunc cell-map" title="${esc(mapNameRaw)} · K${rt.zone_id} [${rt.zone_players}/${rt.zone_max || 15}] · (${rt.cx || 0}, ${rt.cy || 0})">${esc(mapNameRaw)}</span><span class="small-sub"><b>K${rt.zone_id}</b> <span class="text-dim">[${rt.zone_players}/${rt.zone_max || 15}]</span></span>`
      : `<span class="text-dim">—</span>`;

    const tdltTag = rt.has_tdlt_active ? ` · <span class="text-green">TDLT:${rt.tdlt_minutes}p</span>` : (rt.tdlt_minutes > 0 ? ` · TDLT:${rt.tdlt_minutes}p` : '');
    const resText = inGame
      ? `<span class="text-gold" title="Vàng: ${Number(rt.gold || 0).toLocaleString('vi-VN')}">🪙${fmtGold(rt.gold)}</span><span class="small-sub">💎${rt.gem}/${rt.gem_lock}${tdltTag}</span>`
      : `<span class="text-dim">—</span>`;

    const maxRam = Number((window.MX.state.settings && window.MX.state.settings.max_tab_ram_mb) || 0);
    const ramCls = (maxRam > 0 && rt.ram_mb >= maxRam) ? 'text-red' : ((maxRam > 0 && rt.ram_mb >= maxRam - 50) ? 'text-gold' : 'text-dim');
    const hlIcon = (rt.running && rt.headless) ? `<span title="Đang treo ngầm Headless (siêu nhẹ VPS)">👻</span>` : '';
    const ramTag = (rt.running && rt.ram_mb > 0) ? `${hlIcon}<span class="${ramCls}" title="RAM thực tế của tab game">${rt.ram_mb}MB</span>` : hlIcon;
    const bagBox = inGame
      ? `<span class="${rt.bag_used >= rt.bag_max && rt.bag_max > 0 ? 'text-red' : ''}">Túi ${rt.bag_used}/${rt.bag_max}</span><span class="small-sub">${ramTag || '—'}</span>`
      : (rt.running && (rt.ram_mb > 0 || rt.headless)
          ? `<span class="text-dim">—</span><span class="small-sub">${ramTag}</span>`
          : `<span class="text-dim">—</span>`);

    const dailyHtml = window.MX.DailyUI
      ? window.MX.DailyUI.renderAccountCell(a, rt, inGame)
      : '<span class="text-dim">—</span>';

    const proxyLabelStr = String(r.proxy_label || '');
    const prxCls = r.proxy_status === 'die' ? 'text-red' : (proxyLabelStr.startsWith('Home') ? 'text-dim' : 'text-green');
    const priv = window.MX.privacy;
    const dispTag = priv.maskTag(a.tag);
    const dispUser = priv.maskUser(a.username, a.id);
    const dispChar = priv.maskChar(rt.char_name, a.note || 'Chưa vào game');
    const dispProxyRaw = priv.maskProxyLabel(proxyLabelStr);
    const dispProxyShort = dispProxyRaw.replace(' (riêng)', ' (R)');
    const dispStatus = priv.maskText(rt.status_text || '');
    const svLabel = r.server_name || a.server_id || '';
    const profLabel = r.profile_name || 'Mặc định';

    return `
      <td><input type="checkbox" class="row-chk" data-id="${esc(a.id)}" ${checked ? 'checked' : ''} /></td>
      <td class="text-dim">${idx + 1}</td>
      <td>${dispTag ? `<span class="badge b-tag cell-trunc cell-tag" title="${esc(dispTag)}">${esc(dispTag)}</span>` : '<span class="text-dim">—</span>'}</td>
      <td>
        <div style="display:flex;align-items:center;gap:4px;">
          <b class="cell-trunc cell-user" title="${esc(dispUser)}">${esc(dispUser)}</b>${planetBadge(rt.planet)}
        </div>
        <span class="small-sub cell-trunc cell-user" title="${esc(dispChar)}">${esc(dispChar)}</span>
      </td>
      <td>
        <span class="cell-trunc cell-prof" title="${esc(svLabel)}">${esc(svLabel)}</span>
        <span class="small-sub cell-trunc cell-prof" title="${esc(profLabel)}">${esc(profLabel)}</span>
      </td>
      <td>${mapText}</td>
      <td>${resText}</td>
      <td>${bagBox}</td>
      <td data-xray="${esc(a.id)}" style="cursor:pointer;" title="Bấm để Soi X-Quang tiến độ Bò Mộng &amp; ghép cặp">${dailyHtml}</td>
      <td class="${prxCls}"><span class="cell-trunc cell-proxy" title="${esc(dispProxyRaw)}">${esc(dispProxyShort)}</span></td>
      <td data-xray="${esc(a.id)}" style="cursor:pointer;" title="Bấm để Soi X-Quang chi tiết acc (tọa độ, tiến độ NV, ghép cặp, 25 bước gần nhất)">
        <div>${fsmBadge(rt, a)}</div>
        <span class="small-sub cell-trunc cell-status" title="${esc(dispStatus)}">${esc(dispStatus)}</span>
      </td>
      <td class="col-actions">
        <div class="act-btns">
          ${rt.running
            ? `<button class="btn btn-xs btn-danger-ghost" data-act="stop" data-id="${esc(a.id)}" title="Dừng tab">⏹</button>
               ${rt.headless
                 ? `<button class="btn btn-xs btn-sky" data-act="open_visible" data-id="${esc(a.id)}" title="Đang treo ngầm Headless — bấm để mở lại CÓ CỬA SỔ cầm tay">👁</button>`
                 : `<button class="btn btn-xs btn-sky" data-act="focus" data-id="${esc(a.id)}" title="Hiện cửa sổ game">👁</button>
                    <button class="btn btn-xs btn-secondary" data-act="start_headless" data-id="${esc(a.id)}" title="Chuyển sang Treo ngầm Headless siêu nhẹ VPS">👻</button>`
               }`
            : `<button class="btn btn-xs btn-success" data-act="start" data-id="${esc(a.id)}" title="Chạy acc">▶</button>
               <button class="btn btn-xs btn-sky" data-act="start_headless" data-id="${esc(a.id)}" title="Treo ngầm không cửa sổ (Headless VPS)">👻</button>`
          }
          <button class="btn btn-xs btn-secondary" data-act="edit" data-id="${esc(a.id)}" title="Sửa cấu hình acc">✎</button>
        </div>
      </td>
    `;
  }

  function renderTableBody() {
    const tbody = document.getElementById('acc-tbody');
    if (!tbody) return;
    if (pointerDownInTbody) {
      pendingTableRender = true;
      return;
    }
    const validIds = new Set((window.MX.state.rows || []).map((r) => r.account && r.account.id).filter(Boolean));
    for (const id of Array.from(ui.selected)) {
      if (!validIds.has(id)) ui.selected.delete(id);
    }
    const rows = getFilteredRows();
    const chkAll = document.getElementById('acc-check-all');
    if (chkAll) {
      chkAll.checked = rows.length > 0 && rows.every((r) => ui.selected.has(r.account.id));
    }

    if (rows.length === 0) {
      const emptyHtml = `<tr><td colspan="12" style="text-align:center;padding:34px;color:var(--text-dim);">Chưa có tài khoản nào khớp bộ lọc — bấm <b>＋ Thêm Acc</b> để dán danh sách tài khoản vào nhé!</td></tr>`;
      if (tbody._isEmpty !== true) {
        tbody.innerHTML = emptyHtml;
        tbody._isEmpty = true;
      }
      return;
    }
    if (tbody._isEmpty) {
      tbody.innerHTML = '';
      tbody._isEmpty = false;
    }

    const existingById = new Map();
    Array.from(tbody.children).forEach((tr) => {
      if (tr.dataset && tr.dataset.id) existingById.set(tr.dataset.id, tr);
    });

    rows.forEach((r, idx) => {
      const id = r.account.id;
      const checked = ui.selected.has(id);
      const wantCls = checked ? 'selected' : '';
      const cellsHtml = buildRowCellsHtml(r, idx, checked);

      let tr = existingById.get(id);
      if (!tr) {
        tr = document.createElement('tr');
        tr.dataset.id = id;
      } else {
        existingById.delete(id);
      }

      if (tr.className !== wantCls) tr.className = wantCls;
      if (tr._lastHtml !== cellsHtml) {
        tr.innerHTML = cellsHtml;
        tr._lastHtml = cellsHtml;
      } else {
        const chkEl = tr.querySelector('.row-chk');
        if (chkEl && chkEl.checked !== checked) chkEl.checked = checked;
      }

      const curNodeAtIdx = tbody.children[idx];
      if (curNodeAtIdx !== tr) {
        tbody.insertBefore(tr, curNodeAtIdx || null);
      }
    });

    for (const staleTr of existingById.values()) {
      staleTr.remove();
    }
  }

  function updateBulkBar() {
    const bar = document.getElementById('acc-bulk-bar');
    if (!bar) return;
    if (ui.selected.size > 0) {
      bar.classList.remove('hidden');
      document.getElementById('bulk-count').textContent = `Đã chọn ${ui.selected.size} acc`;
    } else {
      bar.classList.add('hidden');
    }
  }

  Object.assign(shared, { ui, fsmBadge, renderTableBody, updateBulkBar });
  return { render };
})();
