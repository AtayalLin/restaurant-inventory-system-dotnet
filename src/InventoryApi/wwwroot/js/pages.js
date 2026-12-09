// ==========================================================================
// 各頁面：每一頁是 async (container, ctx) => void
// 畫面依身分（state.me.role）、權限（can）、業態（business()）與規模（scale()）調整
// ==========================================================================
import {
  api, state, can, isOwner, esc, toast, run, errorText, uuid, taipeiDate,
  fmtMoney, fmtQty, fmtPct, fmtDate, fmtTime, barList, lineChart,
  business, scale, PO_STATUS, COUNT_STATUS, pill, WASTE_REASONS, recentPeriods, storeSelect, BUSINESS, SCALE,
} from './core.js';
import { ingredientEditor, productEditor } from './manage.js';

const today = () => taipeiDate();
const kpi = (label, value, sub = '', kind = '') =>
  `<div class="kpi ${kind}"><div class="label">${esc(label)}</div><div class="value">${value}</div><div class="sub">${sub}</div></div>`;
const tableOrEmpty = (head, rows, empty = '沒有資料') =>
  `<div class="table-wrap"><table><thead><tr>${head}</tr></thead><tbody>${rows || `<tr><td colspan="20" class="empty">${empty}</td></tr>`}</tbody></table></div>`;
const firstStore = () => state.me.storeId ?? state.stores[0]?.storeId ?? 1;

// ==================== 首頁 ====================
async function home(el, ctx) {
  const role = state.me.role;
  if (role === 'Staff') return staffHome(el, ctx);
  if (role === 'Manager') return managerHome(el, ctx);
  return ownerHome(el, ctx);
}

