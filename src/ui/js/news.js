import { state, escapeHtml, safeUrl, postHost, playRadioPing, toastAction } from './state.js';

let activeTab = 'tg';
let bound = false;

function formatAgoShort(iso) {
  if (!iso) return '';
  const ts = Date.parse(iso);
  if (!Number.isFinite(ts)) return '';
  const diffMin = Math.max(0, Math.round((Date.now() - ts) / 60000));
  if (diffMin < 1) return 'только что';
  if (diffMin < 60) return `${diffMin} мин назад`;
  const h = Math.round(diffMin / 60);
  if (h < 24) return `${h} ч назад`;
  const d = Math.round(h / 24);
  return `${d} дн. назад`;
}

function tagClass(tag) {
  if (tag === 'ПАТЧ') return 'active';
  if (tag === 'ИВЕНТ') return 'kappa';
  if (tag === 'СЕРВЕРЫ') return 'danger';
  return '';
}

export function hasUnreadNews() {
  const posts = state.newsFeed?.posts || [];
  if (!posts.length) return false;
  return posts[0].id && posts[0].id !== state.newsDismissedId;
}

export function buildNewsTickerHtml() {
  const posts = state.newsFeed?.posts || [];
  const top = posts[0];
  if (!top || top.id === state.newsDismissedId) return '';
  const ago = formatAgoShort(top.publishedUtc);
  const srcTag = top.source === 'tg_en' ? 'TG EN' : 'TG RU';
  return `
    <div class="news-ticker" id="news-ticker">
      <span class="tag ${tagClass(top.tag)} news-ticker-tag">${escapeHtml(top.tag || 'НОВОСТЬ')}</span>
      <span class="news-ticker-src mono">${srcTag}</span>
      <button type="button" class="news-ticker-text" id="news-ticker-open" title="Открыть ленту новостей и патчей">${escapeHtml(top.title || '')}</button>
      ${ago ? `<span class="news-ticker-time mono">${escapeHtml(ago)}</span>` : ''}
      <button type="button" class="card-link" id="news-ticker-more">Лента →</button>
      <button type="button" class="news-ticker-close" id="news-ticker-dismiss" title="Скрыть до новой новости" aria-label="Скрыть новость">×</button>
    </div>`;
}

export function bindNewsTickerEvents(root) {
  if (!root) return;
  root.querySelector('#news-ticker-open')?.addEventListener('click', () => openNewsModal('tg'));
  root.querySelector('#news-ticker-more')?.addEventListener('click', () => openNewsModal('tg'));
  root.querySelector('#news-ticker-dismiss')?.addEventListener('click', () => {
    const top = state.newsFeed?.posts?.[0];
    if (top?.id) {
      state.newsDismissedId = top.id;
      try { localStorage.setItem('raidcmd_news_dismissed', top.id); } catch {}
    }
    const mount = document.getElementById('news-ticker-mount');
    if (mount) mount.innerHTML = '';
    const dot = document.getElementById('ov-news-dot');
    if (dot) dot.classList.add('hidden');
  });
}

function ensureModal() {
  let el = document.getElementById('news-modal');
  if (el) return el;
  el = document.createElement('div');
  el.id = 'news-modal';
  el.className = 'modal-backdrop hidden';
  el.innerHTML = `<div class="qg-dialog news-modal-dialog" role="dialog" aria-label="Новости и изменения EFT"><div id="news-modal-body"></div></div>`;
  el.addEventListener('click', (e) => { if (e.target === el) closeNewsModal(); });
  document.body.appendChild(el);
  return el;
}

function bindGlobalOnce() {
  if (bound) return;
  bound = true;
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeNewsModal();
  });
  window.addEventListener('raidcmd:newsFeed', () => {
    const modal = document.getElementById('news-modal');
    if (modal && !modal.classList.contains('hidden')) renderModalBody();
  });
}

export function closeNewsModal() {
  document.getElementById('news-modal')?.classList.add('hidden');
}

export function checkNewPatchNotification(feed) {
  const latestVer = feed?.patches?.[0]?.version;
  if (!latestVer || typeof latestVer !== 'string') return;
  try {
    const key = 'raidcmd_last_patch_ver';
    const prev = localStorage.getItem(key);
    if (!prev) {
      localStorage.setItem(key, latestVer);
      return;
    }
    if (prev !== latestVer) {
      localStorage.setItem(key, latestVer);
      playRadioPing(760);
      toastAction(`Вышел новый патч EFT: ${latestVer}`, 'ok', 8000, 'Изменения', () => openNewsModal('patches'));
    }
  } catch {}
}

function renderTgTab(feed) {
  const posts = feed?.posts || [];
  if (state.newsLoading && !posts.length) {
    return `<div class="qg-loading"><span class="dot pulse"></span>Загружаю свежие посты официального Telegram-канала EFT…</div>`;
  }
  if (!posts.length) {
    return `<div class="qg-empty">Пока не удалось загрузить посты из Telegram. Нажмите «Обновить».</div>`;
  }
  return `<div class="news-list">
    ${posts.map((p) => {
      const img = safeUrl(p.imageUrl || '');
      const safeText = escapeHtml(p.text || '').replace(/\n/g, '<br/>');
      const dateStr = p.publishedUtc ? new Date(p.publishedUtc).toLocaleString('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
      return `
        <article class="news-post-card">
          <div class="news-post-head">
            <span class="tag ${tagClass(p.tag)}">${escapeHtml(p.tag || 'НОВОСТЬ')}</span>
            <span class="mono news-post-date">${escapeHtml(dateStr)}${p.publishedUtc ? ` · ${escapeHtml(formatAgoShort(p.publishedUtc))}` : ''}</span>
          </div>
          ${img ? `<button type="button" class="news-post-img-btn" data-news-zoom="${escapeHtml(img)}" data-news-cap="${escapeHtml(p.title || 'EFT News')}"><img class="news-post-img" src="${escapeHtml(img)}" alt="" loading="lazy" /></button>` : ''}
          <div class="news-post-text">${safeText}</div>
        </article>`;
    }).join('')}
  </div>`;
}

