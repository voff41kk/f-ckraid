import './questguide.js';
import {
  state,
  isOverlayMode,
  postHost,
  toast,
  toastAction,
  mergeScreenSyncState,
  normalizeProgress,
  loadSquadLocal,
  loadModeProgressCounts,
  mergeModeProgressCounts,
  recordModeProgressCount,
  saveSettingsNow,
  applyCustomBgPalette,
  syncMapPrefsFromSettings,
  loadModeCache,
  playRadioPing,
  safeUrl,
  escapeHtml,
  formatRub,
  copyText,
  addRaidLogEntry,
  collectMyNeededItemsForSquad,
  rebuildSquadNeedsIndex,
} from './state.js';
import {
  buildNewsTickerHtml,
  bindNewsTickerEvents,
  hasUnreadNews,
  checkNewPatchNotification,
} from './news.js';
import {
  renderMapWorkspace,
  destroyMap,
  updatePlayerMarker,
  centerOnPlayer,
  initOverlayMap,
  updateOverlayPlayer,
  refreshOverlayQuests,
  renderSquadLayer,
  renderOverlaySquadLayer,
  renderQuestsSidebar,
  renderOverlays,
  updateRaidTimerUI,
  getPlayableMaps,
  getBossNameRu,
} from './map.js';
import {
  renderOverview,
  renderNeeded,
  renderQuests,
  renderKappa,
  renderBosses,
  renderItems,
  renderHideout,
  renderSquad,
  renderJournal,
  renderSettings,
  updateScreenSyncPillInPlace,
  updateScreenSyncSettingsInPlace,
  updateScreenSyncPreviewInPlace,
  updateOverviewBaseStatusInPlace,
  updateHotkeyStatusesInPlace,
  submitScreenSyncImageFile,
  clearScreenSyncCountdown,
} from './views.js';
import { renderAmmo, updatePriceHistoryModal } from './ammo.js';
import { renderGunsmith, resetGunsmithCache } from './gunsmith.js';

const MASCOT_CYCLE = [
  { id: 'tagilla', label: 'Тагилла', src: './assets/boss_tagilla.png' },
  { id: 'killa', label: 'Килла', src: './assets/boss_killa.png' },
  { id: 'shturman', label: 'Штурман', src: './assets/boss_shturman.png' },
  { id: 'reshala', label: 'Решала', src: './assets/boss_reshala.png' },
  { id: 'glukhar', label: 'Глухарь', src: './assets/boss_glukhar.png' },
  { id: 'sanitar', label: 'Санитар', src: './assets/boss_sanitar.png' },
  { id: 'kaban', label: 'Кабан', src: './assets/boss_kaban.png' },
  { id: 'zryachiy', label: 'Зрячий', src: './assets/boss_zryachiy.png' },
  { id: 'kollontay', label: 'Коллонтай', src: './assets/boss_kollontay.png' },
  { id: 'partisan', label: 'Партизан', src: './assets/boss_partisan.png' },
  { id: 'knight', label: 'Найт', src: './assets/boss_knight.png' },
  { id: 'anime', label: 'Чиби', src: './assets/mascot_dance.gif' },
  { id: 'off', label: 'Выкл', src: '' },
];

const VIEW_TO_TAB = {
  overview: 'home',
  journal: 'home',
  maps: 'maps',
  bosses: 'maps',
  quests: 'progress',
  needed: 'progress',
  kappa: 'progress',
  hideout: 'progress',
  items: 'arsenal',
  gunsmith: 'arsenal',
  ammo: 'arsenal',
  squad: 'more',
  settings: 'more',
};

const TAB_SUBVIEWS = {
  home: [
    { view: 'overview', label: 'Сегодня' },
    { view: 'journal', label: 'Дневник и страховка' },
  ],
  maps: [
    { view: 'maps', label: 'Карты' },
    { view: 'bosses', label: 'Боссы' },
  ],
  progress: [
    { view: 'quests', label: 'Квесты' },
    { view: 'needed', label: 'Что сохранить' },
    { view: 'kappa', label: 'Каппа' },
    { view: 'hideout', label: 'Убежище' },
  ],
  arsenal: [
    { view: 'items', label: 'Цены' },
    { view: 'gunsmith', label: 'Оружейник' },
    { view: 'ammo', label: 'Патроны' },
  ],
  more: [
    { view: 'squad', label: 'Отряд' },
    { view: 'settings', label: 'Настройки' },
  ],
};

const lastTabView = {
  home: 'overview',
  maps: 'maps',
  progress: 'quests',
  arsenal: 'items',
  more: 'squad',
};

const CLASSIC_TAB_LABELS = {
  home: 'Обзор',
  maps: 'Карты',
  progress: 'Прогресс',
  arsenal: 'Снаряжение',
  more: 'Ещё',
};

let companionChibiState = 'dance'; // dance | boost | paused
let iosCompanionShowChibi = false;
let currentLayout = 'ios';

function prefersReducedMotion() {
  try {
    return !!window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
  } catch {
    return false;
  }
}

function applyLayout(layout) {
  if (isOverlayMode) return;
  const next = layout === 'classic' ? 'classic' : 'ios';
  const changed = next !== currentLayout || document.documentElement.getAttribute('data-layout') !== next;
  currentLayout = next;
  document.documentElement.setAttribute('data-layout', next);
  if (changed) {
    requestAnimationFrame(() => window.dispatchEvent(new Event('resize')));
    setTimeout(() => window.dispatchEvent(new Event('resize')), 120);
  }
}

function buildClassicNavSub() {
  const host = document.getElementById('classic-nav-sub');
  if (!host || host.dataset.built === '1') return;
  host.dataset.built = '1';

  const badgeHtmlFor = (view) => {
    if (view === 'maps') return `<span class="classic-sub-badge" id="classic-maps-badge">14</span>`;
    if (view === 'quests') return `<span class="classic-sub-badge accent is-zero" id="classic-quests-badge">0</span>`;
    if (view === 'squad') return `<span class="classic-sub-badge is-off" id="classic-squad-badge">OFF</span>`;
    return '';
  };

  host.innerHTML = Object.entries(TAB_SUBVIEWS).map(([tab, items]) => `
    <div class="classic-sub-group" data-group="${escapeHtml(tab)}">
      ${items.length > 1 ? `<div class="classic-sub-group-title">${escapeHtml(CLASSIC_TAB_LABELS[tab] || tab)}</div>` : ''}
      ${items.map((it) => `
        <button type="button" class="classic-sub-item ${it.view === state.view ? 'active' : ''}" data-subview="${escapeHtml(it.view)}">
          <span class="classic-sub-label">${escapeHtml(it.label)}</span>
          ${badgeHtmlFor(it.view)}
        </button>
      `).join('')}
    </div>
  `).join('');

  host.querySelectorAll('.classic-sub-item[data-subview]').forEach((btn) => {
    btn.addEventListener('click', () => navTo(btn.dataset.subview));
  });
}

const PEER_TTL_MS = 90 * 1000;
const PING_TTL_MS = 15 * 1000;
let lastNotifiedCultistUtc = '';
let pendingOverlayInit = null;
let mapsMetaLoaded = false;

async function loadMapsMeta() {
  try {
    const r = await fetch('./data/maps-meta.json');
    state.mapsMeta = await r.json();
  } catch (e) {
    console.warn('maps-meta load failed:', e);
  }
  try {
    const r2 = await fetch('./data/wiki-containers.json');
    state.containerImages = await r2.json();
  } catch { state.containerImages = {}; }
  try {
    const r3 = await fetch('./data/stash-guides.json');
    state.stashGuides = await r3.json();
  } catch { state.stashGuides = {}; }
  mapsMetaLoaded = true;
}

// ---------- Custom Dark Modals (replaces native prompt/confirm) ----------
function ensureDialogHost() {
  let host = document.getElementById('rc-dialog-backdrop');
  if (host) return host;
  host = document.createElement('div');
  host.id = 'rc-dialog-backdrop';
  host.className = 'modal-backdrop hidden';
  host.innerHTML = `
    <div class="cmd-dialog rc-modal-card">
      <div class="rc-modal-head" id="rc-modal-title"></div>
      <div class="rc-modal-body" id="rc-modal-msg"></div>
      <input class="input" id="rc-modal-input" type="text" style="width:100%;margin-top:8px" />
      <div class="rc-modal-foot">
        <button class="btn sm" id="rc-modal-cancel">Отмена</button>
        <button class="btn sm primary" id="rc-modal-ok">ОК</button>
      </div>
    </div>
  `;
  document.body.appendChild(host);
  return host;
}

export function showPromptModal(title, message, defaultValue = '') {
  return new Promise((resolve) => {
    const host = ensureDialogHost();
    const titleEl = host.querySelector('#rc-modal-title');
    const msgEl = host.querySelector('#rc-modal-msg');
    const inp = host.querySelector('#rc-modal-input');
    const okBtn = host.querySelector('#rc-modal-ok');
    const cancelBtn = host.querySelector('#rc-modal-cancel');

    titleEl.textContent = title || 'Ввод';
    msgEl.textContent = message || '';
    inp.classList.remove('hidden');
    inp.value = defaultValue || '';
    okBtn.textContent = 'ОК';
    okBtn.classList.remove('danger');
    host.classList.remove('hidden');

    const cleanup = (res) => {
      host.classList.add('hidden');
      okBtn.onclick = null;
      cancelBtn.onclick = null;
      inp.onkeydown = null;
      host.onclick = null;
      resolve(res);
    };

    okBtn.onclick = () => cleanup(inp.value);
    cancelBtn.onclick = () => cleanup(null);
    host.onclick = (e) => { if (e.target === host) cleanup(null); };
    inp.onkeydown = (e) => {
      if (e.key === 'Enter') cleanup(inp.value);
      else if (e.key === 'Escape') cleanup(null);
    };
    setTimeout(() => { inp.focus(); inp.select(); }, 20);
  });
}

export function showConfirmModal(title, message) {
  return new Promise((resolve) => {
    const host = ensureDialogHost();
    const titleEl = host.querySelector('#rc-modal-title');
    const msgEl = host.querySelector('#rc-modal-msg');
    const inp = host.querySelector('#rc-modal-input');
    const okBtn = host.querySelector('#rc-modal-ok');
    const cancelBtn = host.querySelector('#rc-modal-cancel');

    titleEl.textContent = title || 'Подтверждение';
    msgEl.textContent = message || '';
    inp.classList.add('hidden');
    okBtn.textContent = 'Подтвердить';
    okBtn.classList.add('danger');
    host.classList.remove('hidden');

    const cleanup = (res) => {
      host.classList.add('hidden');
      okBtn.onclick = null;
      cancelBtn.onclick = null;
      host.onclick = null;
      resolve(res);
    };

    okBtn.onclick = () => cleanup(true);
    cancelBtn.onclick = () => cleanup(false);
    host.onclick = (e) => { if (e.target === host) cleanup(false); };
    setTimeout(() => okBtn.focus(), 20);
  });
}