async function staffHome(el, ctx) {
  const b = business();
  ctx.setSubtitle(`${b.label}・現場作業`);
  const [low, counts] = await Promise.all([api('GET', '/api/reports/low-stock'), api('GET', '/api/inventory-counts?take=5')]);
  const open = counts.ok ? counts.data.find(c => c.status === 'InProgress') : null;
  el.innerHTML = `
    <div class="tiles">
      <a class="tile" href="#/serve"><span class="ico">🍽️</span><strong>${esc(b.serveTitle)}</strong><span class="muted">${esc(b.hint)}</span></a>
      <a class="tile" href="#/waste"><span class="ico">🗑️</span><strong>登記損耗</strong><span class="muted">過期、掉落、做錯都要記</span></a>
      <a class="tile" href="#/receive"><span class="ico">🚚</span><strong>收貨</strong><span class="muted">點收實收與拒收</span></a>
      <a class="tile" href="#/count"><span class="ico">📋</span><strong>盤點</strong><span class="muted">${open ? `<span class="pill accent">盤點單 #${open.id} 進行中</span>` : '目前沒有盤點'}</span></a>
    </div>
    <div class="card"><h3>該補貨的食材 <span class="muted">低於安全庫存</span></h3>
      ${tableOrEmpty('<th>食材</th><th class="num">庫存</th><th class="num">安全庫存</th>',
        low.ok ? low.data.map(r => `<tr><td>${esc(r.name)}</td><td class="num low">${r.stockHiddenForCount ? '🔒 盤點中' : fmtQty(r.stock) + ' ' + esc(r.unit)}</td><td class="num">${fmtQty(r.safetyStock)}</td></tr>`).join('') : '', '目前都夠 👍')}
    </div>`;
}

async function managerHome(el, ctx) {
  const settings = state.settings;
  ctx.setSubtitle(`${scale().label}・${business().label}｜${state.period?.name ?? ''}`);
  const from14 = taipeiDate(-13);
  const [day, trend, pending, counts, low, variance] = await Promise.all([
    api('GET', `/api/reports/daily-summary?from=${today()}&to=${today()}`),
    api('GET', `/api/reports/daily-summary?from=${from14}&to=${today()}`),
    api('GET', '/api/purchase-orders?status=Pending&take=50'),
    api('GET', '/api/inventory-counts?take=5'),
    api('GET', '/api/reports/low-stock'),
    state.period ? api('GET', `/api/reports/food-variance?from=${state.period.start}&to=${today()}`) : Promise.resolve({ ok: false }),
  ]);
  const t = day.ok ? day.data.total : null;
  const costOver = t?.foodCostPercent != null && t.foodCostPercent > settings.targetFoodCostPercent;
  const open = counts.ok ? counts.data.find(c => c.status === 'InProgress' || c.status === 'Submitted') : null;
  const myPending = pending.ok ? pending.data.length : 0;
  el.innerHTML = `
    <div class="kpis">
      ${kpi('今日營業額', fmtMoney(t?.sales), `${t?.servings ?? 0} ${business().unit}`)}
      ${kpi('今日食材成本率', fmtPct(t?.foodCostPercent), `目標 ${settings.targetFoodCostPercent}%`, costOver ? 'alert' : 'good')}
      ${kpi('今日進貨', fmtMoney(t?.purchaseAmount), '拒收不計')}
      ${variance.ok ? kpi('本期食材差異', fmtPct(variance.data.variancePercent), '實際 − 理論，占營業額', variance.data.varianceAlert ? 'alert' : '') : ''}
    </div>
    <div class="grid grid-2">
      <div class="card"><h3>待辦</h3><div class="todo">
        <a href="#/orders"><span>待核准的叫貨單</span><strong>${myPending}</strong></a>
        <a href="#/count"><span>盤點</span>${open ? pill(COUNT_STATUS[open.status]) + ` <span class="muted">#${open.id}</span>` : '<span class="muted">本期記得盤點</span>'}</a>
        <a href="#/stock"><span>低於安全庫存</span><strong class="${low.ok && low.data.length ? 'low' : ''}">${low.ok ? low.data.length : 0}</strong></a>
        ${variance.ok && variance.data.varianceAlert ? `<a href="#/variance"><span>食材差異超過提醒門檻</span>${pill(['要檢查', 'danger'])}</a>` : ''}
      </div></div>
      <div class="card"><h3>近 14 天營業額</h3>${trend.ok ? lineChart(trend.data.days.map(d => ({ label: d.date.slice(5), value: d.sales }))) : ''}</div>
    </div>`;
}

async function ownerHome(el, ctx) {
  const settings = state.settings;
  const sc = scale();
  ctx.setSubtitle(`${sc.label}・${business().label}｜${state.period?.name ?? ''}｜目標：食材 ${settings.targetFoodCostPercent}%、主要成本 ${settings.targetPrimeCostPercent}%`);
  const from14 = taipeiDate(-13);
  const periodStart = state.period?.start ?? today();
  const [day, trend, stores, pending, pnl, waste] = await Promise.all([
    api('GET', `/api/reports/daily-summary?from=${today()}&to=${today()}`),
    api('GET', `/api/reports/daily-summary?from=${from14}&to=${today()}`),
    api('GET', `/api/reports/store-comparison?from=${periodStart}&to=${today()}`),
    api('GET', '/api/purchase-orders?status=Pending&take=100'),
    api('GET', `/api/reports/profit-and-loss?periodStart=${periodStart}`),
    api('GET', `/api/reports/waste?from=${periodStart}&to=${today()}`),
  ]);
  const t = day.ok ? day.data.total : null;
  const costOver = t?.foodCostPercent != null && t.foodCostPercent > settings.targetFoodCostPercent;
  const ownerPending = pending.ok ? pending.data.filter(o => o.approvalLevel === 'Owner').length : 0;
  const prime = pnl.ok ? pnl.data.totals.find(l => l.key === 'primeCost') : null;
  const focus = business().focus;
  el.innerHTML = `
    <div class="kpis">
      ${kpi('今日營業額（全部門市）', fmtMoney(t?.sales), `${t?.servings ?? 0} ${business().unit}`)}
      ${kpi('今日食材成本率', fmtPct(t?.foodCostPercent), `目標 ${settings.targetFoodCostPercent}%`, costOver ? 'alert' : 'good')}
      ${prime ? kpi('本期主要成本率', fmtPct(prime.percentOfSales), `目標 ${settings.targetPrimeCostPercent}%`, prime.overTarget ? 'alert' : 'good') : ''}
      ${pnl.ok ? kpi('本期公司利潤', fmtMoney(pnl.data.companyProfit), `${sc.pnlLabel}${pnl.data.headquartersOverhead ? '、已扣總部費用' : ''}`) : ''}
      ${kpi('待老闆核准', String(ownerPending), '超出規則的叫貨單', ownerPending ? 'alert' : '')}
      ${focus === 'waste' && waste.ok ? kpi('本期損耗占營業額', fmtPct(waste.data.wastePercentOfSales), '吃到飽最該盯的數字', waste.data.wastePercentOfSales > 3 ? 'alert' : '') : ''}
    </div>
    <div class="grid grid-2">
      <div class="card"><h3>各門市本期營業額 <span class="muted">${esc(state.period?.name ?? '')}</span></h3>
        ${stores.ok ? barList(stores.data.slice().sort((a, b) => b.sales - a.sales), { label: r => r.storeName, value: r => r.sales }) : ''}</div>
      <div class="card"><h3>近 14 天營業額（全部門市）</h3>${trend.ok ? lineChart(trend.data.days.map(d => ({ label: d.date.slice(5), value: d.sales }))) : ''}</div>
    </div>
    ${pnl.ok ? `<div class="card"><h3>本期損益摘要 <a class="btn btn-sm" href="#/pnl">完整損益表 →</a></h3>${pnlTable(pnl.data.totals, false)}
      <p class="muted">總部費用 ${fmtMoney(pnl.data.headquartersOverhead)}；公司利潤 <strong>${fmtMoney(pnl.data.companyProfit)}</strong>（${fmtPct(pnl.data.companyProfitPercent)}）</p></div>` : ''}
    ${stores.ok && state.settings.scale !== 'SingleStore' ? `<div class="card"><h3>門市比較</h3>${tableOrEmpty(
      '<th>門市</th><th class="num">營業額</th><th class="num">食材成本率</th><th class="num">進貨</th><th class="num">庫存價值</th><th class="num">拒收筆數</th>',
      stores.data.map(s => `<tr><td>${esc(s.storeName)}</td><td class="num">${fmtMoney(s.sales)}</td>
        <td class="num ${s.foodCostPercent > settings.targetFoodCostPercent ? 'low' : ''}">${fmtPct(s.foodCostPercent)}</td>
        <td class="num">${fmtMoney(s.purchaseAmount)}</td><td class="num">${fmtMoney(s.inventoryValue)}</td><td class="num">${s.rejectedReceiptLines}</td></tr>`).join(''))}</div>` : ''}`;
}

// ==================== 出餐（依業態） ====================
async function serve(el, ctx) {
  const b = business();
  ctx.setSubtitle(b.hint);
  const products = await api('GET', '/api/products');
  const list = products.ok ? products.data.filter(p => p.isActive && (!state.me.storeId || p.storeId === state.me.storeId)) : [];
  if (!list.length) { el.innerHTML = '<div class="card empty">還沒有可以出餐的商品</div>'; return; }
  const tray = new Map();

  const send = async (productId, quantity, button) => {
    const result = await run(button, () => api('POST', `/api/products/${productId}/serve`, { quantity }));
    if (result.ok) toast(`已${b.serveTitle}：${list.find(p => p.id === productId).name} × ${quantity} ${b.unit}`);
    else if (result.status === 422 && result.data?.shortages)
      toast('庫存不足：' + result.data.shortages.map(s => `${s.name} 需要 ${fmtQty(s.required)}${s.available == null ? '' : `、只有 ${fmtQty(s.available)}`}`).join('；'), true);
    return result.ok;
  };

  const card = p => {
    const recipe = p.recipe.map(r => `${r.ingredientName} ${fmtQty(r.quantity)}${r.unit}`).join('、');
    if (b.serveMode === 'tray')
      return `<div class="serve-item" data-pick="${p.id}" role="button" tabindex="0"><span class="count" data-count="${p.id}" hidden></span>
        <span style="font-size:34px" aria-hidden="true">🥤</span><span class="name">${esc(p.name)}</span><span class="price">${fmtMoney(p.price)}</span></div>`;
    const actions = b.quick.length
      ? b.quick.map(q => `<button class="btn ${q === 1 ? 'btn-primary' : ''}" data-serve="${p.id}" data-qty="${q}">${q}${b.serveMode === 'batch' ? ' 批' : ''}</button>`).join('')
      : `<input type="number" min="1" max="1000" value="1" data-qty-input="${p.id}" style="width:80px" aria-label="${esc(p.name)} 份數">
         <button class="btn btn-primary" data-serve="${p.id}">出餐</button>`;
    return `<div class="serve-item"><span class="name">${esc(p.name)}</span><span class="price">${fmtMoney(p.price)}｜${esc(recipe)}</span>
      <div class="actions">${actions}</div></div>`;
  };

  el.innerHTML = `<div class="serve-grid">${list.map(card).join('')}</div>
    ${b.serveMode === 'tray' ? `<div class="tray"><span id="tray-text">出杯盤是空的</span>
      <span class="row"><button class="btn btn-ghost" id="tray-clear" style="color:#fff">清空</button><button class="btn btn-primary" id="tray-send" disabled>送出</button></span></div>` : ''}`;

  el.querySelectorAll('[data-serve]').forEach(btn => btn.addEventListener('click', () => {
    const id = Number(btn.dataset.serve);
    const input = el.querySelector(`[data-qty-input="${id}"]`);
    send(id, Number(btn.dataset.qty ?? input?.value ?? 1), btn);
  }));

  if (b.serveMode === 'tray') {
    const refresh = () => {
      let cups = 0;
      el.querySelectorAll('[data-count]').forEach(badge => {
        const n = tray.get(Number(badge.dataset.count)) ?? 0;
        cups += n;
        badge.hidden = !n; badge.textContent = n;
        badge.parentElement.classList.toggle('picked', n > 0);
      });
      el.querySelector('#tray-text').textContent = cups ? `出杯盤：${cups} 杯` : '出杯盤是空的';
      el.querySelector('#tray-send').disabled = !cups;
    };
    const pick = node => { const id = Number(node.dataset.pick); tray.set(id, (tray.get(id) ?? 0) + 1); refresh(); };
    el.querySelectorAll('[data-pick]').forEach(node => {
      node.addEventListener('click', () => pick(node));
      node.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pick(node); } });
    });
    el.querySelector('#tray-clear').addEventListener('click', () => { tray.clear(); refresh(); });
    el.querySelector('#tray-send').addEventListener('click', async e => {
      for (const [id, n] of [...tray]) { if (await send(id, n, e.currentTarget)) tray.delete(id); else break; }
      refresh();
    });
  }
}

// ==================== 庫存 ====================
async function stock(el, ctx) {
  const result = await api('GET', '/api/ingredients');
  const rows = result.ok ? result.data.filter(i => !state.me.storeId ? i.storeId === firstStoreForView(el) : true) : [];
  const showCost = can('costs.view');
  ctx.setSubtitle(showCost ? '單價由總部設定；建議叫貨量＝最大庫存量 − 庫存 − 在途' : '數量資訊（金額只有店長、老闆看得到）');
  el.innerHTML = `
    ${isOwner() ? `<div class="row">${storeSelect('stock-store', firstStoreForView(el))}</div>` : ''}
    <div class="card"><h3>食材與庫存 <input id="stock-search" placeholder="搜尋食材" style="max-width:220px"></h3>
      ${tableOrEmpty(`<th>食材</th><th class="num">庫存</th><th class="num">安全庫存</th>${showCost ? '<th class="num">單價</th><th class="num">建議叫貨</th>' : ''}<th>狀態</th>${can('ingredients.manage') ? '<th>操作</th>' : ''}`,
        rows.map(i => `<tr data-name="${esc(i.name)}"><td>${esc(i.name)}</td>
          <td class="num ${i.belowSafetyStock ? 'low' : ''}">${i.stockHiddenForCount ? '🔒 盤點中' : `${fmtQty(i.stock)} ${esc(i.unit)}`}</td>
          <td class="num">${fmtQty(i.stockLevel.safetyStock)}</td>
          ${showCost ? `<td class="num">${i.unitCost == null ? '—' : i.unitCost}</td><td class="num">${i.suggestedOrderQty == null ? '—' : fmtQty(i.suggestedOrderQty)}</td>` : ''}
          <td>${i.belowSafetyStock ? pill(['該補貨', 'danger']) : pill(['正常', 'ok'])}${i.stockLevel.campaignName ? ' ' + pill([i.stockLevel.campaignName, 'accent']) : ''}</td>
          ${can('ingredients.manage') ? `<td><button class="btn btn-sm" data-edit-ingredient="${i.id}">編輯</button></td>` : ''}</tr>`).join(''))}
    </div>
    <div class="card" id="ingredient-editor" hidden></div>
    ${can('ingredients.manage') ? `<div class="card"><h3>新增食材</h3><form id="new-ingredient" class="row">
      <label>名稱<input name="name" required maxlength="100"></label><label>單位<input name="unit" value="g" required maxlength="10"></label>
      <label>期初庫存<input name="stock" type="number" min="0" step="0.01" value="0"></label>
      <label>安全庫存<input name="safetyStock" type="number" min="0" step="0.01" value="0"></label>
      <button class="btn btn-primary">新增</button></form></div>` : ''}`;
  el.querySelector('#stock-search').addEventListener('input', e => {
    const q = e.target.value.trim();
    el.querySelectorAll('tr[data-name]').forEach(tr => { tr.hidden = q && !tr.dataset.name.includes(q); });
  });
  el.querySelector('#stock-store')?.addEventListener('change', e => { el.dataset.store = e.target.value; stock(el, ctx); });
  el.querySelectorAll('[data-edit-ingredient]').forEach(b => b.addEventListener('click', () => {
    const box = el.querySelector('#ingredient-editor');
    box.hidden = false;
    ingredientEditor(box, rows.find(i => i.id === Number(b.dataset.editIngredient)), changed => { box.hidden = true; if (changed) stock(el, ctx); });
    box.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }));
  el.querySelector('#new-ingredient')?.addEventListener('submit', async e => {
    e.preventDefault();
    const f = new FormData(e.target);
    const body = { name: f.get('name'), unit: f.get('unit'), stock: Number(f.get('stock')), safetyStock: Number(f.get('safetyStock')) };
    if (isOwner()) body.storeId = firstStoreForView(el);
    const r = await run(e.submitter, () => api('POST', '/api/ingredients', body), '已新增食材');
    if (r.ok) stock(el, ctx);
  });
}
const firstStoreForView = el => Number(el.dataset.store ?? firstStore());

// ==================== 叫貨單 ====================
async function orders(el, ctx) {
  ctx.setSubtitle(can('costs.view') ? '店長可以核准規則內的單；超出規則的單要老闆核准' : '看得到單據狀態，看不到金額');
  const [list, ingredients] = await Promise.all([api('GET', '/api/purchase-orders?take=50'), api('GET', '/api/ingredients')]);
  const data = list.ok ? list.data : [];
  const myIngredients = ingredients.ok ? ingredients.data.filter(i => state.me.storeId ? true : i.storeId === firstStore()) : [];
  el.innerHTML = `
    <div class="grid grid-2">
      <div class="card"><h3>叫貨單 <span class="muted">最新 50 張</span></h3>
        ${tableOrEmpty('<th>#</th><th>狀態</th><th>核准層級</th><th class="num">金額</th><th>建立</th>',
          data.map(o => `<tr class="clickable" data-id="${o.id}"><td>#${o.id}</td><td>${pill(PO_STATUS[o.status])}</td>
            <td>${o.approvalLevel === 'Owner' ? pill(['需要老闆', 'warn']) : '店長'}</td><td class="num">${fmtMoney(o.totalAmount)}</td>
            <td>${esc(o.created.username)} ${fmtTime(o.created.at)}</td></tr>`).join(''), '還沒有叫貨單')}
      </div>
      <div class="stack">
        <div class="card" id="order-detail"><h3>單據內容</h3><p class="muted">點左邊的叫貨單查看</p></div>
        ${can('purchaseOrders.create') ? `<div class="card"><h3>建立叫貨單</h3><form id="new-order" class="stack">
          <div id="order-lines" class="stack"></div>
          <div class="row"><button type="button" class="btn btn-sm" id="add-line">＋ 加一項</button></div>
          <label>備註<input name="note" maxlength="200"></label>
          <button class="btn btn-primary">送出叫貨單</button></form></div>` : ''}
      </div>
    </div>`;

  const options = myIngredients.map(i => `<option value="${i.id}">${esc(i.name)}（${esc(i.unit)}）${i.suggestedOrderQty ? `｜建議 ${fmtQty(i.suggestedOrderQty)}` : ''}</option>`).join('');
  const addLine = () => el.querySelector('#order-lines').insertAdjacentHTML('beforeend',
    `<div class="row"><label>食材<select name="ingredient">${options}</select></label><label>數量<input name="qty" type="number" min="0.01" step="0.01" required></label></div>`);
  if (el.querySelector('#new-order')) {
    addLine();
    el.querySelector('#add-line').addEventListener('click', addLine);
    el.querySelector('#new-order').addEventListener('submit', async e => {
      e.preventDefault();
      const lines = [...el.querySelectorAll('#order-lines .row')].map(r => ({
        ingredientId: Number(r.querySelector('select').value), quantity: Number(r.querySelector('input').value) }));
      const body = { note: e.target.note.value || null, lines };
      if (isOwner()) body.storeId = firstStore();
      const r = await run(e.submitter, () => api('POST', '/api/purchase-orders', body), d => `已建立叫貨單 #${d.id}`);
      if (r.ok) { await orders(el, ctx); showOrder(el, ctx, r.data); }
    });
  }
  el.querySelectorAll('tr[data-id]').forEach(tr => tr.addEventListener('click', () => {
    el.querySelectorAll('tr[data-id]').forEach(x => x.classList.toggle('selected', x === tr));
    showOrder(el, ctx, data.find(o => o.id === Number(tr.dataset.id)));
  }));
}

