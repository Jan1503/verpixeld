/* ============================================================================
   ENTRY POINT of the overview page (/walls): all walls with their picture, switching and dimming all of them,
   adding and removing them,
   and what belongs to no wall: certificate, log, restart of the machine.
   ============================================================================ */
import './constants.js';
import { api } from './core/api.js';
import './ui/toast.js';
import { showConfirm, showPrompt } from './ui/modal.js';
import { initTheme } from './ui/theme.js';
import './features/certificate.js';
import './features/console-log.js';
import { escapeHtml, onAction, onReady, wire } from './utils/helpers.js';

const STATES = {
  starting: 'starting …', running: 'running', silent: 'does not answer', stopped: 'starting again …', failing: 'keeps ending, see the log'
};
const REFRESH_MS = 2000;
const pageOf = id => `/wall/${encodeURIComponent(id)}/`;
let inContainer = true;
let dimming = null;        // timer while the brightness of all walls is being moved
let lightAsked = 0;        // a list asked for before the last change is too old for the controls

async function refresh() {
  const asked = lightAsked;
  const { data } = await api.get('/api/walls');
  if (asked === lightAsked) showLight(data.walls);
  inContainer = data.inContainer;
  document.getElementById('restart-btn').title = inContainer ? 'Restart verpixeld' : 'Reboot this machine';
  const box = document.getElementById('wall-cards');
  box.querySelector('.wall-none')?.remove();
  const cards = new Map([...box.children].map(card => [card.dataset.wall, card]));
  for (const wall of data.walls) {
    const card = cards.get(wall.id) ?? box.appendChild(newCard(wall));
    cards.delete(wall.id);
    update(card, wall);
  }
  for (const gone of cards.values()) gone.remove();
  if (!data.walls.length) box.innerHTML = '<p class="wall-none settings-hint">There is no wall yet. Add the first one below.</p>';
}

/** The controls for all walls at once; with a single wall its own page has them. */
function showLight(walls) {
  const lights = walls.map(wall => wall.light).filter(Boolean);
  document.getElementById('all-walls').hidden = lights.length < 2;
  if (lights.length < 2 || dimming) return;
  const same = pick => lights.every(light => pick(light) === pick(lights[0]));
  const power = same(light => light.on) ? lights[0].on : null;
  for (const [action, on] of [['light-on', true], ['light-off', false]]) {
    const button = document.querySelector(`[data-action="${action}"]`);
    button.classList.toggle('btn-primary', power === on);
    button.classList.toggle('btn-secondary', power !== on);
    button.setAttribute('aria-pressed', power === on);
  }
  const level = Math.round(lights.reduce((sum, light) => sum + light.brightness, 0) / lights.length);
  document.getElementById('all-brightness').value = level;
  document.getElementById('all-brightness-value').textContent = same(light => light.brightness) ? `${level} %` : 'varies';
  const night = document.getElementById('all-night');
  night.indeterminate = !same(light => light.nightMode);
  night.checked = !night.indeterminate && lights[0].nightMode;
  document.getElementById('all-night-label').textContent = night.indeterminate ? 'Night mode (varies)' : 'Night mode';
}

async function setLight(change) {
  lightAsked++;
  try {
    const { data } = await api.post('/api/walls/light', change);
    if (data.silent.length) window.toast?.warning('Walls', `No answer from ${data.silent.join(', ')}.`);
  } finally {
    lightAsked++;
  }
  await refresh();
}

function dim(input) {
  document.getElementById('all-brightness-value').textContent = `${input.value} %`;
  clearTimeout(dimming);
  dimming = setTimeout(() => {
    dimming = null;
    setLight({ brightness: Number(input.value) }).catch(e => window.toast?.error('Brightness', e.message));
  }, 150);
}

/** Built once per wall, so the picture does not flicker when the numbers change. */
function newCard(wall) {
  const card = document.createElement('section');
  card.className = 'wall-card';
  card.dataset.wall = wall.id;
  const id = escapeHtml(wall.id);
  card.innerHTML = `
    <a class="wall-picture" href="${escapeHtml(pageOf(wall.id))}"><img alt="" hidden></a>
    <div class="wall-title">
      <span class="wall-dot"></span>
      <a class="wall-name" href="${escapeHtml(pageOf(wall.id))}"></a>
      <span class="wall-default" title="Answers panels and scripts that name no wall">default</span>
    </div>
    <div class="wall-meta settings-hint"></div>
    <div class="wall-actions">
      <button type="button" class="btn btn-small" data-action="rename" data-id="${id}">Rename</button>
      <button type="button" class="btn btn-small" data-action="restart" data-id="${id}">Restart</button>
      <button type="button" class="btn btn-small" data-action="default" data-id="${id}">Make default</button>
      <button type="button" class="btn btn-small btn-danger" data-action="remove" data-id="${id}">Remove</button>
    </div>`;
  const img = card.querySelector('img');
  img.addEventListener('load', () => { img.hidden = false; });
  img.addEventListener('error', () => { img.hidden = true; });
  return card;
}

