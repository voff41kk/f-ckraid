import {
  state,
  escapeHtml,
  safeUrl,
  formatRub,
  formatDateRu,
  getTaskStatus,
  setTaskStatus,
  scheduleSaveProgress,
  saveSettingsNow,
  saveSquadLocal,
  saveSquadSelfLocal,
  addRaidLogEntry,
  updateRaidLogEntry,
  deleteRaidLogEntry,
  normalizeProgress,
  postHost,
  toast,
  toastAction,
  copyText,
  isTaskDeferred,
  toggleTaskDeferred,
  NEUTRAL_BG_PRESETS,
  applyCustomBgPalette,
} from './state.js';
import { getPlayableMaps, countActiveTasksByMap, getTasksForMap, getBossNameRu } from './map.js';
import { BOSS_AVATARS } from './icons.js';
import { renderCultistCircle, openPriceHistoryModal } from './ammo.js';
import { buildNewsTickerHtml, bindNewsTickerEvents, openNewsModal, hasUnreadNews } from './news.js';

const BOSS_INFO = {
  bossBully: { hp: 752, tip: 'Держится со свитой в общагах, на новой заправке или крепости. Сначала выманивай свиту за угол, используй гранаты и короткие пики.' },
  bossKilla: { hp: 890, tip: 'Агрессивно пушит и подкатывается. Не пикай одну точку повторно — нужны патроны с высоким пробитием (или по ногам).' },
  bossTagilla: { hp: 1220, tip: 'Бросается с кувалдой на ближней дистанции. Отстреливай ноги на отходе и не оставайся в узких тупиках.' },
  bossGluhar: { hp: 1010, tip: 'Опаснейшая свита из 6 бойцов (штурмовики, разведчики, охрана). Бей из-за укрытий, выманивая в узкие двери.' },
  bossKojaniy: { hp: 812, tip: 'Контролирует лесопилку со СВД. Не пересекай открытый двор — обходи по краю через скалы и брёвна.' },
  bossSanitar: { hp: 1270, tip: 'Активно лечится стимуляторами. Подавляй очередями и быстро сокращай дистанцию, чтобы не дать отхилиться.' },
  bossBoar: { hp: 1300, tip: 'Окопан на Лексосе с пулемётом и охраной. Берегись мин по периметру, заходи со стороны КПП или с гранатами.' },
  bossZryachiy: { hp: 1655, tip: 'Снайпер на острове маяка. Без декодера проход заминирован и простреливается.' },
  bossKolontay: { hp: 1090, tip: 'В ближнем бою клинит оружие дубинкой! Держи дистанцию и снимай охрану первой.' },
  bossPartisan: { hp: 850, tip: 'Ставит растяжки вокруг укрытий и охотится на низкую карму. Внимательно смотри под ноги в лесу.' },
  bossPovadyr: { hp: 980, tip: 'Новый босс Сезона 2 на локации «Конец пути». Действует с охраной — используй укрытия и сначала снимай свиту.' },
  followerPovadyr: { hp: 560, tip: 'Охрана босса Поводырь на локации «Конец пути». Прикрывают босса с флангов.' },
  bossWedge: { hp: 920, tip: 'Спецбосс сезонной операции. Работает агрессивно с хорошей защитой — бери бронебойные патроны.' },
  bossBullyBlackDiv: { hp: 950, tip: 'Командир группы Black Division. Отличная экипировка и слаженная работа — выманивай по одному.' },
  pmcBotBlackDiv: { hp: 540, tip: 'Оперативники Black Division. Опасны на средней дистанции, активно используют гранаты.' },
  untarPatrolman: { hp: 460, tip: 'Патрульный миротворец UNTAR. Не открывай огонь первым без причины — при соблюдении ROE лоялен.' },
  untarQRF: { hp: 520, tip: 'Группа быстрого реагирования UNTAR QRF. Прилетают на агрессию против миротворцев или нарушение периметра.' },
  untarSecurity: { hp: 500, tip: 'Охрана объектов и грузов UNTAR. Держит блокпосты и склады ООН.' },
  untarSniper: { hp: 440, tip: 'Снайпер UNTAR на высотах и блокпостах. Не нарушай правила применения силы на открытых участках.' },
  bossKnight: { hp: 1120, tip: 'Тройка Головорезов (Найт, Биг Пайп, Бёрдай). Выманивай на закрытое пространство и принимай по одному.' },
  bossTagillaAgro: { hp: 1350, tip: 'Усиленный Тагилла в Лабиринте. Сверхвысокая агрессия в тесных коридорах — держи пути отхода, используй гранаты и топовые патроны.' },
  bossKillaAgro: { hp: 1050, tip: 'Агрессивная версия Киллы в Лабиринте. Следи за флангами, не стой в проходах и используй тяжёлый бронебойный калибр.' },
  sectantPriest: { hp: 740, tip: 'Жрец сектантов появляется ночью. Бесшумен, атакует отравленным ножом и держится в кустах с сектантами-бойцами. Бери антидот и тепловизор.' },
  exUsec: { hp: 500, tip: 'Отступники на водоочистных Маяка. Стреляют со стационарных АГС/пулемётов с огромной дистанции — заходи по флангам и снимай крыши первыми.' },
  pmcBot: { hp: 540, tip: 'Рейдеры (Лаборатория, Резерв). Работают группой с гранатами и хорошими патронами — принимай из-за углов по одному.' },
};

function parseTsMs(ts) {
  if (!ts) return NaN;
  if (typeof ts === 'string' && /^\d+$/.test(ts.trim())) {
    const n = Number(ts.trim());
    return n < 1e12 ? n * 1000 : n;
  }
  if (typeof ts === 'number') return ts < 1e12 ? ts * 1000 : ts;
  return Date.parse(ts);
}

function formatAgo(ts) {
  const tMs = parseTsMs(ts);
  if (!Number.isFinite(tMs)) return '';
  const diffMin = Math.max(0, Math.floor((Date.now() - tMs) / 60000));
  if (diffMin < 1) return 'только что';
  if (diffMin < 60) return `${diffMin} мин назад`;
  const h = Math.floor(diffMin / 60);
  if (h < 24) return `${h} ч назад`;
  return `${Math.floor(h / 24)} дн. назад`;
}

function getLatestGoonReport() {
  const arr = state.meta?.goonReports;
  if (!Array.isArray(arr) || arr.length === 0) return null;
  const sorted = [...arr].sort((a, b) => (parseTsMs(b.timestamp) || 0) - (parseTsMs(a.timestamp) || 0));
  return sorted[0] || null;
}

function bestUnitPrice(it) {
  if (!it) return 0;
  const p = it.p || 0;
  const bp = it.bp || 0;
  if (bp > 0 && (p === 0 || bp < p)) return bp;
  return p || bp || 0;
}

// ---------------- 1. OVERVIEW ("Сегодня") ----------------
function collectTopSaveItems(limit = 5) {
  const agg = {};
  const activeSet = new Set(state.progress.activeTasks || []);
  for (const t of Object.values(state.tasksById || {})) {
    if (!activeSet.has(t.id)) continue;
    for (const ob of t.objs || []) {
      const iid = ob.item || ob.items?.[0];
      if (!iid) continue;
      if (ob.fir || /найт|передат|сдат|find|hand over/i.test(ob.desc || '')) {
        agg[iid] = (agg[iid] || { id: iid, count: 0, label: t.name, fir: !!ob.fir });
        agg[iid].count += Number(ob.count || 1);
      }
    }
  }
  const rows = Object.values(agg);
  if (rows.length === 0) {
    for (const cid of state.meta?.collectorItems || []) {
      if (state.progress.kappaFound?.[cid]) continue;
      rows.push({ id: cid, count: 1, label: 'Коллекционер', fir: true });
      if (rows.length >= limit) break;
    }
  }
  return rows.sort((a, b) => (b.fir ? 1 : 0) - (a.fir ? 1 : 0) || b.count - a.count).slice(0, limit);
}

function buildUntarNewYearBannerHtml() {
  try { if (localStorage.getItem('raidhub_ny_banner_dismissed') === '1') return ''; } catch {}
  return `
    <div class="untar-ny-hero" id="untar-ny-hero">
      <div class="untar-ny-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 2l7 3v6c0 5-3.1 9.1-7 11-3.9-1.9-7-6-7-11V5l7-3z"/>
          <path d="M12 7v8M8.5 9.5l7 5M15.5 9.5l-7 5"/>
        </svg>
      </div>
      <div>
        <div class="untar-ny-title">❄ С Новым годом · RaidHub × UNTAR Control</div>
        <div class="untar-ny-sub">Сезон 2 (патч 1.4.0.x): зимняя тема, карта «Конец пути», квесты Миротворца и калькулятор перков.</div>
      </div>
      <div class="untar-ny-actions">
        <button type="button" class="btn sm primary" id="ny-goto-untar-quests">Квесты UNTAR S2</button>
        <button type="button" class="btn sm" id="ny-goto-season-perks">Модификаторы</button>
        <button type="button" class="untar-ny-close" id="ny-banner-close" title="Скрыть">×</button>
      </div>
    </div>`;
}

function bindUntarNewYearBanner(container, navTo) {
  container.querySelector('#ny-goto-untar-quests')?.addEventListener('click', () => {
    qSubView = 'quests';
    qFilterStatus = state.settings.gameMode === 'pvp-season' ? 'season' : 'available';
    navTo?.('quests');
  });
  container.querySelector('#ny-goto-season-perks')?.addEventListener('click', () => {
    qSubView = 'season';
    navTo?.('quests');
  });
  container.querySelector('#ny-banner-close')?.addEventListener('click', () => {
    try { localStorage.setItem('raidhub_ny_banner_dismissed', '1'); } catch {}
    container.querySelector('#untar-ny-hero')?.remove();
  });
}

function buildElevationWarningBannerHtml() {
  const el = state.elevation;
  if (!el || !el.eftNeedsAdmin || el.isAdmin) return '';
  return `
    <div class="card elevation-warning-banner" style="margin-bottom:12px;border-color:rgba(245,158,11,0.45);background:rgba(245,158,11,0.1);display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap">
      <div style="flex:1;min-width:240px">
        <div style="font-weight:600;font-size:13px;color:var(--amber)">EFT / BSG Launcher запускается от администратора — Windows блокирует F6–F10 поверх игры</div>
        <div style="font-size:12px;color:var(--text-muted);margin-top:2px">Нажмите кнопку справа, чтобы перезапустить RaidHub с правами администратора, либо снимите галочку «Запускать от имени администратора» в свойствах BsgLauncher.exe.</div>
      </div>
      <button type="button" class="btn sm primary" data-relaunch-admin="1">Перезапустить от администратора</button>
    </div>`;
}

function bindElevationWarningBanner(container) {
  container.querySelectorAll('[data-relaunch-admin]').forEach((btn) => {
    btn.addEventListener('click', () => postHost('relaunchAsAdmin'));
  });
}

function buildLegacyLogImportBannerHtml() {
  const act = state.progress.activeTasks?.length || 0;
  const done = state.progress.completedTasks?.length || 0;
  if (act === 0 && done === 0) return '';
  const info = String(state.progress.lastSyncLogInfo || '');
  if (!/просканирован|пап|сесс|лог/i.test(info)) return '';
  return `
    <div class="card legacy-log-banner" style="margin-bottom:12px;border-color:rgba(245,158,11,0.4);background:rgba(245,158,11,0.08);display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap">
      <div style="flex:1;min-width:240px">
        <div style="font-weight:600;font-size:13px;color:var(--amber)">Обнаружены квесты, подтянутые из прошлых логов EFT (${act} акт. · ${done} сд.)</div>
        <div style="font-size:12px;color:var(--text-muted);margin-top:2px">Если вы ещё не заходили в игру (или начался новый вайп/сезон), очистите список в 1 клик.</div>
      </div>
      <div style="display:flex;gap:8px;flex-wrap:wrap">
        <button type="button" class="btn sm primary" data-legacy-clear="1">Очистить квесты (сделать 0)</button>
        <button type="button" class="btn sm ghost" data-legacy-keep="1">Оставить как есть</button>
      </div>
    </div>`;
}

function bindLegacyLogImportBanner(container, rerender) {
  container.querySelectorAll('[data-legacy-clear]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.progress.activeTasks = [];
      state.progress.completedTasks = [];
      state.progress.failedTasks = [];
      state.progress.deferredTasks = [];
      state.progress.lastSyncLogInfo = '';
      scheduleSaveProgress();
      window.dispatchEvent(new CustomEvent('raidcmd:badges'));
      toast('Список квестов очищен', 'ok', 2800);
      rerender();
    });
  });
  container.querySelectorAll('[data-legacy-keep]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.progress.lastSyncLogInfo = '';
      scheduleSaveProgress();
      rerender();
    });
  });
}

export function renderOverview(container, navTo) {
  container.classList.remove('map-mode');
  const maps = getPlayableMaps();
  const counts = countActiveTasksByMap();
  const ranked = [...maps].sort((a, b) => (counts[b.normalizedName] || 0) - (counts[a.normalizedName] || 0));

  const collectorIds = state.meta?.collectorItems || [];
  const kappaTotal = collectorIds.length || 44;
  const kappaFound = collectorIds.filter((id) => state.progress.kappaFound[id]).length;
  const kappaPct = Math.max(0, Math.min(100, Math.round((kappaFound / kappaTotal) * 100)));
  const ringR = 23;
  const ringC = 2 * Math.PI * ringR;
  const ringOffset = ringC * (1 - kappaPct / 100);

  const totalTasks = Object.keys(state.tasksById || {}).length;
  const activeCount = state.progress.activeTasks.length;
  const doneCount = state.progress.completedTasks.length;

  const topMap = ranked[0];
  const topMapTasks = topMap ? getTasksForMap(topMap.id, 'active') : [];
  const topSaveItems = collectTopSaveItems(5);

  const goon = getLatestGoonReport();
  const goonMapObj = goon ? (state.mapsByNorm[goon.mapNorm] || Object.values(state.mapsById).find((m) => m.normalizedName === goon.mapNorm || m.name === goon.map)) : null;

  const wShotOk = !!state.watchers.screenshotsExists;
  const wLogOk = !!state.watchers.logsExists;
  const baseOk = !!state.dataLoaded;
  const baseSyncing = !!state.dataSyncing;
  const basePct = Math.max(0, Math.min(100, Math.round(Number(state.dataSyncPct) || 0)));
  const curLvl = Number(state.settings.playerLevel || 1);
  const curFaction = String(state.settings.pmcFaction || '').toUpperCase();
  const hkScan = state.settings.hotkeys?.screenSync || 'F6';
  const hkOverlay = state.settings.hotkeys?.overlay || 'F8';
  const serverCode = String(state.serverStatus || 'OK');
  const serverOk = serverCode === 'OK';

  container.innerHTML = `
    <div class="page">
      <div class="page-header home-header">
        <div>
          <h1 class="page-title">Сегодня</h1>
          <div class="page-sub">${escapeHtml(modeLabel(state.settings.gameMode))}${state.settings.gameMode === 'pvp-season' ? ' · <b style="color:var(--info)">UNTAR Control</b> · Евро-барахолка (€)' : ''} · Уровень ${curLvl}${curFaction ? ` · ${escapeHtml(curFaction)}` : ''} · Помощник v${escapeHtml(state.appVersion || '0.10.0')}</div>
        </div>
        <div class="home-header-actions">
          ${buildScreenSyncPillHtml()}
          <button type="button" class="btn sm" id="ov-open-news" title="Новости официального Telegram EFT и последние патчи">
            <span class="dot ${hasUnreadNews() ? 'pulse' : 'hidden'}" id="ov-news-dot" style="background:var(--accent)"></span>
            Новости
          </button>
          <button type="button" class="btn sm" id="ov-open-overlay">Мини-карта (${escapeHtml(hkOverlay)})</button>
        </div>
      </div>

      <div id="news-ticker-mount">${buildNewsTickerHtml()}</div>
      ${buildUntarNewYearBannerHtml()}
      ${buildElevationWarningBannerHtml()}
      ${buildLegacyLogImportBannerHtml()}
      ${buildExpiringInsuranceStripHtml()}
      <div id="ss-preview-mount">${buildScreenSyncPreviewHtml()}</div>
      ${buildOtherModeHintHtml()}

      <div class="bento-grid">
        <!-- 1. Profile + Kappa Ring -->
        <div class="card bento-card bento-profile">
          <div class="card-title">
            <span>Профиль</span>
            <button type="button" class="card-link" id="ov-goto-kappa">Каппа →</button>
          </div>
          <div class="bento-profile-body">
            <div class="kappa-ring-wrap" title="Прогресс Коллекционера: ${kappaFound} из ${kappaTotal}">
              <svg viewBox="0 0 60 60" width="60" height="60">
                <circle class="kappa-ring-bg" cx="30" cy="30" r="${ringR}" />
                <circle class="kappa-ring-fg" cx="30" cy="30" r="${ringR}" stroke-dasharray="${ringC.toFixed(1)}" stroke-dashoffset="${ringOffset.toFixed(1)}" />
              </svg>
              <span class="kappa-ring-num mono">${kappaPct}%</span>
            </div>
            <div class="bento-profile-meta">
              <div class="bento-profile-name">${escapeHtml(state.settings.nickname || 'Игрок')}</div>
              <div class="bento-profile-sub">Ур. ${curLvl}${curFaction ? ` · ${escapeHtml(curFaction)}` : ''}</div>
              <div class="bento-mini-stats">
                <span>Каппа: <b class="mono">${kappaFound}/${kappaTotal}</b></span>
                <span>Сдано: <b class="mono">${doneCount}</b>${totalTasks ? `/${totalTasks}` : ''}</span>
              </div>
            </div>
          </div>
          <div class="bento-profile-foot">
            <span>Серверы: <b id="ov-server-status" style="color:${serverOk ? 'var(--ok)' : 'var(--warn)'}">${escapeHtml(serverCode === 'Проверка...' ? '…' : serverCode)}</b></span>
            <span class="mono" id="ov-base-status" style="display:inline-flex;align-items:center;gap:6px;color:${baseSyncing ? 'var(--accent-strong)' : (baseOk ? 'var(--text-dim)' : 'var(--warn)')}">${baseSyncing ? `<span class="dot pulse"></span>Обновление ${basePct}%…` : (baseOk ? 'База готова' : 'Нет базы')}</span>
          </div>
        </div>

        <!-- 2. Active Quests (Hero Card) -->
        <div class="card bento-card bento-quests">
          <div class="card-title">
            <span>Мои активные квесты${activeCount > 0 ? ` · ${activeCount}` : ''}</span>
            ${topMap && topMapTasks.length > 0 ? `<button type="button" class="card-link" id="ov-goto-topmap">${escapeHtml(topMap.name)} (${topMapTasks.length}) →</button>` : `<button type="button" class="card-link" id="ov-goto-quests">Все квесты →</button>`}
          </div>
          ${topMapTasks.length > 0 ? `
            <div class="bento-quest-list">
              ${topMapTasks.slice(0, 5).map((t) => `
                <div class="bento-quest-row">
                  <div class="bento-quest-info">
                    <div class="bento-quest-name"><button type="button" class="qg-title-link" data-qg-open="${escapeHtml(t.id)}">${escapeHtml(t.name)}</button></div>
                    <div class="bento-quest-sub">${escapeHtml(state.tradersById[t.trader]?.name || '')} · Ур. ${t.minLvl}${t.kappa ? ' · Каппа' : ''}</div>
                  </div>
                  <div class="bento-quest-btns">
                    <button type="button" class="btn sm" data-focus-task="${escapeHtml(t.id)}" data-focus-map="${escapeHtml(topMap.normalizedName)}">На карте</button>
                    <button type="button" class="btn sm success" data-ov-done="${escapeHtml(t.id)}" title="Отметить выполненным">✓</button>
                  </div>
                </div>
              `).join('')}
            </div>
          ` : `
            <div class="bento-empty-quests">
              <div class="bento-empty-title">Пока нет активных квестов</div>
              <div class="bento-empty-sub">Откройте «Задачи» в игре — авто-скан подхватит их сам. Или выберите задания вручную по торговцам.</div>
              <div class="lvl-chips" id="ov-lvl-chips">
                ${[1, 15, 25, 42].map((lv) => `<button type="button" class="lvl-chip ${curLvl === lv ? 'active' : ''}" data-ov-lvl="${lv}">Ур. ${lv}</button>`).join('')}
              </div>
              <div class="bento-empty-actions">
                <button type="button" class="btn primary" id="ov-ob-autosync">Скан экрана (${escapeHtml(hkScan)})</button>
                <button type="button" class="btn" id="ov-ob-checklist">Выбрать по торговцам</button>
              </div>
            </div>
          `}
        </div>

        <!-- 3. Quick Actions 2x2 -->
        <div class="card bento-card bento-actions">
          <div class="card-title"><span>Быстрые действия</span></div>
          <div class="action-tiles-grid">
            <button type="button" class="action-tile" id="ov-act-map">
              <svg viewBox="0 0 24 24"><path d="M20.5 3l-.16.03L15 5.1 9 3 3.36 4.9c-.21.07-.36.25-.36.48V20.5c0 .28.22.5.5.5l.16-.03L9 18.9l6 2.1 5.64-1.9c.21-.07.36-.25.36-.48V3.5c0-.28-.22-.5-.5-.5zM15 19l-6-2.11V5l6 2.11V19z"/></svg>
              <span>Карта</span>
            </button>
            <button type="button" class="action-tile primary-tile" id="ov-act-scan">
              <svg viewBox="0 0 24 24"><path d="M3 5v4h2V5h4V3H5a2 2 0 0 0-2 2zm2 10H3v4a2 2 0 0 0 2 2h4v-2H5v-4zm14 4h-4v2h4a2 2 0 0 0 2-2v-4h-2v4zm0-16h-4v2h4v4h2V5a2 2 0 0 0-2-2zM7 11h10v2H7z"/></svg>
              <span>Скан (${escapeHtml(hkScan)})</span>
            </button>
            <button type="button" class="action-tile" id="ov-act-paste">
              <svg viewBox="0 0 24 24"><path d="M19 2h-4.18C14.4.84 13.3 0 12 0S9.6.84 9.18 2H5a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V4a2 2 0 0 0-2-2zm-7 0a1 1 0 1 1 0 2 1 1 0 0 1 0-2zm7 18H5V4h2v3h10V4h2v16z"/></svg>
              <span>Скрин (Ctrl+V)</span>
            </button>
            <button type="button" class="action-tile" id="ov-act-squad">
              <svg viewBox="0 0 24 24"><path d="M16 11c1.66 0 2.99-1.34 2.99-3S17.66 5 16 5c-1.66 0-3 1.34-3 3s1.34 3 3 3zm-8 0c1.66 0 2.99-1.34 2.99-3S9.66 5 8 5C6.34 5 5 6.34 5 8s1.34 3 3 3zm0 2c-2.33 0-7 1.17-7 3.5V19h14v-2.5c0-2.33-4.67-3.5-7-3.5z"/></svg>
              <span>Отряд</span>
            </button>
          </div>
          <input type="file" id="ov-ss-file" accept="image/*" class="hidden" />
        </div>

        <!-- 4. What to Keep -->
        <div class="card bento-card bento-save">
          <div class="card-title">
            <span>Что сохранить</span>
            <button type="button" class="card-link" id="ov-goto-needed">Все →</button>
          </div>
          ${topSaveItems.length > 0 ? `
            <div class="bento-save-list">
              ${topSaveItems.map((row) => {
                const it = state.itemsById[row.id] || { n: row.id };
                const ic = safeUrl(it.ic);
                return `
                  <div class="bento-save-row">
                    ${ic ? `<img src="${escapeHtml(ic)}" alt="" loading="lazy" onerror="this.style.visibility='hidden'" />` : '<span class="bento-save-ph"></span>'}
                    <div class="bento-save-meta">
                      <div class="bento-save-name">${escapeHtml(it.s || it.n)}</div>
                      <div class="bento-save-sub">${escapeHtml(row.label)}${row.fir ? ' · в рейде' : ''}</div>
                    </div>
                    <span class="mono bento-save-cnt">×${row.count}</span>
                  </div>
                `;
              }).join('')}
            </div>
          ` : `<div class="bento-muted-note">Загрузите базу предметов, чтобы видеть подсказки.</div>`}
        </div>

        <!-- 5. Helper Status (plain human language) -->
        <div class="card bento-card bento-status">
          <div class="card-title">
            <span>Помощник</span>
            <button type="button" class="card-link" id="ov-goto-settings">Настроить →</button>
          </div>
          <div class="bento-status-rows">
            <div class="bento-status-row">
              <span class="dot ${wShotOk ? 'ok' : 'warn'}"></span>
              <span>Скриншоты игры</span>
              <span class="bento-status-val">${wShotOk ? 'Готово' : 'Не найдено'}</span>
            </div>
            <div class="bento-status-row">
              <span class="dot ${wLogOk ? 'ok' : 'warn'}"></span>
              <span>Автоопределение карты</span>
              <span class="bento-status-val">${wLogOk ? 'Включено' : 'Нет папки'}</span>
            </div>
            <div class="bento-status-row">
              <span class="dot ${baseSyncing ? 'pulse' : (baseOk ? 'ok' : 'off')}" id="ov-base-dot"></span>
              <span>База карт и цен</span>
              <button type="button" class="card-link" id="ov-chk-base" ${baseSyncing ? 'disabled' : ''}>${baseSyncing ? `Обновление ${basePct}%…` : (baseOk ? 'Обновить' : 'Скачать')}</button>
            </div>
          </div>
          ${!wShotOk ? `<div class="bento-tip">Сделайте 1 PrintScreen в игре — папка появится сама.</div>` : `<button type="button" class="btn sm" id="ov-latest-shot" style="align-self:flex-start;margin-top:auto">Показать последнюю позицию</button>`}
        </div>

        <!-- 6. Goons / Top Maps (compact horizontal strip) -->
        <div class="card bento-card bento-goons ${goon ? 'clickable' : ''}" id="ov-goon-card" data-goon-map="${escapeHtml(goonMapObj?.normalizedName || goon?.mapNorm || '')}">
          <div class="card-title">
            <span>Головорезы</span>
            ${goon ? `<span class="tag danger">${escapeHtml(formatAgo(goon.timestamp) || 'репорт')}</span>` : `<button type="button" class="card-link" id="ov-goto-maps">Карты →</button>`}
          </div>
          ${goon ? `
            <div class="bento-goon-body">
              <img src="./assets/boss_knight.png" alt="Головорезы" />
              <div style="min-width:0;flex:1">
                <div class="bento-goon-map">${escapeHtml(goonMapObj?.name || goon.map || goon.mapNorm || 'Неизвестно')}</div>
                <div class="bento-goon-sub">Последний репорт игроков</div>
              </div>
              <span class="btn sm primary">Карта</span>
            </div>
          ` : `
            <div class="bento-mini-maps">
              ${ranked.slice(0, 3).map((m) => `
                <button type="button" class="bento-mini-map" data-map="${escapeHtml(m.normalizedName)}">
                  <span>${escapeHtml(m.name)}</span>
                  <span class="mono">${counts[m.normalizedName] || 0}</span>
                </button>
              `).join('')}
            </div>
          `}
        </div>
      </div>
    </div>
  `;

  bindScreenSyncPill(container, navTo);
  bindScreenSyncPreview(container, () => renderOverview(container, navTo));
  bindOtherModeHint(container);
  bindNewsTickerEvents(container);
  bindUntarNewYearBanner(container, navTo);
  bindElevationWarningBanner(container);
  bindLegacyLogImportBanner(container, () => renderOverview(container, navTo));

  document.getElementById('ov-open-news')?.addEventListener('click', () => openNewsModal('tg'));
  document.getElementById('ov-open-journal')?.addEventListener('click', () => navTo('journal'));
  document.getElementById('ov-open-overlay')?.addEventListener('click', () => postHost('toggleOverlay'));
  document.getElementById('ov-latest-shot')?.addEventListener('click', () => postHost('readLatestScreenshot'));
  document.getElementById('ov-goto-kappa')?.addEventListener('click', () => navTo('kappa'));
  document.getElementById('ov-goto-quests')?.addEventListener('click', () => navTo('quests'));
  document.getElementById('ov-goto-needed')?.addEventListener('click', () => navTo('needed'));
  document.getElementById('ov-goto-settings')?.addEventListener('click', () => navTo('settings'));
  document.getElementById('ov-goto-maps')?.addEventListener('click', () => navTo('maps'));
  document.getElementById('ov-chk-base')?.addEventListener('click', () => postHost('syncData', { mode: state.settings.gameMode }));
  document.getElementById('ov-goto-topmap')?.addEventListener('click', () => {
    if (topMap) { state.selectedMap = topMap.normalizedName; navTo('maps'); }
  });

  // 2x2 quick actions
  document.getElementById('ov-act-map')?.addEventListener('click', () => navTo('maps'));
  document.getElementById('ov-act-scan')?.addEventListener('click', () => {
    if (!state.settings.autoScreenSyncEnabled) {
      enableScreenSyncOneClick(container);
    }
    postHost('screenSyncTrigger', { delayMs: 3000 });
    toast(`Откройте «Задачи» в игре — просканирую через 3 сек!`, 'info', 3400);
  });
  document.getElementById('ov-act-paste')?.addEventListener('click', () => {
    document.getElementById('ov-ss-file')?.click();
  });
  document.getElementById('ov-ss-file')?.addEventListener('change', (e) => {
    const file = e.target.files?.[0];
    if (file) submitScreenSyncImageFile(file);
    e.target.value = '';
  });
  document.getElementById('ov-act-squad')?.addEventListener('click', () => navTo('squad'));

  container.querySelectorAll('[data-ov-lvl]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const lv = Math.max(1, Math.min(79, Number(btn.dataset.ovLvl) || 1));
      state.settings.playerLevel = lv;
      saveSettingsNow();
      toast(`Уровень ЧВК установлен: ${lv}`, 'ok', 1800);
      renderOverview(container, navTo);
    });
  });

  document.getElementById('ov-ob-autosync')?.addEventListener('click', () => {
    if (!state.settings.autoScreenSyncEnabled) enableScreenSyncOneClick(container);
    postHost('screenSyncTrigger', { delayMs: 3000 });
    toast('Через 3 сек просканирую открытое окно EFT («Задачи»)!', 'info', 3400);
  });
  document.getElementById('ov-ob-checklist')?.addEventListener('click', () => {
    qFilterStatus = 'mine';
    state.openQuestsChecklistOnce = true;
    navTo('quests');
  });

  document.getElementById('ov-goon-card')?.addEventListener('click', (e) => {
    if (e.target.closest?.('.bento-mini-map, .card-link')) return;
    const mapNorm = e.currentTarget.dataset.goonMap;
    if (mapNorm) {
      state.selectedMap = mapNorm;
      state.mapLayers.bosses = true;
      navTo('maps');
    }
  });
  container.querySelectorAll('.bento-mini-map').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      state.selectedMap = btn.dataset.map;
      navTo('maps');
    });
  });

  container.querySelectorAll('[data-focus-task]').forEach((el) => {
    el.addEventListener('click', () => {
      state.selectedMap = el.dataset.focusMap;
      state.focusedTaskId = el.dataset.focusTask;
      navTo('maps');
    });
  });
  container.querySelectorAll('[data-ov-done]').forEach((btn) => {
    btn.addEventListener('click', () => {
      setTaskStatus(btn.dataset.ovDone, 'complete');
      window.dispatchEvent(new CustomEvent('raidcmd:badges'));
      renderOverview(container, navTo);
      toast('Квест отмечен выполненным', 'ok', 1800);
    });
  });
}

