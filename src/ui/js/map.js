import {
  state,
  escapeHtml,
  safeUrl,
  formatRub,
  getTaskStatus,
  setTaskStatus,
  scheduleSaveProgress,
  persistMapLayers,
  persistLootFilter,
  playRadioPing,
  toast,
  postHost,
} from './state.js';
import {
  worldToLatLng,
  createMapCRS,
  getLatLngBounds,
  computeScreenHeadingDeg,
  detectFloorByPos,
  distanceMeters,
} from './coords.js';
import {
  LOOT_CATEGORIES,
  getLootCategory,
  lootIconHtml,
  extractIconHtml,
  BOSS_AVATARS,
  bossIconHtml,
  lockIconHtml,
  switchIconHtml,
  transitIconHtml,
  questIconHtml,
  customFlagIconHtml,
} from './icons.js';

const BOSS_NAMES_RU = {
  bossBully: 'Решала',
  bossKilla: 'Килла',
  bossTagilla: 'Тагилла',
  bossGluhar: 'Глухарь',
  bossKojaniy: 'Штурман',
  bossSanitar: 'Санитар',
  bossBoar: 'Кабан',
  bossZryachiy: 'Зрячий',
  bossKnight: 'Найт (Головорезы)',
  bossKolontay: 'Коллонтай',
  bossPartisan: 'Партизан',
  bossTagillaAgro: 'Тагилла (Лабиринт)',
  bossKillaAgro: 'Килла (Лабиринт)',
  sectantPriest: 'Жрец сектантов',
  exUsec: 'Отступники',
  pmcBot: 'Рейдеры',
  arenaFighterEvent: 'Кровавые гончие',
  crazyAssaultEvent: 'Безумные дикие',
};

export function getBossNameRu(mob) {
  return BOSS_NAMES_RU[mob] || mob;
}

const EXCLUDED_MAP_NORMS = new Set(['night-factory', 'ground-zero-21', 'ground-zero-tutorial', 'the-lab-dark']);

export function getPlayableMaps() {
  return Object.values(state.mapsById)
    .filter((m) => !EXCLUDED_MAP_NORMS.has(m.normalizedName) && state.mapsMeta.some((mm) => mm.normalizedName === m.normalizedName))
    .sort((a, b) => a.name.localeCompare(b.name, 'ru'));
}

export function getMapMeta(normName) {
  const grp = state.mapsMeta.find((g) => g.normalizedName === normName);
  if (!grp || !Array.isArray(grp.maps)) return null;
  return grp.maps.find((m) => m.projection === 'interactive') || grp.maps[0] || null;
}

export function getTasksForMap(mapId, filter = 'active') {
  const mapObj = state.mapsById[mapId];
  const pf = String(state.settings.pmcFaction || '').toUpperCase();
  const completedSet = new Set(state.progress.completedTasks || []);
  const failedSet = new Set(state.progress.failedTasks || []);
  const deferredSet = new Set(state.progress.deferredTasks || []);
  const tasks = Object.values(state.tasksById).filter((t) => {
    const matchMap = t.map === mapId || (Array.isArray(t.maps) && t.maps.includes(mapId)) ||
      (mapObj && mapObj.normalizedName === 'ground-zero' && t.maps?.some((id) => state.mapsById[id]?.normalizedName?.startsWith('ground-zero')));
    if (!matchMap) return false;
    const tf = String(t.faction || '').toUpperCase();
    if ((pf === 'USEC' || pf === 'BEAR') && tf && tf !== 'ANY' && tf !== pf) return false;
    if (filter === 'active') return state.progress.activeTasks.includes(t.id);
    if (filter === 'kappa') return t.kappa && !completedSet.has(t.id) && !failedSet.has(t.id);
    if (filter === 'all') {
      if (completedSet.has(t.id) || failedSet.has(t.id) || deferredSet.has(t.id)) return false;
      return true;
    }
    return true;
  });
  return tasks.sort((a, b) => a.minLvl - b.minLvl || a.name.localeCompare(b.name, 'ru'));
}

export function countActiveTasksByMap() {
  const counts = {};
  for (const map of getPlayableMaps()) counts[map.normalizedName] = 0;
  for (const taskId of state.progress.activeTasks) {
    const t = state.tasksById[taskId];
    if (!t) continue;
    const seen = new Set();
    const mIds = [...(t.maps || [])];
    if (t.map) mIds.push(t.map);
    for (const mid of mIds) {
      const m = state.mapsById[mid];
      if (!m) continue;
      const norm = m.normalizedName === 'night-factory' ? 'factory' :
        m.normalizedName.startsWith('ground-zero') ? 'ground-zero' : m.normalizedName;
      if (!seen.has(norm) && norm in counts) {
        seen.add(norm);
        counts[norm]++;
      }
    }
  }
  return counts;
}

let leafletMap = null;
let currentMeta = null;
let currentMapObj = null;
let baseLayer = null;
let floorOverlayLayer = null;
const svgTextCache = new Map(); // LRU capped at 4 maps
const SVG_CACHE_LIMIT = 4;
let activeFloorIndex = -1; // -1 = base/main, 0..n = effectiveLayers[i]
let effectiveLayers = [];
let preferSvg = false;
let playerMarker = null;
let layerGroups = {};
let rulerActive = false;
let rulerPoints = []; // {x, z, latLng}
let rulerLayer = null;
let resizeObserver = null;
let lootAllFloors = false;
let lastLootRenderStats = { shown: 0, total: 0, clustered: false };
let pingMenuEl = null;
let questsPanelCollapsed = false;

function getAccentPalette() {
  try {
    const cs = getComputedStyle(document.documentElement);
    const accent = cs.getPropertyValue('--accent').trim() || '#5ea0ff';
    const accentStrong = cs.getPropertyValue('--accent-strong').trim() || '#85b8ff';
    const bg = cs.getPropertyValue('--bg').trim() || '#0a0b0f';
    return { accent, accentStrong, bg };
  } catch {
    return { accent: '#5ea0ff', accentStrong: '#85b8ff', bg: '#0a0b0f' };
  }
}

function closeMapPopovers() {
  document.getElementById('map-picker-popover')?.classList.add('hidden');
  document.getElementById('layers-popover')?.classList.add('hidden');
  document.getElementById('btn-map-picker')?.setAttribute('aria-expanded', 'false');
  document.getElementById('btn-layers-popover')?.setAttribute('aria-expanded', 'false');
}

function closePingMenu() {
  if (pingMenuEl) {
    pingMenuEl.remove();
    pingMenuEl = null;
  }
}

export function destroyMap() {
  closePingMenu();
  closeMapPopovers();
  if (resizeObserver) { resizeObserver.disconnect(); resizeObserver = null; }
  if (leafletMap) {
    leafletMap.remove();
    leafletMap = null;
  }
  playerMarker = null;
  baseLayer = null;
  floorOverlayLayer = null;
  layerGroups = {};
  rulerPoints = [];
  rulerLayer = null;
  rulerActive = false;
  effectiveLayers = [];
  activeFloorIndex = -1;
  currentMeta = null;
  currentMapObj = null;
  preferSvg = false;
}

function getDynamicPopupOpts() {
  const topBar = document.querySelector('.map-float-top');
  const topH = topBar ? Math.max(72, Math.round(topBar.getBoundingClientRect().height + 20)) : 72;
  return {
    maxWidth: 296,
    autoPanPaddingTopLeft: [20, topH],
    autoPanPaddingBottomRight: [20, 92],
  };
}

