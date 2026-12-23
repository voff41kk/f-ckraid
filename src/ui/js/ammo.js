// Ammo Chart, Cultist Circle Calculator & SVG Price History Modal (F*CK RAID v0.6.0)
import {
  state,
  escapeHtml,
  safeUrl,
  formatRub,
  postHost,
  saveSettingsNow,
  toast,
  playRadioPing,
} from './state.js';

let ammoCaliber = '';
let ammoSearch = '';
let ammoSort = 'pen';

// ---------------- 1. AMMO CHART ----------------
function armorPenRating(pen, armorClass) {
  const target = armorClass * 10;
  // Approximate EFT 1st-shot penetration chance & tactical tier 0..6
  const diff = pen - target;
  let score = 0;
  let chance = 0;
  if (diff >= 5) { score = 6; chance = Math.min(99, 92 + Math.round((diff - 5) * 0.8)); }
  else if (diff >= -1) { score = 5; chance = Math.round(78 + (diff + 1) * 2.3); }
  else if (diff >= -6) { score = 4; chance = Math.round(52 + (diff + 6) * 5); }
  else if (diff >= -11) { score = 3; chance = Math.round(28 + (diff + 11) * 4.5); }
  else if (diff >= -17) { score = 2; chance = Math.round(10 + (diff + 17) * 2.8); }
  else if (diff >= -23) { score = 1; chance = Math.round(2 + (diff + 23) * 1.2); }
  else { score = 0; chance = 0; }
  return { score, chance };
}

function cleanCaliber(cal) {
  return String(cal || '').replace(/^Caliber/i, '');
}