function updateBadges() {
  const qBadge = document.getElementById('nav-quests-badge');
  const qCnt = state.progress.activeTasks.length;
  if (qBadge) {
    qBadge.textContent = String(qCnt);
    qBadge.classList.toggle('is-zero', qCnt === 0);
  }
  const cqBadge = document.getElementById('classic-quests-badge');
  if (cqBadge) {
    cqBadge.textContent = String(qCnt);
    cqBadge.classList.toggle('is-zero', qCnt === 0);
  }
  const kBadge = document.getElementById('nav-kappa-badge');
  if (kBadge) {
    const ids = state.meta?.collectorItems || [];
    const found = ids.filter((id) => state.progress.kappaFound[id]).length;
    kBadge.textContent = `${found}/${ids.length || 44}`;
  }
  const mCnt = String(getPlayableMaps().length || 13);
  const mBadge = document.getElementById('nav-maps-badge');
  if (mBadge) mBadge.textContent = mCnt;
  const cmBadge = document.getElementById('classic-maps-badge');
  if (cmBadge) cmBadge.textContent = mCnt;
  const sOn = !!state.squadLive?.connected;
  const sPeers = Object.keys(state.squadPeers || {}).length;
  const sText = sOn ? (sPeers > 0 ? `ON ${sPeers}` : 'ON') : (state.squadConnecting ? '...' : 'OFF');
  const sBadge = document.getElementById('nav-squad-badge');
  if (sBadge) {
    sBadge.textContent = sText;
    sBadge.classList.toggle('accent', sOn);
    sBadge.classList.toggle('is-off', !sOn && !state.squadConnecting);
  }
  const csBadge = document.getElementById('classic-squad-badge');
  if (csBadge) {
    csBadge.textContent = sText;
    csBadge.classList.toggle('accent', sOn);
    csBadge.classList.toggle('is-off', !sOn && !state.squadConnecting);
  }
  const verEl = document.getElementById('classic-brand-ver');
  if (verEl) verEl.textContent = `v${state.appVersion || '0.7.0'}`;
  updateStatusHealthDot();
}

function updateStatusHealthDot() {
  const healthDot = document.getElementById('status-health-dot');
  if (!healthDot) return;
  const shotOk = !!state.watchers.screenshotsWatching;
  const logOk = !!state.watchers.logsWatching;
  const ssWarn = state.screenSync?.status === 'black_frame' || state.screenSync?.status === 'error';
  healthDot.classList.remove('ok', 'warn', 'off', 'pulse');
  if (shotOk && logOk && !ssWarn) healthDot.classList.add('ok');
  else if (shotOk || logOk) healthDot.classList.add('warn');
  else healthDot.classList.add('off');
}

function closeStatusPopover() {
  document.getElementById('status-popover')?.classList.add('hidden');
  document.getElementById('btn-status-menu')?.setAttribute('aria-expanded', 'false');
}

function applyMascotsUI() {
  const bossEnabled = state.settings.showBossMascot === true && state.settings.bossMascotId && state.settings.bossMascotId !== 'off';
  const danceEnabled = state.settings.showDancingMascot === true;
  const chosen = MASCOT_CYCLE.find((x) => x.id === state.settings.bossMascotId) || MASCOT_CYCLE[0];
  const customSrc = safeUrl(state.settings.customMascotPath || '');
  const reduced = prefersReducedMotion();
  const effectiveChibiState = reduced && companionChibiState === 'boost' ? 'dance' : companionChibiState;
  const chibiSrc = customSrc || (effectiveChibiState === 'paused' || reduced ? './assets/mascot_dance.png' : './assets/mascot_dance.gif');
  const bossIsAnime = chosen.id === 'anime';
  const bossSrc = bossIsAnime ? chibiSrc : (chosen.src || './assets/boss_tagilla.png');
  const bossLabel = chosen.label || 'Тагилла';

  // 1. iOS corner widget (#companion-widget)
  const widget = document.getElementById('companion-widget');
  if (widget) {
    const showWidget = bossEnabled || danceEnabled;
    widget.classList.toggle('hidden', !showWidget);
    if (showWidget) {
      const showChibiInCorner = (!bossEnabled && danceEnabled) || (bossEnabled && danceEnabled && iosCompanionShowChibi);
      const img = widget.querySelector('#companion-img');
      const lbl = widget.querySelector('#companion-label');
      const modeHint = widget.querySelector('#companion-hint');
      const cycleBtn = widget.querySelector('#companion-cycle-btn');

      widget.classList.toggle('boost', showChibiInCorner && effectiveChibiState === 'boost');
      widget.classList.toggle('paused', showChibiInCorner && effectiveChibiState === 'paused');

      if (showChibiInCorner) {
        if (img) {
          img.src = chibiSrc;
          img.alt = 'Чиби';
        }
        if (lbl) lbl.textContent = 'Чиби';
        const hint = effectiveChibiState === 'paused'
          ? 'Пауза — нажмите, чтобы продолжить'
          : effectiveChibiState === 'boost'
            ? 'Турбо — нажмите для паузы'
            : (bossEnabled ? 'Нажмите: турбо / пауза / босс' : 'Нажмите: турбо / пауза');
        if (modeHint) modeHint.textContent = hint;
        if (cycleBtn) cycleBtn.title = `Чиби · ${hint}`;
      } else {
        if (img) {
          img.src = bossSrc;
          img.alt = bossLabel;
        }
        if (lbl) lbl.textContent = bossLabel;
        const hint = danceEnabled ? 'Нажмите: показать чиби' : 'Нажмите, чтобы сменить персонажа';
        if (modeHint) modeHint.textContent = hint;
        if (cycleBtn) cycleBtn.title = `${bossLabel} · ${hint}`;
      }
    }
  }

  // 2. Classic sidebar slots (top boss + bottom chibi)
  const classicBossBtn = document.getElementById('classic-boss-btn');
  const classicBossImg = document.getElementById('classic-boss-img');
  const classicBossLbl = document.getElementById('classic-boss-label');
  if (classicBossBtn) {
    const showClassicBoss = bossEnabled && !!bossSrc;
    classicBossBtn.classList.toggle('hidden', !showClassicBoss);
    if (showClassicBoss) {
      if (classicBossImg) {
        classicBossImg.src = bossSrc;
        classicBossImg.alt = bossLabel;
      }
      if (classicBossLbl) classicBossLbl.textContent = bossLabel;
    }
  }

  const classicMascot = document.getElementById('classic-mascot-dock');
  const classicMascotImg = document.getElementById('classic-mascot-img');
  const classicMascotLbl = document.getElementById('classic-mascot-label');
  if (classicMascot) {
    classicMascot.classList.toggle('hidden', !danceEnabled);
    if (danceEnabled) {
      classicMascot.classList.toggle('boost', effectiveChibiState === 'boost');
      classicMascot.classList.toggle('paused', effectiveChibiState === 'paused');
      if (classicMascotImg) {
        classicMascotImg.src = chibiSrc;
        classicMascotImg.alt = 'Чиби';
      }
      if (classicMascotLbl) {
        classicMascotLbl.textContent = effectiveChibiState === 'paused' ? 'Пауза' : (effectiveChibiState === 'boost' ? 'Турбо' : 'Чиби');
      }
    }
  }
}

function cycleBossMascot() {
  const activePool = MASCOT_CYCLE.filter((x) => x.id !== 'off' && x.id !== 'anime');
  const curIdx = activePool.findIndex((x) => x.id === state.settings.bossMascotId);
  const next = activePool[(curIdx + 1) % activePool.length];
  state.settings.bossMascotId = next.id;
  saveSettingsNow();
  applyMascotsUI();
}

function bindCompanionWidgetEvents() {
  const widget = document.getElementById('companion-widget');
  if (widget && widget.dataset.bound !== '1') {
    widget.dataset.bound = '1';

    const stage = widget.querySelector('#companion-stage');
    if (stage) {
      widget.addEventListener('mousemove', (e) => {
        if (prefersReducedMotion()) return;
        const r = stage.getBoundingClientRect();
        const cx = r.left + r.width / 2;
        const cy = r.top + r.height / 2;
        const dx = Math.max(-1, Math.min(1, (e.clientX - cx) / 140));
        const dy = Math.max(-1, Math.min(1, (e.clientY - cy) / 140));
        stage.style.transform = `rotateY(${dx * 16}deg) rotateX(${-dy * 14}deg)`;
      });
      widget.addEventListener('mouseleave', () => {
        stage.style.transform = '';
      });
    }

    widget.querySelector('#companion-cycle-btn')?.addEventListener('click', () => {
      const bossEnabled = state.settings.showBossMascot === true && state.settings.bossMascotId && state.settings.bossMascotId !== 'off';
      const danceEnabled = state.settings.showDancingMascot === true;
      if (bossEnabled && danceEnabled) {
        if (!iosCompanionShowChibi) {
          iosCompanionShowChibi = true;
          companionChibiState = 'dance';
        } else if (companionChibiState === 'dance') {
          companionChibiState = 'boost';
        } else if (companionChibiState === 'boost') {
          companionChibiState = 'paused';
        } else {
          iosCompanionShowChibi = false;
          companionChibiState = 'dance';
        }
        applyMascotsUI();
      } else if (bossEnabled) {
        cycleBossMascot();
      } else if (danceEnabled) {
        companionChibiState = companionChibiState === 'dance' ? 'boost' : (companionChibiState === 'boost' ? 'paused' : 'dance');
        applyMascotsUI();
      }
    });

    widget.querySelector('#companion-hide-btn')?.addEventListener('click', (e) => {
      e.stopPropagation();
      state.settings.showBossMascot = false;
      state.settings.showDancingMascot = false;
      saveSettingsNow();
      applyMascotsUI();
      toast('Компаньон скрыт — вернуть можно в Настройках', 'info', 2600);
    });
  }

  const classicBossBtn = document.getElementById('classic-boss-btn');
  if (classicBossBtn && classicBossBtn.dataset.bound !== '1') {
    classicBossBtn.dataset.bound = '1';
    classicBossBtn.addEventListener('click', cycleBossMascot);
  }

  const classicMascot = document.getElementById('classic-mascot-dock');
  if (classicMascot && classicMascot.dataset.bound !== '1') {
    classicMascot.dataset.bound = '1';
    classicMascot.addEventListener('click', () => {
      companionChibiState = companionChibiState === 'dance' ? 'boost' : (companionChibiState === 'boost' ? 'paused' : 'dance');
      applyMascotsUI();
    });
  }
}