function showOrder(el, ctx, o) {
  const box = el.querySelector('#order-detail');
  const canApprove = o.status === 'Pending' && can('purchaseOrders.approve') && (o.approvalLevel === 'Manager' || can('purchaseOrders.approveOwnerLevel'));
  box.innerHTML = `<h3>叫貨單 #${o.id} ${pill(PO_STATUS[o.status])}</h3>
    ${o.approvalReason ? `<p class="callout">${esc(o.approvalReason)}</p>` : ''}
    ${o.warnings.map(w => `<p class="callout warn">${esc(w)}</p>`).join('')}
    ${tableOrEmpty('<th>食材</th><th class="num">叫貨</th><th class="num">已收</th><th class="num">金額</th>',
      o.lines.map(l => `<tr><td>${esc(l.ingredientName)}</td><td class="num">${fmtQty(l.orderedQty)} ${esc(l.unit)}</td><td class="num">${fmtQty(l.receivedQty)}</td><td class="num">${fmtMoney(l.amount)}</td></tr>`).join(''))}
    <p class="muted">合計 ${fmtMoney(o.totalAmount)}｜建立：${esc(o.created.username)}${o.approved ? `｜核准：${esc(o.approved.username)}` : ''}</p>
    <div class="row">
      ${canApprove ? '<button class="btn btn-primary" data-act="approve">核准</button>' : ''}
      ${o.status === 'Pending' && o.approvalLevel === 'Owner' && !can('purchaseOrders.approveOwnerLevel') ? '<span class="pill warn">等待老闆核准</span>' : ''}
      ${['Pending', 'Approved'].includes(o.status) && can('purchaseOrders.cancel') ? '<button class="btn btn-danger" data-act="cancel">取消</button>' : ''}
      ${o.status === 'PartiallyReceived' && can('purchaseOrders.close') ? '<input id="close-reason" placeholder="短收結案原因"><button class="btn" data-act="close">短收結案</button>' : ''}
    </div>`;
  box.querySelectorAll('[data-act]').forEach(btn => btn.addEventListener('click', async () => {
    const act = btn.dataset.act;
    const body = act === 'approve' ? { rowVersion: o.rowVersion } : act === 'cancel' ? { reason: '畫面取消' } : { reason: box.querySelector('#close-reason').value };
    const r = await run(btn, () => api('POST', `/api/purchase-orders/${o.id}/${act}`, body),
      { approve: '已核准', cancel: '已取消', close: '已短收結案' }[act]);
    if (r.ok) { await orders(el, ctx); showOrder(el, ctx, r.data.id ? r.data : o); }
  }));
}