export function renderMapWorkspace(container) {
  const playable = getPlayableMaps();
  if (!playable.some((m) => m.normalizedName === state.selectedMap) && playable.length > 0) {
    state.selectedMap = playable[0].normalizedName;
  }
  const counts = countActiveTasksByMap();
  const { accent } = getAccentPalette();

  container.classList.add('map-mode');
  container.innerHTML = `
    <div class="map-workspace ${questsPanelCollapsed ? 'quests-collapsed' : ''}" id="map-workspace">
      <section class="map-center">
        <div id="leaflet-map"></div>

        <div class="map-float-top">
          <div class="map-float-group">
            <div class="map-popover-anchor">
              <button type="button" class="map-chip map-picker-btn" id="btn-map-picker" aria-haspopup="true" aria-expanded="false" aria-controls="map-picker-popover" title="Выбрать локацию">
                <span id="map-title-chip" class="map-picker-title">—</span>
                <span class="map-picker-chev">▾</span>
              </button>
              <div class="map-picker-popover hidden" id="map-picker-popover" role="dialog" aria-label="Выбор локации">
                <div class="map-popover-head">
                  <span>Локации</span>
                  <span class="mono map-popover-count">${playable.length}</span>
                </div>
                <div class="map-list" id="map-list">
                  ${playable.map((m) => `
                    <button type="button" class="map-btn ${m.normalizedName === state.selectedMap ? 'active' : ''}" data-map="${escapeHtml(m.normalizedName)}">
                      <span>${escapeHtml(m.name)}</span>
                      <span class="cnt">${counts[m.normalizedName] || 0}</span>
                    </button>
                  `).join('')}
                </div>
              </div>
            </div>

            <div class="map-popover-anchor">
              <button type="button" class="map-chip" id="btn-layers-popover" aria-haspopup="true" aria-expanded="false" aria-controls="layers-popover" title="Слои и фильтр лута">
                <span>Слои</span>
                <span class="map-picker-chev">▾</span>
              </button>
              <div class="map-picker-popover layers-popover hidden" id="layers-popover" role="dialog" aria-label="Слои карты">
                <div class="map-popover-head">
                  <span>Слои карты</span>
                </div>
                <div class="layers-box" id="map-layers-box">
                  ${layerBtn('quests', 'Квесты', accent)}
                  ${layerBtn('extracts', 'Выходы', '#34c759')}
                  ${layerBtn('bosses', 'Боссы', '#ff453a')}
                  ${layerBtn('spawns', 'Спавны', '#64748b')}
                  ${layerBtn('locks', 'Ключи', '#a78bfa')}
                  ${layerBtn('switches', 'Рубильн.', '#ff9f0a')}
                  ${layerBtn('transits', 'Переходы', '#38bdf8')}
                  ${layerBtn('hazards', 'Опасные', '#ef4444')}
                  ${layerBtn('loot', 'Ящики', '#d4a373')}
                  ${layerBtn('custom', 'Метки', accent)}
                </div>

                <details class="map-collapse ${state.mapLayers.loot ? '' : 'hidden'}" id="loot-filter-details" open>
                  <summary class="panel-header map-collapse-sum">
                    <span>Фильтр лута</span>
                    <span class="mono" id="loot-limit-badge" style="font-size:11px;color:var(--accent-strong)"></span>
                  </summary>
                  <div class="loot-floor-row">
                    <label style="display:flex;align-items:center;gap:6px;cursor:pointer;font-size:12px;color:var(--text-muted)">
                      <input type="checkbox" id="loot-all-floors" ${lootAllFloors ? 'checked' : ''} style="accent-color:var(--accent)" />
                      <span>Все этажи</span>
                    </label>
                  </div>
                  <div id="loot-filter-wrap" class="loot-filter-box"></div>
                </details>
              </div>
            </div>

            <div class="floor-tabs" id="floor-tabs"></div>
          </div>

          <div class="map-float-group map-float-actions">
            <button type="button" class="map-chip" id="btn-map-style" title="Переключить спутник / векторная схема">Спутник</button>
            <button type="button" class="map-chip" id="btn-ruler" title="Линейка для замера дистанции (в метрах)">Линейка</button>
            <button type="button" class="map-chip" id="btn-center-player" title="Центрировать на последней позиции (F10)">Я на карте</button>
            <button type="button" class="map-chip" id="btn-toggle-overlay-map" title="Открыть мини-карту поверх игры (F8)">Оверлей</button>
            <button type="button" class="map-chip ${questsPanelCollapsed ? '' : 'active'}" id="btn-toggle-quests-panel" title="Показать / скрыть список квестов на карте">Квесты</button>
          </div>
        </div>

        <div class="map-float-bottom">
          <div class="hud-readout" id="map-cursor-readout">
            <span>Курсор: <b>—</b></span>
          </div>
          <div class="hud-readout" id="map-player-readout">
            <span>Позиция: <b>Нет скриншота</b></span>
          </div>
        </div>
      </section>

      <aside class="map-sidebar-right ${questsPanelCollapsed ? 'collapsed' : ''}" id="map-sidebar-right">
        <div class="panel-header">
          <span>Квесты на карте</span>
          <span class="mono" id="mq-count-badge" style="color:var(--text-muted)">0</span>
        </div>
        <div class="map-quests-filter" id="mq-filter">
          <button type="button" data-f="active" class="${state.mapQuestFilter === 'active' ? 'active' : ''}">Активные</button>
          <button type="button" data-f="kappa" class="${state.mapQuestFilter === 'kappa' ? 'active' : ''}">Каппа</button>
          <button type="button" data-f="all" class="${state.mapQuestFilter === 'all' ? 'active' : ''}">Доступные</button>
        </div>
        <div class="map-quests-scroll" id="map-quests-list"></div>
      </aside>
    </div>
  `;

  // Popover toggles (collapsed by default so map gets ~80%+ width!)
  const mapPickerBtn = document.getElementById('btn-map-picker');
  const mapPickerPop = document.getElementById('map-picker-popover');
  const layersBtn = document.getElementById('btn-layers-popover');
  const layersPop = document.getElementById('layers-popover');

  mapPickerBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    const willOpen = mapPickerPop?.classList.contains('hidden');
    closeMapPopovers();
    if (willOpen) {
      mapPickerPop?.classList.remove('hidden');
      mapPickerBtn.setAttribute('aria-expanded', 'true');
    }
  });
  layersBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    const willOpen = layersPop?.classList.contains('hidden');
    closeMapPopovers();
    if (willOpen) {
      layersPop?.classList.remove('hidden');
      layersBtn.setAttribute('aria-expanded', 'true');
    }
  });
  mapPickerPop?.addEventListener('click', (e) => e.stopPropagation());
  layersPop?.addEventListener('click', (e) => e.stopPropagation());

  if (!window.__mapPopoverCloseBound) {
    window.__mapPopoverCloseBound = true;
    document.addEventListener('click', (e) => {
      if (!e.target.closest?.('.map-popover-anchor')) closeMapPopovers();
    });
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') closeMapPopovers();
    });
  }

  // Toggle right quests panel
  document.getElementById('btn-toggle-quests-panel')?.addEventListener('click', () => {
    questsPanelCollapsed = !questsPanelCollapsed;
    document.getElementById('map-workspace')?.classList.toggle('quests-collapsed', questsPanelCollapsed);
    document.getElementById('map-sidebar-right')?.classList.toggle('collapsed', questsPanelCollapsed);
    document.getElementById('btn-toggle-quests-panel')?.classList.toggle('active', !questsPanelCollapsed);
    setTimeout(() => leafletMap?.invalidateSize(), 120);
  });

  // Wire map selector inside popover
  container.querySelectorAll('#map-list .map-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.selectedMap = btn.dataset.map;
      state.focusedTaskId = null;
      container.querySelectorAll('#map-list .map-btn').forEach((b) => b.classList.toggle('active', b === btn));
      closeMapPopovers();
      loadSelectedMap();
    });
  });

  // Wire layer toggles
  container.querySelectorAll('#map-layers-box .layer-toggle').forEach((lbl) => {
    lbl.addEventListener('click', () => {
      const key = lbl.dataset.layer;
      state.mapLayers[key] = !state.mapLayers[key];
      lbl.classList.toggle('on', state.mapLayers[key]);
      persistMapLayers();
      if (key === 'loot') {
        const lfd = document.getElementById('loot-filter-details');
        if (lfd) lfd.classList.toggle('hidden', !state.mapLayers.loot);
        renderLootFilterBar();
      }
      renderOverlays();
    });
  });

  document.getElementById('loot-all-floors')?.addEventListener('change', (e) => {
    lootAllFloors = e.target.checked;
    renderLootLayer();
  });

  // Right quest filters
  container.querySelectorAll('#mq-filter button').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.mapQuestFilter = btn.dataset.f;
      container.querySelectorAll('#mq-filter button').forEach((b) => b.classList.toggle('active', b === btn));
      renderQuestsSidebar();
      renderOverlays();
    });
  });

  // Floating buttons
  document.getElementById('btn-map-style').addEventListener('click', () => {
    if (!currentMeta?.svgPath || !currentMeta?.tilePath) {
      toast('Для этой локации доступен только один вид подложки', 'info');
      return;
    }
    preferSvg = !preferSvg;
    document.getElementById('btn-map-style').textContent = preferSvg ? 'Схема SVG' : 'Спутник';
    applyBaseLayer();
  });

  document.getElementById('btn-ruler').addEventListener('click', () => {
    rulerActive = !rulerActive;
    document.getElementById('btn-ruler').classList.toggle('active', rulerActive);
    if (!rulerActive) clearRuler();
    else toast('Линейка включена: кликайте по карте для замера дистанции (ПКМ — сброс)', 'info', 2500);
  });

  document.getElementById('btn-center-player').addEventListener('click', centerOnPlayer);
  document.getElementById('btn-toggle-overlay-map').addEventListener('click', () => postHost('toggleOverlay'));

  loadSelectedMap();
}

function layerBtn(key, label, color) {
  const on = !!state.mapLayers[key];
  return `
    <label class="layer-toggle ${on ? 'on' : ''}" data-layer="${escapeHtml(key)}">
      <span class="layer-swatch" style="background:${escapeHtml(color)}"></span>
      <span>${escapeHtml(label)}</span>
    </label>`;
}

export function loadSelectedMap() {
  const mapEl = document.getElementById('leaflet-map');
  if (!mapEl) return;

  closePingMenu();
  if (resizeObserver) { resizeObserver.disconnect(); resizeObserver = null; }
  if (leafletMap) {
    leafletMap.remove();
    leafletMap = null;
  }
  playerMarker = null;
  baseLayer = null;
  floorOverlayLayer = null;
  layerGroups = {};
  rulerPoints = [];
  rulerLayer = null;
  effectiveLayers = [];
  activeFloorIndex = -1;
  preferSvg = false;

  currentMapObj = state.mapsByNorm[state.selectedMap] || Object.values(state.mapsById).find((m) => m.normalizedName === state.selectedMap) || null;
  currentMeta = getMapMeta(state.selectedMap);

  // Single source of truth for persisting lastMap & syncing overlay map
  state.settings.lastMap = state.selectedMap;
  postHost('overlayState', { map: state.selectedMap });

  if (!currentMapObj || !currentMeta) {
    mapEl.innerHTML = `<div class="empty-state"><h3>Нет данных для карты</h3><p>Нажмите «База» вверху, чтобы загрузить данные с tarkov.dev.</p></div>`;
    return;
  }

  const crs = createMapCRS(currentMeta);
  const bounds = getLatLngBounds(currentMeta.bounds, currentMeta);

  leafletMap = L.map(mapEl, {
    crs,
    minZoom: Math.max(0, (currentMeta.minZoom ?? 1) - 1),
    maxZoom: (currentMeta.maxZoom ?? 5) + 1,
    zoomControl: false,
    attributionControl: false,
    preferCanvas: true,
  });

  L.control.zoom({ position: 'bottomright' }).addTo(leafletMap);
  leafletMap.fitBounds(bounds, { padding: [20, 20] });

  const titleChip = document.getElementById('map-title-chip');
  if (titleChip) {
    const lvlInfo = currentMapObj.minPlayerLevel ? ` · Ур. ${currentMapObj.minPlayerLevel}+` : '';
    titleChip.textContent = `${currentMapObj.name} · ${currentMapObj.raidDuration || '—'} мин${lvlInfo}`;
    titleChip.title = `${currentMapObj.name} · ${currentMapObj.raidDuration || '—'} мин · ${currentMapObj.players || '—'} ЧВК${lvlInfo}`;
  }

  const styleBtn = document.getElementById('btn-map-style');
  if (styleBtn) {
    styleBtn.textContent = currentMeta.tilePath ? 'Спутник' : 'Схема SVG';
    styleBtn.style.opacity = currentMeta.tilePath && currentMeta.svgPath ? '1' : '0.6';
  }

  buildFloorTabs();
  applyBaseLayer();
  renderLootFilterBar();
  renderOverlays();
  renderQuestsSidebar();

  if (state.lastPosition) {
    updatePlayerMarker(state.lastPosition, false);
  }

  leafletMap.on('zoomend', () => {
    if (state.mapLayers.loot) renderLootLayer();
  });

  leafletMap.on('click', (e) => {
    closePingMenu();
    const w = inverseToWorld(e.latlng, currentMeta);
    if (e.originalEvent?.shiftKey) {
      openQuickPingMenu(e.containerPoint, w.x, w.z);
      return;
    }
    if (!rulerActive) return;
    rulerPoints.push({ x: w.x, z: w.z, latLng: e.latlng });
    drawRuler();
  });

  leafletMap.on('mousemove', (e) => {
    const ro = document.getElementById('map-cursor-readout');
    if (!ro) return;
    const w = inverseToWorld(e.latlng, currentMeta);
    ro.innerHTML = `<span>X: <b>${w.x.toFixed(0)}</b> · Z: <b>${w.z.toFixed(0)}</b></span>`;
  });

  leafletMap.on('contextmenu', async (e) => {
    closePingMenu();
    if (rulerActive) {
      clearRuler();
      return;
    }
    const w = inverseToWorld(e.latlng, currentMeta);
    const label = window.__promptModal
      ? await window.__promptModal('Личная метка на карте', 'Название метки (тайник, ориентир, точка сбора):', 'Тайник / ориентир')
      : null;
    if (label && label.trim()) {
      const { accent } = getAccentPalette();
      state.progress.customMarkers.push({
        id: crypto.randomUUID ? crypto.randomUUID() : String(Date.now()),
        map: state.selectedMap,
        x: Math.round(w.x * 10) / 10,
        z: Math.round(w.z * 10) / 10,
        label: label.trim(),
        color: accent,
      });
      scheduleSaveProgress();
      renderOverlays();
      toast('Метка добавлена', 'ok', 2000);
    }
  });

  leafletMap.on('movestart', closePingMenu);

  resizeObserver = new ResizeObserver(() => {
    if (leafletMap) leafletMap.invalidateSize();
  });
  resizeObserver.observe(mapEl);

  if (state.focusedTaskId) {
    setTimeout(() => focusTaskOnMap(state.focusedTaskId), 150);
  }
}

const PING_TYPES = [
  { label: 'Враг', color: '#ff453a', freq: 1080 },
  { label: 'Босс', color: '#ff9f0a', freq: 720 },
  { label: 'Лут', color: '#5ea0ff', freq: 940 },
  { label: 'Квест', color: '#64d2ff', freq: 860 },
  { label: 'Выход', color: '#34c759', freq: 680 },
  { label: 'Труп', color: '#94a3b8', freq: 560 },
];

function openQuickPingMenu(containerPt, worldX, worldZ) {
  closePingMenu();
  const mapCenter = document.querySelector('.map-center');
  if (!mapCenter) return;

  const menu = document.createElement('div');
  menu.className = 'ping-radial-menu';
  menu.style.left = `${Math.max(8, Math.min(mapCenter.clientWidth - 180, containerPt.x))}px`;
  menu.style.top = `${Math.max(52, Math.min(mapCenter.clientHeight - 160, containerPt.y))}px`;

  menu.innerHTML = PING_TYPES.map((p, i) => {
    const angle = (i / PING_TYPES.length) * Math.PI * 2 - Math.PI / 2;
    const tx = Math.round(Math.cos(angle) * 58);
    const ty = Math.round(Math.sin(angle) * 44);
    return `<button class="ping-radial-btn" data-ping-idx="${i}" style="transform:translate(${tx}px, ${ty}px);border-color:${p.color};color:${p.color}">${escapeHtml(p.label)}</button>`;
  }).join('') + `<div class="ping-radial-core">×</div>`;

  menu.querySelector('.ping-radial-core').addEventListener('click', closePingMenu);
  menu.querySelectorAll('[data-ping-idx]').forEach((btn) => {
    btn.addEventListener('click', (ev) => {
      ev.stopPropagation();
      const pt = PING_TYPES[Number(btn.dataset.pingIdx)];
      closePingMenu();
      playRadioPing(pt.freq);
      if (state.squadLive?.connected) {
        postHost('squadPing', { map: state.selectedMap, x: worldX, z: worldZ, label: pt.label });
      }
      state.squadPings.push({
        peerId: state.squadLive?.peerId || 'self',
        nickname: state.settings.nickname || 'Я',
        map: state.selectedMap,
        x: worldX,
        z: worldZ,
        label: pt.label,
        ts: Date.now(),
      });
      renderSquadLayer();
      toast(state.squadLive?.connected ? `Пинг «${pt.label}» отправлен отряду!` : `Локальный пинг «${pt.label}»`, 'ok', 1800);
    });
  });

  mapCenter.appendChild(menu);
  pingMenuEl = menu;
}

