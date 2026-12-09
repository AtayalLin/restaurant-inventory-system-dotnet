// ==========================================================================
// 外框：登入、依身分排列選單、依業態套用主題、路由（#/頁面）
// ==========================================================================
import { api, state, can, isOwner, saveToken, clearToken, readToken, errorText, esc, business, scale, ROLE_TEXT, taipeiDate } from './core.js';
import { PAGES } from './pages.js';
import { policies, campaigns } from './manage.js';

/**
 * 選單：每一項要有的權限；各身分的排列順序不同（老闆先看經營數字、店長先看門市作業、店員只放現場作業）。
 * 能不能顯示只看權限清單，排列看身分
 */
const NAV = {
  home:     { ico: '🏠', text: '首頁',       show: () => true },
  serve:    { ico: '🍽️', text: () => business().serveTitle, show: () => can('serve') },
  stock:    { ico: '📦', text: '庫存',       show: () => can('ingredients.view') },
  orders:   { ico: '🧾', text: '叫貨單',     show: () => can('purchaseOrders.view') },
  receive:  { ico: '🚚', text: '收貨',       show: () => can('receipts.create') },
  waste:    { ico: '🗑️', text: '損耗',       show: () => can('waste.log') },
  count:    { ico: '📋', text: '盤點',       show: () => can('inventoryCounts.count') || can('inventoryCounts.confirm') },
  products: { ico: '🍱', text: '商品與配方', show: () => can('products.view') && state.me.role !== 'Staff' },
  reports:  { ico: '📊', text: '營運報表',   show: () => can('reports.operations') },
  variance: { ico: '⚖️', text: '食材差異',   show: () => can('reports.operations') },
  pnl:      { ico: '💰', text: '損益表',     show: () => can('reports.operations') && can('costs.view') },
  policies: { ico: '✅', text: '核准規則',   show: () => can('approvalPolicies.view') },
  campaigns:{ ico: '📈', text: '庫存活動',   show: () => can('stockLevels.manage') },
  settings: { ico: '⚙️', text: '餐廳設定',   show: () => can('settings.manage') },
};
const ORDER = {
  Owner: ['home', 'pnl', 'variance', 'orders', 'reports', 'count', 'stock', 'products', 'policies', 'campaigns', 'receive', 'waste', 'settings'],
  Manager: ['home', 'stock', 'orders', 'receive', 'waste', 'count', 'reports', 'variance', 'pnl', 'products', 'campaigns', 'policies'],
  Staff: ['home', 'serve', 'waste', 'receive', 'count', 'stock'],
};

const $ = id => document.getElementById(id);

async function login(username, password) {
  $('login-error').textContent = '';
  $('login-submit').disabled = true;
  const result = await api('POST', '/api/auth/login', { username, password });
  $('login-submit').disabled = false;
  if (!result.ok) { $('login-error').textContent = result.status === 401 ? '帳號或密碼錯誤' : errorText(result); return; }
  saveToken(result.data.accessToken);
  await start();
}

/** 登入後（或重新整理頁面時）載入身分、設定、期間，再顯示外框 */
async function start() {
  const me = await api('GET', '/api/auth/me');
  if (!me.ok) { showLogin(); return; }
  state.me = me.data;
  const settings = await api('GET', '/api/settings');
  state.settings = settings.ok ? settings.data : null;
  if (state.me.role !== 'Staff') {
    const periods = await api('GET', `/api/reporting-periods?from=${taipeiDate()}&to=${taipeiDate()}`);
    state.period = periods.ok ? periods.data[0] : null;
  }
  if (isOwner()) {
    const month = state.period ?? { start: taipeiDate(-30), end: taipeiDate() };
    const stores = await api('GET', `/api/reports/store-comparison?from=${month.start}&to=${taipeiDate()}`);
    state.stores = stores.ok ? stores.data.map(s => ({ storeId: s.storeId, storeName: s.storeName })) : [];
  }
  applyTheme();
  $('login-view').hidden = true;
  $('app-view').hidden = false;
  renderNav();
  route();
}

