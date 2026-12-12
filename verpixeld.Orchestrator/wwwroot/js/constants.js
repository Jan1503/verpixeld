/* ============================================================================
   CONSTANTS & GLOBALS
   ============================================================================ */

// The page of a wall lives under /wall/<id>/ and so does its API. On the overview page both are empty.
export const API_BASE = location.pathname.match(/^\/wall\/[^/]+/)?.[0] ?? '';
export const WALL_ID = API_BASE.slice('/wall/'.length);
/** Key for what the browser remembers per wall (names of layouts and canvases mean nothing on another one). */
export const wallKey = key => `${key}@${WALL_ID}`;

// Until there were equal walls, the one that is the default now had its page at / and keys without an id.
if ('defaultWall' in document.documentElement.dataset)
  for (const key of ['activeLayoutName', 'verpixeld.studio.locks']) {
    const old = localStorage.getItem(key);
    if (old === null) continue;
    if (localStorage.getItem(wallKey(key)) === null) localStorage.setItem(wallKey(key), old);
    localStorage.removeItem(key);
  }

// Unified Icon Set - Use these constants throughout the application
export const ICONS = {
  // Actions
  ADD: '➕',
  EDIT: '✏️',
  DELETE: '🗑️',
  SAVE: '💾',
  CLOSE: '✕',
  REFRESH: '🔄',
  SEARCH: '🔍',

  // Status
  SUCCESS: '✓',
  ERROR: '✗',
  WARNING: '⚠',
  INFO: 'ℹ',
  ACTIVE: '✅',
  INACTIVE: '⏸️',

  // Navigation
  UP: '⬆️',
  DOWN: '⬇️',
  LEFT: '⬅️',
  RIGHT: '➡️',

  // Content
  LAYOUT: '📐',
  CANVAS: '🖼️',
  FILTER: '🎨',
  SCHEDULE: '📅',
  BRIGHTNESS: '💡',
  NIGHT_MODE: '🌙',
  THEME: '☀️',
  SETTINGS: '⚙️',
  PLAY: '▶️',
  PAUSE: '⏸️',
  STOP: '⏹️',

  // Misc
  PIN: '📌',
  CLOCK: '⏰',
  DETAILS: '📋'
};

// Expose globally
window.API_BASE = API_BASE;