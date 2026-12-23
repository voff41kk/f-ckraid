// Индивидуальные SVG мини-иконки (мини-фигурки) для всех объектов карты F*CK RAID

export const LOOT_CATEGORIES = [
  { id: 'safe', label: 'Сейфы', color: '#e3b84c', match: ['safe', 'bank-safe'] },
  { id: 'stash', label: 'Тайники', color: '#9ed466', match: ['ground-cache', 'buried-barrel-cache', 'shturmans-stash'] },
  { id: 'weapon', label: 'Оружейные', color: '#8fa96e', match: ['weapon-box'] },
  { id: 'pc', label: 'ПК', color: '#5fb6d9', match: ['pc-block'] },
  { id: 'jacket', label: 'Куртки', color: '#c4986c', match: ['jacket'] },
  { id: 'med', label: 'Медицина', color: '#e0665e', match: ['medbag', 'medcase', 'medical-supply-crate'] },
  { id: 'drawer', label: 'Картотеки', color: '#7ea2c9', match: ['drawer'] },
  { id: 'bag', label: 'Сумки', color: '#5db59c', match: ['duffle-bag', 'plastic-suitcase'] },
  { id: 'crate', label: 'Ящики', color: '#b58d57', match: ['wooden-crate', 'technical-supply-crate', 'ration-supply-crate', 'toolbox'] },
  { id: 'ammo', label: 'Патроны', color: '#d48155', match: ['wooden-ammo-box', 'grenade-box'] },
  { id: 'cash', label: 'Кассы', color: '#d9c462', match: ['cash-register', 'bank-cash-register'] },
  { id: 'body', label: 'Трупы', color: '#9ca8ab', match: ['dead-scav', 'pmc-body', 'scav-body', 'civilian-body', 'lab-technician-body'] },
];

export function getLootCategory(norm) {
  for (const cat of LOOT_CATEGORIES) {
    if (cat.match.includes(norm)) return cat;
  }
  return { id: 'crate', label: 'Ящики', color: '#b58d57' };
}

function wrapPin(bg, border, innerSvg, size = 20, extraClass = '') {
  return `<div class="svg-pin ${extraClass}" style="width:${size}px;height:${size}px;background:${bg};border-color:${border}">
    <svg viewBox="0 0 24 24" width="${Math.round(size * 0.66)}" height="${Math.round(size * 0.66)}">${innerSvg}</svg>
  </div>`;
}

