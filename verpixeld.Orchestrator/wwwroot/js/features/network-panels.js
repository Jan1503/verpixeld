/* ============================================================================
   NETWORK PANELS - the panels of this wall in Settings > Network
   One list: "Add panel" finds panels and adds them, the board places them. Every change is saved at once.
   ============================================================================ */

import { api } from '../core/api.js';
import { WALL_ID } from '../constants.js';
import { closeModal, showConfirm, showModal } from '../ui/modal.js';
import { escapeHtml, onReady, wire } from '../utils/helpers.js';
import { refreshStudioDisplay } from './layer-editor.js';

const SCALE = 0.5;        // board pixels per panel pixel
const SNAP = 20;
const MAX_W = 2048;
const MAX_H = 1024;

// In the order of the list; the server has not told us anything yet while this is null, and nothing is saved then.
let panels = null;
const online = new Map(); // address -> true / false / null (has not answered yet)
let drag = null;
let ticket = 0;           // counts changes, so an older answer never replaces a newer list
let chain = Promise.resolve();
let found = [];           // what the open "Add panel" dialog shows

const hostKey = host => String(host || '').trim().toLowerCase();
const widthOf = p => p.width > 0 ? p.width : 256;
const heightOf = p => p.height > 0 ? p.height : 128;
const nameOf = p => p.name || p.host;
// The chip id counts more than the address: that one may have changed.
const mineOf = p => (panels || []).find(m => !!p.id && hostKey(m.panelId) === hostKey(p.id)) ||
  (panels || []).find(m => hostKey(m.host) === hostKey(p.host));
const isMine = p => !!mineOf(p);
/** The address a panel of this wall is saved with, when it answers at another one now. */
const oldAddress = p => {
  const mine = mineOf(p);
  return mine && hostKey(mine.host) !== hostKey(p.host) ? mine.host : '';
};

/** Takes over the list as the server knows it. */
export function showPanels(list) {
  if (drag || !Array.isArray(list)) return;
  panels = list.filter(p => p?.host).map(p => ({ ...p, x: Number(p.x) || 0, y: Number(p.y) || 0 }));
  render();
}

/** True while a change is on its way to the server; what the server says until then is already out of date. */
let saving = 0;
export const panelsBusy = () => saving > 0;

/** Which panels answer, from the live numbers. */
export function showOnline(stats) {
  online.clear();
  for (const p of stats) online.set(hostKey(p.host), p.online ?? null);
  updateOnline();
  // The wall followed a panel to a new address; the old one must not go back to it with the next change.
  if (panels && !drag && !saving && stats.some(p => !panels.some(m => hostKey(m.host) === hostKey(p.host)))) reload();
}

async function reload() {
  const mine = ticket;
  try {
    const { data } = await api.get('/api/settings/network');
    if (mine === ticket && !saving) showPanels(data.panels);
  } catch {
    // the next look at the live numbers tries again
  }
}

// ---- saving ------------------------------------------------------------------------------------

function save(extra = {}) {
  const mine = ++ticket;
  saving++;
  const result = chain.then(async () => {
    if (mine !== ticket && !Object.keys(extra).length) return true;   // a newer change carries this one
    const { data } = await api.post('/api/settings/network', { ...extra, panels, save: true });
    if (mine === ticket && !drag) {
      showPanels(data.panels);
      setDisplaySize(data.wallWidth, data.wallHeight);
    }
    return true;
  }).catch(error => {
    window.toast?.error('Network', error.message || 'Could not save the panels');
    return false;
  }).finally(() => { saving--; });
  chain = result;
  return result;
}

function setDisplaySize(w, h) {
  if (!(w > 0 && h > 0)) return;
  for (const [id, value] of [['app-display-width', w], ['app-display-height', h]]) {
    const el = document.getElementById(id);
    if (el) el.value = value;
  }
  refreshStudioDisplay(w, h);
}

// ---- list and board ----------------------------------------------------------------------------

function render() {
  renderList();
  renderBoard();
  updateReceivers();
}