// ==================== 收貨 ====================
async function receive(el, ctx) {
  ctx.setSubtitle('實收入庫；壞掉的拒收並寫原因（拒收不入庫）');
  const [approved, partial] = await Promise.all([
    api('GET', '/api/purchase-orders?status=Approved&take=50'), api('GET', '/api/purchase-orders?status=PartiallyReceived&take=50')]);
  const list = [...(approved.ok ? approved.data : []), ...(partial.ok ? partial.data : [])];
  el.innerHTML = `<div class="grid grid-2">
    <div class="card"><h3>可以收貨的叫貨單</h3>${tableOrEmpty('<th>#</th><th>狀態</th><th>品項</th>',
      list.map(o => `<tr class="clickable" data-id="${o.id}"><td>#${o.id}</td><td>${pill(PO_STATUS[o.status])}</td>
        <td>${esc(o.lines.map(l => l.ingredientName).join('、'))}</td></tr>`).join(''), '目前沒有待收貨的單')}</div>
    <div class="card" id="receipt-form"><h3>點收</h3><p class="muted">點左邊的叫貨單開始點收</p></div></div>`;
  el.querySelectorAll('tr[data-id]').forEach(tr => tr.addEventListener('click', () => {
    const o = list.find(x => x.id === Number(tr.dataset.id));
    const box = el.querySelector('#receipt-form');
    box.innerHTML = `<h3>叫貨單 #${o.id} 點收</h3><form class="stack">${o.lines.map(l => {
      const remain = Math.max(l.orderedQty - l.receivedQty, 0);
      return `<fieldset class="row" data-ingredient="${l.ingredientId}" style="border:1px solid var(--line);border-radius:10px;padding:10px">
        <legend>${esc(l.ingredientName)}（還沒到 ${fmtQty(remain)} ${esc(l.unit)}）</legend>
        <label>實收<input name="accepted" type="number" min="0" step="0.01" value="${remain}"></label>
        <label>拒收<input name="rejected" type="number" min="0" step="0.01" value="0"></label>
        <label>拒收原因<input name="reason" maxlength="200"></label></fieldset>`;
    }).join('')}<button class="btn btn-primary btn-lg">確認收貨</button></form>`;
    box.querySelector('form').addEventListener('submit', async e => {
      e.preventDefault();
      const lines = [...box.querySelectorAll('fieldset')].map(f => ({
        ingredientId: Number(f.dataset.ingredient), acceptedQty: Number(f.querySelector('[name=accepted]').value),
        rejectedQty: Number(f.querySelector('[name=rejected]').value), rejectReason: f.querySelector('[name=reason]').value || null,
      })).filter(l => l.acceptedQty > 0 || l.rejectedQty > 0);
      const r = await run(e.submitter, () => api('POST', `/api/purchase-orders/${o.id}/receipts`, { rowVersion: o.rowVersion, lines }), '已收貨入庫');
      if (r.ok) receive(el, ctx);
    });
  }));
}

// ==================== 損耗 ====================
async function waste(el, ctx) {
  ctx.setSubtitle('原因只能從固定清單選：每個原因對應一個要改善的流程');
  const [ingredients, list] = await Promise.all([api('GET', '/api/ingredients'), api('GET', `/api/waste?from=${today()}&to=${today()}`)]);
  const mine = ingredients.ok ? ingredients.data.filter(i => state.me.storeId ? true : i.storeId === firstStore()) : [];
  const preset = business().focus === 'waste' ? 'OverPrep' : 'Expired';
  let requestId = uuid();
  el.innerHTML = `<div class="grid grid-2">
    <div class="card"><h3>登記損耗</h3><form id="waste-form" class="stack">
      <label>食材<select name="ingredient">${mine.map(i => `<option value="${i.id}">${esc(i.name)}（${esc(i.unit)}）</option>`).join('')}</select></label>
      <label>數量<input name="qty" type="number" min="0.01" step="0.01" required></label>
      <label>原因<select name="reason">${WASTE_REASONS.map(([v, t]) => `<option value="${v}" ${v === preset ? 'selected' : ''}>${t}</option>`).join('')}</select></label>
      <label>備註<input name="note" maxlength="200" placeholder="例如：冷藏太久"></label>
      <button class="btn btn-primary btn-lg">登記</button></form></div>
    <div class="card"><h3>今天的損耗</h3>${tableOrEmpty(`<th>時間</th><th>食材</th><th class="num">數量</th><th>原因</th>${can('costs.view') ? '<th class="num">金額</th>' : ''}`,
      list.ok ? list.data.items.map(w => `<tr><td>${fmtTime(w.createdAt)}</td><td>${esc(w.ingredientName)}</td><td class="num">${fmtQty(w.quantity)} ${esc(w.unit)}</td>
        <td>${esc(w.reasonText)}${w.note ? `（${esc(w.note)}）` : ''}</td>${can('costs.view') ? `<td class="num">${fmtMoney(w.cost)}</td>` : ''}</tr>`).join('') : '', '今天還沒有損耗')}</div></div>`;
  el.querySelector('#waste-form').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = { requestId, lines: [{ ingredientId: Number(f.ingredient.value), quantity: Number(f.qty.value), reason: f.reason.value, note: f.note.value || null }] };
    if (isOwner()) body.storeId = firstStore();
    const r = await run(e.submitter, () => api('POST', '/api/waste', body), '已登記損耗');
    if (r.ok) { requestId = uuid(); waste(el, ctx); }   // 成功才換新的請求編號：失敗重送沿用同一個，伺服器只會扣一次
  });
}

