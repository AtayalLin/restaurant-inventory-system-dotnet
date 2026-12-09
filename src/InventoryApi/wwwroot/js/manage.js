// ==========================================================================
// 管理功能（階段 3）：核准規則、庫存活動、食材與商品的修改與刪除
// 能不能操作仍依權限清單；總部才能改的欄位（單價、最低訂購量、總部商品的配方）由後端判斷，失敗時顯示原因
// ==========================================================================
import { api, state, can, isOwner, esc, toast, run, taipeiDate, fmtMoney, fmtQty, fmtDate, fmtTime, pill } from './core.js';

const tableOrEmpty = (head, rows, empty = '沒有資料') =>
  `<div class="table-wrap"><table><thead><tr>${head}</tr></thead><tbody>${rows || `<tr><td colspan="20" class="empty">${empty}</td></tr>`}</tbody></table></div>`;
const storeName = id => state.stores.find(s => s.storeId === id)?.storeName ?? `門市 ${id}`;
const firstStore = () => state.me.storeId ?? state.stores[0]?.storeId ?? 1;

/** 刪除用的 If-Match 標頭：rowVersion 加上雙引號（強 ETag，RFC 9110） */
const ifMatch = rowVersion => ({ 'If-Match': `"${rowVersion}"` });

// ==================== 核准規則 ====================
export async function policies(el, ctx) {
  ctx.setSubtitle('店長在規則內可以自行核准叫貨單；超過金額或每週上限轉給老闆（活動規則優先於平常規則）');
  const list = await api('GET', '/api/approval-policies');
  const data = list.ok ? list.data : [];
  const manage = can('approvalPolicies.manage');
  el.innerHTML = `<div class="grid grid-2">
    <div class="card"><h3>核准規則</h3>${tableOrEmpty('<th>門市</th><th>名稱</th><th class="num">單張上限</th><th class="num">每週上限</th><th class="num">超收容差</th><th>期間</th><th></th>',
      data.map(p => `<tr><td>${esc(storeName(p.storeId))}</td><td>${esc(p.name ?? '平常規則')}</td><td class="num">${fmtMoney(p.maxOrderAmount)}</td>
        <td class="num">${p.maxWeeklyAmount == null ? '不限' : fmtMoney(p.maxWeeklyAmount)}</td><td class="num">${p.overReceiptTolerancePercent}%</td>
        <td>${p.startDate ? `${pill(['活動', 'accent'])} ${p.startDate}～${p.endDate}` : '平常'}</td>
        <td>${manage ? `<button class="btn btn-sm" data-edit="${p.id}">修改</button> <button class="btn btn-sm btn-danger" data-del="${p.id}">刪除</button>` : ''}</td></tr>`).join(''),
      '還沒有核准規則：所有叫貨單都要老闆核准')}</div>
    ${manage ? `<div class="card" id="policy-form-card"><h3 id="policy-form-title">新增規則</h3>${policyForm()}</div>` : '<div class="card"><h3>說明</h3><p class="muted">核准規則由老闆設定；店長在規則內的叫貨單可以自行核准。</p></div>'}
  </div>`;
  if (!manage) return;

  const form = () => el.querySelector('#policy-form');
  const bind = editing => form().addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = {
      name: f.name.value || null, maxOrderAmount: Number(f.maxOrderAmount.value),
      maxWeeklyAmount: f.maxWeeklyAmount.value === '' ? null : Number(f.maxWeeklyAmount.value),
      overReceiptTolerancePercent: Number(f.tolerance.value || 0),
      startDate: f.startDate.value || null, endDate: f.endDate.value || null,
    };
    const r = editing
      ? await run(e.submitter, () => api('PUT', `/api/approval-policies/${editing.id}`, { ...body, rowVersion: editing.rowVersion }), '已修改規則')
      : await run(e.submitter, () => api('POST', '/api/approval-policies', { ...body, storeIds: [...f.querySelectorAll('[name=store]:checked')].map(c => Number(c.value)) }), '已新增規則');
    if (r.ok) policies(el, ctx);
  });
  bind(null);
  el.querySelectorAll('[data-edit]').forEach(b => b.addEventListener('click', () => {
    const p = data.find(x => x.id === Number(b.dataset.edit));
    el.querySelector('#policy-form-title').textContent = `修改規則（${storeName(p.storeId)}）`;
    el.querySelector('#policy-form-card').querySelector('form').outerHTML = policyForm(p);
    bind(p);
  }));
  el.querySelectorAll('[data-del]').forEach(b => b.addEventListener('click', async () => {
    const p = data.find(x => x.id === Number(b.dataset.del));
    if (!confirm(`刪除「${p.name ?? '平常規則'}」？刪除後資料保留供稽核，但不再用來判斷。`)) return;
    if ((await run(b, () => api('DELETE', `/api/approval-policies/${p.id}`, undefined, ifMatch(p.rowVersion)), '已刪除規則')).ok) policies(el, ctx);
  }));
}

