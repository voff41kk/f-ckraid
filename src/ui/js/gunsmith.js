import {
  state,
  escapeHtml,
  safeUrl,
  formatRub,
  getTaskStatus,
  setTaskStatus,
  scheduleSaveProgress,
  postHost,
  toast,
  copyText,
} from './state.js';

let gsTab = 'quests'; // quests | builder
let selectedWeaponId = '';
let equipped = {}; // slotKey (path) -> modId
let activeSlotKey = '';
let activeSlotDef = null;
let modSearch = '';
let weaponSearch = '';
let compareBaseline = null; // { weaponId, label, stats }
let stockStatsCache = {};

// Gunsmith quest screenshot viewer state
let gsGuides = null;
let gsGuidesLoading = false;
let selectedQuestId = '';
let gsQuestFilter = 'all'; // all | named | master | todo
let gsShotMode = 'both'; // modding | inspect | both
let gsActiveGunIdx = 0; // for multi-gun quests (Master 8, Master 12)

const SLOT_LABELS = {
  mod_pistol_grip: 'Пист. рукоятка',
  mod_magazine: 'Магазин',
  mod_reciever: 'Ресивер / Верх',
  mod_receiver: 'Ресивер / Верх',
  mod_stock: 'Приклад / Труба',
  mod_stock_000: 'Тыльник / Модуль',
  mod_stock_001: 'Адаптер приклада',
  mod_stock_002: 'Приклад (доп.)',
  mod_stock_akms: 'Приклад АКМС',
  mod_barrel: 'Ствол',
  mod_handguard: 'Цевьё',
  mod_muzzle: 'Дульное устр.',
  mod_muzzle_000: 'Дульное / ДТК',
  mod_muzzle_001: 'Глушитель / Насадка',
  mod_sight_rear: 'Целик',
  mod_sight_front: 'Мушка',
  mod_scope: 'Прицел / Планка',
  mod_scope_000: 'Прицел 1',
  mod_scope_001: 'Прицел 2',
  mod_scope_002: 'Прицел (верхний)',
  mod_gas_block: 'Газ. блок',
  mod_charge: 'Рукоятка взвода',
  mod_foregrip: 'Передняя рукоять',
  mod_tactical: 'Такт. блок / ЛЦУ',
  mod_tactical_000: 'Такт. слот 1',
  mod_tactical_001: 'Такт. слот 2',
  mod_tactical_002: 'Такт. слот 3',
  mod_tactical_003: 'Такт. слот 4',
  mod_mount: 'Крепление',
  mod_mount_000: 'Планка 1',
  mod_mount_001: 'Планка 2',
  mod_mount_002: 'Планка 3',
  mod_mount_003: 'Планка 4',
  mod_mount_004: 'Планка 5',
  mod_mount_005: 'Планка 6',
  mod_bipod: 'Сошки',
  mod_launcher: 'Подствольник',
  mod_flashlight: 'Фонарь',
  mod_nvg: 'ПНВ / Тепловизор',
  mod_ubgl: 'Подствол. гранатомёт',
  mod_silencer: 'Глушитель',
  mod_catch: 'Затворная задержка',
  mod_trigger: 'УСМ',
  mod_hammer: 'Курок',
  mod_cylinder: 'Барабан',
  mod_choke: 'Чок / Насадка',
  mod_rails: 'Направляющие',
  mod_rail: 'Планка',
  mod_adapter: 'Переходник',
  mod_buttpad: 'Затыльник',
  mod_cheek: 'Щёчка приклада',
};

function slotLabel(id) {
  return SLOT_LABELS[id] || String(id || '').replace(/^mod_/, '').replace(/_/g, ' ');
}

function pluralRu(n, one, few, many) {
  const m100 = Math.abs(n) % 100;
  const m10 = m100 % 10;
  if (m100 > 10 && m100 < 20) return many;
  if (m10 > 1 && m10 < 5) return few;
  if (m10 === 1) return one;
  return many;
}

export function resetGunsmithCache() {
  stockStatsCache = {};
}

async function ensureGuidesLoaded() {
  if (gsGuides) return gsGuides;
  if (gsGuidesLoading) return null;
  gsGuidesLoading = true;
  try {
    const r = await fetch('./data/gunsmith-guides.json');
    gsGuides = r.ok ? await r.json() : {};
  } catch (e) {
    console.warn('gunsmith-guides load failed:', e);
    gsGuides = {};
  } finally {
    gsGuidesLoading = false;
  }
  return gsGuides;
}

function getWeaponDb() {
  return state.weaponsDb || { weapons: {}, mods: {} };
}

function bestUnitPrice(item) {
  if (!item) return 0;
  const flea = item.p || 0;
  const trader = item.bp || 0;
  if (trader > 0 && (flea === 0 || trader < flea)) return trader;
  return flea || trader || 0;
}

function findCheaperBarter(itemId, directPrice) {
  if (!itemId || !directPrice || directPrice <= 0) return null;
  const barters = Array.isArray(state.barters) ? state.barters : [];
  let best = null;
  for (const b of barters) {
    if (!b?.off || b.off.id !== itemId || (b.off.c || 1) < 1) continue;
    let cost = 0;
    let unknown = false;
    for (const r of b.req || []) {
      const rit = state.itemsById[r.id];
      const u = bestUnitPrice(rit);
      if (u <= 0) { unknown = true; break; }
      cost += u * (r.c || 1);
    }
    if (unknown || cost <= 0) continue;
    const perUnit = Math.round(cost / (b.off.c || 1));
    const save = directPrice - perUnit;
    if (save > 500 && (!best || save > best.save)) {
      best = {
        save,
        perUnit,
        trader: state.tradersById[b.tr]?.name || b.tr || 'Торговец',
        lvl: b.lvl || 1,
      };
    }
  }
  return best;
}