export function updateOverviewBaseStatusInPlace() {
  const baseOk = !!state.dataLoaded;
  const syncing = !!state.dataSyncing;
  const pct = Math.max(0, Math.min(100, Math.round(Number(state.dataSyncPct) || 0)));

  const statusEl = document.getElementById('ov-base-status');
  if (statusEl) {
    statusEl.style.color = syncing ? 'var(--accent-strong)' : (baseOk ? 'var(--text-dim)' : 'var(--warn)');
    statusEl.innerHTML = syncing
      ? `<span class="dot pulse"></span>Обновление ${pct}%…`
      : (baseOk ? 'База готова' : 'Нет базы');
  }
  const dotEl = document.getElementById('ov-base-dot');
  if (dotEl) {
    dotEl.className = `dot ${syncing ? 'pulse' : (baseOk ? 'ok' : 'off')}`;
  }
  const btnEl = document.getElementById('ov-chk-base');
  if (btnEl) {
    btnEl.disabled = syncing;
    btnEl.textContent = syncing ? `Обновление ${pct}%…` : (baseOk ? 'Обновить' : 'Скачать');
  }
}

// ---------------- 2. NEEDED ("ЧТО НУЖНО / НЕ ПРОДАВАЙ!") ----------------
let needSearch = '';
let needSource = 'all'; // all | quests | hideout | kappa
let needScope = 'mine'; // mine | all
let needScopeUserSet = false;
let needKappaOnly = false;
let needHideDone = false;

export function renderNeeded(container) {
  container.classList.remove('map-mode');
  const activeCount = state.progress.activeTasks.length;
  if (!needScopeUserSet) {
    needScope = activeCount > 0 ? 'mine' : 'all';
  }
  const activeSet = new Set(state.progress.activeTasks || []);

  const agg = {}; // itemId -> { id, total, sources: [{ kind, label, count, fir }] }
  const addNeed = (itemId, count, kind, label, fir = false) => {
    if (!itemId || count <= 0) return;
    if (!agg[itemId]) agg[itemId] = { id: itemId, total: 0, fir: false, sources: [] };
    agg[itemId].total += count;
    if (fir) agg[itemId].fir = true;
    agg[itemId].sources.push({ kind, label, count, fir });
  };

  // Quests: active only when scope === 'mine', otherwise all remaining
  for (const t of Object.values(state.tasksById || {})) {
    const st = getTaskStatus(t.id);
    if (needScope === 'mine') {
      if (!activeSet.has(t.id)) continue;
    } else {
      if (st === 'complete' || st === 'failed') continue;
      if (!matchesPlayerFaction(t)) continue;
    }
    if (needKappaOnly && !t.kappa) continue;
    for (const ob of t.objs || []) {
      const isItem = ob.item || ob.items?.length;
      if (ob.fir && ob.item) {
        addNeed(ob.item, ob.count || 1, 'quests', t.name, true);
      } else if (ob.fir && Array.isArray(ob.items)) {
        for (const iid of ob.items) addNeed(iid, ob.count || 1, 'quests', t.name, true);
      } else if (isItem && /найт|передат|сдат|find|hand over/i.test(ob.desc || '')) {
        const iid = ob.item || ob.items?.[0];
        if (iid) addNeed(iid, ob.count || 1, 'quests', t.name, !!ob.fir);
      }
    }
  }

  // Unbuilt hideout modules
  if (!needKappaOnly && (needScope === 'all' || needSource === 'hideout')) {
    for (const st of state.hideout || []) {
      const curLvl = state.progress.hideoutLevels?.[st.id] || 0;
      for (const lv of st.levels || []) {
        if (lv.level <= curLvl) continue;
        for (const ir of lv.items || []) {
          addNeed(ir.item, ir.count || 1, 'hideout', `${st.name} Ур.${lv.level}`, !!ir.fir);
        }
      }
    }
  }

  // Collector (Kappa)
  if (needScope === 'all' || needSource === 'kappa') {
    for (const cid of state.meta?.collectorItems || []) {
      if (state.progress.kappaFound?.[cid]) continue;
      addNeed(cid, 1, 'kappa', 'Коллекционер (Каппа)', true);
    }
  }

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Что сохранить</h1>
          <div class="page-sub">${needScope === 'mine' ? `Предметы для ваших активных квестов (${activeCount})` : 'Предметы для оставшихся квестов, Убежища и Коллекционера'}</div>
        </div>
        <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center">
          <div class="pill-tabs need-scope-tabs" id="nd-scope-tabs">
            <button class="pill-tab ${needScope === 'mine' ? 'active' : ''}" data-nscope="mine">Только мои активные (${activeCount})</button>
            <button class="pill-tab ${needScope === 'all' ? 'active' : ''}" data-nscope="all">Все будущие</button>
          </div>
          <div class="pill-tabs" id="nd-tabs">
            <button class="pill-tab ${needSource === 'all' ? 'active' : ''}" data-ns="all">Все</button>
            <button class="pill-tab ${needSource === 'quests' ? 'active' : ''}" data-ns="quests">Квесты</button>
            <button class="pill-tab ${needSource === 'hideout' ? 'active' : ''}" data-ns="hideout">Убежище</button>
            <button class="pill-tab ${needSource === 'kappa' ? 'active' : ''}" data-ns="kappa">Каппа</button>
          </div>
        </div>
      </div>

      <div class="toolbar">
        <input class="input" id="nd-search" placeholder="Поиск предмета..." value="${escapeHtml(needSearch)}" style="width:260px" />
        <label class="btn sm" style="gap:6px"><input type="checkbox" id="nd-kappa-only" ${needKappaOnly ? 'checked' : ''} style="accent-color:var(--brass)" /><span>Только Каппа</span></label>
        <label class="btn sm" style="gap:6px"><input type="checkbox" id="nd-hide-done" ${needHideDone ? 'checked' : ''} style="accent-color:var(--brass)" /><span>Скрыть собранные</span></label>
        <span class="mono" id="nd-count" style="font-size:11px;color:var(--text-dim);margin-left:auto"></span>
      </div>

      <div class="items-table-wrap">
        <table class="items-table">
          <thead>
            <tr>
              <th>Предмет</th>
              <th>Нужно</th>
              <th>В схроне</th>
              <th>Где требуется</th>
              <th>Цена</th>
            </tr>
          </thead>
          <tbody id="nd-tbody"></tbody>
        </table>
      </div>
    </div>
  `;

  const paint = () => {
    const tbody = document.getElementById('nd-tbody');
    const cntEl = document.getElementById('nd-count');
    if (!tbody) return;
    const q = needSearch.trim().toLowerCase();

    const rows = Object.values(agg)
      .filter((r) => {
        if (needSource !== 'all' && !r.sources.some((s) => s.kind === needSource)) return false;
        const have = Number(state.progress.objectiveCounts?.[`need_${r.id}`] || 0);
        if (needHideDone && have >= r.total) return false;
        const it = state.itemsById[r.id];
        if (q) {
          const hit = (it?.n || r.id).toLowerCase().includes(q)
            || (it?.s || '').toLowerCase().includes(q)
            || r.sources.some((s) => s.label.toLowerCase().includes(q));
          if (!hit) return false;
        }
        return true;
      })
      .sort((a, b) => {
        const ha = Number(state.progress.objectiveCounts?.[`need_${a.id}`] || 0) >= a.total ? 1 : 0;
        const hb = Number(state.progress.objectiveCounts?.[`need_${b.id}`] || 0) >= b.total ? 1 : 0;
        return ha - hb || (b.fir ? 1 : 0) - (a.fir ? 1 : 0) || b.total - a.total;
      });

    if (cntEl) cntEl.textContent = rows.length > 100 ? `Показано 100 из ${rows.length}` : `Показано ${rows.length}`;

    tbody.innerHTML = rows.slice(0, 100).map((r) => {
      const it = state.itemsById[r.id] || { n: r.id };
      const iconSrc = safeUrl(it.ic);
      const have = Number(state.progress.objectiveCounts?.[`need_${r.id}`] || 0);
      const done = have >= r.total;
      const srcHtml = r.sources.slice(0, 3).map((s) => `<span class="tag ${s.kind === 'kappa' ? 'kappa' : s.kind === 'hideout' ? 'active' : ''}">${escapeHtml(s.label)} ×${s.count}${s.fir ? ' [FIR]' : ''}</span>`).join(' ');
      const extra = r.sources.length > 3 ? `<span class="tag">+${r.sources.length - 3}</span>` : '';
      return `
        <tr style="${done ? 'opacity:0.55' : ''}">
          <td>
            <div class="item-cell">
              ${iconSrc ? `<img src="${escapeHtml(iconSrc)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:600">${escapeHtml(it.n)} ${r.fir ? '<span class="tag fir">[FIR]</span>' : ''}</div>
                <div style="font-size:11.5px;color:var(--text-dim)">${escapeHtml(it.s || '')}</div>
              </div>
            </div>
          </td>
          <td class="mono" style="font-weight:700;color:var(--brass-strong)">×${r.total}</td>
          <td>
            <div class="need-counter">
              <button class="btn sm" data-nd-dec="${escapeHtml(r.id)}" style="padding:2px 7px">−</button>
              <span class="mono" style="min-width:28px;text-align:center;color:${done ? '#6ad48a' : 'var(--text)'}">${have}</span>
              <button class="btn sm" data-nd-inc="${escapeHtml(r.id)}" style="padding:2px 7px">+</button>
            </div>
          </td>
          <td style="max-width:340px"><div style="display:flex;flex-wrap:wrap;gap:4px">${srcHtml}${extra}</div></td>
          <td class="mono">${formatRub(it.p || it.t)}</td>
        </tr>`;
    }).join('') || `<tr><td colspan="5" class="empty-state">${needScope === 'mine' && activeCount === 0 ? 'Пока 0 активных квестов — отметьте свои задания в разделе «Квесты» или переключитесь на «Все будущие».' : 'Всё собрано или база не загружена'}</td></tr>`;

    tbody.querySelectorAll('[data-nd-inc]').forEach((b) => {
      b.addEventListener('click', () => {
        const k = `need_${b.dataset.ndInc}`;
        state.progress.objectiveCounts[k] = Number(state.progress.objectiveCounts[k] || 0) + 1;
        scheduleSaveProgress();
        paint();
      });
    });
    tbody.querySelectorAll('[data-nd-dec]').forEach((b) => {
      b.addEventListener('click', () => {
        const k = `need_${b.dataset.ndDec}`;
        state.progress.objectiveCounts[k] = Math.max(0, Number(state.progress.objectiveCounts[k] || 0) - 1);
        scheduleSaveProgress();
        paint();
      });
    });
  };

  container.querySelectorAll('#nd-scope-tabs button').forEach((btn) => {
    btn.addEventListener('click', () => {
      needScope = btn.dataset.nscope || 'mine';
      needScopeUserSet = true;
      renderNeeded(container);
    });
  });
  container.querySelectorAll('#nd-tabs button').forEach((btn) => {
    btn.addEventListener('click', () => {
      needSource = btn.dataset.ns;
      renderNeeded(container);
    });
  });
  document.getElementById('nd-search')?.addEventListener('input', (e) => { needSearch = e.target.value; paint(); });
  document.getElementById('nd-kappa-only')?.addEventListener('change', (e) => { needKappaOnly = e.target.checked; renderNeeded(container); });
  document.getElementById('nd-hide-done')?.addEventListener('change', (e) => { needHideDone = e.target.checked; paint(); });
  paint();
}

// ---------------- 3. QUESTS + ACHIEVEMENTS/PRESTIGE + SEASON PERKS ----------------
let qSubView = 'quests'; // quests | extras | season
let qFilterStatus = 'mine'; // mine | available | kappa | complete | all
let qFilterTrader = '';
let qFilterMap = '';
let qSearch = '';
let qShowDeferred = false;
let qShowConditional = false;
let qStarterOpenChecklist = false;
let qStarterTrader = '';
let qStarterSearch = '';
const qStarterPicked = new Set();

const TRADER_LL_MIN_LEVEL = {
  '5935c25fb3acc3127c3d8cd9': { 2: 8, 3: 23, 4: 37 },  // Миротворец (Сезон 2: ЛЛ2 с 8)
  '54cb57776803fa99248b456e': { 2: 13, 3: 24, 4: 35 }, // Терапевт
  '54cb50c76803fa8b248b4571': { 2: 15, 3: 26, 4: 36 }, // Прапор
  '58330581ace78e27b8b10cee': { 2: 15, 3: 28, 4: 38 }, // Лыжник
  '5ac3b934156ae10c4430e83c': { 2: 17, 3: 32, 4: 42 }, // Барахольщик
  '5a7c2eca46aef81a7ca2145d': { 2: 20, 3: 30, 4: 40 }, // Механик
  '5c0647fdd443bc2504c2d371': { 2: 15, 3: 22, 4: 33 }, // Егерь
  '6617beeaa9cfa777ca915b7c': { 2: 15, 3: 25, 4: 35 }, // Реф
};

function minLevelForTraderLL(traderId, ll) {
  const row = TRADER_LL_MIN_LEVEL[traderId];
  if (row && row[ll]) return row[ll];
  if (ll === 2) return 15;
  if (ll === 3) return 26;
  if (ll >= 4) return 36;
  return 1;
}

function isTaskLockedByConditions(task, myLvl, completedSet) {
  if (!task) return false;
  if (Array.isArray(task.trReq)) {
    for (const r of task.trReq) {
      if (!r || typeof r !== 'object') continue;
      const rType = String(r.type || '').toLowerCase();
      const op = String(r.op || '>=').trim();
      if (rType === 'level' || r.level !== undefined) {
        const lv = Number(r.level ?? r.val ?? 1);
        if ((op === '' || op === '>=' || op === '>') && lv >= 2 && myLvl < minLevelForTraderLL(r.trader, lv)) {
          return true;
        }
      } else if (rType === 'reputation') {
        const val = Number(r.val ?? r.level ?? 0);
        if (val >= 0.35 && completedSet.size < 5) {
          return true;
        }
      }
    }
  }
  if (Array.isArray(task.otherReq)) {
    let traderDoneCount = -1;
    for (const r of task.otherReq) {
      if (!r || typeof r !== 'object') continue;
      const type = String(r.type || '');
      if (type === 'globalVariable') {
        const val = Number(r.val ?? 0);
        if (val >= 1) {
          if (traderDoneCount < 0) {
            traderDoneCount = 0;
            for (const cid of completedSet) {
              if (state.tasksById[cid]?.trader === task.trader) traderDoneCount++;
            }
          }
          if (traderDoneCount < val && completedSet.size < val) return true;
        }
      } else if (type === 'dialogue') {
        if ((task.minLvl || 0) === 0 && completedSet.size < 3) {
          return true;
        }
      }
    }
  }
  return false;
}

function getTaskPrereqs(task) {
  const raw = task?.reqs || task?.req || task?.pre || task?.prev || task?.taskRequirements || [];
  if (!Array.isArray(raw)) return [];
  return raw.map((x) => (typeof x === 'string' ? x : (x?.task?.id || x?.task || x?.id || ''))).filter(Boolean);
}

function getCompleteOnlyPrereqs(task) {
  if (task && Array.isArray(task.reqDetails)) {
    const out = [];
    for (const d of task.reqDetails) {
      if (!d || typeof d !== 'object') continue;
      const tid = typeof d.task === 'string' ? d.task : (d.task?.id || d.id || '');
      if (!tid) continue;
      const sts = Array.isArray(d.status)
        ? d.status.map((s) => String(s || '').toLowerCase())
        : (typeof d.status === 'string' ? [d.status.toLowerCase()] : []);
      if (sts.includes('complete') && !sts.includes('failed')) {
        out.push(tid);
      }
    }
    return [...new Set(out)];
  }
  return [...new Set(getTaskPrereqs(task))];
}

function matchesPlayerFaction(task) {
  const pf = String(state.settings.pmcFaction || '').toUpperCase();
  if (pf !== 'USEC' && pf !== 'BEAR') return true;
  const tf = String(task?.faction || '').toUpperCase();
  if (!tf || tf === 'ANY') return true;
  return tf === pf;
}

function formatOpRu(op) {
  const s = String(op || '>=').trim();
  if (s === '>=') return '≥';
  if (s === '<=') return '≤';
  if (s === '==' || s === '=') return '=';
  return s;
}

function getTaskUnlockHint(task) {
  const otherBadges = [];
  const trBadges = [];
  let hasDialogue = false;
  let hasGlobalVar = false;

  if (Array.isArray(task?.otherReq)) {
    for (const r of task.otherReq) {
      if (!r || typeof r !== 'object') continue;
      const type = String(r.type || '');
      if (type === 'globalVariable') {
        hasGlobalVar = true;
        const hasVal = r.val !== undefined && r.val !== null && r.val !== '';
        const opSym = formatOpRu(r.op || '>=');
        const label = hasVal ? `нужно ${opSym}${r.val} кв.` : 'скрытое условие';
        const title = r.varId ? `Условие EFT: ${r.varId}` : 'Требуется выполнить предыдущие задания/условие';
        otherBadges.push({ text: label, kind: 'var', title });
      } else if (type === 'dialogue') {
        hasDialogue = true;
        const trNames = Array.isArray(r.traders)
          ? r.traders.map((tid) => state.tradersById[tid]?.name || tid).filter(Boolean).join(', ')
          : '';
        otherBadges.push({
          text: 'диалог',
          kind: 'dialogue',
          title: trNames ? `Открывается диалогом (${trNames})` : 'Открывается диалогом с торговцем',
        });
      }
    }
  }

  if (Array.isArray(task?.trReq)) {
    for (const r of task.trReq) {
      if (!r || typeof r !== 'object') continue;
      const trName = state.tradersById[r.trader]?.name || '';
      const rType = String(r.type || '').toLowerCase();
      const opSym = formatOpRu(r.op || '>=');
      if (rType === 'reputation') {
        const val = r.val ?? r.level ?? 0;
        const txt = `Реп. ${opSym} ${val}`;
        trBadges.push({
          text: trName ? `${trName}: ${txt}` : txt,
          kind: 'tr',
          title: `Требуется репутация ${trName || 'торговца'} ${opSym} ${val}`,
        });
      } else if (rType === 'level' || r.level !== undefined) {
        const lv = r.level ?? r.val ?? 1;
        const txt = (!r.op || r.op === '>=') ? `ЛЛ ${lv}` : `ЛЛ ${opSym} ${lv}`;
        trBadges.push({
          text: trName ? `${trName} ${txt}` : txt,
          kind: 'tr',
          title: `Требуется уровень доверия ${trName || 'торговца'} ${opSym} ${lv}`,
        });
      }
    }
  }

  return {
    otherBadges,
    trBadges,
    badges: [...otherBadges, ...trBadges],
    hasDialogue,
    hasGlobalVar,
    hasOther: otherBadges.length > 0,
  };
}

function areTaskReqsMet(task, completedSet, activeSet, failedSet) {
  if (task && Array.isArray(task.reqDetails) && task.reqDetails.length > 0) {
    for (const d of task.reqDetails) {
      if (!d || typeof d !== 'object') continue;
      const pid = typeof d.task === 'string' ? d.task : (d.task?.id || d.id || '');
      if (!pid || !state.tasksById[pid]) continue;
      const sts = Array.isArray(d.status)
        ? d.status.map((s) => String(s || '').toLowerCase())
        : (typeof d.status === 'string' ? [d.status.toLowerCase()] : []);
      if (sts.length === 0) {
        if (!completedSet.has(pid)) return false;
        continue;
      }
      const ok = sts.some((s) => (
        (s === 'complete' && completedSet.has(pid))
        || (s === 'active' && activeSet.has(pid))
        || (s === 'failed' && failedSet.has(pid))
      ));
      if (!ok) return false;
    }
    return true;
  }
  const prereqs = getTaskPrereqs(task);
  return !prereqs.some((pid) => state.tasksById[pid] && !completedSet.has(pid));
}

function getAvailableSortTier(task) {
  const hint = getTaskUnlockHint(task);
  if (hint.hasGlobalVar) return 3;
  if (hint.hasDialogue) return 2;
  if ((task.minLvl || 0) <= 0) return 1;
  return 0;
}

function collectUncompletedCompleteOnlyAncestors(taskId) {
  const visited = new Set([taskId]);
  const queue = [taskId];
  const missing = [];
  const completedSet = new Set(state.progress.completedTasks || []);
  while (queue.length > 0) {
    const curId = queue.shift();
    const cur = state.tasksById[curId];
    if (!cur) continue;
    for (const pid of getCompleteOnlyPrereqs(cur)) {
      if (visited.has(pid)) continue;
      visited.add(pid);
      if (!state.tasksById[pid]) continue;
      if (!completedSet.has(pid)) missing.push(pid);
      queue.push(pid);
    }
  }
  return missing;
}

function snapshotProgressTasks() {
  return {
    activeTasks: [...(state.progress.activeTasks || [])],
    completedTasks: [...(state.progress.completedTasks || [])],
    failedTasks: [...(state.progress.failedTasks || [])],
    deferredTasks: [...(state.progress.deferredTasks || [])],
  };
}

function restoreProgressTasks(snap) {
  if (!snap) return;
  state.progress.activeTasks = [...snap.activeTasks];
  state.progress.completedTasks = [...snap.completedTasks];
  state.progress.failedTasks = [...snap.failedTasks];
  state.progress.deferredTasks = [...snap.deferredTasks];
  scheduleSaveProgress();
  window.dispatchEvent(new CustomEvent('raidcmd:badges'));
}

function countAvailableTasks() {
  const myLvl = Number(state.settings.playerLevel || 1);
  const completedSet = new Set(state.progress.completedTasks || []);
  const activeSet = new Set(state.progress.activeTasks || []);
  const failedSet = new Set(state.progress.failedTasks || []);
  const deferredSet = new Set(state.progress.deferredTasks || []);
  let avail = 0;
  for (const t of Object.values(state.tasksById || {})) {
    if (getTaskStatus(t.id) !== 'none') continue;
    if (deferredSet.has(t.id)) continue;
    if (!matchesPlayerFaction(t)) continue;
    if ((t.minLvl || 0) > myLvl) continue;
    if (!areTaskReqsMet(t, completedSet, activeSet, failedSet)) continue;
    avail++;
  }
  return avail;
}

function buildOtherModeHintHtml() {
  const curMode = state.settings.gameMode || 'regular';
  const curTotal = (state.progress.activeTasks?.length || 0) + (state.progress.completedTasks?.length || 0);
  if (curTotal > 0) return '';
  const counts = state.modeProgressCounts || {};
  const other = Object.entries(counts)
    .filter(([m, c]) => m !== curMode && c && ((Number(c.active) || 0) + (Number(c.completed) || 0) > 0))
    .sort((a, b) => ((Number(b[1].active) || 0) + (Number(b[1].completed) || 0)) - ((Number(a[1].active) || 0) + (Number(a[1].completed) || 0)))[0];
  if (!other) return '';
  const [m, c] = other;
  const act = Number(c.active) || 0;
  const done = Number(c.completed) || 0;
  return `
    <div class="qs-mode-hint">
      <span>В режиме <b>${escapeHtml(modeLabel(m))}</b> уже есть сохранённый прогресс (${act} акт. / ${done} вып.).</span>
      <button type="button" class="btn sm" data-switch-mode="${escapeHtml(m)}">Переключить →</button>
    </div>
  `;
}

function bindOtherModeHint(container) {
  container.querySelectorAll('[data-switch-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const targetMode = btn.dataset.switchMode;
      if (targetMode) postHost('setMode', { mode: targetMode });
    });
  });
}

