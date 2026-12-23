// Shared reactive state & host bridge (WebView2 <-> C# WPF) — F*CK RAID v0.5.0

export const isOverlayMode = new URLSearchParams(location.search).get('mode') === 'overlay';
export const CACHE_BASE = 'https://raidcmd-cache.local';

export const DEFAULT_MAP_LAYERS = {
  quests: true,
  extracts: true,
  spawns: false,
  bosses: true,
  locks: false,
  switches: false,
  transits: false,
  hazards: false,
  loot: false,
  custom: true,
};

export const DEFAULT_LOOT_FILTER = {
  safe: true,
  stash: true,
  weapon: true,
  pc: true,
  jacket: true,
  med: true,
  drawer: false,
  bag: false,
  crate: false,
  ammo: false,
  cash: false,
  body: true,
};

export const state = {
  view: 'overview',
  appVersion: '0.5.0',
  settings: {
    gameMode: 'regular',
    theme: 'olive',
    customBgColor: '',
    nickname: 'Игрок',
    pmcFaction: '',
    onboardingDismissed: false,
    screenshotsPath: '',
    logsPath: '',
    autoDeleteScreenshots: false,
    autoSwitchMap: true,
    autoSwitchFloor: true,
    autoSwitchMode: true,
    autoSyncQuestsFromLogs: true,
    autoScreenSyncEnabled: false,
    screenSyncLevel: true,
    screenSyncQuests: true,
    screenSyncShowToasts: true,
    enableOcrHotkey: true,
    showBossMascot: true,
    bossMascotId: 'tagilla',
    showDancingMascot: true,
    customMascotPath: '',
    squadRelayUrl: '',
    squadPort: 47651,
    overlayOpacity: 0.88,
    lastMap: 'customs',
    playerLevel: 1,
    soundPingsEnabled: true,
    cultistEndUtc: '',
    cultistMode: '',
    mapLayers: null,
    lootCategoryFilter: null,
    updateRepo: '',
    autoCheckUpdates: true,
    autoSyncDataOnStart: true,
    hideoutTimers: {},
    hotkeys: {
      screenSync: 'F6',
      ocr: 'F7',
      overlay: 'F8',
      clickThrough: 'F9',
      center: 'F10',
    },
  },
  ocrStatus: 'Проверка Windows OCR...',
  screenSync: {
    enabled: false,
    status: 'disabled',
    reason: '',
    lastScreen: '',
    lastScanUtc: '',
    lastAppliedUtc: '',
    blackFrameWarning: false,
    ocrAvailable: true,
    ocrLanguages: [],
    lastOcrLines: [],
    isInRaid: false,
    eftForeground: false,
    canUndo: false,
    undoBatchId: '',
    undoSummary: '',
    lastStats: {
      tasksAddedActive: 0,
      tasksCompleted: 0,
      tasksFailed: 0,
      levelChanged: false,
    },
  },
  screenSyncPreview: null,
  modeProgressCounts: {},
  openQuestsChecklistOnce: false,
  squadLive: {
    hosting: false,
    connected: false,
    roomCode: '',
    url: '',
    peerId: '',
    localIps: [],
    shareUrls: [],
  },
  squadConnecting: false,
  squadPeers: {}, // peerId -> { nickname, map, x, y, z, fx, fz, ts, activeTasks }
  squadPings: [], // { peerId, nickname, map, x, z, label, ts }
  weaponsDb: null,
  lootTypes: {},
  containerImages: {},
  stashGuides: {},
  ammo: [],
  barters: [],
  crafts: [],
  extras: { achievements: [], prestige: [] },
  season: null,
  priceHistoryCache: {}, // itemId -> { ok, points, error, ts }
  updateInfo: null,
  updateProgress: null,
  updateBannerDismissed: false,
  overlayClickThrough: false,
  itemSearchQuery: '',
  lootCategoryFilter: { ...DEFAULT_LOOT_FILTER },
  wikiCache: {},
  watchers: {
    screenshotsWatching: false,
    screenshotsExists: false,
    screenshotsPath: '',
    logsWatching: false,
    logsExists: false,
    logsPath: '',
    currentMap: '',
  },
  progress: {
    activeTasks: [],
    completedTasks: [],
    failedTasks: [],
    deferredTasks: [],
    objectiveCounts: {},
    kappaFound: {},
    hideoutLevels: {},
    keysOwned: {},
    customMarkers: [],
    customPresets: [],
    seasonPerks: [],
    lastSyncLogInfo: '',
  },
  meta: null,
  mapsMeta: [],
  mapsById: {},
  mapsByNorm: {},
  tasksById: {},
  tradersById: {},
  itemsById: {},
  hideout: [],
  dataLoaded: false,
  selectedMap: 'customs',
  focusedTaskId: null,
  lastPosition: null,
  serverStatus: 'Проверка...',
  squadMembers: [],
  mapLayers: { ...DEFAULT_MAP_LAYERS },
  mapQuestFilter: 'active', // active | all | kappa
};