function renderList() {
  const list = document.getElementById('net-panels');
  if (!list) return;
  list.innerHTML = panels.length
    ? panels.map((p, i) => `
      <div class="net-panel-card">
        <span class="net-panel-number">${i + 1}</span>
        <div class="net-panel-info">
          <div class="net-panel-name">${escapeHtml(nameOf(p))}</div>
          <div class="net-panel-meta">${describe(p)}<span class="net-online" data-online="${escapeHtml(hostKey(p.host))}"></span></div>
        </div>
        <div class="net-panel-actions">
          <button type="button" class="btn btn-small btn-secondary" data-action="identify-panel" data-host="${escapeHtml(p.host)}" title="The panel shows its name and address for a moment">Identify</button>
          <button type="button" class="btn btn-small btn-secondary" data-action="remove-panel" data-index="${i}">Remove</button>
        </div>
      </div>`).join('')
    : '<p class="net-panels-empty">No panels yet. <strong>Add panel</strong> finds the panels in your network.</p>';
  updateOnline();
}

const describe = p => [
  p.host + (p.port && p.port !== 7777 ? ':' + p.port : ''),
  p.width > 0 && p.height > 0 ? p.width + '\u00d7' + p.height : '',
  p.rgb ? 'RGB receiver' : ''
].filter(Boolean).map(escapeHtml).join(' \u00b7 ');

function updateOnline() {
  for (const el of document.querySelectorAll('#net-panels [data-online]')) {
    const state = online.has(el.dataset.online) ? online.get(el.dataset.online) : undefined;
    el.textContent = state === undefined ? '' : state ? 'online' : 'no answer';
    el.classList.toggle('is-online', state === true);
  }
}

function wallOf(list) {
  const minX = Math.min(...list.map(p => p.x));
  const minY = Math.min(...list.map(p => p.y));
  return {
    minX, minY,
    w: Math.max(...list.map(p => p.x - minX + widthOf(p))),
    h: Math.max(...list.map(p => p.y - minY + heightOf(p)))
  };
}

const overlap = (a, b) =>
  a.x < b.x + widthOf(b) && a.x + widthOf(a) > b.x && a.y < b.y + heightOf(b) && a.y + heightOf(a) > b.y;

function renderBoard() {
  const board = document.getElementById('net-layout-board');
  if (!board || drag) return;
  document.getElementById('net-layout-block').hidden = panels.length === 0;
  if (!panels.length) return;
  const wall = wallOf(panels);
  board.style.width = wall.w * SCALE + 'px';
  board.style.height = wall.h * SCALE + 'px';
  board.innerHTML = panels.map((p, i) => `
    <div class="net-tile" data-index="${i}" style="left:${(p.x - wall.minX) * SCALE}px;top:${(p.y - wall.minY) * SCALE}px;width:${widthOf(p) * SCALE}px;height:${heightOf(p) * SCALE}px">
      <strong>${i + 1}</strong>
      <span>${escapeHtml(nameOf(p))}</span>
      <small>${p.x}, ${p.y}</small>
    </div>`).join('');
  const same = panels.length > 1 && panels.every(p => p.x === panels[0].x && p.y === panels[0].y);
  const overlapping = panels.some((a, i) => panels.slice(i + 1).some(b => overlap(a, b)));
  document.getElementById('net-layout-hint').textContent =
    `Wall ${wall.w}\u00d7${wall.h}. ` + (same
      ? 'All panels are on the same spot and show the same picture.'
      : overlapping
        ? 'Panels overlap and show the same pixels there.'
        : panels.length > 1
          ? 'Drag the panels the way they hang; they snap to each other.'
          : '');
}

// Pacing, colour depth, R/B swap and seam correction are for bit-plane panels. A wall of RGB receivers has none
// of them (.bitplane-only / .rgb-only); on a mixed wall they count for the bit-plane panels.
function updateReceivers() {
  const receivers = panels.filter(p => p.rgb);
  document.body.classList.toggle('rgb-wall', receivers.length > 0 && receivers.length === panels.length);
  document.getElementById('net-receiver-links')?.replaceChildren(...receivers.map(p => {
    const link = document.createElement('a');
    link.href = 'http://' + p.host + ':5000/';
    link.target = '_blank';
    link.rel = 'noopener';
    link.textContent = nameOf(p);
    return link;
  }));
}

