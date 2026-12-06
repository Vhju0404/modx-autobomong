// Tab 2: Quản Lý Kịch Bản Auto Nhiệm Vụ Hàng Ngày Bò Mộng (Thuần Bò Mộng — Đồng Bộ Live Qua Socket)
window.MX = window.MX || {};

window.MX.ProfilesTab = (function () {
  const LEVEL_LABELS = ['Dễ', 'Khó', 'Siêu khó'];
  const GOLD_WAY_LABELS = ['Tự sát vàng', 'Ghép Acc Nhả vàng', 'Đánh quái vàng'];

  let activeId = '';

  function numOr(v, def) {
    return typeof v === 'number' && !Number.isNaN(v) ? v : def;
  }

  function intInput(id, def) {
    const el = document.getElementById(id);
    if (!el) return def;
    const n = parseInt(el.value, 10);
    return Number.isNaN(n) ? def : n;
  }

  function summarizeProfile(p) {
    const lv = LEVEL_LABELS[numOr(p.daily_level, 0)] || 'Dễ';
    const gw = GOLD_WAY_LABELS[numOr(p.daily_gold_way, 0)] || 'Tự sát vàng';
    const tags = [lv, gw];
    if (p.daily_do_kill) tags.push('Hạ Clone');
    if (p.daily_do_thief) tags.push('Ăn trộm');
    if (p.headless_mode) tags.push('👻 Headless');
    return tags.join(' · ');
  }

  function render() {
    const root = document.getElementById('tab-profiles');
    const st = window.MX.state;
    const profiles = st.profiles || [];
    if (!activeId || !profiles.some((p) => p.id === activeId)) {
      activeId = profiles[0]?.id || '';
    }
    const cur = profiles.find((p) => p.id === activeId);
    const esc = window.MX.esc;

    root.innerHTML = `
      <div class="split-layout">
        <div class="split-left">
          <div style="display:flex;gap:6px;">
            <button class="btn btn-primary btn-sm" style="flex:1;" id="btn-prof-new">＋ Tạo Kịch Bản</button>
            <button class="btn btn-secondary btn-sm" id="btn-prof-dup" title="Nhân bản Kịch bản đang chọn">❐</button>
          </div>
          <div id="prof-list" style="display:flex;flex-direction:column;gap:6px;">
            ${profiles.map((p) => `
              <div class="profile-card ${p.id === activeId ? 'active' : ''}" data-pid="${esc(p.id)}">
                <div class="profile-card-name">${esc(p.name)}</div>
                <div class="profile-card-mode">${esc(summarizeProfile(p))}</div>
              </div>
            `).join('')}
          </div>
        </div>
        <div class="split-right" id="prof-editor">
          ${cur ? renderEditor(cur) : '<div class="card text-dim">Chọn hoặc tạo Kịch Bản Bò Mộng mới.</div>'}
        </div>
      </div>
    `;

    root.querySelectorAll('.profile-card').forEach((el) => {
      el.onclick = () => {
        activeId = el.dataset.pid;
        render();
      };
    });

    document.getElementById('btn-prof-new').onclick = async () => {
      const base = cur
        ? { ...cur, id: '', name: 'Kịch Bản Bò Mộng Mới' }
        : {
            id: '',
            name: 'Kịch Bản Bò Mộng Mới',
            description: 'Auto 20 NV Bò Mộng hàng ngày',
            farm_mode: 'sp_normal',
            daily_enabled: true,
            daily_level: 0,
            daily_do_mob: true,
            daily_do_gold: true,
            daily_do_kill: false,
            daily_do_thief: true,
            daily_on_day_done: 'stand_still',
            daily_npc_map: 47,
            daily_npc_id: 17,
            game_speed: 2.0,
            char_speed: 6,
            target_fps: 15,
            attack_skill_mode: 'punch_only',
            attack_skill_slots: [1],
          };
      try {
        const saved = await window.MX.api.SaveProfile(base);
        activeId = saved.id;
        window.MX.toast('Đã tạo Kịch bản mới!', 'ok');
        await window.MX.refreshBootstrap();
      } catch (err) { window.MX.toast(String(err), 'err'); }
    };

    document.getElementById('btn-prof-dup').onclick = async () => {
      if (!cur) return;
      try {
        const saved = await window.MX.api.SaveProfile({ ...cur, id: '', name: `${cur.name} (Copy)` });
        activeId = saved.id;
        window.MX.toast('Đã nhân bản Kịch bản!', 'ok');
        await window.MX.refreshBootstrap();
      } catch (err) { window.MX.toast(String(err), 'err'); }
    };

    if (cur) bindEditorEvents(cur);
  }

  function renderEditor(p) {
    const esc = window.MX.esc;
    return `
      <div class="card">
        <div class="card-title">
          <span>📋 Thông Tin Kịch Bản Bò Mộng</span>
          <div style="display:flex;gap:8px;">
            <button class="btn btn-danger-ghost btn-sm" id="btn-prof-del">🗑 Xóa</button>
            <button class="btn btn-primary btn-sm" id="btn-prof-save">💾 Lưu &amp; Đồng Bộ Live</button>
          </div>
        </div>
        <div class="form-grid">
          <div class="field"><label>Tên Kịch Bản</label><input type="text" id="p-name" value="${esc(p.name)}" /></div>
          <div class="field"><label>Mô tả ngắn</label><input type="text" id="p-desc" value="${esc(p.description || '')}" /></div>
        </div>
      </div>

      ${window.MX.DailyUI ? window.MX.DailyUI.renderProfileCard(p) : ''}

      <div class="card">
        <div class="card-title">⚡ Chiến Đấu, Phụ Trợ &amp; Tối Ưu VPS</div>
        <div class="form-grid" style="margin-bottom:10px;">
          <div class="field" style="grid-column:span 2;">
            <label>👊 Chiêu đánh khi Pem quái (Đồng bộ Live — không cần mở game)</label>
            <select id="p-skillmode">
              <option value="punch_only" ${(!p.attack_skill_mode || p.attack_skill_mode === 'punch_only') ? 'selected' : ''}>👊 Chỉ Đấm cơ bản (Dragon / Demon / Galick — không tốn KI)</option>
              <option value="melee_only" ${p.attack_skill_mode === 'melee_only' ? 'selected' : ''}>🥊 Đấm + Kaioken / Liên Hoàn (bỏ Chưởng)</option>
              <option value="auto_all" ${p.attack_skill_mode === 'auto_all' ? 'selected' : ''}>⚡ Tự động (Đấm + Chưởng + Liên Hoàn — tối đa tốc độ)</option>
              <option value="slots" ${p.attack_skill_mode === 'slots' ? 'selected' : ''}>🎯 Tự chọn theo Ô phím trên thanh Skill (Ô 1 – Ô 5)</option>
            </select>
          </div>
          <div class="field" id="p-skillslots-wrap" style="display:${p.attack_skill_mode === 'slots' ? 'flex' : 'none'};">
            <label>Chọn các Ô phím đánh (Ô 1 thường là Đấm)</label>
            <div style="display:flex;gap:10px;align-items:center;height:32px;flex-wrap:wrap;">
              ${[1, 2, 3, 4, 5].map((n) => {
                const slots = Array.isArray(p.attack_skill_slots) && p.attack_skill_slots.length ? p.attack_skill_slots : [1];
                return `<label class="check-row" style="margin:0;"><input type="checkbox" class="chk-skillslot" value="${n}" ${slots.includes(n) ? 'checked' : ''} /> Ô ${n}</label>`;
              }).join('')}
            </div>
          </div>
          <div class="field"><label>Tốc độ game (TimeScale)</label><input type="number" step="0.5" id="p-gspeed" value="${p.game_speed || 2}" min="1" max="5" /></div>
          <div class="field"><label>Tốc độ chạy (cspeed)</label><input type="number" id="p-cspeed" value="${p.char_speed || 6}" min="4" max="12" /></div>
          <div class="field"><label>Khóa FPS nền (8–60)</label><input type="number" id="p-fps" value="${p.target_fps || 15}" min="8" max="60" /></div>
          <div class="field"><label>Ăn nho tím thể lực &lt; (%)</label><input type="number" id="p-grape" value="${numOr(p.auto_purple_grape, 10)}" min="0" max="95" /></div>
        </div>
        <div class="check-grid" style="margin-top:8px;">
          <label class="check-row"><input type="checkbox" id="p-sell" ${p.auto_sell_trash ? 'checked' : ''} /> 💰 Full hành trang tự qua Trạm Tàu (Map 24) bán rác</label>
          <label class="check-row"><input type="checkbox" id="p-askbean" ${p.auto_ask_clan_bean ? 'checked' : ''} /> 🫘 Tự xin đậu Bang (mỗi 5 phút)</label>
          <label class="check-row"><input type="checkbox" id="p-fastatk" ${p.fast_attack_no_anim ? 'checked' : ''} /> ⚡ Đánh quái xóa anim (nhanh hơn, không chờ hiệu ứng)</label>
          <label class="check-row"><input type="checkbox" id="p-freezemob" ${p.freeze_mobs ? 'checked' : ''} /> ❄️ Đóng băng quái tại chỗ (quái không chạy lang thang)</label>
          <label class="check-row"><input type="checkbox" id="p-showmob" ${p.show_mob_graphics ? 'checked' : ''} /> 👾 Hiện hình ảnh quái (tắt để ẩn quái nhẹ VPS)</label>
          <label class="check-row"><input type="checkbox" id="p-showchar" ${p.show_char_graphics ? 'checked' : ''} /> 🧍 Hiện nhân vật &amp; phụ kiện (tắt cho nhẹ VPS)</label>
          <label class="check-row"><input type="checkbox" id="p-horizinv" ${p.horizontal_inventory ? 'checked' : ''} /> 🎒 Hành trang ngang 5 cột</label>
          <label class="check-row"><input type="checkbox" id="p-black" ${p.black_screen_vps ? 'checked' : ''} /> 🌑 Màn đen siêu nhẹ VPS (tắt vẽ toàn bộ map)</label>
          <label class="check-row"><input type="checkbox" id="p-headless" ${p.headless_mode ? 'checked' : ''} /> 👻 <b>Treo ngầm không cửa sổ (Headless VPS)</b> — 0% GPU, ~0% CPU, giảm 3× RAM</label>
        </div>
      </div>
    `;
  }

  function bindEditorEvents(cur) {
    if (window.MX.DailyUI && window.MX.DailyUI.bindProfileCardEvents) {
      window.MX.DailyUI.bindProfileCardEvents();
    }
    const skillSel = document.getElementById('p-skillmode');
    const slotWrap = document.getElementById('p-skillslots-wrap');
    if (skillSel && slotWrap) {
      skillSel.onchange = () => {
        slotWrap.style.display = skillSel.value === 'slots' ? 'flex' : 'none';
      };
    }

    document.getElementById('btn-prof-save').onclick = async () => {
      try {
        const skillSlots = Array.from(document.querySelectorAll('.chk-skillslot:checked')).map((el) => parseInt(el.value, 10));
        const payload = {
          ...cur,
          name: document.getElementById('p-name').value.trim(),
          description: document.getElementById('p-desc').value.trim(),
          farm_mode: 'sp_normal',
          // Khóa sạch toàn bộ cờ SKH để tuyệt đối không bao giờ tự mua cỏ/vé/danh hiệu/bùa/cất SKH
          auto_buy_tdlt: false,
          auto_buy_lucky: false,
          auto_buy_ticket: false,
          auto_buy_goldbar: false,
          auto_get_title: false,
          auto_buy_charm: false,
          auto_store_house: false,
          pet_wiggle: false,
          auto_up_potential: false,
          auto_sell_trash: document.getElementById('p-sell').checked,
          auto_ask_clan_bean: document.getElementById('p-askbean').checked,
          auto_purple_grape: Math.max(0, intInput('p-grape', 10)),
          game_speed: parseFloat(document.getElementById('p-gspeed').value) || 2.0,
          char_speed: intInput('p-cspeed', 6),
          target_fps: intInput('p-fps', 15),
          black_screen_vps: document.getElementById('p-black').checked,
          show_mob_graphics: document.getElementById('p-showmob').checked,
          show_char_graphics: document.getElementById('p-showchar').checked,
          horizontal_inventory: document.getElementById('p-horizinv').checked,
          fast_attack_no_anim: document.getElementById('p-fastatk').checked,
          attack_skill_mode: document.getElementById('p-skillmode').value || 'punch_only',
          attack_skill_slots: skillSlots.length > 0 ? skillSlots : [1],
          freeze_mobs: document.getElementById('p-freezemob').checked,
          headless_mode: document.getElementById('p-headless').checked,
          ...(window.MX.DailyUI ? window.MX.DailyUI.readProfilePayload(cur) : {}),
        };
        await window.MX.api.SaveProfile(payload);
        window.MX.toast(`Đã lưu & đồng bộ live Kịch bản "${payload.name}"!`, 'ok');
        await window.MX.refreshBootstrap();
      } catch (err) {
        window.MX.toast(String(err), 'err');
      }
    };

    document.getElementById('btn-prof-del').onclick = async () => {
      if (!confirm(`Xóa Kịch bản "${cur.name}"?`)) return;
      try {
        await window.MX.api.DeleteProfile(cur.id);
        activeId = '';
        window.MX.toast('Đã xóa Kịch bản.');
        await window.MX.refreshBootstrap();
      } catch (err) {
        window.MX.toast(String(err), 'err');
      }
    };
  }

  return { render };
})();
