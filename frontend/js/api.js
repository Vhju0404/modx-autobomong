// Bridge gọi Go backend (ưu tiên HTTP Local API chạy chuẩn Win 2012 R2 -> Win 11, giữ tương thích Wails nếu có)
window.MX = window.MX || {};

window.MX.api = new Proxy({}, {
  get(_, method) {
    return async (...args) => {
      const wailsFn = window.go && window.go.main && window.go.main.App && window.go.main.App[method];
      if (typeof wailsFn === 'function') {
        return await wailsFn(...args);
      }
      const res = await fetch(`/api/${encodeURIComponent(String(method))}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ args }),
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok || data.error) {
        throw new Error(data.error || `Lỗi API ${String(method)} (${res.status})`);
      }
      return data.result;
    };
  }
});

window.MX.privacy = {
  _cacheKey: '',
  _cache: null,
  isOn() {
    const st = window.MX.state || {};
    if (st.summary && typeof st.summary.privacy_mode === 'boolean') return st.summary.privacy_mode;
    return Boolean(st.settings && st.settings.privacy_mode);
  },
  _ensureCache() {
    const st = window.MX.state || {};
    const rows = st.rows || [];
    const proxies = st.proxies || [];
    const cfg = st.settings || {};
    const firstId = rows[0]?.account?.id || '';
    const lastId = rows[rows.length - 1]?.account?.id || '';
    const key = `${st.state_seq || 0}|${rows.length}|${firstId}|${lastId}|${proxies.length}|${cfg.telegram_bot_token || ''}|${cfg.telegram_chat_id || ''}|${cfg.captcha_api_key || ''}`;
    if (this._cache && this._cacheKey === key && this._cache.rowsRef === rows && this._cache.proxiesRef === proxies) {
      return this._cache;
    }

    const idToAlias = new Map();
    const userToAlias = new Map();
    const pairMap = new Map();
    const addPair = (needle, repl) => {
      if (!needle) return;
      const s = String(needle);
      if (s.length < 2) return;
      const low = s.toLowerCase();
      if (!pairMap.has(low)) {
        pairMap.set(low, { needle: s, low, repl });
      }
    };

    rows.forEach((r, i) => {
      const alias = `Acc #${i + 1}`;
      const a = r && r.account;
      const rt = r && r.runtime;
      if (a) {
        if (a.id) idToAlias.set(a.id, alias);
        if (a.username) {
          userToAlias.set(String(a.username).toLowerCase(), alias);
          addPair(a.username, alias);
        }
        if (a.tag) addPair(a.tag, 'Nhóm •••');
        if (a.note) addPair(a.note, '••••••');
        if (a.custom_proxy) addPair(a.custom_proxy, '•••.•••.•••:•••');
      }
      if (rt) {
        if (rt.char_name) addPair(rt.char_name, 'Nhân vật •••');
        if (rt.active_proxy && rt.active_proxy !== 'Home') addPair(rt.active_proxy, '•••.•••.•••:•••');
      }
      if (r && r.proxy_label && !r.proxy_label.startsWith('Home') && r.proxy_label !== 'Tự động') {
        addPair(r.proxy_label, '•••.•••.•••:•••');
      }
    });

    proxies.forEach((p) => {
      if (!p) return;
      if (p.raw) addPair(p.raw, '•••.•••.•••:•••');
      if (p.host) {
        addPair(`${p.host}:${p.port}`, '•••.•••.•••:•••');
        addPair(p.host, '•••.•••.•••');
      }
      if (p.username) addPair(p.username, '••••••');
      if (p.password) addPair(p.password, '••••••');
    });
    if (cfg.telegram_bot_token) addPair(cfg.telegram_bot_token, '••••••');
    if (cfg.telegram_chat_id) addPair(cfg.telegram_chat_id, '••••••');
    if (cfg.captcha_api_key) addPair(cfg.captcha_api_key, '••••••');

    const rules = Array.from(pairMap.values())
      .sort((a, b) => b.needle.length - a.needle.length)
      .map((item) => ({
        low: item.low,
        re: new RegExp(item.needle.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi'),
        repl: item.repl,
      }));

    this._cacheKey = key;
    this._cache = { rowsRef: rows, proxiesRef: proxies, idToAlias, userToAlias, rules };
    return this._cache;
  },
  accAlias(username, accountId) {
    const c = this._ensureCache();
    if (accountId && c.idToAlias.has(accountId)) {
      return c.idToAlias.get(accountId);
    }
    if (username) {
      const low = String(username).toLowerCase();
      if (c.userToAlias.has(low)) return c.userToAlias.get(low);
      if (c.idToAlias.has(username)) return c.idToAlias.get(username);
    }
    return 'Acc #•••';
  },
  maskUser(username, accountId) {
    if (!this.isOn()) return String(username || '');
    return this.accAlias(username, accountId);
  },
  maskChar(charName, fallback) {
    if (!this.isOn()) return String(charName || fallback || '');
    if (charName) return 'Nhân vật •••';
    return (!fallback || fallback === 'Chưa vào game') ? 'Chưa vào game' : '••••••';
  },
  maskTag(tag) {
    if (!tag) return '';
    return this.isOn() ? 'Nhóm •••' : String(tag);
  },
  maskProxyLabel(label) {
    if (!this.isOn()) return String(label || '');
    return '•••.•••.•••:•••';
  },
  maskProxyUser(user) {
    if (!user) return '—';
    return this.isOn() ? '••••••' : String(user);
  },
  maskText(text) {
    let out = String(text ?? '');
    if (!this.isOn() || !out) return out;
    const c = this._ensureCache();
    const lowOut = out.toLowerCase();

    for (let i = 0; i < c.rules.length; i++) {
      const r = c.rules[i];
      if (lowOut.includes(r.low)) {
        out = out.replace(r.re, r.repl);
      }
    }

    out = out
      .replace(/\b(?:https?|socks5h?|socks4a?|socks):\/\/\S+/gi, '•••.•••.•••:•••')
      .replace(/[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/g, 'Acc #•••')
      .replace(/\b\d{1,3}(?:\.\d{1,3}){3}(?::\d{1,5})?\b/g, '•••.•••.•••:•••')
      .replace(/Proxy:\s*[^)\s,]+(?:\s*\([^)]*\))?/gi, 'Proxy: •••.•••.•••:•••')
      .replace(/[A-Za-z]:\\Users\\[^\\\s]+/gi, 'C:\\Users\\•••');
    return out;
  }
};

window.MX.toast = function (msg, kind = 'info') {
  const stack = document.getElementById('toast-stack');
  if (!stack) return;
  const el = document.createElement('div');
  el.className = `toast ${kind}`;
  el.textContent = window.MX.privacy ? window.MX.privacy.maskText(msg) : msg;
  stack.appendChild(el);
  setTimeout(() => el.remove(), 3400);
};

window.MX.esc = function (s) {
  return String(s ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
};

window.MX.modal = {
  open(title, bodyHtml, footerButtons = []) {
    document.getElementById('modal-title').textContent = title;
    document.getElementById('modal-body').innerHTML = bodyHtml;
    const foot = document.getElementById('modal-foot');
    foot.innerHTML = '';
    footerButtons.forEach((b) => {
      const btn = document.createElement('button');
      btn.className = `btn ${b.cls || 'btn-secondary'}`;
      btn.textContent = b.label;
      btn.onclick = async (e) => {
        if (btn.disabled || typeof b.onClick !== 'function') return;
        btn.disabled = true;
        try {
          await b.onClick(e);
        } finally {
          if (document.body.contains(btn)) btn.disabled = false;
        }
      };
      foot.appendChild(btn);
    });
    document.getElementById('modal-backdrop').classList.remove('hidden');
  },
  close() {
    if (window.MX._acc && window.MX._acc.ui) {
      window.MX._acc.ui.xrayId = '';
    }
    document.getElementById('modal-backdrop').classList.add('hidden');
  }
};

document.addEventListener('DOMContentLoaded', () => {
  document.getElementById('modal-close').onclick = () => window.MX.modal.close();
  document.getElementById('modal-backdrop').addEventListener('click', (e) => {
    if (e.target.id === 'modal-backdrop') window.MX.modal.close();
  });
  document.addEventListener('click', () => {
    const cm = document.getElementById('ctx-menu');
    if (cm) cm.classList.add('hidden');
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      const cm = document.getElementById('ctx-menu');
      if (cm && !cm.classList.contains('hidden')) {
        cm.classList.add('hidden');
        return;
      }
      const mb = document.getElementById('modal-backdrop');
      if (mb && !mb.classList.contains('hidden')) {
        window.MX.modal.close();
      }
    }
  });
});