// ==================== 盤點 ====================
async function count(el, ctx) {
  const reviewer = can('inventoryCounts.confirm');
  ctx.setSubtitle(reviewer ? '盲盤：盤點的人看不到系統數量；送出後由你檢視差異並確認' : '盲盤：只輸入實際數到的數量，看不到系統數量');
  const storeId = firstStore();
  const list = await api('GET', '/api/inventory-counts?take=20');
  const all = list.ok ? list.data.filter(c => c.storeId === storeId || state.me.storeId) : [];
  const open = all.find(c => c.status === 'InProgress' || c.status === 'Submitted');
  const current = open ? (await api('GET', `/api/inventory-counts/${open.id}`)).data : null;
  const ingredients = can('inventoryCounts.manage') && !open ? await api('GET', '/api/ingredients') : null;

  let body = '';
  if (!current) {
    body = `<div class="card"><h3>目前沒有進行中的盤點</h3>${can('inventoryCounts.manage') ? `<form id="start-count" class="row">
      <label>盤點範圍<select name="scope"><option value="">全部食材（全盤，月底結算用）</option>
        ${(ingredients?.ok ? ingredients.data.filter(i => state.me.storeId || i.storeId === storeId) : []).map(i => `<option value="${i.id}">只盤 ${esc(i.name)}（循環盤點）</option>`).join('')}</select></label>
      <button class="btn btn-primary">開始盤點</button></form>` : '<p class="muted">等店長開始盤點</p>'}</div>`;
  } else {
    const editable = current.status === 'InProgress' && can('inventoryCounts.count');
    const reviewing = current.lines.some(l => l.systemQty != null);
    body = `<div class="card"><h3>盤點單 #${current.id}（${current.scope === 'Full' ? '全盤' : '部分盤點'}） ${pill(COUNT_STATUS[current.status])}
        <span class="muted">已盤 ${current.countedLineCount}／${current.lineCount} 項</span></h3>
      ${reviewing && current.requiresOwnerApproval ? '<p class="callout danger">⚠ 差異超過門檻（或盤點中有人改過別人的數量），需要老闆確認</p>' : ''}
      ${reviewing ? `<p class="callout">系統庫存價值 ${fmtMoney(current.systemValue)}，差異金額 <strong>${fmtMoney(current.varianceValue)}</strong>（${fmtPct(current.variancePercent)}）</p>` : ''}
      ${tableOrEmpty(`<th>食材</th><th class="num">盤點數量</th>${reviewing ? '<th class="num">系統數量</th><th class="num">差異</th><th class="num">差異金額</th>' : ''}<th>輸入</th>`,
        current.lines.map(l => `<tr><td>${esc(l.name)}</td><td class="num">${editable
            ? `<input type="number" min="0" step="0.01" data-line="${l.ingredientId}" value="${l.countedQty ?? ''}"> ${esc(l.unit)}`
            : `${fmtQty(l.countedQty)} ${esc(l.unit)}`}</td>
          ${reviewing ? `<td class="num">${fmtQty(l.systemQty)}</td><td class="num ${l.varianceQty < 0 ? 'low' : ''}">${l.varianceQty > 0 ? '+' : ''}${fmtQty(l.varianceQty)}</td><td class="num">${fmtMoney(l.varianceValue)}</td>` : ''}
          <td class="muted">${l.countedBy ? `${esc(l.countedBy)} ${fmtTime(l.countedAt)}` : '—'}</td></tr>`).join(''))}
      <div class="row" style="margin-top:12px">
        ${editable ? '<button class="btn" id="save-count">儲存數量</button><button class="btn btn-primary" id="submit-count">送出</button>' : ''}
        ${current.status === 'Submitted' && reviewer ? '<button class="btn btn-primary" id="confirm-count">確認並調整庫存</button><button class="btn" id="return-count">退回重盤</button>' : ''}
        ${reviewer ? '<button class="btn btn-danger" id="cancel-count">取消盤點</button>' : ''}
      </div></div>`;
  }
  const history = all.filter(c => c !== open);
  el.innerHTML = body + `<div class="card"><h3>盤點紀錄</h3>${tableOrEmpty('<th>#</th><th>範圍</th><th>狀態</th><th>開始</th><th>確認</th>',
    history.map(c => `<tr><td>#${c.id}</td><td>${c.scope === 'Full' ? '全盤' : '部分'}</td><td>${pill(COUNT_STATUS[c.status])}</td>
      <td>${esc(c.started.username)} ${fmtTime(c.started.at)}</td><td>${fmtTime(c.confirmedAt)}</td></tr>`).join(''), '還沒有盤點紀錄')}</div>`;

  const reload = () => count(el, ctx);
  el.querySelector('#start-count')?.addEventListener('submit', async e => {
    e.preventDefault();
    const pick = e.target.scope.value;
    const req = pick ? { ingredientIds: [Number(pick)] } : {};
    if (isOwner()) req.storeId = storeId;
    if ((await run(e.submitter, () => api('POST', '/api/inventory-counts', req), d => `已開始盤點 #${d.id}`)).ok) reload();
  });
  el.querySelector('#save-count')?.addEventListener('click', async e => {
    const lines = [...el.querySelectorAll('[data-line]')].filter(i => i.value !== '').map(i => ({ ingredientId: Number(i.dataset.line), countedQty: Number(i.value) }));
    if (!lines.length) { toast('請先輸入數量', true); return; }
    if ((await run(e.currentTarget, () => api('PUT', `/api/inventory-counts/${current.id}/lines`, { lines }), `已儲存 ${lines.length} 項`)).ok) reload();
  });
  el.querySelector('#submit-count')?.addEventListener('click', async e => {
    if ((await run(e.currentTarget, () => api('POST', `/api/inventory-counts/${current.id}/submit`, {}), '已送出，等待確認')).ok) reload();
  });
  el.querySelector('#confirm-count')?.addEventListener('click', async e => {
    if ((await run(e.currentTarget, () => api('POST', `/api/inventory-counts/${current.id}/confirm`, { rowVersion: current.rowVersion }), '已確認，庫存依差異調整')).ok) reload();
  });
  el.querySelector('#return-count')?.addEventListener('click', async e => {
    const reason = prompt('退回原因（必填）', '差異太大，請再數一次');
    if (!reason) return;
    if ((await run(e.currentTarget, () => api('POST', `/api/inventory-counts/${current.id}/return`, { reason, rowVersion: current.rowVersion }), '已退回重盤')).ok) reload();
  });
  el.querySelector('#cancel-count')?.addEventListener('click', async e => {
    const reason = prompt('取消原因（必填）');
    if (!reason) return;
    if ((await run(e.currentTarget, () => api('POST', `/api/inventory-counts/${current.id}/cancel`, { reason, rowVersion: current.rowVersion }), '已取消盤點')).ok) reload();
  });
}