export function renderQuests(container, navTo) {
  container.classList.remove('map-mode');
  if (state.openQuestsChecklistOnce) {
    state.openQuestsChecklistOnce = false;
    qFilterStatus = 'mine';
    qStarterOpenChecklist = true;
  }
  const traders = Object.values(state.tradersById).sort((a, b) => a.name.localeCompare(b.name, 'ru'));
  const maps = getPlayableMaps();
  const hasSeason = !!state.season || state.settings.gameMode === 'pvp-season';
  const totalTasks = Object.keys(state.tasksById || {}).length;
  const curFaction = String(state.settings.pmcFaction || '').toUpperCase();

  // Build reverse chain map (prev -> next[])
  const nextByTask = {};
  for (const t of Object.values(state.tasksById || {})) {
    for (const preId of getTaskPrereqs(t)) {
      if (!nextByTask[preId]) nextByTask[preId] = [];
      nextByTask[preId].push(t.id);
    }
  }

  container.innerHTML = `
    <div class="page">
      <div class="page-header compact-header">
        <div class="header-title-inline">
          <h1 class="page-title">Квесты</h1>
          <label class="q-lvl-pill" title="Уровень ЧВК — фильтрует вкладку «Доступные»">
            <span>Ур.</span>
            <input class="q-lvl-input mono" id="q-player-level" type="number" min="1" max="79" value="${Number(state.settings.playerLevel || 1)}" />
          </label>
          <select class="select q-faction-pill" id="q-faction" title="Фракция ЧВК">
            <option value="" ${!curFaction ? 'selected' : ''}>Любая</option>
            <option value="USEC" ${curFaction === 'USEC' ? 'selected' : ''}>USEC</option>
            <option value="BEAR" ${curFaction === 'BEAR' ? 'selected' : ''}>BEAR</option>
          </select>
          <span class="header-count-muted mono"><b id="q-sub-active">${state.progress.activeTasks.length}</b> акт · <b id="q-sub-done">${state.progress.completedTasks.length}</b> сд</span>
        </div>
        <div class="header-right-inline">
          ${buildScreenSyncPillHtml()}
          <div class="pill-tabs" id="q-sub-tabs">
            <button type="button" class="pill-tab ${qSubView === 'quests' ? 'active' : ''}" data-sv="quests">Квесты</button>
            <button type="button" class="pill-tab ${qSubView === 'extras' ? 'active' : ''}" data-sv="extras">Ачивки</button>
            ${hasSeason ? `<button type="button" class="pill-tab ${qSubView === 'season' ? 'active' : ''}" data-sv="season">Сезон</button>` : ''}
          </div>
          <button type="button" class="btn sm ghost" id="q-scan-logs" title="Проверить новые события из логов EFT">Логи</button>
          <button type="button" class="btn sm ghost subtle-danger" id="q-clear-all" title="Сбросить прогресс квестов текущего режима">Сброс</button>
        </div>
      </div>
      <div id="ss-preview-mount">${buildScreenSyncPreviewHtml()}</div>
      ${buildLegacyLogImportBannerHtml()}
      <div id="q-sub-body"></div>
    </div>
  `;

  bindScreenSyncPill(container, navTo);
  bindLegacyLogImportBanner(container, () => renderQuests(container, navTo));
  bindScreenSyncPreview(container, () => renderQuests(container, navTo));
  container.querySelectorAll('#q-sub-tabs button').forEach((btn) => {
    btn.addEventListener('click', () => {
      qSubView = btn.dataset.sv;
      renderQuests(container, navTo);
    });
  });

  const subBody = document.getElementById('q-sub-body');
  if (qSubView === 'extras') { renderExtrasView(subBody); bindCommonHeader(); return; }
  if (qSubView === 'season' && hasSeason) { renderSeasonPerksView(subBody); bindCommonHeader(); return; }

  subBody.innerHTML = `
    <div class="toolbar">
      <div class="pill-tabs" id="q-status-tabs">
        <button class="pill-tab ${qFilterStatus === 'mine' ? 'active' : ''}" data-st="mine" id="qt-mine">Мои (${state.progress.activeTasks.length})</button>
        <button class="pill-tab ${qFilterStatus === 'available' ? 'active' : ''}" data-st="available" id="qt-available">Доступные</button>
        <button class="pill-tab ${qFilterStatus === 'kappa' ? 'active' : ''}" data-st="kappa">Каппа</button>
        ${state.settings.gameMode === 'pvp-season' ? `<button class="pill-tab ${qFilterStatus === 'season' ? 'active' : ''}" data-st="season">UNTAR S2</button>` : ''}
        <button class="pill-tab ${qFilterStatus === 'complete' ? 'active' : ''}" data-st="complete" id="qt-complete">Выполнены (${state.progress.completedTasks.length})</button>
        <button class="pill-tab ${qFilterStatus === 'all' ? 'active' : ''}" data-st="all">Все (${totalTasks})</button>
      </div>
      <input class="input" id="q-search" type="text" placeholder="Поиск по названию или цели..." value="${escapeHtml(qSearch)}" style="width:215px" />
      <select class="select" id="q-trader">
        <option value="">Все торговцы</option>
        ${traders.map((tr) => `<option value="${escapeHtml(tr.id)}" ${qFilterTrader === tr.id ? 'selected' : ''}>${escapeHtml(tr.name)}</option>`).join('')}
      </select>
      <select class="select" id="q-map">
        <option value="">Все карты</option>
        ${maps.map((m) => `<option value="${escapeHtml(m.id)}" ${qFilterMap === m.id ? 'selected' : ''}>${escapeHtml(m.name)}</option>`).join('')}
      </select>
      <label class="btn sm hidden" id="q-show-deferred-wrap" style="gap:6px" title="Показать отложенные кнопкой «Не сейчас»"><input type="checkbox" id="q-show-deferred" ${qShowDeferred ? 'checked' : ''} style="accent-color:var(--brass)" /><span id="q-show-deferred-lbl">Показать скрытые</span></label>
      <label class="btn sm hidden" id="q-show-cond-wrap" style="gap:6px" title="Показать квесты со скрытыми условиями (ЛЛ торговца, репутация, globalVariable, диалог)"><input type="checkbox" id="q-show-conditional" ${qShowConditional ? 'checked' : ''} style="accent-color:var(--brass)" /><span id="q-show-cond-lbl">С условиями</span></label>
      <span class="mono" id="q-count" style="font-size:11px;color:var(--text-dim);margin-left:auto"></span>
    </div>
    <div id="q-mine-hint"></div>
    <div id="q-grid" class="quest-grid"></div>
  `;

  const countAvailableStats = () => {
    const myLvl = Number(state.settings.playerLevel || 1);
    const completedSet = new Set(state.progress.completedTasks || []);
    const activeSet = new Set(state.progress.activeTasks || []);
    const failedSet = new Set(state.progress.failedTasks || []);
    const deferredSet = new Set(state.progress.deferredTasks || []);
    let availCnt = 0;
    let condHiddenCnt = 0;
    for (const t of Object.values(state.tasksById || {})) {
      if (getTaskStatus(t.id) !== 'none') continue;
      if (!qShowDeferred && deferredSet.has(t.id)) continue;
      if (!matchesPlayerFaction(t)) continue;
      if ((t.minLvl || 0) > myLvl) continue;
      if (!areTaskReqsMet(t, completedSet, activeSet, failedSet)) continue;
      if (isTaskLockedByConditions(t, myLvl, completedSet)) {
        condHiddenCnt++;
        if (!qShowConditional) continue;
      }
      availCnt++;
    }
    return { availCnt, condHiddenCnt };
  };

  const updateQuestCounters = () => {
    const actCnt = state.progress.activeTasks.length;
    const doneCnt = state.progress.completedTasks.length;
    const defCnt = (state.progress.deferredTasks || []).length;
    const { availCnt, condHiddenCnt } = countAvailableStats();

    const subA = document.getElementById('q-sub-active');
    const subD = document.getElementById('q-sub-done');
    if (subA) subA.textContent = String(actCnt);
    if (subD) subD.textContent = String(doneCnt);

    const tMine = document.getElementById('qt-mine');
    const tDone = document.getElementById('qt-complete');
    const tAvail = document.getElementById('qt-available');
    if (tMine) tMine.textContent = `Мои (${actCnt})`;
    if (tDone) tDone.textContent = `Выполнены (${doneCnt})`;
    if (tAvail) tAvail.textContent = `Доступные (${availCnt})`;

    const defWrap = document.getElementById('q-show-deferred-wrap');
    const defLbl = document.getElementById('q-show-deferred-lbl');
    if (defWrap) defWrap.classList.toggle('hidden', qFilterStatus !== 'available' || defCnt === 0);
    if (defLbl) defLbl.textContent = `Показать скрытые (${defCnt})`;

    const condWrap = document.getElementById('q-show-cond-wrap');
    const condLbl = document.getElementById('q-show-cond-lbl');
    if (condWrap) condWrap.classList.toggle('hidden', qFilterStatus !== 'available' || condHiddenCnt === 0);
    if (condLbl) condLbl.textContent = `С условиями (${condHiddenCnt})`;
    return { actCnt, doneCnt, availCnt, defCnt, condHiddenCnt };
  };

  function bindCommonHeader() {
    document.getElementById('q-player-level')?.addEventListener('change', (e) => {
      const val = Math.max(1, Math.min(79, parseInt(e.target.value, 10) || 1));
      state.settings.playerLevel = val;
      e.target.value = String(val);
      saveSettingsNow();
      if (qSubView === 'quests') paintList();
    });
    document.getElementById('q-faction')?.addEventListener('change', (e) => {
      state.settings.pmcFaction = e.target.value || '';
      saveSettingsNow();
      if (qSubView === 'quests') paintList();
    });
    document.getElementById('q-scan-logs')?.addEventListener('click', () => postHost('scanPastLogs'));
    document.getElementById('q-clear-all')?.addEventListener('click', async () => {
      const ok = window.__confirmModal
        ? await window.__confirmModal('Сброс прогресса', 'Сбросить отмеченные квесты в текущем режиме?')
        : true;
      if (!ok) return;
      state.progress.activeTasks = [];
      state.progress.completedTasks = [];
      state.progress.failedTasks = [];
      state.progress.deferredTasks = [];
      scheduleSaveProgress();
      window.dispatchEvent(new CustomEvent('raidcmd:badges'));
      renderQuests(container, navTo);
    });
  }
  bindCommonHeader();

  const renderStarterCard = (grid) => {
    grid.innerHTML = `
      <div class="qs-card" style="grid-column:1/-1">
        <div class="qs-card-head">
          <div>
            <h3>Пока 0 активных квестов — настроим за 15 секунд</h3>
            <p>Выберите самый удобный способ, чтобы видеть только свои задачи на картах и в «Что нужно».</p>
          </div>
          <span class="tag brass-soft">Ур. ${Number(state.settings.playerLevel || 1)}</span>
        </div>
        ${buildOtherModeHintHtml()}
        <div class="qs-options-grid">
          <div class="qs-opt">
            <div class="qs-opt-title">1. Авто-подхват с экрана EFT</div>
            <div class="qs-opt-desc">Откройте вкладку «Задачи» в игре — помощник сам считает квесты прямо с экрана.</div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:auto">
              <button type="button" class="btn sm primary" id="qs-opt-autosync">${state.settings.autoScreenSyncEnabled ? `Сканировать сейчас (${escapeHtml(state.settings.hotkeys?.screenSync || 'F6')})` : 'Включить авто-подхват'}</button>
            </div>
          </div>
          <div class="qs-opt">
            <div class="qs-opt-title">2. Выбрать по торговцам</div>
            <div class="qs-opt-desc">Быстрый компактный список галочек по каждому торговцу — без тяжёлых карточек.</div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:auto">
              <button type="button" class="btn sm ${qStarterOpenChecklist ? 'primary' : ''}" id="qs-opt-checklist">${qStarterOpenChecklist ? 'Скрыть список' : 'Открыть чек-лист'}</button>
            </div>
          </div>
          <div class="qs-opt">
            <div class="qs-opt-title">3. Свежий вайп (Ур. 1)</div>
            <div class="qs-opt-desc">Сразу поставим 1-й уровень и покажем настоящие стартовые задания по порядку.</div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:auto">
              <button type="button" class="btn sm" id="qs-opt-wipe">Начать с Ур. 1 →</button>
            </div>
          </div>
        </div>
        <div id="qs-checklist-panel" class="${qStarterOpenChecklist ? '' : 'hidden'}">
          <div class="qs-trader-chips" id="qs-trader-chips">
            <button type="button" class="qs-trader-chip ${!qStarterTrader ? 'active' : ''}" data-qst="">Все</button>
            ${traders.map((tr) => `<button type="button" class="qs-trader-chip ${qStarterTrader === tr.id ? 'active' : ''}" data-qst="${escapeHtml(tr.id)}">${escapeHtml(tr.name)}</button>`).join('')}
          </div>
          <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin:8px 0">
            <input class="input" id="qs-cl-search" placeholder="Быстрый поиск квеста..." value="${escapeHtml(qStarterSearch)}" style="flex:1;min-width:200px" />
            <span class="mono" id="qs-cl-picked" style="font-size:11px;color:var(--brass-strong)">Выбрано: ${qStarterPicked.size}</span>
            <button type="button" class="btn sm primary" id="qs-cl-apply" ${qStarterPicked.size === 0 ? 'disabled' : ''}>Отметить и перейти</button>
          </div>
          <div class="qs-checklist" id="qs-cl-rows"></div>
        </div>
      </div>
    `;

    bindOtherModeHint(grid);

    grid.querySelector('#qs-opt-autosync')?.addEventListener('click', () => {
      if (state.settings.autoScreenSyncEnabled) {
        postHost('screenSyncTrigger', { delayMs: 3000 });
        toast('Откройте «Задачи» в EFT — просканирую через 3 сек!', 'info', 3600);
      } else {
        enableScreenSyncOneClick(container);
        renderStarterCard(grid);
      }
    });
    grid.querySelector('#qs-opt-checklist')?.addEventListener('click', () => {
      qStarterOpenChecklist = !qStarterOpenChecklist;
      renderStarterCard(grid);
    });
    grid.querySelector('#qs-opt-wipe')?.addEventListener('click', () => {
      state.settings.playerLevel = 1;
      const lvlInp = document.getElementById('q-player-level');
      if (lvlInp) lvlInp.value = '1';
      saveSettingsNow();
      qFilterStatus = 'available';
      subBody.querySelectorAll('#q-status-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.st === 'available'));
      paintList();
    });

    const paintChecklist = () => {
      const rowsEl = grid.querySelector('#qs-cl-rows');
      const pickedEl = grid.querySelector('#qs-cl-picked');
      const applyBtn = grid.querySelector('#qs-cl-apply');
      if (pickedEl) pickedEl.textContent = `Выбрано: ${qStarterPicked.size}`;
      if (applyBtn) applyBtn.disabled = qStarterPicked.size === 0;
      if (!rowsEl) return;

      const sTerm = qStarterSearch.trim().toLowerCase();
      const rows = Object.values(state.tasksById || {})
        .filter((t) => {
          if (getTaskStatus(t.id) === 'complete') return false;
          if (!matchesPlayerFaction(t)) return false;
          if (qStarterTrader && t.trader !== qStarterTrader) return false;
          if (sTerm && !t.name.toLowerCase().includes(sTerm)) return false;
          return true;
        })
        .sort((a, b) => getAvailableSortTier(a) - getAvailableSortTier(b) || (a.minLvl || 0) - (b.minLvl || 0) || a.name.localeCompare(b.name, 'ru'));

      rowsEl.innerHTML = rows.slice(0, 120).map((t) => {
        const checked = qStarterPicked.has(t.id);
        const trName = state.tradersById[t.trader]?.name || '';
        return `
          <label class="qs-checklist-row ${checked ? 'checked' : ''}">
            <input type="checkbox" data-qs-tid="${escapeHtml(t.id)}" ${checked ? 'checked' : ''} style="accent-color:var(--brass)" />
            <span class="qs-cl-name">${escapeHtml(t.name)}</span>
            <span class="qs-cl-meta mono">${escapeHtml(trName)} · Ур. ${t.minLvl || 0}</span>
          </label>
        `;
      }).join('') || `<div class="empty-state" style="padding:12px">Квесты не найдены.</div>`;

      rowsEl.querySelectorAll('input[data-qs-tid]').forEach((cb) => {
        cb.addEventListener('change', () => {
          const tid = cb.dataset.qsTid;
          if (cb.checked) qStarterPicked.add(tid);
          else qStarterPicked.delete(tid);
          cb.closest('.qs-checklist-row')?.classList.toggle('checked', cb.checked);
          const pEl = grid.querySelector('#qs-cl-picked');
          const aBtn = grid.querySelector('#qs-cl-apply');
          if (pEl) pEl.textContent = `Выбрано: ${qStarterPicked.size}`;
          if (aBtn) aBtn.disabled = qStarterPicked.size === 0;
        });
      });
    };

    grid.querySelectorAll('.qs-trader-chip').forEach((chip) => {
      chip.addEventListener('click', () => {
        qStarterTrader = chip.dataset.qst || '';
        grid.querySelectorAll('.qs-trader-chip').forEach((c) => c.classList.toggle('active', c === chip));
        paintChecklist();
      });
    });
    grid.querySelector('#qs-cl-search')?.addEventListener('input', (e) => {
      qStarterSearch = e.target.value;
      paintChecklist();
    });
    grid.querySelector('#qs-cl-apply')?.addEventListener('click', () => {
      if (qStarterPicked.size === 0) return;
      const count = qStarterPicked.size;
      const ids = [...qStarterPicked];
      for (const tid of ids) setTaskStatus(tid, 'active');
      qStarterPicked.clear();
      qStarterOpenChecklist = false;
      window.dispatchEvent(new CustomEvent('raidcmd:badges'));
      toast(`Добавлено активных квестов: ${count}`, 'ok', 2800);
      paintList();
    });

    if (qStarterOpenChecklist) paintChecklist();
  };

  const paintList = () => {
    const grid = document.getElementById('q-grid');
    const cntEl = document.getElementById('q-count');
    const mineHintEl = document.getElementById('q-mine-hint');
    if (!grid) return;

    const { actCnt, availCnt } = updateQuestCounters();

    if (qFilterStatus === 'mine' && actCnt === 0) {
      if (cntEl) cntEl.textContent = '';
      if (mineHintEl) mineHintEl.innerHTML = '';
      renderStarterCard(grid);
      return;
    }

    if (mineHintEl) {
      if (qFilterStatus === 'mine' && actCnt > 0 && availCnt > 0) {
        mineHintEl.innerHTML = `<div class="qs-more-bar"><span>Показаны только ваши активные задания.</span><button type="button" class="qs-more-link" id="q-show-avail-link">Показать доступные (+${availCnt}) →</button></div>`;
        mineHintEl.querySelector('#q-show-avail-link')?.addEventListener('click', () => {
          qFilterStatus = 'available';
          subBody.querySelectorAll('#q-status-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.st === 'available'));
          paintList();
        });
      } else {
        mineHintEl.innerHTML = '';
      }
    }

    const term = qSearch.trim().toLowerCase();
    const myLvl = Number(state.settings.playerLevel || 1);
    const completedSet = new Set(state.progress.completedTasks || []);
    const activeSet = new Set(state.progress.activeTasks || []);
    const failedSet = new Set(state.progress.failedTasks || []);
    const deferredSet = new Set(state.progress.deferredTasks || []);

    const list = Object.values(state.tasksById)
      .filter((t) => {
        const st = getTaskStatus(t.id);
        if (qFilterStatus === 'mine' && st !== 'active') return false;
        if (qFilterStatus === 'complete' && st !== 'complete') return false;
        if (qFilterStatus === 'kappa') {
          if (!t.kappa) return false;
          if (!matchesPlayerFaction(t)) return false;
        }
        if (qFilterStatus === 'season') {
          if (!t.isSeasonQuest) return false;
        }
        if (qFilterStatus === 'available') {
          if (st !== 'none') return false;
          if (!qShowDeferred && deferredSet.has(t.id)) return false;
          if (!matchesPlayerFaction(t)) return false;
          if ((t.minLvl || 0) > myLvl) return false;
          if (!areTaskReqsMet(t, completedSet, activeSet, failedSet)) return false;
          if (!qShowConditional && isTaskLockedByConditions(t, myLvl, completedSet)) return false;
        }
        if (qFilterTrader && t.trader !== qFilterTrader) return false;
        if (qFilterMap && t.map !== qFilterMap && !t.maps?.includes(qFilterMap)) return false;
        if (term) {
          const hit = t.name.toLowerCase().includes(term) || (t.objs || []).some((o) => o.desc.toLowerCase().includes(term));
          if (!hit) return false;
        }
        return true;
      })
      .sort((a, b) => {
        if (qFilterStatus === 'available') {
          return getAvailableSortTier(a) - getAvailableSortTier(b)
            || (a.minLvl || 0) - (b.minLvl || 0)
            || a.name.localeCompare(b.name, 'ru');
        }
        return (a.minLvl || 0) - (b.minLvl || 0) || a.name.localeCompare(b.name, 'ru');
      });

    if (cntEl) cntEl.textContent = list.length > 90 ? `Показано 90 из ${list.length}` : `Показано ${list.length}`;

    if (list.length === 0) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1"><h3>Ничего не найдено</h3><p>Измените фильтры, уровень ЧВК выше или строку поиска.</p></div>`;
      return;
    }

    grid.innerHTML = list.slice(0, 90).map((t) => {
      const st = getTaskStatus(t.id);
      const isDef = deferredSet.has(t.id);
      const trader = state.tradersById[t.trader]?.name || 'Торговец';
      const firstMapId = t.map || t.maps?.[0];
      const mapObj = state.mapsById[firstMapId];
      const mapNorm = mapObj?.normalizedName === 'night-factory' ? 'factory' :
        mapObj?.normalizedName?.startsWith('ground-zero') ? 'ground-zero' : mapObj?.normalizedName;
      const safeWiki = safeUrl(t.wiki || '');
      const unlock = getTaskUnlockHint(t);
      const tf = String(t.faction || '').toUpperCase();

      const prereqs = getTaskPrereqs(t).filter((pid) => state.tasksById[pid]);
      const nextIds = (nextByTask[t.id] || []).filter((nid) => state.tasksById[nid]);
      const chainHtml = (prereqs.length || nextIds.length) ? `
        <div class="q-chain">
          ${prereqs.slice(0, 2).map((pid) => `<button type="button" class="q-chain-btn" data-jump-q="${escapeHtml(state.tasksById[pid].name)}" title="Предыдущий квест">← ${escapeHtml(state.tasksById[pid].name)}</button>`).join('')}
          ${nextIds.slice(0, 2).map((nid) => `<button type="button" class="q-chain-btn" data-jump-q="${escapeHtml(state.tasksById[nid].name)}" title="Следующий квест">${escapeHtml(state.tasksById[nid].name)} →</button>`).join('')}
        </div>` : '';

      const rewItems = Array.isArray(t.rew) ? t.rew.slice(0, 3).map((r) => {
        const it = state.itemsById[r.id];
        return `${it?.s || it?.n || r.id} ×${r.count || 1}`;
      }) : [];
      const repParts = Array.isArray(t.repRew) ? t.repRew.slice(0, 2).map((r) => {
        const tn = state.tradersById[r.trader]?.name || r.trader;
        return `${tn} ${r.amount >= 0 ? '+' : ''}${r.amount}`;
      }) : [];
      const hasRew = (t.xp > 0) || rewItems.length || repParts.length;

      const unlockHtml = unlock.badges.map((b) =>
        `<span class="q-unlock-badge ${escapeHtml(b.kind)}" title="${escapeHtml(b.title)}">${escapeHtml(b.text)}</span>`
      ).join('');

      return `
        <div class="quest-card ${st === 'active' ? 'is-active' : st === 'complete' ? 'is-done' : ''} ${isDef && qFilterStatus === 'available' ? 'is-deferred' : ''}">
          <div class="quest-card-top">
            <div class="quest-title"><button type="button" class="qg-title-link" data-qg-open="${escapeHtml(t.id)}">${escapeHtml(t.name)}</button></div>
            ${st === 'active' ? '<span class="tag active">АКТИВЕН</span>' : st === 'complete' ? '<span class="tag done">СДАН</span>' : ''}
          </div>
          <div class="quest-meta">
            <span class="tag">${escapeHtml(trader)}</span>
            <span class="tag">Ур. ${t.minLvl || 0}</span>
            ${mapObj ? `<span class="tag">${escapeHtml(mapObj.name)}</span>` : '<span class="tag">Любая карта</span>'}
            ${(tf === 'USEC' || tf === 'BEAR') ? `<span class="tag">${escapeHtml(tf)}</span>` : ''}
            ${t.isSeasonQuest ? '<span class="tag" style="background:rgba(56,189,248,0.16);color:#7dd3fc;border-color:rgba(56,189,248,0.38)">UNTAR S2</span>' : ''}
            ${t.kappa ? '<span class="tag kappa">КАППА</span>' : ''}
            ${t.lk ? '<span class="tag lk">СМОТРИТЕЛЬ</span>' : ''}
            ${unlockHtml}
          </div>
          <div class="quest-objs">
            ${(t.objs || []).slice(0, 4).map((o) => `<div>• ${escapeHtml(o.desc)}${o.fir ? ' <span style="color:var(--amber)">[FIR]</span>' : ''}</div>`).join('')}
          </div>
          ${hasRew ? `<div class="q-rewards">${t.xp ? `<b>+${t.xp.toLocaleString('ru-RU')} XP</b>` : ''}${repParts.length ? ` · ${escapeHtml(repParts.join(', '))}` : ''}${rewItems.length ? ` · ${escapeHtml(rewItems.join(', '))}` : ''}</div>` : ''}
          ${chainHtml}
          <div class="quest-card-foot">
            <button type="button" class="btn sm ${st === 'active' ? 'primary' : ''}" data-qa="active" data-id="${escapeHtml(t.id)}">Активен</button>
            <button type="button" class="btn sm ${st === 'complete' ? 'success' : ''}" data-qa="complete" data-id="${escapeHtml(t.id)}">Выполнен</button>
            ${(st === 'active' || (qFilterStatus === 'available' && st === 'none')) ? `<button type="button" class="btn sm q-defer-btn" data-defer="${escapeHtml(t.id)}" title="${isDef ? 'Вернуть в список доступных' : 'Убрать из активных / скрыть'}">${isDef ? 'Вернуть' : 'Не сейчас'}</button>` : ''}
            ${st !== 'none' ? `<button type="button" class="btn sm" data-qa="none" data-id="${escapeHtml(t.id)}">Сброс</button>` : ''}
            ${mapNorm ? `<button type="button" class="btn sm" data-go-map="${escapeHtml(mapNorm)}" data-id="${escapeHtml(t.id)}" style="margin-left:auto">На карту</button>` : ''}
            <button type="button" class="btn sm" data-qg-open="${escapeHtml(t.id)}">Гайд</button>
          </div>
        </div>`;
    }).join('');

    grid.querySelectorAll('button[data-qa]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const tid = btn.dataset.id;
        const nextStatus = btn.dataset.qa;
        setTaskStatus(tid, nextStatus);
        window.dispatchEvent(new CustomEvent('raidcmd:badges'));
        paintList();

        if (nextStatus === 'active' || nextStatus === 'complete') {
          const missing = collectUncompletedCompleteOnlyAncestors(tid);
          if (missing.length > 0) {
            toastAction(
              `У квеста есть ${missing.length} предыдущих в цепочке — отметить выполненными?`,
              'info',
              8500,
              'Отметить все',
              () => {
                const snap = snapshotProgressTasks();
                for (const pid of missing) setTaskStatus(pid, 'complete');
                window.dispatchEvent(new CustomEvent('raidcmd:badges'));
                paintList();
                toastAction(
                  `Отмечено выполненных по цепочке: ${missing.length}`,
                  'ok',
                  7500,
                  'Отменить',
                  () => {
                    restoreProgressTasks(snap);
                    paintList();
                    toast('Каскад цепочки отменён', 'info', 2400);
                  },
                );
              },
            );
          }
        }
      });
    });
    grid.querySelectorAll('button[data-defer]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const tid = btn.dataset.defer;
        if (!isTaskDeferred(tid) && getTaskStatus(tid) === 'active') {
          setTaskStatus(tid, 'none');
        }
        const nowDef = toggleTaskDeferred(tid);
        toast(nowDef ? 'Скрыто из активных / «Доступные»' : 'Квест возвращён в «Доступные»', 'info', 2000);
        paintList();
      });
    });
    grid.querySelectorAll('button[data-go-map]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.selectedMap = btn.dataset.goMap;
        state.focusedTaskId = btn.dataset.id;
        navTo('maps');
      });
    });
    grid.querySelectorAll('button[data-jump-q]').forEach((btn) => {
      btn.addEventListener('click', () => {
        qSearch = btn.dataset.jumpQ;
        qFilterStatus = 'all';
        const s = document.getElementById('q-search');
        if (s) s.value = qSearch;
        subBody.querySelectorAll('#q-status-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.st === 'all'));
        paintList();
      });
    });
  };

  subBody.querySelectorAll('#q-status-tabs button').forEach((btn) => {
    btn.addEventListener('click', () => {
      qFilterStatus = btn.dataset.st;
      subBody.querySelectorAll('#q-status-tabs button').forEach((b) => b.classList.toggle('active', b === btn));
      paintList();
    });
  });
  document.getElementById('q-search')?.addEventListener('input', (e) => { qSearch = e.target.value; paintList(); });
  document.getElementById('q-trader')?.addEventListener('change', (e) => { qFilterTrader = e.target.value; paintList(); });
  document.getElementById('q-map')?.addEventListener('change', (e) => { qFilterMap = e.target.value; paintList(); });
  document.getElementById('q-show-deferred')?.addEventListener('change', (e) => { qShowDeferred = e.target.checked; paintList(); });
  document.getElementById('q-show-conditional')?.addEventListener('change', (e) => { qShowConditional = e.target.checked; paintList(); });
  paintList();
}