function initBossCursorTracker() {
  bindCompanionWidgetEvents();
}

function updateWatcherUI() {
  const shotEl = document.getElementById('watcher-shot-status');
  if (shotEl) {
    const ok = state.watchers.screenshotsWatching;
    shotEl.innerHTML = `<span class="dot ${ok ? 'ok' : 'off'}"></span><span>Скриншоты: ${ok ? 'активно' : 'не найдено'}</span>`;
    shotEl.title = state.watchers.screenshotsPath || '';
  }
  const logEl = document.getElementById('watcher-log-status');
  if (logEl) {
    const ok = state.watchers.logsWatching;
    logEl.innerHTML = `<span class="dot ${ok ? 'ok' : 'off'}"></span><span>Логи EFT: ${ok ? 'активно' : 'не найдено'}</span>`;
    logEl.title = state.watchers.logsPath || '';
  }
  updateStatusHealthDot();
}

function updateTopbarPos(pos) {
  const pill = document.getElementById('topbar-pos-pill');
  const txt = document.getElementById('topbar-pos-text');
  if (!pill || !txt) return;
  if (!pos) {
    pill.classList.remove('live');
    txt.textContent = 'Нет метки';
    return;
  }
  pill.classList.add('live');
  txt.textContent = `${pos.x.toFixed(0)}, ${pos.z.toFixed(0)} · h${pos.y.toFixed(0)}`;
}

function updateSubnavBar(view) {
  document.querySelectorAll('#classic-nav-sub .classic-sub-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.subview === view);
  });

  const bar = document.getElementById('subnav-bar');
  const pill = document.getElementById('subnav-pill');
  if (!bar || !pill) return;
  const tab = VIEW_TO_TAB[view] || 'home';
  const items = TAB_SUBVIEWS[tab] || [];
  if (items.length <= 1) {
    bar.classList.add('hidden');
    pill.innerHTML = '';
    return;
  }
  bar.classList.remove('hidden');
  pill.innerHTML = items.map((it) => `
    <button type="button" class="subnav-btn ${it.view === view ? 'active' : ''}" data-subview="${escapeHtml(it.view)}">${escapeHtml(it.label)}</button>
  `).join('');
  pill.querySelectorAll('.subnav-btn').forEach((btn) => {
    btn.addEventListener('click', () => navTo(btn.dataset.subview));
  });
}

function navTo(view) {
  const target = VIEW_TO_TAB[view] ? view : 'overview';
  if (state.view === 'maps' && target !== 'maps') destroyMap();
  document.getElementById('app')?.classList.toggle('is-map-view', target === 'maps');
  state.view = target;
  const tab = VIEW_TO_TAB[target] || 'home';
  lastTabView[tab] = target;

  document.querySelectorAll('.dock-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.tab === tab);
  });
  updateSubnavBar(target);
  closeStatusPopover();
  renderCurrentView();
}

function renderCurrentView() {
  if (isOverlayMode) return;
  const container = document.getElementById('view-container');
  if (!container) return;
  updateSubnavBar(state.view);
  switch (state.view) {
    case 'overview':
      renderOverview(container, navTo);
      break;
    case 'journal':
      renderJournal(container, navTo);
      break;
    case 'maps': renderMapWorkspace(container); break;
    case 'needed': renderNeeded(container); break;
    case 'quests': renderQuests(container, navTo); break;
    case 'gunsmith': renderGunsmith(container); break;
    case 'kappa': renderKappa(container); break;
    case 'ammo': renderAmmo(container); break;
    case 'bosses': renderBosses(container, navTo); break;
    case 'items': renderItems(container); break;
    case 'hideout': renderHideout(container); break;
    case 'squad': renderSquad(container, navTo); break;
    case 'settings': renderSettings(container); break;
  }
}

// ---------- Command Palette (Ctrl+K) with Keyboard Navigation ----------
let cmdItems = [];
let cmdActiveIdx = 0;

function openCmdPalette() {
  const modal = document.getElementById('cmd-modal');
  const input = document.getElementById('cmd-input');
  modal.classList.remove('hidden');
  input.value = '';
  cmdActiveIdx = 0;
  renderCmdResults('');
  setTimeout(() => input.focus(), 20);
}

function closeCmdPalette() {
  document.getElementById('cmd-modal')?.classList.add('hidden');
}

function highlightCmdRow() {
  const box = document.getElementById('cmd-results');
  if (!box) return;
  const els = box.querySelectorAll('.cmd-item');
  els.forEach((el, i) => {
    el.classList.toggle('selected', i === cmdActiveIdx);
    if (i === cmdActiveIdx) el.scrollIntoView({ block: 'nearest' });
  });
}

function renderCmdResults(query) {
  const box = document.getElementById('cmd-results');
  if (!box) return;
  const q = query.trim().toLowerCase();
  const rows = [];

  const quickSections = [
    { title: 'Сегодня', sub: 'Главный экран и активные квесты', view: 'overview' },
    { title: 'Карты', sub: 'Интерактивные карты и слои', view: 'maps' },
    { title: 'Боссы', sub: 'Шансы спавна и тактика', view: 'bosses' },
    { title: 'Квесты', sub: 'Прогресс, цепочки и скан экрана', view: 'quests' },
    { title: 'Что сохранить', sub: 'Нужные предметы для квестов и убежища', view: 'needed' },
    { title: 'Каппа', sub: 'Предметы Коллекционера', view: 'kappa' },
    { title: 'Убежище', sub: 'Станции, крафты и круг сектантов', view: 'hideout' },
    { title: 'Цены', sub: 'Барахолка, бартеры и ключи', view: 'items' },
    { title: 'Оружейник', sub: 'Квесты Механика и конструктор', view: 'gunsmith' },
    { title: 'Патроны', sub: 'Пробитие классов брони', view: 'ammo' },
    { title: 'Отряд', sub: 'Комната с друзьями и метки', view: 'squad' },
    { title: 'Настройки', sub: 'Темы, папки, клавиши и обновления', view: 'settings' },
  ];
  for (const s of quickSections) {
    if (q && (s.title.toLowerCase().includes(q) || s.sub.toLowerCase().includes(q))) {
      rows.push({ type: 'Раздел', title: s.title, sub: s.sub, go: () => navTo(s.view) });
    }
  }

  for (const m of getPlayableMaps()) {
    if (!q || m.name.toLowerCase().includes(q)) {
      rows.push({ type: 'Карта', title: m.name, sub: `${m.raidDuration} мин`, go: () => { state.selectedMap = m.normalizedName; navTo('maps'); } });
    }
  }

  // Bosses search
  const seenBosses = new Set();
  for (const m of getPlayableMaps()) {
    for (const b of m.bosses || []) {
      if (seenBosses.has(b.mob)) continue;
      const bName = getBossNameRu(b.mob);
      if (q && bName.toLowerCase().includes(q)) {
        seenBosses.add(b.mob);
        rows.push({ type: 'Босс', title: bName, sub: `Тактика и спавн · ${m.name}`, go: () => navTo('bosses') });
      }
    }
  }

  // Hideout stations search
  for (const st of state.hideout || []) {
    if (q && (st.name || '').toLowerCase().includes(q)) {
      rows.push({ type: 'Убежище', title: st.name, sub: `Уровень ${state.progress.hideoutLevels?.[st.id] || 0}/${st.levels?.length || 0}`, go: () => navTo('hideout') });
    }
  }

  // Quests search
  for (const t of Object.values(state.tasksById)) {
    if (q && t.name.toLowerCase().includes(q)) {
      const mId = t.map || t.maps?.[0];
      const mapObj = state.mapsById[mId];
      rows.push({
        type: 'Квест',
        title: t.name,
        sub: `${state.tradersById[t.trader]?.name || ''}${mapObj ? ' · ' + mapObj.name : ''}`,
        go: () => {
          if (mapObj) {
            state.selectedMap = mapObj.normalizedName === 'night-factory' ? 'factory' :
              mapObj.normalizedName.startsWith('ground-zero') ? 'ground-zero' : mapObj.normalizedName;
            state.focusedTaskId = t.id;
            navTo('maps');
          } else navTo('quests');
        },
      });
    }
    if (rows.length > 35) break;
  }

  // Ammo search
  if (q.length >= 2) {
    let addedAmmo = 0;
    for (const a of state.ammo || []) {
      if ((a.n || '').toLowerCase().includes(q) || (a.sn || '').toLowerCase().includes(q)) {
        rows.push({ type: 'Патрон', title: a.n || a.sn, sub: `Урон ${a.dmg} · Проб. ${a.pen}`, go: () => navTo('ammo') });
        if (++addedAmmo >= 4) break;
      }
    }
  }

  // Items search (prefills itemSearchQuery!)
  if (q.length >= 2) {
    let added = 0;
    for (const it of Object.values(state.itemsById)) {
      if ((it.n || '').toLowerCase().includes(q) || (it.s || '').toLowerCase().includes(q)) {
        rows.push({
          type: 'Предмет',
          title: it.n,
          sub: formatRub(it.p || it.t),
          go: () => {
            state.itemSearchQuery = it.n;
            navTo('items');
          },
        });
        if (++added >= 12) break;
      }
    }
  }

  cmdItems = rows.slice(0, 28);
  cmdActiveIdx = 0;

  box.innerHTML = cmdItems.map((r, i) => `
    <div class="cmd-item ${i === 0 ? 'selected' : ''}" data-idx="${i}">
      <div>
        <div style="font-weight:600">${escapeHtml(r.title)}</div>
        <div style="font-size:11px;color:var(--text-dim)">${escapeHtml(r.sub)}</div>
      </div>
      <span class="cmd-type">${escapeHtml(r.type)}</span>
    </div>
  `).join('') || `<div class="empty-state" style="padding:18px">Ничего не найдено</div>`;

  box.querySelectorAll('.cmd-item').forEach((el) => {
    el.addEventListener('click', () => {
      cmdItems[Number(el.dataset.idx)]?.go();
      closeCmdPalette();
    });
  });
}