function policyForm(p = null) {
  return `<form id="policy-form" class="stack">
    ${p ? '' : `<fieldset class="row" style="border:1px solid var(--line);border-radius:10px;padding:10px"><legend>套用到哪些門市</legend>
      ${state.stores.map(s => `<label style="flex-direction:row;align-items:center;gap:6px"><input type="checkbox" name="store" value="${s.storeId}" checked>${esc(s.storeName)}</label>`).join('')}</fieldset>`}
    <div class="row"><label>名稱（活動規則請命名，例如「尾牙」）<input name="name" maxlength="100" value="${esc(p?.name ?? '')}"></label></div>
    <div class="row">
      <label>單張金額上限<input name="maxOrderAmount" type="number" min="0" step="1" required value="${p?.maxOrderAmount ?? ''}"></label>
      <label>每週累計上限（空白＝不限）<input name="maxWeeklyAmount" type="number" min="0" step="1" value="${p?.maxWeeklyAmount ?? ''}"></label>
      <label>超收容差 %<input name="tolerance" type="number" min="0" max="100" step="0.1" value="${p?.overReceiptTolerancePercent ?? 0}"></label>
    </div>
    <div class="row"><label>活動開始（平常規則留白）<input name="startDate" type="date" value="${p?.startDate ?? ''}"></label>
      <label>活動結束<input name="endDate" type="date" value="${p?.endDate ?? ''}"></label></div>
    <button class="btn btn-primary">${p ? '儲存修改' : '新增規則'}</button></form>`;
}