export function safeUrl(u) {
  if (!u || typeof u !== 'string') return '';
  const trimmed = u.trim();
  if (!trimmed) return '';
  // Reject control chars or protocol-relative URLs
  if (/[\x00-\x1f\x7f]/.test(trimmed) || trimmed.startsWith('//')) return '';
  // Allow safe relative local paths
  if (/^(\.\/|assets\/|vendor\/|data\/)/i.test(trimmed)) return trimmed;
  try {
    const parsed = new URL(trimmed);
    if (parsed.protocol === 'https:' || parsed.protocol === 'http:') return parsed.href;
  } catch {
    return '';
  }
  return '';
}

export function postHost(action, payload = {}) {
  try {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage({ action, ...payload });
    }
  } catch (err) {
    console.warn('postHost failed:', err);
  }
}

let saveProgTimer = null;
export function scheduleSaveProgress() {
  clearTimeout(saveProgTimer);
  recordModeProgressCount(state.settings.gameMode, state.progress);
  saveProgTimer = setTimeout(() => {
    postHost('saveProgress', { mode: state.settings.gameMode, data: state.progress });
  }, 180);
}

const MODE_COUNTS_STORAGE_KEY = 'raidcmd_mode_counts_v1';

export function loadModeProgressCounts() {
  try {
    const raw = localStorage.getItem(MODE_COUNTS_STORAGE_KEY);
    if (!raw) return;
    const parsed = JSON.parse(raw);
    if (parsed && typeof parsed === 'object') {
      state.modeProgressCounts = { ...parsed, ...(state.modeProgressCounts || {}) };
    }
  } catch {}
}

export function mergeModeProgressCounts(raw) {
  if (!raw || typeof raw !== 'object') return;
  const next = { ...(state.modeProgressCounts || {}) };
  for (const [mode, val] of Object.entries(raw)) {
    if (!mode) continue;
    if (typeof val === 'number') {
      next[mode] = { active: 0, completed: val, total: val };
    } else if (val && typeof val === 'object') {
      const active = Number(val.active ?? val.activeCount ?? val.activeTasks ?? 0) || 0;
      const completed = Number(val.completed ?? val.completedCount ?? val.completedTasks ?? 0) || 0;
      const failed = Number(val.failed ?? val.failedCount ?? val.failedTasks ?? 0) || 0;
      next[mode] = { active, completed, failed, total: active + completed + failed };
    }
  }
  state.modeProgressCounts = next;
  try { localStorage.setItem(MODE_COUNTS_STORAGE_KEY, JSON.stringify(next)); } catch {}
}

export function recordModeProgressCount(mode, prog) {
  if (!mode || !prog || typeof prog !== 'object') return;
  const active = Array.isArray(prog.activeTasks) ? prog.activeTasks.length : 0;
  const completed = Array.isArray(prog.completedTasks) ? prog.completedTasks.length : 0;
  const failed = Array.isArray(prog.failedTasks) ? prog.failedTasks.length : 0;
  const next = { ...(state.modeProgressCounts || {}) };
  next[mode] = { active, completed, failed, total: active + completed + failed };
  state.modeProgressCounts = next;
  try { localStorage.setItem(MODE_COUNTS_STORAGE_KEY, JSON.stringify(next)); } catch {}
}