function loadDefaultBuild(weapon) {
  equipped = {};
  if (!weapon) return;
  const db = getWeaponDb();
  const defPool = new Set(weapon.def || []);

  const assignSlots = (slots, pathPrefix) => {
    for (const sl of slots || []) {
      const key = `${pathPrefix}/${sl.id}`;
      const match = [...defPool].find((id) => isCompatible(id, sl, db.mods));
      if (match) {
        equipped[key] = match;
        defPool.delete(match);
        const mod = db.mods[match];
        if (mod?.slots?.length) assignSlots(mod.slots, key);
      }
    }
  };
  assignSlots(weapon.slots, 'root');
}

function isCompatible(modId, slot, modsMap) {
  const m = modsMap[modId];
  if (!m) return false;
  if (slot.ei?.includes(modId)) return false;
  if (slot.ec?.some((c) => m.cats?.includes(c))) return false;
  if (slot.ai?.includes(modId)) return true;
  if (slot.ac?.some((c) => m.cats?.includes(c))) return true;
  return false;
}

function computeStats(weapon, eqMap) {
  const db = getWeaponDb();
  let ergo = weapon.ergo || 0;
  let recPct = 0;
  let weight = weapon.wt || 0;
  let velPct = 0;
  let totalFlea = weapon.p || 0;
  let totalBest = bestUnitPrice(weapon);
  const parts = [];

  const seen = new Set();
  for (const modId of Object.values(eqMap)) {
    if (!modId || seen.has(modId)) continue;
    seen.add(modId);
    const m = db.mods[modId];
    if (!m) continue;
    ergo += m.ergo || 0;
    recPct += m.rec || 0;
    weight += m.wt || 0;
    velPct += m.vel || 0;
    const flea = m.p || 0;
    const best = bestUnitPrice(m);
    const isTrader = m.bp > 0 && (flea === 0 || m.bp < flea);
    const source = isTrader ? (state.tradersById[m.bt]?.name || 'Торговец') : 'Барахолка';
    const barter = findCheaperBarter(m.id, best);
    totalFlea += flea;
    totalBest += best;
    parts.push({ ...m, bestPrice: best, source, barter });
  }

  const mult = Math.max(0.15, 1 + recPct / 100);
  return {
    ergo: Math.max(0, Math.round(ergo)),
    rv: Math.round((weapon.rv || 0) * mult),
    rh: Math.round((weapon.rh || 0) * mult),
    recPct: Math.round(recPct * 10) / 10,
    weight: Math.round(weight * 100) / 100,
    velPct: Math.round(velPct * 10) / 10,
    totalFlea,
    totalBest,
    parts,
  };
}

function getStockStats(weapon) {
  if (stockStatsCache[weapon.id]) return stockStatsCache[weapon.id];
  const savedEq = { ...equipped };
  loadDefaultBuild(weapon);
  const st = computeStats(weapon, equipped);
  equipped = savedEq;
  stockStatsCache[weapon.id] = st;
  return st;
}

function encodePresetCode(weaponId, eqMap, name) {
  const payload = { w: weaponId, e: eqMap, n: name || '' };
  return 'GS1:' + btoa(unescape(encodeURIComponent(JSON.stringify(payload))));
}

function decodePresetCode(raw) {
  if (!raw || !raw.startsWith('GS1:')) return null;
  try {
    const obj = JSON.parse(decodeURIComponent(escape(atob(raw.slice(4)))));
    if (!obj || typeof obj.w !== 'string' || !obj.e || typeof obj.e !== 'object') return null;
    return obj;
  } catch {
    return null;
  }
}

function getSortedGunsmithQuests() {
  const namedOrder = [
    'MP-133', 'МР-133', 'AKS-74U', 'АКС-74У', 'HK MP5', 'М4A1', 'M4A1',
    'AKS-74N', 'АКС-74Н', 'AK-105', 'АК-105', 'AKM', 'АКМ', 'M870',
    'MPX', 'Вал', 'VAL', 'ОП-СКС', 'OP-SKS', 'Vector', 'P226R',
  ];
  const rank = (t) => {
    const isMaster = /мастер|master/i.test(t.name);
    if (isMaster) {
      const m = t.name.match(/(\d+)/);
      return 100 + (m ? Number(m[1]) : 99);
    }
    const idx = namedOrder.findIndex((k) => t.name.toLowerCase().includes(k.toLowerCase()));
    return idx >= 0 ? idx : 50 + (t.minLvl || 0);
  };
  return Object.values(state.tasksById)
    .filter((t) => /оружейник|gunsmith/i.test(t.name))
    .sort((a, b) => rank(a) - rank(b) || a.name.localeCompare(b.name, 'ru'));
}

function groupGuideImagesByGun(guide) {
  const imgs = Array.isArray(guide?.images) ? guide.images : [];
  if (imgs.length === 0) return [];
  const hintParts = String(guide?.weaponHint || '').split(/[,/]/).map((s) => s.trim()).filter(Boolean);
  const wIds = Array.isArray(guide?.weaponIds) ? guide.weaponIds : [];
  const groups = [];
  for (let i = 0; i < imgs.length; i += 2) {
    const gIdx = Math.floor(i / 2);
    const pair = imgs.slice(i, i + 2);
    const modding = pair.find((x) => x.kind === 'modding') || pair[0];
    const inspect = pair.find((x) => x.kind === 'inspect') || (pair.length > 1 ? pair[1] : null);
    groups.push({
      label: hintParts[gIdx] || guide?.weaponHint || `Сборка ${gIdx + 1}`,
      weaponId: wIds[gIdx] || wIds[0] || '',
      modding,
      inspect,
    });
  }
  return groups;
}

function findGuidesForWeapon(weaponId) {
  if (!gsGuides || !weaponId) return [];
  return Object.values(gsGuides).filter((g) => Array.isArray(g.weaponIds) && g.weaponIds.includes(weaponId));
}

