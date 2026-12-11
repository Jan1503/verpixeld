/* ============================================================================
   WALLS - the wall picker in the header and the list in Settings
   Every extra wall has its own page under /wall/<id>/; the list itself always belongs to the main host.
   ============================================================================ */

import { WALL_ID } from '../constants.js';
import { showConfirm, showPrompt } from '../ui/modal.js';
import { escapeHtml, onAction, onReady, wire } from '../utils/helpers.js';

const STATES = { running: 'running', starting: 'starting …', stopped: 'stopped', failing: 'keeps ending, see Console' };
let walls = { mainName: 'Main wall', walls: [] };
let timer = null;

// Not through api.js: that one talks to the wall this page belongs to.
async function call(method, path = '', body) {
  const response = await fetch('/api/walls' + path, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined
  });
  const result = await response.json();
  if (!result.success) throw new Error(result.error || 'Request failed');
  return result.data;
}

const pageOf = id => (id ? `/wall/${encodeURIComponent(id)}/` : '/');

async function refresh() {
  walls = await call('GET');
  renderPicker();
  renderList();
  clearTimeout(timer);
  if (walls.walls.some(w => w.state === 'starting')) timer = setTimeout(() => refresh().catch(() => {}), 1500);
}

function renderPicker() {
  const picker = document.getElementById('wall-picker');
  if (!picker) return;
  picker.hidden = walls.walls.length === 0 && !WALL_ID;
  const option = (text, value, selected) => {
    const o = document.createElement('option');
    o.textContent = text;
    o.value = value;
    o.selected = selected;
    return o;
  };
  picker.replaceChildren(
    option(walls.mainName, '', !WALL_ID),
    ...walls.walls.map(w => option(w.name, w.id, w.id === WALL_ID)));
  const name = WALL_ID ? walls.walls.find(w => w.id === WALL_ID)?.name : walls.walls.length ? walls.mainName : '';
  document.title = name ? `${name} – verpixeld` : 'verpixeld - LED Matrix Control';
}

function row(id, name, meta, state) {
  const here = id === WALL_ID;
  return `<div class="wall-row${here ? ' is-here' : ''}">
    <div class="wall-row-info">
      <div class="wall-row-name"><span class="wall-dot wall-dot-${escapeHtml(state)}"></span>${escapeHtml(name)}${here ? ' <small>this page</small>' : ''}</div>
      <div class="settings-hint">${escapeHtml(meta)}</div>
    </div>
    <div class="wall-row-actions">
      ${here ? '' : `<button type="button" class="btn btn-small" data-action="open" data-id="${escapeHtml(id)}">Open</button>`}
      <button type="button" class="btn btn-small" data-action="rename" data-id="${escapeHtml(id)}" data-name="${escapeHtml(name)}">Rename</button>
      ${id ? `<button type="button" class="btn btn-small" data-action="restart" data-id="${escapeHtml(id)}">Restart</button>
      <button type="button" class="btn btn-small btn-danger" data-action="remove" data-id="${escapeHtml(id)}" data-name="${escapeHtml(name)}">Remove</button>` : ''}
    </div>
  </div>`;
}

function renderList() {
  const list = document.getElementById('wall-list');
  if (!list) return;
  list.innerHTML = row('', walls.mainName, 'The wall of this host', 'running') + walls.walls.map(w => row(w.id, w.name,
    [STATES[w.state] || w.state, w.hosts.join(', ') || 'no panel yet', w.memoryMb ? w.memoryMb + ' MB' : ''].filter(Boolean).join(' · '),
    w.state)).join('');
}

async function add(form) {
  const name = form.querySelector('#wall-new-name');
  const host = form.querySelector('#wall-new-host');
  const wall = await call('POST', '', { name: name.value.trim(), host: host.value.trim() });
  name.value = host.value = '';
  window.toast?.success('Walls', `${wall.name} is starting.`);
  await refresh();
}

onReady(() => {
  document.getElementById('wall-picker')?.addEventListener('change', event => location.assign(pageOf(event.target.value)));
  wire(document.getElementById('walls-section'), { submit: { 'add-wall': add } });
  onAction(document.getElementById('wall-list'), {
    open: ({ id }) => location.assign(pageOf(id)),
    rename: async ({ id, name }) => {
      const next = await showPrompt({ title: 'Rename wall', value: name, confirmText: 'Rename' });
      if (!next || next === name) return;
      await call('PUT', '/' + (id || 'main'), { name: next });
      await refresh();
    },
    restart: async ({ id }) => {
      await call('POST', `/${id}/restart`);
      await refresh();
    },
    remove: async ({ id, name }) => {
      const sure = await showConfirm({
        title: `Remove ${name}?`,
        message: 'It stops showing anything. Its layouts and settings stay in Data/Walls/_removed on the host.',
        confirmText: 'Remove', type: 'danger'
      });
      if (!sure) return;
      await call('DELETE', '/' + id);
      if (id === WALL_ID) location.assign('/');
      else await refresh();
    }
  });
  refresh().catch(error => console.error('[WALLS]', error));
});