// ==================== 庫存活動 ====================
export async function campaigns(el, ctx) {
  ctx.setSubtitle('活動期間（例如尾牙、連假）暫時調高安全庫存與最大庫存量，建議叫貨量跟著改變；結束後自動恢復');
  const storeId = Number(el.dataset.store ?? firstStore());
  const [list, ingredients] = await Promise.all([
    api('GET', `/api/stock-level-campaigns${isOwner() ? `?storeId=${storeId}` : ''}`), api('GET', '/api/ingredients')]);
  const data = list.ok ? list.data : [];
  const mine = ingredients.ok ? ingredients.data.filter(i => i.storeId === storeId) : [];
  const today = taipeiDate();
  el.innerHTML = `${isOwner() ? `<div class="row"><label>門市<select id="c-store">${state.stores.map(s => `<option value="${s.storeId}" ${s.storeId === storeId ? 'selected' : ''}>${esc(s.storeName)}</option>`).join('')}</select></label></div>` : ''}
    <div class="grid grid-2">
      <div class="card"><h3>庫存活動</h3>${tableOrEmpty('<th>名稱</th><th>期間</th><th>狀態</th><th>品項</th><th></th>',
        data.map(c => `<tr><td>${esc(c.name)}</td><td>${c.startDate}～${c.endDate}</td>
          <td>${c.endDate < today ? pill(['已結束', '']) : c.startDate <= today ? pill(['進行中', 'ok']) : pill(['未開始', 'accent'])}</td>
          <td>${esc(c.items.map(i => `${i.ingredientName} 安全 ${fmtQty(i.safetyStock)}／最大 ${fmtQty(i.maxStockQty)}`).join('、'))}</td>
          <td><button class="btn btn-sm btn-danger" data-del="${c.id}">刪除</button></td></tr>`).join(''), '目前沒有庫存活動')}</div>
      <div class="card"><h3>新增活動</h3><form id="campaign-form" class="stack">
        <div class="row"><label>名稱<input name="name" required maxlength="100" placeholder="例如：尾牙備貨"></label></div>
        <div class="row"><label>開始<input name="startDate" type="date" required value="${today}"></label><label>結束<input name="endDate" type="date" required></label></div>
        <div id="campaign-items" class="stack"></div>
        <div class="row"><button type="button" class="btn btn-sm" id="add-item">＋ 加一項食材</button><button class="btn btn-primary">新增活動</button></div>
      </form></div></div>`;
  const options = mine.map(i => `<option value="${i.id}">${esc(i.name)}（平常 安全 ${fmtQty(i.safetyStock)}／最大 ${fmtQty(i.maxStockQty)}）</option>`).join('');
  const add = () => el.querySelector('#campaign-items').insertAdjacentHTML('beforeend',
    `<div class="row"><label>食材<select>${options}</select></label><label>活動安全庫存<input type="number" min="0" step="0.01" required data-k="safety"></label>
      <label>活動最大庫存量<input type="number" min="0" step="0.01" required data-k="max"></label></div>`);
  add();
  el.querySelector('#add-item').addEventListener('click', add);
  el.querySelector('#c-store')?.addEventListener('change', e => { el.dataset.store = e.target.value; campaigns(el, ctx); });
  el.querySelector('#campaign-form').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const items = [...el.querySelectorAll('#campaign-items .row')].map(r => ({
      ingredientId: Number(r.querySelector('select').value),
      safetyStock: Number(r.querySelector('[data-k=safety]').value), maxStockQty: Number(r.querySelector('[data-k=max]').value) }));
    const body = { name: f.name.value, startDate: f.startDate.value, endDate: f.endDate.value, items };
    if (isOwner()) body.storeId = storeId;
    if ((await run(e.submitter, () => api('POST', '/api/stock-level-campaigns', body), '已新增庫存活動')).ok) campaigns(el, ctx);
  });
  el.querySelectorAll('[data-del]').forEach(b => b.addEventListener('click', async () => {
    const c = data.find(x => x.id === Number(b.dataset.del));
    if (!confirm(`刪除活動「${c.name}」？`)) return;
    if ((await run(b, () => api('DELETE', `/api/stock-level-campaigns/${c.id}`, undefined, ifMatch(c.rowVersion)), '已刪除活動')).ok) campaigns(el, ctx);
  }));
}