// ---------- Loot Container Individual Mini-Figures ----------
export function lootIconHtml(norm) {
  const cat = getLootCategory(norm);
  switch (norm) {
    case 'safe':
    case 'bank-safe':
      // Сейф с рулём замка
      return wrapPin('#261e0c', '#e3b84c',
        `<rect x="3" y="4" width="18" height="16" rx="2" fill="#e3b84c" fill-opacity="0.25" stroke="#e3b84c" stroke-width="2"/>
         <circle cx="11" cy="12" r="4" fill="none" stroke="#ffd873" stroke-width="2"/>
         <circle cx="11" cy="12" r="1.2" fill="#ffd873"/>
         <line x1="18" y1="8" x2="18" y2="16" stroke="#ffd873" stroke-width="2" stroke-linecap="round"/>`, 19);

    case 'ground-cache':
    case 'buried-barrel-cache':
    case 'shturmans-stash':
      // Закопанный тайник / бочка
      return wrapPin('#17240f', '#9ed466',
        `<ellipse cx="12" cy="7" rx="7" ry="3" fill="#9ed466" fill-opacity="0.4" stroke="#b9eb7e" stroke-width="1.8"/>
         <path d="M5 7v10c0 1.7 3.1 3 7 3s7-1.3 7-3V7" fill="none" stroke="#9ed466" stroke-width="1.8"/>
         <path d="M5 12c0 1.7 3.1 3 7 3s7-1.3 7-3" fill="none" stroke="#9ed466" stroke-width="1.4"/>`, 19);

    case 'weapon-box':
      // Оружейный кофр / ящик
      return wrapPin('#1a2216', '#9ab574',
        `<rect x="2" y="7" width="20" height="11" rx="1.8" fill="#6f874e" stroke="#b5cf91" stroke-width="1.6"/>
         <path d="M7 7V5h10v2M5 12.5h14M8 10v5M16 10v5" stroke="#e8f2d8" stroke-width="1.5" fill="none"/>`, 19);

    case 'pc-block':
      // Системный блок ПК
      return wrapPin('#0d2029', '#5fb6d9',
        `<rect x="6" y="2.5" width="12" height="19" rx="1.5" fill="#1e495c" stroke="#7fd3f2" stroke-width="1.8"/>
         <line x1="9" y1="6.5" x2="15" y2="6.5" stroke="#9de3fc" stroke-width="1.8"/>
         <line x1="9" y1="10" x2="15" y2="10" stroke="#9de3fc" stroke-width="1.4"/>
         <circle cx="12" cy="17" r="1.6" fill="#7dffb2"/>`, 19);

    case 'jacket':
      // Куртка
      return wrapPin('#261a10', '#d1a173',
        `<path d="M8 3l4 3 4-3 4 4-2 3v10H6V10L4 7l4-4z" fill="#c49160" stroke="#f0c9a3" stroke-width="1.5" stroke-linejoin="round"/>
         <line x1="12" y1="6" x2="12" y2="20" stroke="#261a10" stroke-width="1.4"/>`, 19);

    case 'medbag':
    case 'medcase':
    case 'medical-supply-crate':
      // Медицинский кейс с крестом
      return wrapPin('#29100e', '#e8685f',
        `<rect x="3" y="6" width="18" height="14" rx="2" fill="#e0564c" stroke="#ffb8b3" stroke-width="1.5"/>
         <path d="M9 6V4h6v2" fill="none" stroke="#ffb8b3" stroke-width="1.6"/>
         <path d="M12 9.5v7M8.5 13h7" stroke="#fff" stroke-width="2.6" stroke-linecap="round"/>`, 19);

    case 'drawer':
      // Выдвижной ящик / картотека
      return wrapPin('#111d29', '#7ea2c9',
        `<rect x="4" y="3" width="16" height="18" rx="1.5" fill="#2c4866" stroke="#9bc0e8" stroke-width="1.6"/>
         <line x1="4" y1="9" x2="20" y2="9" stroke="#9bc0e8" stroke-width="1.4"/>
         <line x1="4" y1="15" x2="20" y2="15" stroke="#9bc0e8" stroke-width="1.4"/>
         <line x1="10" y1="6" x2="14" y2="6" stroke="#fff" stroke-width="1.6"/>
         <line x1="10" y1="12" x2="14" y2="12" stroke="#fff" stroke-width="1.6"/>
         <line x1="10" y1="18" x2="14" y2="18" stroke="#fff" stroke-width="1.6"/>`, 18);

    case 'duffle-bag':
    case 'plastic-suitcase':
      // Спортивная сумка / чемодан
      return wrapPin('#0f231e', '#5db59c',
        `<rect x="3" y="8" width="18" height="11" rx="3" fill="#2a6e5b" stroke="#85e0c6" stroke-width="1.6"/>
         <path d="M8 8V6a4 4 0 0 1 8 0v2" fill="none" stroke="#85e0c6" stroke-width="1.6"/>
         <line x1="3" y1="13" x2="21" y2="13" stroke="#d4fff2" stroke-width="1.2"/>`, 18);

    case 'toolbox':
      // Ящик с инструментами
      return wrapPin('#2b190b', '#e69445',
        `<rect x="3" y="8" width="18" height="12" rx="1.5" fill="#b86622" stroke="#ffbd7a" stroke-width="1.5"/>
         <path d="M8 8V5h8v3" fill="none" stroke="#ffbd7a" stroke-width="1.7"/>
         <circle cx="12" cy="14" r="2.2" fill="#fff0db"/>`, 18);

    case 'wooden-ammo-box':
    case 'grenade-box':
      // Патронный / гранатный ящик
      return wrapPin('#26170f', '#d48155',
        `<rect x="3" y="6" width="18" height="13" rx="1.5" fill="#6b442b" stroke="#e8a178" stroke-width="1.6"/>
         <path d="M9 16v-5l1.5-2 1.5 2v5M14 16v-5l1.5-2 1.5 2v5" fill="#ffd7a3"/>`, 18);

    case 'cash-register':
    case 'bank-cash-register':
      // Кассовый аппарат
      return wrapPin('#26220c', '#e6cf5e',
        `<rect x="3" y="11" width="18" height="9" rx="1.5" fill="#9c872c" stroke="#ffeb8a" stroke-width="1.5"/>
         <path d="M6 11V6h12v5" fill="#d9c04e" stroke="#ffeb8a" stroke-width="1.4"/>
         <text x="12" y="18" text-anchor="middle" fill="#1a1606" font-size="8" font-weight="bold">₽</text>`, 18);

    case 'ration-supply-crate':
      // Провизия
      return wrapPin('#1f210e', '#c9d468',
        `<rect x="3" y="4" width="18" height="16" rx="1.5" fill="#6b732c" stroke="#dfe88d" stroke-width="1.6"/>
         <path d="M7 9l10 0M7 15l10 0M9 4v16M15 4v16" stroke="#22260e" stroke-width="1.1"/>
         <circle cx="12" cy="12" r="2.6" fill="#fff6b8"/>`, 18);

    case 'dead-scav':
    case 'pmc-body':
    case 'scav-body':
    case 'civilian-body':
    case 'lab-technician-body':
      // Труп (череп)
      return wrapPin('#1a1f21', '#9ca8ab',
        `<circle cx="12" cy="10" r="6" fill="#c7d0d4"/>
         <rect x="9" y="15" width="6" height="4" rx="1" fill="#c7d0d4"/>
         <circle cx="9.8" cy="10" r="1.4" fill="#1a1f21"/>
         <circle cx="14.2" cy="10" r="1.4" fill="#1a1f21"/>`, 18);

    default:
      // Деревянный / тех. ящик (слот-крест)
      return wrapPin('#241c11', cat.color,
        `<rect x="3" y="4" width="18" height="16" rx="1.5" fill="#705231" stroke="#d4ae79" stroke-width="1.6"/>
         <line x1="4" y1="5" x2="20" y2="19" stroke="#d4ae79" stroke-width="1.3"/>
         <line x1="20" y1="5" x2="4" y2="19" stroke="#d4ae79" stroke-width="1.3"/>`, 17);
  }
}