export function saveSettingsNow() {
  postHost('saveSettings', { data: state.settings });
}

export function syncMapPrefsFromSettings() {
  if (state.settings.mapLayers && typeof state.settings.mapLayers === 'object') {
    state.mapLayers = { ...DEFAULT_MAP_LAYERS, ...state.settings.mapLayers };
  }
  if (state.settings.lootCategoryFilter && typeof state.settings.lootCategoryFilter === 'object') {
    state.lootCategoryFilter = { ...DEFAULT_LOOT_FILTER, ...state.settings.lootCategoryFilter };
  }
}

export function persistMapLayers() {
  state.settings.mapLayers = { ...state.mapLayers };
  saveSettingsNow();
}

export function persistLootFilter() {
  state.settings.lootCategoryFilter = { ...state.lootCategoryFilter };
  saveSettingsNow();
}

export function mergeScreenSyncState(patch) {
  if (!patch || typeof patch !== 'object') return state.screenSync;
  const prev = state.screenSync || {};
  const prevStats = prev.lastStats || {
    tasksAddedActive: 0,
    tasksCompleted: 0,
    tasksFailed: 0,
    levelChanged: false,
  };
  const nextStats = patch.lastStats && typeof patch.lastStats === 'object'
    ? { ...prevStats, ...patch.lastStats }
    : { ...prevStats };
  const nextLangs = patch.ocrLanguages !== undefined
    ? (Array.isArray(patch.ocrLanguages)
      ? patch.ocrLanguages
      : (typeof patch.ocrLanguages === 'string'
        ? patch.ocrLanguages.split(/[,\s;]+/).filter(Boolean)
        : []))
    : (Array.isArray(prev.ocrLanguages) ? prev.ocrLanguages : []);
  const nextOcrLines = patch.lastOcrLines !== undefined
    ? (Array.isArray(patch.lastOcrLines)
      ? patch.lastOcrLines.slice(0, 15).map((line) => String(line ?? ''))
      : [])
    : (Array.isArray(prev.lastOcrLines) ? prev.lastOcrLines : []);
  state.screenSync = {
    ...prev,
    ...patch,
    ocrLanguages: nextLangs,
    lastOcrLines: nextOcrLines,
    lastStats: nextStats,
  };
  return state.screenSync;
}

export function toast(text, kind = 'info', ms = 3600) {
  if (isOverlayMode) return;
  const root = document.getElementById('toast-root');
  if (!root) return;
  const el = document.createElement('div');
  el.className = `toast ${kind}`;
  el.textContent = text;
  root.appendChild(el);
  setTimeout(() => {
    el.style.opacity = '0';
    el.style.transition = 'opacity 0.2s';
    setTimeout(() => el.remove(), 220);
  }, ms);
}

export function toastAction(text, kind = 'info', ms = 8000, actionLabel = '', onAction = null) {
  if (isOverlayMode) return;
  const root = document.getElementById('toast-root');
  if (!root) return;
  const hasAction = !!(actionLabel && typeof onAction === 'function');
  const el = document.createElement('div');
  el.className = `toast ${kind}${hasAction ? ' has-action' : ''}`;

  const textEl = document.createElement('span');
  textEl.className = 'toast-text';
  textEl.textContent = text;
  el.appendChild(textEl);

  let dismissed = false;
  let timer = null;
  const dismiss = () => {
    if (dismissed) return;
    dismissed = true;
    if (timer) {
      clearTimeout(timer);
      timer = null;
    }
    el.style.opacity = '0';
    el.style.transition = 'opacity 0.2s';
    setTimeout(() => el.remove(), 220);
  };

  if (hasAction) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'toast-action-btn';
    btn.textContent = actionLabel;
    btn.addEventListener('click', () => {
      dismiss();
      onAction();
    });
    el.appendChild(btn);
  }

  root.appendChild(el);
  timer = setTimeout(dismiss, ms);
}