/** The next free place: right of the others, below them when the wall would get too wide. */
function nextSlot(added) {
  if (!panels.length) return { x: 0, y: 0 };
  const right = Math.max(...panels.map(p => p.x + widthOf(p)));
  if (right + widthOf(added) <= MAX_W) return { x: right, y: 0 };
  const below = Math.max(...panels.map(p => p.y + heightOf(p)));
  return { x: 0, y: Math.min(below, MAX_H - heightOf(added)) };
}

function arrange(stacked) {
  let at = 0;
  for (const p of panels || []) {
    [p.x, p.y] = stacked ? [0, at] : [at, 0];
    at += stacked ? heightOf(p) : widthOf(p);
  }
  render();
  return save();
}

// ---- dragging ----------------------------------------------------------------------------------

function snapAxis(value, edges) {
  let best = null;
  let bestDist = SNAP + 1;
  for (const t of [0, ...edges]) {
    const d = Math.abs(value - t);
    if (d < bestDist) { best = t; bestDist = d; }
  }
  if (best != null) return best;
  const grid = Math.round(value / 32) * 32;
  return Math.abs(value - grid) <= SNAP ? grid : value;
}

function onPointerDown(e) {
  const tile = e.target.closest('.net-tile');
  const p = tile && panels?.[Number(tile.dataset.index)];
  if (!p || e.button > 0) return;
  e.preventDefault();
  tile.setPointerCapture(e.pointerId);
  const { minX, minY } = wallOf(panels);
  drag = { p, tile, pointerId: e.pointerId, startX: e.clientX, startY: e.clientY, fromX: p.x, fromY: p.y, minX, minY };
  tile.classList.add('is-dragging');
}

function onPointerMove(e) {
  if (!drag || e.pointerId !== drag.pointerId) return;
  const { p, tile, minX, minY } = drag;
  const others = panels.filter(o => o !== p);
  const w = widthOf(p), h = heightOf(p);
  const x = snapAxis(drag.fromX + Math.round((e.clientX - drag.startX) / SCALE), others.flatMap(o => [o.x, o.x + widthOf(o), o.x - w]));
  const y = snapAxis(drag.fromY + Math.round((e.clientY - drag.startY) / SCALE), others.flatMap(o => [o.y, o.y + heightOf(o), o.y - h]));
  p.x = Math.max(0, Math.min(MAX_W - w, x));
  p.y = Math.max(0, Math.min(MAX_H - h, y));
  tile.style.left = (p.x - minX) * SCALE + 'px';
  tile.style.top = (p.y - minY) * SCALE + 'px';
  tile.querySelector('small').textContent = p.x + ', ' + p.y;
  const board = document.getElementById('net-layout-board');
  board.style.width = Math.max(parseFloat(board.style.width), (p.x - minX + w) * SCALE) + 'px';
  board.style.height = Math.max(parseFloat(board.style.height), (p.y - minY + h) * SCALE) + 'px';
}

function onPointerUp(e) {
  if (!drag || e.pointerId !== drag.pointerId) return;
  const moved = drag.p.x !== drag.fromX || drag.p.y !== drag.fromY;
  drag = null;
  renderBoard();
  if (moved) save();
}

// ---- adding and removing -----------------------------------------------------------------------

async function removePanel(index) {
  const p = panels?.[index];
  if (!p) return;
  const ok = await showConfirm({
    title: 'Remove panel?',
    message: `${nameOf(p)} (${p.host}) gets no picture from this wall any more. Add panel finds it again.`,
    confirmText: 'Remove'
  });
  if (!ok || !panels.includes(p)) return;
  panels.splice(panels.indexOf(p), 1);
  render();
  await save();
}