// ---------- Periodic Maintenance: Squad Peer TTL, Pings & Cultist Circle Timer ----------
function startBackgroundTickers() {
  if (isOverlayMode) {
    setInterval(() => {
      pruneSquadMemory(true);
    }, 5000);
    return;
  }

  setInterval(() => {
    pruneSquadMemory(false);
  }, 5000);

  setInterval(() => {
    const endUtc = state.settings.cultistEndUtc;
    if (!endUtc || endUtc === lastNotifiedCultistUtc) return;
    const ms = new Date(endUtc).getTime() - Date.now();
    if (!Number.isNaN(ms) && ms <= 0) {
      lastNotifiedCultistUtc = endUtc;
      playRadioPing(640);
      toast('Круг сектантов завершил ритуал! Забирайте лут в Убежище.', 'ok', 6000);
    }
  }, 30000);

  // Live raid countdown (runs every second for map & F8 overlay)
  setInterval(() => {
    const r = state.activeRaid;
    if (!r) return;
    const leftSec = Math.round((r.durationMin * 60) - (Date.now() - r.startedMs) / 1000);
    updateRaidTimerUI();
    if (!r.warned10 && leftSec <= 600 && leftSec > 180) {
      r.warned10 = true;
      playRadioPing(660);
      toast(`До конца рейда (${r.mapName || r.mapNorm}) ~10 минут — планируйте выход!`, 'warn', 5000);
    }
    if (!r.warned3 && leftSec <= 180 && leftSec > 0) {
      r.warned3 = true;
      playRadioPing(960);
      toast(`До конца рейда 3 минуты! Срочно на выход!`, 'err', 6000);
    }
    if (leftSec <= 0 && r.manual) {
      state.activeRaid = null;
      updateRaidTimerUI();
    }
  }, 1000);

  // Expiring insurance reminder (main window, every 5 min)
  const notifiedIns = new Set();
  setInterval(() => {
    if (isOverlayMode) return;
    const now = Date.now();
    for (const row of state.progress.raidHistory || []) {
      if (!row || !row.insured || row.insuranceClaimed || !row.insuranceExpiresUtc || notifiedIns.has(row.id)) continue;
      const leftMs = Date.parse(row.insuranceExpiresUtc) - now;
      if (Number.isFinite(leftMs) && leftMs > 0 && leftMs <= 4 * 3600 * 1000) {
        notifiedIns.add(row.id);
        toastAction(`Скоро сгорит страховка: ${row.mapName || row.map}`, 'warn', 7000, 'Дневник', () => navTo('journal'));
        break;
      }
    }
  }, 5 * 60 * 1000);

  // Auto-refresh EFT news & patch notes every 15 minutes
  setInterval(() => {
    if (isOverlayMode) return;
    postHost('fetchNews', { force: false });
  }, 15 * 60 * 1000);
}

function pruneSquadMemory(overlay) {
  const now = Date.now();
  let changed = false;
  for (const [id, peer] of Object.entries(state.squadPeers || {})) {
    const ts = peer?.ts || 0;
    if (ts > 0 && now - ts > PEER_TTL_MS) {
      delete state.squadPeers[id];
      changed = true;
    }
  }
  const beforePings = (state.squadPings || []).length;
  state.squadPings = (state.squadPings || []).filter((p) => now - (p.ts || 0) < PING_TTL_MS);
  if (state.squadPings.length !== beforePings) changed = true;

  if (changed) {
    if (overlay) renderOverlaySquadLayer();
    else {
      updateBadges();
      if (state.view === 'maps') renderSquadLayer();
      if (state.view === 'squad') renderSquad(document.getElementById('view-container'), navTo);
    }
  }
}

function updateOverlayHotkeyLabels(overlayKey, clickThroughKey) {
  if (overlayKey || clickThroughKey) {
    state.settings.hotkeys = {
      ...(state.settings.hotkeys || {}),
      ...(overlayKey ? { overlay: overlayKey } : {}),
      ...(clickThroughKey ? { clickThrough: clickThroughKey } : {}),
    };
  }
  const ovKey = overlayKey || state.settings.hotkeys?.overlay || 'F8';
  const ctKey = clickThroughKey || state.settings.hotkeys?.clickThrough || 'F9';
  const ctKeyEl = document.getElementById('overlay-ct-key');
  if (ctKeyEl) ctKeyEl.textContent = ctKey;
  const hintsEl = document.getElementById('overlay-hints');
  if (hintsEl) hintsEl.textContent = `${ovKey} · ${ctKey}`;
}

async function applyOverlayInit(msg) {
  state.settings.gameMode = msg.mode || state.settings.gameMode || 'regular';
  if (msg.theme) {
    state.settings.theme = msg.theme;
    document.documentElement.setAttribute('data-theme', msg.theme);
  }
  if (msg.customBgColor !== undefined) {
    state.settings.customBgColor = msg.customBgColor || '';
    applyCustomBgPalette(state.settings.customBgColor);
  }
  updateOverlayHotkeyLabels(msg.overlayKey, msg.clickThroughKey);
  if (msg.progress) state.progress = normalizeProgress(msg.progress);
  if (msg.map) state.selectedMap = msg.map;
  if (msg.lastPosition) state.lastPosition = msg.lastPosition;
  await loadModeCache(state.settings.gameMode);
  initOverlayMap(state.selectedMap);
}