export function copyText(text, okMsg = 'Скопировано!') {
  if (!text) return;
  if (navigator.clipboard && navigator.clipboard.writeText) {
    navigator.clipboard.writeText(text)
      .then(() => toast(okMsg, 'ok', 2200))
      .catch(() => fallbackCopy(text, okMsg));
  } else {
    fallbackCopy(text, okMsg);
  }
}

function fallbackCopy(text, okMsg) {
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.left = '-9999px';
    document.body.appendChild(ta);
    ta.select();
    const ok = document.execCommand('copy');
    ta.remove();
    toast(ok ? okMsg : 'Не удалось скопировать в буфер', ok ? 'ok' : 'warn', 2400);
  } catch {
    toast('Буфер обмена недоступен', 'err', 2400);
  }
}

let audioCtx = null;
export function playRadioPing(freq = 920) {
  if (state.settings.soundPingsEnabled === false) return;
  try {
    const Ctx = window.AudioContext || window.webkitAudioContext;
    if (!Ctx) return;
    if (!audioCtx) audioCtx = new Ctx();
    if (audioCtx.state === 'suspended') audioCtx.resume().catch(() => {});
    const now = audioCtx.currentTime;
    const osc = audioCtx.createOscillator();
    const gain = audioCtx.createGain();
    osc.type = 'triangle';
    osc.frequency.setValueAtTime(freq, now);
    osc.frequency.exponentialRampToValueAtTime(freq * 1.38, now + 0.045);
    osc.frequency.exponentialRampToValueAtTime(freq * 0.85, now + 0.11);
    gain.gain.setValueAtTime(0.001, now);
    gain.gain.exponentialRampToValueAtTime(0.11, now + 0.012);
    gain.gain.exponentialRampToValueAtTime(0.001, now + 0.13);
    osc.connect(gain);
    gain.connect(audioCtx.destination);
    osc.start(now);
    osc.stop(now + 0.14);
  } catch {}
}

export function normalizeProgress(p) {
  const arr = (x) => (Array.isArray(x) ? [...new Set(x.filter((v) => typeof v === 'string'))] : []);
  const obj = (x) => (x && typeof x === 'object' && !Array.isArray(x) ? x : {});
  const markers = Array.isArray(p?.customMarkers)
    ? p.customMarkers.filter((m) => m && typeof m.x === 'number' && typeof m.z === 'number')
    : [];
  const presets = Array.isArray(p?.customPresets)
    ? p.customPresets.filter((pr) => pr && typeof pr.id === 'string' && typeof pr.weaponId === 'string')
    : [];
  return {
    activeTasks: arr(p?.activeTasks),
    completedTasks: arr(p?.completedTasks),
    failedTasks: arr(p?.failedTasks),
    deferredTasks: arr(p?.deferredTasks),
    objectiveCounts: obj(p?.objectiveCounts),
    kappaFound: obj(p?.kappaFound),
    hideoutLevels: obj(p?.hideoutLevels),
    keysOwned: obj(p?.keysOwned),
    customMarkers: markers,
    customPresets: presets,
    seasonPerks: arr(p?.seasonPerks),
    lastSyncLogInfo: typeof p?.lastSyncLogInfo === 'string' ? p.lastSyncLogInfo : '',
  };
}

export function getTaskStatus(taskId) {
  if (state.progress.completedTasks.includes(taskId)) return 'complete';
  if (state.progress.activeTasks.includes(taskId)) return 'active';
  if (state.progress.failedTasks.includes(taskId)) return 'failed';
  return 'none';
}

export function setTaskStatus(taskId, status) {
  const p = state.progress;
  p.activeTasks = p.activeTasks.filter((x) => x !== taskId);
  p.completedTasks = p.completedTasks.filter((x) => x !== taskId);
  p.failedTasks = p.failedTasks.filter((x) => x !== taskId);
  if (status === 'active') {
    p.activeTasks.push(taskId);
    p.deferredTasks = (p.deferredTasks || []).filter((x) => x !== taskId);
  } else if (status === 'complete') {
    p.completedTasks.push(taskId);
    p.deferredTasks = (p.deferredTasks || []).filter((x) => x !== taskId);
  } else if (status === 'failed') {
    p.failedTasks.push(taskId);
  }
  scheduleSaveProgress();
}