/** The panel shows its number, name and address; without a host every panel of this wall does. */
async function identify(host, wall) {
  try {
    if (!wall) return void await api.post('/api/settings/network/identify', { host: host || '' });
    // A panel of another wall gets its pictures from there, so that one has to show it.
    const answer = await fetch(`/wall/${encodeURIComponent(wall)}/api/settings/network/identify`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ host })
    });
    const body = await answer.json();
    if (!answer.ok || body.success === false) throw new Error(body.error);
  } catch (error) {
    window.toast?.error('Network', error.message || 'The panel does not answer');
  }
}

/** The same panel at its new address; it keeps its place. */
async function moveTo(p) {
  const mine = mineOf(p);
  const old = oldAddress(p);
  if (!old) return;
  // Another panel of the wall may be saved with that address; two at one would lose one of them.
  for (const other of panels) if (other !== mine && hostKey(other.host) === hostKey(p.host)) other.host = old;
  mine.host = p.host;
  if (p.port) mine.port = p.port;
  render();
  if (await save()) window.toast?.success('Network', `${nameOf(mine)} is at ${p.host} now.`);
  renderFound();
}

async function addPanels(list) {
  if (!panels) return;
  const first = panels.length === 0;
  const added = list.filter(p => !isMine(p));
  for (const p of added)
    panels.push({
      host: p.host, port: p.port || 7777, panelId: p.id || '', name: p.name || '',
      width: p.width, height: p.height, rgb: !!p.rgb, enabled: true, ...nextSlot(p)
    });
  if (!added.length) return;
  render();
  // The first panel of a wall also says which colour depth it was set to.
  const bits = first && !added[0].rgb && added[0].colorBits;
  const ok = await save(bits ? { colorBits: bits } : {});
  if (ok && bits) document.getElementById('net-bits').value = String(bits);
  renderFound();
}

const searchPanels = async query => {
  // Not through api.js: the search belongs to the host, not to the wall of this page.
  const answer = await fetch('/api/walls/panels' + query);
  const body = await answer.json();
  if (!answer.ok || body.success === false) throw new Error(body.error || 'The search failed');
  return body.data;
};

function openAddDialog() {
  found = [];
  const overlay = showModal(`
    <div class="modal-content net-add-dialog" role="dialog" aria-label="Add panel">
      <div class="modal-header">
        <h2>Add panel</h2>
        <button type="button" class="modal-close" data-action="close" aria-label="Close">\u00d7</button>
      </div>
      <div class="modal-body">
        <div class="net-add-status">
          <span id="net-add-status"></span>
          <button type="button" class="btn btn-small btn-secondary" id="net-add-search" data-action="search">Search again</button>
        </div>
        <div id="net-add-list" class="net-panel-list"></div>
        <form class="net-add-manual" data-submit="add-address" autocomplete="off">
          <label for="net-add-address">Not in the list? Enter its IP address:</label>
          <div>
            <input type="text" id="net-add-address" class="settings-input" placeholder="192.168.1.50" inputmode="decimal">
            <button type="submit" class="btn btn-small">Add</button>
          </div>
        </form>
      </div>
      <div class="modal-footer">
        <button type="button" class="btn btn-secondary" id="net-add-all" data-action="add-all" hidden></button>
        <button type="button" class="btn btn-primary" data-action="close">Done</button>
      </div>
    </div>`);
  wire(overlay, {
    click: {
      close: () => closeModal(),
      search: () => search(),
      'add-found': el => addPanels([found[Number(el.dataset.index)]]),
      'add-all': () => addPanels(forAll()),
      'move-found': el => moveTo(found[Number(el.dataset.index)]),
      'identify-panel': el => identify(el.dataset.host, el.dataset.wall)
    },
    submit: { 'add-address': () => addByAddress() }
  });
  search();
}

const addable = () => found.filter(p => !isMine(p) && !otherWall(p));
// A receiver is mostly a wall of its own, so "Add all" leaves it out.
const forAll = () => addable().filter(p => !p.rgb);
const otherWall = p => p.usedBy && p.usedBy !== WALL_ID && !isMine(p) ? p.usedByName : '';

