import {
  state,
  escapeHtml,
  safeUrl,
  postHost,
  getTaskStatus,
  setTaskStatus,
  isTaskDeferred,
  toggleTaskDeferred,
} from './state.js';

// In-app quest guide: everything about a quest in one place (objectives, rewards, keys, chain, walkthrough, screenshots).
const guideCache = new Map();
let currentTaskId = '';
let bound = false;

function itemName(id) {
  const it = state.itemsById?.[id];
  return it?.s || it?.n || id;
}

function mapName(id) {
  return state.mapsById?.[id]?.name || '';
}

function normMapOf(task) {
  const id = task.map || task.maps?.[0];
  const m = state.mapsById?.[id];
  const n = m?.normalizedName;
  if (!n) return '';
  if (n === 'night-factory') return 'factory';
  if (n.startsWith('ground-zero')) return 'ground-zero';
  return n;
}

function ensureModal() {
  let el = document.getElementById('quest-guide-modal');
  if (el) return el;
  el = document.createElement('div');
  el.id = 'quest-guide-modal';
  el.className = 'modal-backdrop hidden';
  el.innerHTML = '<div class="qg-dialog" role="dialog" aria-modal="true"><div id="qg-body"></div></div>';
  document.body.appendChild(el);
  el.addEventListener('click', (e) => {
    if (e.target === el) closeQuestGuide();
  });
  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && !el.classList.contains('hidden')) closeQuestGuide();
  });
  return el;
}

export function closeQuestGuide() {
  const el = document.getElementById('quest-guide-modal');
  if (el) el.classList.add('hidden');
  currentTaskId = '';
}

function bindEventsOnce() {
  if (bound) return;
  bound = true;
  window.addEventListener('raidcmd:questGuide', (e) => {
    const { taskId, data } = e.detail || {};
    if (!taskId || !data) return;
    guideCache.set(taskId, data);
    if (taskId === currentTaskId) renderBody();
  });
}

function sectionsHtml(guide) {
  if (!guide) {
    return '<div class="qg-loading"><span class="dot pulse"></span> Собираю прохождение и скриншоты…</div>';
  }
  if (!guide.found) {
    const net = guide.error === 'network';
    return `<div class="qg-empty">${net
      ? 'Нет соединения — прохождение загрузится при следующем открытии с интернетом и сохранится в кэш.'
      : 'Подробного прохождения для этого квеста пока нет — все цели, награды и ключи выше берутся из базы.'}
      ${net ? '<button type="button" class="btn sm" id="qg-retry">Повторить</button>' : ''}</div>`;
  }
  return (guide.sections || []).map((s) => `
    <section class="qg-sec">
      <h4>${escapeHtml(s.title)}</h4>
      ${(s.blocks || []).map((b) => {
        if (b.t === 'h') return `<h5>${escapeHtml(b.text)}</h5>`;
        if (b.t === 'li') return `<div class="qg-li">• ${escapeHtml(b.text)}</div>`;
        return `<p>${escapeHtml(b.text)}</p>`;
      }).join('')}
    </section>`).join('');
}

function shotsHtml(guide) {
  const imgs = guide?.images || [];
  if (!imgs.length) return '';
  return `
    <section class="qg-sec">
      <h4>Скриншоты (${imgs.length})</h4>
      <div class="qg-shots">
        ${imgs.map((im) => {
          const u = safeUrl(im.url);
          if (!u) return '';
          return `<button type="button" class="qg-shot" data-zoom="${escapeHtml(u)}" data-cap="${escapeHtml(im.caption || '')}">
            <img src="${escapeHtml(u)}" alt="${escapeHtml(im.caption || '')}" loading="lazy" />
            <span>${escapeHtml(im.caption || '')}</span>
          </button>`;
        }).join('')}
      </div>
    </section>`;
}