// ==================== 食材的修改與刪除（庫存頁使用） ====================
/** 在 container 裡顯示食材的修改表單；儲存或刪除成功後呼叫 done() */
export function ingredientEditor(container, i, done) {
  const owner = isOwner();
  container.innerHTML = `<h3>修改食材：${esc(i.name)} <button class="btn btn-sm btn-ghost" id="ie-close">關閉</button></h3>
    <form id="ie-form" class="stack">
      <div class="row"><label>名稱<input name="name" required maxlength="100" value="${esc(i.name)}"></label><label>單位（建立後不能改）<input value="${esc(i.unit)}" disabled></label></div>
      <div class="row">
        <label>庫存<input name="stock" type="number" min="0" step="0.01" value="${i.stock ?? ''}" ${i.stock == null ? 'disabled' : ''}></label>
        <label>安全庫存<input name="safetyStock" type="number" min="0" step="0.01" value="${i.safetyStock}"></label>
        <label>最大庫存量（0＝不設）<input name="maxStockQty" type="number" min="0" step="0.01" value="${i.maxStockQty}"></label>
      </div>
      ${owner ? `<div class="row">
        <label>單價<input name="unitCost" type="number" min="0" step="0.0001" value="${i.unitCost ?? 0}"></label>
        <label>最低訂購量<input name="minOrderQty" type="number" min="0" step="0.01" value="${i.minOrderQty}"></label>
        <label style="flex-direction:row;align-items:center;gap:6px"><input type="checkbox" name="enforce" ${i.enforceMinOrderQty ? 'checked' : ''}>低於最低訂購量時拒絕叫貨</label></div>`
      : '<p class="muted">單價與最低訂購量由總部設定。開啟盤點管控時，店長不能手動修改庫存（請透過盤點）。</p>'}
      <div class="row"><button class="btn btn-primary">儲存</button><button type="button" class="btn btn-danger" id="ie-delete">刪除食材</button></div>
    </form>`;
  container.querySelector('#ie-close').addEventListener('click', () => done(false));
  container.querySelector('#ie-form').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = { name: f.name.value, unit: i.unit, stock: f.stock.disabled ? i.stock : Number(f.stock.value),
      safetyStock: Number(f.safetyStock.value), maxStockQty: Number(f.maxStockQty.value), rowVersion: i.rowVersion };
    if (owner) Object.assign(body, { unitCost: Number(f.unitCost.value), minOrderQty: Number(f.minOrderQty.value), enforceMinOrderQty: f.enforce.checked });
    if ((await run(e.submitter, () => api('PUT', `/api/ingredients/${i.id}`, body), '已儲存食材')).ok) done(true);
  });
  container.querySelector('#ie-delete').addEventListener('click', async e => {
    if (!confirm(`刪除「${i.name}」？已用於配方、叫貨單、盤點或已有異動紀錄的食材不能刪除。`)) return;
    if ((await run(e.currentTarget, () => api('DELETE', `/api/ingredients/${i.id}`), '已刪除食材')).ok) done(true);
  });
}

// ==================== 商品的門市設定與刪除（商品頁使用） ====================
export function productEditor(container, p, done) {
  const editRecipe = p.source !== 'Headquarters' || isOwner();
  container.innerHTML = `<h3>${esc(p.name)} ${p.source === 'Headquarters' ? pill(['總部商品', 'accent']) : pill(['店限定', ''])}
      <button class="btn btn-sm btn-ghost" id="pe-close">關閉</button></h3>
    <form id="pe-form" class="row">
      <label>門市售價<input name="price" type="number" min="0" step="1" value="${p.price}"></label>
      <label style="flex-direction:row;align-items:center;gap:6px"><input type="checkbox" name="active" ${p.isActive ? 'checked' : ''}>上架中</label>
      <button class="btn btn-primary">儲存售價與上下架</button>
    </form>
    <p class="muted">${editRecipe ? '已有出餐紀錄的商品不能刪除，請改為下架。' : '總部商品的名稱與配方由總部管理，門市可以調整售價與上下架。'}</p>
    ${editRecipe ? '<button class="btn btn-danger" id="pe-delete">刪除商品</button>' : ''}`;
  container.querySelector('#pe-close').addEventListener('click', () => done(false));
  container.querySelector('#pe-form').addEventListener('submit', async e => {
    e.preventDefault();
    const body = { price: Number(e.target.price.value), isActive: e.target.active.checked };
    if ((await run(e.submitter, () => api('PATCH', `/api/products/${p.id}/store-settings`, body), '已儲存')).ok) done(true);
  });
  container.querySelector('#pe-delete')?.addEventListener('click', async e => {
    if (!confirm(`刪除「${p.name}」？`)) return;
    if ((await run(e.currentTarget, () => api('DELETE', `/api/products/${p.id}`), '已刪除商品')).ok) done(true);
  });
}