// ==================== 商品與配方 ====================
async function products(el, ctx) {
  ctx.setSubtitle('總部商品各店份量一致；店限定商品由門市自己管理');
  const [list, ingredients] = await Promise.all([api('GET', '/api/products'), api('GET', '/api/ingredients')]);
  const data = list.ok ? list.data.filter(p => state.me.storeId ? true : p.storeId === firstStore()) : [];
  const mine = ingredients.ok ? ingredients.data.filter(i => state.me.storeId ? true : i.storeId === firstStore()) : [];
  el.innerHTML = `<div class="card"><h3>商品</h3>${tableOrEmpty(`<th>商品</th><th class="num">售價</th>${can('costs.view') ? '<th class="num">食材成本</th><th class="num">成本率</th>' : ''}<th>配方</th><th>來源</th><th>狀態</th>${can('products.manage') ? '<th>操作</th>' : ''}`,
      data.map(p => {
        const cost = p.recipe.reduce((sum, r) => sum + r.quantity * (mine.find(i => i.id === r.ingredientId)?.unitCost ?? 0), 0);
        const pct = p.price ? cost / p.price * 100 : null;
        return `<tr><td>${esc(p.name)}</td><td class="num">${fmtMoney(p.price)}</td>
          ${can('costs.view') ? `<td class="num">${fmtMoney(cost)}</td><td class="num ${pct > state.settings.targetFoodCostPercent ? 'low' : ''}">${fmtPct(pct)}</td>` : ''}
          <td>${esc(p.recipe.map(r => `${r.ingredientName} ${fmtQty(r.quantity)}${r.unit}`).join('、'))}</td>
          <td>${p.source === 'Headquarters' ? pill(['總部', 'accent']) : '店限定'}</td><td>${p.isActive ? pill(['上架', 'ok']) : pill(['下架', ''])}</td>
          ${can('products.manage') ? `<td><button class="btn btn-sm" data-edit-product="${p.id}">編輯</button></td>` : ''}</tr>`;
      }).join(''))}</div>
    <div class="card" id="product-editor" hidden></div>
    ${can('products.manage') ? `<div class="card"><h3>新增商品</h3><form id="new-product" class="stack">
      <div class="row"><label>名稱<input name="name" required maxlength="100"></label><label>售價<input name="price" type="number" min="0" step="1" required></label></div>
      <div id="recipe-lines" class="stack"></div>
      <div class="row"><button type="button" class="btn btn-sm" id="add-recipe">＋ 加一項食材</button><button class="btn btn-primary">新增</button></div></form></div>` : ''}`;
  el.querySelectorAll('[data-edit-product]').forEach(b => b.addEventListener('click', () => {
    const box = el.querySelector('#product-editor');
    box.hidden = false;
    productEditor(box, data.find(p => p.id === Number(b.dataset.editProduct)), changed => { box.hidden = true; if (changed) products(el, ctx); });
    box.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }));
  if (!el.querySelector('#new-product')) return;
  const options = mine.map(i => `<option value="${i.id}">${esc(i.name)}（${esc(i.unit)}）</option>`).join('');
  const add = () => el.querySelector('#recipe-lines').insertAdjacentHTML('beforeend',
    `<div class="row"><label>食材<select>${options}</select></label><label>用量<input type="number" min="0.01" step="0.01" required></label></div>`);
  add();
  el.querySelector('#add-recipe').addEventListener('click', add);
  el.querySelector('#new-product').addEventListener('submit', async e => {
    e.preventDefault();
    const recipe = [...el.querySelectorAll('#recipe-lines .row')].map(r => ({ ingredientId: Number(r.querySelector('select').value), quantity: Number(r.querySelector('input').value) }));
    const body = { name: e.target.name.value, price: Number(e.target.price.value), recipe };
    if (isOwner()) body.storeId = firstStore();
    if ((await run(e.submitter, () => api('POST', '/api/products', body), '已新增商品')).ok) products(el, ctx);
  });
}

// ==================== 營運報表 ====================
async function reports(el, ctx) {
  ctx.setSubtitle('依期間查詢；金額用當時的單價與售價計算');
  const tab = el.dataset.tab ?? 'daily';
  const from = el.dataset.from ?? state.period?.start ?? taipeiDate(-6);
  const to = el.dataset.to ?? today();
  const q = `from=${from}&to=${to}`;
  let content = '';
  if (tab === 'daily') {
    const r = await api('GET', `/api/reports/daily-summary?${q}`);
    content = r.ok ? `${lineChart(r.data.days.map(d => ({ label: d.date.slice(5), value: d.sales })))}
      ${tableOrEmpty('<th>日期</th><th class="num">份數</th><th class="num">營業額</th><th class="num">食材成本</th><th class="num">成本率</th><th class="num">進貨</th><th class="num">比上週</th>',
        r.data.days.map(d => `<tr><td>${d.date}</td><td class="num">${d.servings}</td><td class="num">${fmtMoney(d.sales)}</td><td class="num">${fmtMoney(d.foodCost)}</td>
          <td class="num">${fmtPct(d.foodCostPercent)}</td><td class="num">${fmtMoney(d.purchaseAmount)}</td><td class="num">${fmtPct(d.salesChangePercent)}</td></tr>`).join(''))}` : errorText(r);
  } else if (tab === 'products') {
    const r = await api('GET', `/api/reports/product-sales?${q}`);
    content = r.ok ? tableOrEmpty('<th>商品</th><th class="num">份數</th><th class="num">營業額</th><th class="num">成本率</th><th class="num">毛利</th><th class="num">占比</th>',
      r.data.map(p => `<tr><td>${esc(p.name)}</td><td class="num">${p.servings}</td><td class="num">${fmtMoney(p.sales)}</td><td class="num">${fmtPct(p.foodCostPercent)}</td>
        <td class="num">${fmtMoney(p.grossProfit)}</td><td class="num">${fmtPct(p.salesSharePercent)}</td></tr>`).join('')) : errorText(r);
  } else {
    const r = await api('GET', `/api/reports/waste?${q}`);
    content = r.ok ? `<p class="callout">損耗合計 <strong>${fmtMoney(r.data.totalCost)}</strong>，占營業額 ${fmtPct(r.data.wastePercentOfSales)}</p>
      ${barList(r.data.byReason, { label: x => x.reasonText, value: x => x.cost })}
      <h4 style="margin:16px 0 8px">依食材</h4>${tableOrEmpty('<th>食材</th><th class="num">數量</th><th class="num">金額</th>',
        r.data.byIngredient.map(x => `<tr><td>${esc(x.name)}</td><td class="num">${fmtQty(x.quantity)} ${esc(x.unit)}</td><td class="num">${fmtMoney(x.cost)}</td></tr>`).join(''))}` : errorText(r);
  }
  el.innerHTML = `<div class="row">
      <div class="tabs">${[['daily', '每日快報'], ['products', '商品排行'], ['waste', '損耗']].map(([k, t]) => `<button data-tab="${k}" class="${k === tab ? 'active' : ''}">${t}</button>`).join('')}</div>
      <label>從<input type="date" id="r-from" value="${from}"></label><label>到<input type="date" id="r-to" value="${to}"></label>
      <button class="btn" id="r-go">查詢</button></div>
    <div class="card">${content}</div>`;
  el.querySelectorAll('[data-tab]').forEach(b => b.addEventListener('click', () => { el.dataset.tab = b.dataset.tab; reports(el, ctx); }));
  el.querySelector('#r-go').addEventListener('click', () => { el.dataset.from = el.querySelector('#r-from').value; el.dataset.to = el.querySelector('#r-to').value; reports(el, ctx); });
}