function renderBody() {
  const body = document.getElementById('qg-body');
  const t = state.tasksById?.[currentTaskId];
  if (!body || !t) return;

  const st = getTaskStatus(t.id);
  const trader = state.tradersById?.[t.trader]?.name || 'Торговец';
  const maps = [...new Set((t.maps?.length ? t.maps : [t.map]).filter(Boolean).map(mapName).filter(Boolean))];

  const objs = (t.objs || []).map((o) => {
    const mapsTxt = (o.maps || []).map(mapName).filter(Boolean);
    const keys = (o.keys || []).flat ? (o.keys || []).flat().map((k) => itemName(typeof k === 'string' ? k : k?.id)).filter(Boolean) : [];
    return `<li>
      <div>${escapeHtml(o.desc || '')}${o.count > 1 ? ` <b>×${o.count}</b>` : ''}${o.fir ? ' <span class="qg-fir">В рейде</span>' : ''}${o.optional ? ' <span class="qg-opt">необязательно</span>' : ''}</div>
      ${mapsTxt.length ? `<div class="qg-sub">Карта: ${escapeHtml(mapsTxt.slice(0, 3).join(', '))}</div>` : ''}
      ${keys.length ? `<div class="qg-sub">Ключи: ${escapeHtml(keys.slice(0, 4).join(', '))}</div>` : ''}
    </li>`;
  }).join('');

  const rewItems = (t.rew || []).map((r) => `${itemName(r.id)} ×${(r.count || 1).toLocaleString('ru-RU')}`);
  const rep = (t.repRew || []).map((r) => `${state.tradersById?.[r.trader]?.name || r.trader} ${r.amount >= 0 ? '+' : ''}${r.amount}`);
  const needKeys = (t.nk || []).map((k) => itemName(typeof k === 'string' ? k : k?.id));

  const prereqs = (t.reqs || []).filter((id) => state.tasksById?.[id]);
  const nextIds = Object.values(state.tasksById || {})
    .filter((x) => (x.reqs || []).includes(t.id))
    .map((x) => x.id)
    .slice(0, 4);
  const chainBtn = (id, arrow) => `<button type="button" class="q-chain-btn" data-open-guide="${escapeHtml(id)}">${arrow === 'prev' ? '← ' : ''}${escapeHtml(state.tasksById[id].name)}${arrow === 'next' ? ' →' : ''}</button>`;

  const guide = guideCache.get(t.id);
  const mapNorm = normMapOf(t);

  body.innerHTML = `
    <div class="qg-head">
      <div>
        <div class="qg-title">${escapeHtml(t.name)}</div>
        <div class="qg-tags">
          <span class="tag">${escapeHtml(trader)}</span>
          <span class="tag">Ур. ${t.minLvl || 0}</span>
          ${maps.slice(0, 3).map((m) => `<span class="tag">${escapeHtml(m)}</span>`).join('') || '<span class="tag">Любая карта</span>'}
          ${t.kappa ? '<span class="tag kappa">КАППА</span>' : ''}
          ${st === 'active' ? '<span class="tag active">АКТИВЕН</span>' : st === 'complete' ? '<span class="tag done">СДАН</span>' : ''}
        </div>
      </div>
      <button type="button" class="btn sm" id="qg-close">Закрыть</button>
    </div>
    <div class="qg-scroll">
      <section class="qg-sec">
        <h4>Цели</h4>
        <ul class="qg-objs">${objs || '<li>Нет данных</li>'}</ul>
      </section>
      <section class="qg-sec">
        <h4>Награды</h4>
        <div class="qg-rew">
          ${t.xp ? `<span class="tag">+${t.xp.toLocaleString('ru-RU')} XP</span>` : ''}
          ${rep.map((r) => `<span class="tag">${escapeHtml(r)}</span>`).join('')}
          ${rewItems.map((r) => `<span class="tag">${escapeHtml(r)}</span>`).join('')}
        </div>
        ${needKeys.length ? `<div class="qg-sub" style="margin-top:8px">Нужные ключи: ${escapeHtml(needKeys.slice(0, 6).join(', '))}</div>` : ''}
      </section>
      ${(prereqs.length || nextIds.length) ? `
        <section class="qg-sec">
          <h4>Цепочка</h4>
          <div class="q-chain">${prereqs.slice(0, 3).map((id) => chainBtn(id, 'prev')).join('')}${nextIds.map((id) => chainBtn(id, 'next')).join('')}</div>
        </section>` : ''}
      ${sectionsHtml(guide)}
      ${shotsHtml(guide)}
    </div>
    <div class="qg-foot">
      <button type="button" class="btn sm ${st === 'active' ? 'primary' : ''}" data-qg-st="active">Активен</button>
      <button type="button" class="btn sm ${st === 'complete' ? 'success' : ''}" data-qg-st="complete">Выполнен</button>
      ${(st === 'active' || st === 'none') ? `<button type="button" class="btn sm q-defer-btn" data-qg-defer="${escapeHtml(t.id)}" title="${isTaskDeferred(t.id) ? 'Вернуть в «Доступные»' : 'Убрать из активных / скрыть'}">${isTaskDeferred(t.id) ? 'Вернуть' : 'Не сейчас'}</button>` : ''}
      ${st !== 'none' ? '<button type="button" class="btn sm" data-qg-st="none">Сброс</button>' : ''}
      ${mapNorm ? `<button type="button" class="btn sm" id="qg-map" style="margin-left:auto">На карту</button>` : ''}
    </div>`;

  body.querySelector('#qg-close')?.addEventListener('click', closeQuestGuide);
  body.querySelector('#qg-retry')?.addEventListener('click', () => requestGuide(t, true));
  body.querySelectorAll('[data-open-guide]').forEach((b) => b.addEventListener('click', () => openQuestGuide(b.dataset.openGuide)));
  body.querySelectorAll('[data-zoom]').forEach((b) => b.addEventListener('click', () => {
    window.__openLightbox?.(b.dataset.zoom, b.dataset.cap || t.name);
  }));
  body.querySelectorAll('[data-qg-st]').forEach((b) => b.addEventListener('click', () => {
    setTaskStatus(t.id, b.dataset.qgSt);
    window.dispatchEvent(new CustomEvent('raidcmd:badges'));
    window.dispatchEvent(new CustomEvent('raidcmd:progressLocalChange'));
    renderBody();
  }));
  body.querySelectorAll('[data-qg-defer]').forEach((b) => b.addEventListener('click', () => {
    const tid = b.dataset.qgDefer;
    if (!isTaskDeferred(tid) && getTaskStatus(tid) === 'active') setTaskStatus(tid, 'none');
    toggleTaskDeferred(tid);
    window.dispatchEvent(new CustomEvent('raidcmd:badges'));
    window.dispatchEvent(new CustomEvent('raidcmd:progressLocalChange'));
    renderBody();
  }));
  body.querySelector('#qg-map')?.addEventListener('click', () => {
    state.selectedMap = mapNorm;
    state.focusedTaskId = t.id;
    closeQuestGuide();
    window.dispatchEvent(new CustomEvent('raidcmd:nav', { detail: 'maps' }));
  });
}

function requestGuide(t, force = false) {
  guideCache.delete(t.id);
  renderBody();
  postHost('fetchQuestGuide', { taskId: t.id, name: t.name || '', wiki: t.wiki || '', force });
}

export function openQuestGuide(taskId) {
  const t = state.tasksById?.[taskId];
  if (!t) return;
  bindEventsOnce();
  const modal = ensureModal();
  currentTaskId = taskId;
  modal.classList.remove('hidden');
  renderBody();
  const cached = guideCache.get(taskId);
  if (!cached || (!cached.found && cached.error === 'network')) {
    postHost('fetchQuestGuide', { taskId, name: t.name || '', wiki: t.wiki || '', force: false });
  }
}

window.__openQuestGuide = openQuestGuide;

// Delegated (capture phase so Leaflet popups can't swallow the click): any element with data-qg-open opens the in-app guide
document.addEventListener('click', (e) => {
  const b = e.target?.closest?.('[data-qg-open]');
  if (!b) return;
  e.preventDefault();
  openQuestGuide(b.dataset.qgOpen);
}, true);