function inverseToWorld(latLng, mapMeta) {
  const rot = (((mapMeta?.coordinateRotation || 0) % 360) + 360) % 360;
  const rx = latLng.lng;
  const rz = latLng.lat;
  if (rot === 90) return { x: rz, z: -rx };
  if (rot === 180) return { x: -rx, z: -rz };
  if (rot === 270) return { x: -rz, z: rx };
  const rad = (-rot * Math.PI) / 180;
  return { x: rx * Math.cos(rad) - rz * Math.sin(rad), z: rx * Math.sin(rad) + rz * Math.cos(rad) };
}

const FLOOR_NAMES_RU = {
  'Main': 'Основной',
  'Ground': 'Основной',
  '1 этаж': '1 этаж',
  '1st Floor': '1 этаж',
  '2nd Floor': '2 этаж',
  '3rd Floor': '3 этаж',
  '4th Floor': '4 этаж',
  '5th Floor': '5 этаж',
  'Underground': 'Подвал',
  'Garage': 'Парковка',
  'Tunnels': 'Тоннели',
  'Bunkers': 'Бункеры',
  'Second Level': '2 уровень',
  'Technical': 'Тех. уровень',
  'Infirmary (0)': 'Лазарет (0)',
  'Helipad (1)': 'Вертолётная (1)',
  'Gym/Canteen (2)': 'Зал/Столовая (2)',
  'Archives (3)': 'Архив (3)',
  'Conference Room (4)': 'Конференц-зал (4)',
  'Cabins (5)': 'Каюты (5)',
  "Officers' Deck (6)": 'Палуба офиц. (6)',
  'Stairs (blocked) (7)': 'Лестница (7)',
  'Bridge (8)': 'Мостик (8)',
  'Bridge Roof (9)': 'Крыша мостика (9)',
  'Engine Room (-3)': 'Машинное (-3)',
  'Fuel Pumps (-2)': 'Топливные (-2)',
  'Storage/Security (-1)': 'Склад/Охрана (-1)',
};

const ALL_SVG_FLOOR_IDS = new Set([
  'Underground_Level', 'Basement',
  'First_Floor', 'Second_Floor', 'Third_Floor', 'Fourth_Floor', 'Fifth_Floor',
]);

export function translateFloorName(name, mapNorm) {
  if (!name) return '';
  if (mapNorm === 'interchange') {
    if (name === '2nd Floor') return '1 этаж ТЦ';
    if (name === '3rd Floor') return '2 этаж ТЦ';
    if (name === 'Garage') return 'Парковка';
  }
  return FLOOR_NAMES_RU[name] || name;
}

function buildEffectiveLayers(meta, mapNorm) {
  const list = [...(meta?.layers || [])];
  if (mapNorm === 'interchange' && !list.some((l) => l.svgLayer === 'Garage')) {
    list.unshift({
      name: 'Garage',
      svgLayer: 'Garage',
      highlightInsideGround: true,
      show: false,
      extents: [{ height: [-20, 21] }],
    });
  }
  if ((mapNorm === 'shoreline' || mapNorm === 'streets-of-tarkov' || mapNorm === 'terminal') &&
      meta?.svgPath && !list.some((l) => l.svgLayer === 'First_Floor')) {
    list.unshift({
      name: '1st Floor',
      svgLayer: 'First_Floor',
      show: false,
    });
  }
  return list;
}

function buildFloorTabs() {
  const wrap = document.getElementById('floor-tabs');
  if (!wrap) return;
  effectiveLayers = buildEffectiveLayers(currentMeta, state.selectedMap);
  if (effectiveLayers.length === 0) {
    wrap.classList.add('hidden');
    return;
  }
  wrap.classList.remove('hidden');
  const mainName = state.selectedMap === 'interchange'
    ? 'Улица / 0 этаж'
    : translateFloorName(currentMeta.layerLabel || 'Основной', state.selectedMap);

  if (effectiveLayers.length > 5) {
    // Compact <select> + ▲/▼ steppers for multi-deck maps like Icebreaker
    wrap.classList.add('select-mode');
    const applyFloorIdx = (nextIdx) => {
      const clamped = Math.max(-1, Math.min(effectiveLayers.length - 1, nextIdx));
      if (clamped === activeFloorIndex) return;
      activeFloorIndex = clamped;
      const sel = wrap.querySelector('#floor-select');
      if (sel) sel.value = String(clamped);
      applyBaseLayer();
      if (state.mapLayers.loot && !lootAllFloors) renderLootLayer();
    };
    wrap.innerHTML = `
      <button type="button" class="floor-step-btn" id="floor-step-down" title="Ниже">▼</button>
      <select class="floor-select" id="floor-select" title="Выбор палубы / этажа">
        <option value="-1" ${activeFloorIndex === -1 ? 'selected' : ''}>${escapeHtml(mainName)}</option>
        ${effectiveLayers.map((ly, idx) => `<option value="${idx}" ${activeFloorIndex === idx ? 'selected' : ''}>${escapeHtml(translateFloorName(ly.name, state.selectedMap))}</option>`).join('')}
      </select>
      <button type="button" class="floor-step-btn" id="floor-step-up" title="Выше">▲</button>`;
    wrap.querySelector('#floor-select')?.addEventListener('change', (e) => {
      activeFloorIndex = Number(e.target.value);
      applyBaseLayer();
      if (state.mapLayers.loot && !lootAllFloors) renderLootLayer();
    });
    wrap.querySelector('#floor-step-down')?.addEventListener('click', () => applyFloorIdx(activeFloorIndex - 1));
    wrap.querySelector('#floor-step-up')?.addEventListener('click', () => applyFloorIdx(activeFloorIndex + 1));
    return;
  }

  wrap.classList.remove('select-mode');
  wrap.innerHTML = `<button data-fl="-1" class="${activeFloorIndex === -1 ? 'active' : ''}">${escapeHtml(mainName)}</button>` +
    effectiveLayers.map((ly, idx) => `<button data-fl="${idx}" class="${activeFloorIndex === idx ? 'active' : ''}">${escapeHtml(translateFloorName(ly.name, state.selectedMap))}</button>`).join('');

  wrap.querySelectorAll('button').forEach((b) => {
    b.addEventListener('click', () => {
      activeFloorIndex = Number(b.dataset.fl);
      wrap.querySelectorAll('button').forEach((x) => x.classList.toggle('active', x === b));
      applyBaseLayer();
      if (state.mapLayers.loot && !lootAllFloors) renderLootLayer();
    });
  });
}

async function fetchSvgText(url) {
  if (svgTextCache.has(url)) {
    const cached = svgTextCache.get(url);
    svgTextCache.delete(url);
    svgTextCache.set(url, cached);
    return cached;
  }
  const r = await fetch(url);
  if (!r.ok) throw new Error(`SVG HTTP ${r.status}`);
  const txt = await r.text();
  svgTextCache.set(url, txt);
  while (svgTextCache.size > SVG_CACHE_LIMIT) {
    const oldestKey = svgTextCache.keys().next().value;
    svgTextCache.delete(oldestKey);
  }
  return txt;
}

function sanitizeSvgTree(svgEl) {
  svgEl.querySelectorAll('script, foreignObject, iframe, object, embed').forEach((el) => el.remove());
  const walk = svgEl.querySelectorAll('*');
  for (const el of walk) {
    for (const attr of Array.from(el.attributes)) {
      const name = attr.name.toLowerCase();
      const val = String(attr.value || '').trim().toLowerCase();
      if (name.startsWith('on')) {
        el.removeAttribute(attr.name);
      } else if ((name === 'href' || name === 'xlink:href' || name === 'src') &&
                 (val.startsWith('javascript:') || val.startsWith('vbscript:') || val.startsWith('data:text/html'))) {
        el.removeAttribute(attr.name);
      }
    }
  }
}

function buildFilteredSvgElement(svgText, baseLayerId, targetLayer, pureSvgMode) {
  const parser = new DOMParser();
  const doc = parser.parseFromString(svgText, 'image/svg+xml');
  const svgEl = doc.documentElement;
  sanitizeSvgTree(svgEl);
  svgEl.setAttribute('preserveAspectRatio', 'none');
  svgEl.classList.add('svg-floor-overlay');

  const targetId = targetLayer?.svgLayer || '';
  const allTopGroups = Array.from(svgEl.children).filter((el) => el.tagName?.toLowerCase() === 'g');

  if (!pureSvgMode && targetId) {
    if (targetLayer.highlightInsideGround) {
      const garageEl = svgEl.querySelector(`#${CSS.escape(targetId)}`);
      if (garageEl) {
        allTopGroups.forEach((g) => { g.style.display = 'none'; });
        const wrapper = document.createElementNS('http://www.w3.org/2000/svg', 'g');
        const cloned = garageEl.cloneNode(true);
        cloned.style.display = '';
        cloned.style.opacity = '0.96';
        const { accentStrong } = getAccentPalette();
        cloned.querySelectorAll('path,rect,polygon').forEach((sh) => {
          sh.style.stroke = accentStrong;
          sh.style.strokeWidth = '1.2';
          sh.style.fill = '#1e2636';
          sh.style.fillOpacity = '0.88';
        });
        wrapper.appendChild(cloned);
        svgEl.appendChild(wrapper);
      }
      return svgEl;
    }

    for (const g of allTopGroups) {
      if (g.id === targetId) {
        g.style.display = '';
        g.style.opacity = '1';
      } else {
        g.style.display = 'none';
      }
    }
    return svgEl;
  }

  for (const g of allTopGroups) {
    const gid = g.id || '';
    if (!gid) continue;
    if (gid === baseLayerId || !ALL_SVG_FLOOR_IDS.has(gid)) {
      g.style.display = '';
      g.style.opacity = targetId && !targetLayer?.highlightInsideGround ? '0.32' : '1';
    } else if (gid === targetId) {
      g.style.display = '';
      g.style.opacity = '1';
    } else {
      g.style.display = 'none';
    }
  }
  if (targetLayer?.highlightInsideGround && targetId) {
    const garageEl = svgEl.querySelector(`#${CSS.escape(targetId)}`);
    if (garageEl) {
      const { accentStrong } = getAccentPalette();
      garageEl.querySelectorAll('path,rect,polygon').forEach((sh) => {
        sh.style.stroke = accentStrong;
        sh.style.strokeWidth = '1.3';
        sh.style.fill = '#232e42';
      });
    }
  }
  return svgEl;
}

let layerRequestSeq = 0;