let achSearch = '';
function renderExtrasView(mount) {
  const achs = state.extras?.achievements || [];
  const prestige = state.extras?.prestige || [];
  if (achs.length === 0 && prestige.length === 0) {
    mount.innerHTML = `<div class="card empty-state"><h3>Нет данных по достижениям и престижу</h3><p>Нажмите <b>«База»</b> в правом верхнем углу, чтобы загрузить <code>extras.json</code>.</p></div>`;
    return;
  }

  mount.innerHTML = `
    ${prestige.length > 0 ? `
      <div class="card" style="margin-bottom:14px">
        <div class="card-title"><span>УРОВНИ ПРЕСТИЖА (${prestige.length})</span></div>
        <div style="display:flex;flex-wrap:wrap;gap:10px">
          ${prestige.map((p) => {
            const ic = safeUrl(p.ic);
            return `<div class="prestige-chip">
              ${ic ? `<img src="${escapeHtml(ic)}" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:700;font-size:12.5px">${escapeHtml(p.name || `Престиж ${p.lvl || ''}`)}</div>
                <div class="mono" style="font-size:11.5px;color:var(--brass)">Уровень ${p.lvl ?? '—'}</div>
              </div>
            </div>`;
          }).join('')}
        </div>
      </div>` : ''}

    <div class="toolbar">
      <input class="input" id="ach-search" placeholder="Поиск достижения..." value="${escapeHtml(achSearch)}" style="width:280px" />
      <span class="mono" style="font-size:11px;color:var(--text-dim)">Всего: ${achs.length}</span>
    </div>
    <div class="quest-grid" id="ach-grid"></div>
  `;

  const paint = () => {
    const grid = document.getElementById('ach-grid');
    if (!grid) return;
    const q = achSearch.trim().toLowerCase();
    const list = achs.filter((a) => !q || (a.name || '').toLowerCase().includes(q) || (a.desc || '').toLowerCase().includes(q));
    grid.innerHTML = list.slice(0, 120).map((a) => {
      const ic = safeUrl(a.ic);
      const rareCls = String(a.rarity || '').toLowerCase().includes('legend') ? 'kappa' :
        String(a.rarity || '').toLowerCase().includes('rare') ? 'active' : '';
      return `
        <div class="quest-card" style="gap:6px">
          <div style="display:flex;align-items:center;gap:10px">
            ${ic ? `<img src="${escapeHtml(ic)}" loading="lazy" alt="" style="width:42px;height:42px;object-fit:contain;border-radius:6px;background:var(--bg-elevated);border:1px solid var(--line)" onerror="this.style.visibility='hidden'" />` : ''}
            <div style="flex:1;min-width:0">
              <div class="quest-title">${escapeHtml(a.name || a.id)}</div>
              <div style="display:flex;gap:4px;margin-top:3px;flex-wrap:wrap">
                ${a.rarity ? `<span class="tag ${rareCls}">${escapeHtml(a.rarity)}</span>` : ''}
                ${a.side ? `<span class="tag">${escapeHtml(a.side)}</span>` : ''}
                ${a.hidden ? `<span class="tag danger">Скрытое</span>` : ''}
              </div>
            </div>
          </div>
          <div style="font-size:12px;color:var(--text-muted)">${escapeHtml(a.desc || '')}</div>
        </div>`;
    }).join('') || `<div class="empty-state" style="grid-column:1/-1">Ничего не найдено</div>`;
  };

  document.getElementById('ach-search')?.addEventListener('input', (e) => { achSearch = e.target.value; paint(); });
  paint();
}

let seasonPerkFilter = 'all';

function renderSeasonPerksView(mount) {
  const s = state.season;
  const meta = state.untarSeasonMeta;
  if (!s && !meta) {
    mount.innerHTML = `<div class="card empty-state"><h3>Нет сезонных данных</h3><p>Переключитесь в режим <b>«Сезон»</b> и нажмите <b>«База»</b>, чтобы загрузить <code>season.json</code>.</p></div>`;
    return;
  }

  const commonPerks = Array.isArray(s?.perks?.common) ? s.perks.common : (Array.isArray(s?.perksCommon) ? s.perksCommon : []);
  const personalPerks = Array.isArray(s?.perks?.personal) ? s.perks.personal : (Array.isArray(s?.perksPersonal) ? s.perksPersonal : []);
  const chosen = new Set(state.progress.seasonPerks || []);
  const poster = safeUrl(s?.imageLink || s?.poster || '');

  const getPoints = (pk) => Number(pk?.points ?? pk?.cost ?? 0);
  const getExclIds = (pk) => {
    const raw = Array.isArray(pk?.excl) ? pk.excl : (Array.isArray(pk?.exclusiveToPerks) ? pk.exclusiveToPerks : []);
    return raw.map((x) => (typeof x === 'string' ? x : x?.id)).filter(Boolean);
  };

  const posCount = personalPerks.filter((p) => getPoints(p) < 0).length;
  const negCount = personalPerks.filter((p) => getPoints(p) > 0).length;
  const chosenPersonal = personalPerks.filter((p) => chosen.has(p.id));
  const balance = chosenPersonal.reduce((sum, p) => sum + getPoints(p), 0);
  const balanceOk = balance >= 0;

  const filteredPersonal = personalPerks.filter((pk) => {
    const pts = getPoints(pk);
    if (seasonPerkFilter === 'pos') return pts < 0;
    if (seasonPerkFilter === 'neg') return pts > 0;
    if (seasonPerkFilter === 'chosen') return chosen.has(pk.id);
    return true;
  }).sort((a, b) => getPoints(a) - getPoints(b) || String(a.name || '').localeCompare(String(b.name || ''), 'ru'));

  const rulesHtml = Array.isArray(meta?.rules) && meta.rules.length > 0
    ? `<div class="card" style="margin-bottom:14px;border-color:rgba(56,189,248,0.28)">
         <div class="card-title"><span>Правила сезона: ${escapeHtml(meta.name || s?.name || 'UNTAR Control')}</span><span class="tag" style="color:#7dd3fc;border-color:rgba(56,189,248,0.35)">Патч ${escapeHtml(meta.patch || '1.4.0.0')}</span></div>
         <div style="display:grid;gap:6px;font-size:12.5px;color:var(--text-muted)">
           ${meta.rules.map((r) => `<div>• ${escapeHtml(r)}</div>`).join('')}
         </div>
       </div>`
    : '';

  const renderCommonGroup = () => !commonPerks.length ? '' : `
    <div class="card" style="margin-bottom:14px">
      <div class="card-title"><span>Общие модификаторы сезона (${commonPerks.length})</span><span class="mono" style="font-size:11px;color:var(--text-dim)">Всегда активны</span></div>
      <div class="quest-grid">
        ${commonPerks.map((pk) => {
          const ic = safeUrl(pk.ic || pk.icon);
          return `
            <div class="quest-card" style="opacity:0.95;cursor:default">
              <div style="display:flex;align-items:center;gap:10px">
                ${ic ? `<img src="${escapeHtml(ic)}" alt="" style="width:36px;height:36px;object-fit:contain" onerror="this.style.visibility='hidden'" />` : ''}
                <div style="flex:1">
                  <div class="quest-title">${escapeHtml(pk.name || pk.id)}</div>
                  <div class="mono" style="font-size:11px;color:#7dd3fc">Глобальное правило</div>
                </div>
                <span class="tag done">АКТИВНО</span>
              </div>
              <div style="font-size:12px;color:var(--text-muted)">${escapeHtml(pk.desc || pk.description || '')}</div>
            </div>`;
        }).join('')}
      </div>
    </div>`;

  const renderPersonalGroup = () => `
    <div class="card" style="margin-bottom:14px">
      <div class="card-title" style="flex-wrap:wrap;gap:8px">
        <span>Личные модификаторы (${personalPerks.length})</span>
        <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center">
          <div class="pill-tabs" id="sp-filter-tabs">
            <button type="button" class="pill-tab ${seasonPerkFilter === 'all' ? 'active' : ''}" data-spf="all">Все (${personalPerks.length})</button>
            <button type="button" class="pill-tab ${seasonPerkFilter === 'pos' ? 'active' : ''}" data-spf="pos">Баффы (${posCount})</button>
            <button type="button" class="pill-tab ${seasonPerkFilter === 'neg' ? 'active' : ''}" data-spf="neg">Дебаффы (${negCount})</button>
            <button type="button" class="pill-tab ${seasonPerkFilter === 'chosen' ? 'active' : ''}" data-spf="chosen">Выбрано (${chosenPersonal.length})</button>
          </div>
          ${chosenPersonal.length > 0 ? `<button type="button" class="btn sm ghost" id="sp-reset-btn">Сбросить</button>` : ''}
        </div>
      </div>
      <div class="quest-grid">
        ${filteredPersonal.map((pk) => {
          const on = chosen.has(pk.id);
          const ic = safeUrl(pk.ic || pk.icon);
          const pts = getPoints(pk);
          const excl = getExclIds(pk);
          const ptsLabel = pts > 0 ? `+${pts} очк.` : `${pts} очк.`;
          const ptsColor = pts > 0 ? 'var(--ok)' : (pts < 0 ? 'var(--amber)' : 'var(--text-muted)');
          return `
            <div class="quest-card ${on ? 'is-active' : ''}" data-perk-card="${escapeHtml(pk.id)}" style="cursor:pointer">
              <div style="display:flex;align-items:center;gap:10px">
                ${ic ? `<img src="${escapeHtml(ic)}" alt="" style="width:36px;height:36px;object-fit:contain" onerror="this.style.visibility='hidden'" />` : ''}
                <div style="flex:1">
                  <div class="quest-title">${escapeHtml(pk.name || pk.id)}</div>
                  <div class="mono" style="font-size:11.5px;color:${ptsColor}">${pts > 0 ? 'Дебафф: ' : pts < 0 ? 'Бафф: ' : ''}${ptsLabel}${excl.length ? ` · Взаимоискл.: ${excl.length}` : ''}</div>
                </div>
                <span class="tag ${on ? 'done' : ''}">${on ? 'ВЫБРАН' : 'ВЫБРАТЬ'}</span>
              </div>
              <div style="font-size:12px;color:var(--text-muted)">${escapeHtml(pk.desc || pk.description || '')}</div>
            </div>`;
        }).join('') || `<div class="empty-state" style="grid-column:1/-1">В этом фильтре модификаторов нет</div>`}
      </div>
    </div>`;

  mount.innerHTML = `
    <div class="card" style="margin-bottom:14px;display:flex;gap:14px;align-items:center;flex-wrap:wrap">
      ${poster ? `<img src="${escapeHtml(poster)}" alt="" style="width:128px;height:72px;object-fit:cover;border-radius:6px;border:1px solid var(--line)" />` : ''}
      <div style="flex:1">
        <div style="font-family:'Inter',sans-serif;font-weight:700;font-size:20px;color:var(--accent-strong)">${escapeHtml(s?.name || meta?.name || 'Сезон')}</div>
        <div class="mono" style="font-size:11px;color:var(--text-muted)">${s?.start ? escapeHtml(formatDateRu(s.start)) : escapeHtml(meta?.start || '—')} → ${s?.end ? escapeHtml(formatDateRu(s.end)) : escapeHtml(meta?.end || '—')}</div>
      </div>
      <div style="text-align:right">
        <div class="mono" style="font-size:11px;color:var(--text-dim)">БАЛАНС МОДИФИКАТОРОВ</div>
        <div class="mono" style="font-size:22px;font-weight:700;color:${balanceOk ? 'var(--ok)' : 'var(--danger)'}">${balance > 0 ? `+${balance}` : balance}</div>
        <div class="mono" style="font-size:11px;color:${balanceOk ? 'var(--text-muted)' : 'var(--danger)'}">${balanceOk ? 'Билд валиден' : `Не хватает +${Math.abs(balance)} очк.`}</div>
      </div>
    </div>
    ${rulesHtml}
    ${renderCommonGroup()}
    ${renderPersonalGroup()}
  `;

  mount.querySelectorAll('#sp-filter-tabs button').forEach((btn) => {
    btn.addEventListener('click', () => {
      seasonPerkFilter = btn.dataset.spf || 'all';
      renderSeasonPerksView(mount);
    });
  });

  mount.querySelector('#sp-reset-btn')?.addEventListener('click', () => {
    state.progress.seasonPerks = [];
    scheduleSaveProgress();
    renderSeasonPerksView(mount);
  });

  mount.querySelectorAll('[data-perk-card]').forEach((card) => {
    card.addEventListener('click', () => {
      const id = card.dataset.perkCard;
      const pk = personalPerks.find((x) => x.id === id);
      if (!pk) return;
      if (chosen.has(id)) {
        chosen.delete(id);
      } else {
        for (const exId of getExclIds(pk)) chosen.delete(exId);
        // Also remove any already chosen perk that excludes the newly selected perk
        for (const other of personalPerks) {
          if (chosen.has(other.id) && getExclIds(other).includes(id)) {
            chosen.delete(other.id);
          }
        }
        chosen.add(id);
      }
      state.progress.seasonPerks = [...chosen];
      scheduleSaveProgress();
      renderSeasonPerksView(mount);
    });
  });
}

// ---------------- 4. KAPPA ----------------
let kappaFilter = 'all';

export function renderKappa(container) {
  container.classList.remove('map-mode');
  const ids = state.meta?.collectorItems || [];
  const foundCount = ids.filter((id) => state.progress.kappaFound[id]).length;
  const pct = ids.length ? Math.round((foundCount / ids.length) * 100) : 0;

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Путь к Каппе</h1>
          <div class="page-sub">Предметы для квеста «Коллекционер» (требуется статус <b>Найдено в рейде</b>)</div>
        </div>
        <div class="pill-tabs" id="kp-tabs">
          <button class="pill-tab ${kappaFilter === 'all' ? 'active' : ''}" data-k="all">Все (${ids.length})</button>
          <button class="pill-tab ${kappaFilter === 'missing' ? 'active' : ''}" data-k="missing">Не найдены (${ids.length - foundCount})</button>
          <button class="pill-tab ${kappaFilter === 'found' ? 'active' : ''}" data-k="found">Найдены (${foundCount})</button>
        </div>
      </div>

      <div class="card" style="margin-bottom:16px">
        <div style="display:flex;justify-content:space-between;margin-bottom:6px;font-size:12px">
          <span>Прогресс «Коллекционера»</span>
          <b class="mono" style="color:var(--brass-strong)">${foundCount} / ${ids.length} (${pct}%)</b>
        </div>
        <div class="sync-track" style="height:8px"><div class="sync-fill" style="width:${pct}%"></div></div>
      </div>

      <div class="kappa-grid" id="kp-grid"></div>
    </div>
  `;

  const paint = () => {
    const grid = document.getElementById('kp-grid');
    if (!grid) return;
    const shown = ids.filter((id) => {
      const f = !!state.progress.kappaFound[id];
      if (kappaFilter === 'missing' && f) return false;
      if (kappaFilter === 'found' && !f) return false;
      return true;
    });
    if (shown.length === 0) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1"><h3>${ids.length ? 'Пусто по фильтру' : 'Загрузите базу данных'}</h3></div>`;
      return;
    }
    grid.innerHTML = shown.map((id) => {
      const it = state.itemsById[id] || { n: id };
      const f = !!state.progress.kappaFound[id];
      const iconSrc = safeUrl(it.ic);
      return `
        <div class="kappa-card ${f ? 'found' : ''}" data-id="${escapeHtml(id)}">
          ${iconSrc ? `<img src="${escapeHtml(iconSrc)}" alt="" loading="lazy" onerror="this.style.opacity='0.15'" />` : ''}
          <div class="kappa-name">${escapeHtml(it.n)}</div>
          <div class="mono" style="font-size:11.5px;color:var(--text-dim)">${formatRub(it.p)}</div>
        </div>`;
    }).join('');
    grid.querySelectorAll('.kappa-card').forEach((card) => {
      card.addEventListener('click', () => {
        const id = card.dataset.id;
        state.progress.kappaFound[id] = !state.progress.kappaFound[id];
        scheduleSaveProgress();
        window.dispatchEvent(new CustomEvent('raidcmd:badges'));
        renderKappa(container);
      });
    });
  };

  container.querySelectorAll('#kp-tabs button').forEach((b) => {
    b.addEventListener('click', () => {
      kappaFilter = b.dataset.k;
      container.querySelectorAll('#kp-tabs button').forEach((x) => x.classList.toggle('active', x === b));
      paint();
    });
  });
  paint();
}

const BOSS_MODELS = BOSS_AVATARS;

const BOSS_MASCOT_IDS = {
  bossBully: 'reshala',
  bossKilla: 'killa',
  bossTagilla: 'tagilla',
  bossGluhar: 'glukhar',
  bossKojaniy: 'shturman',
  bossSanitar: 'sanitar',
  bossBoar: 'kaban',
  bossZryachiy: 'zryachiy',
  bossKolontay: 'kollontay',
  bossPartisan: 'partisan',
  bossKnight: 'knight',
};

// ---------------- 5. BOSSES ----------------
export function renderBosses(container, navTo) {
  container.classList.remove('map-mode');
  const mapByMob = {};
  for (const m of getPlayableMaps()) {
    for (const b of m.bosses || []) {
      if (!BOSS_INFO[b.mob]) continue;
      if (!mapByMob[b.mob]) mapByMob[b.mob] = [];
      mapByMob[b.mob].push({
        mapName: m.name,
        norm: m.normalizedName,
        chance: Math.round((b.spawnChance || 0) * 100),
      });
    }
  }
  const goon = getLatestGoonReport();
  const goonMapObj = goon ? (state.mapsByNorm[goon.mapNorm] || Object.values(state.mapsById).find((m) => m.normalizedName === goon.mapNorm || m.name === goon.map)) : null;

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Боссы и тактика</h1>
          <div class="page-sub">11 персонажей + особые враги · Актуальные шансы спавна</div>
        </div>
        ${goon ? `<button class="btn brass" id="bs-goon-btn">Головорезы сейчас: ${escapeHtml(goonMapObj?.name || goon.map || goon.mapNorm)}${formatAgo(goon.timestamp) ? ` (${escapeHtml(formatAgo(goon.timestamp))})` : ''}</button>` : ''}
      </div>
      <div class="boss-grid">
        ${Object.entries(BOSS_INFO).map(([mob, info]) => {
          const spawns = (mapByMob[mob] || []).sort((a, b) => b.chance - a.chance);
          const model = BOSS_MODELS[mob];
          const mascotId = BOSS_MASCOT_IDS[mob] || '';
          const isMascotActive = !!mascotId && state.settings.bossMascotId === mascotId;
          const isGoon = mob === 'bossKnight' && goon;
          return `
            <div class="boss-card ${isMascotActive ? 'mascot-active' : ''}">
              ${model ? `<div class="boss-3d-wrap"><img src="${escapeHtml(model)}" alt="${escapeHtml(getBossNameRu(mob))}" /></div>` : ''}
              <div class="boss-head">
                <div class="boss-name">${escapeHtml(getBossNameRu(mob))}</div>
                <div class="boss-head-right">
                  <div class="boss-hp">${info.hp} HP</div>
                  ${mascotId ? `<button class="btn sm boss-mascot-btn ${isMascotActive && state.settings.showBossMascot ? 'accent active' : ''}" data-set-mascot="${escapeHtml(mascotId)}" aria-pressed="${isMascotActive && state.settings.showBossMascot ? 'true' : 'false'}" title="${isMascotActive && state.settings.showBossMascot ? 'Сейчас показан на главном экране' : 'Показать виджетом на главном экране «Сегодня»'}">${isMascotActive && state.settings.showBossMascot ? 'На главном' : 'На главный экран'}</button>` : ''}
                </div>
              </div>
              ${isGoon ? `<div class="tag danger" style="align-self:flex-start">Репорт: ${escapeHtml(goonMapObj?.name || goon.map)}${formatAgo(goon.timestamp) ? ` · ${escapeHtml(formatAgo(goon.timestamp))}` : ''}</div>` : ''}
              <div style="display:flex;flex-wrap:wrap;gap:5px">
                ${spawns.map((s) => `<button class="btn sm" data-boss-map="${escapeHtml(s.norm)}">${escapeHtml(s.mapName)} <b style="color:var(--brass-strong)">${s.chance}%</b></button>`).join('') || '<span class="tag">Событие / Нет данных</span>'}
              </div>
              <p style="font-size:12.5px;color:var(--text-muted);line-height:1.45">${escapeHtml(info.tip)}</p>
            </div>`;
        }).join('')}
      </div>
    </div>
  `;

  document.getElementById('bs-goon-btn')?.addEventListener('click', () => {
    const mapNorm = goonMapObj?.normalizedName || goon?.mapNorm;
    if (mapNorm) {
      state.selectedMap = mapNorm;
      state.mapLayers.bosses = true;
      navTo('maps');
    }
  });

  const syncMascotButtons = () => {
    const activeId = state.settings.bossMascotId;
    const shown = state.settings.showBossMascot === true;
    container.querySelectorAll('[data-set-mascot]').forEach((b) => {
      const on = shown && b.dataset.setMascot === activeId;
      b.classList.toggle('accent', on);
      b.classList.toggle('active', on);
      b.textContent = on ? 'На главном' : 'На главный экран';
      b.setAttribute('aria-pressed', on ? 'true' : 'false');
      b.closest('.boss-card')?.classList.toggle('mascot-active', on);
    });
  };

  container.querySelectorAll('.boss-3d-wrap').forEach((wrap) => {
    const img = wrap.querySelector('img');
    wrap.addEventListener('mousemove', (e) => {
      const r = wrap.getBoundingClientRect();
      const nx = ((e.clientX - r.left) / r.width) * 2 - 1;
      const ny = ((e.clientY - r.top) / r.height) * 2 - 1;
      img.style.transform = `rotateY(${nx * 24}deg) rotateX(${-ny * 16}deg) scale(1.06)`;
    });
    wrap.addEventListener('mouseleave', () => {
      img.style.transform = 'rotateY(0deg) rotateX(0deg) scale(1)';
    });
  });

  container.querySelectorAll('[data-set-mascot]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const id = btn.dataset.setMascot;
      if (state.settings.showBossMascot && state.settings.bossMascotId === id) {
        state.settings.showBossMascot = false;
        toast('Компаньон убран с главного экрана', 'info', 1800);
      } else {
        state.settings.bossMascotId = id;
        state.settings.showBossMascot = true;
        toast('Компаньон добавлен на экран «Сегодня»', 'ok', 2000);
      }
      saveSettingsNow();
      window.dispatchEvent(new CustomEvent('raidcmd:mascots'));
      syncMascotButtons();
    });
  });

  if (!window.__viewsMascotSyncBound) {
    window.__viewsMascotSyncBound = true;
    window.addEventListener('raidcmd:mascots', () => {
      const activeId = state.settings.bossMascotId;
      const shown = state.settings.showBossMascot === true;
      document.querySelectorAll('[data-set-mascot]').forEach((b) => {
        const on = shown && b.dataset.setMascot === activeId;
        b.classList.toggle('accent', on);
        b.classList.toggle('active', on);
        b.textContent = on ? 'На главном' : 'На главный экран';
        b.setAttribute('aria-pressed', on ? 'true' : 'false');
        b.closest('.boss-card')?.classList.toggle('mascot-active', on);
      });
      const sel = document.getElementById('st-boss-mascot');
      if (sel && sel.value !== activeId) sel.value = activeId;
    });
  }

  container.querySelectorAll('[data-boss-map]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.selectedMap = btn.dataset.bossMap;
      state.mapLayers.bosses = true;
      navTo('maps');
    });
  });
}

// ---------------- 6. ITEMS, BARTERS & KEYS ----------------
let itemTab = 'items'; // items | barters | keys
let itemSort = 'p';
let barterSearch = '';
let barterOnlyProfit = false;
let keySearch = '';
let keyMapFilter = '';

export function renderItems(container) {
  container.classList.remove('map-mode');
  const collectorSet = new Set(state.meta?.collectorItems || []);

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Барахолка и цены</h1>
          <div class="page-sub">${Object.keys(state.itemsById).length.toLocaleString('ru-RU')} предметов · Бартеры: ${(state.barters || []).length} · Кликните по предмету для графика цен за 7/30 дн.</div>
        </div>
        <div class="pill-tabs" id="it-tabs">
          <button class="pill-tab ${itemTab === 'items' ? 'active' : ''}" data-it="items">Предметы</button>
          <button class="pill-tab ${itemTab === 'barters' ? 'active' : ''}" data-it="barters">Бартеры</button>
          <button class="pill-tab ${itemTab === 'keys' ? 'active' : ''}" data-it="keys">Мои ключи</button>
        </div>
      </div>
      <div id="it-body"></div>
    </div>
  `;

  container.querySelectorAll('#it-tabs button').forEach((btn) => {
    btn.addEventListener('click', () => {
      itemTab = btn.dataset.it;
      renderItems(container);
    });
  });

  const body = document.getElementById('it-body');
  if (itemTab === 'barters') { renderBartersTab(body); return; }
  if (itemTab === 'keys') { renderKeysTab(body); return; }

  body.innerHTML = `
    <div class="toolbar">
      <input class="input" id="it-search" type="text" placeholder="Название предмета, ключа или короткое имя..." value="${escapeHtml(state.itemSearchQuery || '')}" style="width:300px" />
      <select class="select" id="it-sort">
        <option value="p" ${itemSort === 'p' ? 'selected' : ''}>Сортировка: Цена барахолки</option>
        <option value="slot" ${itemSort === 'slot' ? 'selected' : ''}>Сортировка: ₽ за слот</option>
        <option value="t" ${itemSort === 't' ? 'selected' : ''}>Сортировка: Цена торговца</option>
        <option value="bp0" ${itemSort === 'bp0' ? 'selected' : ''}>Сортировка: Base Price</option>
        <option value="ch" ${itemSort === 'ch' ? 'selected' : ''}>Сортировка: Рост за 48ч</option>
      </select>
      <span class="mono" id="it-count" style="font-size:11px;color:var(--text-dim);margin-left:auto"></span>
    </div>
    <div class="items-table-wrap">
      <table class="items-table">
        <thead>
          <tr>
            <th>Предмет (клик — график)</th>
            <th>Барахолка</th>
            <th>24ч ср.</th>
            <th>48ч</th>
            <th>Торговец</th>
            <th>Base Price</th>
            <th>₽ / слот</th>
          </tr>
        </thead>
        <tbody id="it-tbody"></tbody>
      </table>
    </div>
  `;

  const paint = () => {
    const tbody = document.getElementById('it-tbody');
    const cntEl = document.getElementById('it-count');
    if (!tbody) return;
    const q = (state.itemSearchQuery || '').trim().toLowerCase();
    const matched = Object.entries(state.itemsById)
      .map(([id, it]) => ({ id, ...it, slot: (it.w * it.h) > 0 ? Math.round((Math.max(it.p || 0, it.t || 0)) / (it.w * it.h)) : 0 }))
      .filter((it) => !q || (it.n || '').toLowerCase().includes(q) || (it.s || '').toLowerCase().includes(q) || (it.en || '').toLowerCase().includes(q))
      .sort((a, b) => (b[itemSort] || 0) - (a[itemSort] || 0));

    if (cntEl) cntEl.textContent = matched.length > 80 ? `Показано 80 из ${matched.length}` : `Показано ${matched.length}`;

    tbody.innerHTML = matched.slice(0, 80).map((it) => {
      const ch = it.ch || 0;
      const chColor = ch > 0 ? '#6ad48a' : ch < 0 ? '#e07a6f' : 'var(--text-dim)';
      const traderName = state.tradersById[it.ti]?.name || '';
      const iconSrc = safeUrl(it.ic);
      return `
        <tr class="clickable-row" data-price-item="${escapeHtml(it.id)}">
          <td>
            <div class="item-cell">
              ${iconSrc ? `<img src="${escapeHtml(iconSrc)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:600;display:flex;align-items:center;gap:5px;flex-wrap:wrap">
                  <span>${escapeHtml(it.n)}</span>
                  ${collectorSet.has(it.id) ? '<span class="tag kappa">КАППА</span>' : ''}
                  ${it.nf ? '<span class="tag danger">NO FLEA</span>' : ''}
                  ${state.squadNeedsByItem?.[it.id]?.length ? `<span class="tag squad-tag" title="${escapeHtml(state.squadNeedsByItem[it.id].map((x) => x.text).join('\n'))}">Отряд: ${escapeHtml(state.squadNeedsByItem[it.id].map((x) => x.peer).slice(0, 2).join(', '))}</span>` : ''}
                </div>
                <div style="font-size:11px;color:var(--text-dim)">${escapeHtml(it.s || '')} · ${it.w}×${it.h} · ${it.wt} кг${typeof it.oc === 'number' ? ` · Лотов: ${it.oc}` : ''}</div>
              </div>
            </div>
          </td>
          <td class="mono" style="color:var(--brass-strong);font-weight:600">${formatRub(it.p)}</td>
          <td class="mono" style="color:var(--text-muted)">${formatRub(it.p24)}</td>
          <td class="mono" style="color:${chColor}">${ch > 0 ? '+' : ''}${ch}%</td>
          <td><span class="mono">${formatRub(it.t)}</span> <span style="font-size:11.5px;color:var(--text-dim)">${escapeHtml(traderName)}</span></td>
          <td class="mono" style="color:var(--text-muted)">${formatRub(it.bp0)}</td>
          <td class="mono">${formatRub(it.slot)}</td>
        </tr>`;
    }).join('') || `<tr><td colspan="7" class="empty-state">Ничего не найдено</td></tr>`;

    tbody.querySelectorAll('[data-price-item]').forEach((row) => {
      row.addEventListener('click', () => openPriceHistoryModal(row.dataset.priceItem));
    });
  };

  document.getElementById('it-search')?.addEventListener('input', (e) => { state.itemSearchQuery = e.target.value; paint(); });
  document.getElementById('it-sort')?.addEventListener('change', (e) => { itemSort = e.target.value; paint(); });
  paint();
}

function renderBartersTab(body) {
  const barters = Array.isArray(state.barters) ? state.barters : [];
  if (barters.length === 0) {
    body.innerHTML = `<div class="card empty-state"><h3>Нет данных по бартерам</h3><p>Нажмите <b>«База»</b> в правом верхнем углу, чтобы загрузить <code>barters.json</code>.</p></div>`;
    return;
  }

  body.innerHTML = `
    <div class="toolbar">
      <input class="input" id="bt-search" placeholder="Поиск товара или ингредиента..." value="${escapeHtml(barterSearch)}" style="width:280px" />
      <label class="btn sm" style="gap:6px"><input type="checkbox" id="bt-profit" ${barterOnlyProfit ? 'checked' : ''} style="accent-color:var(--brass)" /><span>Только выгодные</span></label>
      <span class="mono" id="bt-count" style="font-size:11px;color:var(--text-dim);margin-left:auto"></span>
    </div>
    <div class="items-table-wrap">
      <table class="items-table">
        <thead>
          <tr>
            <th>Получаете</th>
            <th>Торговец</th>
            <th>Ингредиенты</th>
            <th>Цена бартера</th>
            <th>Прямая покупка</th>
            <th>Выгода ₽</th>
          </tr>
        </thead>
        <tbody id="bt-tbody"></tbody>
      </table>
    </div>
  `;

  const paint = () => {
    const tbody = document.getElementById('bt-tbody');
    const cntEl = document.getElementById('bt-count');
    if (!tbody) return;
    const q = barterSearch.trim().toLowerCase();

    const rows = barters.map((b) => {
      const offIt = state.itemsById[b.off?.id];
      const offCount = b.off?.c || 1;
      const direct = offIt ? bestUnitPrice(offIt) * offCount : 0;
      let cost = 0;
      const reqInfo = (b.req || []).map((r) => {
        const it = state.itemsById[r.id];
        const u = bestUnitPrice(it);
        cost += u * (r.c || 1);
        return { name: it?.s || it?.n || r.id, c: r.c || 1, u };
      });
      const profit = (direct > 0 && cost > 0) ? (direct - cost) : -Infinity;
      const traderName = state.tradersById[b.tr]?.name || b.tr || '';
      return { b, offIt, offCount, direct, cost, reqInfo, profit, traderName };
    }).filter((r) => {
      if (barterOnlyProfit && !(r.profit > 0)) return false;
      if (!q) return true;
      return (r.offIt?.n || '').toLowerCase().includes(q)
        || (r.traderName || '').toLowerCase().includes(q)
        || r.reqInfo.some((x) => x.name.toLowerCase().includes(q));
    }).sort((a, b) => b.profit - a.profit);

    if (cntEl) cntEl.textContent = rows.length > 80 ? `Показано 80 из ${rows.length}` : `Показано ${rows.length}`;

    tbody.innerHTML = rows.slice(0, 80).map((r) => {
      const ic = safeUrl(r.offIt?.ic);
      const pColor = r.profit > 0 ? '#6ad48a' : r.profit === -Infinity ? 'var(--text-dim)' : '#e07a6f';
      return `
        <tr class="clickable-row" data-price-item="${escapeHtml(r.b.off?.id || '')}">
          <td>
            <div class="item-cell">
              ${ic ? `<img src="${escapeHtml(ic)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:600">${escapeHtml(r.offIt?.n || r.b.off?.id)}${r.offCount > 1 ? ` ×${r.offCount}` : ''}</div>
                ${r.b.task ? `<div style="font-size:11.5px;color:var(--amber)">Треб. квест</div>` : ''}
              </div>
            </div>
          </td>
          <td>${escapeHtml(r.traderName)} <span class="tag">УЛ${r.b.lvl || 1}</span></td>
          <td style="font-size:11.5px;color:var(--text-muted)">${r.reqInfo.map((x) => `${escapeHtml(x.name)} ×${x.c}`).join(', ')}</td>
          <td class="mono">${r.cost > 0 ? formatRub(r.cost) : '—'}</td>
          <td class="mono">${r.direct > 0 ? formatRub(r.direct) : '—'}</td>
          <td class="mono" style="font-weight:700;color:${pColor}">${r.profit !== -Infinity ? `${r.profit > 0 ? '+' : ''}${formatRub(r.profit)}` : '—'}</td>
        </tr>`;
    }).join('') || `<tr><td colspan="6" class="empty-state">Бартеры не найдены</td></tr>`;

    tbody.querySelectorAll('[data-price-item]').forEach((row) => {
      row.addEventListener('click', () => {
        if (row.dataset.priceItem) openPriceHistoryModal(row.dataset.priceItem);
      });
    });
  };

  document.getElementById('bt-search')?.addEventListener('input', (e) => { barterSearch = e.target.value; paint(); });
  document.getElementById('bt-profit')?.addEventListener('change', (e) => { barterOnlyProfit = e.target.checked; paint(); });
  paint();
}

function renderKeysTab(body) {
  // Collect all keys referenced by maps locks/quests plus items with key/ключ/keycard
  const keyMap = {}; // keyId -> Set(mapName)
  for (const m of Object.values(state.mapsById || {})) {
    for (const lk of m.locks || []) {
      if (!lk.key) continue;
      if (!keyMap[lk.key]) keyMap[lk.key] = new Set();
      keyMap[lk.key].add(m.name);
    }
    for (const ak of m.accessKeys || []) {
      if (!keyMap[ak]) keyMap[ak] = new Set();
      keyMap[ak].add(m.name);
    }
  }
  for (const t of Object.values(state.tasksById || {})) {
    const mName = state.mapsById[t.map]?.name || '';
    for (const ob of t.objs || []) {
      for (const grp of ob.keys || []) {
        for (const kid of grp) {
          if (!keyMap[kid]) keyMap[kid] = new Set();
          if (mName) keyMap[kid].add(mName);
        }
      }
    }
  }
  for (const [id, it] of Object.entries(state.itemsById || {})) {
    if (/ключ|key|карта доступа|lab\.\s*карта/i.test(it.n || '') && !keyMap[id]) {
      keyMap[id] = new Set();
    }
  }

  const mapNames = [...new Set(getPlayableMaps().map((m) => m.name))];
  const ownedCount = Object.values(state.progress.keysOwned || {}).filter(Boolean).length;

  body.innerHTML = `
    <div class="toolbar">
      <input class="input" id="ky-search" placeholder="Поиск ключа (Меченый, Dorms, RB-VO...)" value="${escapeHtml(keySearch)}" style="width:280px" />
      <select class="select" id="ky-map">
        <option value="">Все карты</option>
        ${mapNames.map((n) => `<option value="${escapeHtml(n)}" ${keyMapFilter === n ? 'selected' : ''}>${escapeHtml(n)}</option>`).join('')}
      </select>
      <span class="tag done" style="margin-left:auto">В ключнице: ${ownedCount}</span>
    </div>
    <div class="items-table-wrap">
      <table class="items-table">
        <thead>
          <tr>
            <th style="width:42px">Есть</th>
            <th>Ключ</th>
            <th>Локации</th>
            <th>Цена</th>
          </tr>
        </thead>
        <tbody id="ky-tbody"></tbody>
      </table>
    </div>
  `;

  const paint = () => {
    const tbody = document.getElementById('ky-tbody');
    if (!tbody) return;
    const q = keySearch.trim().toLowerCase();
    const rows = Object.entries(keyMap)
      .map(([id, mSet]) => ({ id, it: state.itemsById[id] || { n: id }, maps: [...mSet], owned: !!state.progress.keysOwned?.[id] }))
      .filter((r) => {
        if (keyMapFilter && !r.maps.includes(keyMapFilter)) return false;
        if (!q) return true;
        return (r.it.n || '').toLowerCase().includes(q) || (r.it.s || '').toLowerCase().includes(q);
      })
      .sort((a, b) => (b.owned ? 1 : 0) - (a.owned ? 1 : 0) || (b.it.p || 0) - (a.it.p || 0));

    tbody.innerHTML = rows.slice(0, 120).map((r) => {
      const ic = safeUrl(r.it.ic);
      return `
        <tr>
          <td><input type="checkbox" data-ky-cb="${escapeHtml(r.id)}" ${r.owned ? 'checked' : ''} style="accent-color:var(--brass);width:16px;height:16px;cursor:pointer" /></td>
          <td>
            <div class="item-cell">
              ${ic ? `<img src="${escapeHtml(ic)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:600">${escapeHtml(r.it.n)}</div>
                <div style="font-size:11.5px;color:var(--text-dim)">${escapeHtml(r.it.s || '')}</div>
              </div>
            </div>
          </td>
          <td>${r.maps.map((m) => `<span class="tag">${escapeHtml(m)}</span>`).join(' ') || '<span style="color:var(--text-dim)">—</span>'}</td>
          <td class="mono" style="color:var(--brass-strong)">${formatRub(r.it.p || r.it.t)}</td>
        </tr>`;
    }).join('') || `<tr><td colspan="4" class="empty-state">Ключи не найдены</td></tr>`;

    tbody.querySelectorAll('input[data-ky-cb]').forEach((cb) => {
      cb.addEventListener('change', () => {
        state.progress.keysOwned[cb.dataset.kyCb] = cb.checked;
        scheduleSaveProgress();
      });
    });
  };

  document.getElementById('ky-search')?.addEventListener('input', (e) => { keySearch = e.target.value; paint(); });
  document.getElementById('ky-map')?.addEventListener('change', (e) => { keyMapFilter = e.target.value; paint(); });
  paint();
}

// ---------------- 7. HIDEOUT, CRAFTS & CULTIST CIRCLE ----------------
let hdTab = 'stations'; // stations | crafts | cultist
let crSearch = '';
let crOnlyAvail = false;

function formatDuration(sec) {
  if (!sec || sec <= 0) return '—';
  const h = Math.floor(sec / 3600);
  const m = Math.floor((sec % 3600) / 60);
  return h > 0 ? `${h} ч ${m} м` : `${m} мин`;
}

export function renderHideout(container) {
  container.classList.remove('map-mode');

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Убежище</h1>
          <div class="page-sub">Уровни модулей, прибыльность крафтов (₽/час) и калькулятор Круга сектантов</div>
        </div>
        <div class="pill-tabs" id="hd-tabs">
          <button class="pill-tab ${hdTab === 'stations' ? 'active' : ''}" data-ht="stations">Станции</button>
          <button class="pill-tab ${hdTab === 'crafts' ? 'active' : ''}" data-ht="crafts">Крафты</button>
          <button class="pill-tab ${hdTab === 'cultist' ? 'active' : ''}" data-ht="cultist">Круг сектантов</button>
        </div>
      </div>
      <div id="hd-body"></div>
    </div>
  `;

  container.querySelectorAll('#hd-tabs button').forEach((b) => {
    b.addEventListener('click', () => {
      hdTab = b.dataset.ht;
      renderHideout(container);
    });
  });

  const body = document.getElementById('hd-body');
  if (hdTab === 'cultist') { renderCultistCircle(body); return; }
  if (hdTab === 'crafts') { renderCraftsTab(body); return; }

  const stations = state.hideout || [];
  body.innerHTML = `
    <div class="hideout-grid" id="hd-grid">
      ${stations.map((st) => {
        const curLvl = state.progress.hideoutLevels[st.id] || 0;
        const maxLvl = st.levels?.length || 0;
        const next = (st.levels || []).find((l) => l.level === curLvl + 1);
        const bonuses = Array.isArray(next?.bonuses) ? next.bonuses.slice(0, 2) : [];
        const trReq = Array.isArray(next?.trReq) ? next.trReq : [];
        const stReq = Array.isArray(next?.stReq) ? next.stReq : [];
        return `
          <div class="hideout-card">
            <div style="display:flex;justify-content:space-between;align-items:center">
              <div style="font-weight:700;font-size:14px">${escapeHtml(st.name)}</div>
              <span class="tag ${curLvl >= maxLvl && maxLvl > 0 ? 'done' : 'active'}">УР. ${curLvl}/${maxLvl}</span>
            </div>
            <div class="hideout-lvl-btns" data-st="${escapeHtml(st.id)}">
              <button class="${curLvl === 0 ? 'active' : ''}" data-lv="0">0</button>
              ${(st.levels || []).map((l) => `<button class="${curLvl === l.level ? 'active' : ''}" data-lv="${l.level}">${l.level}</button>`).join('')}
            </div>
            ${next ? `
              <div style="margin-top:10px;padding-top:8px;border-top:1px dashed var(--line);font-size:11.5px">
                <div style="display:flex;justify-content:space-between;color:var(--brass);margin-bottom:4px">
                  <span>На ур. ${next.level}:</span>
                  ${next.time ? `<span class="mono" style="font-size:11.5px;color:var(--text-dim)">⏱ ${escapeHtml(formatDuration(next.time))}</span>` : ''}
                </div>
                ${(next.items || []).map((ir) => {
                  const it = state.itemsById[ir.item];
                  return `<div style="display:flex;justify-content:space-between;gap:8px;color:var(--text-muted)">
                    <span>${escapeHtml(it?.n || ir.item)}${ir.fir ? ' <span style="color:var(--amber);font-size:11.5px">[FIR]</span>' : ''}</span>
                    <span class="mono">×${ir.count}</span>
                  </div>`;
                }).join('') || '<span style="color:var(--text-dim)">Предметы не требуются</span>'}
                ${trReq.length || stReq.length ? `
                  <div style="margin-top:6px;display:flex;flex-wrap:wrap;gap:4px">
                    ${trReq.map((r) => `<span class="tag">${escapeHtml(state.tradersById[r.trader]?.name || r.trader)} УЛ${r.level}</span>`).join('')}
                    ${stReq.map((r) => {
                      const sName = stations.find((x) => x.id === r.station)?.name || r.station;
                      return `<span class="tag">${escapeHtml(sName)} ${r.level}</span>`;
                    }).join('')}
                  </div>` : ''}
                ${bonuses.length ? `<div style="margin-top:6px;font-size:11.5px;color:#8fd4a4">${bonuses.map((b) => escapeHtml(typeof b === 'string' ? b : (b.name || b.type || ''))).join(' · ')}</div>` : ''}
              </div>` : '<div style="margin-top:8px;font-size:11.5px;color:var(--green)">Максимальный уровень</div>'}
          </div>`;
      }).join('') || '<div class="empty-state"><h3>Нет данных по убежищу</h3><p>Нажмите «База» вверху для синхронизации.</p></div>'}
    </div>
  `;

  body.querySelectorAll('.hideout-lvl-btns button').forEach((btn) => {
    btn.addEventListener('click', () => {
      const stId = btn.parentElement.dataset.st;
      state.progress.hideoutLevels[stId] = Number(btn.dataset.lv);
      scheduleSaveProgress();
      renderHideout(container);
    });
  });
}

function renderCraftsTab(body) {
  const crafts = Array.isArray(state.crafts) ? state.crafts : [];
  if (crafts.length === 0) {
    body.innerHTML = `<div class="card empty-state"><h3>Нет данных по крафтам</h3><p>Нажмите <b>«База»</b> в правом верхнем углу, чтобы загрузить <code>crafts.json</code>.</p></div>`;
    return;
  }

  const stMap = {};
  for (const s of state.hideout || []) stMap[s.id] = s.name;

  body.innerHTML = `
    <div class="toolbar">
      <input class="input" id="cr-search" placeholder="Поиск продукта или ингредиента..." value="${escapeHtml(crSearch)}" style="width:280px" />
      <label class="btn sm" style="gap:6px"><input type="checkbox" id="cr-avail" ${crOnlyAvail ? 'checked' : ''} style="accent-color:var(--brass)" /><span>Доступны по моим уровням</span></label>
      <span class="mono" id="cr-count" style="font-size:11px;color:var(--text-dim);margin-left:auto"></span>
    </div>
    <div class="items-table-wrap">
      <table class="items-table">
        <thead>
          <tr>
            <th>Продукт</th>
            <th>Станция</th>
            <th>Время</th>
            <th>Себестоимость</th>
            <th>Выручка</th>
            <th>Прибыль</th>
            <th>₽ / час</th>
          </tr>
        </thead>
        <tbody id="cr-tbody"></tbody>
      </table>
    </div>
  `;

  const paint = () => {
    const tbody = document.getElementById('cr-tbody');
    const cntEl = document.getElementById('cr-count');
    if (!tbody) return;
    const q = crSearch.trim().toLowerCase();

    const rows = crafts.map((c) => {
      const prodIt = state.itemsById[c.prod?.id];
      const prodCount = c.prod?.c || 1;
      const rev = prodIt ? (Math.max(prodIt.p || 0, prodIt.t || 0) * prodCount) : 0;
      let cost = 0;
      const reqNames = (c.req || []).map((r) => {
        const it = state.itemsById[r.id];
        cost += bestUnitPrice(it) * (r.c || 1);
        return `${it?.s || it?.n || r.id}×${r.c || 1}`;
      });
      const profit = (rev > 0 && cost > 0) ? (rev - cost) : -Infinity;
      const durH = (c.dur || 0) / 3600;
      const perHour = (profit !== -Infinity && durH > 0) ? Math.round(profit / durH) : -Infinity;
      const stName = stMap[c.st] || c.st || '';
      const myStLvl = Number(state.progress.hideoutLevels?.[c.st] || 0);
      return { c, prodIt, prodCount, rev, cost, reqNames, profit, perHour, stName, okLvl: myStLvl >= (c.lvl || 1) };
    }).filter((r) => {
      if (crOnlyAvail && !r.okLvl) return false;
      if (!q) return true;
      return (r.prodIt?.n || '').toLowerCase().includes(q)
        || (r.stName || '').toLowerCase().includes(q)
        || r.reqNames.some((n) => n.toLowerCase().includes(q));
    }).sort((a, b) => b.perHour - a.perHour);

    if (cntEl) cntEl.textContent = rows.length > 80 ? `Показано 80 из ${rows.length}` : `Показано ${rows.length}`;

    tbody.innerHTML = rows.slice(0, 80).map((r) => {
      const ic = safeUrl(r.prodIt?.ic);
      const col = r.profit > 0 ? '#6ad48a' : r.profit === -Infinity ? 'var(--text-dim)' : '#e07a6f';
      return `
        <tr>
          <td>
            <div class="item-cell">
              ${ic ? `<img src="${escapeHtml(ic)}" loading="lazy" alt="" onerror="this.style.visibility='hidden'" />` : ''}
              <div>
                <div style="font-weight:600">${escapeHtml(r.prodIt?.n || r.c.prod?.id)}${r.prodCount > 1 ? ` ×${r.prodCount}` : ''}</div>
                <div style="font-size:11.5px;color:var(--text-dim)">${escapeHtml(r.reqNames.slice(0, 3).join(', '))}${r.reqNames.length > 3 ? '…' : ''}</div>
              </div>
            </div>
          </td>
          <td>${escapeHtml(r.stName)} <span class="tag ${r.okLvl ? 'done' : ''}">УР.${r.c.lvl || 1}</span></td>
          <td class="mono">${escapeHtml(formatDuration(r.c.dur))}</td>
          <td class="mono">${r.cost > 0 ? formatRub(r.cost) : '—'}</td>
          <td class="mono">${r.rev > 0 ? formatRub(r.rev) : '—'}</td>
          <td class="mono" style="color:${col}">${r.profit !== -Infinity ? `${r.profit > 0 ? '+' : ''}${formatRub(r.profit)}` : '—'}</td>
          <td class="mono" style="font-weight:700;color:${col}">${r.perHour !== -Infinity ? `${r.perHour > 0 ? '+' : ''}${formatRub(r.perHour)}/ч` : '—'}</td>
        </tr>`;
    }).join('') || `<tr><td colspan="7" class="empty-state">Крафты не найдены</td></tr>`;
  };

  document.getElementById('cr-search')?.addEventListener('input', (e) => { crSearch = e.target.value; paint(); });
  document.getElementById('cr-avail')?.addEventListener('change', (e) => { crOnlyAvail = e.target.checked; paint(); });
  paint();
}

// ---------------- 8. SQUAD ----------------
function buildExpiringInsuranceStripHtml() {
  const now = Date.now();
  const soon = (state.progress.raidHistory || []).filter((r) => {
    if (!r || !r.insured || r.insuranceClaimed || !r.insuranceExpiresUtc) return false;
    const ex = Date.parse(r.insuranceExpiresUtc);
    return Number.isFinite(ex) && ex > now && ex - now <= 6 * 3600 * 1000;
  });
  if (!soon.length) return '';
  const minLeft = Math.max(1, Math.round(Math.min(...soon.map((r) => Date.parse(r.insuranceExpiresUtc) - now)) / 60000));
  const label = minLeft >= 60 ? `${Math.floor(minLeft / 60)} ч ${minLeft % 60} м` : `${minLeft} мин`;
  return `
    <div class="news-ticker ins-alert-strip">
      <span class="tag danger">СТРАХОВКА</span>
      <span class="news-ticker-text" style="cursor:default">Сгорает возврат (${soon.length}): ближайшее через ${escapeHtml(label)}</span>
      <button type="button" class="card-link" id="ov-open-journal">Дневник →</button>
    </div>`;
}

function formatLeftShort(iso) {
  const ex = Date.parse(iso);
  if (!Number.isFinite(ex)) return '—';
  const diffMin = Math.round((ex - Date.now()) / 60000);
  if (diffMin <= 0) return 'истекло';
  if (diffMin < 60) return `${diffMin} мин`;
  const h = Math.floor(diffMin / 60);
  if (h < 24) return `${h} ч ${diffMin % 60} м`;
  const d = Math.floor(h / 24);
  return `${d} д ${h % 24} ч`;
}

export function renderJournal(container) {
  container.classList.remove('map-mode');
  const history = Array.isArray(state.progress.raidHistory) ? state.progress.raidHistory : [];
  const maps = getPlayableMaps();
  const total = history.length;
  const survived = history.filter((r) => r.outcome === 'survived').length;
  const kia = history.filter((r) => r.outcome === 'kia' || r.outcome === 'mia').length;
  const rated = survived + kia;
  const sr = rated > 0 ? Math.round((survived / rated) * 100) : 0;

  const activeIns = history
    .filter((r) => r.insured && !r.insuranceClaimed && r.insuranceExpiresUtc)
    .sort((a, b) => Date.parse(a.insuranceExpiresUtc) - Date.parse(b.insuranceExpiresUtc));

  const byMap = {};
  for (const r of history) {
    if (!r.mapName && !r.map) continue;
    const key = r.mapName || r.map;
    byMap[key] = byMap[key] || { n: 0, s: 0, k: 0 };
    byMap[key].n++;
    if (r.outcome === 'survived') byMap[key].s++;
    else if (r.outcome === 'kia' || r.outcome === 'mia') byMap[key].k++;
  }
  const mapRows = Object.entries(byMap).sort((a, b) => b[1].n - a[1].n).slice(0, 6);

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Дневник рейдов и страховка</h1>
          <div class="page-sub">Автоматическая запись из логов EFT · таймер возврата снаряжения у Прапора (72ч) и Терапевта (6д)</div>
        </div>
        <button type="button" class="btn primary sm" id="jrn-add-open">+ Добавить рейд</button>
      </div>

      <div class="card hidden" id="jrn-add-form" style="margin-bottom:14px">
        <div class="card-title"><span>Новый рейд / страховка</span></div>
        <div class="settings-grid" style="grid-template-columns:repeat(auto-fit,minmax(160px,1fr))">
          <div class="field">
            <label>Локация</label>
            <select class="select" id="jrn-new-map">
              ${maps.map((m) => `<option value="${escapeHtml(m.normalizedName)}" data-name="${escapeHtml(m.name)}" ${m.normalizedName === state.selectedMap ? 'selected' : ''}>${escapeHtml(m.name)}</option>`).join('')}
            </select>
          </div>
          <div class="field">
            <label>Итог</label>
            <select class="select" id="jrn-new-outcome">
              <option value="survived">Выжил</option>
              <option value="kia">Погиб</option>
              <option value="mia">Пропал</option>
              <option value="">Не указано</option>
            </select>
          </div>
          <div class="field">
            <label>Страховка</label>
            <select class="select" id="jrn-new-ins">
              <option value="">Без страховки</option>
              <option value="prapor">Прапор (72ч)</option>
              <option value="therapist">Терапевт (6д)</option>
            </select>
          </div>
          <div class="field">
            <label>Заметка</label>
            <input class="input" id="jrn-new-note" placeholder="Например: квест + броня 5 кл." maxlength="100" />
          </div>
        </div>
        <div style="display:flex;gap:8px;margin-top:10px">
          <button type="button" class="btn primary sm" id="jrn-save-new">Сохранить</button>
          <button type="button" class="btn sm" id="jrn-cancel-new">Отмена</button>
        </div>
      </div>

      <div class="journal-grid" style="margin-bottom:14px">
        <div class="card">
          <div class="card-title"><span>Сводка выживания</span></div>
          <div class="journal-stats">
            <div><span class="mono journal-stat-num">${total}</span><span class="journal-stat-lbl">Всего</span></div>
            <div><span class="mono journal-stat-num" style="color:var(--ok)">${survived}</span><span class="journal-stat-lbl">Выжил</span></div>
            <div><span class="mono journal-stat-num" style="color:var(--danger)">${kia}</span><span class="journal-stat-lbl">Погиб</span></div>
            <div><span class="mono journal-stat-num" style="color:var(--accent-strong)">${sr}%</span><span class="journal-stat-lbl">SR</span></div>
          </div>
          ${mapRows.length ? `<div class="journal-map-chips">${mapRows.map(([nm, st]) => `<span class="tag">${escapeHtml(nm)}: ${st.s}/${st.s + st.k || st.n}</span>`).join('')}</div>` : ''}
        </div>

        <div class="card">
          <div class="card-title"><span>Активные страховки (${activeIns.length})</span></div>
          ${activeIns.length ? activeIns.map((r) => {
            const leftMs = Date.parse(r.insuranceExpiresUtc) - Date.now();
            const cls = leftMs <= 6 * 3600 * 1000 ? 'danger' : leftMs <= 18 * 3600 * 1000 ? 'warn' : 'ok';
            const trName = r.insured === 'therapist' ? 'Терапевт' : 'Прапор';
            return `
              <div class="journal-ins-row">
                <div>
                  <b>${escapeHtml(r.mapName || r.map || 'Рейд')}</b>
                  <span class="mono" style="color:var(--text-dim);font-size:11.5px"> · ${trName}${r.note ? ` · ${escapeHtml(r.note)}` : ''}</span>
                </div>
                <div style="display:flex;align-items:center;gap:6px">
                  <span class="tag ${cls === 'danger' ? 'danger' : cls === 'warn' ? 'kappa' : 'done'} mono">${escapeHtml(formatLeftShort(r.insuranceExpiresUtc))}</span>
                  <button type="button" class="btn sm success" data-jrn-claim="${escapeHtml(r.id)}">Забрал</button>
                </div>
              </div>`;
          }).join('') : `<div style="font-size:12.5px;color:var(--text-dim)">Нет активных страховок. Отметьте страховку в истории рейдов или добавьте вручную.</div>`}
        </div>
      </div>

      <div class="card">
        <div class="card-title"><span>История рейдов</span></div>
        ${history.length ? history.map((r) => {
          const dt = r.endedUtc || r.startedUtc;
          const dtStr = dt ? new Date(dt).toLocaleString('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
          const mins = r.durationSec ? `${Math.max(1, Math.round(r.durationSec / 60))} мин` : '';
          return `
            <div class="journal-row">
              <div style="min-width:140px">
                <b>${escapeHtml(r.mapName || r.map || 'Локация')}</b>
                <div class="mono" style="font-size:11px;color:var(--text-dim)">${escapeHtml(dtStr)}${mins ? ` · ${mins}` : ''}</div>
              </div>
              <div style="display:flex;gap:4px;flex-wrap:wrap;align-items:center">
                <button type="button" class="btn sm ${r.outcome === 'survived' ? 'success' : ''}" data-jrn-out="${escapeHtml(r.id)}" data-val="survived">Выжил</button>
                <button type="button" class="btn sm ${r.outcome === 'kia' ? 'danger' : ''}" data-jrn-out="${escapeHtml(r.id)}" data-val="kia">Погиб</button>
              </div>
              <div style="display:flex;gap:4px;flex-wrap:wrap;align-items:center;margin-left:auto">
                <button type="button" class="btn sm ${r.insured === 'prapor' ? 'primary' : ''}" data-jrn-ins="${escapeHtml(r.id)}" data-val="prapor">Прапор</button>
                <button type="button" class="btn sm ${r.insured === 'therapist' ? 'primary' : ''}" data-jrn-ins="${escapeHtml(r.id)}" data-val="therapist">Терапевт</button>
                <button type="button" class="btn sm" data-jrn-del="${escapeHtml(r.id)}" title="Удалить запись">×</button>
              </div>
            </div>`;
        }).join('') : `<div class="empty-state"><p>Пока нет записей. Как только зайдёте в рейд с включёнными логами EFT, он появится здесь автоматически.</p></div>`}
      </div>
    </div>`;

  const form = container.querySelector('#jrn-add-form');
  container.querySelector('#jrn-add-open')?.addEventListener('click', () => form?.classList.toggle('hidden'));
  container.querySelector('#jrn-cancel-new')?.addEventListener('click', () => form?.classList.add('hidden'));
  container.querySelector('#jrn-save-new')?.addEventListener('click', () => {
    const sel = container.querySelector('#jrn-new-map');
    const mapNorm = sel?.value || 'customs';
    const mapName = sel?.selectedOptions?.[0]?.dataset?.name || mapNorm;
    const outcome = container.querySelector('#jrn-new-outcome')?.value || '';
    const ins = container.querySelector('#jrn-new-ins')?.value || '';
    const note = (container.querySelector('#jrn-new-note')?.value || '').trim();
    const hours = ins === 'therapist' ? 144 : ins === 'prapor' ? 72 : 0;
    addRaidLogEntry({
      map: mapNorm,
      mapName,
      outcome,
      insured: ins,
      insuranceExpiresUtc: hours ? new Date(Date.now() + hours * 3600 * 1000).toISOString() : '',
      insuranceClaimed: false,
      note,
    });
    toast('Рейд добавлен в дневник', 'ok', 2000);
    renderJournal(container);
  });
  container.querySelectorAll('[data-jrn-claim]').forEach((b) => b.addEventListener('click', () => {
    updateRaidLogEntry(b.dataset.jrnClaim, { insuranceClaimed: true });
    toast('Страховка отмечена как забранная', 'ok', 1800);
    renderJournal(container);
  }));
  container.querySelectorAll('[data-jrn-out]').forEach((b) => b.addEventListener('click', () => {
    updateRaidLogEntry(b.dataset.jrnOut, { outcome: b.dataset.val });
    renderJournal(container);
  }));
  container.querySelectorAll('[data-jrn-ins]').forEach((b) => b.addEventListener('click', () => {
    const ins = b.dataset.val;
    const cur = (state.progress.raidHistory || []).find((x) => x.id === b.dataset.jrnIns);
    if (cur?.insured === ins) {
      updateRaidLogEntry(b.dataset.jrnIns, { insured: '', insuranceExpiresUtc: '', insuranceClaimed: false });
    } else {
      const hours = ins === 'therapist' ? 144 : 72;
      const baseMs = cur?.endedUtc ? Date.parse(cur.endedUtc) || Date.now() : Date.now();
      updateRaidLogEntry(b.dataset.jrnIns, {
        insured: ins,
        insuranceExpiresUtc: new Date(baseMs + hours * 3600 * 1000).toISOString(),
        insuranceClaimed: false,
      });
    }
    renderJournal(container);
  }));
  container.querySelectorAll('[data-jrn-del]').forEach((b) => b.addEventListener('click', () => {
    deleteRaidLogEntry(b.dataset.jrnDel);
    renderJournal(container);
  }));
}

export function renderSquad(container, navTo) {
  container.classList.remove('map-mode');
  const myPayload = {
    n: state.settings.nickname || 'Я',
    m: state.settings.gameMode,
    a: state.progress.activeTasks,
  };
  const myCode = 'RC1:' + btoa(unescape(encodeURIComponent(JSON.stringify(myPayload))));

  const allMembers = [{ n: myPayload.n + ' (вы)', a: myPayload.a, self: true }, ...state.squadMembers];
  const maps = getPlayableMaps();
  const matrix = maps.map((map) => {
    const memberSets = allMembers.map((mem) => {
      return (mem.a || []).filter((tid) => {
        const t = state.tasksById[tid];
        return t && (t.map === map.id || t.maps?.includes(map.id));
      });
    });
    const freq = {};
    for (const arr of memberSets) for (const id of arr) freq[id] = (freq[id] || 0) + 1;
    const shared = Object.entries(freq).filter(([, c]) => c >= 2).map(([id]) => id);
    const total = memberSets.reduce((s, x) => s + x.length, 0);
    return { map, memberSets, shared, total };
  }).filter((r) => r.total > 0).sort((a, b) => b.shared.length - a.shared.length || b.total - a.total);

  const badgeText = state.squadConnecting
    ? 'ПОДКЛЮЧЕНИЕ...'
    : state.squadLive?.connected
      ? `В СЕТИ · ${escapeHtml(state.squadLive.roomCode)}`
      : 'ОТКЛЮЧЕН';
  const badgeCls = state.squadConnecting ? 'active' : state.squadLive?.connected ? 'done' : 'danger';

  container.innerHTML = `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Комната с друзьями</h1>
          <div class="page-sub">Метки и пинги Shift+Клик на карте в реальном времени · шифрование прямо на ПК</div>
        </div>
        <span class="tag ${badgeCls}">${badgeText}</span>
      </div>

      <div class="card" style="margin-bottom:16px">
        <div class="card-title">
          <span>Совместный рейд</span>
          <span class="tag ${badgeCls}">${state.squadConnecting ? 'Подключение...' : state.squadLive?.connected ? (state.squadLive.mode === 'cloud' ? 'AES-256 · Онлайн' : 'LAN · Онлайн') : 'Не подключено'}</span>
        </div>
        <div class="settings-grid">
          <div>
            <p style="font-size:13px;color:var(--text-muted);margin-bottom:12px;line-height:1.5">
              Создайте комнату и отправьте код другу. Координаты, ники и квесты шифруются локально ключом из кода.
            </p>
            <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center">
              <button type="button" class="btn primary" id="sq-cloud-create" ${state.squadConnecting ? 'disabled' : ''}>Создать комнату</button>
              ${state.squadLive?.connected ? `<button type="button" class="btn" id="sq-copy-room">Скопировать код</button><button type="button" class="btn danger sm" id="sq-leave">Выйти</button>` : ''}
            </div>
            ${state.squadLive?.connected && state.squadLive?.roomCode ? `
              <div class="squad-code-box">
                <span class="squad-code-label">Код комнаты</span>
                <b class="mono squad-code-val">${escapeHtml(state.squadLive.roomCode)}</b>
              </div>` : ''}
          </div>
          <div>
            <div class="field" style="margin-bottom:8px">
              <label>Ввести код друга</label>
              <div class="field-row">
                <input class="input mono" id="sq-cloud-code" placeholder="K9X2-M4QP-7V3R" value="${state.squadLive?.mode === 'cloud' ? escapeHtml(state.squadLive.roomCode || '') : ''}" />
                <button type="button" class="btn primary" id="sq-cloud-join" ${state.squadConnecting ? 'disabled' : ''}>Войти</button>
              </div>
            </div>
          </div>
        </div>
        ${Object.keys(state.squadPeers || {}).length ? `
          <div class="squad-peers-grid">
            ${Object.values(state.squadPeers).map((p) => {
              const armColors = { 'Нет': '#64748b', 'Белая': '#f3f4f6', 'Жёлтая': '#facc15', 'Зелёная': '#22c55e', 'Красная': '#ef4444', 'Синяя': '#3b82f6', 'Фиолет.': '#a855f7' };
              const stNames = { alive: 'Жив', wounded: 'Ранен', looting: 'Лутаюсь', extracted: 'Вышел' };
              const dotCol = (p.gear?.armband && Object.hasOwn(armColors, p.gear.armband)) ? armColors[p.gear.armband] : '#64748b';
              const parts = [p.gear?.helmet, p.gear?.weapon, p.gear?.backpack].filter(Boolean);
              const stLabel = (p.status && Object.hasOwn(stNames, p.status)) ? stNames[p.status] : 'Жив';
              const needCnt = Array.isArray(p.neededItems) ? p.neededItems.length : 0;
              return `
                <div class="squad-peer-card">
                  <div class="squad-peer-head">
                    <span class="ov-armband-dot" style="background:${dotCol}"></span>
                    <b>${escapeHtml(p.nickname || 'Боец')}</b>
                    <span class="tag ${p.status === 'wounded' ? 'danger' : p.status === 'extracted' ? 'done' : 'active'}">${escapeHtml(stLabel)}</span>
                  </div>
                  <div class="squad-peer-sub">${escapeHtml(state.mapsByNorm[p.map]?.name || p.map || 'Вне карты')}${p.gear?.armband && p.gear.armband !== 'Нет' ? ` · Повязка: ${escapeHtml(p.gear.armband)}` : ''}${needCnt ? ` · Нужно: ${needCnt} шт.` : ''}</div>
                  ${parts.length ? `<div class="squad-peer-sub">${escapeHtml(parts.join(' · '))}</div>` : ''}
                </div>`;
            }).join('')}
          </div>` : ''}
      </div>

      <div class="card" style="margin-bottom:16px">
        <div class="card-title">
          <span>Пульс отряда и примета (анти-тимкилл на F8)</span>
          <span class="tag">${escapeHtml(({ alive: 'Жив', wounded: 'Ранен', looting: 'Лутаюсь', extracted: 'Вышел' })[state.squadSelf?.status || 'alive'])}</span>
        </div>
        <div class="squad-pulse-grid">
          <div class="field">
            <label>Цвет повязки</label>
            <div class="armband-chips">
              ${['Нет', 'Белая', 'Жёлтая', 'Зелёная', 'Красная', 'Синяя', 'Фиолет.'].map((nm) => `<button type="button" class="lvl-chip ${(state.squadSelf?.armband || 'Нет') === nm ? 'active' : ''}" data-sq-arm="${nm}">${nm}</button>`).join('')}
            </div>
          </div>
          <div class="field">
            <label>Статус в рейде</label>
            <div class="armband-chips">
              ${[['alive', 'Жив'], ['wounded', 'Ранен'], ['looting', 'Лутаюсь'], ['extracted', 'Вышел']].map(([k, lbl]) => `<button type="button" class="lvl-chip ${(state.squadSelf?.status || 'alive') === k ? 'active' : ''}" data-sq-st="${k}">${lbl}</button>`).join('')}
            </div>
          </div>
          <div class="field">
            <label>Шлем</label>
            <input class="input" id="sq-self-helmet" maxlength="40" placeholder="Например: Улач / Алтын" value="${escapeHtml(state.squadSelf?.helmet || '')}" />
          </div>
          <div class="field">
            <label>Оружие</label>
            <input class="input" id="sq-self-weapon" maxlength="40" placeholder="Например: М4 / АК-74М" value="${escapeHtml(state.squadSelf?.weapon || '')}" />
          </div>
          <div class="field">
            <label>Рюкзак</label>
            <select class="select" id="sq-self-bag">
              ${['С рюкзаком', 'Без рюкзака', 'Большой рюкзак'].map((b) => `<option value="${b}" ${(state.squadSelf?.backpack || 'С рюкзаком') === b ? 'selected' : ''}>${b}</option>`).join('')}
            </select>
          </div>
        </div>
      </div>

      ${Object.keys(state.squadNeedsByItem || {}).length ? `
        <div class="card" style="margin-bottom:16px">
          <div class="card-title"><span>Радар нужного лута отряда (${Object.keys(state.squadNeedsByItem).length})</span></div>
          <div class="squad-radar-list">
            ${Object.entries(state.squadNeedsByItem).slice(0, 24).map(([iid, reasons]) => {
              const it = state.itemsById[iid];
              const nm = it?.s || it?.n || iid;
              return `<span class="tag squad-tag" title="${escapeHtml(reasons.map((x) => x.text).join('\n'))}">${escapeHtml(nm)} · ${escapeHtml([...new Set(reasons.map((x) => x.peer))].join(', '))}</span>`;
            }).join('')}
          </div>
        </div>` : ''}

      <details class="card ss-details-card" style="margin-bottom:16px">
        <summary class="card-details-summary">Дополнительно · LAN-сервер и офлайн-код (RC1)</summary>
        <div style="padding-top:12px;display:flex;flex-direction:column;gap:14px">
          <div class="settings-grid">
            <div style="display:flex;flex-direction:column;gap:8px">
              <div style="font-size:13px;font-weight:600">Ваш офлайн-код квестов (RC1)</div>
              <textarea class="textarea" rows="3" readonly id="sq-my-code">${escapeHtml(myCode)}</textarea>
              <div style="display:flex;gap:8px;flex-wrap:wrap">
                <button type="button" class="btn sm primary" id="sq-copy">Скопировать RC1-код</button>
                <button type="button" class="btn sm" id="sq-briefing">Брифинг для Discord</button>
              </div>
            </div>
            <div style="display:flex;flex-direction:column;gap:8px">
              <div style="font-size:13px;font-weight:600">Добавить друга по RC1-коду</div>
              <textarea class="textarea" rows="3" id="sq-friend-code" placeholder="Вставьте код RC1:... от друга"></textarea>
              <div style="display:flex;gap:8px;flex-wrap:wrap">
                <button type="button" class="btn sm primary" id="sq-add">Добавить</button>
                <button type="button" class="btn sm danger" id="sq-clear">Очистить</button>
              </div>
              ${state.squadMembers.length ? `
                <div style="display:flex;flex-wrap:wrap;gap:6px">
                  ${state.squadMembers.map((m, i) => `<span class="tag active">${escapeHtml(m.n)} (${m.a?.length || 0}) <b style="cursor:pointer;margin-left:4px" data-del-sq="${i}">×</b></span>`).join('')}
                </div>` : ''}
            </div>
          </div>
          <div style="border-top:1px solid var(--border);padding-top:12px;display:flex;flex-direction:column;gap:8px">
            <div style="font-size:13px;font-weight:600">Локальный LAN / свой WebSocket relay</div>
            <div class="field-row" style="flex-wrap:wrap">
              <button type="button" class="btn sm" id="sq-host">Запустить LAN-хост (порт ${state.settings.squadPort || 47651})</button>
              <input class="input mono" id="sq-ws-url" placeholder="ws://192.168.1.50:47651/ws" value="${escapeHtml(state.settings.squadRelayUrl || '')}" style="min-width:220px" />
              <input class="input mono" id="sq-ws-room" placeholder="ABCD-1234" style="max-width:140px" />
              <button type="button" class="btn sm" id="sq-join">Войти по ws://</button>
            </div>
            ${state.squadLive?.shareUrls?.length ? `<div class="mono" style="font-size:11.5px;color:var(--accent-strong)">${state.squadLive.shareUrls.map((u) => escapeHtml(u)).join('<br/>')}</div>` : ''}
          </div>
        </div>
      </details>

      <div class="card">
        <div class="card-title"><span>Общие квесты по картам</span></div>
        ${matrix.length ? `
          <div class="table-scroll">
            <table class="squad-table">
              <thead>
                <tr>
                  <th>Карта</th>
                  ${allMembers.map((m) => `<th>${escapeHtml(m.n)}</th>`).join('')}
                  <th>Общие квесты</th>
                </tr>
              </thead>
              <tbody>
                ${matrix.map((r) => `
                  <tr>
                    <td><button type="button" class="btn sm" data-sq-map="${escapeHtml(r.map.normalizedName)}">${escapeHtml(r.map.name)}</button></td>
                    ${r.memberSets.map((arr) => `<td class="mono">${arr.length}</td>`).join('')}
                    <td>${r.shared.length ? r.shared.map((id) => `<span class="overlap-chip">${escapeHtml(state.tasksById[id]?.name || id)}</span>`).join('') : '<span style="color:var(--text-dim)">—</span>'}</td>
                  </tr>`).join('')}
              </tbody>
            </table>
          </div>
        ` : `<div class="empty-state"><p>Отметьте свои активные квесты и добавьте друга, чтобы увидеть совпадения по картам.</p></div>`}
      </div>
    </div>
  `;

  document.getElementById('sq-cloud-create')?.addEventListener('click', () => {
    state.squadConnecting = true;
    renderSquad(container, navTo);
    postHost('squadCloudCreate');
  });
  document.getElementById('sq-cloud-join')?.addEventListener('click', () => {
    const code = document.getElementById('sq-cloud-code').value.trim();
    if (!code) { toast('Вставьте код комнаты от друга', 'warn'); return; }
    state.squadConnecting = true;
    renderSquad(container, navTo);
    postHost('squadCloudJoin', { room: code });
  });
  document.getElementById('sq-copy-room')?.addEventListener('click', () => {
    copyText(state.squadLive.roomCode || '', 'Код комнаты скопирован!');
  });
  document.getElementById('sq-host')?.addEventListener('click', () => {
    state.squadConnecting = true;
    renderSquad(container, navTo);
    postHost('squadHost', { port: state.settings.squadPort || 47651 });
  });
  document.getElementById('sq-join')?.addEventListener('click', () => {
    const url = document.getElementById('sq-ws-url').value.trim();
    const room = document.getElementById('sq-ws-room').value.trim();
    if (!url) { toast('Укажите ws:// или wss:// адрес комнаты', 'warn'); return; }
    state.squadConnecting = true;
    renderSquad(container, navTo);
    postHost('squadJoin', { url, room });
  });
  document.getElementById('sq-leave')?.addEventListener('click', () => {
    postHost('squadLeave');
    state.squadPeers = {};
    state.squadPings = [];
    state.squadNeedsByItem = {};
  });

  // Squad pulse / anti-teamkill handlers
  const emitPulse = () => window.dispatchEvent(new CustomEvent('raidcmd:squadBroadcastPulse'));
  container.querySelectorAll('[data-sq-arm]').forEach((b) => b.addEventListener('click', () => {
    saveSquadSelfLocal({ armband: b.dataset.sqArm });
    container.querySelectorAll('[data-sq-arm]').forEach((x) => x.classList.toggle('active', x === b));
    emitPulse();
  }));
  container.querySelectorAll('[data-sq-st]').forEach((b) => b.addEventListener('click', () => {
    saveSquadSelfLocal({ status: b.dataset.sqSt });
    container.querySelectorAll('[data-sq-st]').forEach((x) => x.classList.toggle('active', x === b));
    emitPulse();
  }));
  container.querySelector('#sq-self-helmet')?.addEventListener('change', (e) => {
    saveSquadSelfLocal({ helmet: e.target.value.trim() });
    emitPulse();
  });
  container.querySelector('#sq-self-weapon')?.addEventListener('change', (e) => {
    saveSquadSelfLocal({ weapon: e.target.value.trim() });
    emitPulse();
  });
  container.querySelector('#sq-self-bag')?.addEventListener('change', (e) => {
    saveSquadSelfLocal({ backpack: e.target.value });
    emitPulse();
  });
  document.getElementById('sq-copy')?.addEventListener('click', () => {
    copyText(myCode, 'RC1-код скопирован!');
  });
  document.getElementById('sq-briefing')?.addEventListener('click', () => {
    const top = matrix[0];
    const mapName = top ? top.map.name : (state.mapsByNorm[state.selectedMap]?.name || '—');
    const sharedNames = top ? top.shared.map((id) => state.tasksById[id]?.name || id) : [];
    const keysSet = new Set();
    if (top) {
      const taskIds = new Set(top.memberSets.flat());
      for (const tid of taskIds) {
        for (const ob of state.tasksById[tid]?.objs || []) {
          for (const grp of ob.keys || []) {
            for (const kid of grp) keysSet.add(state.itemsById[kid]?.n || kid);
          }
        }
      }
    }
    const lines = [
      `**Брифинг отряда · ${mapName}**`,
      `Бойцы: ${allMembers.map((m) => m.n).join(', ')}`,
      sharedNames.length ? `Общие квесты: ${sharedNames.join(', ')}` : 'Общие квесты: нет пересечений',
      keysSet.size ? `Нужные ключи: ${[...keysSet].slice(0, 12).join(', ')}` : 'Ключи: не требуются',
      state.squadLive?.roomCode ? `Комната RaidHub: \`${state.squadLive.roomCode}\`` : '',
    ].filter(Boolean);
    copyText(lines.join('\n'), 'Брифинг для Discord скопирован!');
  });
  document.getElementById('sq-add')?.addEventListener('click', () => {
    const raw = document.getElementById('sq-friend-code').value.trim();
    if (!raw.startsWith('RC1:')) { toast('Неверный формат кода (нужен RC1:...)', 'err'); return; }
    try {
      const obj = JSON.parse(decodeURIComponent(escape(atob(raw.slice(4)))));
      state.squadMembers.push({ n: String(obj.n || 'Друг'), m: String(obj.m || 'regular'), a: Array.isArray(obj.a) ? obj.a : [] });
      saveSquadLocal();
      toast(`Добавлен боец: ${obj.n || 'Друг'}`, 'ok');
      renderSquad(container, navTo);
    } catch {
      toast('Не удалось прочитать код друга', 'err');
    }
  });
  document.getElementById('sq-clear')?.addEventListener('click', () => {
    state.squadMembers = [];
    saveSquadLocal();
    renderSquad(container, navTo);
  });
  container.querySelectorAll('[data-del-sq]').forEach((x) => {
    x.addEventListener('click', () => {
      state.squadMembers.splice(Number(x.dataset.delSq), 1);
      saveSquadLocal();
      renderSquad(container, navTo);
    });
  });
  container.querySelectorAll('[data-sq-map]').forEach((b) => {
    b.addEventListener('click', () => { state.selectedMap = b.dataset.sqMap; navTo('maps'); });
  });
}

// ---------------- 9. SETTINGS (iOS Inset Grouped, max-width 780px) ----------------
const HOTKEY_DEFS = [
  { id: 'screenSync', label: 'Скан экрана для авто-квестов', fallback: 'F6' },
  { id: 'ocr', label: 'Цена предмета под курсором', fallback: 'F7' },
  { id: 'overlay', label: 'Показать или скрыть мини-карту', fallback: 'F8' },
  { id: 'clickThrough', label: 'Прокликивание мини-карты', fallback: 'F9' },
  { id: 'center', label: 'Центр карты на игроке', fallback: 'F10' },
];

const HOTKEY_PRESETS = [
  {
    id: 'fn',
    label: 'F6–F10',
    hotkeys: { screenSync: 'F6', ocr: 'F7', overlay: 'F8', clickThrough: 'F9', center: 'F10' },
  },
  {
    id: 'ctrl_shift',
    label: 'Ctrl+Shift+F6–F10',
    hotkeys: {
      screenSync: 'Ctrl+Shift+F6',
      ocr: 'Ctrl+Shift+F7',
      overlay: 'Ctrl+Shift+F8',
      clickThrough: 'Ctrl+Shift+F9',
      center: 'Ctrl+Shift+F10',
    },
  },
  {
    id: 'alt',
    label: 'Alt+F6–F10',
    hotkeys: {
      screenSync: 'Alt+F6',
      ocr: 'Alt+F7',
      overlay: 'Alt+F8',
      clickThrough: 'Alt+F9',
      center: 'Alt+F10',
    },
  },
];

function getActiveHotkeyPresetId(hk) {
  const norm = (v) => String(v || '').trim().toLowerCase().replace(/\s+/g, '');
  for (const pr of HOTKEY_PRESETS) {
    const match = HOTKEY_DEFS.every((d) => norm(hk?.[d.id] || d.fallback) === norm(pr.hotkeys[d.id]));
    if (match) return pr.id;
  }
  return '';
}

function getHotkeyStatusInfo(actionId, combo) {
  const raw = state.hotkeyStatuses;
  let item = null;
  const norm = (v) => String(v || '').trim().toLowerCase().replace(/\s+/g, '');
  const idNorm = norm(actionId);
  const comboNorm = norm(combo);

  if (Array.isArray(raw)) {
    item = raw.find((x) => {
      if (!x || typeof x !== 'object') return false;
      const xId = norm(x.id || x.action || x.name || x.role || '');
      const xKey = norm(x.key || x.hotkey || x.combo || x.binding || '');
      return (xId && (xId === idNorm || xId.includes(idNorm))) || (xKey && comboNorm && xKey === comboNorm);
    }) || null;
  } else if (raw && typeof raw === 'object') {
    item = raw[actionId] || raw[combo] || null;
    if (!item) {
      for (const [k, v] of Object.entries(raw)) {
        if (norm(k) === idNorm) { item = v; break; }
      }
    }
  }

  if (item === null || item === undefined) return { cls: '', text: '—', title: 'Статус клавиши ожидается' };
  if (typeof item === 'boolean') {
    return item
      ? { cls: 'ok', text: 'OK', title: 'Клавиша успешно зарегистрирована' }
      : { cls: 'err', text: 'Занята', title: 'Клавиша занята другой программой' };
  }
  const ok = item.ok === true || item.registered === true || item.success === true || String(item.status || '').toLowerCase() === 'ok';
  const errMsg = String(item.error || item.message || item.reason || '');
  return ok
    ? { cls: 'ok', text: 'OK', title: 'Клавиша успешно зарегистрирована' }
    : { cls: 'err', text: 'Занята', title: errMsg || 'Клавиша занята другой программой — попробуйте другой пресет' };
}

export function updateHotkeyStatusesInPlace() {
  const hk = state.settings.hotkeys || { screenSync: 'F6', ocr: 'F7', overlay: 'F8', clickThrough: 'F9', center: 'F10' };
  for (const def of HOTKEY_DEFS) {
    const combo = hk[def.id] || def.fallback;
    const kbd = document.querySelector(`[data-hk-kbd="${def.id}"]`);
    if (kbd) kbd.textContent = combo;
    const badge = document.querySelector(`[data-hk-badge="${def.id}"]`);
    if (badge) {
      const info = getHotkeyStatusInfo(def.id, combo);
      badge.className = `hk-status-badge${info.cls ? ` ${info.cls}` : ''}`;
      badge.textContent = info.text;
      badge.title = info.title;
    }
  }
  const activePreset = getActiveHotkeyPresetId(hk);
  document.querySelectorAll('.hk-preset-btn[data-hk-preset]').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.hkPreset === activePreset);
  });
}