// ==================== 食材差異與期間結算 ====================
async function variance(el, ctx) {
  ctx.setSubtitle('實際用量 ＝ 理論（出餐）＋ 已登記損耗 ＋ 無法解釋的差異（盤點短少）');
  const periods = await recentPeriods(6);
  const periodStart = el.dataset.period ?? periods[0]?.start;
  const period = periods.find(p => p.start === periodStart) ?? periods[0];
  if (!period) { el.innerHTML = '<div class="card empty">沒有報表期間</div>'; return; }
  const storeId = Number(el.dataset.store ?? firstStore());
  const to = period.end > today() ? today() : period.end;
  const r = await api('GET', `/api/reports/food-variance?from=${period.start}&to=${to}${isOwner() ? `&storeId=${storeId}` : ''}`);
  if (!r.ok) { el.innerHTML = `<div class="callout danger">${esc(errorText(r))}</div>`; return; }
  const v = r.data;
  const total = Math.max(v.actualCost, 0.0001);
  const ended = period.end < today();
  el.innerHTML = `<div class="row">
      <label>期間<select id="v-period">${periods.map(p => `<option value="${p.start}" ${p.start === period.start ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</select></label>
      ${isOwner() ? storeSelect('v-store', storeId) : ''}
      ${v.closed ? `<span class="pill ok">已結算（${esc(v.closed.closedBy.username)} ${fmtTime(v.closed.closedBy.at)}）</span>`
        : `<button class="btn btn-primary" id="v-close" ${ended ? '' : 'disabled title="期間結束後才能結算"'}>結算這一期</button>`}
    </div>
    <div class="kpis">
      ${kpi('營業額', fmtMoney(v.sales))}
      ${kpi('理論食材成本率', fmtPct(v.theoreticalFoodCostPercent), fmtMoney(v.theoreticalCost))}
      ${kpi('實際食材成本率', fmtPct(v.actualFoodCostPercent), `目標 ${v.targetFoodCostPercent}%`, v.actualFoodCostPercent > v.targetFoodCostPercent ? 'alert' : 'good')}
      ${kpi('差異（占營業額）', fmtPct(v.variancePercent), v.varianceAlertPercent ? `提醒門檻 ${v.varianceAlertPercent}%` : '未設提醒門檻', v.varianceAlert ? 'alert' : '')}
    </div>
    ${state.settings.requireFullCountToClose && !v.hasClosingFullCount && !v.closed ? '<p class="callout warn">這家店設定要求期末全盤：期間最後 7 天內還沒有完成的全盤，結算會被拒絕</p>' : ''}
    <div class="card"><h3>實際食材成本的組成</h3>
      <div class="stacked" aria-label="實際食材成本組成">
        <span style="width:${v.theoreticalCost / total * 100}%;background:var(--accent)" title="理論"></span>
        <span style="width:${v.wasteCost / total * 100}%;background:#f0a830" title="已登記損耗"></span>
        <span style="width:${Math.max(v.unexplainedCost, 0) / total * 100}%;background:var(--danger)" title="無法解釋"></span></div>
      <div class="legend"><span><i style="background:var(--accent)"></i>理論 ${fmtMoney(v.theoreticalCost)}</span>
        <span><i style="background:#f0a830"></i>已登記損耗 ${fmtMoney(v.wasteCost)}</span>
        <span><i style="background:var(--danger)"></i>無法解釋 ${fmtMoney(v.unexplainedCost)}</span></div></div>
    <div class="card"><h3>各食材 <span class="muted">依實際成本排序</span></h3>${tableOrEmpty(
      '<th>食材</th><th class="num">期初</th><th class="num">進貨</th><th class="num">期末</th><th class="num">理論</th><th class="num">損耗</th><th class="num">無法解釋</th><th class="num">實際成本</th>',
      v.rows.map(x => `<tr><td>${esc(x.name)}</td><td class="num">${fmtQty(x.openingQty)}</td><td class="num">${fmtQty(x.purchasedQty)}</td><td class="num">${fmtQty(x.closingQty)}</td>
        <td class="num">${fmtQty(x.theoreticalQty)}</td><td class="num">${fmtQty(x.wasteQty)}</td><td class="num ${x.unexplainedQty > 0 ? 'low' : ''}">${fmtQty(x.unexplainedQty)}</td>
        <td class="num">${fmtMoney(x.actualCost)}</td></tr>`).join(''))}</div>`;
  el.querySelector('#v-period').addEventListener('change', e => { el.dataset.period = e.target.value; variance(el, ctx); });
  el.querySelector('#v-store')?.addEventListener('change', e => { el.dataset.store = e.target.value; variance(el, ctx); });
  el.querySelector('#v-close')?.addEventListener('click', async e => {
    if (!confirm(`結算 ${period.name}？結算後這一期的數字固定，費用也不能再修改。`)) return;
    const body = { periodStart: period.start };
    if (isOwner()) body.storeId = storeId;
    if ((await run(e.currentTarget, () => api('POST', '/api/period-closings', body), '已結算')).ok) variance(el, ctx);
  });
}

// ==================== 損益表與費用 ====================
function pnlTable(lines, withDetails = true) {
  const subtotal = new Set(['grossProfit', 'primeCost', 'controllableProfit', 'operatingProfit', 'fourWallEbitda', 'netProfit']);
  return `<div class="table-wrap"><table class="pnl"><thead><tr><th>科目</th><th class="num">金額</th><th class="num">占營業額</th><th class="num">目標</th></tr></thead><tbody>
    ${lines.map(l => `<tr class="${subtotal.has(l.key) ? 'subtotal' : ''}"><td>${esc(l.name)}</td><td class="num">${fmtMoney(l.amount)}</td>
      <td class="num ${l.overTarget ? 'low' : ''}">${fmtPct(l.percentOfSales)}</td><td class="num">${l.targetPercent == null ? '' : fmtPct(l.targetPercent)}${l.overTarget ? ' ⚠' : ''}</td></tr>
      ${withDetails && l.details ? l.details.filter(d => d.amount).map(d => `<tr class="detail"><td>${esc(d.name)}</td><td class="num">${fmtMoney(d.amount)}</td><td></td><td></td></tr>`).join('') : ''}`).join('')}
  </tbody></table></div>`;
}

async function pnl(el, ctx) {
  ctx.setSubtitle(`依美國餐飲業統一會計制度（USAR）；${scale().label}做到「${scale().pnlLabel}」`);
  const periods = await recentPeriods(6);
  const periodStart = el.dataset.period ?? periods[0]?.start;
  const period = periods.find(p => p.start === periodStart) ?? periods[0];
  const view = el.dataset.view ?? (isOwner() ? 'company' : String(state.me.storeId));
  const expenseStore = view === 'company' ? null : Number(view);
  const report = await api('GET', `/api/reports/profit-and-loss?periodStart=${period.start}${view === 'company' ? '' : `&storeId=${view}`}`);
  const expenses = await api('GET', `/api/expenses?periodStart=${period.start}${expenseStore ? `&storeId=${expenseStore}` : ''}`);
  let main = '';
  if (!report.ok) main = `<div class="callout danger">${esc(errorText(report))}</div>`;
  else if (view === 'company') {
    const c = report.data;
    main = `<div class="kpis">${kpi('公司利潤', fmtMoney(c.companyProfit), fmtPct(c.companyProfitPercent), c.companyProfit < 0 ? 'alert' : 'good')}
        ${kpi('總部費用', fmtMoney(c.headquartersOverhead), '四牆利潤之後才扣')}</div>
      <div class="card"><h3>全部門市合計 <span class="muted">${esc(c.periodName)}</span></h3>${pnlTable(c.totals, false)}</div>
      <div class="card"><h3>各門市</h3>${tableOrEmpty('<th>門市</th>' + c.totals.map(l => `<th class="num">${esc(l.name)}</th>`).join(''),
        c.stores.map(s => `<tr><td><a href="#/pnl" data-store-link="${s.storeId}">${esc(s.storeName)}</a></td>${c.totals.map(t => {
          const l = s.lines.find(x => x.key === t.key);   // 單店沒輸入人事的門市少了人事、主要成本兩行：依合計的欄位對齊
          return l ? `<td class="num ${l.overTarget ? 'low' : ''}">${fmtMoney(l.amount)}</td>` : '<td class="num muted">—</td>';
        }).join('')}</tr>`).join(''))}</div>`;
  } else {
    const s = report.data;
    main = `<div class="card"><h3>${esc(s.storeName)} <span class="muted">${esc(s.periodName)}${s.foodCostClosed ? '｜食材成本已結算' : ''}</span></h3>${pnlTable(s.lines)}</div>`;
  }
  const exp = expenses.ok ? expenses.data : null;
  const groups = exp ? [...new Set(exp.items.map(i => i.group))] : [];
  el.innerHTML = `<div class="row">
      <label>期間<select id="p-period">${periods.map(p => `<option value="${p.start}" ${p.start === period.start ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</select></label>
      ${isOwner() ? `<label>檢視<select id="p-view"><option value="company">公司合計（含總部費用）</option>${state.stores.map(st => `<option value="${st.storeId}" ${String(st.storeId) === view ? 'selected' : ''}>${esc(st.storeName)}</option>`).join('')}</select></label>` : ''}
    </div>
    <div class="grid grid-2"><div class="stack">${main}</div>
      <div class="card"><h3>${expenseStore ? '輸入本期費用' : '總部費用'} ${exp?.closed ? pill(['已結算', 'ok']) : ''}</h3>
        ${exp ? `<form id="expense-form" class="stack">${groups.map(g => `<h4>${esc(g)}</h4><div class="row">${exp.items.filter(i => i.group === g).map(i =>
          `<label>${esc(i.name)}<input type="number" min="0" step="1" name="${i.category}" value="${i.amount || ''}" ${exp.closed ? 'disabled' : ''}></label>`).join('')}</div>`).join('')}
          ${exp.closed ? '<p class="muted">已結算的期間不能修改</p>' : '<button class="btn btn-primary">儲存費用</button>'}</form>` : `<p class="muted">${esc(errorText(expenses))}</p>`}
        <p class="muted">人事與費用先手動輸入（之後可串接排班與薪資系統）。勞健保等隱形成本約為薪資的 18%～25%。</p></div></div>`;
  el.querySelector('#p-period').addEventListener('change', e => { el.dataset.period = e.target.value; pnl(el, ctx); });
  el.querySelector('#p-view')?.addEventListener('change', e => { el.dataset.view = e.target.value; pnl(el, ctx); });
  el.querySelectorAll('[data-store-link]').forEach(a => a.addEventListener('click', e => { e.preventDefault(); el.dataset.view = a.dataset.storeLink; pnl(el, ctx); }));
  el.querySelector('#expense-form')?.addEventListener('submit', async e => {
    e.preventDefault();
    const items = [...e.target.querySelectorAll('input')].map(i => ({ category: i.name, amount: Number(i.value || 0) }));
    const body = { periodStart: period.start, items };
    if (expenseStore) body.storeId = expenseStore;
    if ((await run(e.submitter, () => api('PUT', '/api/expenses', body), '已儲存費用')).ok) pnl(el, ctx);
  });
}

// ==================== 餐廳設定（老闆） ====================
async function settings(el, ctx) {
  ctx.setSubtitle('先選規模與業態，系統帶入建議值；每一項仍可以個別調整');
  const s = (await api('GET', '/api/settings')).data;
  const scaleDesc = {
    SingleStore: '老闆直接叫貨；損益到主要成本；不設盤點門檻',
    MultiStore: '數家門市；差異超過 2% 提醒；損益到門市淨利',
    Chain: '總部只定規則與核准；盤點與確認分開、差異 2% 要老闆；四牆利潤',
  };
  const typeDesc = { QuickService: '食材 29%、人事 27%｜大按鈕快速出餐', Beverage: '食材 22%、人事 27%｜出杯盤一次送出',
    FullService: '食材 30%、人事 30%｜依份數出餐', Buffet: '食材 38%、人事 22%｜備餐批次、盯損耗' };
  el.innerHTML = `
    <div class="card"><h3>餐廳規模</h3><div class="choice-grid">${Object.entries(SCALE).map(([k, v]) =>
      `<button class="choice ${s.scale === k ? 'active' : ''}" data-scale="${k}"><strong>${v.label}</strong><small>${scaleDesc[k]}</small></button>`).join('')}</div></div>
    <div class="card"><h3>業態 <span class="muted">決定成本目標與出餐畫面</span></h3><div class="choice-grid">${Object.entries(BUSINESS).map(([k, v]) =>
      `<button class="choice ${s.businessType === k ? 'active' : ''}" data-type="${k}"><strong>${v.label}</strong><small>${typeDesc[k]}</small></button>`).join('')}</div>
      <div class="row" style="margin-top:12px"><button class="btn btn-primary" id="apply-preset">套用建議值</button>
      <span class="muted">會重設：老闆可否叫貨、成本目標、盤點管控、差異提醒；不會改報表期間</span></div></div>
    <div class="card"><h3>個別調整 ${s.customizations.length ? pill([`已自訂 ${s.customizations.length} 項`, 'warn']) : pill(['都是建議值', 'ok'])}</h3>
      <form id="settings-form" class="stack"><div class="row">
        <label>食材成本率目標（%）<input name="targetFoodCostPercent" type="number" step="0.1" min="0" max="100" value="${s.targetFoodCostPercent}"></label>
        <label>人事成本率目標（%）<input name="targetLaborCostPercent" type="number" step="0.1" min="0" max="100" value="${s.targetLaborCostPercent}"></label>
        <label>盤點差異門檻（%，0＝不設）<input name="countVarianceApprovalPercent" type="number" step="0.1" min="0" max="100" value="${s.countVarianceApprovalPercent}"></label>
        <label>食材差異提醒（%，0＝不設）<input name="foodVarianceAlertPercent" type="number" step="0.1" min="0" max="100" value="${s.foodVarianceAlertPercent}"></label>
      </div><div class="row">
        <label style="flex-direction:row;align-items:center;gap:8px"><input type="checkbox" name="ownerCanCreatePurchaseOrders" ${s.ownerCanCreatePurchaseOrders ? 'checked' : ''}>老闆參與日常作業（叫貨、收貨、損耗、盤點）</label>
        <label style="flex-direction:row;align-items:center;gap:8px"><input type="checkbox" name="requireSeparateCountConfirmer" ${s.requireSeparateCountConfirmer ? 'checked' : ''}>盤點與確認分開</label>
        <label style="flex-direction:row;align-items:center;gap:8px"><input type="checkbox" name="requireFullCountToClose" ${s.requireFullCountToClose ? 'checked' : ''}>期末沒有全盤不能結算</label>
      </div><button class="btn btn-primary">儲存</button></form></div>`;
  let pickScale = s.scale, pickType = s.businessType;
  el.querySelectorAll('[data-scale]').forEach(b => b.addEventListener('click', () => { pickScale = b.dataset.scale; el.querySelectorAll('[data-scale]').forEach(x => x.classList.toggle('active', x === b)); }));
  el.querySelectorAll('[data-type]').forEach(b => b.addEventListener('click', () => { pickType = b.dataset.type; el.querySelectorAll('[data-type]').forEach(x => x.classList.toggle('active', x === b)); }));
  el.querySelector('#apply-preset').addEventListener('click', async e => {
    const r = await run(e.currentTarget, () => api('POST', '/api/settings/preset', { scale: pickScale, businessType: pickType }), '已套用建議值，畫面已切換');
    if (r.ok) { await ctx.refreshShell(); settings(el, ctx); }
  });
  el.querySelector('#settings-form').addEventListener('submit', async e => {
    e.preventDefault();
    const f = e.target;
    const body = {
      targetFoodCostPercent: Number(f.targetFoodCostPercent.value), targetLaborCostPercent: Number(f.targetLaborCostPercent.value),
      countVarianceApprovalPercent: Number(f.countVarianceApprovalPercent.value), foodVarianceAlertPercent: Number(f.foodVarianceAlertPercent.value),
      ownerCanCreatePurchaseOrders: f.ownerCanCreatePurchaseOrders.checked, requireSeparateCountConfirmer: f.requireSeparateCountConfirmer.checked,
      requireFullCountToClose: f.requireFullCountToClose.checked,
    };
    const r = await run(e.submitter, () => api('PUT', '/api/settings', body), '已儲存設定');
    if (r.ok) { await ctx.refreshShell(); settings(el, ctx); }
  });
}

export const PAGES = { home, serve, stock, orders, receive, waste, count, products, reports, variance, pnl, settings };