async function applyBaseLayer() {
  if (!leafletMap || !currentMeta) return;
  const seq = ++layerRequestSeq;

  if (baseLayer) { leafletMap.removeLayer(baseLayer); baseLayer = null; }
  if (floorOverlayLayer) { leafletMap.removeLayer(floorOverlayLayer); floorOverlayLayer = null; }

  const chosenLayer = activeFloorIndex >= 0 ? effectiveLayers[activeFloorIndex] : null;
  const hasMainTile = !!currentMeta.tilePath;
  const svgUrl = currentMeta.svgPath;
  const baseSvgId = currentMeta.svgLayer || 'Ground_Level';

  const isFullDeckMap = state.selectedMap === 'the-lab' || state.selectedMap === 'icebreaker';
  const tileOpts = (opacity = 1) => ({
    tileSize: currentMeta.tileSize || 256,
    minZoom: Math.max(0, (currentMeta.minZoom ?? 1) - 1),
    maxZoom: (currentMeta.maxZoom ?? 5) + 1,
    minNativeZoom: currentMeta.minZoom ?? 1,
    maxNativeZoom: currentMeta.maxZoom ?? 5,
    noWrap: true,
    opacity,
    errorTileUrl: L.Util.emptyImageUrl,
  });

  if (hasMainTile && !preferSvg) {
    if (chosenLayer?.tilePath && isFullDeckMap) {
      baseLayer = L.tileLayer(chosenLayer.tilePath, tileOpts(1)).addTo(leafletMap);
      return;
    }

    baseLayer = L.tileLayer(currentMeta.tilePath, tileOpts(chosenLayer ? 0.42 : 1)).addTo(leafletMap);

    if (chosenLayer?.tilePath) {
      floorOverlayLayer = L.tileLayer(chosenLayer.tilePath, { ...tileOpts(1), zIndex: 250 }).addTo(leafletMap);
      return;
    }

    if (chosenLayer?.svgLayer && svgUrl) {
      try {
        const txt = await fetchSvgText(svgUrl);
        if (seq !== layerRequestSeq || !leafletMap) return;
        const svgEl = buildFilteredSvgElement(txt, baseSvgId, chosenLayer, false);
        const b = getLatLngBounds(currentMeta.svgBounds || currentMeta.bounds, currentMeta);
        floorOverlayLayer = L.svgOverlay(svgEl, b, { interactive: false, opacity: 0.98 }).addTo(leafletMap);
      } catch (e) {
        console.warn('SVG floor overlay failed:', e);
        toast('Не удалось загрузить SVG-слой этажа', 'warn', 2400);
      }
      return;
    }
    return;
  }

  if (svgUrl) {
    try {
      const txt = await fetchSvgText(svgUrl);
      if (seq !== layerRequestSeq || !leafletMap) return;
      const svgEl = buildFilteredSvgElement(txt, baseSvgId, chosenLayer, true);
      const b = getLatLngBounds(currentMeta.svgBounds || currentMeta.bounds, currentMeta);
      baseLayer = L.svgOverlay(svgEl, b, { interactive: false, opacity: 0.98 }).addTo(leafletMap);
    } catch {
      if (seq !== layerRequestSeq || !leafletMap) return;
      const b = getLatLngBounds(currentMeta.svgBounds || currentMeta.bounds, currentMeta);
      baseLayer = L.imageOverlay(svgUrl, b, { opacity: 0.95 }).addTo(leafletMap);
    }
  }
}

function clearLayerGroups() {
  for (const lg of Object.values(layerGroups)) {
    if (leafletMap && leafletMap.hasLayer(lg)) leafletMap.removeLayer(lg);
  }
  layerGroups = {};
}

function makeGroup(name) {
  if (layerGroups[name] && leafletMap?.hasLayer(layerGroups[name])) {
    leafletMap.removeLayer(layerGroups[name]);
  }
  const g = L.layerGroup();
  layerGroups[name] = g;
  g.addTo(leafletMap);
  return g;
}

function renderLootFilterBar() {
  const wrap = document.getElementById('loot-filter-wrap');
  if (!wrap || !currentMapObj) return;
  const counts = {};
  for (const lc of currentMapObj.lootContainers || []) {
    const info = state.lootTypes?.[lc[3]];
    const cat = getLootCategory(info?.norm || '');
    counts[cat.id] = (counts[cat.id] || 0) + 1;
  }
  wrap.innerHTML = LOOT_CATEGORIES
    .filter((c) => (counts[c.id] || 0) > 0)
    .map((c) => `
      <span class="lf-chip ${state.lootCategoryFilter[c.id] ? 'on' : ''}" data-lcat="${escapeHtml(c.id)}">
        <span class="lf-dot" style="background:${escapeHtml(c.color)}"></span>${escapeHtml(c.label)} <b>${counts[c.id]}</b>
      </span>`).join('');
  wrap.querySelectorAll('.lf-chip').forEach((ch) => {
    ch.addEventListener('click', () => {
      const id = ch.dataset.lcat;
      state.lootCategoryFilter[id] = !state.lootCategoryFilter[id];
      ch.classList.toggle('on', state.lootCategoryFilter[id]);
      persistLootFilter();
      renderLootLayer();
    });
  });
}

export function getNearestExtractFor(mapObj, x, z) {
  const exList = mapObj?.extracts || [];
  let best = null;
  let bestDist = Infinity;
  for (const ex of exList) {
    if (!ex.pos) continue;
    const d = distanceMeters(x, z, ex.pos[0], ex.pos[2]);
    if (d < bestDist) { bestDist = d; best = ex; }
  }
  if (!best) return null;
  const dx = best.pos[0] - x;
  const dz = best.pos[2] - z;
  const ang = (Math.atan2(dx, dz) * 180 / Math.PI + 360) % 360;
  const dirs = ['С', 'СВ', 'В', 'ЮВ', 'Ю', 'ЮЗ', 'З', 'СЗ'];
  const dir = dirs[Math.round(ang / 45) % 8];
  return { name: best.name, dist: Math.round(bestDist), dir };
}

function getNearestExtract(x, z) {
  return getNearestExtractFor(currentMapObj, x, z);
}

function keyStatusHtml(keyId) {
  if (!keyId) return '';
  const it = state.itemsById[keyId];
  const owned = !!state.progress.keysOwned?.[keyId];
  const price = it ? (it.p || it.bp || 0) : 0;
  return `
    <label class="key-status-row ${owned ? 'owned' : ''}" data-key-toggle-wrap="${escapeHtml(keyId)}">
      <input type="checkbox" data-toggle-key="${escapeHtml(keyId)}" ${owned ? 'checked' : ''} style="accent-color:var(--brass)" />
      <span>${owned ? '✓ Есть в ключнице' : `✗ Нет${price > 0 ? ` · ~${formatRub(price)}` : ''}`}</span>
    </label>`;
}

function makeWikiPopupHtml(key, title, subtitle, pos, rawKey, kind, fallbackImageUrl = '') {
  const cached = state.wikiCache[key];
  const mapNorm = currentMapObj?.normalizedName || state.selectedMap;
  const safeTitle = escapeHtml(title);
  const safeKey = escapeHtml(key);
  let wrapClass = 'wiki-shot-wrap';
  let shotHtml = `<div class="wiki-shot-status">Загружаю скриншот...</div>`;
  const cachedImg = safeUrl(cached?.imageUrl);
  const fbImg = safeUrl(fallbackImageUrl);
  const cachedPage = safeUrl(cached?.pageUrl);

  if (cachedImg) {
    const u = escapeHtml(cachedImg);
    shotHtml = `<img src="${u}" alt="${safeTitle}" data-lightbox-src="${u}" data-lightbox-title="${safeTitle}" />`;
  } else if (fbImg) {
    const u = escapeHtml(fbImg);
    wrapClass = 'wiki-shot-wrap chibi-mode';
    shotHtml = `<img class="wiki-shot-chibi" src="${u}" alt="${safeTitle}" data-lightbox-src="${u}" data-lightbox-title="${safeTitle}" />`;
  } else if (cached) {
    shotHtml = `<div class="wiki-shot-status">Фото не найдено${cachedPage ? ` · <a href="#" data-external-url="${escapeHtml(cachedPage)}" style="color:var(--brass-strong)">Открыть EFT Wiki</a>` : ''}</div>`;
  }
  const posText = pos ? `<div class="mono" style="font-size:11.5px;color:var(--text-dim);margin-top:2px">X:${pos[0]} Y:${pos[1]} Z:${pos[2]}</div>` : '';
  return `<div style="min-width:248px">
    <div style="font-weight:700;font-size:13px">${safeTitle}</div>
    <div style="color:var(--text-muted);font-size:11.5px">${escapeHtml(subtitle)}</div>
    ${posText}
    <div class="${wrapClass}" id="wiki-slot-${safeKey}">${shotHtml}</div>
    <div style="margin-top:6px;display:flex;justify-content:space-between;align-items:center;gap:8px">
      <button class="btn sm" style="padding:2px 7px;font-size:11.5px" data-attach-poi-key="${safeKey}" data-attach-poi-title="${safeTitle}" data-attach-poi-map="${escapeHtml(mapNorm)}" data-attach-poi-kind="${escapeHtml(kind)}">+ Своё фото</button>
      ${cachedPage ? `<a href="#" data-external-url="${escapeHtml(cachedPage)}" style="font-size:11.5px;color:var(--brass)">EFT Wiki →</a>` : ''}
    </div>
  </div>`;
}

if (!window.__wikiListenerBound) {
  window.__wikiListenerBound = true;
  document.addEventListener('click', (e) => {
    const lb = e.target.closest?.('[data-lightbox-src]');
    if (lb) {
      const u = safeUrl(lb.dataset.lightboxSrc);
      if (u) window.__openLightbox?.(u, lb.dataset.lightboxTitle || '');
      return;
    }
    const ext = e.target.closest?.('[data-external-url]');
    if (ext) {
      e.preventDefault();
      const u = safeUrl(ext.dataset.externalUrl);
      if (u) window.__openExternal?.(u);
      return;
    }
    const att = e.target.closest?.('[data-attach-poi-key]');
    if (att) {
      window.__attachPoiImage?.(att.dataset.attachPoiKey, att.dataset.attachPoiTitle || '', att.dataset.attachPoiMap || '', att.dataset.attachPoiKind || '');
      return;
    }
    const rm = e.target.closest?.('[data-remove-marker]');
    if (rm) {
      const id = rm.dataset.removeMarker;
      state.progress.customMarkers = state.progress.customMarkers.filter((x) => x.id !== id);
      scheduleSaveProgress();
      renderOverlays();
      if (leafletMap) leafletMap.closePopup();
    }
  });
  document.addEventListener('change', (e) => {
    const keyCb = e.target.closest?.('input[data-toggle-key]');
    if (!keyCb) return;
    const kid = keyCb.dataset.toggleKey;
    if (!state.progress.keysOwned || typeof state.progress.keysOwned !== 'object') {
      state.progress.keysOwned = {};
    }
    state.progress.keysOwned[kid] = keyCb.checked;
    scheduleSaveProgress();
    const wrap = keyCb.closest('.key-status-row');
    if (wrap) {
      wrap.classList.toggle('owned', keyCb.checked);
      const span = wrap.querySelector('span');
      const it = state.itemsById[kid];
      const price = it ? (it.p || it.bp || 0) : 0;
      if (span) span.textContent = keyCb.checked ? '✓ Есть в ключнице' : `✗ Нет${price > 0 ? ` · ~${formatRub(price)}` : ''}`;
    }
  });
  window.addEventListener('raidcmd:wikiImage', (e) => {
    const res = e.detail;
    if (!res?.key) return;
    const slot = document.getElementById(`wiki-slot-${res.key}`);
    if (!slot) return;
    const imgUrl = safeUrl(res.imageUrl);
    const pageUrl = safeUrl(res.pageUrl);
    if (imgUrl) {
      const u = escapeHtml(imgUrl);
      const safeTitle = escapeHtml(res.title || '');
      slot.className = 'wiki-shot-wrap';
      slot.innerHTML = `<img src="${u}" alt="${safeTitle}" data-lightbox-src="${u}" data-lightbox-title="${safeTitle}" />`;
    } else {
      slot.innerHTML = `<div class="wiki-shot-status">Фото не найдено${pageUrl ? ` · <a href="#" data-external-url="${escapeHtml(pageUrl)}" style="color:var(--brass-strong)">Открыть EFT Wiki</a>` : ''}</div>`;
    }
  });
}