export function renderSettings(container) {
  container.classList.remove('map-mode');
  const s = state.settings;
  const w = state.watchers;
  const upd = state.updateInfo;
  const hk = s.hotkeys || { screenSync: 'F6', ocr: 'F7', overlay: 'F8', clickThrough: 'F9', center: 'F10' };
  const activeHkPreset = getActiveHotkeyPresetId(hk);
  const curLayout = s.uiLayout === 'classic' ? 'classic' : 'ios';
  const isLegacyTheme = ['olive', 'multicam', 'metal', 'telnyashka'].includes(s.theme);

  container.innerHTML = `
    <div class="page settings-page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Настройки</h1>
          <div class="page-sub">Сохраняется автоматически на этом ПК · v${escapeHtml(state.appVersion || '0.7.0')}</div>
        </div>
      </div>

      <div class="ios-settings-stack">
        <!-- 1. Профиль и режим -->
        <section class="ios-group">
          <div class="ios-group-title">Профиль и режим</div>
          <div class="ios-group-card">
            <div class="ios-profile-row">
              <div class="field" style="flex:1;margin:0">
                <label>Позывной (для отряда)</label>
                <input class="input" id="st-nick" value="${escapeHtml(s.nickname)}" />
              </div>
              <div class="field" style="width:96px;margin:0">
                <label>Уровень</label>
                <input class="input mono" id="st-lvl" type="number" min="1" max="79" value="${Number(s.playerLevel || 1)}" />
              </div>
              <div class="field" style="width:124px;margin:0">
                <label>Фракция</label>
                <select class="select" id="st-faction">
                  <option value="" ${!s.pmcFaction ? 'selected' : ''}>Любая</option>
                  <option value="USEC" ${String(s.pmcFaction || '').toUpperCase() === 'USEC' ? 'selected' : ''}>USEC</option>
                  <option value="BEAR" ${String(s.pmcFaction || '').toUpperCase() === 'BEAR' ? 'selected' : ''}>BEAR</option>
                </select>
              </div>
            </div>
            <div class="switch-row">
              <span>Переключать режим (PvP / PvE / Сезон) по логам</span>
              <input type="checkbox" id="st-automode" ${s.autoSwitchMode ? 'checked' : ''} />
            </div>
            <div class="switch-row">
              <span>Обновлять базу карт и цен при запуске</span>
              <input type="checkbox" id="st-autosync-start" ${s.autoSyncDataOnStart !== false ? 'checked' : ''} />
            </div>
          </div>
        </section>

        <!-- 2. Папки и сканер -->
        <section class="ios-group">
          <div class="ios-group-title">Папки и сканер</div>
          <div class="ios-group-card" id="st-screen-sync-card">
            <div class="field">
              <label>Скриншоты игры ${w.screenshotsExists ? '<span class="tag done">Найдено</span>' : '<span class="tag danger">Не найдено</span>'}</label>
              <div class="field-row">
                <input class="input mono" id="st-shot-path" value="${escapeHtml(s.screenshotsPath)}" placeholder="Сделайте 1 PrintScreen в игре — папка найдётся сама" />
                <button type="button" class="btn" id="st-pick-shot">Обзор</button>
              </div>
            </div>
            <div class="field">
              <label>Логи игры ${w.logsExists ? '<span class="tag done">Найдено</span>' : '<span class="tag danger">Не найдено</span>'}</label>
              <div class="field-row">
                <input class="input mono" id="st-logs-path" value="${escapeHtml(s.logsPath)}" />
                <button type="button" class="btn" id="st-pick-logs">Обзор</button>
              </div>
              ${buildLogsActiveMetaHtml(w)}
              ${buildLogsInstallationsHtml(w, s.logsPath)}
            </div>
            <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:10px">
              <button type="button" class="btn sm" id="st-autodetect">Найти автоматически</button>
              <button type="button" class="btn sm" id="st-scan-logs">Проверить логи</button>
              <button type="button" class="btn sm" id="st-test-pos">Тест позиции</button>
            </div>

            <div class="switch-row">
              <span>Автоудалять скриншот после чтения позиции</span>
              <input type="checkbox" id="st-autodel" ${s.autoDeleteScreenshots ? 'checked' : ''} />
            </div>
            <div class="switch-row">
              <span>Переключать карту при входе в рейд</span>
              <input type="checkbox" id="st-automap" ${s.autoSwitchMap ? 'checked' : ''} />
            </div>
            <div class="switch-row">
              <span>Переключать этаж по высоте (Y)</span>
              <input type="checkbox" id="st-autofloor" ${s.autoSwitchFloor ? 'checked' : ''} />
            </div>
            <div class="switch-row">
              <span>Подхватывать квесты из свежих логов</span>
              <input type="checkbox" id="st-autosync" ${s.autoSyncQuestsFromLogs ? 'checked' : ''} />
            </div>
            <div class="switch-row">
              <span>Авто-квесты с экрана игры</span>
              <input type="checkbox" id="st-screen-sync" ${s.autoScreenSyncEnabled === true ? 'checked' : ''} />
            </div>

            <div class="screen-sync-status" id="st-ss-live-status">${buildScreenSyncLiveStatusHtml(state.screenSync)}</div>
            <div id="st-ss-warn-box">${buildScreenSyncWarnHtml(state.screenSync)}</div>
            <div class="screen-sync-actions">
              <button type="button" class="btn primary sm" id="st-ss-trigger">Сканировать (3 сек / ${escapeHtml(hk.screenSync || 'F6')})</button>
              <button type="button" class="btn sm" id="st-ss-paste" title="Можно просто нажать Ctrl+V со скриншотом в буфере обмена">Вставить скрин (Ctrl+V)</button>
              <input type="file" id="st-ss-file" accept="image/*" class="hidden" />
              <button type="button" class="btn sm${state.screenSync?.canUndo ? '' : ' hidden'}" id="st-ss-undo" title="${escapeHtml(state.screenSync?.undoSummary ? `Отменить: ${state.screenSync.undoSummary}` : 'Нет изменений для отката')}">↺ Отменить последний скан</button>
            </div>

            <details class="ss-details" id="st-ss-details" ${ssDetailsOpen ? 'open' : ''}>
              <summary>Для опытных / Диагностика</summary>
              <div class="ss-details-body">
                <div class="logs-helper-note">Логи EFT записывают только живые события (принятие/сдача квестов, карта, режим) и не хранят уровень ЧВК или уже принятые ранее квесты (<code>push-notifications</code> логирует лишь новые события).</div>
                <div class="switch-row sub">
                  <span>Считывать уровень ЧВК («Персонаж → Общее»)</span>
                  <input type="checkbox" id="st-ss-level" ${s.screenSyncLevel !== false ? 'checked' : ''} />
                </div>
                <div class="switch-row sub">
                  <span>Собирать квесты («Задачи»)</span>
                  <input type="checkbox" id="st-ss-quests" ${s.screenSyncQuests !== false ? 'checked' : ''} />
                </div>
                <div class="switch-row sub">
                  <span>Показывать уведомления с кнопкой «Отменить»</span>
                  <input type="checkbox" id="st-ss-toasts" ${s.screenSyncShowToasts !== false ? 'checked' : ''} />
                </div>
                <div class="switch-row sub">
                  <span>Карточка предмета по клавише ${escapeHtml(hk.ocr || 'F7')} (Windows OCR)</span>
                  <input type="checkbox" id="st-ocr-en" ${s.enableOcrHotkey ? 'checked' : ''} />
                </div>
                <div style="font-size:12px;color:var(--ok);margin-top:2px">${escapeHtml(state.ocrStatus || '')}</div>
                <div class="field-row" style="margin:4px 0">
                  <input class="input" id="st-ocr-test-txt" placeholder="Тест карточки (напр. Ледоруб, LEDX)" />
                  <button type="button" class="btn sm" id="st-ocr-test-btn">Тест ${escapeHtml(hk.ocr || 'F7')}</button>
                </div>
                <div class="screen-sync-note">
                  Работает 100% локально в ОЗУ — скриншоты не сохраняются на диск и никуда не отправляются. Захватывается только активное окно EFT (<code>UnityWndClass</code>), в рейде ставится пауза. Для захвата нужен режим экрана «Без рамок» (Borderless).
                </div>
                <div class="ss-diag-meta mono" id="st-ss-diag-meta">${buildScreenSyncDiagMetaHtml(state.screenSync)}</div>
                <div class="ss-raw-wrap">
                  <div class="ss-raw-head">
                    <span>Последние распознанные строки OCR (до 15)</span>
                    <button type="button" class="btn sm" id="st-ss-copy-diag">Скопировать диагностику</button>
                  </div>
                  <pre class="ss-raw-lines mono" id="st-ss-raw-lines">${escapeHtml(formatRawOcrLines(state.screenSync?.lastOcrLines))}</pre>
                </div>
              </div>
            </details>
          </div>
        </section>

        <!-- 3. Оформление -->
        <section class="ios-group">
          <div class="ios-group-title">Оформление</div>
          <div class="ios-group-card">
            <div style="font-size:12.5px;color:var(--text-muted);margin-bottom:8px;font-weight:500">Интерфейс</div>
            <div class="layout-switch-grid" id="st-layout-switch">
              <button type="button" class="layout-card ${curLayout === 'ios' ? 'active' : ''}" data-layout-opt="ios" id="st-layout-ios">
                <span class="layout-card-preview ios" aria-hidden="true"></span>
                <span>
                  <span class="layout-card-title" style="display:block">iOS Glass (новый)</span>
                  <span class="layout-card-sub" style="display:block">Верхняя пилюля и Dock снизу</span>
                </span>
              </button>
              <button type="button" class="layout-card ${curLayout === 'classic' ? 'active' : ''}" data-layout-opt="classic" id="st-layout-classic">
                <span class="layout-card-preview classic" aria-hidden="true"></span>
                <span>
                  <span class="layout-card-title" style="display:block">Классический</span>
                  <span class="layout-card-sub" style="display:block">Боковая панель со списком разделов</span>
                </span>
              </button>
            </div>

            <div style="font-size:12.5px;color:var(--text-muted);margin-bottom:8px;font-weight:500">Тема интерфейса</div>
            <div class="theme-grid" style="margin-bottom:10px">
              ${themeBtn('untar-winter', 'UNTAR Зима ❄', '#38bdf8')}
              ${themeBtn('ios-dark', 'Графит', '#5ea0ff')}
              ${themeBtn('midnight', 'Полночь', '#7d8bff')}
              ${themeBtn('slate', 'Сланец', '#b8c2d1')}
              ${themeBtn('warm', 'Тёплый', '#e0b472')}
              ${themeBtn('sage', 'Шалфей', '#63c596')}
            </div>
            <div class="switch-row" style="margin-bottom:12px">
              <span>Новогодний декор (снег и гирлянда)</span>
              <input type="checkbox" id="st-winter-fx" ${s.winterEffectsEnabled !== false ? 'checked' : ''} />
            </div>

            <details class="ss-details" style="margin-bottom:14px" ${isLegacyTheme ? 'open' : ''}>
              <summary>Классические темы</summary>
              <div class="theme-grid" style="margin-top:8px">
                ${themeBtn('olive', 'Олива', '#c4a665')}
                ${themeBtn('multicam', 'Мультикам', '#d4b26a')}
                ${themeBtn('metal', 'Металл', '#89b4d4')}
                ${themeBtn('telnyashka', 'Тельняшка', '#6cc2e8')}
              </div>
            </details>

            <div style="font-size:12.5px;color:var(--text-muted);margin-bottom:8px;font-weight:500">Оттенок фона (включая светлые палитры)</div>
            <div class="bg-palette-grid" id="st-bg-presets">
              ${NEUTRAL_BG_PRESETS.map((pr) => {
                const isLightSw = pr.hex.toLowerCase().startsWith('#f');
                const hexEsc = escapeHtml(pr.hex);
                const nameEsc = escapeHtml(pr.name);
                return `<button type="button" class="bg-swatch ${isLightSw ? 'is-light' : ''} ${(s.customBgColor || '').toLowerCase() === pr.hex.toLowerCase() ? 'active' : ''}" data-bg="${hexEsc}" style="background:${hexEsc}" title="${hexEsc}">${nameEsc}</button>`;
              }).join('')}
            </div>
            <div class="bg-picker-row" style="margin-bottom:16px">
              <input type="color" id="st-bg-picker" value="${escapeHtml(/^#[0-9a-f]{6}$/i.test(s.customBgColor || '') ? s.customBgColor : '#0a0b0f')}" />
              <span class="mono" id="st-bg-hex" style="font-size:12px;color:var(--text-muted)">${s.customBgColor ? escapeHtml(s.customBgColor) : 'По умолчанию'}</span>
              <button type="button" class="btn sm" id="st-bg-reset" style="margin-left:auto">Сбросить</button>
            </div>

            <div class="companion-settings-block">
              <div style="font-size:13px;font-weight:600;margin-bottom:6px">Персонаж-компаньон</div>
              <div style="font-size:12px;color:var(--text-muted);margin-bottom:8px">В iOS Glass — компактный виджет в левом нижнем углу рядом с Dock; в классическом — босс сверху и чиби снизу боковой панели.</div>
              <div class="switch-row">
                <span>Показывать 3D-босса</span>
                <input type="checkbox" id="st-boss-on" ${s.showBossMascot ? 'checked' : ''} />
              </div>
              <div class="switch-row">
                <span>Показывать танцующую чиби-гифку</span>
                <input type="checkbox" id="st-dance-on" ${s.showDancingMascot ? 'checked' : ''} />
              </div>
              <div class="field" style="margin-top:8px">
                <label>Выбор персонажа</label>
                <select class="select" id="st-boss-mascot">
                  <option value="tagilla" ${s.bossMascotId === 'tagilla' ? 'selected' : ''}>Тагилла</option>
                  <option value="killa" ${s.bossMascotId === 'killa' ? 'selected' : ''}>Килла</option>
                  <option value="shturman" ${s.bossMascotId === 'shturman' ? 'selected' : ''}>Штурман</option>
                  <option value="reshala" ${s.bossMascotId === 'reshala' ? 'selected' : ''}>Решала</option>
                  <option value="glukhar" ${s.bossMascotId === 'glukhar' ? 'selected' : ''}>Глухарь</option>
                  <option value="sanitar" ${s.bossMascotId === 'sanitar' ? 'selected' : ''}>Санитар</option>
                  <option value="kaban" ${s.bossMascotId === 'kaban' ? 'selected' : ''}>Кабан</option>
                  <option value="zryachiy" ${s.bossMascotId === 'zryachiy' ? 'selected' : ''}>Зрячий</option>
                  <option value="kollontay" ${s.bossMascotId === 'kollontay' ? 'selected' : ''}>Коллонтай</option>
                  <option value="partisan" ${s.bossMascotId === 'partisan' ? 'selected' : ''}>Партизан</option>
                  <option value="knight" ${s.bossMascotId === 'knight' ? 'selected' : ''}>Найт</option>
                  <option value="anime" ${s.bossMascotId === 'anime' ? 'selected' : ''}>Чиби-гифка</option>
                  <option value="off" ${s.bossMascotId === 'off' ? 'selected' : ''}>Выключен</option>
                </select>
              </div>
              <div style="display:flex;gap:8px;flex-wrap:wrap">
                <button type="button" class="btn sm" id="st-pick-gif">Загрузить свой GIF</button>
                <button type="button" class="btn sm" id="st-reset-gif">Вернуть стандартный</button>
              </div>
            </div>
          </div>
        </section>

        <!-- 4. Клавиши и мини-карта -->
        <section class="ios-group">
          <div class="ios-group-title">Клавиши и мини-карта</div>
          <div class="ios-group-card">
            ${buildElevationWarningBannerHtml()}
            <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;margin-bottom:8px">
              <span class="tag ${state.elevation?.isAdmin ? 'done' : ''}" id="st-elevation-badge">${state.elevation?.isAdmin ? 'Права: Администратор ✓' : 'Права: Обычные'}</span>
              ${state.elevation?.isAdmin ? '' : `<button type="button" class="btn sm" data-relaunch-admin="1">Запустить от админа</button>`}
            </div>
            <div class="hk-presets-row" id="st-hk-presets">
              <span class="hk-presets-label">Пресет клавиш:</span>
              ${HOTKEY_PRESETS.map((pr) => `<button type="button" class="hk-preset-btn ${activeHkPreset === pr.id ? 'active' : ''}" data-hk-preset="${escapeHtml(pr.id)}">${escapeHtml(pr.label)}</button>`).join('')}
            </div>
            <div class="hotkeys-list">
              ${HOTKEY_DEFS.map((d) => {
                const combo = hk[d.id] || d.fallback;
                const stInfo = getHotkeyStatusInfo(d.id, combo);
                return `<div><kbd data-hk-kbd="${escapeHtml(d.id)}">${escapeHtml(combo)}</kbd><span>${escapeHtml(d.label)}</span><span class="hk-status-badge${stInfo.cls ? ` ${stInfo.cls}` : ''}" data-hk-badge="${escapeHtml(d.id)}" title="${escapeHtml(stInfo.title)}">${escapeHtml(stInfo.text)}</span></div>`;
              }).join('')}
              <div><kbd>PrintScreen</kbd><span>Метка позиции и этажа из игры</span></div>
              <div><kbd>Shift+Клик</kbd><span>Быстрый пинг на карте</span></div>
              <div><kbd>Ctrl+K</kbd><span>Быстрый поиск по всему приложению</span></div>
            </div>
            <div class="hk-hint-note">Если клавиши не срабатывают поверх игры — выберите Ctrl+Shift+F6–F10 или запустите RaidHub от имени администратора.</div>
            <div class="switch-row" style="margin-top:8px">
              <span>Автопоказ мини-карты в рейде</span>
              <input type="checkbox" id="st-auto-overlay-raid" ${s.autoShowOverlayInRaid ? 'checked' : ''} />
            </div>
            <div class="field" style="margin-top:14px">
              <label>Прозрачность мини-карты: <span class="mono" id="st-op-val">${Math.round((s.overlayOpacity || 0.88) * 100)}%</span></label>
              <input type="range" id="st-opacity" min="0.45" max="1" step="0.05" value="${Math.max(0.45, Number(s.overlayOpacity) || 0.88)}" style="accent-color:var(--accent)" />
            </div>
            <div class="switch-row">
              <span>Звуковые пинги и таймер Круга сектантов</span>
              <input type="checkbox" id="st-sound-pings" ${s.soundPingsEnabled !== false ? 'checked' : ''} />
            </div>
            <div style="display:flex;gap:8px;flex-wrap:wrap;margin-top:12px">
              <button type="button" class="btn sm" id="st-export">Экспорт прогресса</button>
              <button type="button" class="btn sm" id="st-import">Импорт JSON</button>
              <input type="file" id="st-import-file" accept=".json" class="hidden" />
            </div>
          </div>
        </section>

        <!-- 5. Обновления и помощь -->
        <section class="ios-group">
          <div class="ios-group-title">Обновления и помощь</div>
          <div class="ios-group-card">
            <div class="switch-row">
              <span>Проверять обновления при запуске</span>
              <input type="checkbox" id="st-auto-upd" ${s.autoCheckUpdates !== false ? 'checked' : ''} />
            </div>
            <div id="st-upd-status" style="font-size:12.5px;color:var(--text-muted);display:flex;flex-direction:column;gap:8px;margin:10px 0 12px">
              ${upd ? (upd.ok
                ? (upd.hasUpdate
                  ? `<div>Доступна новая версия <b style="color:var(--ok)">v${escapeHtml(upd.latestVersion)}</b> (у вас v${escapeHtml(upd.currentVersion)})${upd.assetSize ? ` · ${(upd.assetSize / 1048576).toFixed(1)} МБ` : ''}</div>
                     <div style="display:flex;gap:8px;flex-wrap:wrap">
                       <button type="button" class="btn sm primary" id="st-install-upd">${upd.downloadUrl ? `Обновить до v${escapeHtml(upd.latestVersion)}` : 'Открыть релиз'}</button>
                       ${upd.notes ? `<button type="button" class="btn sm" id="st-upd-notes">Что нового</button>` : ''}
                       ${safeUrl(upd.releaseUrl || upd.url) ? `<a href="#" id="st-upd-open" data-external-url="${escapeHtml(safeUrl(upd.releaseUrl || upd.url))}" class="btn sm" style="text-decoration:none">GitHub →</a>` : ''}
                     </div>`
                  : `<div>${upd.error ? escapeHtml(upd.error) : `У вас актуальная версия <b>v${escapeHtml(upd.currentVersion)}</b>`}</div>`)
                : `<div style="color:var(--danger)">Ошибка проверки: ${escapeHtml(upd.error || 'неизвестно')}</div>`) : `<div>Текущая версия: <b>v${escapeHtml(state.appVersion || '0.7.0')}</b> · Прогресс сохраняется при обновлении.</div>`}
              ${state.updateProgress && !state.updateProgress.done ? `<div class="mono" style="color:var(--ok)">${escapeHtml(state.updateProgress.stage || 'Скачивание...')} (${Math.round(state.updateProgress.pct || 0)}%)</div>` : ''}
            </div>
            <div style="display:flex;gap:8px;flex-wrap:wrap">
              <button type="button" class="btn primary sm" id="st-check-upd">Проверить обновление</button>
              <button type="button" class="btn sm" id="st-open-bug">Сообщить о баге или идее</button>
              <button type="button" class="btn sm ghost" id="st-open-issues">Все тикеты на GitHub →</button>
            </div>
            <details class="ss-details" style="margin-top:12px">
              <summary>Для опытных / Репозиторий обновлений</summary>
              <div class="field" style="margin-top:8px;margin-bottom:0">
                <label>Репозиторий (формат <code>owner/repo</code>)</label>
                <div class="field-row">
                  <input class="input mono" id="st-upd-repo" placeholder="voff41kk/f-ckraid" value="${escapeHtml(s.updateRepo || '')}" />
                </div>
              </div>
            </details>
          </div>
        </section>
      </div>
    </div>
  `;

  const saveField = (msg = 'Сохранено') => {
    saveSettingsNow();
    toast(msg, 'ok', 1300);
  };

  document.getElementById('st-pick-shot')?.addEventListener('click', () => postHost('pickFolder', { target: 'screenshots' }));
  document.getElementById('st-pick-logs')?.addEventListener('click', () => postHost('pickFolder', { target: 'logs' }));
  document.getElementById('st-autodetect')?.addEventListener('click', () => postHost('autoDetectFolders'));
  document.getElementById('st-scan-logs')?.addEventListener('click', () => postHost('scanPastLogs'));
  document.getElementById('st-test-pos')?.addEventListener('click', () => postHost('testPosition'));

  document.getElementById('st-nick')?.addEventListener('blur', (e) => {
    state.settings.nickname = e.target.value.trim() || 'Игрок';
    saveField('Позывной сохранён');
  });
  document.getElementById('st-lvl')?.addEventListener('change', (e) => {
    state.settings.playerLevel = Math.max(1, Math.min(79, Number(e.target.value) || 1));
    saveField('Уровень ЧВК сохранён');
  });
  document.getElementById('st-faction')?.addEventListener('change', (e) => {
    state.settings.pmcFaction = e.target.value || '';
    saveField('Фракция ЧВК сохранена');
  });
  document.getElementById('st-shot-path')?.addEventListener('blur', (e) => {
    const v = e.target.value.trim();
    if (v !== state.settings.screenshotsPath) { state.settings.screenshotsPath = v; saveField('Путь скриншотов сохранён'); }
  });
  document.getElementById('st-logs-path')?.addEventListener('blur', (e) => {
    const v = e.target.value.trim();
    if (v !== state.settings.logsPath) { state.settings.logsPath = v; saveField('Путь логов сохранён'); }
  });
  container.querySelectorAll('.logs-inst-pill[data-logs-path]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const p = btn.dataset.logsPath || '';
      if (p) postHost('selectLogsPath', { path: p });
    });
  });

  const bindToggle = (id, key) => {
    document.getElementById(id)?.addEventListener('change', (e) => {
      state.settings[key] = e.target.checked;
      saveField();
    });
  };
  bindToggle('st-autodel', 'autoDeleteScreenshots');
  bindToggle('st-automap', 'autoSwitchMap');
  bindToggle('st-autofloor', 'autoSwitchFloor');
  bindToggle('st-automode', 'autoSwitchMode');
  bindToggle('st-autosync', 'autoSyncQuestsFromLogs');
  document.getElementById('st-screen-sync')?.addEventListener('change', (e) => {
    const on = !!e.target.checked;
    state.settings.autoScreenSyncEnabled = on;
    saveField(on ? 'Авто-квесты включены' : 'Авто-квесты выключены');
    if (on && (!state.screenSync?.status || state.screenSync.status === 'disabled')) {
      state.screenSync.enabled = true;
      state.screenSync.status = 'waiting_eft';
    } else if (!on) {
      state.screenSync.enabled = false;
      state.screenSync.status = 'disabled';
    }
    updateScreenSyncPillInPlace();
    updateScreenSyncSettingsInPlace();
  });
  bindToggle('st-ss-level', 'screenSyncLevel');
  bindToggle('st-ss-quests', 'screenSyncQuests');
  bindToggle('st-ss-toasts', 'screenSyncShowToasts');
  bindToggle('st-ocr-en', 'enableOcrHotkey');
  bindToggle('st-auto-overlay-raid', 'autoShowOverlayInRaid');
  bindToggle('st-sound-pings', 'soundPingsEnabled');
  bindToggle('st-autosync-start', 'autoSyncDataOnStart');
  bindToggle('st-auto-upd', 'autoCheckUpdates');

  container.querySelectorAll('#st-layout-switch [data-layout-opt]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const next = btn.dataset.layoutOpt === 'classic' ? 'classic' : 'ios';
      state.settings.uiLayout = next;
      container.querySelectorAll('#st-layout-switch [data-layout-opt]').forEach((b) => b.classList.toggle('active', b === btn));
      window.dispatchEvent(new CustomEvent('raidcmd:layout', { detail: next }));
      saveField(next === 'classic' ? 'Включён классический интерфейс' : 'Включён интерфейс iOS Glass');
    });
  });

  bindElevationWarningBanner(container);
  document.getElementById('st-winter-fx')?.addEventListener('change', (e) => {
    const on = !!e.target.checked;
    state.settings.winterEffectsEnabled = on;
    window.__applyWinterDecor?.(on);
    saveField(on ? 'Новогодний декор включён ❄' : 'Новогодний декор выключен');
  });
  container.querySelectorAll('.hk-preset-btn[data-hk-preset]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const pr = HOTKEY_PRESETS.find((x) => x.id === btn.dataset.hkPreset);
      if (!pr) return;
      state.settings.hotkeys = { ...pr.hotkeys };
      updateHotkeyStatusesInPlace();
      saveField(`Пресет клавиш: ${pr.label}`);
    });
  });

  document.getElementById('st-ss-details')?.addEventListener('toggle', (e) => {
    ssDetailsOpen = !!e.currentTarget.open;
  });
  const ssTriggerBtn = document.getElementById('st-ss-trigger');
  applyScreenSyncTriggerBtnState(ssTriggerBtn);
  ssTriggerBtn?.addEventListener('click', () => {
    if (ssCountdownSec !== 0) return;
    startScreenSyncCountdown();
  });
  document.getElementById('st-ss-paste')?.addEventListener('click', () => {
    document.getElementById('st-ss-file')?.click();
  });
  document.getElementById('st-ss-file')?.addEventListener('change', (e) => {
    const file = e.target.files?.[0];
    if (file) submitScreenSyncImageFile(file);
    e.target.value = '';
  });
  document.getElementById('st-ss-copy-diag')?.addEventListener('click', () => {
    copyText(buildScreenSyncDiagnosticsText(), 'Диагностика OCR скопирована!');
  });
  document.getElementById('st-ss-undo')?.addEventListener('click', () => {
    if (!state.screenSync?.canUndo) return;
    postHost('screenSyncUndo', { batchId: state.screenSync.undoBatchId || '' });
  });

  document.getElementById('st-opacity')?.addEventListener('input', (e) => {
    const val = Number(e.target.value);
    state.settings.overlayOpacity = val;
    document.getElementById('st-op-val').textContent = Math.round(val * 100) + '%';
    saveSettingsNow();
  });

  document.getElementById('st-ocr-test-btn')?.addEventListener('click', () => {
    const text = document.getElementById('st-ocr-test-txt').value.trim();
    postHost('testOcr', { text: text || 'LEDX' });
  });
  document.getElementById('st-boss-on')?.addEventListener('change', (e) => {
    state.settings.showBossMascot = e.target.checked;
    saveField();
    window.dispatchEvent(new CustomEvent('raidcmd:mascots'));
  });
  document.getElementById('st-boss-mascot')?.addEventListener('change', (e) => {
    state.settings.bossMascotId = e.target.value;
    if (e.target.value === 'off') state.settings.showBossMascot = false;
    saveField();
    window.dispatchEvent(new CustomEvent('raidcmd:mascots'));
  });
  document.getElementById('st-dance-on')?.addEventListener('change', (e) => {
    state.settings.showDancingMascot = e.target.checked;
    saveField();
    window.dispatchEvent(new CustomEvent('raidcmd:mascots'));
  });
  document.getElementById('st-pick-gif')?.addEventListener('click', () => postHost('pickMascotFile'));
  document.getElementById('st-reset-gif')?.addEventListener('click', () => postHost('resetMascotFile'));

  document.getElementById('st-upd-open')?.addEventListener('click', (e) => {
    e.preventDefault();
    const u = safeUrl(e.currentTarget.dataset.externalUrl);
    if (u) postHost('openExternal', { url: u });
  });
  document.getElementById('st-install-upd')?.addEventListener('click', () => {
    window.dispatchEvent(new CustomEvent('raidcmd:installUpdate'));
  });
  document.getElementById('st-upd-notes')?.addEventListener('click', () => {
    window.dispatchEvent(new CustomEvent('raidcmd:openUpdate'));
  });
  document.getElementById('st-open-bug')?.addEventListener('click', () => {
    window.dispatchEvent(new CustomEvent('raidcmd:openBugReport'));
  });
  document.getElementById('st-open-issues')?.addEventListener('click', () => {
    const repo = (state.settings.updateRepo || 'voff41kk/f-ckraid').trim();
    const u = safeUrl(`https://github.com/${repo}/issues`);
    if (u) postHost('openExternal', { url: u });
  });
  document.getElementById('st-upd-repo')?.addEventListener('blur', (e) => {
    state.settings.updateRepo = e.target.value.trim();
    saveSettingsNow();
  });
  document.getElementById('st-check-upd')?.addEventListener('click', () => {
    const repoEl = document.getElementById('st-upd-repo');
    const repo = repoEl ? repoEl.value.trim() : (state.settings.updateRepo || '');
    state.settings.updateRepo = repo;
    saveSettingsNow();
    const st = document.getElementById('st-upd-status');
    if (st) st.textContent = 'Проверка обновления...';
    postHost('checkUpdate', { repo });
  });

  container.querySelectorAll('.theme-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.settings.theme = btn.dataset.th;
      document.documentElement.setAttribute('data-theme', state.settings.theme);
      applyCustomBgPalette(state.settings.customBgColor);
      saveField('Тема обновлена');
      container.querySelectorAll('.theme-btn').forEach((b) => b.classList.toggle('active', b === btn));
    });
  });

  const setBgHex = (hex) => {
    state.settings.customBgColor = hex;
    applyCustomBgPalette(hex);
    const hexLbl = document.getElementById('st-bg-hex');
    if (hexLbl) hexLbl.textContent = hex || 'По умолчанию';
    const pk = document.getElementById('st-bg-picker');
    if (pk && /^#[0-9a-f]{6}$/i.test(hex)) pk.value = hex;
    container.querySelectorAll('.bg-swatch').forEach((sw) => sw.classList.toggle('active', sw.dataset.bg.toLowerCase() === (hex || '').toLowerCase()));
    saveSettingsNow();
  };
  container.querySelectorAll('.bg-swatch').forEach((sw) => {
    sw.addEventListener('click', () => setBgHex(sw.dataset.bg));
  });
  document.getElementById('st-bg-picker')?.addEventListener('input', (e) => setBgHex(e.target.value));
  document.getElementById('st-bg-reset')?.addEventListener('click', () => setBgHex(''));

  document.getElementById('st-export')?.addEventListener('click', () => {
    const blob = new Blob([JSON.stringify(state.progress, null, 2)], { type: 'application/json' });
    const a = document.createElement('a');
    const url = URL.createObjectURL(blob);
    a.href = url;
    a.download = `fuck-raid-progress-${state.settings.gameMode}.json`;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    toast('Файл прогресса сохранён', 'ok', 2000);
  });
  document.getElementById('st-import')?.addEventListener('click', () => document.getElementById('st-import-file').click());
  document.getElementById('st-import-file')?.addEventListener('change', (e) => {
    const f = e.target.files?.[0];
    if (!f) return;
    const reader = new FileReader();
    reader.onload = () => {
      try {
        const parsed = JSON.parse(String(reader.result));
        state.progress = normalizeProgress(parsed);
        scheduleSaveProgress();
        window.dispatchEvent(new CustomEvent('raidcmd:badges'));
        toast('Прогресс импортирован и проверен!', 'ok');
      } catch {
        toast('Ошибка чтения JSON файла', 'err');
      }
    };
    reader.readAsText(f);
  });
}