// ---------- Host IPC Message Router ----------
async function handleHostMessage(msg) {
  if (!msg || !msg.type) return;

  switch (msg.type) {
    case 'init': {
      state.appVersion = msg.version || state.appVersion;
      const mergedHotkeys = { ...(state.settings.hotkeys || {}), ...(msg.settings?.hotkeys || {}) };
      state.settings = { ...state.settings, ...(msg.settings || {}), hotkeys: mergedHotkeys };
      syncMapPrefsFromSettings();
      state.watchers = { ...state.watchers, ...(msg.watchers || {}) };
      state.squadLive = { ...state.squadLive, ...(msg.squad || {}) };
      state.ocrStatus = msg.ocrStatus || state.ocrStatus;
      if (msg.hotkeyStatuses !== undefined) {
        state.hotkeyStatuses = msg.hotkeyStatuses;
      }
      if (msg.elevation && typeof msg.elevation === 'object') {
        state.elevation = { isAdmin: !!msg.elevation.isAdmin, eftNeedsAdmin: !!msg.elevation.eftNeedsAdmin };
      }
      if (msg.screenSync) mergeScreenSyncState(msg.screenSync);
      else if (!isOverlayMode) postHost('getScreenSyncState', {});
      state.progress = normalizeProgress(msg.progress);
      if (msg.modeCounts || msg.modeProgressCounts || msg.otherModes) {
        mergeModeProgressCounts(msg.modeCounts || msg.modeProgressCounts || msg.otherModes);
      }
      recordModeProgressCount(state.settings.gameMode, state.progress);
      state.selectedMap = state.settings.lastMap || 'customs';
      document.documentElement.setAttribute('data-theme', state.settings.theme || 'untar-winter');
      applyWinterDecor(state.settings.winterEffectsEnabled !== false);
      applyCustomBgPalette(state.settings.customBgColor || '');
      applyLayout(state.settings.uiLayout || 'ios');
      applyMascotsUI();

      document.querySelectorAll('#mode-switch button').forEach((b) => {
        b.classList.toggle('active', b.dataset.mode === state.settings.gameMode);
      });

      if (msg.lastPosition) {
        state.lastPosition = msg.lastPosition;
        updateTopbarPos(msg.lastPosition);
      }

      updateWatcherUI();
      if (msg.hasCache) await loadModeCache(state.settings.gameMode);
      updateBadges();
      renderCurrentView();
      break;
    }

    case 'hotkeyStatus': {
      const incoming = msg.hotkeyStatuses ?? msg.statuses ?? msg.data;
      if (Array.isArray(incoming) || (incoming && typeof incoming === 'object' && !incoming.action && !incoming.id)) {
        state.hotkeyStatuses = incoming;
      } else if (msg.action || msg.id || incoming?.action || incoming?.id) {
        const entry = incoming && typeof incoming === 'object' ? incoming : msg;
        const arr = Array.isArray(state.hotkeyStatuses) ? [...state.hotkeyStatuses] : [];
        const key = String(entry.action || entry.id || '').toLowerCase();
        const idx = arr.findIndex((x) => String(x?.action || x?.id || '').toLowerCase() === key);
        if (idx >= 0) arr[idx] = { ...arr[idx], ...entry };
        else arr.push(entry);
        state.hotkeyStatuses = arr;
      }
      if (!isOverlayMode && state.view === 'settings') {
        if (msg.elevation && typeof msg.elevation === 'object') {
        state.elevation = { isAdmin: !!msg.elevation.isAdmin, eftNeedsAdmin: !!msg.elevation.eftNeedsAdmin };
      }
      updateHotkeyStatusesInPlace();
      }
      break;
    }

    case 'syncProgress': {
      state.dataSyncing = true;
      state.dataSyncPct = Math.max(0, Math.min(100, Number(msg.percent) || 0));
      state.dataSyncMsg = msg.message || 'Синхронизация...';
      const ban = document.getElementById('sync-banner');
      if (ban) {
        ban.classList.remove('hidden');
        document.getElementById('sync-banner-msg').textContent = state.dataSyncMsg;
        document.getElementById('sync-banner-pct').textContent = `${state.dataSyncPct}%`;
        document.getElementById('sync-banner-fill').style.width = `${state.dataSyncPct}%`;
      }
      if (!isOverlayMode && state.view === 'overview') {
        updateOverviewBaseStatusInPlace();
      }
      break;
    }

    case 'dataSynced': {
      state.dataSyncing = false;
      state.dataSyncPct = 100;
      state.dataSyncMsg = '';
      setTimeout(() => document.getElementById('sync-banner')?.classList.add('hidden'), 600);
      if (isOverlayMode) {
        if (!msg.mode || msg.mode === state.settings.gameMode) {
          await loadModeCache(state.settings.gameMode);
          initOverlayMap(state.selectedMap);
        }
        break;
      }
      await loadModeCache(msg.mode || state.settings.gameMode);
      resetGunsmithCache();
      updateBadges();
      renderCurrentView();
      toast('База tarkov.dev (карты, патроны, бартеры, крафты) обновлена!', 'ok', 2800);
      break;
    }

    case 'syncError': {
      state.dataSyncing = false;
      state.dataSyncPct = 0;
      state.dataSyncMsg = '';
      document.getElementById('sync-banner')?.classList.add('hidden');
      if (!isOverlayMode && state.view === 'overview') {
        updateOverviewBaseStatusInPlace();
      }
      toast(`Ошибка обновления базы: ${msg.message}`, 'err', 5000);
      break;
    }

    case 'position': {
      state.lastPosition = msg.data;
      if (isOverlayMode) updateOverlayPlayer(msg.data);
      else {
        updateTopbarPos(msg.data);
        if (state.view === 'maps') updatePlayerMarker(msg.data, true);
        else toast(`Позиция: X:${msg.data.x.toFixed(0)} Z:${msg.data.z.toFixed(0)} (${msg.isTest ? 'тест' : 'скриншот'})`, 'ok', 2400);
      }
      break;
    }

    case 'initOverlay': {
      if (!mapsMetaLoaded) {
        pendingOverlayInit = msg;
        break;
      }
      await applyOverlayInit(msg);
      break;
    }

    case 'overlayClickThrough': {
      state.overlayClickThrough = !!msg.enabled;
      const root = document.getElementById('overlay-root');
      if (root) root.classList.toggle('click-through', state.overlayClickThrough);
      const banner = document.getElementById('overlay-ct-banner');
      if (banner) banner.classList.toggle('hidden', !state.overlayClickThrough);
      updateOverlayHotkeyLabels(msg.overlayKey, msg.clickThroughKey);
      break;
    }

    case 'setMap': {
      if (msg.map && msg.map !== state.selectedMap) {
        state.selectedMap = msg.map;
        if (isOverlayMode) initOverlayMap(msg.map);
        else if (state.view === 'maps') renderMapWorkspace(document.getElementById('view-container'));
      }
      break;
    }

    case 'raidEvent': {
      const ev = msg.data;
      if (!ev) return;
      if (ev.isRaidEnd) {
        if (!isOverlayMode && state.activeRaid && !state.activeRaid.manual) {
          const ended = state.activeRaid;
          const durSec = Math.max(0, Math.round((Date.now() - ended.startedMs) / 1000));
          addRaidLogEntry({
            map: ended.mapNorm,
            mapName: ended.mapName || state.mapsByNorm[ended.mapNorm]?.name || ended.mapNorm,
            startedUtc: new Date(ended.startedMs).toISOString(),
            endedUtc: new Date().toISOString(),
            durationSec: durSec,
          });
          toastAction(`Рейд завершён: ${ended.mapName || ended.mapNorm}`, 'info', 6500, 'Отметить', () => navTo('journal'));
        }
        state.activeRaid = null;
        updateRaidTimerUI();
        return;
      }
      if (ev.mapNormalized) {
        const mObj = state.mapsByNorm[ev.mapNormalized];
        state.activeRaid = {
          mapNorm: ev.mapNormalized,
          mapName: mObj?.name || ev.mapNormalized,
          startedMs: Date.now(),
          durationMin: Number(mObj?.raidDuration || 40) > 0 ? Number(mObj.raidDuration) : 40,
          warned10: false,
          warned3: false,
          manual: false,
        };
        updateRaidTimerUI();
        if (state.settings.autoSwitchMap) {
          state.selectedMap = ev.mapNormalized;
          if (isOverlayMode) initOverlayMap(ev.mapNormalized);
          else if (state.view === 'maps') renderMapWorkspace(document.getElementById('view-container'));
          toast(`Рейд обнаружен: ${mObj?.name || ev.mapNormalized}`, 'ok', 3000);
        }
      }
      break;
    }

    case 'newsFeed': {
      if (isOverlayMode) break;
      state.newsLoading = false;
      state.newsFeed = msg.data || null;
      checkNewPatchNotification(state.newsFeed);
      window.dispatchEvent(new CustomEvent('raidcmd:newsFeed', { detail: state.newsFeed }));
      if (state.view === 'overview') {
        const mount = document.getElementById('news-ticker-mount');
        if (mount) {
          mount.innerHTML = buildNewsTickerHtml();
          bindNewsTickerEvents(mount);
        }
        const dot = document.getElementById('ov-news-dot');
        if (dot) dot.classList.toggle('hidden', !hasUnreadNews());
      }
      break;
    }

    case 'questEvent': {
      if (isOverlayMode) break;
      const cnt = msg.count || (Array.isArray(msg.events) ? msg.events.length : 0);
      if (cnt > 0) {
        toast(`Логи EFT: обновлено квестов (${cnt})`, 'ok', 2800);
      }
      break;
    }

    case 'progressUpdated': {
      if (msg.data) recordModeProgressCount(msg.mode, normalizeProgress(msg.data));
      if (msg.mode === state.settings.gameMode) {
        state.progress = normalizeProgress(msg.data);
        updateBadges();
        if (isOverlayMode && state.mapsByNorm[state.selectedMap]) {
          refreshOverlayQuests(state.mapsByNorm[state.selectedMap]);
        } else if (!isOverlayMode) {
          if (state.view === 'maps') {
            renderQuestsSidebar();
            renderOverlays();
          } else {
            const ae = document.activeElement;
            const typing = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA');
            if (!typing) renderCurrentView();
          }
        }
      }
      break;
    }

    case 'logScanResult': {
      const prevActive = state.progress.activeTasks.length;
      if (msg.progress) {
        state.progress = normalizeProgress(msg.progress);
      }
      updateBadges();
      const found = Number(msg.foundCount || 0);
      const hint = typeof msg.hint === 'string' ? msg.hint.trim() : '';
      if (found === 0 && hint) {
        toast(hint, 'info', 6000);
      } else if (found > 0) {
        const addedActive = Math.max(0, state.progress.activeTasks.length - prevActive);
        const completedTotal = state.progress.completedTasks.length;
        const countsText = `Активных: +${addedActive} / Выполнено: ${completedTotal}`;
        const summaryText = typeof msg.summary === 'string' ? msg.summary.trim() : '';
        toast(
          summaryText && !summaryText.includes('Активных:') ? `${summaryText} · ${countsText}` : countsText,
          'ok',
          4200,
        );
      } else {
        toast(msg.summary || 'Сканирование логов завершено', 'info', 4200);
      }
      if (!isOverlayMode) renderCurrentView();
      break;
    }

    case 'squadHostResult': {
      state.squadConnecting = false;
      const ok = msg.ok !== false && msg.result?.ok !== false;
      state.squadLive = { ...state.squadLive, ...(msg.state || {}), shareUrls: msg.result?.shareUrls || [] };
      updateBadges();
      if (ok && state.squadLive.roomCode) {
        toast(`Комната ${state.squadLive.roomCode} открыта!`, 'ok', 3000);
      } else {
        toast(msg.message || msg.result?.error || 'Не удалось создать комнату', 'err', 3500);
      }
      if (state.view === 'squad') renderSquad(document.getElementById('view-container'), navTo);
      break;
    }

    case 'squadState': {
      state.squadConnecting = false;
      const prevRoom = state.squadLive?.roomCode || '';
      const ok = msg.ok !== false && msg.result?.ok !== false;
      state.squadLive = { ...state.squadLive, ...(msg.state || {}) };
      const newRoom = state.squadLive?.roomCode || '';
      if (!state.squadLive.connected || (prevRoom && prevRoom !== newRoom)) {
        state.squadPeers = {};
        state.squadPings = [];
        state.squadNeedsByItem = {};
        if (state.view === 'maps') renderSquadLayer();
        if (isOverlayMode) renderOverlaySquadLayer();
      } else if (state.squadLive.connected && !isOverlayMode) {
        setTimeout(() => window.dispatchEvent(new CustomEvent('raidcmd:squadBroadcastPulse')), 400);
      }
      updateBadges();
      if (!ok) toast(msg.message || msg.result?.error || 'Ошибка подключения к отряду', 'err', 3600);
      else if (msg.message) toast(msg.message, state.squadLive.connected ? 'ok' : 'info', 2800);
      if (state.view === 'squad') renderSquad(document.getElementById('view-container'), navTo);
      break;
    }

    case 'squadMsg': {
      try {
        const d = JSON.parse(msg.raw);
        if (!d || typeof d !== 'object' || typeof d.peerId !== 'string' || !d.peerId ||
            d.peerId === '__proto__' || d.peerId === 'constructor' || d.peerId === 'prototype' ||
            d.peerId === state.squadLive.peerId) return;
        const now = Date.now();
        if (d.kind === 'pos') {
          const px = Number(d.x);
          const pz = Number(d.z);
          if (!Number.isFinite(px) || !Number.isFinite(pz)) return;
          state.squadPeers[d.peerId] = { ...(state.squadPeers[d.peerId] || {}), ...d, x: px, z: pz, ts: now };
          updateBadges();
          if (state.view === 'maps') renderSquadLayer();
          if (isOverlayMode) renderOverlaySquadLayer();
        } else if (d.kind === 'quests' || d.kind === 'hello' || d.kind === 'pulse') {
          const isNew = !state.squadPeers[d.peerId];
          const prev = state.squadPeers[d.peerId] || {};
          const next = {
            ...prev,
            nickname: d.nickname || prev.nickname,
            map: typeof d.map === 'string' && d.map ? d.map : prev.map,
            activeTasks: Array.isArray(d.activeTasks) ? d.activeTasks : (prev.activeTasks || []),
            gear: d.gear && typeof d.gear === 'object' ? d.gear : prev.gear,
            status: typeof d.status === 'string' && d.status ? d.status : (prev.status || 'alive'),
            neededItems: Array.isArray(d.neededItems) ? d.neededItems.slice(0, 80) : (prev.neededItems || []),
            ts: now,
          };
          state.squadPeers[d.peerId] = next;
          rebuildSquadNeedsIndex();
          if (isNew && d.kind !== 'pulse') {
            toast(`${d.nickname || 'Боец'} в отряде!`, 'ok', 2200);
            if (d.kind === 'hello') {
              postHost('squadHelloReply');
              window.dispatchEvent(new CustomEvent('raidcmd:squadBroadcastPulse'));
            }
          }
          updateBadges();
          if (state.view === 'maps') renderSquadLayer();
          if (isOverlayMode) renderOverlaySquadLayer();
          if (state.view === 'squad') renderSquad(document.getElementById('view-container'), navTo);
        } else if (d.kind === 'ping') {
          state.squadPings.push({ ...d, ts: now });
          playRadioPing(920);
          toast(`Пинг от ${d.nickname || 'союзника'}: ${d.label || '!'}`, 'info', 3000);
          if (state.view === 'maps') renderSquadLayer();
          if (isOverlayMode) renderOverlaySquadLayer();
        }
      } catch {}
      break;
    }

    case 'priceHistory': {
      if (!isOverlayMode) updatePriceHistoryModal(msg);
      break;
    }

    case 'updateInfo': {
      state.updateInfo = msg;
      if (msg.ok && msg.hasUpdate) state.updateBannerDismissed = false;
      if (!isOverlayMode) {
        renderUpdateUI();
        if (!msg.silent) {
          if (msg.ok && msg.hasUpdate) {
            toast(`Доступно обновление RaidHub v${msg.latestVersion}!`, 'ok', 5000);
          } else if (!msg.ok) {
            toast(`Проверка обновлений: ${msg.error || 'ошибка'}`, 'warn', 3600);
          } else if (msg.error) {
            toast(msg.error, 'info', 3400);
          } else {
            toast(`У вас актуальная версия v${msg.currentVersion}`, 'info', 2500);
          }
        } else if (msg.ok && msg.hasUpdate) {
          toast(`Доступна новая версия RaidHub v${msg.latestVersion}! Нажмите «Обновить» сверху.`, 'ok', 6000);
        }
        if (state.view === 'settings') renderSettings(document.getElementById('view-container'));
      }
      break;
    }

    case 'updateProgress': {
      state.updateProgress = msg;
      if (!isOverlayMode) {
        renderUpdateUI();
        if (msg.done && !msg.ok) {
          toast(`Обновление не удалось: ${msg.error || 'ошибка'}`, 'err', 5000);
        }
        if (state.view === 'settings') renderSettings(document.getElementById('view-container'));
      }
      break;
    }

    case 'diagnostics': {
      lastDiagnostics = msg;
      renderBugDiagPreview();
      break;
    }

    case 'ocrResult': {
      if (msg.card) toast(`OCR: ${msg.card.name} · ${formatRub(msg.card.fleaPrice || msg.card.traderPrice)}`, 'ok', 2400);
      break;
    }

    case 'questGuideResult': {
      if (msg.taskId && msg.data) {
        state.questGuides[msg.taskId] = msg.data;
      }
      window.dispatchEvent(new CustomEvent('raidcmd:questGuide', { detail: { taskId: msg.taskId, data: msg.data } }));
      break;
    }

    case 'wikiImageResult': {
      const res = msg.data;
      if (res && res.key) {
        state.wikiCache[res.key] = res;
        window.dispatchEvent(new CustomEvent('raidcmd:wikiImage', { detail: res }));
      }
      break;
    }

    case 'settingsUpdated': {
      const prevLvl = Number(state.settings.playerLevel || 1);
      const prevFaction = String(state.settings.pmcFaction || '');
      const prevLayout = state.settings.uiLayout || 'ios';
      const mergedHotkeys = { ...(state.settings.hotkeys || {}), ...(msg.data?.hotkeys || {}) };
      state.settings = { ...state.settings, ...(msg.data || {}), hotkeys: mergedHotkeys };
      const lvlChanged = Number(state.settings.playerLevel || 1) !== prevLvl;
      const factionChanged = String(state.settings.pmcFaction || '') !== prevFaction;
      const layoutChanged = (state.settings.uiLayout || 'ios') !== prevLayout;
      syncMapPrefsFromSettings();
      document.documentElement.setAttribute('data-theme', state.settings.theme || 'untar-winter');
      applyWinterDecor(state.settings.winterEffectsEnabled !== false);
      applyCustomBgPalette(state.settings.customBgColor || '');
      applyLayout(state.settings.uiLayout || 'ios');
      applyMascotsUI();
      if (lvlChanged) updateBadges();
      updateScreenSyncPillInPlace();
      if (state.view === 'settings') {
        const ae = document.activeElement;
        const interacting = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA' || ae.tagName === 'SELECT');
        if (interacting || layoutChanged) {
          updateScreenSyncSettingsInPlace();
          if (msg.elevation && typeof msg.elevation === 'object') {
        state.elevation = { isAdmin: !!msg.elevation.isAdmin, eftNeedsAdmin: !!msg.elevation.eftNeedsAdmin };
      }
      updateHotkeyStatusesInPlace();
        } else {
          renderSettings(document.getElementById('view-container'));
        }
      } else if ((lvlChanged || factionChanged) && (state.view === 'overview' || state.view === 'quests')) {
        const ae = document.activeElement;
        const typing = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA' || ae.tagName === 'SELECT');
        if (!typing) renderCurrentView();
      }
      break;
    }

    case 'watchersState': {
      state.watchers = { ...state.watchers, ...(msg.data || {}) };
      updateWatcherUI();
      if (state.view === 'settings') {
        const ae = document.activeElement;
        const typing = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA');
        if (!typing) renderSettings(document.getElementById('view-container'));
      }
      break;
    }

    case 'screenSyncState': {
      if (isOverlayMode) break;
      mergeScreenSyncState(msg.data);
      updateScreenSyncPillInPlace();
      if (state.view === 'settings') {
        updateScreenSyncSettingsInPlace();
      }
      break;
    }

    case 'screenSyncPreview': {
      if (isOverlayMode) break;
      const p = msg.data && typeof msg.data === 'object' ? msg.data : msg;
      const suggestions = Array.isArray(p.suggestions)
        ? p.suggestions.filter((s) => s && typeof s === 'object' && s.taskId)
        : [];
      const rawLines = Array.isArray(p.rawLines)
        ? p.rawLines.slice(0, 15).map((l) => String(l ?? ''))
        : [];
      const detLvl = Number(p.detectedLevel || 0) || 0;
      state.screenSyncPreview = {
        screen: String(p.screen || ''),
        detectedLevel: detLvl,
        suggestions,
        rawLines,
        message: String(p.message || ''),
      };
      if (rawLines.length > 0) {
        mergeScreenSyncState({
          lastOcrLines: rawLines,
          lastScreen: String(p.screen || state.screenSync?.lastScreen || ''),
        });
      }
      const curLvl = Number(state.settings.playerLevel || 1);
      const hasLvlChange = detLvl >= 1 && detLvl <= 79 && detLvl !== curLvl;
      if (hasLvlChange) {
        playRadioPing(780);
      }
      updateScreenSyncPillInPlace();
      if (state.view === 'overview' || state.view === 'quests') {
        updateScreenSyncPreviewInPlace(navTo);
      } else {
        if (state.view === 'settings') updateScreenSyncSettingsInPlace();
        if (hasLvlChange) {
          toastAction(
            `Обнаружен уровень ЧВК: ${detLvl}`,
            'ok',
            7500,
            'Открыть',
            () => navTo('quests'),
          );
        } else if (p.message) {
          toast(p.message, 'info', 3400);
        }
      }
      break;
    }

    case 'screenSyncApplied': {
      if (isOverlayMode) break;
      const addedA = Number(msg.tasksAddedActive || 0);
      const addedC = Number(msg.tasksCompleted || 0);
      const addedF = Number(msg.tasksFailed || 0);
      const totalChanged = addedA + addedC + addedF;
      const lvlChanged = !!msg.levelChanged;
      const sumParts = [];
      if (totalChanged > 0) sumParts.push(`${totalChanged} кв.`);
      if (lvlChanged && state.settings.playerLevel) sumParts.push(`Ур. ${state.settings.playerLevel}`);
      const successPatch = (totalChanged > 0 || lvlChanged || msg.lastSuccessUtc)
        ? {
            lastSuccessUtc: msg.lastSuccessUtc || new Date().toISOString(),
            lastSuccessMode: msg.lastSuccessMode || state.settings.gameMode,
            lastSuccessTasksCount: Number(msg.lastSuccessTasksCount ?? totalChanged) || 0,
            lastSuccessLevel: Number(msg.lastSuccessLevel ?? (lvlChanged ? state.settings.playerLevel : 0)) || 0,
            lastSuccessSummary: msg.lastSuccessSummary || sumParts.join(' · '),
          }
        : {};
      mergeScreenSyncState({
        canUndo: !!msg.canUndo,
        undoBatchId: msg.canUndo ? (msg.batchId || '') : '',
        undoSummary: msg.canUndo ? (msg.summary || '') : '',
        lastScreen: msg.screen || state.screenSync?.lastScreen || '',
        lastAppliedUtc: new Date().toISOString(),
        ...successPatch,
        lastStats: {
          tasksAddedActive: addedA,
          tasksCompleted: addedC,
          tasksFailed: addedF,
          levelChanged: lvlChanged,
        },
      });
      if (state.settings.screenSyncShowToasts !== false) {
        toastAction(
          msg.summary || 'OCR-синк применён',
          'ok',
          8000,
          msg.canUndo ? 'Отменить' : '',
          msg.canUndo ? () => postHost('screenSyncUndo', { batchId: msg.batchId }) : null,
        );
      }
      updateBadges();
      updateScreenSyncPillInPlace();
      if (state.view === 'maps') {
        renderQuestsSidebar();
        renderOverlays();
      } else {
        const ae = document.activeElement;
        const typing = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA');
        if (!typing) renderCurrentView();
        else if (state.view === 'settings') updateScreenSyncSettingsInPlace();
      }
      break;
    }

    case 'screenSyncUndone': {
      if (isOverlayMode) break;
      if (msg.ok && (!msg.batchId || msg.batchId === state.screenSync?.undoBatchId)) {
        mergeScreenSyncState({ canUndo: false, undoBatchId: '', undoSummary: '' });
      }
      toast(msg.summary || 'Изменения OCR отменены', msg.ok ? 'info' : 'warn', 3500);
      updateBadges();
      updateScreenSyncPillInPlace();
      if (state.view === 'maps') {
        renderQuestsSidebar();
        renderOverlays();
      } else {
        const ae = document.activeElement;
        const typing = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA');
        if (!typing) renderCurrentView();
        else if (state.view === 'settings') updateScreenSyncSettingsInPlace();
      }
      break;
    }

    case 'screenSyncManualResult': {
      if (isOverlayMode) break;
      clearScreenSyncCountdown();
      if (Array.isArray(msg.rawLines)) {
        mergeScreenSyncState({ lastOcrLines: msg.rawLines });
      }
      toast(
        msg.message || (msg.ok ? 'Экран просканирован' : 'Не удалось просканировать'),
        msg.ok ? 'ok' : (msg.blackFrame ? 'warn' : 'info'),
        msg.blackFrame ? 5500 : 3500,
      );
      if (msg.blackFrame) {
        mergeScreenSyncState({ blackFrameWarning: true, status: 'black_frame' });
      } else if (msg.ok && state.screenSync?.blackFrameWarning) {
        mergeScreenSyncState({ blackFrameWarning: false });
      }
      updateScreenSyncPillInPlace();
      if (state.view === 'settings') updateScreenSyncSettingsInPlace();
      break;
    }

    case 'modeChanged': {
      state.settings.gameMode = msg.mode;
      state.progress = normalizeProgress(msg.progress);
      if (msg.modeCounts || msg.modeProgressCounts || msg.otherModes) {
        mergeModeProgressCounts(msg.modeCounts || msg.modeProgressCounts || msg.otherModes);
      }
      recordModeProgressCount(msg.mode, state.progress);
      if (isOverlayMode) {
        if (msg.hasCache) {
          await loadModeCache(msg.mode);
          initOverlayMap(state.selectedMap);
        }
        break;
      }
      document.querySelectorAll('#mode-switch button').forEach((b) => b.classList.toggle('active', b.dataset.mode === msg.mode));
      resetGunsmithCache();
      if (msg.hasCache) {
        await loadModeCache(msg.mode);
        updateBadges();
        renderCurrentView();
      }
      toast(`${msg.fromLog ? 'Авторежим из логов EFT: ' : 'Режим: '}${msg.mode === 'pve' ? 'PvE' : msg.mode === 'pvp-season' ? 'Сезон' : 'PvP'}`, 'info', 2500);
      break;
    }

    case 'centerPlayer': {
      if (!isOverlayMode && state.view === 'maps') centerOnPlayer();
      else if (isOverlayMode && state.lastPosition) updateOverlayPlayer(state.lastPosition);
      break;
    }

      case 'serverStatus': {
      try {
        const parsed = JSON.parse(msg.raw);
        const st = parsed?.data?.generalStatus?.statusCode || 'OK';
        state.serverStatus = st;
        const el = document.getElementById('eft-status-line');
        if (el) el.innerHTML = `Серверы EFT: <b style="color:${st === 'OK' ? 'var(--ok)' : 'var(--warn)'}">${escapeHtml(st)}</b>`;
        const ovEl = document.getElementById('ov-server-status');
        if (ovEl) {
          ovEl.textContent = st;
          ovEl.style.color = st === 'OK' ? 'var(--ok)' : 'var(--warn)';
        }
      } catch {}
      break;
    }

    case 'statusToast': {
      toast(msg.text, msg.kind || 'info', 3000);
      break;
    }
  }
}

