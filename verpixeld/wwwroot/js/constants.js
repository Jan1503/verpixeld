/* ============================================================================
   CONSTANTS & GLOBALS
   ============================================================================ */

// The page of an extra wall lives under /wall/<id>/ and so does its API (see features/walls.js).
export const API_BASE = location.pathname.match(/^\/wall\/[^/]+/)?.[0] ?? '';
export const WALL_ID = API_BASE.slice('/wall/'.length);
/** Key for what the browser remembers per wall (names of layouts and canvases mean nothing on another one). */
export const wallKey = key => (WALL_ID ? `${key}@${WALL_ID}` : key);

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