export function renderAmmo(container) {
  container.classList.remove('map-mode');
  const listAll = Array.isArray(state.ammo) ? state.ammo : [];
  const calibers = [...new Set(listAll.map((a) => cleanCaliber(a.cal)).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'en'));

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Таблица патронов</h1>
          <div class="page-sub">Баллистика и пробитие 1–6 классов брони · ${listAll.length} боеприпасов в базе</div>
        </div>
        <div class="ammo-legend">
          <span class="pen-cell pen-6">6</span><span class="ammo-leg-txt">Легко</span>
          <span class="pen-cell pen-4">4</span><span class="ammo-leg-txt">Средне</span>
          <span class="pen-cell pen-2">2</span><span class="ammo-leg-txt">Слабо</span>
          <span class="pen-cell pen-0">0</span><span class="ammo-leg-txt">Нет</span>
        </div>
      </div>

      ${listAll.length === 0 ? `
        <div class="card empty-state">
          <h3>База патронов ещё не загружена</h3>
          <p>Нажмите кнопку <b>«База»</b> в правом верхнем углу, чтобы скачать <code>ammo.json</code> с tarkov.dev.</p>
        </div>
      ` : `
        <div class="toolbar">
          <input class="input" id="am-search" placeholder="Поиск (M855A1, 7N40, ПП, БП, 5.45...)" value="${escapeHtml(ammoSearch)}" style="width:270px" />
          <select class="select" id="am-cal">
            <option value="">Все калибры (${calibers.length})</option>
            ${calibers.map((c) => `<option value="${escapeHtml(c)}" ${ammoCaliber === c ? 'selected' : ''}>${escapeHtml(c)}</option>`).join('')}
          </select>
          <select class="select" id="am-sort">
            <option value="pen" ${ammoSort === 'pen' ? 'selected' : ''}>Сорт: Пробитие</option>
            <option value="dmg" ${ammoSort === 'dmg' ? 'selected' : ''}>Сорт: Урон</option>
            <option value="armDmg" ${ammoSort === 'armDmg' ? 'selected' : ''}>Сорт: Урон броне</option>
            <option value="spd" ${ammoSort === 'spd' ? 'selected' : ''}>Сорт: Скорость</option>
            <option value="price" ${ammoSort === 'price' ? 'selected' : ''}>Сорт: Цена (₽/патр.)</option>
          </select>
          <span class="mono" id="am-count" style="font-size:11px;color:var(--text-dim);margin-left:auto"></span>
        </div>

        <div class="items-table-wrap">
          <table class="items-table ammo-table">
            <thead>
              <tr>
                <th>Патрон</th>
                <th>Урон</th>
                <th>Проб.</th>
                <th class="pen-th">1</th>
                <th class="pen-th">2</th>
                <th class="pen-th">3</th>
                <th class="pen-th">4</th>
                <th class="pen-th">5</th>
                <th class="pen-th">6</th>
                <th>Бр. ур.</th>
                <th>Скор.</th>
                <th>Кров./Клин</th>
                <th>Цена / Торг.</th>
              </tr>
            </thead>
            <tbody id="am-tbody"></tbody>
          </table>
        </div>
      `}
    </div>
  `;

  if (listAll.length === 0) return;

  const paint = () => {
    const tbody = document.getElementById('am-tbody');
    const countEl = document.getElementById('am-count');
    if (!tbody) return;
    const q = ammoSearch.trim().toLowerCase();
    const filtered = listAll
      .filter((a) => {
        if (ammoCaliber && cleanCaliber(a.cal) !== ammoCaliber) return false;
        if (!q) return true;
        return (a.n || '').toLowerCase().includes(q)
          || (a.sn || '').toLowerCase().includes(q)
          || (a.en || '').toLowerCase().includes(q)
          || cleanCaliber(a.cal).toLowerCase().includes(q);
      })
      .sort((a, b) => {
        if (ammoSort === 'price') {
          const pa = (a.bp > 0 && (a.p === 0 || a.bp < a.p)) ? a.bp : (a.p || 9999999);
          const pb = (b.bp > 0 && (b.p === 0 || b.bp < b.p)) ? b.bp : (b.p || 9999999);
          return pa - pb;
        }
        return (b[ammoSort] || 0) - (a[ammoSort] || 0) || (b.pen || 0) - (a.pen || 0);
      });

    if (countEl) countEl.textContent = filtered.length > 120 ? `Показано 120 из ${filtered.length}` : `Показано ${filtered.length}`;

    tbody.innerHTML = filtered.slice(0, 120).map((a) => {
      const iconSrc = safeUrl(a.ic);
      const calLabel = cleanCaliber(a.cal);
      const buyPrice = (a.bp > 0 && (a.p === 0 || a.bp < a.p)) ? a.bp : (a.p || a.bp || 0);
      const traderName = a.tr ? (state.tradersById[a.tr]?.name || a.tr) : '';
      const penCells = [1, 2, 3, 4, 5, 6].map((cls) => {
        const r = armorPenRating(a.pen || 0, cls);
        return `<td class="pen-td"><span class="pen-cell pen-${r.score}" title="Класс ${cls}: ~${r.chance}% шанс пробития 1-й пулей">${r.score}</span></td>`;
      }).join('');
      const hb = a.hb ? Math.round(a.hb * 100) : 0;
      const lb = a.lb ? Math.round(a.lb * 100) : 0;
      const mis = Math.max(a.mis || 0, a.fail || 0);
      const bleedParts = [];
      if (hb > 0) bleedParts.push(`<span class="ammo-stat-bad" title="Тяжёлое кровотечение">ТК ${hb}%</span>`);
      if (lb > 0) bleedParts.push(`<span class="ammo-stat-warn" title="Лёгкое кровотечение">ЛК ${lb}%</span>`);
      if (mis > 0) bleedParts.push(`<span class="ammo-stat-dim" title="Шанс осечки/клина">Клин ${(mis * 100).toFixed(1)}%</span>`);

      return `
        <tr>
          <td>
            <div class="item-cell">
              ${iconSrc ? `<img src="${escapeHtml(iconSrc)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:600;display:flex;align-items:center;gap:5px;flex-wrap:wrap">
                  <span>${escapeHtml(a.n || a.sn || a.id)}</span>
                  ${a.nf ? '<span class="tag danger">NO FLEA</span>' : ''}
                  ${a.trc ? '<span class="tag fir" title="Трассер">Тр.</span>' : ''}
                </div>
                <div class="mono" style="font-size:11.5px;color:var(--text-dim)">${escapeHtml(calLabel)}${a.sn ? ` · ${escapeHtml(a.sn)}` : ''}${a.acc ? ` · Точн ${a.acc > 0 ? '+' : ''}${a.acc}` : ''}${a.rec ? ` · Отд ${a.rec > 0 ? '+' : ''}${a.rec}` : ''}</div>
              </div>
            </div>
          </td>
          <td class="mono" style="font-weight:700">${a.dmg ?? '—'}</td>
          <td class="mono" style="color:var(--brass-strong);font-weight:700">${a.pen ?? '—'}</td>
          ${penCells}
          <td class="mono">${a.armDmg ?? '—'}%</td>
          <td class="mono" style="color:var(--text-muted)">${a.spd ? `${Math.round(a.spd)} м/с` : '—'}</td>
          <td class="mono" style="font-size:11.5px">${bleedParts.join(' · ') || '<span style="color:var(--text-dim)">—</span>'}</td>
          <td>
            <div class="mono" style="color:var(--brass-strong)">${buyPrice > 0 ? formatRub(buyPrice) : '—'}</div>
            <div style="font-size:11.5px;color:var(--text-dim)">${traderName ? `${escapeHtml(traderName)}${a.trLvl ? ` УЛ${a.trLvl}` : ''}` : (a.nf ? 'Только рейд/крафт' : 'Барахолка')}</div>
          </td>
        </tr>`;
    }).join('') || `<tr><td colspan="13" class="empty-state">Патроны не найдены</td></tr>`;
  };

  document.getElementById('am-search')?.addEventListener('input', (e) => { ammoSearch = e.target.value; paint(); });
  document.getElementById('am-cal')?.addEventListener('change', (e) => { ammoCaliber = e.target.value; paint(); });
  document.getElementById('am-sort')?.addEventListener('change', (e) => { ammoSort = e.target.value; paint(); });
  paint();
}