function themeBtn(id, name, color) {
  const idEsc = escapeHtml(id);
  const nameEsc = escapeHtml(name);
  const colorEsc = escapeHtml(color);
  return `<button type="button" class="theme-btn ${state.settings.theme === id ? 'active' : ''}" data-th="${idEsc}">
    <span class="theme-dot" style="background:${colorEsc}"></span><span>${nameEsc}</span>
  </button>`;
}

function formatLogsDate(raw, withYear = false) {
  if (!raw) return '';
  const d = new Date(raw);
  if (Number.isNaN(d.getTime())) return String(raw);
  const dd = String(d.getDate()).padStart(2, '0');
  const mm = String(d.getMonth() + 1).padStart(2, '0');
  return withYear ? `${dd}.${mm}.${d.getFullYear()}` : `${dd}.${mm}`;
}

function formatLogsVersion(ver) {
  if (!ver) return '';
  const s = String(ver).trim();
  if (!s) return '';
  return /^v/i.test(s) ? s : `v${s}`;
}

function buildLogsActiveMetaHtml(w) {
  const parts = [];
  const ver = formatLogsVersion(w?.activeLogsVersion);
  const dt = formatLogsDate(w?.activeLogsLastWrite, true);
  if (ver) parts.push(`Версия EFT: <b>${escapeHtml(ver)}</b>`);
  if (dt) parts.push(`Последняя сессия: <b>${escapeHtml(dt)}</b>`);
  if (!parts.length) return '';
  return `<div class="logs-active-meta mono">${parts.join(' · ')}</div>`;
}