function renderLootLayer() {
  if (!leafletMap || !currentMapObj || !currentMeta) return;
  if (layerGroups.loot && leafletMap.hasLayer(layerGroups.loot)) {
    leafletMap.removeLayer(layerGroups.loot);
    delete layerGroups.loot;
  }
  const badge = document.getElementById('loot-limit-badge');
  if (!state.mapLayers.loot || !Array.isArray(currentMapObj.lootContainers)) {
    if (badge) badge.textContent = '';
    return;
  }

  const g = makeGroup('loot');
  const iconCache = {};
  const zoom = leafletMap.getZoom();
  const baseMaxZoom = currentMeta.maxZoom ?? 5;
  const doCluster = zoom < baseMaxZoom - 0.5;
  const activeLayer = activeFloorIndex >= 0 ? effectiveLayers[activeFloorIndex] : null;
  const baseFloorLabel = currentMeta.layerLabel || 'Основной';
  const filterByFloor = !lootAllFloors && effectiveLayers.length > 0;

  const eligible = [];
  for (const lc of currentMapObj.lootContainers) {
    const info = state.lootTypes?.[lc[3]];
    const norm = info?.norm || 'wooden-crate';
    const nameRu = info?.name || 'Контейнер';
    const cat = getLootCategory(norm);
    if (!state.lootCategoryFilter[cat.id]) continue;

    let flRaw = '';
    if (effectiveLayers.length > 0) {
      flRaw = detectFloorByPos(lc[0], lc[1], lc[2], currentMeta, effectiveLayers);
      if (filterByFloor) {
        if (activeLayer) {
          if (flRaw && flRaw !== activeLayer.name) continue;
        } else {
          // On base layer, hide upper/underground containers with explicit extents match
          if (flRaw && flRaw !== baseFloorLabel && effectiveLayers.some((l) => l.name === flRaw && Array.isArray(l.extents))) {
            continue;
          }
        }
      }
    }
    eligible.push({ lc, info, norm, nameRu, cat, flRaw });
  }

  const HARD_CAP = 650;
  let shownSingle = 0;

  const addSingleLoot = (item) => {
    const { lc, norm, nameRu, cat, flRaw } = item;
    if (!iconCache[norm]) {
      iconCache[norm] = L.divIcon({
        className: '',
        html: lootIconHtml(norm),
        iconSize: [19, 19],
        iconAnchor: [9.5, 9.5],
      });
    }
    const ll = worldToLatLng(lc[0], lc[2], currentMeta);
    const localContainerImg = safeUrl(state.containerImages?.[norm] || '');
    const spotKey = `loot_${currentMapObj.normalizedName}_${Math.round(lc[0])}_${Math.round(lc[2])}`;
    const stashGuide = safeUrl(state.stashGuides?.[currentMapObj.normalizedName] || '');
    const flLabel = flRaw ? translateFloorName(flRaw, currentMapObj.normalizedName) : '';
    const mk = L.marker(ll, { icon: iconCache[norm] }).addTo(g);
    mk.bindTooltip(`${escapeHtml(nameRu)}${flLabel ? ` · ${escapeHtml(flLabel)}` : ''}`, { direction: 'top', offset: [0, -10], opacity: 0.92 });
    mk.bindPopup(() => {
      const custom = safeUrl(state.wikiCache[spotKey]?.imageUrl || '');
      const near = getNearestExtract(lc[0], lc[2]);
      const safeName = escapeHtml(nameRu);
      const safeSpot = escapeHtml(spotKey);
      const safeMapNorm = escapeHtml(currentMapObj.normalizedName);
      const typeThumb = localContainerImg
        ? `<img class="loot-type-thumb" src="${escapeHtml(localContainerImg)}" alt="${safeName}" title="Внешний вид типа контейнера (клик — крупно)" data-lightbox-src="${escapeHtml(localContainerImg)}" data-lightbox-title="${safeName} (тип)" />`
        : '';
      const customBlock = custom
        ? `<div class="wiki-shot-wrap" id="wiki-slot-${safeSpot}"><img src="${escapeHtml(custom)}" alt="${safeName}" data-lightbox-src="${escapeHtml(custom)}" data-lightbox-title="${safeName}" /></div>`
        : `<div id="wiki-slot-${safeSpot}"></div>`;
      return `<div style="min-width:225px">
        <div class="loot-head-row">
          ${typeThumb}
          <div>
            <div style="font-weight:700;font-size:13px">${safeName}</div>
            <div style="color:var(--text-muted);font-size:11px">${escapeHtml(cat.label)}${flLabel ? ` · ${escapeHtml(flLabel)}` : ''}</div>
            <div class="mono" style="font-size:11.5px;color:var(--text-dim)">X:${lc[0]} Y:${lc[1]} Z:${lc[2]}</div>
          </div>
        </div>
        ${near ? `<div class="nearest-ex-line">↳ Выход рядом: <b>${escapeHtml(near.name)}</b> · ${near.dist} м (${escapeHtml(near.dir)})</div>` : ''}
        ${customBlock}
        <div style="margin-top:6px;display:flex;gap:5px;flex-wrap:wrap">
          <button class="btn sm" style="padding:2px 7px;font-size:11.5px" data-attach-poi-key="${safeSpot}" data-attach-poi-title="${safeName}" data-attach-poi-map="${safeMapNorm}" data-attach-poi-kind="loot">+ Своё фото точки</button>
          ${stashGuide && cat.id === 'stash' ? `<button class="btn sm primary" style="padding:2px 7px;font-size:11.5px" data-lightbox-src="${escapeHtml(stashGuide)}" data-lightbox-title="Фото-карта тайников: ${escapeHtml(currentMapObj.name)}">Фото-карта тайников</button>` : ''}
        </div>
      </div>`;
    }, getDynamicPopupOpts());
  };

  if (doCluster && eligible.length > 45) {
    const cellSize = 56;
    const buckets = new Map();
    for (const item of eligible) {
      const ll = worldToLatLng(item.lc[0], item.lc[2], currentMeta);
      const pt = leafletMap.project(ll, zoom);
      const gx = Math.floor(pt.x / cellSize);
      const gy = Math.floor(pt.y / cellSize);
      const bKey = `${gx}_${gy}`;
      let arr = buckets.get(bKey);
      if (!arr) { arr = []; buckets.set(bKey, arr); }
      arr.push({ item, ll });
    }
    for (const arr of buckets.values()) {
      if (arr.length === 1) {
        addSingleLoot(arr[0].item);
        shownSingle++;
      } else {
        const avgLat = arr.reduce((s, x) => s + x.ll.lat, 0) / arr.length;
        const avgLng = arr.reduce((s, x) => s + x.ll.lng, 0) / arr.length;
        const center = L.latLng(avgLat, avgLng);
        const cnt = arr.length;
        const size = cnt >= 20 ? 34 : cnt >= 8 ? 30 : 26;
        const mk = L.marker(center, {
          icon: L.divIcon({
            className: '',
            html: `<div class="loot-cluster-pin" style="width:${size}px;height:${size}px">${cnt}</div>`,
            iconSize: [size, size],
            iconAnchor: [size / 2, size / 2],
          }),
          zIndexOffset: 220,
        }).addTo(g);
        mk.bindTooltip(`${cnt} ящ. (клик — приблизить)`, { direction: 'top', offset: [0, -14] });
        mk.on('click', () => {
          leafletMap.setView(center, Math.min(leafletMap.getMaxZoom(), zoom + 1.5), { animate: true });
        });
        shownSingle += cnt;
      }
    }
    lastLootRenderStats = { shown: eligible.length, total: eligible.length, clustered: true };
    if (badge) badge.textContent = `${eligible.length} (кластеры)`;
  } else {
    for (const item of eligible) {
      if (++shownSingle > HARD_CAP) break;
      addSingleLoot(item);
    }
    const capped = Math.min(shownSingle, HARD_CAP);
    lastLootRenderStats = { shown: capped, total: eligible.length, clustered: false };
    if (badge) {
      badge.textContent = eligible.length > HARD_CAP
        ? `${HARD_CAP}/${eligible.length} (приблизьте)`
        : `${eligible.length}`;
    }
  }
}