function renderPatchesTab(feed) {
  const patches = feed?.patches || [];
  const serverCode = String(state.serverStatus || 'OK');
  const serverOk = serverCode === 'OK';
  const statusBar = `<div class="news-server-strip">
    <span class="dot ${serverOk ? 'ok' : 'warn'}"></span>
    <span>Серверы EFT: <b>${escapeHtml(serverCode)}</b> · Автообновление каждые 15 мин</span>
    ${feed?.fetchedUtc ? `<span class="mono" style="margin-left:auto;color:var(--text-dim);font-size:11.5px">Обновлено ${escapeHtml(formatAgoShort(feed.fetchedUtc))}</span>` : ''}
  </div>`;

  if (state.newsLoading && !patches.length) {
    return statusBar + `<div class="qg-loading"><span class="dot pulse"></span>Загружаю список последних патчей…</div>`;
  }
  if (!patches.length) {
    return statusBar + `<div class="qg-empty">Список изменений пока пуст. Нажмите «Обновить».</div>`;
  }

  let openedMajor = false;
  return statusBar + `<div class="news-list">
    ${patches.map((pt, idx) => {
      const blocks = Array.isArray(pt.blocks) && pt.blocks.length
        ? pt.blocks
        : (Array.isArray(pt.items) ? pt.items.map((text) => ({ type: 'li', text })) : []);
      const contentCount = blocks.filter((b) => b.type !== 'h').length;
      const shouldOpen = idx === 0 || (!openedMajor && blocks.length >= 6);
      if (idx > 0 && blocks.length >= 6) openedMajor = true;
      const bodyHtml = blocks.map((b) => {
        if (b.type === 'h') return `<h5 class="news-patch-h">${escapeHtml(b.text || '')}</h5>`;
        if (b.type === 'p') return `<p class="news-patch-p">${escapeHtml(b.text || '')}</p>`;
        return `<div class="news-patch-li">${escapeHtml(b.text || '')}</div>`;
      }).join('');
      return `
        <details class="news-patch-card" ${shouldOpen ? 'open' : ''}>
          <summary class="news-patch-sum">
            <span class="tag active">${pt.lang === 'en' ? 'EN' : 'ПАТЧ'}</span>
            <b>${escapeHtml(pt.version || '')}</b>
            <span class="mono" style="margin-left:auto;color:var(--text-dim);font-size:11.5px">${contentCount} п.</span>
          </summary>
          <div class="news-patch-items">${bodyHtml}</div>
        </details>`;
    }).join('')}
  </div>`;
}

function renderModalBody() {
  const body = document.getElementById('news-modal-body');
  if (!body) return;
  const feed = state.newsFeed;
  const ch = feed?.channel ? `@${feed.channel}` : '@escapefromtarkovRU';
  body.innerHTML = `
    <div class="qg-head">
      <div>
        <div class="qg-title">Новости и патчи EFT</div>
        <div class="pill-tabs" style="margin-top:4px">
          <button type="button" class="pill-tab ${activeTab === 'tg' ? 'active' : ''}" data-news-tab="tg">Telegram (${escapeHtml(ch)})</button>
          <button type="button" class="pill-tab ${activeTab === 'patches' ? 'active' : ''}" data-news-tab="patches">Патчи и изменения</button>
        </div>
      </div>
      <div style="display:flex;gap:6px;align-items:center">
        <button type="button" class="btn sm" id="news-refresh-btn" ${state.newsLoading ? 'disabled' : ''}>${state.newsLoading ? 'Обновляю…' : 'Обновить'}</button>
        <button type="button" class="btn sm" id="news-close-btn">Закрыть</button>
      </div>
    </div>
    <div class="qg-scroll">
      ${activeTab === 'tg' ? renderTgTab(feed) : renderPatchesTab(feed)}
    </div>`;

  body.querySelector('#news-close-btn')?.addEventListener('click', closeNewsModal);
  body.querySelector('#news-refresh-btn')?.addEventListener('click', () => {
    state.newsLoading = true;
    renderModalBody();
    postHost('fetchNews', { force: true });
  });
  body.querySelectorAll('[data-news-tab]').forEach((b) => b.addEventListener('click', () => {
    activeTab = b.dataset.newsTab || 'tg';
    renderModalBody();
  }));
  body.querySelectorAll('[data-news-zoom]').forEach((b) => b.addEventListener('click', () => {
    window.__openLightbox?.(b.dataset.newsZoom, b.dataset.newsCap || 'EFT News');
  }));
  body.querySelectorAll('.news-post-img').forEach((img) => img.addEventListener('error', () => {
    if (img.parentElement) img.parentElement.style.display = 'none';
  }));
}

export function openNewsModal(defaultTab = 'tg') {
  bindGlobalOnce();
  activeTab = defaultTab === 'patches' ? 'patches' : 'tg';
  const modal = ensureModal();
  modal.classList.remove('hidden');
  renderModalBody();
  if (!state.newsFeed && !state.newsLoading) {
    state.newsLoading = true;
    renderModalBody();
    postHost('fetchNews', { force: false });
  }
}