// ---------- Map POI Individual Mini-Figures ----------
export function extractIconHtml(faction) {
  const isScav = faction === 'scav';
  const isShared = faction === 'shared';
  const bg = isScav ? '#102930' : isShared ? '#2b220d' : '#0f2b1c';
  const border = isScav ? '#4ec2de' : isShared ? '#e8bd58' : '#4ad682';
  // Бегущий человек в дверь выхода
  return wrapPin(bg, border,
    `<path d="M14 4h5v16h-5" fill="none" stroke="${border}" stroke-width="2" stroke-linecap="round"/>
     <path d="M4 12h10m0 0l-3.5-3.5M14 12l-3.5 3.5" fill="none" stroke="#fff" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>`, 23, 'pin-extract');
}

export const BOSS_AVATARS = {
  bossTagilla: './assets/boss_tagilla.png',
  bossKilla: './assets/boss_killa.png',
  bossKojaniy: './assets/boss_shturman.png',
  bossBully: './assets/boss_reshala.png',
  bossGluhar: './assets/boss_glukhar.png',
  bossSanitar: './assets/boss_sanitar.png',
  bossBoar: './assets/boss_kaban.png',
  bossZryachiy: './assets/boss_zryachiy.png',
  bossKolontay: './assets/boss_kollontay.png',
  bossPartisan: './assets/boss_partisan.png',
  bossKnight: './assets/boss_knight.png',
};

export function getBossAvatar(mob) {
  return BOSS_AVATARS[mob] || '';
}

export function bossIconHtml(mob) {
  const av = getBossAvatar(mob);
  if (av) {
    return `<div class="boss-map-pin"><img src="${av}" alt="" /></div>`;
  }
  return wrapPin('#2e100e', '#f05d54',
    `<path d="M6 19l1-9 3 3 2-5 2 5 3-3 1 9z" fill="#ff736b" stroke="#ffd8d6" stroke-width="1.2" stroke-linejoin="round"/>`, 24, 'pin-boss');
}

export function lockIconHtml() {
  return wrapPin('#20132e', '#b685f0',
    `<circle cx="8" cy="12" r="4" fill="none" stroke="#dfbdff" stroke-width="2.2"/>
     <path d="M12 12h9M17 12v3M20 12v2.5" stroke="#dfbdff" stroke-width="2.2" stroke-linecap="round"/>`, 20);
}

export function switchIconHtml() {
  return wrapPin('#291a0a', '#f2a246',
    `<polygon points="13,2 4,14 11,14 10,22 20,10 13,10" fill="#ffcb6b"/>`, 20);
}

export function transitIconHtml() {
  return wrapPin('#0d2230', '#58b0e3',
    `<path d="M4 9h14l-3.5-3.5M20 15H6l3.5 3.5" fill="none" stroke="#8ad4ff" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>`, 21);
}

export function questIconHtml(focused = false) {
  const sz = focused ? 28 : 22;
  return `<div class="svg-pin quest-pin ${focused ? 'focused' : ''}" style="width:${sz}px;height:${sz}px">
    <svg viewBox="0 0 24 24" width="${Math.round(sz * 0.7)}" height="${Math.round(sz * 0.7)}">
      <polygon points="12,2 22,12 12,22 2,12" fill="var(--accent-strong, #85b8ff)" stroke="#ffffff" stroke-width="1.6"/>
      <text x="12" y="16" text-anchor="middle" fill="#0a0b0f" font-size="13" font-weight="900">!</text>
    </svg>
  </div>`;
}

export function customFlagIconHtml(color = '#5ea0ff') {
  const safeColor = /^#[0-9a-f]{3,8}$/i.test(String(color || '')) ? color : '#5ea0ff';
  return wrapPin('#111520', safeColor,
    `<path d="M6 3v18M6 4h11l-2.5 4L17 12H6" fill="${safeColor}" stroke="#fff" stroke-width="1.5" stroke-linejoin="round"/>`, 21);
}