export function isTaskDeferred(taskId) {
  return Array.isArray(state.progress.deferredTasks) && state.progress.deferredTasks.includes(taskId);
}

export function toggleTaskDeferred(taskId) {
  if (!Array.isArray(state.progress.deferredTasks)) state.progress.deferredTasks = [];
  const idx = state.progress.deferredTasks.indexOf(taskId);
  let deferred = false;
  if (idx >= 0) {
    state.progress.deferredTasks.splice(idx, 1);
  } else {
    state.progress.deferredTasks.push(taskId);
    deferred = true;
  }
  scheduleSaveProgress();
  return deferred;
}

export function formatRub(val) {
  if (!val || val <= 0) return '—';
  return Math.round(val).toLocaleString('ru-RU') + ' ₽';
}

export function formatDateRu(iso) {
  if (!iso) return 'Ожидание синхронизации';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return 'Неизвестно';
  return d.toLocaleString('ru-RU');
}

export function loadSquadLocal() {
  try {
    const raw = localStorage.getItem('raidcmd_squad');
    if (raw) {
      const parsed = JSON.parse(raw);
      state.squadMembers = Array.isArray(parsed) ? parsed : [];
    }
  } catch { state.squadMembers = []; }
}

export function saveSquadLocal() {
  try { localStorage.setItem('raidcmd_squad', JSON.stringify(state.squadMembers)); } catch {}
}

