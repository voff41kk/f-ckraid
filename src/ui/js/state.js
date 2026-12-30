// Shared reactive state & host bridge (WebView2 <-> C# WPF) — RaidHub v0.11.1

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
  appVersion: '0.11.1',
  settings: {
    gameMode: 'regular',
    uiLayout: 'ios',
    theme: 'untar-winter',
    winterEffectsEnabled: true,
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
    autoShowOverlayInRaid: false,
    autoSyncQuestsFromLogs: true,
    autoScreenSyncEnabled: true,
    screenSyncLevel: true,
    screenSyncQuests: true,
    screenSyncShowToasts: true,
    enableOcrHotkey: true,
    showBossMascot: false,
    bossMascotId: 'tagilla',
    showDancingMascot: false,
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
  hotkeyStatuses: [],
  elevation: { isAdmin: false, eftNeedsAdmin: false },
  dataSyncing: false,
  dataSyncPct: 0,
  dataSyncMsg: '',
  screenSync: {
    enabled: false,
    status: 'disabled',
    reason: '',
    lastScreen: '',
    lastScanUtc: '',
    lastAppliedUtc: '',
    lastSuccessUtc: '',
    lastSuccessMode: '',
    lastSuccessTasksCount: 0,
    lastSuccessLevel: 0,
    lastSuccessSummary: '',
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
  squadPeers: {}, // peerId -> { nickname, map, x, y, z, fx, fz, ts, activeTasks, gear, status, neededItems }
  squadPings: [], // { peerId, nickname, map, x, z, label, ts }
  squadSelf: loadSquadSelfLocal(),
  squadNeedsByItem: {}, // itemId -> [{ peer, reason }]
  newsFeed: null,
  newsLoading: false,
  newsDismissedId: (() => { try { return localStorage.getItem('raidcmd_news_dismissed') || ''; } catch { return ''; } })(),
  activeRaid: null, // { mapNorm, mapName, startedMs, durationMin, warned10, warned3, manual }
  weaponsDb: null,
  lootTypes: {},
  containerImages: {},
  stashGuides: {},
  ammo: [],
  barters: [],
  crafts: [],
  extras: { achievements: [], prestige: [] },
  season: null,
  untarSeasonMeta: null,
  priceHistoryCache: {}, // itemId -> { ok, points, error, ts }
  updateInfo: null,
  updateProgress: null,
  updateBannerDismissed: false,
  overlayClickThrough: false,
  itemSearchQuery: '',
  lootCategoryFilter: { ...DEFAULT_LOOT_FILTER },
  wikiCache: {},
  questGuides: {},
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
    keysPacked: {},
    customMarkers: [],
    customPresets: [],
    raidHistory: [],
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
  const raidHistory = Array.isArray(p?.raidHistory)
    ? p.raidHistory.filter((r) => r && typeof r.id === 'string').slice(0, 100)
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
    keysPacked: obj(p?.keysPacked),
    customMarkers: markers,
    customPresets: presets,
    raidHistory,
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

export function loadSquadSelfLocal() {
  const def = { armband: 'Нет', helmet: '', weapon: '', backpack: 'С рюкзаком', status: 'alive' };
  try {
    const raw = localStorage.getItem('raidcmd_squad_self');
    if (raw) {
      const p = JSON.parse(raw);
      if (p && typeof p === 'object') return { ...def, ...p };
    }
  } catch {}
  return def;
}

export function saveSquadSelfLocal(patch) {
  state.squadSelf = { ...loadSquadSelfLocal(), ...(state.squadSelf || {}), ...(patch || {}) };
  try { localStorage.setItem('raidcmd_squad_self', JSON.stringify(state.squadSelf)); } catch {}
  return state.squadSelf;
}

export function toggleKeyPacked(itemId) {
  if (!state.progress.keysPacked) state.progress.keysPacked = {};
  const next = !state.progress.keysPacked[itemId];
  if (next) state.progress.keysPacked[itemId] = true;
  else delete state.progress.keysPacked[itemId];
  scheduleSaveProgress();
  return next;
}

export function addRaidLogEntry(entry) {
  if (!Array.isArray(state.progress.raidHistory)) state.progress.raidHistory = [];
  const row = {
    id: entry?.id || `r_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`,
    map: String(entry?.map || ''),
    mapName: String(entry?.mapName || entry?.map || ''),
    startedUtc: entry?.startedUtc || new Date().toISOString(),
    endedUtc: entry?.endedUtc || new Date().toISOString(),
    durationSec: Math.max(0, Math.round(Number(entry?.durationSec || 0))),
    outcome: String(entry?.outcome || ''),
    insured: String(entry?.insured || ''),
    insuranceExpiresUtc: String(entry?.insuranceExpiresUtc || ''),
    insuranceClaimed: !!entry?.insuranceClaimed,
    note: String(entry?.note || ''),
  };
  state.progress.raidHistory.unshift(row);
  if (state.progress.raidHistory.length > 100) state.progress.raidHistory.length = 100;
  scheduleSaveProgress();
  return row;
}

export function updateRaidLogEntry(id, patch) {
  const list = state.progress.raidHistory || [];
  const row = list.find((r) => r.id === id);
  if (!row) return null;
  Object.assign(row, patch || {});
  scheduleSaveProgress();
  return row;
}

export function deleteRaidLogEntry(id) {
  if (!Array.isArray(state.progress.raidHistory)) return;
  state.progress.raidHistory = state.progress.raidHistory.filter((r) => r.id !== id);
  scheduleSaveProgress();
}

export function collectMyNeededItemsForSquad(limit = 80) {
  const out = [];
  const seen = new Set();
  const push = (id, r) => {
    if (!id || seen.has(id) || out.length >= limit) return;
    seen.add(id);
    out.push({ id, r: String(r || '').slice(0, 60) });
  };
  const activeSet = new Set(state.progress.activeTasks || []);
  for (const t of Object.values(state.tasksById || {})) {
    if (!activeSet.has(t.id)) continue;
    for (const ob of t.objs || []) {
      const iid = ob.item || ob.items?.[0];
      if (!iid) continue;
      if (ob.fir || /найт|передат|сдат|find|hand over/i.test(ob.desc || '')) {
        push(iid, `Квест: ${t.name}`);
      }
    }
  }
  for (const cid of state.meta?.collectorItems || []) {
    if (!state.progress.kappaFound?.[cid]) push(cid, 'Каппа');
  }
  for (const st of state.hideout || []) {
    const curLv = Number(state.progress.hideoutLevels?.[st.id] || 0);
    const nextLv = (st.levels || []).find((lv) => lv.level === curLv + 1);
    if (!nextLv) continue;
    for (const req of nextLv.items || []) {
      if (req?.item) push(req.item, `${st.name} ур.${nextLv.level}`);
    }
  }
  return out;
}

export function rebuildSquadNeedsIndex() {
  const idx = {};
  const add = (itemId, peerName, reason) => {
    if (!itemId || typeof itemId !== 'string') return;
    if (!idx[itemId]) idx[itemId] = [];
    const txt = `${peerName}: ${reason || 'Нужно'}`.slice(0, 90);
    if (idx[itemId].length < 4 && !idx[itemId].some((x) => x.text === txt)) {
      idx[itemId].push({ peer: peerName, reason: reason || 'Нужно', text: txt });
    }
  };

  for (const peer of Object.values(state.squadPeers || {})) {
    if (!peer) continue;
    const pName = String(peer.nickname || 'Боец').slice(0, 28);
    if (Array.isArray(peer.neededItems)) {
      for (const it of peer.neededItems) {
        if (it && typeof it.id === 'string') add(it.id, pName, it.r || 'Нужно');
      }
    }
    if (Array.isArray(peer.activeTasks)) {
      for (const tid of peer.activeTasks) {
        const t = state.tasksById?.[tid];
        if (!t) continue;
        for (const ob of t.objs || []) {
          const iid = ob.item || ob.items?.[0];
          if (iid && (ob.fir || /найт|передат|сдат|find|hand over/i.test(ob.desc || ''))) {
            add(iid, pName, t.name);
          }
        }
      }
    }
  }

  state.squadNeedsByItem = idx;
  if (!isOverlayMode) {
    const flat = {};
    for (const [iid, arr] of Object.entries(idx)) flat[iid] = arr.map((x) => x.text);
    postHost('syncSquadNeeds', { needs: flat });
  }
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
    state.untarSeasonMeta = null;

    if (mode === 'pvp-season') {
      const supp = await fetchJsonSafe('./data/untar-season.json', null);
      if (supp && typeof supp === 'object') {
        state.untarSeasonMeta = supp.meta || null;
        if (Array.isArray(supp.quests)) {
          const normTitle = (s) => String(s || '').toLowerCase().replace(/[^a-zа-яё0-9]+/gi, ' ').trim();
          const existingNames = new Set();
          const existingWikis = new Set();
          for (const t of Object.values(state.tasksById)) {
            if (!t) continue;
            if (t.name) existingNames.add(normTitle(t.name));
            if (t.enName) existingNames.add(normTitle(t.enName));
            if (t.wiki) existingWikis.add(String(t.wiki).toLowerCase().replace(/\/+$/, ''));
          }
          for (const q of supp.quests) {
            if (!q || !q.id) continue;
            const ruK = normTitle(q.name);
            const enK = normTitle(q.enName);
            const wk = String(q.wiki || '').toLowerCase().replace(/\/+$/, '');
            if ((ruK && existingNames.has(ruK)) || (enK && existingNames.has(enK)) || (wk && existingWikis.has(wk))) {
              continue;
            }
            const mapId = q.mapNorm ? (state.mapsByNorm[q.mapNorm]?.id || '') : '';
            const mapIds = Array.isArray(q.mapsNorm)
              ? q.mapsNorm.map((mn) => state.mapsByNorm[mn]?.id).filter(Boolean)
              : (mapId ? [mapId] : []);
            state.tasksById[q.id] = {
              id: q.id,
              name: q.name,
              enName: q.enName || '',
              trader: q.trader || '5935c25fb3acc3127c3d8cd9',
              minLvl: Number(q.minLvl || 1),
              kappa: !!q.kappa,
              lk: !!q.lk,
              isSeasonQuest: true,
              faction: q.faction || 'Any',
              map: mapId,
              maps: mapIds,
              reqs: Array.isArray(q.reqs) ? q.reqs : [],
              wiki: q.wiki || '',
              xp: Number(q.xp || 0),
              objs: Array.isArray(q.objs) ? q.objs : [],
              rew: Array.isArray(q.rew) ? q.rew : [],
              repRew: Array.isArray(q.repRew) ? q.repRew : [],
            };
          }
        }
      }
    }

    state.priceHistoryCache = {};
    state.dataLoaded = true;
    return true;
  } catch (e) {
    console.warn('cache load failed:', e);
    return false;
  }
}

export const NEUTRAL_BG_PRESETS = [
  { hex: '#070d16', name: 'UNTAR Зима' },
  { hex: '#0a0b0f', name: 'Графит' },
  { hex: '#05070b', name: 'Полночь' },
  { hex: '#111317', name: 'Сланец' },
  { hex: '#12100e', name: 'Тёплый' },
  { hex: '#0e1311', name: 'Шалфей' },
  { hex: '#15141c', name: 'Индиго' },
  { hex: '#f2f2f7', name: 'Светлый' },
  { hex: '#f5f3ee', name: 'Бумага' },
];

function hexToRgb(hex) {
  const m = /^#?([0-9a-f]{6})$/i.exec(String(hex || '').trim());
  if (!m) return null;
  const n = parseInt(m[1], 16);
  return { r: (n >> 16) & 255, g: (n >> 8) & 255, b: n & 255 };
}

function shiftHex(hex, delta) {
  const rgb = hexToRgb(hex);
  if (!rgb) return hex;
  const cl = (v) => Math.max(0, Math.min(255, Math.round(v)));
  const r = cl(rgb.r + delta);
  const g = cl(rgb.g + delta);
  const b = cl(rgb.b + delta);
  return `#${r.toString(16).padStart(2, '0')}${g.toString(16).padStart(2, '0')}${b.toString(16).padStart(2, '0')}`;
}

export function applyCustomBgPalette(hex) {
  const root = document.documentElement;
  const props = [
    '--bg', '--surface', '--surface-2', '--surface-3',
    '--surface-glass', '--surface-glass-strong',
    '--border', '--border-strong',
    '--text', '--text-muted', '--text-dim',
    '--accent', '--accent-strong', '--accent-soft', '--accent-ink',
    '--ok', '--ok-soft', '--warn', '--danger', '--danger-soft', '--info',
    '--bg-elevated', '--panel', '--panel-2', '--panel-3',
    '--line', '--line-strong',
    '--brass', '--brass-strong', '--brass-soft',
    '--green', '--green-soft', '--amber', '--blue',
  ];
  if (!hex || !/^#[0-9a-f]{6}$/i.test(hex)) {
    props.forEach((p) => root.style.removeProperty(p));
    root.removeAttribute('data-light-bg');
    return;
  }
  const rgb = hexToRgb(hex);
  const luma = 0.299 * rgb.r + 0.587 * rgb.g + 0.114 * rgb.b;
  const isLight = luma > 130;

  if (isLight) {
    const surface = '#ffffff';
    const surface2 = shiftHex(hex, -8);
    const surface3 = shiftHex(hex, -17);
    root.setAttribute('data-light-bg', '1');
    root.style.setProperty('--bg', hex);
    root.style.setProperty('--surface', surface);
    root.style.setProperty('--surface-2', surface2);
    root.style.setProperty('--surface-3', surface3);
    root.style.setProperty('--surface-glass', 'rgba(255, 255, 255, 0.78)');
    root.style.setProperty('--surface-glass-strong', 'rgba(255, 255, 255, 0.90)');
    root.style.setProperty('--border', 'rgba(17, 24, 39, 0.10)');
    root.style.setProperty('--border-strong', 'rgba(17, 24, 39, 0.18)');
    root.style.setProperty('--text', '#111318');
    root.style.setProperty('--text-muted', '#434b5c');
    root.style.setProperty('--text-dim', '#5a6375');
    root.style.setProperty('--accent', '#0066cc');
    root.style.setProperty('--accent-strong', '#004ea3');
    root.style.setProperty('--accent-soft', 'rgba(0, 102, 204, 0.12)');
    root.style.setProperty('--accent-ink', '#ffffff');
    root.style.setProperty('--ok', '#1d8338');
    root.style.setProperty('--ok-soft', 'rgba(29, 131, 56, 0.12)');
    root.style.setProperty('--warn', '#a85f00');
    root.style.setProperty('--danger', '#c42b24');
    root.style.setProperty('--danger-soft', 'rgba(196, 43, 36, 0.12)');
    root.style.setProperty('--info', '#006ea8');
    // Compatibility aliases
    root.style.setProperty('--bg-elevated', surface2);
    root.style.setProperty('--panel', surface);
    root.style.setProperty('--panel-2', surface2);
    root.style.setProperty('--panel-3', surface3);
    root.style.setProperty('--line', 'rgba(17, 24, 39, 0.10)');
    root.style.setProperty('--line-strong', 'rgba(17, 24, 39, 0.18)');
    root.style.setProperty('--brass', '#0066cc');
    root.style.setProperty('--brass-strong', '#004ea3');
    root.style.setProperty('--brass-soft', 'rgba(0, 102, 204, 0.12)');
    root.style.setProperty('--green', '#1d8338');
    root.style.setProperty('--green-soft', 'rgba(29, 131, 56, 0.12)');
    root.style.setProperty('--amber', '#a85f00');
    root.style.setProperty('--blue', '#006ea8');
  } else {
    const surface = shiftHex(hex, 11);
    const surface2 = shiftHex(hex, 19);
    const surface3 = shiftHex(hex, 29);
    const glassRgb = hexToRgb(surface) || rgb;
    root.removeAttribute('data-light-bg');
    root.style.setProperty('--bg', hex);
    root.style.setProperty('--surface', surface);
    root.style.setProperty('--surface-2', surface2);
    root.style.setProperty('--surface-3', surface3);
    root.style.setProperty('--surface-glass', `rgba(${glassRgb.r}, ${glassRgb.g}, ${glassRgb.b}, 0.76)`);
    root.style.setProperty('--surface-glass-strong', `rgba(${glassRgb.r}, ${glassRgb.g}, ${glassRgb.b}, 0.88)`);
    root.style.setProperty('--border', 'rgba(255, 255, 255, 0.08)');
    root.style.setProperty('--border-strong', 'rgba(255, 255, 255, 0.16)');
    root.style.setProperty('--bg-elevated', surface);
    root.style.setProperty('--panel', surface);
    root.style.setProperty('--panel-2', surface2);
    root.style.setProperty('--panel-3', surface3);
    root.style.setProperty('--line', 'rgba(255, 255, 255, 0.08)');
    root.style.setProperty('--line-strong', 'rgba(255, 255, 255, 0.16)');
    ['--text', '--text-muted', '--text-dim', '--accent', '--accent-strong', '--accent-soft', '--accent-ink', '--ok', '--ok-soft', '--warn', '--danger', '--danger-soft', '--info', '--brass', '--brass-strong', '--brass-soft', '--green', '--green-soft', '--amber', '--blue'].forEach((p) => root.style.removeProperty(p));
  }
}