export function renderOverlays() {
  if (!leafletMap || !currentMapObj || !currentMeta) return;
  clearLayerGroups();

  const popOpts = getDynamicPopupOpts();

  // Extracts
  if (state.mapLayers.extracts && Array.isArray(currentMapObj.extracts)) {
    const g = makeGroup('extracts');
    for (const ex of currentMapObj.extracts) {
      if (!ex.pos) continue;
      const ll = worldToLatLng(ex.pos[0], ex.pos[2], currentMeta);
      const role = ex.faction === 'scav' ? 'Выход · Дикий' : ex.faction === 'shared' ? 'Совместный выход' : 'Выход · ЧВК';
      const wKey = `ex_${currentMapObj.normalizedName}_${ex.id}`;
      const mk = L.marker(ll, {
        icon: L.divIcon({
          className: '',
          html: extractIconHtml(ex.faction),
          iconSize: [23, 23],
          iconAnchor: [11.5, 11.5],
        }),
      }).addTo(g);
      mk.bindTooltip(`${escapeHtml(ex.name)} (${ex.faction === 'scav' ? 'Дикий' : ex.faction === 'shared' ? 'Совм.' : 'ЧВК'})`, { direction: 'top', offset: [0, -12], opacity: 0.94 });
      mk.bindPopup(() => {
        if (!state.wikiCache[wKey]) {
          postHost('fetchWikiImage', { key: wKey, name: ex.name, rawKey: ex.key || '', map: currentMapObj.normalizedName, kind: 'extract' });
        }
        return makeWikiPopupHtml(wKey, ex.name, role, ex.pos, ex.key || '', 'extract');
      }, popOpts);
    }
  }

  // Spawns
  if (state.mapLayers.spawns && Array.isArray(currentMapObj.spawns)) {
    const g = makeGroup('spawns');
    for (const sp of currentMapObj.spawns) {
      if (!sp.pos) continue;
      const ll = worldToLatLng(sp.pos[0], sp.pos[2], currentMeta);
      const label = (sp.categories || []).join(', ') || 'ЧВК';
      L.marker(ll, {
        icon: L.divIcon({
          className: '',
          html: `<div class="spawn-pin"><svg viewBox="0 0 12 12" width="10" height="10"><circle cx="6" cy="6" r="4" fill="#3a6073" stroke="#9ad0eb" stroke-width="1.5"/></svg></div>`,
          iconSize: [10, 10],
          iconAnchor: [5, 5],
        }),
      })
        .bindTooltip(`Спавн: ${escapeHtml(label)}`, { direction: 'top', offset: [0, -6] })
        .bindPopup(`<b>Точка спавна</b><br>${escapeHtml(label)}`)
        .addTo(g);
    }
  }

  // Bosses
  if (state.mapLayers.bosses && Array.isArray(currentMapObj.bosses)) {
    const g = makeGroup('bosses');
    for (const b of currentMapObj.bosses) {
      const pct = Math.round((b.spawnChance || 0) * 100);
      const bName = getBossNameRu(b.mob);
      const localAvatar = BOSS_AVATARS[b.mob] || '';
      for (const loc of b.locations || []) {
        const pts = loc.positions || [];
        if (pts.length === 0) continue;
        const p = pts[0];
        const ll = worldToLatLng(p[0], p[2], currentMeta);
        const wKey = `boss_${b.mob}`;
        const mk = L.marker(ll, {
          icon: L.divIcon({
            className: '',
            html: bossIconHtml(b.mob),
            iconSize: [30, 30],
            iconAnchor: [15, 15],
          }),
          zIndexOffset: 450,
        }).addTo(g);
        mk.bindTooltip(`${escapeHtml(bName)} · ${escapeHtml(String(pct))}%`, { direction: 'top', offset: [0, -15], opacity: 0.94 });
        mk.bindPopup(() => {
          if (!localAvatar && !state.wikiCache[wKey]) {
            postHost('fetchWikiImage', { key: wKey, name: bName, rawKey: '', map: currentMapObj.normalizedName, kind: 'boss' });
          }
          return makeWikiPopupHtml(wKey, bName, `Босс · шанс спавна ${pct}% · ${loc.name || '—'}`, p, '', 'boss', localAvatar);
        }, popOpts);
      }
    }
  }

  // Locks / Keys
  if (state.mapLayers.locks && Array.isArray(currentMapObj.locks)) {
    const g = makeGroup('locks');
    for (const lk of currentMapObj.locks) {
      if (!lk.pos) continue;
      const item = state.itemsById[lk.key];
      const keyName = item?.n || lk.key || 'Ключ';
      const ll = worldToLatLng(lk.pos[0], lk.pos[2], currentMeta);
      const safeIc = safeUrl(item?.ic || '');
      const imgHtml = safeIc
        ? `<img src="${escapeHtml(safeIc)}" style="width:40px;height:40px;object-fit:contain;float:left;margin-right:8px;background:var(--bg-elevated);border-radius:4px;border:1px solid var(--line)" />`
        : '';
      const owned = !!state.progress.keysOwned?.[lk.key];
      L.marker(ll, {
        icon: L.divIcon({
          className: '',
          html: lockIconHtml(),
          iconSize: [20, 20],
          iconAnchor: [10, 10],
        }),
      })
        .bindTooltip(`🔑 ${escapeHtml(keyName)}${owned ? ' ✓' : ''}`, { direction: 'top', offset: [0, -10] })
        .bindPopup(`<div style="min-width:205px">
          ${imgHtml}
          <b>${escapeHtml(keyName)}</b><br>
          ${lk.power ? '<span style="color:var(--amber)">⚡ Требуется питание</span><br>' : ''}
          ${item?.p ? `<span class="mono" style="color:var(--brass-strong)">${formatRub(item.p)}</span>` : ''}
          <div style="clear:both"></div>
          ${keyStatusHtml(lk.key)}
        </div>`, popOpts)
        .addTo(g);
    }
  }

  // Switches
  if (state.mapLayers.switches && Array.isArray(currentMapObj.switches)) {
    const g = makeGroup('switches');
    for (const sw of currentMapObj.switches) {
      if (!sw.pos) continue;
      const ll = worldToLatLng(sw.pos[0], sw.pos[2], currentMeta);
      const swName = sw.name || 'Активатор';
      L.marker(ll, {
        icon: L.divIcon({
          className: '',
          html: switchIconHtml(),
          iconSize: [20, 20],
          iconAnchor: [10, 10],
        }),
      })
        .bindTooltip(`⚡ ${escapeHtml(swName)}`, { direction: 'top', offset: [0, -10] })
        .bindPopup(`<b>Рубильник</b><br>${escapeHtml(swName)}`)
        .addTo(g);
    }
  }

  // Transits
  if (state.mapLayers.transits && Array.isArray(currentMapObj.transits)) {
    const g = makeGroup('transits');
    for (const tr of currentMapObj.transits) {
      if (!tr.pos) continue;
      const ll = worldToLatLng(tr.pos[0], tr.pos[2], currentMeta);
      const toName = tr.to && state.mapsById[tr.to] ? state.mapsById[tr.to].name : '';
      L.marker(ll, {
        icon: L.divIcon({
          className: '',
          html: transitIconHtml(),
          iconSize: [21, 21],
          iconAnchor: [10.5, 10.5],
        }),
      })
        .bindTooltip(`⇄ Переход${toName ? ` → ${escapeHtml(toName)}` : ''}`, { direction: 'top', offset: [0, -10] })
        .bindPopup(`<b>Переход${toName ? ` → ${escapeHtml(toName)}` : ''}</b><br>${escapeHtml(tr.name || '')}`)
        .addTo(g);
    }
  }

  // Hazards
  if (state.mapLayers.hazards && Array.isArray(currentMapObj.hazards)) {
    const g = makeGroup('hazards');
    for (const hz of currentMapObj.hazards) {
      if (Array.isArray(hz.outline) && hz.outline.length >= 3) {
        const poly = hz.outline.map((pt) => worldToLatLng(pt[0], pt[1], currentMeta));
        L.polygon(poly, {
          color: '#d94848',
          fillColor: '#d94848',
          fillOpacity: 0.25,
          weight: 1.5,
          dashArray: '4 3',
        }).bindPopup(`<b>Опасная зона</b><br>${escapeHtml(hz.type || 'Мины / снайпер')}`).addTo(g);
      } else if (hz.pos) {
        const ll = worldToLatLng(hz.pos[0], hz.pos[2], currentMeta);
        L.circleMarker(ll, { radius: 6, color: '#d94848', fillColor: '#d94848', fillOpacity: 0.45 })
          .bindPopup(`<b>Опасная зона</b><br>${escapeHtml(hz.type || '')}`).addTo(g);
      }
    }
  }

  // Loot containers (with floor filter + clustering)
  renderLootLayer();

  // Active/filtered Quest Markers & Zones
  if (state.mapLayers.quests) {
    const g = makeGroup('quests');
    const { accent, accentStrong } = getAccentPalette();
    const tasks = getTasksForMap(currentMapObj.id, state.mapQuestFilter);
    for (const t of tasks) {
      const trader = state.tradersById[t.trader]?.name || 'Торговец';
      const isFocused = state.focusedTaskId === t.id;
      for (const ob of t.objs || []) {
        for (const z of ob.zones || []) {
          if (z.map && z.map !== currentMapObj.id && state.mapsById[z.map]?.normalizedName !== currentMapObj.normalizedName) continue;
          if (Array.isArray(z.outline) && z.outline.length >= 3) {
            const poly = z.outline.map((pt) => worldToLatLng(pt[0], pt[1], currentMeta));
            L.polygon(poly, {
              color: isFocused ? accentStrong : accent,
              fillColor: isFocused ? accentStrong : accent,
              fillOpacity: isFocused ? 0.3 : 0.16,
              weight: isFocused ? 2.5 : 1.5,
            }).bindPopup(() => buildQuestPopup(t, ob, trader), popOpts).addTo(g);
          }
          if (z.pos) {
            const ll = worldToLatLng(z.pos[0], z.pos[2], currentMeta);
            addQuestPin(g, ll, t, ob, trader, isFocused);
          }
        }
        for (const pl of ob.possible || []) {
          if (pl.map && pl.map !== currentMapObj.id && state.mapsById[pl.map]?.normalizedName !== currentMapObj.normalizedName) continue;
          for (const pt of pl.positions || []) {
            const ll = worldToLatLng(pt[0], pt[2], currentMeta);
            addQuestPin(g, ll, t, ob, trader, isFocused);
          }
        }
      }
    }
  }

  // Custom markers
  if (state.mapLayers.custom) {
    const g = makeGroup('custom');
    for (const cm of state.progress.customMarkers.filter((x) => x.map === state.selectedMap)) {
      const ll = worldToLatLng(cm.x, cm.z, currentMeta);
      const safeId = escapeHtml(cm.id);
      const { accent } = getAccentPalette();
      L.marker(ll, {
        icon: L.divIcon({
          className: '',
          html: customFlagIconHtml(cm.color || accent),
          iconSize: [21, 21],
          iconAnchor: [10.5, 10.5],
        }),
      })
        .bindTooltip(escapeHtml(cm.label || 'Метка'), { direction: 'top', offset: [0, -10] })
        .bindPopup(`<b>${escapeHtml(cm.label)}</b><br><button class="btn sm danger" style="margin-top:6px" data-remove-marker="${safeId}">Удалить</button>`)
        .addTo(g);
    }
  }

  renderSquadLayer();
}

export function renderSquadLayer() {
  if (!leafletMap || !currentMeta) return;
  if (layerGroups.squad && leafletMap.hasLayer(layerGroups.squad)) {
    leafletMap.removeLayer(layerGroups.squad);
    delete layerGroups.squad;
  }
  const g = makeGroup('squad');
  const now = Date.now();

  for (const [peerId, peer] of Object.entries(state.squadPeers || {})) {
    if (!peer || peer.map !== state.selectedMap || typeof peer.x !== 'number') continue;
    const ll = worldToLatLng(peer.x, peer.z, currentMeta);
    const angle = computeScreenHeadingDeg(leafletMap, peer.x, peer.z, peer.fx ?? 0, peer.fz ?? 1, currentMeta);
    L.marker(ll, {
      zIndexOffset: 900,
      icon: L.divIcon({
        className: '',
        html: `<div class="mk-player-wrap">
          <svg class="mk-player-cone" style="transform:rotate(${angle}deg)" viewBox="0 0 64 64">
            <path d="M32,32 L60,18 A30,30 0 0,1 60,46 Z" fill="rgba(108,194,232,0.38)" />
          </svg>
          <div style="position:absolute;left:25px;top:25px;width:14px;height:14px;border-radius:50%;background:#59b8e6;border:2px solid #fff;box-shadow:0 0 12px #59b8e6;"></div>
          <div style="position:absolute;left:50%;top:42px;transform:translateX(-50%);white-space:nowrap;font-size:11.5px;background:color-mix(in srgb, var(--bg) 88%, transparent);border:1px solid #59b8e6;color:#bde6f7;padding:1px 5px;border-radius:3px;">${escapeHtml(peer.nickname || peerId)}</div>
        </div>`,
        iconSize: [64, 64],
        iconAnchor: [32, 32],
      }),
    }).bindPopup(`<b>${escapeHtml(peer.nickname || 'Союзник')}</b><br>X:${peer.x.toFixed(0)} Z:${peer.z.toFixed(0)} Y:${(peer.y || 0).toFixed(1)}`).addTo(g);
  }

  state.squadPings = (state.squadPings || []).filter((p) => now - (p.ts || 0) < 15000);
  for (const ping of state.squadPings) {
    if (ping.map !== state.selectedMap) continue;
    const ll = worldToLatLng(ping.x, ping.z, currentMeta);
    L.marker(ll, {
      interactive: false,
      zIndexOffset: 950,
      icon: L.divIcon({
        className: '',
        html: `<div style="position:relative;display:flex;align-items:center;justify-content:center;width:24px;height:24px">
          <div class="sq-ping-ring"></div>
          <div style="position:absolute;top:-16px;white-space:nowrap;font-size:11.5px;font-weight:700;color:var(--brass-strong);text-shadow:0 1px 4px #000">${escapeHtml(ping.nickname || '')}: ${escapeHtml(ping.label || '!')}</div>
        </div>`,
        iconSize: [24, 24],
        iconAnchor: [12, 12],
      }),
    }).addTo(g);
  }
}

function addQuestPin(group, ll, task, ob, trader, focused) {
  const size = focused ? 28 : 22;
  const mk = L.marker(ll, {
    icon: L.divIcon({
      className: '',
      html: questIconHtml(focused),
      iconSize: [size, size],
      iconAnchor: [size / 2, size / 2],
    }),
    zIndexOffset: focused ? 600 : 250,
  }).addTo(group);
  mk.bindTooltip(`${escapeHtml(task.name)}: ${escapeHtml(ob.desc || '')}`, { direction: 'top', offset: [0, -12], opacity: 0.94 });
  mk.bindPopup(() => {
    const wKey = `q_${task.id}`;
    if (!state.wikiCache[wKey] && task.wiki) {
      postHost('fetchWikiImage', { key: wKey, name: task.name, rawKey: task.wiki, map: currentMapObj.normalizedName, kind: 'quest' });
    }
    return buildQuestPopup(task, ob, trader, wKey);
  }, getDynamicPopupOpts());
}