function renderUpdateUI() {
  if (isOverlayMode) return;
  const info = state.updateInfo;
  const prog = state.updateProgress;
  const pill = document.getElementById('btn-update-pill');
  const pillTxt = document.getElementById('btn-update-pill-text');
  const banner = document.getElementById('update-banner');
  const bannerTxt = document.getElementById('update-banner-text');
  const bannerActs = document.getElementById('update-banner-actions');
  const bannerTrack = document.getElementById('update-progress-track');
  const bannerFill = document.getElementById('update-progress-fill');
  const hasUpd = !!(info && info.ok && info.hasUpdate);
  const canInstall = !!(hasUpd && info.downloadUrl);

  if (pill && pillTxt) {
    pill.classList.toggle('hidden', !hasUpd);
    if (hasUpd) pillTxt.textContent = `↑ v${info.latestVersion}`;
  }

  if (banner && bannerTxt && bannerTrack && bannerFill) {
    const busy = !!(prog && !prog.done);
    const showBanner = busy || (hasUpd && !state.updateBannerDismissed);
    banner.classList.toggle('hidden', !showBanner);
    if (busy) {
      bannerTxt.textContent = `${prog.stage || 'Скачивание...'} (${Math.round(prog.pct || 0)}%)`;
      bannerTrack.classList.remove('hidden');
      bannerFill.style.width = `${Math.max(2, Math.min(100, prog.pct || 0))}%`;
      if (bannerActs) bannerActs.classList.add('hidden');
    } else if (hasUpd) {
      const mb = info.assetSize ? ` · ${(info.assetSize / 1048576).toFixed(1)} МБ` : '';
      bannerTxt.innerHTML = `Доступно обновление <b>RaidHub v${escapeHtml(info.latestVersion)}</b> (у вас v${escapeHtml(info.currentVersion)}${mb}) · прогресс сохранится`;
      bannerTrack.classList.add('hidden');
      if (bannerActs) bannerActs.classList.remove('hidden');
      const instBtn = document.getElementById('upd-btn-install');
      if (instBtn) instBtn.textContent = canInstall ? 'Обновить сейчас' : 'Открыть релиз';
    }
  }

  const mTitle = document.getElementById('upd-modal-title');
  const mSub = document.getElementById('upd-modal-sub');
  const mNotes = document.getElementById('upd-modal-notes');
  const mTrack = document.getElementById('upd-modal-track');
  const mFill = document.getElementById('upd-modal-fill');
  const mStat = document.getElementById('upd-modal-status');
  const mInst = document.getElementById('upd-modal-install');
  const mGh = document.getElementById('upd-modal-github');
  if (info && mSub && mNotes && mInst) {
    const mb = info.assetSize ? ` · ${(info.assetSize / 1048576).toFixed(1)} МБ` : '';
    if (mTitle) mTitle.textContent = hasUpd ? `Обновление RaidHub v${info.latestVersion}` : 'Обновления RaidHub';
    mSub.textContent = hasUpd ? `v${info.currentVersion} → v${info.latestVersion}${mb}` : `Текущая версия: v${info.currentVersion}`;
    mNotes.textContent = info.notes || 'Описание изменений не указано.';
    if (mGh) mGh.classList.toggle('hidden', !safeUrl(info.releaseUrl));
    mInst.classList.toggle('hidden', !hasUpd);
    if (hasUpd) {
      mInst.textContent = canInstall ? 'Скачать и установить' : 'Открыть релиз';
      mInst.disabled = !!(prog && !prog.done);
    }
  }
  if (mTrack && mFill && mStat) {
    if (prog && !prog.done) {
      mTrack.classList.remove('hidden');
      mFill.style.width = `${Math.max(2, Math.min(100, prog.pct || 0))}%`;
      mStat.textContent = `${prog.stage || 'Обновление...'} (${Math.round(prog.pct || 0)}%)`;
    } else if (prog && prog.done && !prog.ok) {
      mTrack.classList.add('hidden');
      mStat.textContent = `Ошибка: ${prog.error || 'неизвестно'}`;
    } else if (prog && prog.done && prog.ok) {
      mTrack.classList.remove('hidden');
      mFill.style.width = '100%';
      mStat.textContent = prog.stage || 'Перезапуск...';
    } else {
      mTrack.classList.add('hidden');
      mStat.textContent = 'Настройки и прогресс в %APPDATA%\\RaidCommand\\ останутся нетронутыми.';
    }
  }
}