function buildLogsInstallationsHtml(w, currentLogsPath) {
  const list = w?.logsInstallations;
  if (!Array.isArray(list) || list.length <= 1) return '';
  const curNorm = String(currentLogsPath || '').trim().toLowerCase();
  const pills = list.map((inst) => {
    const p = String(inst?.path || '').trim();
    if (!p) return '';
    const label = inst?.label || inst?.source || (/steam/i.test(p) ? 'Steam' : 'BSG');
    const ver = formatLogsVersion(inst?.version);
    const dt = formatLogsDate(inst?.lastWrite || inst?.lastWriteUtc || inst?.lastSession || '', false);
    const isActive = inst?.isActive === true || (curNorm && p.toLowerCase() === curNorm);
    const text = [label, ver, dt].filter(Boolean).join(' · ');
    return `<button type="button" class="logs-inst-pill mono ${isActive ? 'active' : ''}" data-logs-path="${escapeHtml(p)}" title="${escapeHtml(p)}">${escapeHtml(text)}</button>`;
  }).filter(Boolean).join('');
  if (!pills) return '';
  return `<div class="logs-installs-row"><span class="logs-installs-label">Установки EFT:</span>${pills}</div>`;
}

function modeLabel(m) {
  if (m === 'pve') return 'PvE';
  if (m === 'pvp-season') return 'Сезон';
  return 'PvP';
}