function buildQuestPopup(task, ob, trader, wKey = '') {
  const keyRows = [];
  for (const grp of ob.keys || []) {
    for (const kid of grp) {
      const kName = state.itemsById[kid]?.n || kid;
      keyRows.push(`<div style="margin-top:4px"><span style="font-size:11px;color:#d6b8ff">🔑 ${escapeHtml(kName)}</span>${keyStatusHtml(kid)}</div>`);
    }
  }
  const cached = wKey ? state.wikiCache[wKey] : null;
  const safeWiki = safeUrl(task.wiki || '');
  const safeCachedImg = safeUrl(cached?.imageUrl || '');
  const safeCachedPage = safeUrl(cached?.pageUrl || safeWiki);
  const safeKey = escapeHtml(wKey);
  const safeTaskName = escapeHtml(task.name);

  const shotHtml = wKey
    ? (cached
        ? (safeCachedImg
            ? `<div class="wiki-shot-wrap" id="wiki-slot-${safeKey}"><img src="${escapeHtml(safeCachedImg)}" alt="${safeTaskName}" data-lightbox-src="${escapeHtml(safeCachedImg)}" data-lightbox-title="${safeTaskName}" /></div>`
            : `<div class="wiki-shot-wrap" id="wiki-slot-${safeKey}"><div class="wiki-shot-status">Нет фото${safeCachedPage ? ` · <a href="#" data-external-url="${escapeHtml(safeCachedPage)}" style="color:var(--brass-strong)">Открыть Wiki</a>` : ''}</div></div>`)
        : `<div class="wiki-shot-wrap" id="wiki-slot-${safeKey}"><div class="wiki-shot-status">Загружаю скрин с Wiki...</div></div>`)
    : '';
  return `
    <div style="min-width:240px">
      <div style="font-size:11.5px;font-weight:600;color:var(--accent-strong)">${escapeHtml(trader)}${task.kappa ? ' · Каппа' : ''}${task.lk ? ' · Смотритель' : ''}</div>
      <div style="font-weight:700;font-size:13px;margin:2px 0 4px">${safeTaskName}</div>
      <div style="color:var(--text-muted);font-size:11.5px">${escapeHtml(ob.desc || '')}</div>
      ${keyRows.join('')}
      ${ob.fir ? `<div style="margin-top:4px;font-size:11.5px;color:var(--amber)">★ Найдено в рейде</div>` : ''}
      ${shotHtml}
      ${safeWiki ? `<div style="margin-top:6px;display:flex;justify-content:space-between;align-items:center">
        ${wKey ? `<button class="btn sm" style="padding:2px 7px;font-size:11.5px" data-attach-poi-key="${safeKey}" data-attach-poi-title="${safeTaskName}" data-attach-poi-map="${escapeHtml(currentMapObj?.normalizedName || '')}" data-attach-poi-kind="quest">+ Своё фото</button>` : '<span></span>'}
        <a href="#" data-external-url="${escapeHtml(safeWiki)}" style="font-size:11.5px;color:var(--brass)">EFT Wiki →</a>
      </div>` : ''}
    </div>`;
}

export function renderQuestsSidebar() {
  const list = document.getElementById('map-quests-list');
  const badge = document.getElementById('mq-count-badge');
  if (!list || !currentMapObj) return;

  const tasks = getTasksForMap(currentMapObj.id, state.mapQuestFilter);
  if (badge) badge.textContent = String(tasks.length);

  if (tasks.length === 0) {
    const openCount = getTasksForMap(currentMapObj.id, 'all').length;
    const isEmptyActive = state.mapQuestFilter === 'active';
    list.innerHTML = `<div class="empty-state" style="padding:20px 10px">
      <p style="font-size:12px">${isEmptyActive
        ? (state.progress.activeTasks.length === 0
          ? 'У вас пока 0 активных квестов — отметьте свои задания или откройте доступные на этой карте.'
          : 'На этой карте нет ваших активных квестов.')
        : 'Открытых квестов на этой карте не найдено.'}</p>
      <div class="mq-empty-actions">
        ${isEmptyActive && openCount > 0 ? `<button type="button" class="btn sm primary" id="mq-empty-show-all">Показать доступные (${openCount})</button>` : ''}
        <button type="button" class="btn sm" id="mq-empty-go-quests">Мои квесты</button>
      </div>
    </div>`;
    list.querySelector('#mq-empty-show-all')?.addEventListener('click', () => {
      state.mapQuestFilter = 'all';
      document.querySelectorAll('#mq-filter button').forEach((b) => b.classList.toggle('active', b.dataset.f === 'all'));
      renderQuestsSidebar();
      renderOverlays();
    });
    list.querySelector('#mq-empty-go-quests')?.addEventListener('click', () => {
      window.dispatchEvent(new CustomEvent('raidcmd:nav', { detail: 'quests' }));
    });
    return;
  }

  list.innerHTML = tasks.slice(0, 120).map((t) => {
    const trader = state.tradersById[t.trader]?.name || 'Торговец';
    const st = getTaskStatus(t.id);
    const objsHtml = (t.objs || []).slice(0, 3).map((ob) => `<div class="mq-obj">${escapeHtml(ob.desc)}</div>`).join('');
    return `
      <div class="mq-card ${state.focusedTaskId === t.id ? 'focused' : ''}" data-tid="${escapeHtml(t.id)}">
        <div class="mq-head">
          <div>
            <div class="mq-name">${escapeHtml(t.name)}</div>
            <div class="mq-trader">${escapeHtml(trader)} · Ур. ${t.minLvl}${t.kappa ? ' · КАППА' : ''}${t.lk ? ' · СМОТРИТЕЛЬ' : ''}</div>
          </div>
          ${st === 'complete' ? '<span class="tag done">✓</span>' : st === 'active' ? '<span class="tag active">●</span>' : ''}
        </div>
        ${objsHtml}
        <div class="mq-actions">
          ${st !== 'active' ? `<button class="btn sm" data-act="active" data-tid="${escapeHtml(t.id)}">Взять</button>` : ''}
          ${st !== 'complete' ? `<button class="btn sm success" data-act="complete" data-tid="${escapeHtml(t.id)}">Сдан</button>` : ''}
          ${st !== 'none' ? `<button class="btn sm" data-act="none" data-tid="${escapeHtml(t.id)}">Сброс</button>` : ''}
        </div>
      </div>`;
  }).join('');

  list.querySelectorAll('.mq-card').forEach((card) => {
    card.addEventListener('click', (e) => {
      if (e.target.closest('button')) return;
      focusTaskOnMap(card.dataset.tid);
    });
  });

  list.querySelectorAll('button[data-act]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      setTaskStatus(btn.dataset.tid, btn.dataset.act);
      renderQuestsSidebar();
      renderOverlays();
      refreshMapListCounts();
      window.dispatchEvent(new CustomEvent('raidcmd:badges'));
    });
  });
}

function refreshMapListCounts() {
  const counts = countActiveTasksByMap();
  document.querySelectorAll('#map-list .map-btn').forEach((btn) => {
    const cntEl = btn.querySelector('.cnt');
    if (cntEl) cntEl.textContent = String(counts[btn.dataset.map] || 0);
  });
}

export function focusTaskOnMap(taskId) {
  state.focusedTaskId = taskId;
  const task = state.tasksById[taskId];
  if (!task || !leafletMap || !currentMapObj || !currentMeta) return;

  let target = null;
  for (const ob of task.objs || []) {
    for (const z of ob.zones || []) {
      if (z.pos && (!z.map || z.map === currentMapObj.id || state.mapsById[z.map]?.normalizedName === currentMapObj.normalizedName)) {
        target = z.pos;
        break;
      }
    }
    if (target) break;
    for (const pl of ob.possible || []) {
      if (pl.positions?.length && (!pl.map || pl.map === currentMapObj.id || state.mapsById[pl.map]?.normalizedName === currentMapObj.normalizedName)) {
        target = pl.positions[0];
        break;
      }
    }
    if (target) break;
  }

  renderOverlays();
  document.querySelectorAll('.mq-card').forEach((c) => c.classList.toggle('focused', c.dataset.tid === taskId));

  if (target) {
    const ll = worldToLatLng(target[0], target[2], currentMeta);
    leafletMap.setView(ll, Math.max(leafletMap.getZoom(), currentMeta.minZoom + 2), { animate: true });
  } else {
    toast('У этого квеста нет точной точки на текущей карте', 'info', 2200);
  }
}

export function updatePlayerMarker(pos, panTo = true) {
  if (!leafletMap || !currentMeta || !pos) return;
  const ll = worldToLatLng(pos.x, pos.z, currentMeta);
  const angle = computeScreenHeadingDeg(leafletMap, pos.x, pos.z, pos.forwardX ?? 0, pos.forwardZ ?? 1, currentMeta);

  const detectedFloor = detectFloorByPos(pos.x, pos.y, pos.z, currentMeta, effectiveLayers);
  const floorRu = detectedFloor ? translateFloorName(detectedFloor, state.selectedMap) : '';

  if (state.settings.autoSwitchFloor && detectedFloor && Array.isArray(effectiveLayers)) {
    const idx = effectiveLayers.findIndex((l) => l.name === detectedFloor);
    if (idx !== activeFloorIndex && (idx >= 0 || detectedFloor === (currentMeta.layerLabel || 'Основной'))) {
      activeFloorIndex = idx;
      buildFloorTabs();
      applyBaseLayer();
      if (state.mapLayers.loot && !lootAllFloors) renderLootLayer();
    }
  }

  const { accentStrong } = getAccentPalette();
  const iconHtml = `
    <div class="mk-player-wrap">
      <svg class="mk-player-cone" style="transform:rotate(${angle}deg)" viewBox="0 0 64 64">
        <defs>
          <radialGradient id="fovG" cx="50%" cy="50%" r="50%">
            <stop offset="0%" stop-color="#34c759" stop-opacity="0.65"/>
            <stop offset="100%" stop-color="#34c759" stop-opacity="0"/>
          </radialGradient>
        </defs>
        <path d="M32,32 L62,16 A32,32 0 0,1 62,48 Z" fill="url(#fovG)" />
        <polygon points="44,32 34,27 36,32 34,37" fill="${accentStrong}" />
      </svg>
      <div style="position:absolute;left:25px;top:25px;width:14px;height:14px;border-radius:50%;background:#34c759;border:2.5px solid #fff;box-shadow:0 0 14px rgba(52,199,89,0.85);"></div>
    </div>`;

  const icon = L.divIcon({
    className: '',
    html: iconHtml,
    iconSize: [64, 64],
    iconAnchor: [32, 32],
  });

  if (playerMarker) {
    playerMarker.setLatLng(ll);
    playerMarker.setIcon(icon);
  } else {
    playerMarker = L.marker(ll, { icon, zIndexOffset: 1000, interactive: false }).addTo(leafletMap);
  }

  const near = getNearestExtract(pos.x, pos.z);
  const pr = document.getElementById('map-player-readout');
  if (pr) {
    pr.innerHTML = `<span>X:<b>${pos.x.toFixed(1)}</b> Y:<b>${pos.y.toFixed(1)}</b> Z:<b>${pos.z.toFixed(1)}</b>${floorRu ? ` · <b>${escapeHtml(floorRu)}</b>` : ''}${near ? ` · ↳ ${escapeHtml(near.name)} ${near.dist}м ${escapeHtml(near.dir)}` : ''}</span>`;
  }

  if (panTo) {
    leafletMap.panTo(ll, { animate: true });
  }
}

export function centerOnPlayer() {
  if (!state.lastPosition) {
    toast('Сделайте скриншот в игре (PrintScreen) для определения позиции', 'warn', 2600);
    return;
  }
  updatePlayerMarker(state.lastPosition, true);
}

function drawRuler() {
  if (rulerLayer) { leafletMap.removeLayer(rulerLayer); rulerLayer = null; }
  if (rulerPoints.length === 0) return;

  rulerLayer = L.layerGroup().addTo(leafletMap);
  const { accentStrong, bg } = getAccentPalette();
  const latLngs = rulerPoints.map((p) => p.latLng);
  L.polyline(latLngs, { color: accentStrong, weight: 2.5, dashArray: '6 4' }).addTo(rulerLayer);

  let total = 0;
  for (let i = 0; i < rulerPoints.length; i++) {
    L.circleMarker(rulerPoints[i].latLng, { radius: 4.5, color: accentStrong, fillColor: bg, fillOpacity: 1, weight: 2 }).addTo(rulerLayer);
    if (i > 0) {
      const d = distanceMeters(rulerPoints[i - 1].x, rulerPoints[i - 1].z, rulerPoints[i].x, rulerPoints[i].z);
      total += d;
      const midLat = (rulerPoints[i - 1].latLng.lat + rulerPoints[i].latLng.lat) / 2;
      const midLng = (rulerPoints[i - 1].latLng.lng + rulerPoints[i].latLng.lng) / 2;
      L.marker([midLat, midLng], {
        interactive: false,
        icon: L.divIcon({
          className: '',
          html: `<div class="ruler-label">${d.toFixed(1)} м${rulerPoints.length > 2 && i === rulerPoints.length - 1 ? ` (всего ${total.toFixed(1)} м)` : ''}</div>`,
          iconAnchor: [30, 12],
        }),
      }).addTo(rulerLayer);
    }
  }
}