/** 主題：業態決定主色、身分決定側欄色；也讓 E2E 測試與 CSS 讀得到目前的身分與業態 */
export function applyTheme() {
  document.body.dataset.role = state.me?.role ?? 'guest';
  document.body.dataset.type = state.settings?.businessType ?? 'FullService';
  document.body.dataset.scale = state.settings?.scale ?? 'SingleStore';
  $('business-label').textContent = state.settings ? `${scale().label}・${business().label}` : '';
  $('role-badge').textContent = ROLE_TEXT[state.me.role] ?? state.me.role;
  $('who').textContent = state.me.username;
}

export function renderNav() {
  const items = (ORDER[state.me.role] ?? ['home']).filter(key => NAV[key].show());
  const html = items.map(key => {
    const item = NAV[key];
    const text = typeof item.text === 'function' ? item.text() : item.text;
    return `<a href="#/${key}" data-page="${key}"><span class="ico" aria-hidden="true">${item.ico}</span><span>${esc(text)}</span></a>`;
  }).join('');
  $('nav').innerHTML = html;
  $('tabbar').innerHTML = html;
  highlightNav();
}

function highlightNav() {
  const page = currentPage();
  document.querySelectorAll('[data-page]').forEach(a => a.classList.toggle('active', a.dataset.page === page));
}

const currentPage = () => (location.hash.replace(/^#\//, '') || 'home').split('?')[0];

/** 顯示一頁：沒有權限的頁面回到首頁（網址可以手打，但資料仍由 API 擋下） */
async function route() {
  if (!state.me) return;
  let key = currentPage();
  if (!NAV[key] || !NAV[key].show()) key = 'home';
  highlightNav();
  const page = { ...PAGES, policies, campaigns }[key];
  $('page-title').textContent = typeof NAV[key].text === 'function' ? NAV[key].text() : NAV[key].text;
  $('page-subtitle').textContent = '';
  $('topbar-right').innerHTML = '';
  const container = $('page');
  container.innerHTML = '<p class="muted">載入中…</p>';
  document.body.dataset.loading = '1';
  try {
    await page(container, { setSubtitle: text => { $('page-subtitle').textContent = text; }, topbar: $('topbar-right'), refreshShell });
  } catch (error) {
    container.innerHTML = `<div class="callout danger">畫面載入失敗：${esc(error.message)}</div>`;
  } finally {
    delete document.body.dataset.loading;
  }
}

/** 設定改變後（例如老闆換了業態）重新套用主題與選單 */
async function refreshShell() {
  const [me, settings] = await Promise.all([api('GET', '/api/auth/me'), api('GET', '/api/settings')]);
  if (me.ok) state.me = me.data;
  if (settings.ok) state.settings = settings.data;
  applyTheme();
  renderNav();
}

function showLogin() {
  state.me = null;
  document.body.dataset.role = 'guest';
  $('app-view').hidden = true;
  $('login-view').hidden = false;
}

// ---------- 事件 ----------
$('login-form').addEventListener('submit', e => {
  e.preventDefault();
  login($('login-username').value.trim(), $('login-password').value);
});
document.querySelectorAll('.chip[data-user]').forEach(chip => chip.addEventListener('click', () => {
  $('login-username').value = chip.dataset.user;
  $('login-password').focus();
}));
$('logout').addEventListener('click', () => { clearToken(); location.hash = ''; showLogin(); });
window.addEventListener('hashchange', route);
window.addEventListener('auth:expired', () => { showLogin(); $('login-error').textContent = '登入已過期，請重新登入'; });
// 回到這個分頁時重新取得權限（老闆在別處改了設定，選單會跟著更新）
document.addEventListener('visibilitychange', () => { if (!document.hidden && state.me) refreshShell(); });

if (readToken()) start(); else showLogin();
