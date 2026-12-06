// Tab 3: Bảng Điều Phối Ghép Cặp & Tiến Độ Nhiệm Vụ Bò Mộng (Live theo từng Server)
window.MX = window.MX || {};

window.MX.DailyBoardTab = (function () {
  function todayYMD() {
    const d = new Date();
    const pad = (x) => String(x).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  }

  function render() {
    const root = document.getElementById('tab-loot');
    if (!root) return;
    const sel = typeof window.getSelection === 'function' ? window.getSelection() : null;
    if (sel && !sel.isCollapsed && root.contains(sel.anchorNode)) return;

    const st = window.MX.state;
    const rows = st.rows || [];
    const logs = st.logs || [];
    const esc = window.MX.esc;
    const priv = window.MX.privacy;
    const today = todayYMD();
    const isDoneFn = (window.MX.DailyUI && window.MX.DailyUI.isAccountDoneToday)
      ? (a) => window.MX.DailyUI.isAccountDoneToday(a, today)
      : (a) => Boolean(a && (a.done || a.daily_done_date === today));

    const questRows = rows.filter((r) => Number((r.account && r.account.daily_role) || 0) === 0);
    const helperRows = rows.filter((r) => Number((r.account && r.account.daily_role) || 0) !== 0);
    const doneTodayCount = questRows.filter((r) => isDoneFn(r.account)).length;
    const helpersReady = helperRows.filter((r) => r.runtime && r.runtime.running && r.runtime.connected && r.runtime.daily_ready).length;
    const activePairs = questRows.filter((r) => r.runtime && r.runtime.running && r.runtime.daily_peer).length;
    const totalDone = (st.summary && st.summary.daily_done_total) || 0;
    const totalCancel = (st.summary && st.summary.daily_cancel_total) || 0;

    // Nhóm các acc phụ và acc làm NV theo Server
    const byServer = new Map();
    for (const r of rows) {
      const a = r.account || {};
      const svKey = r.server_name || a.server_id || 'Khác';
      if (!byServer.has(svKey)) byServer.set(svKey, { quests: [], helpers: [] });
      if (Number(a.daily_role || 0) === 0) byServer.get(svKey).quests.push(r);
      else byServer.get(svKey).helpers.push(r);
    }

    const dailyLogs = logs.filter((l) =>
      String(l.message || '').includes('🐂') ||
      String(l.message || '').includes('🏆') ||
      String(l.message || '').includes('✅') ||
      String(l.message || '').includes('Bò Mộng')
    ).slice(0, 40);

    const serverCardsHtml = byServer.size === 0
      ? `<div class="card text-dim" style="text-align:center;padding:24px;">Chưa có tài khoản nào — sang tab <b>Tài Khoản</b> để thêm acc Làm NV và Acc Phụ nhé!</div>`
      : Array.from(byServer.entries()).map(([svName, grp]) => `
        <div class="card">
          <div class="card-title">
            <span>🌍 ${esc(svName)}</span>
            <span class="small-sub">🐂 ${grp.quests.length} acc Làm NV · 🤝 ${grp.helpers.length} acc Phụ</span>
          </div>
          <div style="display:grid;grid-template-columns:1.25fr 1fr;gap:12px;">
            <div>
              <div class="small-sub" style="font-weight:700;color:#fde68a;margin-bottom:6px;">🐂 Tài Khoản Làm NV Bò Mộng (${grp.quests.length})</div>
              <table class="data-table">
                <thead><tr><th>Tài khoản</th><th>NV hiện tại</th><th>Tiến độ</th><th>Xong/Hủy</th><th>Ghép cặp</th></tr></thead>
                <tbody>
                  ${grp.quests.length === 0
                    ? `<tr><td colspan="5" class="text-dim" style="text-align:center;">Chưa có acc Làm NV</td></tr>`
                    : grp.quests.map((r) => {
                        const a = r.account || {};
                        const rt = r.runtime || {};
                        const dispU = priv.maskUser(a.username, a.id);
                        const isDone = isDoneFn(a);
                        const prog = (window.MX.DailyUI && window.MX.DailyUI.renderProgressBar(rt.daily_prog_done, rt.daily_prog_need, rt.daily_type)) || '<span class="text-dim">—</span>';
                        const questTxt = isDone
                          ? `<span class="text-green">✓ Hết NV hôm nay</span>`
                          : (rt.running ? esc(priv.maskText(rt.daily_quest || rt.status_text || 'Đang chạy')) : `<span class="text-dim">Đang nghỉ</span>`);
                        const peerTxt = rt.daily_peer ? `<span class="text-sky">🤝 ${esc(priv.maskText(rt.daily_peer))}</span>` : `<span class="text-dim">—</span>`;
                        return `
                          <tr>
                            <td><b>${esc(dispU)}</b></td>
                            <td>${questTxt}</td>
                            <td><b>${prog}</b></td>
                            <td><span class="text-green">${rt.daily_done_count || 0}</span> / <span class="text-red">${rt.daily_cancel_count || 0}</span></td>
                            <td>${peerTxt}</td>
                          </tr>
                        `;
                      }).join('')}
                </tbody>
              </table>
            </div>
            <div>
              <div class="small-sub" style="font-weight:700;color:#93c5fd;margin-bottom:6px;">🪙🥊 Acc Phụ (Nhả Vàng / Clone) (${grp.helpers.length})</div>
              <table class="data-table">
                <thead><tr><th>Tài khoản</th><th>Vai</th><th>Trạng thái</th><th>Đang phục vụ</th></tr></thead>
                <tbody>
                  ${grp.helpers.length === 0
                    ? `<tr><td colspan="4" class="text-dim" style="text-align:center;">Chưa có acc phụ ở server này</td></tr>`
                    : grp.helpers.map((r) => {
                        const a = r.account || {};
                        const rt = r.runtime || {};
                        const dispU = priv.maskUser(a.username, a.id);
                        const roleBadge = window.MX.DailyUI ? window.MX.DailyUI.roleBadge(Number(a.daily_role || 0)) : '';
                        const stHtml = !rt.running
                          ? `<span class="text-dim">● Nghỉ</span>`
                          : (rt.daily_ready
                              ? `<span class="text-green">● Sẵn (${esc(rt.map_name || ('Map ' + rt.map_id))} K${rt.zone_id})</span>`
                              : `<span class="text-gold">● ${esc(priv.maskText(rt.status_text || 'Đang tới...'))}</span>`);
                        const cliHtml = rt.daily_clients
                          ? `<span class="text-sky">🤝 ${esc(priv.maskText(rt.daily_clients))}</span>`
                          : (a.daily_serve_list && !a.daily_serve_all
                              ? `<span class="text-dim">Riêng: ${esc(priv.maskText(a.daily_serve_list))}</span>`
                              : `<span class="text-dim">Mọi acc cùng SV</span>`);
                        return `
                          <tr>
                            <td><b>${esc(dispU)}</b></td>
                            <td>${roleBadge}</td>
                            <td>${stHtml}</td>
                            <td>${cliHtml}</td>
                          </tr>
                        `;
                      }).join('')}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      `).join('');

    const nextHtml = `
      <div class="kpi-strip" style="margin-bottom:12px;">
        <div class="kpi-card">
          <div class="kpi-label">Acc Xong Hôm Nay</div>
          <div class="kpi-val text-green">${doneTodayCount} / ${questRows.length}</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">Tổng NV Xong / Hủy</div>
          <div class="kpi-val text-gold">${totalDone} / ${totalCancel}</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">Acc Phụ Sẵn Sàng</div>
          <div class="kpi-val text-sky">${helpersReady} / ${helperRows.length}</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">Cặp Đang Ghép Live</div>
          <div class="kpi-val text-emerald">${activePairs}</div>
        </div>
      </div>

      ${serverCardsHtml}

      <div class="card">
        <div class="card-title">
          <span>📜 Nhật Ký Nhiệm Vụ Bò Mộng Gần Nhất (${dailyLogs.length})</span>
        </div>
        <div id="daily-log-scroll" style="max-height:220px;overflow:auto;background:#0b101b;border:1px solid var(--border);border-radius:8px;padding:8px 10px;">
          ${dailyLogs.length === 0
            ? `<div class="text-dim">Chưa có sự kiện Bò Mộng nào trong phiên này.</div>`
            : dailyLogs.map((l) => {
                const accDisp = (!priv.isOn() || l.account === 'SYSTEM') ? l.account : priv.accAlias(l.account, l.account);
                const msgDisp = priv.isOn() ? priv.maskText(l.message) : l.message;
                return `<div class="log-line log-${esc(l.level)}"><span class="text-dim">[${esc(l.time)}]</span> <span>[${esc(accDisp)}]</span> <span>${esc(msgDisp)}</span></div>`;
              }).join('')}
        </div>
      </div>
    `;

    if (root._lastHtml === nextHtml) return;
    const prevLogScroll = document.getElementById('daily-log-scroll')?.scrollTop || 0;
    root.innerHTML = nextHtml;
    root._lastHtml = nextHtml;
    const logScrollEl = document.getElementById('daily-log-scroll');
    if (logScrollEl) logScrollEl.scrollTop = prevLogScroll;
  }

  return { render };
})();
