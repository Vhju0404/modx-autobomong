// Tab 1 (Modals): Thêm hàng loạt, Sửa acc, Gán hàng loạt, Soi X-Quang Bò Mộng & Xuất acc
window.MX = window.MX || {};

(function () {
  const shared = (window.MX._acc = window.MX._acc || {});

  function openBulkAddModal() {
    const st = window.MX.state;
    const defSv = st.servers[0]?.id || 'sv1';
    const defProf = st.profiles[0]?.id || 'prof_bm_full';
    const privOn = window.MX.privacy.isOn();
    const body = `
      <div class="field">
        <label>Dán danh sách tài khoản (mỗi dòng 1 acc — hỗ trợ <code>user|pass</code>, <code>user|pass|proxy</code> hoặc <code>user|pass|sv</code>)</label>
        <textarea id="m-add-raw" class="${privOn ? 'privacy-mask-text' : ''}" rows="6" placeholder="taikhoan01|matkhau01&#10;taikhoan02|matkhau02|103.1.2.3:8080:u:p&#10;taikhoan03|matkhau03|7"></textarea>
      </div>
      <div class="form-grid">
        <div class="field"><label>Nhóm / Tag mặc định</label><input type="text" id="m-add-tag" placeholder="Vd: Dan-SV7" /></div>
        <div class="field"><label>Server mặc định</label><select id="m-add-sv">${shared.serverOptionsHtml(defSv)}</select></div>
        <div class="field" style="grid-column:span 2;"><label>Kịch Bản Bò Mộng</label><select id="m-add-prof">${shared.profileOptionsHtml(defProf)}</select></div>
        ${window.MX.DailyUI ? window.MX.DailyUI.renderRoleFields('m-add', null, false) : ''}
        <div class="field" style="grid-column:span 2;">
          <label>Proxy (chọn sẵn hoặc dán proxy riêng cho acc ở ngay bên dưới)</label>
          <select id="m-add-prx">${shared.proxyOptionsHtml('auto')}</select>
          ${shared.renderCustomProxyBlock('m-add-prx', '')}
        </div>
      </div>
    `;
    window.MX.modal.open('＋ Thêm Tài Khoản Hàng Loạt', body, [
      { label: 'Hủy', cls: 'btn-secondary', onClick: () => window.MX.modal.close() },
      {
        label: 'Thêm Vào Bảng',
        cls: 'btn-primary',
        onClick: async () => {
          try {
            const customPrx = document.getElementById('m-add-prx-custom').value.trim();
            const res = await window.MX.api.AddAccountsBulk({
              raw_text: document.getElementById('m-add-raw').value,
              tag: document.getElementById('m-add-tag').value,
              server_id: document.getElementById('m-add-sv').value,
              profile_id: document.getElementById('m-add-prof').value,
              map_id: -1,
              zone_mode: 'profile',
              zone_id: 0,
              proxy_id: customPrx ? 'custom' : document.getElementById('m-add-prx').value,
              custom_proxy: customPrx,
              ...(window.MX.DailyUI ? window.MX.DailyUI.readRoleFields('m-add') : {}),
            });
            window.MX.modal.close();
            if (res.added > 0) {
              shared.ui.filter = 'all';
              shared.ui.search = '';
              shared.ui.tagFilter = '';
              shared.ui.serverFilter = '';
              shared.ui.profileFilter = '';
              const sEl = document.getElementById('acc-search');
              if (sEl) sEl.value = '';
              document.querySelectorAll('#acc-chips .chip').forEach((c) => c.classList.toggle('active', c.dataset.f === 'all'));
            }
            window.MX.toast(`Đã thêm ${res.added} acc (bỏ qua ${res.skipped} dòng trùng/lỗi).`, 'ok');
            await window.MX.refreshBootstrap();
          } catch (err) {
            window.MX.toast(String(err), 'err');
          }
        }
      }
    ]);
    shared.bindCustomProxyBlock('m-add-prx', 'm-add-prx', () => document.getElementById('m-add-sv')?.value || '');
  }

  function openEditAccountModal(id) {
    const row = (window.MX.state.rows || []).find((r) => r.account.id === id);
    if (!row) return;
    const a = row.account;
    const esc = window.MX.esc;
    const priv = window.MX.privacy;
    const privOn = priv.isOn();
    const initPrxId = a.custom_proxy ? 'custom' : (a.proxy_id || 'auto');
    const body = `
      <div class="form-grid">
        <div class="field"><label>Tên đăng nhập</label><input type="${privOn ? 'password' : 'text'}" id="e-user" value="${esc(a.username)}" /></div>
        <div class="field"><label>Mật khẩu mới (để trống = giữ nguyên)</label><input type="password" id="e-pass" placeholder="••••••••" /></div>
        <div class="field"><label>Nhóm / Tag</label><input type="${privOn ? 'password' : 'text'}" id="e-tag" value="${esc(a.tag || '')}" /></div>
        <div class="field"><label>Server</label><select id="e-sv">${shared.serverOptionsHtml(a.server_id)}</select></div>
        <div class="field" style="grid-column:span 2;"><label>Kịch Bản Bò Mộng</label><select id="e-prof">${shared.profileOptionsHtml(a.profile_id)}</select></div>
        ${window.MX.DailyUI ? window.MX.DailyUI.renderRoleFields('e', a, false) : ''}
        <div class="field" style="grid-column:span 2;">
          <label>Proxy (chọn sẵn hoặc nhập proxy riêng cho acc này bên dưới)</label>
          <select id="e-prx">${shared.proxyOptionsHtml(initPrxId)}</select>
          ${shared.renderCustomProxyBlock('e-prx', a.custom_proxy || '')}
        </div>
        <div class="field" style="grid-column:span 2;"><label>Ghi chú</label><input type="${privOn ? 'password' : 'text'}" id="e-note" value="${esc(a.note || '')}" /></div>
      </div>
    `;
    window.MX.modal.open(`✎ Sửa Tài Khoản: ${priv.maskUser(a.username, a.id)}`, body, [
      { label: 'Hủy', cls: 'btn-secondary', onClick: () => window.MX.modal.close() },
      {
        label: 'Lưu Thay Đổi',
        cls: 'btn-primary',
        onClick: async () => {
          try {
            const customPrx = document.getElementById('e-prx-custom').value.trim();
            await window.MX.api.UpdateAccount({
              ...a,
              username: document.getElementById('e-user').value.trim(),
              password: document.getElementById('e-pass').value,
              tag: document.getElementById('e-tag').value.trim(),
              server_id: document.getElementById('e-sv').value,
              profile_id: document.getElementById('e-prof').value,
              proxy_id: customPrx ? 'custom' : document.getElementById('e-prx').value,
              custom_proxy: customPrx,
              ...(window.MX.DailyUI ? window.MX.DailyUI.readRoleFields('e') : {}),
              note: document.getElementById('e-note').value.trim(),
            });
            window.MX.modal.close();
            window.MX.toast('Đã lưu tài khoản (đồng bộ live!).', 'ok');
            await window.MX.refreshBootstrap();
          } catch (err) {
            window.MX.toast(String(err), 'err');
          }
        }
      }
    ]);
    shared.bindCustomProxyBlock('e-prx', 'e-prx', () => document.getElementById('e-sv')?.value || '');
  }

  function openBulkAssignModal(ids) {
    const body = `
      <div class="text-dim">Tick vào trường nào bạn muốn ghi đè cho <b>${ids.length} tài khoản</b> đã chọn:</div>
      <div class="form-grid">
        <div class="field">
          <label class="check-row"><input type="checkbox" id="ba-chk-tag" /> Đổi Nhóm / Tag</label>
          <input type="text" id="ba-tag" placeholder="Vd: Dan-SV7" />
        </div>
        <div class="field">
          <label class="check-row"><input type="checkbox" id="ba-chk-sv" /> Đổi Server</label>
          <select id="ba-sv">${shared.serverOptionsHtml('')}</select>
        </div>
        <div class="field" style="grid-column:span 2;">
          <label class="check-row"><input type="checkbox" id="ba-chk-prof" /> Đổi Kịch Bản Bò Mộng (áp dụng live!)</label>
          <select id="ba-prof">${shared.profileOptionsHtml('')}</select>
        </div>
        ${window.MX.DailyUI ? window.MX.DailyUI.renderRoleFields('ba', null, true) : ''}
        <div class="field" style="grid-column:span 2;">
          <label class="check-row"><input type="checkbox" id="ba-chk-prx" /> Đổi Proxy</label>
          <select id="ba-prx">${shared.proxyOptionsHtml('auto')}</select>
          ${shared.renderCustomProxyBlock('ba-prx', '')}
        </div>
      </div>
    `;
    window.MX.modal.open(`🏷️ Gán Cấu Hình Hàng Loạt (${ids.length} acc)`, body, [
      { label: 'Hủy', cls: 'btn-secondary', onClick: () => window.MX.modal.close() },
      {
        label: 'Áp Dụng Ngay',
        cls: 'btn-primary',
        onClick: async () => {
          try {
            const customPrx = document.getElementById('ba-prx-custom').value.trim();
            await window.MX.api.BulkAssignAccounts({
              ids,
              set_tag: document.getElementById('ba-chk-tag').checked,
              tag: document.getElementById('ba-tag').value,
              set_server: document.getElementById('ba-chk-sv').checked,
              server_id: document.getElementById('ba-sv').value,
              set_profile: document.getElementById('ba-chk-prof').checked,
              profile_id: document.getElementById('ba-prof').value,
              set_proxy: document.getElementById('ba-chk-prx').checked,
              proxy_id: customPrx ? 'custom' : document.getElementById('ba-prx').value,
              custom_proxy: customPrx,
              set_daily_role: Boolean(document.getElementById('ba-chk-drole')?.checked),
              ...(window.MX.DailyUI ? window.MX.DailyUI.readRoleFields('ba') : {}),
            });
            window.MX.modal.close();
            window.MX.toast(`Đã cập nhật ${ids.length} tài khoản!`, 'ok');
            await window.MX.refreshBootstrap();
          } catch (err) {
            window.MX.toast(String(err), 'err');
          }
        }
      }
    ]);
    shared.bindCustomProxyBlock('ba-prx', 'ba-prx', () => document.getElementById('ba-sv')?.value || '', () => {
      const chk = document.getElementById('ba-chk-prx');
      if (chk) chk.checked = true;
    });
    const tagEl = document.getElementById('ba-tag');
    const tagChk = document.getElementById('ba-chk-tag');
    if (tagEl && tagChk) tagEl.oninput = () => { tagChk.checked = true; };
    const svEl = document.getElementById('ba-sv');
    const svChk = document.getElementById('ba-chk-sv');
    if (svEl && svChk) svEl.onchange = () => { svChk.checked = true; };
    const profEl = document.getElementById('ba-prof');
    const profChk = document.getElementById('ba-chk-prof');
    if (profEl && profChk) profEl.onchange = () => { profChk.checked = true; };
    const dRoleEl = document.getElementById('ba-drole');
    const dServeEl = document.getElementById('ba-dserve');
    const dChk = document.getElementById('ba-chk-drole');
    if (dRoleEl && dChk) dRoleEl.onchange = () => { dChk.checked = true; };
    if (dServeEl && dChk) dServeEl.oninput = () => { dChk.checked = true; };
  }

  function buildXRayInnerHtml(row) {
    const a = row.account || {};
    const rt = row.runtime || {};
    const esc = window.MX.esc;
    const priv = window.MX.privacy;
    const dispChar = priv.maskChar(rt.char_name, 'Chưa vào game');
    const modeLabel = rt.running ? (rt.headless ? '👻 Treo ngầm Headless (0 cửa sổ)' : '👁 Có cửa sổ') : '● Đang nghỉ';
    const events = Array.isArray(rt.recent_events) ? rt.recent_events : [];
    const logsHtml = events.length === 0
      ? `<div class="text-dim" style="padding:10px;">Chưa có lịch sử hoạt động trong phiên này.</div>`
      : events.map((line) => `<div style="padding:3px 0;border-bottom:1px solid rgba(255,255,255,0.06);font-family:Consolas,monospace;font-size:11.5px;">${esc(priv.maskText(line))}</div>`).join('');

    return `
      ${window.MX.DailyUI ? window.MX.DailyUI.renderXRayExtra(a, rt) : ''}
      <div class="form-grid" style="margin-bottom:10px;">
        <div class="card" style="padding:10px;margin:0;">
          <div style="font-weight:700;color:#fde68a;margin-bottom:6px;">📡 Trạng Thái Tiến Trình &amp; Vị Trí</div>
          <div class="small-sub"><b>Chế độ:</b> ${modeLabel} ${rt.pid ? `· PID ${rt.pid}` : ''} ${rt.ram_mb ? `· ${rt.ram_mb} MB` : ''}</div>
          <div class="small-sub"><b>Nhân vật:</b> ${esc(dispChar)} (${esc(rt.planet || '—')}) · <b>Server:</b> ${esc(row.server_name || a.server_id)}</div>
          <div class="small-sub"><b>Bản đồ:</b> ${esc(rt.map_name || '—')} (K${rt.zone_id} · ${rt.zone_players}/${rt.zone_max || 15})</div>
          <div class="small-sub"><b>Tọa độ:</b> (${rt.cx || 0}, ${rt.cy || 0}) · <b>Proxy:</b> ${esc(priv.maskProxyLabel(row.proxy_label))}</div>
          <div class="small-sub"><b>Trạng thái:</b> ${shared.fsmBadge(rt, a)} — ${esc(priv.maskText(rt.status_text || '—'))}</div>
        </div>
        <div class="card" style="padding:10px;margin:0;">
          <div style="font-weight:700;color:#93c5fd;margin-bottom:6px;">⚔️ Chiến Đấu &amp; Tài Nguyên</div>
          <div class="small-sub"><b>Tốc độ đánh:</b> <b class="text-green">${rt.hits_per_min || 0} nhịp TN/phút</b> (tổng phiên: ${rt.total_hits || 0})</div>
          <div class="small-sub"><b>Mục tiêu:</b> ${esc(priv.maskText(rt.target_mob || '—'))}</div>
          <div class="small-sub"><b>Chiêu đang dùng:</b> <span class="text-sky">${esc(rt.active_skill || '—')}</span></div>
          <div class="small-sub"><b>Vàng:</b> <b class="text-gold">${Number(rt.gold || 0).toLocaleString('vi-VN')}</b> · <b>Ngọc:</b> 💎${rt.gem || 0}/${rt.gem_lock || 0}</div>
          <div class="small-sub"><b>TĐLT:</b> ${rt.has_tdlt_active ? 'Đang bật' : 'Tắt'} (${rt.tdlt_minutes || 0}p) · <b>Túi:</b> ${rt.bag_used || 0}/${rt.bag_max || 0}</div>
        </div>
      </div>
      <div style="font-weight:700;color:#cbd5e1;margin-bottom:6px;">📜 25 Bước Hoạt Động Gần Nhất Của Riêng Acc Này (Live)</div>
      <div id="xray-log-scroll" style="max-height:240px;overflow:auto;background:#0b101b;border:1px solid var(--border);border-radius:8px;padding:8px 10px;">
        ${logsHtml}
      </div>
    `;
  }

  function refreshOpenXRayIfNeeded() {
    if (!shared.ui.xrayId) return;
    const backdrop = document.getElementById('modal-backdrop');
    const rootEl = document.getElementById('xray-live-root');
    if (!backdrop || backdrop.classList.contains('hidden') || !rootEl) {
      shared.ui.xrayId = '';
      return;
    }
    const sel = typeof window.getSelection === 'function' ? window.getSelection() : null;
    if (sel && !sel.isCollapsed && rootEl.contains(sel.anchorNode)) return;
    const row = (window.MX.state.rows || []).find((r) => r.account && r.account.id === shared.ui.xrayId);
    if (!row) {
      shared.ui.xrayId = '';
      return;
    }
    const nextHtml = buildXRayInnerHtml(row);
    if (rootEl._lastHtml === nextHtml) return;
    const prevScroll = document.getElementById('xray-log-scroll')?.scrollTop || 0;
    rootEl.innerHTML = nextHtml;
    rootEl._lastHtml = nextHtml;
    const nextScrollEl = document.getElementById('xray-log-scroll');
    if (nextScrollEl) nextScrollEl.scrollTop = prevScroll;
  }

  function openAccountXRayModal(id) {
    const row = (window.MX.state.rows || []).find((r) => r.account && r.account.id === id);
    if (!row) return;
    shared.ui.xrayId = id;
    const a = row.account;
    const rt = row.runtime || {};
    const dispUser = window.MX.privacy.maskUser(a.username, a.id);
    const body = `<div id="xray-live-root">${buildXRayInnerHtml(row)}</div>`;

    const footBtns = [];
    if (rt.running && rt.headless) {
      footBtns.push({
        label: '👁 Mở có hình cầm tay',
        cls: 'btn-sky',
        onClick: async () => {
          shared.ui.xrayId = '';
          window.MX.modal.close();
          try {
            await window.MX.api.StartVisible([id]);
            window.MX.toast('👁 Đang mở lại tab ở chế độ có hình...', 'ok');
          } catch (err) {
            window.MX.toast(String(err), 'err');
          }
        }
      });
    } else if (rt.running && !rt.headless) {
      footBtns.push({
        label: '👻 Chuyển Treo ngầm',
        cls: 'btn-secondary',
        onClick: async () => {
          shared.ui.xrayId = '';
          window.MX.modal.close();
          try {
            await window.MX.api.StartHeadless([id]);
            window.MX.toast('👻 Đang chuyển sang Treo ngầm Headless...', 'ok');
          } catch (err) {
            window.MX.toast(String(err), 'err');
          }
        }
      });
    }
    footBtns.push({
      label: 'Đóng',
      cls: 'btn-primary',
      onClick: () => {
        shared.ui.xrayId = '';
        window.MX.modal.close();
      }
    });
    window.MX.modal.open(`🩻 Soi X-Quang Live — ${dispUser}`, body, footBtns);
  }

  function openExportModal() {
    const ids = Array.from(shared.ui.selected);
    const privOn = window.MX.privacy.isOn();
    const body = privOn
      ? `<div class="card text-gold">🙈 Đang bật chế độ <b>Che TK</b> — tạm khóa xuất danh sách để tránh lộ tài khoản / mật khẩu khi quay demo hoặc chụp màn hình.</div>`
      : `
      <div class="check-grid">
        <label class="check-row"><input type="checkbox" id="ex-only-done" /> Chỉ xuất acc đã xong NV hôm nay</label>
        <label class="check-row"><input type="checkbox" id="ex-pass" /> Kèm mật khẩu</label>
      </div>
      <textarea id="ex-out" rows="9" readonly placeholder="Bấm Tạo Danh Sách để xuất (user|pass|SV|VaiTro|Xong|Huy|Done)..."></textarea>
    `;
    if (privOn) {
      window.MX.modal.open('⤓ Xuất Danh Sách Tài Khoản (Đang Che TK)', body, [
        { label: 'Đóng', cls: 'btn-primary', onClick: () => window.MX.modal.close() }
      ]);
      return;
    }
    window.MX.modal.open(`⤓ Xuất Danh Sách Tài Khoản (${ids.length > 0 ? ids.length + ' đã chọn' : 'Tất cả'})`, body, [
      {
        label: 'Tạo Danh Sách',
        cls: 'btn-secondary',
        onClick: async () => {
          try {
            const txt = await window.MX.api.ExportAccountsText(
              ids,
              document.getElementById('ex-only-done').checked,
              document.getElementById('ex-pass').checked
            );
            document.getElementById('ex-out').value = txt || '(Không có tài khoản nào thỏa điều kiện)';
          } catch (err) {
            window.MX.toast(String(err), 'err');
          }
        }
      },
      {
        label: 'Copy Clipboard',
        cls: 'btn-primary',
        onClick: async () => {
          const outEl = document.getElementById('ex-out');
          const val = outEl ? outEl.value : '';
          if (!val) {
            window.MX.toast('Hãy bấm Tạo Danh Sách trước khi Copy!', 'err');
            return;
          }
          let copied = false;
          if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
            try {
              await navigator.clipboard.writeText(val);
              copied = true;
            } catch (_) {}
          }
          if (!copied && outEl) {
            outEl.focus();
            outEl.select();
            try { copied = document.execCommand('copy'); } catch (_) {}
          }
          window.MX.toast('Đã copy danh sách ra Clipboard!', 'ok');
        }
      }
    ]);
  }

  Object.assign(shared, {
    openBulkAddModal,
    openEditAccountModal,
    openBulkAssignModal,
    buildXRayInnerHtml,
    refreshOpenXRayIfNeeded,
    openAccountXRayModal,
    openExportModal,
  });
})();
