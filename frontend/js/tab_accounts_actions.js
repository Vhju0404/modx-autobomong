// Tab 1 (Actions): Menu chuột phải, thao tác hàng loạt & helper Proxy cho bảng Tài Khoản
window.MX = window.MX || {};

(function () {
  const shared = (window.MX._acc = window.MX._acc || {});

  function openContextMenu(x, y, ids) {
    const cm = document.getElementById('ctx-menu');
    const items = [
      { label: `▶ Chạy theo Profile (${ids.length} acc)`, act: 'start' },
      { label: `👻 Treo ngầm không cửa sổ (${ids.length} acc)`, act: 'start_headless' },
      { label: `👁 Mở có hình cầm tay (${ids.length} acc)`, act: 'open_visible' },
      { label: '🩻 Soi X-Quang chi tiết acc', act: 'xray' },
      { label: `⏹ Dừng (${ids.length} acc)`, act: 'stop' },
      { label: '↻ Khởi động lại', act: 'restart' },
      { sep: true },
      { label: '🔀 Gửi lệnh: Đổi khu vắng ngay', act: 'switch_zone' },
      { label: '💰 Gửi lệnh: Ép đi bán rác', act: 'force_sell' },
      { label: '⏸ Tạm dừng Auto (cầm tay)', act: 'pause' },
      { label: '▶ Tiếp tục Auto', act: 'resume' },
      { label: '👾 Ẩn / Hiện hình ảnh quái', act: 'toggle_mob' },
      { label: '🧍 Ẩn / Hiện nhân vật & phụ kiện', act: 'toggle_char' },
      { label: '🎒 Chuyển Hành trang Dọc / Ngang', act: 'toggle_inv' },
      { label: '⚡ Bật / Tắt đánh xóa anim', act: 'toggle_fastatk' },
      { label: '🌑 Bật/Tắt màn đen VPS', act: 'black' },
      { sep: true },
      { label: '🐂 Đặt vai: Acc Chính Làm NV (live)', act: 'role_quest' },
      { label: '🪙 Đặt vai: Acc Phụ Nhả Vàng (live)', act: 'role_gold' },
      { label: '🥊 Đặt vai: Acc Phụ Clone (live)', act: 'role_clone' },
      { label: '🏷️ Gán Vai trò / Kịch bản / Server / Proxy', act: 'assign' },
      { label: '↺ Reset ngày Bò Mộng (chạy lại hôm nay)', act: 'reset_done' },
      { label: '🗑 Xóa tài khoản đã chọn', act: 'delete', danger: true },
    ];
    cm.innerHTML = items.map((it) => it.sep
      ? `<div class="ctx-sep"></div>`
      : `<button class="ctx-item ${it.danger ? 'danger' : ''}" data-act="${window.MX.esc(it.act)}">${window.MX.esc(it.label)}</button>`
    ).join('');
    cm.classList.remove('hidden');
    const rect = cm.getBoundingClientRect();
    const maxW = Math.max(8, window.innerWidth - (rect.width || 230) - 8);
    const maxH = Math.max(8, window.innerHeight - (rect.height || 360) - 8);
    cm.style.left = `${Math.max(8, Math.min(x, maxW))}px`;
    cm.style.top = `${Math.max(8, Math.min(y, maxH))}px`;

    cm.querySelectorAll('.ctx-item').forEach((btn) => {
      btn.onclick = async () => {
        cm.classList.add('hidden');
        await executeBulkAction(btn.dataset.act, ids);
      };
    });
  }

  window.MX.openRunModePicker = function (title, onPick) {
    const html = `
      <div style="display:grid;grid-template-columns:1fr 1fr;gap:12px;padding:6px 0;">
        <button type="button" id="pick-mode-visible" class="btn btn-secondary" style="display:flex;flex-direction:column;align-items:flex-start;gap:6px;padding:14px;text-align:left;height:auto;border:1px solid rgba(56,189,248,0.45);">
          <div style="font-size:15px;font-weight:800;color:#7dd3fc;">1. 👁 Chạy hiện tab</div>
          <div class="small-sub" style="white-space:normal;line-height:1.4;">Mở cửa sổ <b>NroClient250 (.NET 10)</b> để xem trực tiếp &amp; cầm tay khi cần.</div>
        </button>
        <button type="button" id="pick-mode-headless" class="btn btn-secondary" style="display:flex;flex-direction:column;align-items:flex-start;gap:6px;padding:14px;text-align:left;height:auto;border:1px solid rgba(52,211,153,0.5);">
          <div style="font-size:15px;font-weight:800;color:#6ee7b7;">2. 👻 Chạy ẩn tab (Siêu nhẹ)</div>
          <div class="small-sub" style="white-space:normal;line-height:1.4;">Chạy ngầm <b>Rust IOCP Multi-Session</b> (0 cửa sổ, ~1 MB RAM/acc, treo 24/7).</div>
        </button>
      </div>
    `;
    window.MX.modal.open(title || 'Chọn chế độ chạy', html, [
      { label: 'Hủy', cls: 'btn-secondary', onClick: () => window.MX.modal.close() },
    ]);
    const bind = (elId, mode) => {
      const el = document.getElementById(elId);
      if (!el) return;
      el.onclick = async () => {
        window.MX.modal.close();
        try {
          await onPick(mode);
        } catch (err) {
          window.MX.toast(String(err), 'err');
        }
      };
    };
    bind('pick-mode-visible', 'visible');
    bind('pick-mode-headless', 'headless');
  };

  async function executeBulkAction(act, ids) {
    try {
      if (act === 'start') {
        window.MX.openRunModePicker(`Chọn chế độ chạy (${ids.length} acc)`, async (mode) => {
          if (mode === 'headless') {
            await window.MX.api.StartHeadless(ids);
            window.MX.toast(`👻 Đang mở ${ids.length} acc chế độ Ẩn tab (Rust Multi-Session)...`, 'ok');
          } else {
            await window.MX.api.StartVisible(ids);
            window.MX.toast(`👁 Đang mở ${ids.length} acc chế độ Hiện tab (NroClient250)...`, 'ok');
          }
        });
      } else if (act === 'start_headless') {
        await window.MX.api.StartHeadless(ids);
        window.MX.toast(`👻 Đang mở ${ids.length} tài khoản Treo ngầm (Headless 0 cửa sổ)...`, 'ok');
      } else if (act === 'open_visible') {
        await window.MX.api.StartVisible(ids);
        window.MX.toast(`Đang mở ${ids.length} tài khoản ở chế độ CÓ CỬA SỔ...`, 'ok');
      } else if (act === 'xray') {
        if (ids.length > 0) shared.openAccountXRayModal(ids[0]);
      } else if (act === 'stop') {
        await window.MX.api.StopSelected(ids);
        window.MX.toast(`Đã dừng ${ids.length} tài khoản.`);
      } else if (act === 'restart') {
        await window.MX.api.RestartSelected(ids);
        window.MX.toast(`Đang khởi động lại ${ids.length} tài khoản...`, 'ok');
      } else if (act === 'assign') {
        shared.openBulkAssignModal(ids);
      } else if (act === 'role_quest' || act === 'role_gold' || act === 'role_clone') {
        const roleNum = act === 'role_gold' ? 1 : (act === 'role_clone' ? 2 : 0);
        const roleTxt = roleNum === 1 ? '🪙 Acc Nhả vàng' : (roleNum === 2 ? '🥊 Acc Clone' : '🐂 Acc Làm NV');
        await window.MX.api.BulkAssignAccounts({
          ids,
          set_daily_role: true,
          daily_role: roleNum,
          daily_serve_all: true,
          daily_serve_list: '',
        });
        window.MX.toast(`Đã chuyển ${ids.length} acc sang vai ${roleTxt} (đồng bộ live!).`, 'ok');
        await window.MX.refreshBootstrap();
      } else if (act === 'switch_zone') {
        const n = await window.MX.api.SendHotCommand(ids, 'switch_zone', '');
        window.MX.toast(`Đã gửi lệnh đổi khu vắng tới ${n} tab đang chạy.`, 'ok');
      } else if (act === 'force_store') {
        const n = await window.MX.api.SendHotCommand(ids, 'force_store', '');
        window.MX.toast(`Đã ép ${n} tab về nhà cất đồ.`, 'ok');
      } else if (act === 'force_sell') {
        const n = await window.MX.api.SendHotCommand(ids, 'force_sell', '');
        window.MX.toast(`Đã ép ${n} tab đi bán đồ rác.`, 'ok');
      } else if (act === 'pause') {
        const n = await window.MX.api.SendHotCommand(ids, 'pause', '');
        window.MX.toast(`Đã tạm dừng auto trên ${n} tab.`);
      } else if (act === 'resume') {
        const n = await window.MX.api.SendHotCommand(ids, 'resume', '');
        window.MX.toast(`Đã tiếp tục auto trên ${n} tab.`, 'ok');
      } else if (act === 'black') {
        const n = await window.MX.api.SendHotCommand(ids, 'toggle_black_screen', '');
        window.MX.toast(`Đã bật/tắt màn đen VPS cho ${n} tab.`);
      } else if (act === 'toggle_mob') {
        const n = await window.MX.api.SendHotCommand(ids, 'toggle_mob_graphics', '');
        window.MX.toast(`Đã chuyển Ẩn/Hiện hình quái cho ${n} tab.`);
      } else if (act === 'toggle_char') {
        const n = await window.MX.api.SendHotCommand(ids, 'toggle_char_graphics', '');
        window.MX.toast(`Đã chuyển Ẩn/Hiện nhân vật & phụ kiện cho ${n} tab.`);
      } else if (act === 'toggle_inv') {
        const n = await window.MX.api.SendHotCommand(ids, 'toggle_inventory_mode', '');
        window.MX.toast(`Đã chuyển Hành trang Dọc / Ngang cho ${n} tab.`);
      } else if (act === 'toggle_fastatk') {
        const n = await window.MX.api.SendHotCommand(ids, 'toggle_fast_attack', '');
        window.MX.toast(`Đã bật/tắt Đánh quái xóa anim cho ${n} tab.`);
      } else if (act === 'reset_done') {
        await window.MX.api.ResetDoneAccounts(ids);
        window.MX.toast(`Đã reset trạng thái Done cho ${ids.length} tài khoản.`, 'ok');
      } else if (act === 'delete') {
        if (!confirm(`Xóa vĩnh viễn ${ids.length} tài khoản đã chọn?`)) return;
        await window.MX.api.DeleteAccounts(ids);
        ids.forEach((id) => shared.ui.selected.delete(id));
        const chkAll = document.getElementById('acc-check-all');
        if (chkAll) chkAll.checked = false;
        window.MX.toast(`Đã xóa sạch ${ids.length} tài khoản & dữ liệu liên quan.`);
        await window.MX.refreshBootstrap();
      }
    } catch (err) {
      window.MX.toast(String(err), 'err');
    }
  }

  function serverOptionsHtml(selectedId) {
    return (window.MX.state.servers || []).map((s) =>
      `<option value="${window.MX.esc(s.id)}" ${s.id === selectedId ? 'selected' : ''}>${window.MX.esc(s.name)} (${window.MX.esc(s.host)})</option>`
    ).join('');
  }

  function profileOptionsHtml(selectedId) {
    return (window.MX.state.profiles || []).map((p) =>
      `<option value="${window.MX.esc(p.id)}" ${p.id === selectedId ? 'selected' : ''}>${window.MX.esc(p.name)}</option>`
    ).join('');
  }

  function mapOptionsHtml(selectedId) {
    return (window.MX.state.map_presets || []).map((m) =>
      `<option value="${m.id}" ${m.id === selectedId ? 'selected' : ''}>${window.MX.esc(m.name)}</option>`
    ).join('');
  }

  function proxyOptionsHtml(selectedId) {
    const privOn = window.MX.privacy.isOn();
    const base = [
      `<option value="auto" ${selectedId === 'auto' ? 'selected' : ''}>Tự động phân bổ (theo Proxy Manager)</option>`,
      `<option value="home" ${selectedId === 'home' ? 'selected' : ''}>Home (Dùng IP gốc máy)</option>`,
      `<option value="custom" ${selectedId === 'custom' ? 'selected' : ''}>🌐 Proxy riêng (nhập trực tiếp bên dưới)</option>`,
    ];
    (window.MX.state.proxies || []).forEach((p, idx) => {
      const lbl = privOn ? `Proxy #${idx + 1} (•••.•••.•••:••• · ${p.status})` : `${p.host}:${p.port} (${p.status})`;
      base.push(`<option value="${window.MX.esc(p.id)}" ${p.id === selectedId ? 'selected' : ''}>${window.MX.esc(lbl)}</option>`);
    });
    return base.join('');
  }

  function renderCustomProxyBlock(prefix, customVal) {
    const esc = window.MX.esc;
    const privOn = window.MX.privacy.isOn();
    return `
      <div class="prx-custom-box">
        <div class="prx-custom-row">
          <input type="${privOn ? 'password' : 'text'}" id="${prefix}-custom" value="${esc(customVal || '')}" placeholder="Dán proxy riêng mọi định dạng: ip:port | ip:port:user:pass | user:pass@ip:port | socks5://..." />
          <button type="button" class="btn btn-sky btn-sm" id="${prefix}-chk">⚡ Check Proxy</button>
        </div>
        <div id="${prefix}-chk-res" class="prx-check-status text-dim">
          Nhận đủ định dạng (kể cả dán ngược <code>user:pass:ip:port</code>, <code>ip:port@user:pass</code>, dấu <code>: | , ; space</code>) · Bấm <b>Check Proxy</b> sẽ tự dò HTTP/SOCKS5!
        </div>
      </div>
    `;
  }

  function bindCustomProxyBlock(prefix, selectId, getServerId, onAutoCheckCb) {
    const sel = document.getElementById(selectId);
    const inp = document.getElementById(`${prefix}-custom`);
    const btn = document.getElementById(`${prefix}-chk`);
    const resEl = document.getElementById(`${prefix}-chk-res`);
    if (!sel || !inp || !btn || !resEl) return;

    inp.oninput = () => {
      if (inp.value.trim() !== '') {
        sel.value = 'custom';
        if (onAutoCheckCb) onAutoCheckCb();
      }
    };

    sel.onchange = () => {
      if (sel.value !== 'custom' && sel.value !== 'auto' && sel.value !== 'home') {
        inp.value = '';
      } else if (sel.value === 'auto' || sel.value === 'home') {
        inp.value = '';
      }
      if (onAutoCheckCb) onAutoCheckCb();
    };

    btn.onclick = async () => {
      let raw = inp.value.trim();
      if (!raw) {
        // Nếu ô riêng trống nhưng dropdown đang chọn 1 proxy cụ thể từ Proxy Manager -> check luôn proxy đó!
        const picked = (window.MX.state.proxies || []).find((p) => p.id === sel.value);
        if (picked) {
          raw = picked.raw || (picked.username ? `${picked.type}://${picked.username}:${picked.password}@${picked.host}:${picked.port}` : `${picked.type}://${picked.host}:${picked.port}`);
        }
      }
      if (!raw) {
        resEl.className = 'prx-check-status text-gold';
        resEl.textContent = '⚠ Hãy dán chuỗi proxy vào ô trên (hoặc chọn 1 proxy cụ thể) rồi bấm Check nhé!';
        return;
      }

      btn.disabled = true;
      btn.textContent = '⏳ Đang check...';
      resEl.className = 'prx-check-status text-sky';
      resEl.textContent = 'Đang kiểm tra kết nối thật tới máy chủ NRO (tự dò HTTP / SOCKS5)...';
      try {
        const svId = typeof getServerId === 'function' ? getServerId() : '';
        const r = await window.MX.api.CheckProxyString(raw, svId);
        if (r && r.ok) {
          resEl.className = 'prx-check-status text-green';
          resEl.textContent = `✅ ${window.MX.privacy.maskText(r.message)}`;
          if (inp.value.trim() !== '' && r.normalized) {
            inp.value = r.normalized;
            sel.value = 'custom';
          }
        } else {
          resEl.className = 'prx-check-status text-red';
          resEl.textContent = `❌ ${window.MX.privacy.maskText((r && r.message) || 'Proxy DIE hoặc sai định dạng')}`;
        }
      } catch (err) {
        resEl.className = 'prx-check-status text-red';
        resEl.textContent = `❌ Lỗi check proxy: ${String(err)}`;
      } finally {
        btn.disabled = false;
        btn.textContent = '⚡ Check Proxy';
      }
    };
  }

  Object.assign(shared, {
    openContextMenu,
    executeBulkAction,
    serverOptionsHtml,
    profileOptionsHtml,
    mapOptionsHtml,
    proxyOptionsHtml,
    renderCustomProxyBlock,
    bindCustomProxyBlock,
  });
})();