async function search() {
  const status = document.getElementById('net-add-status');
  const button = document.getElementById('net-add-search');
  if (!status) return;
  status.textContent = 'Searching your network\u2026';
  button.disabled = true;
  try {
    found = await searchPanels('');
    renderFound();
  } catch (error) {
    status.textContent = error.message || 'The search failed';
  } finally {
    button.disabled = false;
  }
}

function renderFound() {
  const list = document.getElementById('net-add-list');
  if (!list) return;   // closed meanwhile
  const rest = addable();
  document.getElementById('net-add-status').textContent = !found.length
    ? 'No panel answered. Check that they are powered and connected to the network.'
    : `${found.length} ${found.length === 1 ? 'panel' : 'panels'} found` + (rest.length ? '' : ', none left to add');
  list.innerHTML = found.map((p, i) => {
    const other = otherWall(p);
    const old = oldAddress(p);
    const right = old
      ? `<button type="button" class="btn btn-small btn-primary" data-action="move-found" data-index="${i}" title="The panel keeps its place on the wall">Use new address</button>`
      : isMine(p)
      ? '<span class="net-panel-taken">\u2713 Added</span>'
      : other
        ? `<span class="net-panel-taken">Used by ${escapeHtml(other)}</span>`
        : `<button type="button" class="btn btn-small btn-primary" data-action="add-found" data-index="${i}">Add</button>`;
    return `
      <div class="net-panel-card">
        <div class="net-panel-info">
          <div class="net-panel-name">${escapeHtml(nameOf(p))}</div>
          <div class="net-panel-meta">${describe(p)}${old ? ` \u00b7 saved with ${escapeHtml(old)}` : ''}</div>
        </div>
        <div class="net-panel-actions">
          <button type="button" class="btn btn-small btn-secondary" data-action="identify-panel" data-host="${escapeHtml(p.host)}" data-wall="${escapeHtml(other ? p.usedBy : '')}" title="The panel shows its name and address for a moment">Identify</button>
          ${right}
        </div>
      </div>`;
  }).join('');
  const all = document.getElementById('net-add-all');
  const count = forAll().length;
  all.hidden = count < 2;
  all.textContent = `Add all ${count}`;
}

async function addByAddress() {
  const input = document.getElementById('net-add-address');
  const address = input.value.trim();
  if (!address) return;
  let answer;
  try {
    [answer] = await searchPanels('?address=' + encodeURIComponent(address));
  } catch (error) {
    window.toast?.error('Network', error.message);
    return;
  }
  if (answer && oldAddress(answer)) {
    await moveTo(answer);
    input.value = '';
    return;
  }
  if (answer && (isMine(answer) || otherWall(answer))) {
    window.toast?.info('Network', isMine(answer) ? `${nameOf(answer)} is already on this wall.` : `${nameOf(answer)} is used by ${otherWall(answer)}.`);
    return;
  }
  if (!answer) {
    const ok = await showConfirm({
      title: 'Add it anyway?',
      message: `No panel answers at ${address}. It may be switched off, or the address is wrong.`,
      confirmText: 'Add anyway'
    });
    if (!ok) return;
    answer = { host: address };
  } else if (!found.some(p => p.host === answer.host)) {
    found.push(answer);
  }
  await addPanels([answer]);
  input.value = '';
}

onReady(() => {
  wire(document.getElementById('out-network'), {
    click: {
      'add-panel': () => { if (panels) openAddDialog(); },
      'identify-panel': el => identify(el.dataset.host),
      'remove-panel': el => removePanel(Number(el.dataset.index)),
      'identify-all': () => identify(),
      'arrange-panels-row': () => arrange(false),
      'arrange-panels-stack': () => arrange(true)
    }
  });
  const board = document.getElementById('net-layout-board');
  board?.addEventListener('pointerdown', onPointerDown);
  board?.addEventListener('pointermove', onPointerMove);
  board?.addEventListener('pointerup', onPointerUp);
  board?.addEventListener('pointercancel', onPointerUp);
});