function openUpdateModal() {
  renderUpdateUI();
  document.getElementById('update-modal')?.classList.remove('hidden');
}

function startUpdateInstall() {
  const info = state.updateInfo;
  if (!info || !info.hasUpdate) return;
  if (info.downloadUrl) {
    state.updateProgress = { pct: 1, stage: 'Запуск загрузки...', done: false, ok: true, error: '' };
    state.updateBannerDismissed = false;
    renderUpdateUI();
    postHost('installUpdate', { downloadUrl: info.downloadUrl, sha256: info.sha256 || '' });
  } else if (safeUrl(info.releaseUrl)) {
    postHost('openExternal', { url: safeUrl(info.releaseUrl) });
  }
}

let lastDiagnostics = null;
let bugCategory = 'bug';
let bugCatLabel = 'Баг';

function buildBugDiagnosticsText() {
  const d = lastDiagnostics;
  const lines = [
    `Версия: v${d?.version || state.appVersion || '0.7.0'}`,
    `Режим: ${d?.mode || state.settings.gameMode} | Интерфейс: ${state.settings.uiLayout || 'ios'}`,
    `Вкладка: ${state.view} | Карта: ${state.selectedMap || '-'}`,
    `ОС: ${d?.os || 'Windows'}`,
    `OCR: ${d?.ocr || state.ocrStatus || '-'}`,
    `Папки: скрины=${d?.screenshotsExists ? 'OK' : 'нет'}, логи=${d?.logsExists ? 'OK' : 'нет'}, кэш=${d?.hasCache ? 'OK' : 'нет'}`,
  ];
  if (d?.crashTail) {
    lines.push('', '--- crash.log (хвост) ---', d.crashTail);
  }
  return lines.join('\n');
}

function renderBugDiagPreview() {
  const el = document.getElementById('bug-diag-preview');
  const chk = document.getElementById('bug-include-diag');
  if (!el) return;
  if (chk && !chk.checked) {
    el.textContent = 'Диагностика не будет приложена.';
    return;
  }
  el.textContent = buildBugDiagnosticsText();
}

function composeBugReport() {
  const titleRaw = (document.getElementById('bug-title')?.value || '').trim();
  const bodyRaw = (document.getElementById('bug-body')?.value || '').trim();
  const includeDiag = document.getElementById('bug-include-diag')?.checked !== false;
  const title = `[${bugCatLabel}] ${titleRaw || 'Обратная связь по RaidHub'}`;
  const parts = [bodyRaw || '(описание не заполнено)'];
  if (includeDiag) {
    parts.push('', '### Диагностика', '```', buildBugDiagnosticsText(), '```');
  }
  return { title, body: parts.join('\n') };
}

function openBugModal() {
  document.getElementById('bug-modal')?.classList.remove('hidden');
  renderBugDiagPreview();
  postHost('getDiagnostics', {});
}