// ---------------- 2. CULTIST CIRCLE CALCULATOR ----------------
const CULTIST_SLOTS = 5;
const THRESH_RARE = 350001;
const THRESH_QUEST = 400000;
let cultistSlots = []; // itemId[]
let cultistAmulet = false;
let cultistSearch = '';
let cultistTimerHandle = null;

function getItemBasePrice(it) {
  if (!it) return 0;
  if (typeof it.bp0 === 'number' && it.bp0 > 0) return it.bp0;
  return 0;
}

function getItemBuyPrice(it) {
  if (!it) return 0;
  const p = it.p || 0;
  const bp = it.bp || 0;
  if (p > 0 && bp > 0) return Math.min(p, bp);
  return p || bp || 0;
}

function formatRemaining(endUtc) {
  if (!endUtc) return '';
  const ms = new Date(endUtc).getTime() - Date.now();
  if (Number.isNaN(ms)) return '';
  if (ms <= 0) return 'ГОТОВО!';
  const s = Math.floor(ms / 1000);
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const sec = s % 60;
  return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}:${String(sec).padStart(2, '0')}`;
}

export function renderCultistCircle(mount) {
  if (!mount) return;
  const itemsEntries = Object.entries(state.itemsById || {});
  const hasBp0 = itemsEntries.some(([, it]) => it && typeof it.bp0 === 'number' && it.bp0 > 0);

  const rawBaseSum = cultistSlots.reduce((acc, id) => acc + getItemBasePrice(state.itemsById[id]), 0);
  const buyCostSum = cultistSlots.reduce((acc, id) => acc + getItemBuyPrice(state.itemsById[id]), 0);
  const effectiveSum = Math.round(rawBaseSum * (cultistAmulet ? 1.15 : 1));
  const pct = Math.min(100, Math.round((effectiveSum / THRESH_QUEST) * 100));

  let tierLabel = 'Базовый пул (12 ч случайный лут)';
  let tierClass = 'tag';
  if (effectiveSum >= THRESH_QUEST) {
    tierLabel = '25% шанс 6 ч (квест / Убежище) · 75% — 14 ч (редкий)';
    tierClass = 'tag done';
  } else if (effectiveSum >= THRESH_RARE) {
    tierLabel = '14 ч · редкий / дорогой лут';
    tierClass = 'tag active';
  }

  const endUtc = state.settings.cultistEndUtc || '';
  const remText = formatRemaining(endUtc);

  mount.innerHTML = `
    <div class="settings-grid">
      <div class="card">
        <div class="card-title">
          <span>Круг сектантов · 5 слотов</span>
          <span class="${tierClass}">${effectiveSum >= THRESH_QUEST ? '400K+!' : effectiveSum >= THRESH_RARE ? '350K+!' : `${pct}%`}</span>
        </div>

        ${!hasBp0 ? `<div class="cultist-warn">В текущем кэше ещё нет поля <code>basePrice (bp0)</code>. Нажмите <b>«База»</b> в шапке для точного расчёта!</div>` : ''}

        <div class="cultist-slots">
          ${Array.from({ length: CULTIST_SLOTS }).map((_, i) => {
            const id = cultistSlots[i];
            const it = id ? state.itemsById[id] : null;
            const iconSrc = it ? safeUrl(it.ic) : '';
            const bp0 = getItemBasePrice(it);
            return `
              <div class="cultist-slot ${it ? 'filled' : ''}" data-rm-slot="${i}">
                ${it ? `
                  ${iconSrc ? `<img src="${escapeHtml(iconSrc)}" alt="" onerror="this.style.visibility='hidden'" />` : ''}
                  <div class="cultist-slot-name">${escapeHtml(it.s || it.n)}</div>
                  <div class="mono" style="font-size:11.5px;color:var(--brass-strong)">${bp0 > 0 ? formatRub(bp0) : 'нет bp0'}</div>
                  <span class="cultist-slot-x" title="Убрать">×</span>
                ` : `<span style="color:var(--text-dim);font-size:11px">Слот ${i + 1}</span>`}
              </div>`;
          }).join('')}
        </div>

        <div class="cultist-summary">
          <div>
            <div style="font-size:11px;color:var(--text-muted)">Сумма basePrice${cultistAmulet ? ' × 1.15 (амулет)' : ''}</div>
            <div class="mono" style="font-size:20px;font-weight:700;color:var(--brass-strong)">${effectiveSum.toLocaleString('ru-RU')} ₽</div>
            <div style="font-size:11px;color:var(--text-muted);margin-top:2px">${escapeHtml(tierLabel)}</div>
          </div>
          <div style="text-align:right">
            <div style="font-size:11px;color:var(--text-muted)">Примерная цена покупки</div>
            <div class="mono" style="font-size:14px;color:var(--text)">${buyCostSum > 0 ? formatRub(buyCostSum) : '—'}</div>
            <div class="mono" style="font-size:11.5px;color:var(--text-dim)">Коэфф.: ${buyCostSum > 0 ? (effectiveSum / buyCostSum).toFixed(2) + '×' : '—'}</div>
          </div>
        </div>

        <div class="cultist-bar-wrap">
          <div class="cultist-bar-fill" style="width:${pct}%"></div>
          <div class="cultist-bar-mark" style="left:${Math.round((THRESH_RARE / THRESH_QUEST) * 100)}%" title="350 001 ₽ (14 ч)"></div>
        </div>
        <div style="display:flex;justify-content:space-between;font-size:11.5px;color:var(--text-dim);margin-bottom:10px" class="mono">
          <span>0 ₽</span><span>350 001 ₽ (14 ч)</span><span>400 000 ₽ (25% 6 ч)</span>
        </div>

        <label class="check-row" style="margin-bottom:8px;cursor:pointer">
          <input type="checkbox" id="cc-amulet" ${cultistAmulet ? 'checked' : ''} />
          <span>Священный амулет (+15% к basePrice жертв)</span>
        </label>

        <div style="display:flex;gap:8px;flex-wrap:wrap">
          <button class="btn primary" id="cc-autopick">Подобрать дешёвые жертвы</button>
          <button class="btn" id="cc-clear">Очистить слоты</button>
        </div>

        <div class="cultist-timer-box">
          <div class="card-title" style="margin-bottom:6px">
            <span>Таймер круга</span>
            <span class="mono" id="cc-timer-val" style="color:${remText === 'ГОТОВО!' ? '#6ad48a' : 'var(--brass-strong)'}">${remText || 'Не запущен'}</span>
          </div>
          <div style="display:flex;gap:6px;flex-wrap:wrap">
            <button class="btn sm" data-cc-timer="6">Старт 6 ч (квест)</button>
            <button class="btn sm" data-cc-timer="14">Старт 14 ч (редкий)</button>
            <button class="btn sm" data-cc-timer="12">Старт 12 ч</button>
            ${endUtc ? `<button class="btn sm danger" id="cc-timer-stop">Сброс</button>` : ''}
          </div>
          ${state.settings.cultistMode ? `<div style="font-size:11.5px;color:var(--text-dim);margin-top:4px">Режим: ${escapeHtml(state.settings.cultistMode)}</div>` : ''}
        </div>
      </div>

      <div class="card">
        <div class="card-title"><span>Добавить предмет</span></div>
        <input class="input" id="cc-search" placeholder="Поиск (SSD, SAS, Diary, Slim Diary, VPX...)" value="${escapeHtml(cultistSearch)}" style="width:100%;margin-bottom:8px" />
        <div class="cultist-item-list" id="cc-item-list"></div>
      </div>
    </div>
  `;

  const paintItems = () => {
    const box = document.getElementById('cc-item-list');
    if (!box) return;
    const q = cultistSearch.trim().toLowerCase();
    const list = itemsEntries
      .map(([id, it]) => ({ id, ...it, bp0: getItemBasePrice(it), buy: getItemBuyPrice(it) }))
      .filter((it) => it.bp0 > 0)
      .filter((it) => !q || (it.n || '').toLowerCase().includes(q) || (it.s || '').toLowerCase().includes(q))
      .sort((a, b) => {
        if (!q) {
          const ra = a.buy > 0 ? a.bp0 / a.buy : 0;
          const rb = b.buy > 0 ? b.bp0 / b.buy : 0;
          return rb - ra;
        }
        return b.bp0 - a.bp0;
      })
      .slice(0, 60);

    box.innerHTML = list.map((it) => {
      const iconSrc = safeUrl(it.ic);
      const ratio = it.buy > 0 ? (it.bp0 / it.buy) : 0;
      return `
        <div class="cultist-item-row" data-add-cc="${escapeHtml(it.id)}">
          ${iconSrc ? `<img src="${escapeHtml(iconSrc)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
          <div style="flex:1;min-width:0">
            <div style="font-weight:600;font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${escapeHtml(it.n)}</div>
            <div class="mono" style="font-size:11.5px;color:var(--text-dim)">bp0: ${formatRub(it.bp0)} · Покупка: ${it.buy > 0 ? formatRub(it.buy) : '—'}</div>
          </div>
          <span class="tag ${ratio >= 1.8 ? 'done' : ratio >= 1.2 ? 'active' : ''}">${ratio > 0 ? ratio.toFixed(2) + '×' : '—'}</span>
        </div>`;
    }).join('') || `<div class="empty-state" style="padding:18px">Нет предметов с заполненным basePrice (bp0)</div>`;

    box.querySelectorAll('[data-add-cc]').forEach((row) => {
      row.addEventListener('click', () => {
        if (cultistSlots.length >= CULTIST_SLOTS) {
          toast('Все 5 слотов уже заполнены', 'warn', 1800);
          return;
        }
        cultistSlots.push(row.dataset.addCc);
        renderCultistCircle(mount);
      });
    });
  };

  document.getElementById('cc-search')?.addEventListener('input', (e) => { cultistSearch = e.target.value; paintItems(); });
  document.getElementById('cc-amulet')?.addEventListener('change', (e) => { cultistAmulet = e.target.checked; renderCultistCircle(mount); });
  document.getElementById('cc-clear')?.addEventListener('click', () => { cultistSlots = []; renderCultistCircle(mount); });

  mount.querySelectorAll('[data-rm-slot]').forEach((el) => {
    el.addEventListener('click', () => {
      const idx = Number(el.dataset.rmSlot);
      if (idx >= 0 && idx < cultistSlots.length) {
        cultistSlots.splice(idx, 1);
        renderCultistCircle(mount);
      }
    });
  });

  document.getElementById('cc-autopick')?.addEventListener('click', () => {
    const mult = cultistAmulet ? 1.15 : 1;
    const targetRaw = Math.ceil(THRESH_QUEST / mult);
    const candidates = itemsEntries
      .map(([id, it]) => ({ id, bp0: getItemBasePrice(it), buy: getItemBuyPrice(it), nf: !!it.nf }))
      .filter((x) => x.bp0 > 0 && x.buy > 0 && !x.nf)
      .sort((a, b) => (b.bp0 / b.buy) - (a.bp0 / a.buy));

    if (candidates.length === 0) {
      toast('Нет предметов с basePrice и ценой барахолки. Обновите «Базу».', 'warn', 2800);
      return;
    }

    // Pick best-value combination of up to 5 items reaching targetRaw at minimum total buy cost
    const pool = candidates.slice(0, 60);
    let bestCombo = null;
    let bestCost = Infinity;

    // Strategy 1: greedy fill high bp0 items >= targetRaw/5 with best ratio
    const useful = pool.filter((x) => x.bp0 >= targetRaw / 6).sort((a, b) => a.buy - b.buy);
    for (const c of useful.slice(0, 20)) {
      const need = Math.ceil(targetRaw / c.bp0);
      if (need >= 1 && need <= 5) {
        const cost = need * c.buy;
        if (cost < bestCost) {
          bestCost = cost;
          bestCombo = Array(need).fill(c.id);
        }
      }
    }

    // Strategy 2: pair/mix of top value items (2..5 items)
    const topVal = candidates.filter((x) => x.bp0 >= 30000).slice(0, 25);
    let gSlots = [];
    let gSum = 0;
    let gCost = 0;
    for (let step = 0; step < 5 && gSum < targetRaw; step++) {
      const remain = targetRaw - gSum;
      const slotsLeft = 5 - step;
      const pick = topVal
        .filter((x) => x.bp0 * slotsLeft >= remain)
        .sort((a, b) => a.buy - b.buy || b.bp0 - a.bp0)[0];
      if (!pick) break;
      gSlots.push(pick.id);
      gSum += pick.bp0;
      gCost += pick.buy;
    }
    if (gSum >= targetRaw && gCost < bestCost) {
      bestCombo = gSlots;
      bestCost = gCost;
    }

    if (bestCombo && bestCombo.length > 0) {
      cultistSlots = bestCombo;
      toast(`Подобрано ${bestCombo.length} предм. ≈ ${formatRub(bestCost)}`, 'ok', 2800);
      renderCultistCircle(mount);
    } else {
      toast('Не удалось подобрать комбинацию до 400 000 ₽', 'warn', 2600);
    }
  });

  mount.querySelectorAll('[data-cc-timer]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const hours = Number(btn.dataset.ccTimer);
      state.settings.cultistEndUtc = new Date(Date.now() + hours * 3600 * 1000).toISOString();
      state.settings.cultistMode = `${hours} ч · ${hours === 6 ? 'квест / Убежище' : hours === 14 ? 'редкий лут' : 'базовый пул'}`;
      saveSettingsNow();
      playRadioPing(740);
      toast(`Таймер Круга сектантов запущен на ${hours} ч`, 'ok', 2400);
      renderCultistCircle(mount);
    });
  });

  document.getElementById('cc-timer-stop')?.addEventListener('click', () => {
    state.settings.cultistEndUtc = '';
    state.settings.cultistMode = '';
    saveSettingsNow();
    renderCultistCircle(mount);
  });

  if (cultistTimerHandle) { clearInterval(cultistTimerHandle); cultistTimerHandle = null; }
  if (state.settings.cultistEndUtc) {
    cultistTimerHandle = setInterval(() => {
      const el = document.getElementById('cc-timer-val');
      if (!el) { clearInterval(cultistTimerHandle); cultistTimerHandle = null; return; }
      const txt = formatRemaining(state.settings.cultistEndUtc);
      el.textContent = txt || 'Не запущен';
      if (txt === 'ГОТОВО!') el.style.color = '#6ad48a';
    }, 1000);
  }

  paintItems();
}

