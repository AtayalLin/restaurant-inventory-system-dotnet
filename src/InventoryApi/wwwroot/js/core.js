// ==========================================================================
// 共用：API 呼叫、目前使用者、格式化、畫面小工具、依業態與規模的客製化設定
// 這個前端不含任何業務規則：能不能做，一律依登入時後端回傳的權限清單（permissions）；
// 真正的檢查仍在每支 API（隱藏按鈕只是讓畫面好用）
// ==========================================================================

const TOKEN_KEY = 'inventory.token';

export const state = {
  me: null,          // { username, role, storeId, permissions }
  settings: null,    // GET /api/settings
  period: null,      // 目前的報表期間 { name, start, end }
  stores: [],        // 老闆看得到的門市 [{ storeId, storeName }]
};

/** 呼叫 API：自動帶 Token；401 時回到登入畫面。回傳 { ok, status, data } */
export async function api(method, path, body, extraHeaders = {}) {
  const headers = { 'Content-Type': 'application/json', ...extraHeaders };
  const token = readToken();
  if (token) headers.Authorization = `Bearer ${token}`;
  let response;
  try {
    response = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  } catch {
    return { ok: false, status: 0, data: { title: '連線失敗，請確認網路或伺服器是否啟動' } };
  }
  const text = await response.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = { title: text }; }
  if (response.status === 401 && path !== '/api/auth/login') {
    clearToken();
    window.dispatchEvent(new Event('auth:expired'));
  }
  return { ok: response.ok, status: response.status, data };
}

/** 失敗時的訊息：ProblemDetails 的 title，或第一個欄位驗證錯誤 */
export function errorText(result) {
  const data = result.data || {};
  if (data.errors) {
    const first = Object.values(data.errors).flat()[0];
    if (first) return first;
  }
  return data.title || `操作失敗（${result.status}）`;
}

export function readToken() { try { return sessionStorage.getItem(TOKEN_KEY); } catch { return null; } }
export function saveToken(token) { try { sessionStorage.setItem(TOKEN_KEY, token); } catch { /* 隱私模式：只存在記憶體 */ } }
export function clearToken() { try { sessionStorage.removeItem(TOKEN_KEY); } catch { /* 忽略 */ } }

export const can = permission => !!state.me?.permissions.includes(permission);
export const isOwner = () => state.me?.role === 'Owner';