export function renderGunsmith(container) {
  container.classList.remove('map-mode');
  const db = getWeaponDb();
  const weaponList = Object.values(db.weapons || {}).sort((a, b) => a.n.localeCompare(b.n, 'ru'));

  if ((!selectedWeaponId || !db.weapons?.[selectedWeaponId]) && weaponList.length > 0) {
    const m4 = weaponList.find((w) => w.id === '5447a9cd4bdc2dbd208b4567') || weaponList[0];
    selectedWeaponId = m4.id;
    loadDefaultBuild(m4);
  }

  const wCount = weaponList.length;
  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Оружейник и сборки</h1>
          <div class="page-sub">Скриншоты всех 26 квестов · Конструктор модов · ${wCount} ${pluralRu(wCount, 'ствол', 'ствола', 'стволов')}</div>
        </div>
        <div class="pill-tabs" id="gs-tabs">
          <button class="pill-tab ${gsTab === 'quests' ? 'active' : ''}" data-t="quests">Квесты Оружейника (26)</button>
          <button class="pill-tab ${gsTab === 'builder' ? 'active' : ''}" data-t="builder">Конструктор сборок</button>
        </div>
      </div>
      <div id="gs-body"></div>
    </div>
  `;

  const paintBody = () => {
    const body = document.getElementById('gs-body');
    if (!body) return;
    if (gsTab === 'quests') renderGunsmithQuests(body, db, weaponList, paintBody);
    else renderBuilder(body, weaponList, db, paintBody);
  };

  container.querySelectorAll('#gs-tabs button').forEach((b) => {
    b.addEventListener('click', () => {
      gsTab = b.dataset.t;
      container.querySelectorAll('#gs-tabs button').forEach((x) => x.classList.toggle('active', x === b));
      paintBody();
    });
  });

  if (!gsGuides) {
    ensureGuidesLoaded().then(() => {
      if (document.getElementById('gs-body')) paintBody();
    });
  }
  paintBody();
}

function renderBuilder(body, weaponList, db, paintBody) {
  const weapon = db.weapons?.[selectedWeaponId];
  if (!weapon) {
    body.innerHTML = `<div class="empty-state"><h3>Нет базы оружия</h3><p>Нажмите «База» в правом верхнем углу, чтобы загрузить <code>weapons.json</code> с tarkov.dev.</p></div>`;
    return;
  }

  const stock = getStockStats(weapon);
  const cur = computeStats(weapon, equipped);
  const hasBase = compareBaseline && compareBaseline.weaponId === weapon.id;
  const refStats = hasBase ? compareBaseline.stats : stock;
  const refLabel = hasBase ? `A (${compareBaseline.label})` : 'Сток';

  const deltaHtml = (val, base, lowerIsBetter = false, suffix = '') => {
    const d = Math.round((val - base) * 100) / 100;
    if (d === 0) return '';
    const good = lowerIsBetter ? d < 0 : d > 0;
    return `<span class="gs-delta ${good ? 'good' : 'bad'}" title="vs ${escapeHtml(refLabel)}">${d > 0 ? '+' : ''}${d}${suffix}</span>`;
  };

  const slotRows = [];
  const walkSlots = (slots, prefix, depth) => {
    for (const sl of slots || []) {
      const key = `${prefix}/${sl.id}`;
      const modId = equipped[key] || '';
      const mod = modId ? db.mods[modId] : null;
      slotRows.push({ key, sl, mod, depth });
      if (mod?.slots?.length) walkSlots(mod.slots, key, depth + 1);
    }
  };
  walkSlots(weapon.slots, 'root', 0);

  const qW = weaponSearch.trim().toLowerCase();
  const filteredWeapons = qW
    ? weaponList.filter((w) => w.n.toLowerCase().includes(qW) || (w.s || '').toLowerCase().includes(qW))
    : weaponList;

  const presets = Array.isArray(state.progress.customPresets) ? state.progress.customPresets : [];
  const cheaperBarters = cur.parts.filter((pt) => pt.barter);
  const weaponImg = safeUrl(weapon.ic);
  const matchedGuides = findGuidesForWeapon(weapon.id);

  body.innerHTML = `
    <div class="gs-layout">
      <!-- Column 1: Weapon Picker, Stats & Presets -->
      <div class="card" style="display:flex;flex-direction:column;gap:9px;max-height:calc(100vh - 180px);overflow-y:auto">
        <div class="card-title" style="margin-bottom:2px">
          <span>Выбор оружия</span>
          ${hasBase ? `<span class="tag active" title="Сравнение относительно эталона A">vs A</span>` : `<span class="tag">vs Сток</span>`}
        </div>
        <input class="input" id="gs-w-search" placeholder="Найти ствол (M4A1, АК-74М, MP5...)" value="${escapeHtml(weaponSearch)}" />
        <div class="gs-weapon-list" id="gs-w-list"></div>

        ${matchedGuides.length > 0 ? `
          <div class="gs-quest-hint-strip">
            <span style="min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="${escapeHtml(matchedGuides[0].name)}">📷 ${escapeHtml(matchedGuides[0].name)}</span>
            <button class="btn sm primary" id="gs-open-guide-btn">Скрины</button>
          </div>` : ''}

        <div class="gs-weapon-hero">
          ${weaponImg ? `<img src="${escapeHtml(weaponImg)}" alt="" />` : ''}
          <div style="min-width:0">
            <div style="font-weight:700;font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis" title="${escapeHtml(weapon.n)}">${escapeHtml(weapon.n)}</div>
            <div class="mono" style="font-size:11.5px;color:var(--brass)">${escapeHtml(weapon.cal || '')} · ${weapon.rpm || 0} выстр/мин · ${weapon.eff || 0} м</div>
          </div>
        </div>

        <div class="gs-stats">
          <div class="gs-stat"><span>Эргономика</span><b class="mono">${cur.ergo} ${deltaHtml(cur.ergo, refStats.ergo, false)}</b></div>
          <div class="gs-stat"><span>Верт. отдача</span><b class="mono">${cur.rv} ${deltaHtml(cur.rv, refStats.rv, true)}</b></div>
          <div class="gs-stat"><span>Гор. отдача</span><b class="mono">${cur.rh} ${deltaHtml(cur.rh, refStats.rh, true)}</b></div>
          <div class="gs-stat"><span>Модификатор</span><b class="mono">${cur.recPct > 0 ? '+' : ''}${cur.recPct}%</b></div>
          <div class="gs-stat"><span>Вес</span><b class="mono">${cur.weight.toFixed(2)} кг ${deltaHtml(cur.weight, refStats.weight, true)}</b></div>
          <div class="gs-stat"><span>Скорость пули</span><b class="mono">${cur.velPct > 0 ? '+' : ''}${cur.velPct}%</b></div>
          <div class="gs-stat total">
            <span>Итого (${escapeHtml(refLabel)})</span>
            <b class="mono" style="color:var(--brass-strong)">${formatRub(cur.totalBest)} ${deltaHtml(cur.totalBest, refStats.totalBest, true, ' ₽')}</b>
          </div>
        </div>

        <div style="display:flex;gap:5px;flex-wrap:wrap">
          <button class="btn sm" id="gs-reset">Сток</button>
          <button class="btn sm" id="gs-strip">Снять всё</button>
          <button class="btn sm ${hasBase ? 'brass active' : ''}" id="gs-set-ref" title="Запомнить текущую сборку как эталон A">${hasBase ? 'Сброс A' : 'Эталон A'}</button>
          <button class="btn sm primary" id="gs-copy-list">Список покупок</button>
        </div>

        <div style="border-top:1px dashed var(--line);padding-top:8px;display:flex;flex-direction:column;gap:6px">
          <div style="display:flex;justify-content:space-between;align-items:center">
            <span class="mono" style="font-size:11.5px;color:var(--accent-strong);font-weight:600">Мои сборки (${presets.length})</span>
            <div style="display:flex;gap:4px;flex-wrap:wrap">
              <button class="btn sm" id="gs-save-preset" title="Сохранить текущую сборку">Сохранить</button>
              <button class="btn sm" id="gs-export-gs1" title="Скопировать код сборки для друга">Поделиться</button>
              <button class="btn sm" id="gs-import-gs1" title="Загрузить сборку по коду">Вставить код</button>
            </div>
          </div>
          ${presets.length > 0 ? `
            <div class="gs-preset-list">
              ${presets.slice(0, 15).map((pr) => {
                const wObj = db.weapons?.[pr.weaponId];
                return `
                  <div class="gs-preset-row">
                    <button class="gs-preset-load" data-load-preset="${escapeHtml(pr.id)}" title="${escapeHtml(pr.note || '')}">
                      <b>${escapeHtml(pr.name || 'Сборка')}</b>
                      <span>${escapeHtml(wObj?.s || wObj?.n || pr.weaponId)}</span>
                    </button>
                    <button class="btn sm danger" data-del-preset="${escapeHtml(pr.id)}" style="padding:1px 6px">×</button>
                  </div>`;
              }).join('')}
            </div>` : `<div style="font-size:11px;color:var(--text-dim)">Сохраните удачную сборку кнопкой «+ Сохр.».</div>`}
        </div>

        ${cheaperBarters.length > 0 ? `
          <div class="gs-barter-box">
            <div class="mono" style="font-size:11.5px;color:#8fd4a4;margin-bottom:3px">ДЕШЕВЛЕ БАРТЕРОМ (${cheaperBarters.length}):</div>
            ${cheaperBarters.slice(0, 4).map((pt) => `<div style="font-size:11px;color:var(--text-muted)">• ${escapeHtml(pt.n)} — <b style="color:#8fd4a4">−${formatRub(pt.barter.save)}</b> (${escapeHtml(pt.barter.trader)} УЛ${pt.barter.lvl})</div>`).join('')}
          </div>` : ''}
      </div>

      <!-- Column 2: Slot Tree -->
      <div class="card" style="display:flex;flex-direction:column;min-height:0;max-height:calc(100vh - 200px)">
        <div class="card-title"><span>Слоты модулей (${slotRows.length})</span></div>
        <div class="gs-slots-scroll">
          ${slotRows.map((row) => {
            const modPrice = row.mod ? bestUnitPrice(row.mod) : 0;
            const indent = Math.min(row.depth, 4) * 10;
            return `
            <div class="gs-slot-row ${activeSlotKey === row.key ? 'active' : ''}" data-skey="${escapeHtml(row.key)}" style="margin-left:${indent}px">
              <div class="gs-slot-meta" style="min-width:0">
                <div class="gs-slot-label">${row.depth > 0 ? '└ ' : ''}${escapeHtml(slotLabel(row.sl.name))}${row.sl.req ? ' <span style="color:var(--danger)">*</span>' : ''}</div>
                <div class="gs-slot-mod">${row.mod ? escapeHtml(row.mod.n) : '<span style="color:var(--text-dim)">Пусто</span>'}</div>
              </div>
              <div class="gs-slot-right">
                ${row.mod ? `<span class="mono" style="font-size:11.5px;color:var(--brass)">${formatRub(modPrice)}</span>` : ''}
                ${row.mod && !row.sl.req ? `<button class="btn sm danger" data-unequip="${escapeHtml(row.key)}" style="padding:1px 6px">×</button>` : ''}
              </div>
            </div>`;
          }).join('')}
        </div>
      </div>

      <!-- Column 3: Compatible Mods Picker -->
      <div class="card" style="display:flex;flex-direction:column;min-height:0;max-height:calc(100vh - 200px)">
        <div class="card-title"><span>${activeSlotDef ? `Модули: ${escapeHtml(slotLabel(activeSlotDef.name))}` : 'Выберите слот'}</span></div>
        ${activeSlotDef ? `
          <input class="input" id="gs-m-search" placeholder="Фильтр модулей..." value="${escapeHtml(modSearch)}" style="margin-bottom:8px" />
          <div class="gs-mods-scroll" id="gs-mods-list"></div>
        ` : `<div class="empty-state" style="padding:26px 12px"><p>Кликните по любому слоту в центре — покажем только совместимые детали с характеристиками, ценой и бартерной экономией.</p></div>`}
      </div>
    </div>
  `;

  const paintWeaponList = (list) => {
    const box = document.getElementById('gs-w-list');
    if (!box) return;
    box.innerHTML = list.slice(0, 140).map((w) => {
      const ic = safeUrl(w.ic);
      return `
        <button type="button" class="gs-weapon-opt ${w.id === selectedWeaponId ? 'active' : ''}" data-wid="${escapeHtml(w.id)}" title="${escapeHtml(w.n)}">
          ${ic ? `<img src="${escapeHtml(ic)}" alt="" loading="lazy" />` : ''}
          <span>${escapeHtml(w.s || w.n)}</span>
        </button>`;
    }).join('') || `<div style="font-size:11px;color:var(--text-dim);padding:8px">Ничего не найдено</div>`;

    box.querySelectorAll('.gs-weapon-opt').forEach((btn) => {
      btn.addEventListener('click', () => {
        selectedWeaponId = btn.dataset.wid;
        activeSlotKey = '';
        activeSlotDef = null;
        loadDefaultBuild(db.weapons[selectedWeaponId]);
        renderBuilder(body, weaponList, db, paintBody);
      });
    });
    const act = box.querySelector('.gs-weapon-opt.active');
    if (act) act.scrollIntoView({ block: 'nearest' });
  };
  paintWeaponList(filteredWeapons);

  document.getElementById('gs-w-search')?.addEventListener('input', (e) => {
    weaponSearch = e.target.value;
    const q = weaponSearch.trim().toLowerCase();
    const list = q ? weaponList.filter((w) => w.n.toLowerCase().includes(q) || (w.s || '').toLowerCase().includes(q)) : weaponList;
    paintWeaponList(list);
  });

  document.getElementById('gs-open-guide-btn')?.addEventListener('click', () => {
    if (matchedGuides[0]) {
      selectedQuestId = matchedGuides[0].taskId;
      gsActiveGunIdx = 0;
      gsTab = 'quests';
      document.querySelectorAll('#gs-tabs button').forEach((x) => x.classList.toggle('active', x.dataset.t === 'quests'));
      paintBody();
    }
  });

  document.getElementById('gs-reset')?.addEventListener('click', () => {
    loadDefaultBuild(weapon);
    activeSlotKey = ''; activeSlotDef = null;
    renderBuilder(body, weaponList, db, paintBody);
  });

  document.getElementById('gs-strip')?.addEventListener('click', () => {
    equipped = {};
    activeSlotKey = ''; activeSlotDef = null;
    renderBuilder(body, weaponList, db, paintBody);
  });

  document.getElementById('gs-set-ref')?.addEventListener('click', () => {
    if (hasBase) {
      compareBaseline = null;
      toast('Сравнение сброшено к стоку', 'info', 1800);
    } else {
      compareBaseline = { weaponId: weapon.id, label: 'эталон', stats: cur };
      toast('Эталон A сохранён — меняйте модули и сравнивайте дельту!', 'ok', 2400);
    }
    renderBuilder(body, weaponList, db, paintBody);
  });

  document.getElementById('gs-copy-list')?.addEventListener('click', () => {
    const lines = [
      `Сборка ${weapon.n} (${formatRub(cur.totalBest)})`,
      `Эрго: ${cur.ergo} | Верт: ${cur.rv} | Гор: ${cur.rh} | Вес: ${cur.weight} кг`,
      '---',
    ];
    for (const pt of cur.parts) {
      const barterTip = pt.barter ? ` [Дешевле бартером: −${formatRub(pt.barter.save)} у ${pt.barter.trader} УЛ${pt.barter.lvl}]` : '';
      lines.push(`• ${pt.n} — ${formatRub(pt.bestPrice)} (${pt.source})${barterTip}`);
    }
    copyText(lines.join('\n'), 'Список покупок скопирован!');
  });

  document.getElementById('gs-save-preset')?.addEventListener('click', async () => {
    const ask = window.__promptModal
      ? await window.__promptModal('Сохранить сборку', 'Введите название пресета:', `${weapon.s || weapon.n} (${cur.ergo}/${cur.rv})`)
      : null;
    if (!ask || !ask.trim()) return;
    if (!Array.isArray(state.progress.customPresets)) state.progress.customPresets = [];
    state.progress.customPresets.unshift({
      id: (crypto.randomUUID ? crypto.randomUUID() : `p_${Date.now()}`),
      name: ask.trim(),
      weaponId: weapon.id,
      equipped: { ...equipped },
      note: `Эрго ${cur.ergo} · Верт ${cur.rv} · ${formatRub(cur.totalBest)}`,
      updatedAt: new Date().toISOString(),
    });
    scheduleSaveProgress();
    toast(`Сборка «${ask.trim()}» сохранена`, 'ok', 2200);
    renderBuilder(body, weaponList, db, paintBody);
  });

  document.getElementById('gs-export-gs1')?.addEventListener('click', () => {
    const code = encodePresetCode(weapon.id, equipped, weapon.s || weapon.n);
    copyText(code, 'Код сборки GS1 скопирован!');
  });

  document.getElementById('gs-import-gs1')?.addEventListener('click', async () => {
    const raw = window.__promptModal
      ? await window.__promptModal('Импорт сборки GS1', 'Вставьте код сборки (начинается с GS1:...):', '')
      : null;
    if (!raw || !raw.trim()) return;
    const obj = decodePresetCode(raw.trim());
    if (!obj || !db.weapons?.[obj.w]) {
      toast('Неверный код GS1 или ствол отсутствует в базе', 'err', 3000);
      return;
    }
    selectedWeaponId = obj.w;
    equipped = {};
    for (const [k, v] of Object.entries(obj.e)) {
      if (typeof k === 'string' && typeof v === 'string' && db.mods?.[v]) equipped[k] = v;
    }
    activeSlotKey = ''; activeSlotDef = null;
    toast(`Сборка «${obj.n || db.weapons[obj.w].n}» загружена!`, 'ok', 2400);
    renderBuilder(body, weaponList, db, paintBody);
  });

  body.querySelectorAll('[data-load-preset]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const pr = (state.progress.customPresets || []).find((x) => x.id === btn.dataset.loadPreset);
      if (!pr || !db.weapons?.[pr.weaponId]) {
        toast('Оружие из пресета не найдено в базе', 'warn', 2400);
        return;
      }
      selectedWeaponId = pr.weaponId;
      equipped = { ...(pr.equipped || {}) };
      activeSlotKey = ''; activeSlotDef = null;
      toast(`Загружен пресет: ${pr.name}`, 'ok', 2000);
      renderBuilder(body, weaponList, db, paintBody);
    });
  });

  body.querySelectorAll('[data-del-preset]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const id = btn.dataset.delPreset;
      const ok = window.__confirmModal
        ? await window.__confirmModal('Удалить пресет', 'Удалить сохранённую сборку оружия?')
        : true;
      if (!ok) return;
      state.progress.customPresets = (state.progress.customPresets || []).filter((x) => x.id !== id);
      scheduleSaveProgress();
      renderBuilder(body, weaponList, db, paintBody);
    });
  });

  body.querySelectorAll('.gs-slot-row').forEach((row) => {
    row.addEventListener('click', (e) => {
      if (e.target.closest('button[data-unequip]')) return;
      const key = row.dataset.skey;
      const found = slotRows.find((x) => x.key === key);
      if (!found) return;
      activeSlotKey = key;
      activeSlotDef = found.sl;
      modSearch = '';
      renderBuilder(body, weaponList, db, paintBody);
    });
  });

  body.querySelectorAll('button[data-unequip]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const k = btn.dataset.unequip;
      for (const existing of Object.keys(equipped)) {
        if (existing === k || existing.startsWith(k + '/')) delete equipped[existing];
      }
      renderBuilder(body, weaponList, db, paintBody);
    });
  });

  if (activeSlotDef) {
    const paintMods = () => {
      const box = document.getElementById('gs-mods-list');
      if (!box) return;
      const q = modSearch.trim().toLowerCase();
      const compat = Object.values(db.mods || {})
        .filter((m) => isCompatible(m.id, activeSlotDef, db.mods))
        .filter((m) => !q || m.n.toLowerCase().includes(q) || (m.s || '').toLowerCase().includes(q))
        .sort((a, b) => (a.rec || 0) - (b.rec || 0) || (b.ergo || 0) - (a.ergo || 0));

      const note = compat.length > 80
        ? `<div class="mono" style="font-size:11.5px;color:var(--text-dim);padding:2px 4px">Показано 80 из ${compat.length} (уточните поиск)</div>`
        : '';

      box.innerHTML = note + (compat.slice(0, 80).map((m) => {
        const isEq = equipped[activeSlotKey] === m.id;
        const price = bestUnitPrice(m);
        const isTrader = m.bp > 0 && (m.p === 0 || m.bp < m.p);
        const src = isTrader ? (state.tradersById[m.bt]?.name || 'Торг.') : 'Барах.';
        const barter = findCheaperBarter(m.id, price);
        const imgSrc = safeUrl(m.ic);
        return `
          <div class="gs-mod-item ${isEq ? 'equipped' : ''}" data-mid="${escapeHtml(m.id)}">
            ${imgSrc ? `<img src="${escapeHtml(imgSrc)}" alt="" loading="lazy" />` : ''}
            <div style="flex:1;min-width:0">
              <div style="font-weight:600;font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${escapeHtml(m.n)}</div>
              <div class="mono" style="font-size:11px;color:var(--text-muted)">
                Эрго ${m.ergo >= 0 ? '+' : ''}${m.ergo || 0} · Отд ${m.rec > 0 ? '+' : ''}${m.rec || 0}%${m.cap ? ` · ${m.cap} патр.` : ''}
              </div>
              ${barter ? `<div style="font-size:11px;color:var(--ok)">Бартер дешевле: −${formatRub(barter.save)} (${escapeHtml(barter.trader)})</div>` : ''}
            </div>
            <div style="text-align:right;flex-shrink:0">
              <div class="mono" style="font-size:12px;color:var(--accent-strong)">${formatRub(price)}</div>
              <div style="font-size:11px;color:var(--text-dim)">${escapeHtml(src)}</div>
            </div>
          </div>`;
      }).join('') || `<div class="empty-state" style="padding:18px">Нет подходящих деталей</div>`);

      box.querySelectorAll('.gs-mod-item').forEach((el) => {
        el.addEventListener('click', () => {
          const mid = el.dataset.mid;
          for (const existing of Object.keys(equipped)) {
            if (existing.startsWith(activeSlotKey + '/')) delete equipped[existing];
          }
          equipped[activeSlotKey] = mid;
          renderBuilder(body, weaponList, db, paintBody);
        });
      });
    };

    document.getElementById('gs-m-search')?.addEventListener('input', (e) => { modSearch = e.target.value; paintMods(); });
    paintMods();
  }
}

function renderGunsmithQuests(body, db, weaponList, paintBody) {
  const allGs = getSortedGunsmithQuests();
  if (allGs.length === 0) {
    body.innerHTML = `<div class="empty-state">Квесты Оружейника не найдены</div>`;
    return;
  }

  const filtered = allGs.filter((t) => {
    const isMaster = /мастер|master/i.test(t.name);
    const st = getTaskStatus(t.id);
    if (gsQuestFilter === 'named') return !isMaster;
    if (gsQuestFilter === 'master') return isMaster;
    if (gsQuestFilter === 'todo') return st !== 'complete';
    return true;
  });

  const activeList = filtered.length > 0 ? filtered : allGs;
  if (!selectedQuestId || !activeList.some((t) => t.id === selectedQuestId)) {
    selectedQuestId = (activeList.find((t) => getTaskStatus(t.id) === 'active') || activeList[0]).id;
    gsActiveGunIdx = 0;
  }

  const curTask = activeList.find((t) => t.id === selectedQuestId) || activeList[0];
  const curSt = getTaskStatus(curTask.id);
  const guide = gsGuides?.[curTask.id] || null;
  const gunGroups = groupGuideImagesByGun(guide);
  if (gsActiveGunIdx >= gunGroups.length) gsActiveGunIdx = 0;
  const curGroup = gunGroups[gsActiveGunIdx] || null;
  const safeWiki = safeUrl(curTask.wiki || guide?.pageUrl || '');

  const shotMod = curGroup?.modding ? safeUrl(curGroup.modding.local) : '';
  const shotInsp = curGroup?.inspect ? safeUrl(curGroup.inspect.local) : '';

  const buildShotCard = (src, label, fullTitle) => `
    <div class="gs-q-shot-box" data-zoom-src="${escapeHtml(src)}" data-zoom-title="${escapeHtml(fullTitle)}">
      <img src="${escapeHtml(src)}" alt="${escapeHtml(label)}" />
      <span class="gs-q-shot-cap">${escapeHtml(label)}</span>
      <span class="gs-q-shot-zoom">🔍 На весь экран</span>
    </div>
  `;

  let shotsHtml = '';
  if (!gsGuides) {
    shotsHtml = `<div class="empty-state" style="padding:36px">Загрузка скриншотов сборок...</div>`;
  } else if (!curGroup || (!shotMod && !shotInsp)) {
    shotsHtml = `<div class="empty-state" style="padding:36px">Скриншоты для этого квеста не найдены.${safeWiki ? ' Нажмите «Wiki →» сверху.' : ''}</div>`;
  } else if (gsShotMode === 'modding' && shotMod) {
    shotsHtml = `<div class="gs-q-shots-grid">${buildShotCard(shotMod, `СХЕМА МОДОВ · ${curGroup.label}`, `${curTask.name} — ${curGroup.label} (Схема модов)`)}</div>`;
  } else if (gsShotMode === 'inspect' && shotInsp) {
    shotsHtml = `<div class="gs-q-shots-grid">${buildShotCard(shotInsp, `ГОТОВЫЙ СТВОЛ · ${curGroup.label}`, `${curTask.name} — ${curGroup.label} (Готовый ствол)`)}</div>`;
  } else {
    shotsHtml = `
      <div class="gs-q-shots-grid ${shotMod && shotInsp ? 'both' : ''}">
        ${shotMod ? buildShotCard(shotMod, `СХЕМА МОДОВ · ${curGroup.label}`, `${curTask.name} — ${curGroup.label} (Схема модов)`) : ''}
        ${shotInsp ? buildShotCard(shotInsp, `ГОТОВЫЙ СТВОЛ · ${curGroup.label}`, `${curTask.name} — ${curGroup.label} (Готовый ствол)`) : ''}
      </div>`;
  }

  body.innerHTML = `
    <div class="gs-q-layout">
      <!-- Left Quest Picker -->
      <div class="card gs-q-list-card">
        <div class="card-title" style="margin-bottom:2px"><span>Все квесты (${allGs.length})</span></div>
        <div class="gs-q-filters" id="gs-q-filters">
          <button class="btn sm ${gsQuestFilter === 'all' ? 'primary' : ''}" data-qf="all">Все</button>
          <button class="btn sm ${gsQuestFilter === 'named' ? 'primary' : ''}" data-qf="named">Именные (13)</button>
          <button class="btn sm ${gsQuestFilter === 'master' ? 'primary' : ''}" data-qf="master">Мастер (13)</button>
          <button class="btn sm ${gsQuestFilter === 'todo' ? 'primary' : ''}" data-qf="todo">Не сданы</button>
        </div>
        <div class="gs-q-list">
          ${activeList.map((t) => {
            const st = getTaskStatus(t.id);
            const gd = gsGuides?.[t.id];
            const firstWid = gd?.weaponIds?.[0] || '';
            const wIc = safeUrl(firstWid ? db.weapons?.[firstWid]?.ic : '');
            const subW = gd?.weaponHint || '';
            return `
              <button type="button" class="gs-q-item ${t.id === curTask.id ? 'active' : ''} ${st === 'complete' ? 'is-done' : ''}" data-qid="${escapeHtml(t.id)}">
                ${wIc ? `<img class="gs-q-item-thumb" src="${escapeHtml(wIc)}" alt="" loading="lazy" />` : ''}
                <div class="gs-q-item-meta">
                  <div class="gs-q-item-name">${escapeHtml(t.name.replace(/^Оружейник\s*[-–.]\s*/i, ''))}</div>
                  <div class="gs-q-item-sub">
                    <span>${escapeHtml(subW || `Ур. ${t.minLvl}`)}</span>
                    ${st === 'active' ? '<span style="color:var(--brass-strong)">● АКТИВЕН</span>' : st === 'complete' ? '<span style="color:var(--green)">✓ СДАН</span>' : ''}
                  </div>
                </div>
              </button>`;
          }).join('')}
        </div>
      </div>

      <!-- Right Visual Build Showcase -->
      <div class="card gs-q-detail-card">
        <div class="gs-q-head">
          <div style="min-width:0">
            <div class="gs-q-title">${escapeHtml(curTask.name)}</div>
            <div class="quest-meta" style="margin-top:6px">
              <span class="tag">Механик</span>
              <span class="tag">Ур. ${curTask.minLvl}</span>
              ${guide?.weaponHint ? `<span class="tag active">${escapeHtml(guide.weaponHint)}</span>` : ''}
              ${curTask.kappa ? '<span class="tag kappa">КАППА</span>' : ''}
              ${curTask.xp ? `<span class="tag">${curTask.xp.toLocaleString('ru-RU')} XP</span>` : ''}
              ${curSt === 'active' ? '<span class="tag active">АКТИВЕН</span>' : curSt === 'complete' ? '<span class="tag done">СДАН</span>' : ''}
            </div>
          </div>
          <div style="display:flex;gap:6px;flex-wrap:wrap">
            <button class="btn sm ${curSt === 'active' ? 'primary' : ''}" data-gqa="active" data-id="${escapeHtml(curTask.id)}">Активен</button>
            <button class="btn sm ${curSt === 'complete' ? 'success' : ''}" data-gqa="complete" data-id="${escapeHtml(curTask.id)}">Сдан</button>
            ${curGroup?.weaponId && db.weapons?.[curGroup.weaponId] ? `<button class="btn sm primary" id="gs-q-open-builder">Открыть в конструкторе</button>` : ''}
            ${safeWiki ? `<button class="btn sm" id="gs-q-wiki">Wiki →</button>` : ''}
          </div>
        </div>

        <div class="gs-q-toolbar">
          <div style="display:flex;gap:5px;flex-wrap:wrap;align-items:center">
            ${gunGroups.length > 1 ? gunGroups.map((g, gi) => `
              <button class="btn sm ${gi === gsActiveGunIdx ? 'primary' : ''}" data-gun-idx="${gi}">${escapeHtml(g.label)}</button>
            `).join('') : `<span style="font-size:12px;color:var(--text-muted)">Скриншоты сборки (оффлайн)</span>`}
          </div>
          <div style="display:flex;gap:4px">
            <button class="btn sm ${gsShotMode === 'both' ? 'primary' : ''}" data-sm="both">Оба</button>
            <button class="btn sm ${gsShotMode === 'modding' ? 'primary' : ''}" data-sm="modding">Схема модов</button>
            <button class="btn sm ${gsShotMode === 'inspect' ? 'primary' : ''}" data-sm="inspect">Готовый ствол</button>
          </div>
        </div>

        ${shotsHtml}

        <div class="gs-q-objs">
          <div style="font-size:11.5px;font-weight:600;color:var(--accent-strong);margin-bottom:5px">Требования Механика</div>
          ${(curTask.objs || []).map((o) => `<div>• ${escapeHtml(o.desc)}</div>`).join('') || '<div>Нет описания целей</div>'}
        </div>
      </div>
    </div>
  `;

  body.querySelectorAll('#gs-q-filters button[data-qf]').forEach((b) => {
    b.addEventListener('click', () => {
      gsQuestFilter = b.dataset.qf;
      renderGunsmithQuests(body, db, weaponList, paintBody);
    });
  });

  body.querySelectorAll('.gs-q-item').forEach((b) => {
    b.addEventListener('click', () => {
      selectedQuestId = b.dataset.qid;
      gsActiveGunIdx = 0;
      renderGunsmithQuests(body, db, weaponList, paintBody);
    });
  });

  body.querySelectorAll('button[data-gun-idx]').forEach((b) => {
    b.addEventListener('click', () => {
      gsActiveGunIdx = Number(b.dataset.gunIdx) || 0;
      renderGunsmithQuests(body, db, weaponList, paintBody);
    });
  });

  body.querySelectorAll('button[data-sm]').forEach((b) => {
    b.addEventListener('click', () => {
      gsShotMode = b.dataset.sm;
      renderGunsmithQuests(body, db, weaponList, paintBody);
    });
  });

  body.querySelectorAll('.gs-q-shot-box').forEach((box) => {
    box.addEventListener('click', () => {
      if (window.__openLightbox && box.dataset.zoomSrc) {
        window.__openLightbox(box.dataset.zoomSrc, box.dataset.zoomTitle || curTask.name);
      }
    });
  });

  body.querySelectorAll('button[data-gqa]').forEach((b) => {
    b.addEventListener('click', () => {
      setTaskStatus(b.dataset.id, b.dataset.gqa);
      window.dispatchEvent(new CustomEvent('raidcmd:badges'));
      renderGunsmithQuests(body, db, weaponList, paintBody);
    });
  });

  document.getElementById('gs-q-open-builder')?.addEventListener('click', () => {
    if (curGroup?.weaponId && db.weapons?.[curGroup.weaponId]) {
      selectedWeaponId = curGroup.weaponId;
      activeSlotKey = ''; activeSlotDef = null;
      loadDefaultBuild(db.weapons[selectedWeaponId]);
      gsTab = 'builder';
      document.querySelectorAll('#gs-tabs button').forEach((x) => x.classList.toggle('active', x.dataset.t === 'builder'));
      paintBody();
    }
  });

  document.getElementById('gs-q-wiki')?.addEventListener('click', () => {
    if (safeWiki) postHost('openExternal', { url: safeWiki });
  });
}