async function bootstrap() {
  // Attach WebView2 message listener BEFORE any awaits so early overlay/init messages are never missed!
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (e) => handleHostMessage(e.data));
  }

  window.__promptModal = showPromptModal;
  window.__confirmModal = showConfirmModal;
  window.__openLightbox = (url, title) => {
    const u = safeUrl(url);
    if (!u) return;
    const lb = document.getElementById('img-lightbox');
    const img = document.getElementById('lightbox-img');
    const t = document.getElementById('lightbox-title');
    if (lb && img) {
      img.src = u;
      if (t) t.textContent = title || '';
      lb.classList.remove('hidden');
    }
  };
  window.__openExternal = (url) => {
    const u = safeUrl(url);
    if (u) postHost('openExternal', { url: u });
  };
  window.__attachPoiImage = (key, name, map, kind) => postHost('attachCustomPoiImage', { key, name, map, kind });

  if (isOverlayMode) {
    document.getElementById('app')?.classList.add('hidden');
    document.getElementById('overlay-root')?.classList.remove('hidden');
    await loadMapsMeta();
    if (pendingOverlayInit) {
      const m = pendingOverlayInit;
      pendingOverlayInit = null;
      await applyOverlayInit(m);
    }
    postHost('overlayReady', {});
    startBackgroundTickers();
    return;
  }

  loadSquadLocal();
  loadModeProgressCounts();
  buildClassicNavSub();
  await loadMapsMeta();
  initBossCursorTracker();
  applyLayout(state.settings.uiLayout || 'ios');

  document.querySelectorAll('.dock-item').forEach((btn) => {
    btn.addEventListener('click', () => {
      const tab = btn.dataset.tab || 'home';
      const targetView = lastTabView[tab] || (TAB_SUBVIEWS[tab]?.[0]?.view) || 'overview';
      navTo(targetView);
    });
  });

  // Status popover toggle & close
  const statusBtn = document.getElementById('btn-status-menu');
  const statusPop = document.getElementById('status-popover');
  statusBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    const open = statusPop?.classList.contains('hidden');
    if (statusPop) statusPop.classList.toggle('hidden', !open);
    statusBtn.setAttribute('aria-expanded', open ? 'true' : 'false');
  });
  statusPop?.addEventListener('click', (e) => e.stopPropagation());
  document.addEventListener('click', () => closeStatusPopover());
  document.getElementById('popover-open-settings')?.addEventListener('click', () => navTo('settings'));
  document.getElementById('btn-quick-settings')?.addEventListener('click', () => navTo('settings'));

  document.getElementById('mode-switch')?.querySelectorAll('button').forEach((btn) => {
    btn.addEventListener('click', () => postHost('setMode', { mode: btn.dataset.mode }));
  });

  document.getElementById('btn-sync-api')?.addEventListener('click', () => {
    postHost('syncData', { mode: state.settings.gameMode });
  });
  document.getElementById('btn-scan-logs')?.addEventListener('click', () => postHost('scanPastLogs'));
  document.getElementById('topbar-pos-pill')?.addEventListener('click', () => {
    navTo('maps');
    setTimeout(centerOnPlayer, 180);
  });

  const eftLine = document.getElementById('eft-status-line');
  if (eftLine) {
    eftLine.style.cursor = 'pointer';
    eftLine.title = 'Нажмите, чтобы проверить статус серверов EFT';
    eftLine.addEventListener('click', () => {
      eftLine.textContent = 'Серверы EFT: проверка...';
      postHost('fetchStatus', {});
    });
  }

  document.getElementById('btn-global-search')?.addEventListener('click', openCmdPalette);
  const cmdInput = document.getElementById('cmd-input');
  cmdInput?.addEventListener('input', (e) => renderCmdResults(e.target.value));
  cmdInput?.addEventListener('keydown', (e) => {
    if (cmdItems.length === 0) return;
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      cmdActiveIdx = (cmdActiveIdx + 1) % cmdItems.length;
      highlightCmdRow();
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      cmdActiveIdx = (cmdActiveIdx - 1 + cmdItems.length) % cmdItems.length;
      highlightCmdRow();
    } else if (e.key === 'Enter') {
      e.preventDefault();
      cmdItems[cmdActiveIdx]?.go();
      closeCmdPalette();
    }
  });
  document.getElementById('cmd-modal')?.addEventListener('click', (e) => {
    if (e.target.id === 'cmd-modal') closeCmdPalette();
  });

  window.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      openCmdPalette();
    } else if (e.key === 'Escape') {
      closeCmdPalette();
      closeStatusPopover();
      document.getElementById('img-lightbox')?.classList.add('hidden');
      document.getElementById('price-history-modal')?.classList.add('hidden');
      document.getElementById('update-modal')?.classList.add('hidden');
      document.getElementById('bug-modal')?.classList.add('hidden');
    }
  });

  document.getElementById('btn-open-bugreport')?.addEventListener('click', () => {
    closeStatusPopover();
    openBugModal();
  });
  document.getElementById('bug-modal-close')?.addEventListener('click', () => {
    document.getElementById('bug-modal')?.classList.add('hidden');
  });
  document.getElementById('bug-modal')?.addEventListener('click', (e) => {
    if (e.target.id === 'bug-modal') e.currentTarget.classList.add('hidden');
  });
  document.getElementById('bug-cat-tabs')?.querySelectorAll('button').forEach((b) => {
    b.addEventListener('click', () => {
      bugCategory = b.dataset.cat || 'bug';
      bugCatLabel = b.dataset.label || 'Баг';
      document.getElementById('bug-cat-tabs')?.querySelectorAll('button').forEach((x) => x.classList.toggle('active', x === b));
    });
  });
  document.getElementById('bug-include-diag')?.addEventListener('change', renderBugDiagPreview);
  document.getElementById('bug-copy-btn')?.addEventListener('click', () => {
    const rep = composeBugReport();
    copyText(`${rep.title}\n\n${rep.body}`, 'Отчёт скопирован — можно скинуть в Discord / Telegram!');
  });
  document.getElementById('bug-send-gh')?.addEventListener('click', () => {
    const rep = composeBugReport();
    const repo = (state.settings.updateRepo || 'voff41kk/f-ckraid').trim();
    const label = bugCategory === 'enhancement' ? 'enhancement' : 'bug';
    const baseUrl = `https://github.com/${repo}/issues/new`;
    const params = new URLSearchParams({
      title: rep.title,
      labels: label,
      body: rep.body.slice(0, 6000),
    });
    const finalUrl = safeUrl(`${baseUrl}?${params.toString()}`);
    if (finalUrl) {
      postHost('openExternal', { url: finalUrl });
      toast('Открыл черновик тикета на GitHub — осталось нажать Submit!', 'ok', 3500);
    }
  });

  document.getElementById('btn-update-pill')?.addEventListener('click', openUpdateModal);
  document.getElementById('upd-btn-notes')?.addEventListener('click', openUpdateModal);
  document.getElementById('upd-btn-install')?.addEventListener('click', startUpdateInstall);
  document.getElementById('upd-btn-dismiss')?.addEventListener('click', () => {
    state.updateBannerDismissed = true;
    renderUpdateUI();
  });
  document.getElementById('upd-modal-close')?.addEventListener('click', () => {
    document.getElementById('update-modal')?.classList.add('hidden');
  });
  document.getElementById('upd-modal-later')?.addEventListener('click', () => {
    document.getElementById('update-modal')?.classList.add('hidden');
  });
  document.getElementById('upd-modal-install')?.addEventListener('click', startUpdateInstall);
  document.getElementById('upd-modal-github')?.addEventListener('click', () => {
    const u = safeUrl(state.updateInfo?.releaseUrl || '');
    if (u) postHost('openExternal', { url: u });
  });
  document.getElementById('update-modal')?.addEventListener('click', (e) => {
    if (e.target.id === 'update-modal') e.currentTarget.classList.add('hidden');
  });

  document.getElementById('lightbox-close')?.addEventListener('click', () => {
    document.getElementById('img-lightbox')?.classList.add('hidden');
  });
  document.getElementById('img-lightbox')?.addEventListener('click', (e) => {
    if (e.target.id === 'img-lightbox') e.currentTarget.classList.add('hidden');
  });

  let pulseDebounce = null;
  const broadcastSquadPulse = () => {
    if (isOverlayMode) return;
    clearTimeout(pulseDebounce);
    pulseDebounce = setTimeout(() => {
      const self = state.squadSelf || {};
      postHost('squadBroadcastPulse', {
        gear: {
          armband: self.armband || 'Нет',
          helmet: self.helmet || '',
          weapon: self.weapon || '',
          backpack: self.backpack || 'С рюкзаком',
        },
        status: self.status || 'alive',
        neededItems: collectMyNeededItemsForSquad(80),
        map: state.selectedMap || '',
      });
    }, 300);
  };
  window.addEventListener('raidcmd:squadBroadcastPulse', broadcastSquadPulse);

  window.addEventListener('raidcmd:badges', updateBadges);
  window.addEventListener('raidcmd:progressLocalChange', () => {
    const ae = document.activeElement;
    if (ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA')) return;
    if (state.squadLive?.connected) broadcastSquadPulse();
    if (state.view === 'maps') {
      renderQuestsSidebar();
      renderOverlays();
    } else {
      renderCurrentView();
    }
  });
  window.addEventListener('raidcmd:mascots', applyMascotsUI);
  window.addEventListener('raidcmd:layout', (e) => applyLayout(e.detail || state.settings.uiLayout || 'ios'));
  window.addEventListener('raidcmd:openUpdate', openUpdateModal);
  window.addEventListener('raidcmd:installUpdate', startUpdateInstall);
  window.addEventListener('raidcmd:openBugReport', openBugModal);
  window.addEventListener('raidcmd:nav', (e) => {
    if (typeof e.detail === 'string' && e.detail) navTo(e.detail);
  });
  window.addEventListener('paste', (e) => {
    if (isOverlayMode) return;
    const items = e.clipboardData?.items;
    if (!items) return;
    let imageFile = null;
    for (const item of items) {
      if (item.kind === 'file' && String(item.type || '').startsWith('image/')) {
        imageFile = item.getAsFile();
        if (imageFile) break;
      }
    }
    if (!imageFile) return;
    e.preventDefault();
    submitScreenSyncImageFile(imageFile);
  });

  startBackgroundTickers();
  postHost('ready');
  if (!isOverlayMode) {
    setTimeout(() => postHost('fetchNews', { force: false }), 1500);
  }
}

function applyWinterDecor(enabled) {
  const on = enabled !== false;
  document.documentElement.setAttribute('data-winter', on ? '1' : '0');
  if (!on || isOverlayMode) return;
  const layer = document.getElementById('winter-snow-layer');
  if (!layer || layer.dataset.built === '1') return;
  layer.dataset.built = '1';
  const count = 18;
  for (let i = 0; i < count; i++) {
    const fl = document.createElement('span');
    fl.className = 'snowflake';
    const size = 2 + (i % 4);
    fl.style.width = `${size}px`;
    fl.style.height = `${size}px`;
    fl.style.left = `${(i * 5.7 + (i % 3) * 1.9) % 98}%`;
    fl.style.animationDuration = `${11 + (i % 7) * 2.2}s`;
    fl.style.animationDelay = `-${(i * 1.7) % 14}s`;
    fl.style.setProperty('--drift', `${((i % 2 === 0 ? 1 : -1) * (18 + (i % 5) * 9))}px`);
    layer.appendChild(fl);
  }
}
window.__applyWinterDecor = applyWinterDecor;

bootstrap();