// ---------- 格式化 ----------
const money = new Intl.NumberFormat('zh-TW', { maximumFractionDigits: 0 });
const qty = new Intl.NumberFormat('zh-TW', { maximumFractionDigits: 2 });
export const fmtMoney = v => v == null ? '—' : `${v < 0 ? '-' : ''}$${money.format(Math.abs(v))}`;
export const fmtQty = v => v == null ? '—' : qty.format(v);
export const fmtPct = v => v == null ? '—' : `${Number(v).toFixed(1)}%`;
export const fmtDate = s => s ? s.slice(0, 10) : '—';
export const fmtTime = s => s ? new Date(s).toLocaleString('zh-TW', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—';

/** 台灣日期（YYYY-MM-DD） */
export function taipeiDate(offsetDays = 0) {
  const d = new Date(Date.now() + 8 * 3600 * 1000 + offsetDays * 86400 * 1000);
  return d.toISOString().slice(0, 10);
}

/** HTML 跳脫：後端回傳的文字（食材名稱等）放進畫面前一律跳脫，避免 XSS */
export function esc(value) {
  return String(value ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

export function toast(message, isError = false) {
  const box = document.getElementById('toast');
  box.textContent = message;
  box.classList.toggle('error', isError);
  box.classList.add('show');
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => box.classList.remove('show'), 3200);
}

/** 執行一個會改資料的操作：按鈕在送出期間停用，成功或失敗都顯示通知 */
export async function run(button, action, successMessage) {
  if (button) button.disabled = true;
  try {
    const result = await action();
    if (result.ok) { if (successMessage) toast(typeof successMessage === 'function' ? successMessage(result.data) : successMessage); }
    else toast(errorText(result), true);
    return result;
  } finally {
    if (button) button.disabled = false;
  }
}

/** 產生 UUID（損耗的請求編號）：crypto.randomUUID 只能在 HTTPS 使用，用 getRandomValues 自己組 */
export function uuid() {
  const b = crypto.getRandomValues(new Uint8Array(16));
  b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80;
  const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

// ---------- 圖表（純 SVG / CSS，不依賴外部套件） ----------
export function barList(rows, { label, value, format = fmtMoney }) {
  if (!rows.length) return '<p class="empty">還沒有資料</p>';
  const max = Math.max(...rows.map(value), 1);
  return `<div class="bars">${rows.map(r => `
    <div class="bar-row"><span title="${esc(label(r))}">${esc(label(r))}</span>
      <div class="bar-track"><div class="bar-fill" style="width:${(value(r) / max * 100).toFixed(1)}%"></div></div>
      <span class="num">${format(value(r))}</span></div>`).join('')}</div>`;
}

export function lineChart(points, { format = fmtMoney } = {}) {
  if (!points.length) return '<p class="empty">還沒有資料</p>';
  const w = 600, h = 180, pad = 26;
  const max = Math.max(...points.map(p => p.value), 1);
  const x = i => pad + (points.length === 1 ? (w - 2 * pad) / 2 : i * (w - 2 * pad) / (points.length - 1));
  const y = v => h - pad - v / max * (h - 2 * pad);
  const path = points.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(p.value).toFixed(1)}`).join(' ');
  const area = `${path} L${x(points.length - 1).toFixed(1)},${h - pad} L${x(0).toFixed(1)},${h - pad} Z`;
  return `<div class="chart"><svg viewBox="0 0 ${w} ${h}" role="img" aria-label="趨勢圖">
    <line class="axis" x1="${pad}" y1="${h - pad}" x2="${w - pad}" y2="${h - pad}"/>
    <path class="area" d="${area}"/><path class="line" d="${path}"/>
    ${points.map((p, i) => `<circle class="dot" cx="${x(i).toFixed(1)}" cy="${y(p.value).toFixed(1)}" r="3"><title>${esc(p.label)}：${esc(format(p.value))}</title></circle>
      ${i % Math.ceil(points.length / 7) === 0 || i === points.length - 1 ? `<text x="${x(i).toFixed(1)}" y="${h - 8}" text-anchor="middle">${esc(p.label)}</text>` : ''}`).join('')}
  </svg></div>`;
}

// ---------- 依業態、規模的客製化 ----------
/**
 * 業態：決定主色、出餐畫面的操作方式、用語、首頁強調的指標。
 * - 速食：大按鈕＋快捷份數（1/2/5/10），尖峰時一按就出
 * - 飲料：點杯子累加到「出杯盤」，一次送出（出杯頻率高、一單多杯）
 * - 正餐：依商品清單輸入份數，強調食材成本率與主要成本
 * - 吃到飽：以「備餐批次」為單位，首頁強調損耗（吃到飽的損耗最高）
 */
export const BUSINESS = {
  QuickService: { label: '速食', unit: '份', serveTitle: '快速出餐', serveMode: 'tiles', quick: [1, 2, 5, 10], focus: 'speed',
    hint: '尖峰時段：點商品下方的數字直接出餐' },
  Beverage: { label: '飲料', unit: '杯', serveTitle: '出杯', serveMode: 'tray', quick: [], focus: 'speed',
    hint: '點飲品累加到出杯盤，確認後一次送出' },
  FullService: { label: '正餐', unit: '份', serveTitle: '出餐', serveMode: 'list', quick: [], focus: 'cost',
    hint: '輸入份數後出餐；每道菜依配方扣食材' },
  Buffet: { label: '吃到飽', unit: '批', serveTitle: '備餐補台', serveMode: 'batch', quick: [1, 2, 3], focus: 'waste',
    hint: '每次補台記一批；收台時的剩餘請登記損耗（備料過量）' },
};

/** 規模：決定老闆首頁的深度與用語 */
export const SCALE = {
  SingleStore: { label: '單店', pnlLabel: '食材毛利與主要成本' },
  MultiStore: { label: '中型連鎖', pnlLabel: '門市營業利益' },
  Chain: { label: '大型連鎖', pnlLabel: '四牆利潤（總部費用另計）' },
};

export const business = () => BUSINESS[state.settings?.businessType] ?? BUSINESS.FullService;
export const scale = () => SCALE[state.settings?.scale] ?? SCALE.SingleStore;

export const ROLE_TEXT = { Owner: '老闆', Manager: '店長', Staff: '店員' };

export const PO_STATUS = {
  Pending: ['待核准', 'warn'], Approved: ['已核准', 'accent'], PartiallyReceived: ['部分到貨', 'accent'],
  Received: ['已到齊', 'ok'], Closed: ['短收結案', ''], Cancelled: ['已取消', ''],
};
export const COUNT_STATUS = { InProgress: ['盤點中', 'accent'], Submitted: ['待確認', 'warn'], Completed: ['已完成', 'ok'], Cancelled: ['已取消', ''] };
export const pill = ([text, kind]) => `<span class="pill ${kind}">${esc(text)}</span>`;

export const WASTE_REASONS = [
  ['Expired', '過期腐壞'], ['Dropped', '掉落污染'], ['PrepError', '做錯重做'], ['OverPrep', '備料過量'],
  ['StaffMeal', '員工餐'], ['Comp', '招待'], ['Donation', '捐贈'],
];

/** 期間選單：最近幾個報表期間（依系統設定：自然月或 13 期） */
export async function recentPeriods(count = 6) {
  const result = await api('GET', `/api/reporting-periods?from=${taipeiDate(-31 * count)}&to=${taipeiDate()}`);
  return result.ok ? result.data.slice().reverse() : [];
}

/** 老闆的門市選單（用門市比較報表取得門市名稱） */
export function storeSelect(id, selected) {
  return `<label>門市<select id="${id}">${state.stores.map(s =>
    `<option value="${s.storeId}" ${s.storeId === selected ? 'selected' : ''}>${esc(s.storeName)}</option>`).join('')}</select></label>`;
}