export function escapeHtml(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

async function fetchJsonSafe(url, fallback) {
  try {
    const r = await fetch(url);
    if (!r.ok) return fallback;
    return await r.json();
  } catch {
    return fallback;
  }
}

export async function loadModeCache(mode) {
  try {
    const [
      meta, maps, tasks, traders, items,
      hideout, weapons, lootTypes,
      ammo, barters, crafts, extras, season,
    ] = await Promise.all([
      fetch(`${CACHE_BASE}/${mode}/meta.json`).then((r) => { if (!r.ok) throw new Error('meta'); return r.json(); }),
      fetch(`${CACHE_BASE}/${mode}/maps.json`).then((r) => { if (!r.ok) throw new Error('maps'); return r.json(); }),
      fetch(`${CACHE_BASE}/${mode}/tasks.json`).then((r) => { if (!r.ok) throw new Error('tasks'); return r.json(); }),
      fetch(`${CACHE_BASE}/${mode}/traders.json`).then((r) => { if (!r.ok) throw new Error('traders'); return r.json(); }),
      fetch(`${CACHE_BASE}/${mode}/items.json`).then((r) => { if (!r.ok) throw new Error('items'); return r.json(); }),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/hideout.json`, []),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/weapons.json`, null),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/loot_types.json`, {}),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/ammo.json`, []),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/barters.json`, []),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/crafts.json`, []),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/extras.json`, { achievements: [], prestige: [] }),
      fetchJsonSafe(`${CACHE_BASE}/${mode}/season.json`, null),
    ]);

    state.meta = meta;
    state.mapsById = maps || {};
    state.mapsByNorm = {};
    for (const m of Object.values(state.mapsById)) {
      if (m && m.normalizedName && !state.mapsByNorm[m.normalizedName]) {
        state.mapsByNorm[m.normalizedName] = m;
      }
    }
    state.tasksById = tasks || {};
    state.tradersById = traders || {};
    state.itemsById = items || {};
    state.hideout = Array.isArray(hideout) ? hideout : [];
    state.weaponsDb = weapons;
    state.lootTypes = lootTypes && typeof lootTypes === 'object' ? lootTypes : {};
    state.ammo = Array.isArray(ammo) ? ammo : [];
    state.barters = Array.isArray(barters) ? barters : [];
    state.crafts = Array.isArray(crafts) ? crafts : [];
    state.extras = extras && typeof extras === 'object'
      ? {
          achievements: Array.isArray(extras.achievements) ? extras.achievements : [],
          prestige: Array.isArray(extras.prestige) ? extras.prestige : [],
        }
      : { achievements: [], prestige: [] };
    state.season = season && typeof season === 'object' && season.id ? season : null;
    state.priceHistoryCache = {};
    state.dataLoaded = true;
    return true;
  } catch (e) {
    console.warn('cache load failed:', e);
    return false;
  }
}

export const NEUTRAL_BG_PRESETS = [
  { hex: '#0a0f0c', name: 'Олива' },
  { hex: '#0c0d0e', name: 'Графит' },
  { hex: '#111315', name: 'Сланец' },
  { hex: '#0f110e', name: 'Тёмный мох' },
  { hex: '#141310', name: 'Хаки' },
  { hex: '#0c1014', name: 'Ночной' },
  { hex: '#161414', name: 'Пепел' },
  { hex: '#181816', name: 'Матовый' },
];

function shiftHex(hex, delta) {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex.trim());
  if (!m) return hex;
  const n = parseInt(m[1], 16);
  const cl = (v) => Math.max(0, Math.min(255, Math.round(v)));
  const r = cl(((n >> 16) & 255) + delta);
  const g = cl(((n >> 8) & 255) + delta);
  const b = cl((n & 255) + delta);
  return `#${r.toString(16).padStart(2, '0')}${g.toString(16).padStart(2, '0')}${b.toString(16).padStart(2, '0')}`;
}

export function applyCustomBgPalette(hex) {
  const root = document.documentElement;
  const props = [
    '--bg', '--bg-elevated', '--panel', '--panel-2', '--panel-3',
    '--line', '--line-strong', '--text', '--text-muted', '--text-dim',
    '--brass', '--brass-strong', '--brass-soft', '--green', '--green-soft',
    '--amber', '--danger', '--danger-soft',
  ];
  if (!hex || !/^#[0-9a-f]{6}$/i.test(hex)) {
    props.forEach((p) => root.style.removeProperty(p));
    root.removeAttribute('data-light-bg');
    return;
  }
  const m = parseInt(hex.slice(1), 16);
  const luma = 0.299 * ((m >> 16) & 255) + 0.587 * ((m >> 8) & 255) + 0.114 * (m & 255);
  const isLight = luma > 110;
  const dir = isLight ? -1 : 1;

  root.style.setProperty('--bg', hex);
  root.style.setProperty('--bg-elevated', shiftHex(hex, dir * 6));
  root.style.setProperty('--panel', shiftHex(hex, dir * 12));
  root.style.setProperty('--panel-2', shiftHex(hex, dir * 19));
  root.style.setProperty('--panel-3', shiftHex(hex, dir * 28));
  root.style.setProperty('--line', shiftHex(hex, dir * 38));
  root.style.setProperty('--line-strong', shiftHex(hex, dir * 56));

  if (isLight) {
    root.setAttribute('data-light-bg', '1');
    root.style.setProperty('--text', '#131915');
    root.style.setProperty('--text-muted', '#334037');
    root.style.setProperty('--text-dim', '#4f5e53');
    root.style.setProperty('--brass', '#7b5f20');
    root.style.setProperty('--brass-strong', '#5e4612');
    root.style.setProperty('--brass-soft', 'rgba(123, 95, 32, 0.14)');
    root.style.setProperty('--green', '#2d6338');
    root.style.setProperty('--green-soft', 'rgba(45, 99, 56, 0.14)');
    root.style.setProperty('--amber', '#8a5210');
    root.style.setProperty('--danger', '#8f3026');
    root.style.setProperty('--danger-soft', 'rgba(143, 48, 38, 0.14)');
  } else {
    root.removeAttribute('data-light-bg');
    ['--text', '--text-muted', '--text-dim', '--brass', '--brass-strong', '--brass-soft', '--green', '--green-soft', '--amber', '--danger', '--danger-soft'].forEach((p) => root.style.removeProperty(p));
  }
}