// ---------------- SCREEN SYNC (OCR) HELPERS ----------------
let ssCountdownTimer = null;
let ssCountdownSafetyTimer = null;
let ssCountdownSec = 0;
let ssDetailsOpen = false;
const ssPreviewSelected = new Set();
let ssPreviewSig = '';
let ssPreviewApplyLevel = true;

export function submitScreenSyncImageFile(file) {
  if (!file) return false;
  if (!String(file.type || '').startsWith('image/')) {
    toast('Выберите изображение (PNG/JPG/WEBP)', 'warn', 2800);
    return false;
  }
  if (file.size > 12 * 1024 * 1024) {
    toast('Скриншот слишком большой (максимум 12 МБ)', 'warn', 3500);
    return false;
  }
  const reader = new FileReader();
  reader.onload = () => {
    const dataUrl = typeof reader.result === 'string' ? reader.result : '';
    if (!dataUrl.startsWith('data:image/')) {
      toast('Не удалось прочитать изображение', 'err', 3000);
      return;
    }
    postHost('screenSyncPasteImage', { dataUrl });
    toast('Распознаю вставленный скриншот...', 'info', 3200);
  };
  reader.onerror = () => toast('Ошибка чтения изображения', 'err', 3000);
  reader.readAsDataURL(file);
  return true;
}

function enableScreenSyncOneClick(container) {
  state.settings.autoScreenSyncEnabled = true;
  if (!state.screenSync || typeof state.screenSync !== 'object') state.screenSync = {};
  state.screenSync.enabled = true;
  if (!state.screenSync.status || state.screenSync.status === 'disabled') {
    state.screenSync.status = 'waiting_eft';
  }
  saveSettingsNow();
  updateScreenSyncPillInPlace();
  if (state.view === 'settings') updateScreenSyncSettingsInPlace();
  toast('Авто-квесты включены — откройте «Задачи» или «Персонаж» в игре.', 'ok', 3600);
  if (container) {
    const obBtn = container.querySelector('#ov-enable-autosync');
    if (obBtn) obBtn.textContent = 'Открыть настройки авто-квестов';
  }
}

function applyScreenSyncTriggerBtnState(btn) {
  if (!btn) return;
  const hkKey = state.settings.hotkeys?.screenSync || 'F6';
  if (ssCountdownSec > 0) {
    btn.disabled = true;
    btn.textContent = `Сканирование через ${ssCountdownSec}...`;
  } else if (ssCountdownSec === -1) {
    btn.disabled = true;
    btn.textContent = 'Сканирую...';
  } else {
    btn.disabled = false;
    btn.textContent = `Сканировать (3 сек / ${hkKey})`;
  }
}

export function clearScreenSyncCountdown() {
  if (ssCountdownTimer) {
    clearInterval(ssCountdownTimer);
    ssCountdownTimer = null;
  }
  if (ssCountdownSafetyTimer) {
    clearTimeout(ssCountdownSafetyTimer);
    ssCountdownSafetyTimer = null;
  }
  ssCountdownSec = 0;
  applyScreenSyncTriggerBtnState(document.getElementById('st-ss-trigger'));
}

function startScreenSyncCountdown() {
  clearScreenSyncCountdown();
  ssCountdownSec = 3;
  applyScreenSyncTriggerBtnState(document.getElementById('st-ss-trigger'));
  postHost('screenSyncTrigger', { delayMs: 3000 });
  ssCountdownTimer = setInterval(() => {
    if (ssCountdownSec > 1) {
      ssCountdownSec -= 1;
      applyScreenSyncTriggerBtnState(document.getElementById('st-ss-trigger'));
    } else {
      clearInterval(ssCountdownTimer);
      ssCountdownTimer = null;
      ssCountdownSec = -1;
      applyScreenSyncTriggerBtnState(document.getElementById('st-ss-trigger'));
    }
  }, 1000);
  ssCountdownSafetyTimer = setTimeout(() => {
    clearScreenSyncCountdown();
  }, 12000);
}

function formatShortTimeHm(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  return d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
}

export function getScreenSyncPillMeta(ss = state.screenSync) {
  const raw = ss && typeof ss === 'object' ? ss : {};
  const enabled = raw.enabled === true || state.settings.autoScreenSyncEnabled === true;
  const st = String(raw.status || (enabled ? 'waiting_eft' : 'disabled'));
  const fg = raw.eftForeground === true;
  const hasModeSuccess = !!raw.lastSuccessUtc && raw.lastSuccessMode === state.settings.gameMode;
  const buildSuccessSummary = () => {
    if (raw.lastSuccessSummary) return String(raw.lastSuccessSummary).trim();
    const parts = [];
    const cnt = Number(raw.lastSuccessTasksCount || 0);
    const lvl = Number(raw.lastSuccessLevel || 0);
    if (cnt > 0) parts.push(`${cnt} кв.`);
    if (lvl > 0) parts.push(`Ур. ${lvl}`);
    return parts.join(' · ');
  };

  switch (st) {
    case 'idle':
    case 'watching':
      return {
        dotCls: 'ok',
        pillText: fg ? '● Слежу за меню EFT' : 'Авто · активно',
        fullText: fg ? 'Слежу за меню EFT' : 'Авто-квесты активны — откройте «Задачи» в игре',
        st,
      };
    case 'waiting_eft':
      if (hasModeSuccess) {
        const hhmm = formatShortTimeHm(raw.lastSuccessUtc);
        const sum = buildSuccessSummary();
        const label = ['✓ Авто', hhmm, sum].filter(Boolean).join(' · ');
        return {
          dotCls: 'ok',
          pillText: label,
          fullText: `Последний успешный скан${hhmm ? ` в ${hhmm}` : ''}${sum ? ` (${sum})` : ''}`,
          st,
        };
      }
      return {
        dotCls: 'idle',
        pillText: 'Авто · откройте игру',
        fullText: 'Авто-квесты включены — откройте «Задачи» или «Персонаж» в игре',
        st,
      };
    case 'paused_raid':
      return { dotCls: 'idle', pillText: 'Авто · пауза (рейд)', fullText: 'Пауза — вы в рейде', st };
    case 'scanning':
      return {
        dotCls: 'pulse',
        pillText: fg ? '● Читаю меню EFT' : 'Авто · скан…',
        fullText: 'Читаю меню EFT…',
        st,
      };
    case 'black_frame':
      return { dotCls: 'warn', pillText: 'Авто · нужен Borderless', fullText: 'Чёрный кадр — нужен режим «Без рамок»', st };
    case 'no_ocr':
      return { dotCls: 'off', pillText: 'Авто · нет OCR', fullText: 'Языковой пакет Windows OCR не найден', st };
    case 'error':
      return { dotCls: 'off', pillText: 'Авто · ошибка', fullText: raw.reason ? `Ошибка: ${raw.reason}` : 'Ошибка авто-квестов', st };
    case 'disabled':
    default:
      return { dotCls: 'idle', pillText: 'Авто · выкл', fullText: 'Выключено — нажмите, чтобы включить в 1 клик', st: 'disabled' };
  }
}

function buildScreenSyncPillHtml() {
  const ss = state.screenSync || {};
  const meta = getScreenSyncPillMeta(ss);
  const titleParts = [meta.fullText];
  if (ss.reason && meta.st !== 'error' && meta.st !== 'disabled') titleParts.push(String(ss.reason));
  if (meta.st !== 'disabled') titleParts.push('Открыть настройки');
  const title = titleParts.join(' · ');
  const undoTitle = ss.undoSummary ? `Отменить: ${ss.undoSummary}` : 'Отменить последний синк';
  return `
    <span class="sync-status-wrap" id="ss-status-wrap">
      <button type="button" class="sync-status-pill" id="ss-status-pill" data-ss-st="${escapeHtml(meta.st)}" title="${escapeHtml(title)}">
        <span class="dot ${meta.dotCls}"></span>
        <span class="sync-status-text">${escapeHtml(meta.pillText)}</span>
      </button>
      ${ss.canUndo ? `<button type="button" class="sync-status-undo" id="ss-status-undo" data-batch-id="${escapeHtml(ss.undoBatchId || '')}" title="${escapeHtml(undoTitle)}" aria-label="Отменить последний синк">↺</button>` : ''}
    </span>
  `;
}

function bindScreenSyncPill(container, navTo) {
  const wrap = container.querySelector('#ss-status-wrap');
  if (!wrap) return;
  wrap.addEventListener('click', (e) => {
    const undoBtn = e.target.closest('#ss-status-undo');
    if (undoBtn) {
      const batchId = undoBtn.dataset.batchId || state.screenSync?.undoBatchId || '';
      postHost('screenSyncUndo', { batchId });
      return;
    }
    const pill = e.target.closest('#ss-status-pill');
    if (!pill) return;
    if (pill.dataset.ssSt === 'disabled') {
      enableScreenSyncOneClick(container);
    } else {
      navTo('settings');
    }
  });
}

export function updateScreenSyncPillInPlace() {
  const wrap = document.getElementById('ss-status-wrap');
  if (!wrap) return;
  const ss = state.screenSync || {};
  const meta = getScreenSyncPillMeta(ss);
  const titleParts = [meta.fullText];
  if (ss.reason && meta.st !== 'error' && meta.st !== 'disabled') titleParts.push(String(ss.reason));
  if (meta.st !== 'disabled') titleParts.push('Открыть настройки');

  const pill = wrap.querySelector('#ss-status-pill');
  if (pill) {
    pill.dataset.ssSt = meta.st;
    pill.title = titleParts.join(' · ');
    const dot = pill.querySelector('.dot');
    if (dot) dot.className = `dot ${meta.dotCls}`;
    const txt = pill.querySelector('.sync-status-text');
    if (txt) txt.textContent = meta.pillText;
  }

  let undoBtn = wrap.querySelector('#ss-status-undo');
  if (ss.canUndo) {
    const undoTitle = ss.undoSummary ? `Отменить: ${ss.undoSummary}` : 'Отменить последний синк';
    if (!undoBtn) {
      undoBtn = document.createElement('button');
      undoBtn.type = 'button';
      undoBtn.className = 'sync-status-undo';
      undoBtn.id = 'ss-status-undo';
      undoBtn.setAttribute('aria-label', 'Отменить последний синк');
      undoBtn.textContent = '↺';
      wrap.appendChild(undoBtn);
    }
    undoBtn.dataset.batchId = ss.undoBatchId || '';
    undoBtn.title = undoTitle;
  } else if (undoBtn) {
    undoBtn.remove();
  }
}

function syncPreviewSelection() {
  const pv = state.screenSyncPreview;
  if (!pv || typeof pv !== 'object') {
    ssPreviewSelected.clear();
    ssPreviewSig = '';
    return;
  }
  const sugg = Array.isArray(pv.suggestions) ? pv.suggestions : [];
  const sig = `${pv.screen || ''}|${pv.detectedLevel || ''}|${sugg.map((s) => s.taskId || s.name).join(',')}`;
  if (sig !== ssPreviewSig) {
    ssPreviewSig = sig;
    ssPreviewSelected.clear();
    for (const s of sugg) {
      if (s?.taskId) ssPreviewSelected.add(s.taskId);
    }
    ssPreviewApplyLevel = true;
  }
}

function buildScreenSyncPreviewHtml() {
  const pv = state.screenSyncPreview;
  if (!pv || typeof pv !== 'object') return '';
  // Quests now flow straight into "Мои квесты" automatically; keep the compact strip only for large level-jump confirmation.
  const sugg = [];
  const curLvl = Number(state.settings.playerLevel || 1);
  const detLvl = Number(pv.detectedLevel || 0);
  const hasLvlChange = detLvl >= 1 && detLvl <= 79 && detLvl !== curLvl;
  if (!hasLvlChange) return '';

  syncPreviewSelection();

  const statusLabel = (st) => {
    if (st === 'active') return 'активен';
    if (st === 'complete') return 'выполнен';
    if (st === 'failed') return 'провален';
    return 'новый';
  };

  const isTraderScreen = pv.screen === 'tasks_trader' || /trader/i.test(String(pv.screen || ''));

  return `
    <div class="ss-preview-bar" id="ss-preview-bar">
      <div class="ss-preview-head">
        <div>
          <span class="ss-preview-title">Найдены квесты с экрана${pv.screen ? ` (${escapeHtml(pv.screen)})` : ''}</span>
          ${pv.message ? `<span class="ss-preview-msg"> · ${escapeHtml(pv.message)}</span>` : ''}
        </div>
        <button type="button" class="btn sm ghost" id="ss-pv-hide">Скрыть</button>
      </div>
      ${isTraderScreen ? `<div class="ss-preview-note">У торговца статус виден не всегда — проверьте галочки, чтобы не добавить лишние.</div>` : ''}
      ${hasLvlChange ? `
        <label class="ss-preview-lvl">
          <input type="checkbox" id="ss-pv-lvl-cb" ${ssPreviewApplyLevel ? 'checked' : ''} style="accent-color:var(--brass)" />
          <span>Обновить уровень ЧВК: <b>${curLvl}</b> → <b>${detLvl}</b></span>
        </label>
      ` : ''}
      ${sugg.length > 0 ? `
        <div class="ss-preview-list">
          ${sugg.map((item) => {
            const trName = state.tradersById[item.traderId]?.name || item.traderId || '';
            const checked = ssPreviewSelected.has(item.taskId);
            const st = item.currentStatus || getTaskStatus(item.taskId);
            return `
              <label class="ss-preview-item ${checked ? 'checked' : ''}">
                <input type="checkbox" data-ss-pv-tid="${escapeHtml(item.taskId)}" ${checked ? 'checked' : ''} style="accent-color:var(--accent)" />
                <span class="ss-pv-name">${escapeHtml(item.name || item.taskName || item.taskId)}</span>
                <span class="ss-pv-meta mono">${escapeHtml(trName)}${item.minLvl ? ` · Ур.${item.minLvl}` : ''} · ${escapeHtml(statusLabel(st))}</span>
              </label>
            `;
          }).join('')}
        </div>
      ` : ''}
      <div class="ss-preview-actions">
        ${sugg.length > 0 ? `
          <button type="button" class="btn sm primary" id="ss-pv-add-all-active">Добавить все (${sugg.length})</button>
          <button type="button" class="btn sm" id="ss-pv-add-active">Добавить выбранные</button>
          <button type="button" class="btn sm success" id="ss-pv-add-complete">Выполненные</button>
          <button type="button" class="btn sm ghost" id="ss-pv-sel-all">Выбрать все</button>
          <button type="button" class="btn sm ghost" id="ss-pv-sel-none">Снять</button>
        ` : (hasLvlChange ? `<button type="button" class="btn sm primary" id="ss-pv-apply-lvl">Применить уровень ${detLvl}</button>` : '')}
      </div>
    </div>
  `;
}

function bindScreenSyncPreview(container, onAfterApply) {
  const bar = container.querySelector('#ss-preview-bar');
  if (!bar) return;

  const applyFromPreview = (targetStatus, forceAll = false) => {
    const pv = state.screenSyncPreview;
    if (!pv) return;
    const snap = snapshotProgressTasks();
    const prevLvl = Number(state.settings.playerLevel || 1);
    const detLvl = Number(pv.detectedLevel || 0);
    let lvlUpdated = false;
    if (ssPreviewApplyLevel && detLvl >= 1 && detLvl <= 79 && detLvl !== prevLvl) {
      state.settings.playerLevel = detLvl;
      saveSettingsNow();
      lvlUpdated = true;
    }

    const suggIds = Array.isArray(pv.suggestions) ? pv.suggestions.map((s) => s?.taskId).filter(Boolean) : [];
    const ids = targetStatus ? (forceAll ? suggIds : [...ssPreviewSelected].filter(Boolean)) : [];
    for (const id of ids) {
      if (id) setTaskStatus(id, targetStatus);
    }

    if (ids.length > 0 || lvlUpdated) {
      const sumParts = [];
      if (ids.length > 0) sumParts.push(`${ids.length} кв.`);
      if (lvlUpdated) sumParts.push(`Ур. ${detLvl}`);
      state.screenSync = {
        ...(state.screenSync || {}),
        lastSuccessUtc: new Date().toISOString(),
        lastSuccessMode: state.settings.gameMode,
        lastSuccessTasksCount: ids.length,
        lastSuccessLevel: lvlUpdated ? detLvl : 0,
        lastSuccessSummary: sumParts.join(' · '),
      };
      updateScreenSyncPillInPlace();
    }

    state.screenSyncPreview = null;
    ssPreviewSelected.clear();
    ssPreviewSig = '';
    window.dispatchEvent(new CustomEvent('raidcmd:badges'));
    if (typeof onAfterApply === 'function') onAfterApply();

    const parts = [];
    if (ids.length > 0) parts.push(`${targetStatus === 'complete' ? 'Выполнено' : 'Добавлено активных'}: ${ids.length}`);
    if (lvlUpdated) parts.push(`Уровень: ${detLvl}`);
    if (parts.length > 0) {
      toastAction(
        parts.join(' · '),
        'ok',
        7500,
        'Отменить',
        () => {
          restoreProgressTasks(snap);
          if (lvlUpdated) {
            state.settings.playerLevel = prevLvl;
            saveSettingsNow();
          }
          if (typeof onAfterApply === 'function') onAfterApply();
          toast('Изменения отменены', 'info', 2200);
        },
      );
    }
  };

  bar.querySelector('#ss-pv-hide')?.addEventListener('click', () => {
    state.screenSyncPreview = null;
    ssPreviewSelected.clear();
    ssPreviewSig = '';
    bar.remove();
  });
  bar.querySelector('#ss-pv-lvl-cb')?.addEventListener('change', (e) => {
    ssPreviewApplyLevel = !!e.target.checked;
  });
  bar.querySelectorAll('input[data-ss-pv-tid]').forEach((cb) => {
    cb.addEventListener('change', () => {
      const tid = cb.dataset.ssPvTid;
      if (cb.checked) ssPreviewSelected.add(tid);
      else ssPreviewSelected.delete(tid);
      cb.closest('.ss-preview-item')?.classList.toggle('checked', cb.checked);
    });
  });
  bar.querySelector('#ss-pv-sel-all')?.addEventListener('click', () => {
    bar.querySelectorAll('input[data-ss-pv-tid]').forEach((cb) => {
      cb.checked = true;
      ssPreviewSelected.add(cb.dataset.ssPvTid);
      cb.closest('.ss-preview-item')?.classList.add('checked');
    });
  });
  bar.querySelector('#ss-pv-sel-none')?.addEventListener('click', () => {
    ssPreviewSelected.clear();
    bar.querySelectorAll('input[data-ss-pv-tid]').forEach((cb) => {
      cb.checked = false;
      cb.closest('.ss-preview-item')?.classList.remove('checked');
    });
  });
  bar.querySelector('#ss-pv-add-all-active')?.addEventListener('click', () => applyFromPreview('active', true));
  bar.querySelector('#ss-pv-add-active')?.addEventListener('click', () => applyFromPreview('active'));
  bar.querySelector('#ss-pv-add-complete')?.addEventListener('click', () => applyFromPreview('complete'));
  bar.querySelector('#ss-pv-apply-lvl')?.addEventListener('click', () => applyFromPreview(''));
}

export function updateScreenSyncPreviewInPlace(navTo) {
  const mount = document.getElementById('ss-preview-mount');
  if (!mount) return;
  mount.innerHTML = buildScreenSyncPreviewHtml();
  const container = document.getElementById('view-container');
  if (!container) return;
  bindScreenSyncPreview(container, () => {
    if (state.view === 'overview') renderOverview(container, navTo);
    else if (state.view === 'quests') renderQuests(container, navTo);
  });
}

function formatScreenSyncTime(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  return d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

function formatRawOcrLines(lines) {
  if (!Array.isArray(lines) || lines.length === 0) {
    return 'Пока нет строк — откройте «Задачи» в EFT или вставьте скриншот (Ctrl+V).';
  }
  return lines.slice(0, 15).map((l, i) => `${String(i + 1).padStart(2, '0')} | ${String(l ?? '')}`).join('\n');
}

function buildScreenSyncLiveStatusHtml(ss = state.screenSync || {}) {
  const meta = getScreenSyncPillMeta(ss);
  return `
    <div class="screen-sync-status-main">
      <span class="dot ${meta.dotCls}"></span>
      <span class="screen-sync-status-label">${escapeHtml(meta.fullText)}</span>
      ${ss.reason && meta.st !== 'error' && meta.st !== 'disabled' ? `<span class="screen-sync-status-reason">· ${escapeHtml(ss.reason)}</span>` : ''}
    </div>
  `;
}

function buildScreenSyncDiagMetaHtml(ss = state.screenSync || {}) {
  const langs = Array.isArray(ss.ocrLanguages)
    ? ss.ocrLanguages.filter(Boolean).join(', ')
    : (typeof ss.ocrLanguages === 'string' ? ss.ocrLanguages : '');
  const scanTs = formatScreenSyncTime(ss.lastScanUtc);
  const appliedTs = formatScreenSyncTime(ss.lastAppliedUtc);
  const stats = ss.lastStats || {};
  const statsParts = [];
  if (Number(stats.tasksAddedActive) > 0) statsParts.push(`+${Number(stats.tasksAddedActive)} акт.`);
  if (Number(stats.tasksCompleted) > 0) statsParts.push(`+${Number(stats.tasksCompleted)} вып.`);
  if (Number(stats.tasksFailed) > 0) statsParts.push(`+${Number(stats.tasksFailed)} пров.`);
  if (stats.levelChanged) statsParts.push('уровень обновлён');

  const metaBits = [];
  metaBits.push(`Языки OCR: <b>${escapeHtml(langs || (ss.ocrAvailable === false ? 'не найдены' : 'авто'))}</b>`);
  if (ss.lastScreen) metaBits.push(`Экран: <b>${escapeHtml(ss.lastScreen)}</b>`);
  if (scanTs) metaBits.push(`Скан: <b>${escapeHtml(scanTs)}</b>`);
  if (appliedTs) metaBits.push(`Применено: <b>${escapeHtml(appliedTs)}</b>`);
  if (statsParts.length) metaBits.push(`Посл.: <b>${escapeHtml(statsParts.join(', '))}</b>`);
  return metaBits.join(' · ');
}

function buildScreenSyncDiagnosticsText() {
  const ss = state.screenSync || {};
  const meta = getScreenSyncPillMeta(ss);
  const langs = Array.isArray(ss.ocrLanguages) ? ss.ocrLanguages.filter(Boolean).join(', ') : '';
  const lines = [
    `RaidHub v${state.appVersion || '0.11.0'} · OCR диагностика`,
    `Статус: ${meta.fullText} (${meta.st})`,
    `Включено: ${state.settings.autoScreenSyncEnabled ? 'да' : 'нет'} | OCR доступен: ${ss.ocrAvailable === false ? 'нет' : 'да'} | Black frame: ${ss.blackFrameWarning ? 'да' : 'нет'}`,
    `Языки OCR: ${langs || 'не указаны'}`,
    `Последний экран: ${ss.lastScreen || '-'} | Скан: ${ss.lastScanUtc || '-'} | Применено: ${ss.lastAppliedUtc || '-'}`,
    `Причина: ${ss.reason || '-'}`,
    '',
    '--- Последние строки OCR (до 15) ---',
    formatRawOcrLines(ss.lastOcrLines),
  ];
  return lines.join('\n');
}

function buildScreenSyncWarnHtml(ss = state.screenSync || {}) {
  const warns = [];
  if (ss.blackFrameWarning) {
    warns.push('Получен чёрный кадр — переключите Escape from Tarkov в режим «Без рамок» (Borderless).');
  }
  if (ss.ocrAvailable === false) {
    warns.push('Языковой пакет Windows OCR не найден. Установите русский или английский язык распознавания в Параметрах Windows → Время и язык → Язык и регион.');
  }
  if (!warns.length) return '';
  return warns.map((w) => `<div class="screen-sync-warn">${escapeHtml(w)}</div>`).join('');
}

export function updateScreenSyncSettingsInPlace() {
  const ss = state.screenSync || {};
  const liveEl = document.getElementById('st-ss-live-status');
  if (liveEl) liveEl.innerHTML = buildScreenSyncLiveStatusHtml(ss);
  const warnEl = document.getElementById('st-ss-warn-box');
  if (warnEl) warnEl.innerHTML = buildScreenSyncWarnHtml(ss);
  const diagEl = document.getElementById('st-ss-diag-meta');
  if (diagEl) diagEl.innerHTML = buildScreenSyncDiagMetaHtml(ss);
  const rawEl = document.getElementById('st-ss-raw-lines');
  if (rawEl) rawEl.textContent = formatRawOcrLines(ss.lastOcrLines);
  const undoBtn = document.getElementById('st-ss-undo');
  if (undoBtn) {
    undoBtn.classList.toggle('hidden', !ss.canUndo);
    undoBtn.disabled = !ss.canUndo;
    undoBtn.title = ss.undoSummary ? `Отменить: ${ss.undoSummary}` : 'Нет изменений для отката';
  }
  const mainChk = document.getElementById('st-screen-sync');
  if (mainChk && document.activeElement !== mainChk) {
    mainChk.checked = state.settings.autoScreenSyncEnabled === true;
  }
}