function clearRuler() {
  rulerPoints = [];
  if (rulerLayer && leafletMap) { leafletMap.removeLayer(rulerLayer); rulerLayer = null; }
}

// ---------- Compact Overlay Mini-Map (F8) ----------
let ovMap = null;
let ovMeta = null;
let ovMapObj = null;
let ovMapNorm = '';
let ovBase = null;
let ovFloorLayer = null;
let ovFloorIdx = -1;
let ovLayers = [];
let ovLayerSeq = 0;
let ovPlayer = null;
let ovQuestLayer = null;
let ovExtractLayer = null;
let ovSquadLayer = null;

async function applyOverlayBase() {
  if (!ovMap || !ovMeta) return;
  const seq = ++ovLayerSeq;
  if (ovBase) { ovMap.removeLayer(ovBase); ovBase = null; }
  if (ovFloorLayer) { ovMap.removeLayer(ovFloorLayer); ovFloorLayer = null; }

  const chosen = ovFloorIdx >= 0 ? ovLayers[ovFloorIdx] : null;
  const isFullDeck = ovMapNorm === 'the-lab' || ovMapNorm === 'icebreaker';
  const tileOpts = (opacity = 1) => ({
    tileSize: ovMeta.tileSize || 256,
    minNativeZoom: ovMeta.minZoom ?? 1,
    maxNativeZoom: ovMeta.maxZoom ?? 5,
    noWrap: true,
    opacity,
    errorTileUrl: L.Util.emptyImageUrl,
  });

  if (ovMeta.tilePath) {
    if (chosen?.tilePath && isFullDeck) {
      ovBase = L.tileLayer(chosen.tilePath, tileOpts(1)).addTo(ovMap);
      return;
    }
    ovBase = L.tileLayer(ovMeta.tilePath, tileOpts(chosen ? 0.42 : 1)).addTo(ovMap);
    if (chosen?.tilePath) {
      ovFloorLayer = L.tileLayer(chosen.tilePath, { ...tileOpts(1), zIndex: 250 }).addTo(ovMap);
    } else if (chosen?.svgLayer && ovMeta.svgPath) {
      try {
        const txt = await fetchSvgText(ovMeta.svgPath);
        if (seq !== ovLayerSeq || !ovMap) return;
        const svgEl = buildFilteredSvgElement(txt, ovMeta.svgLayer || 'Ground_Level', chosen, false);
        ovFloorLayer = L.svgOverlay(svgEl, getLatLngBounds(ovMeta.svgBounds || ovMeta.bounds, ovMeta), { interactive: false, opacity: 0.98 }).addTo(ovMap);
      } catch {}
    }
  } else if (ovMeta.svgPath) {
    try {
      const txt = await fetchSvgText(ovMeta.svgPath);
      if (seq !== ovLayerSeq || !ovMap) return;
      const svgEl = buildFilteredSvgElement(txt, ovMeta.svgLayer || 'Ground_Level', chosen, true);
      ovBase = L.svgOverlay(svgEl, getLatLngBounds(ovMeta.svgBounds || ovMeta.bounds, ovMeta), { interactive: false, opacity: 0.98 }).addTo(ovMap);
    } catch {
      if (seq !== ovLayerSeq || !ovMap) return;
      ovBase = L.imageOverlay(ovMeta.svgPath, getLatLngBounds(ovMeta.svgBounds || ovMeta.bounds, ovMeta)).addTo(ovMap);
    }
  }
}

export function initOverlayMap(mapNorm) {
  const el = document.getElementById('overlay-map');
  if (!el) return;
  const meta = getMapMeta(mapNorm);
  const mapObj = state.mapsByNorm[mapNorm];
  if (!meta || !mapObj) return;

  ovMeta = meta;
  ovMapObj = mapObj;
  ovMapNorm = mapNorm;
  ovFloorIdx = -1;
  ovLayers = buildEffectiveLayers(meta, mapNorm);

  if (ovMap) {
    ovMap.remove();
    ovMap = null;
    ovPlayer = null;
    ovBase = null;
    ovFloorLayer = null;
    ovQuestLayer = null;
    ovExtractLayer = null;
    ovSquadLayer = null;
  }

  ovMap = L.map(el, {
    crs: createMapCRS(meta),
    minZoom: Math.max(0, (meta.minZoom ?? 1) - 1),
    maxZoom: (meta.maxZoom ?? 5) + 1,
    zoomControl: false,
    attributionControl: false,
    preferCanvas: true,
  });

  applyOverlayBase();
  ovMap.fitBounds(getLatLngBounds(meta.bounds, meta));

  const titleEl = document.getElementById('overlay-map-name');
  if (titleEl) titleEl.textContent = mapObj.name;

  // Floor switcher inside overlay top bar
  const flSel = document.getElementById('overlay-floor-select');
  if (flSel) {
    if (ovLayers.length > 0) {
      flSel.classList.remove('hidden');
      const mainLabel = mapNorm === 'interchange' ? 'Улица / 0' : translateFloorName(meta.layerLabel || 'Основной', mapNorm);
      flSel.innerHTML = `<option value="-1">${escapeHtml(mainLabel)}</option>` +
        ovLayers.map((ly, i) => `<option value="${i}">${escapeHtml(translateFloorName(ly.name, mapNorm))}</option>`).join('');
      flSel.onchange = (e) => {
        ovFloorIdx = Number(e.target.value);
        applyOverlayBase();
      };
    } else {
      flSel.classList.add('hidden');
    }
  }

  // Render extracts on overlay
  ovExtractLayer = L.layerGroup().addTo(ovMap);
  for (const ex of mapObj.extracts || []) {
    if (!ex.pos) continue;
    const col = ex.faction === 'scav' ? '#4ec2de' : ex.faction === 'shared' ? '#e8bd58' : '#4ad682';
    L.circleMarker(worldToLatLng(ex.pos[0], ex.pos[2], ovMeta), {
      radius: 4.5,
      color: '#ffffff',
      fillColor: col,
      fillOpacity: 0.92,
      weight: 1.2,
    }).bindTooltip(escapeHtml(ex.name), { direction: 'top', offset: [0, -5], opacity: 0.9 }).addTo(ovExtractLayer);
  }

  refreshOverlayQuests(mapObj);
  renderOverlaySquadLayer();
  if (state.lastPosition) updateOverlayPlayer(state.lastPosition);
}

export function refreshOverlayQuests(mapObj) {
  if (!ovMap || !ovMeta || !mapObj) return;
  if (ovQuestLayer) ovMap.removeLayer(ovQuestLayer);
  ovQuestLayer = L.layerGroup().addTo(ovMap);

  const { accentStrong } = getAccentPalette();
  const tasks = getTasksForMap(mapObj.id, 'active');
  for (const t of tasks) {
    for (const ob of t.objs || []) {
      for (const z of ob.zones || []) {
        if (!z.pos) continue;
        // Strict map filter so multi-map quests don't leak foreign markers onto this map!
        if (z.map && z.map !== mapObj.id && state.mapsById[z.map]?.normalizedName !== mapObj.normalizedName) continue;
        L.circleMarker(worldToLatLng(z.pos[0], z.pos[2], ovMeta), {
          radius: 5,
          color: '#ffffff',
          fillColor: accentStrong,
          fillOpacity: 0.92,
          weight: 1.5,
        }).bindTooltip(escapeHtml(t.name), { direction: 'top', offset: [0, -5], opacity: 0.9 }).addTo(ovQuestLayer);
      }
    }
  }
}

export function renderOverlaySquadLayer() {
  if (!ovMap || !ovMeta || !ovMapNorm) return;
  if (ovSquadLayer) { ovMap.removeLayer(ovSquadLayer); ovSquadLayer = null; }
  ovSquadLayer = L.layerGroup().addTo(ovMap);
  const now = Date.now();

  for (const [peerId, peer] of Object.entries(state.squadPeers || {})) {
    if (!peer || peer.map !== ovMapNorm || typeof peer.x !== 'number') continue;
    L.circleMarker(worldToLatLng(peer.x, peer.z, ovMeta), {
      radius: 5.5,
      color: '#ffffff',
      fillColor: '#59b8e6',
      fillOpacity: 0.95,
      weight: 1.6,
    }).bindTooltip(escapeHtml(peer.nickname || peerId), { permanent: true, direction: 'bottom', offset: [0, 4], className: 'ov-peer-tip' }).addTo(ovSquadLayer);
  }

  const pings = (state.squadPings || []).filter((p) => now - (p.ts || 0) < 15000);
  for (const ping of pings) {
    if (ping.map !== ovMapNorm) continue;
    L.marker(worldToLatLng(ping.x, ping.z, ovMeta), {
      interactive: false,
      icon: L.divIcon({
        className: '',
        html: `<div style="position:relative;display:flex;align-items:center;justify-content:center;width:18px;height:18px">
          <div class="sq-ping-ring" style="width:18px;height:18px;border-width:2px"></div>
          <div style="position:absolute;top:-13px;white-space:nowrap;font-size:11.5px;font-weight:700;color:var(--brass-strong);text-shadow:0 1px 3px #000">${escapeHtml(ping.label || '!')}</div>
        </div>`,
        iconSize: [18, 18],
        iconAnchor: [9, 9],
      }),
    }).addTo(ovSquadLayer);
  }
}

export function updateOverlayPlayer(pos) {
  if (!ovMap || !ovMeta || !pos) return;
  const ll = worldToLatLng(pos.x, pos.z, ovMeta);
  const angle = computeScreenHeadingDeg(ovMap, pos.x, pos.z, pos.forwardX ?? 0, pos.forwardZ ?? 1, ovMeta);

  const { accentStrong } = getAccentPalette();
  const icon = L.divIcon({
    className: '',
    html: `<div class="mk-player-wrap">
      <svg class="mk-player-cone" style="transform:rotate(${angle}deg)" viewBox="0 0 64 64">
        <path d="M32,32 L62,16 A32,32 0 0,1 62,48 Z" fill="rgba(52,199,89,0.42)" />
        <polygon points="44,32 34,27 36,32 34,37" fill="${accentStrong}" />
      </svg>
      <div style="position:absolute;left:26px;top:26px;width:12px;height:12px;border-radius:50%;background:#34c759;border:2px solid #fff;"></div>
    </div>`,
    iconSize: [64, 64],
    iconAnchor: [32, 32],
  });

  if (ovPlayer) { ovPlayer.setLatLng(ll); ovPlayer.setIcon(icon); }
  else ovPlayer = L.marker(ll, { icon, zIndexOffset: 900, interactive: false }).addTo(ovMap);

  ovMap.setView(ll, Math.max(ovMap.getZoom(), (ovMeta.minZoom ?? 1) + 2), { animate: true });

  const cEl = document.getElementById('overlay-coords');
  if (cEl) cEl.textContent = `X:${pos.x.toFixed(0)} Z:${pos.z.toFixed(0)} Y:${pos.y.toFixed(1)}`;

  const fl = detectFloorByPos(pos.x, pos.y, pos.z, ovMeta, ovLayers);
  const flRu = fl ? translateFloorName(fl, ovMapNorm) : '';
  const fEl = document.getElementById('overlay-floor');
  if (fEl) {
    if (flRu) { fEl.textContent = flRu; fEl.classList.remove('hidden'); }
    else fEl.classList.add('hidden');
  }
  if (state.settings.autoSwitchFloor && fl && ovLayers.length > 0) {
    const idx = ovLayers.findIndex((l) => l.name === fl);
    if (idx !== ovFloorIdx && (idx >= 0 || fl === (ovMeta.layerLabel || 'Основной'))) {
      ovFloorIdx = idx;
      const flSel = document.getElementById('overlay-floor-select');
      if (flSel) flSel.value = String(idx);
      applyOverlayBase();
    }
  }

  const nearEl = document.getElementById('overlay-nearest');
  if (nearEl && ovMapObj) {
    const near = getNearestExtractFor(ovMapObj, pos.x, pos.z);
    if (near) {
      nearEl.textContent = `↳ ${near.name} · ${near.dist} м ${near.dir}`;
      nearEl.classList.remove('hidden');
    } else {
      nearEl.classList.add('hidden');
    }
  }
}