// ---------------- 3. SVG PRICE HISTORY MODAL ----------------
let activePriceItemId = '';
let activePriceRange = 30; // 7 | 30

function buildPriceSvgChart(points, days) {
  if (!Array.isArray(points) || points.length === 0) {
    return `<div class="empty-state" style="padding:22px">Нет исторических точек цены за этот период.</div>`;
  }
  const cutoff = Date.now() - days * 24 * 3600 * 1000;
  const normalized = points
    .map((pt) => {
      const ts = pt.timestamp ?? pt.ts ?? pt.time ?? 0;
      const tMs = typeof ts === 'string' ? Date.parse(ts) : (ts < 1e12 ? ts * 1000 : ts);
      const price = Number(pt.price ?? pt.p ?? pt.priceMin ?? 0);
      return { t: tMs, p: price };
    })
    .filter((x) => Number.isFinite(x.t) && x.t >= cutoff && x.p > 0)
    .sort((a, b) => a.t - b.t);

  const arr = normalized.length >= 2 ? normalized : points
    .map((pt) => {
      const ts = pt.timestamp ?? pt.ts ?? pt.time ?? 0;
      const tMs = typeof ts === 'string' ? Date.parse(ts) : (ts < 1e12 ? ts * 1000 : ts);
      return { t: tMs, p: Number(pt.price ?? pt.p ?? pt.priceMin ?? 0) };
    })
    .filter((x) => Number.isFinite(x.t) && x.p > 0)
    .sort((a, b) => a.t - b.t);

  if (arr.length === 0) {
    return `<div class="empty-state" style="padding:22px">Нет данных за последние ${days} дн.</div>`;
  }

  const W = 540;
  const H = 200;
  const PL = 64;
  const PR = 18;
  const PT = 16;
  const PB = 28;
  const cw = W - PL - PR;
  const ch = H - PT - PB;

  const minP = Math.min(...arr.map((x) => x.p));
  const maxP = Math.max(...arr.map((x) => x.p));
  const avgP = arr.reduce((s, x) => s + x.p, 0) / arr.length;
  const spanP = Math.max(1, maxP - minP);
  const minT = arr[0].t;
  const maxT = arr[arr.length - 1].t;
  const spanT = Math.max(1, maxT - minT);

  const px = (t) => PL + ((t - minT) / spanT) * cw;
  const py = (p) => PT + ch - ((p - minP) / spanP) * ch;

  const linePath = arr.map((pt, i) => `${i === 0 ? 'M' : 'L'}${px(pt.t).toFixed(1)},${py(pt.p).toFixed(1)}`).join(' ');
  const areaPath = `${linePath} L${px(arr[arr.length - 1].t).toFixed(1)},${(PT + ch).toFixed(1)} L${px(arr[0].t).toFixed(1)},${(PT + ch).toFixed(1)} Z`;

  const gridLines = [0, 0.5, 1].map((f) => {
    const val = Math.round(minP + spanP * f);
    const y = py(val).toFixed(1);
    return `
      <line x1="${PL}" y1="${y}" x2="${W - PR}" y2="${y}" stroke="currentColor" stroke-opacity="0.14" stroke-dasharray="3 3" />
      <text x="${PL - 6}" y="${Number(y) + 3}" text-anchor="end" font-size="11.5" fill="currentColor" opacity="0.65">${val.toLocaleString('ru-RU')}</text>`;
  }).join('');

  const avgY = py(avgP).toFixed(1);
  const dStart = new Date(minT).toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit' });
  const dEnd = new Date(maxT).toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit' });

  const step = Math.max(1, Math.floor(arr.length / 24));
  const dots = arr.filter((_, i) => i % step === 0 || i === arr.length - 1).map((pt) => {
    const dt = new Date(pt.t).toLocaleString('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
    return `<circle cx="${px(pt.t).toFixed(1)}" cy="${py(pt.p).toFixed(1)}" r="2.8" fill="var(--accent-strong)"><title>${escapeHtml(dt)}: ${formatRub(pt.p)}</title></circle>`;
  }).join('');

  return `
    <div class="price-chart-stats">
      <div><span>Мин.</span><b class="mono">${formatRub(minP)}</b></div>
      <div><span>Средняя</span><b class="mono" style="color:var(--brass-strong)">${formatRub(Math.round(avgP))}</b></div>
      <div><span>Макс.</span><b class="mono">${formatRub(maxP)}</b></div>
      <div><span>Точек</span><b class="mono">${arr.length}</b></div>
    </div>
    <svg class="price-chart-svg" viewBox="0 0 ${W} ${H}" preserveAspectRatio="none">
      <defs>
        <linearGradient id="rcPriceGrad" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stop-color="var(--accent)" stop-opacity="0.38" />
          <stop offset="100%" stop-color="var(--accent)" stop-opacity="0.02" />
        </linearGradient>
      </defs>
      ${gridLines}
      <line x1="${PL}" y1="${avgY}" x2="${W - PR}" y2="${avgY}" stroke="var(--ok)" stroke-opacity="0.7" stroke-dasharray="5 4" />
      <path d="${areaPath}" fill="url(#rcPriceGrad)" />
      <path d="${linePath}" fill="none" stroke="var(--accent-strong)" stroke-width="2" stroke-linejoin="round" stroke-linecap="round" />
      ${dots}
      <text x="${PL}" y="${H - 8}" font-size="11.5" fill="currentColor" opacity="0.65">${escapeHtml(dStart)}</text>
      <text x="${W - PR}" y="${H - 8}" text-anchor="end" font-size="11.5" fill="currentColor" opacity="0.65">${escapeHtml(dEnd)}</text>
    </svg>
  `;
}

function paintPriceModalBody() {
  const body = document.getElementById('price-modal-body');
  if (!body) return;
  const cached = state.priceHistoryCache[activePriceItemId];
  if (!cached) {
    body.innerHTML = `<div class="empty-state" style="padding:26px">Загружаю историю цен с tarkov.dev...</div>`;
    return;
  }
  if (!cached.ok) {
    body.innerHTML = `<div class="empty-state" style="padding:22px;color:var(--danger)">Не удалось загрузить историю: ${escapeHtml(cached.error || 'ошибка сети')}</div>`;
    return;
  }
  body.innerHTML = buildPriceSvgChart(cached.points, activePriceRange);
}

export function openPriceHistoryModal(itemId) {
  const it = state.itemsById[itemId];
  if (!it) return;
  activePriceItemId = itemId;
  activePriceRange = 30;

  let modal = document.getElementById('price-history-modal');
  if (!modal) {
    modal = document.createElement('div');
    modal.id = 'price-history-modal';
    modal.className = 'modal-backdrop hidden';
    modal.innerHTML = `
      <div class="cmd-dialog" style="width:620px;max-width:94vw;padding:16px">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:10px">
          <div>
            <div id="price-modal-title" style="font-weight:700;font-size:15px;color:var(--brass-strong)"></div>
            <div id="price-modal-sub" class="mono" style="font-size:11.5px;color:var(--text-muted)"></div>
          </div>
          <div style="display:flex;gap:6px;align-items:center">
            <div class="pill-tabs" id="price-range-tabs">
              <button class="pill-tab" data-days="7">7 дн.</button>
              <button class="pill-tab active" data-days="30">30 дн.</button>
            </div>
            <button class="btn sm" id="price-modal-close">×</button>
          </div>
        </div>
        <div id="price-modal-body"></div>
      </div>
    `;
    document.body.appendChild(modal);
    modal.addEventListener('click', (e) => {
      if (e.target.id === 'price-history-modal') modal.classList.add('hidden');
    });
    modal.querySelector('#price-modal-close').addEventListener('click', () => modal.classList.add('hidden'));
    modal.querySelectorAll('#price-range-tabs button').forEach((btn) => {
      btn.addEventListener('click', () => {
        activePriceRange = Number(btn.dataset.days);
        modal.querySelectorAll('#price-range-tabs button').forEach((b) => b.classList.toggle('active', b === btn));
        paintPriceModalBody();
      });
    });
  }

  document.getElementById('price-modal-title').textContent = it.n || itemId;
  const parts = [];
  if (it.p > 0) parts.push(`Барахолка: ${formatRub(it.p)}`);
  if (it.t > 0) parts.push(`Торг.: ${formatRub(it.t)}`);
  if (it.bp0 > 0) parts.push(`Base price: ${formatRub(it.bp0)}`);
  if (it.nf) parts.push('NO FLEA');
  if (typeof it.oc === 'number') parts.push(`Лотов: ${it.oc}`);
  document.getElementById('price-modal-sub').textContent = parts.join(' · ');

  modal.querySelectorAll('#price-range-tabs button').forEach((b) => {
    b.classList.toggle('active', Number(b.dataset.days) === activePriceRange);
  });

  modal.classList.remove('hidden');

  const cached = state.priceHistoryCache[itemId];
  const fresh = cached && Date.now() - (cached.ts || 0) < 5 * 60 * 1000;
  if (!fresh) {
    delete state.priceHistoryCache[itemId];
    paintPriceModalBody();
    postHost('fetchPrices', { itemId });
  } else {
    paintPriceModalBody();
  }
}

export function updatePriceHistoryModal(msg) {
  if (!msg || !msg.itemId) return;
  state.priceHistoryCache[msg.itemId] = {
    ok: !!msg.ok,
    points: Array.isArray(msg.points) ? msg.points : [],
    error: msg.error || '',
    ts: Date.now(),
  };
  const modal = document.getElementById('price-history-modal');
  if (modal && !modal.classList.contains('hidden') && activePriceItemId === msg.itemId) {
    paintPriceModalBody();
  }
}