function update(card, wall) {
  card.querySelector('.wall-name').textContent = wall.name;
  card.querySelector('.wall-dot').className = `wall-dot wall-dot-${wall.state}`;
  card.querySelector('.wall-default').hidden = !wall.default;
  card.querySelector('[data-action="default"]').hidden = wall.default;
  for (const button of card.querySelectorAll('[data-action]')) button.dataset.name = wall.name;
  card.querySelector('.wall-meta').textContent = [
    STATES[wall.state] ?? wall.state,
    wall.width ? `${wall.width} × ${wall.height}` : '',
    wall.light ? (wall.light.on ? `${wall.light.brightness} %` : 'off') + (wall.light.nightMode ? ' 🌙' : '') : '',
    wall.fps ? `${Math.round(wall.fps)} fps` : '',
    wall.output === 'network' ? wall.hosts.join(', ') || 'no panel yet' : wall.output,
    wall.memoryMb ? `${wall.memoryMb} MB` : ''
  ].filter(Boolean).join(' · ');
  const img = card.querySelector('img');
  if (wall.state === 'running') img.src = `${pageOf(wall.id)}api/preview/frame?t=${Date.now()}`;
  else img.hidden = true;
}

async function keepFresh() {
  try {
    if (!document.hidden) await refresh();
  } catch (error) {
    console.error('[WALLS]', error);
  }
  setTimeout(keepFresh, REFRESH_MS);
}

async function add(form) {
  const { data } = await api.post('/api/walls', { name: form.elements.name.value.trim(), host: form.elements.host.value.trim() });
  form.reset();
  window.toast?.success('Walls', `${data.name} is starting.`);
  await refresh();
}

async function restartAll() {
  const sure = await showConfirm(inContainer ? {
    title: 'Restart verpixeld?', confirmText: 'Restart', type: 'warning', icon: '↻',
    message: 'All walls stop for a moment. Docker starts verpixeld again if the restart policy is unless-stopped.'
  } : {
    title: 'Reboot this machine?', confirmText: 'Reboot', type: 'danger',
    message: 'All walls stop and the device restarts.'
  });
  if (!sure) return;
  await api.post('/api/system/reboot');
  window.toast?.show({ type: 'warning', title: 'Restarting…', message: 'This page reconnects when it is back.', duration: 10000 });
}

onReady(() => {
  initTheme();
  wire(document.getElementById('overview'), { submit: { 'add-wall': add } });
  wire(document.getElementById('all-walls'), {
    click: { 'light-on': () => setLight({ on: true }), 'light-off': () => setLight({ on: false }) },
    input: { brightness: dim },
    change: { night: el => setLight({ nightMode: el.checked }).catch(e => window.toast?.error('Night mode', e.message)) }
  });
  document.getElementById('restart-btn').addEventListener('click', () => restartAll().catch(e => window.toast?.error('Restart', e.message)));
  onAction(document.getElementById('wall-cards'), {
    rename: async ({ id, name }) => {
      const next = await showPrompt({ title: 'Rename wall', value: name, confirmText: 'Rename' });
      if (!next || next === name) return;
      await api.put(`/api/walls/${id}`, { name: next });
      await refresh();
    },
    restart: async ({ id }) => {
      await api.post(`/api/walls/${id}/restart`);
      await refresh();
    },
    default: async ({ id }) => {
      await api.put(`/api/walls/${id}/default`);
      await refresh();
    },
    remove: async ({ id, name }) => {
      const sure = await showConfirm({
        title: `Remove ${name}?`,
        message: 'It stops showing anything. Its layouts and settings stay in Data/Walls/_removed on the host.',
        confirmText: 'Remove', type: 'danger'
      });
      if (!sure) return;
      await api.del(`/api/walls/${id}`);
      await refresh();
    }
  });
  keepFresh();
});
