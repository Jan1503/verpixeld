/* ============================================================================
   EXTENSION FIELDS - inputs for the values extensions, filters and effects take, and the pickers beside them
   ============================================================================ */

import { ICONS } from '../constants.js';
import { createColorInputWithAlpha, dataAttrs, escapeHtml, getColorWithAlpha, markerAttrs, onAction } from '../utils/helpers.js';

/**
 * Link to an extension's own setup page (ExtensionInfo.SetupPage), served by the host from the extension's
 * embedded Web/ files, with the canvas it should set up. Empty when the extension brings none.
 */
export function setupPageLink(extension, canvasName, cls = 'btn btn-small') {
  if (!extension || !extension.setupPage) return '';
  const href = `${window.API_BASE || ''}/extensions/${encodeURIComponent(extension.name)}/` +
    `${encodeURIComponent(extension.setupPage)}?canvas=${encodeURIComponent(canvasName)}`;
  return `<a class="${cls}" href="${escapeHtml(href)}" target="_blank" rel="noopener">Set up…</a>`;
}

/* ----------------------------------------------------------------------------
   Fields (scalar / enum / colour)
   ---------------------------------------------------------------------------- */

/** Normalises a field/param descriptor to a leaf widget kind. */
export function leafKind(field) {
  const k = (field.kind || '').toLowerCase();
  if (k === 'enum' || (field.isEnum && field.enumValues && field.enumValues.length)) return 'enum';
  if (k === 'color') return 'color';
  const t = field.parameterType || field.type || '';
  if (t.includes('Boolean') || t.includes('Bool')) return 'bool';
  if (t.includes('Single') || t.includes('Double') || t.includes('Float') ||
      t.includes('Int') || t.includes('Byte')) return 'number';
  const n = (field.name || '').toLowerCase();
  if (t.includes('SKColor') || n.endsWith('color') || n.endsWith('colour')) return 'color';
  return 'text';
}

/** A slider needs both ends; a number without them is typed in. */
const isBounded = field => field.minValue != null && field.maxValue != null;

/**
 * Renders only the input element for a leaf field. `marker` ({ action, ...data }, optional) is the
 * wire() marker the input fires: `input` for sliders and text, `change` for the rest.
 */
function renderLeafInput(field, value, fieldId, marker) {
  const k = leafKind(field);
  const evt = (k === 'number' || k === 'text') ? 'input' : 'change';
  const on = markerAttrs(evt, marker);

  if (k === 'number') {
    const t = field.parameterType || '';
    const isFloat = t.includes('Single') || t.includes('Double') || t.includes('Float');
    const min = field.minValue ?? '';
    const max = field.maxValue ?? '';
    const v = value ?? field.defaultValue ?? (min || 0);
    if (!isBounded(field))
      return `<input type="number" id="${fieldId}" min="${min}" max="${max}" step="${isFloat ? 'any' : 1}" value="${v}" ${on}>`;
    const step = isFloat ? ((max - min) / 100 || 0.01) : 1;
    return `<input type="range" id="${fieldId}" min="${min}" max="${max}" step="${step}" value="${v}" ${on}>`;
  }
  if (k === 'bool') {
    return `<input type="checkbox" id="${fieldId}" ${value ? 'checked' : ''} ${on}>`;
  }
  if (k === 'enum') {
    let h = `<select id="${fieldId}" ${on}>`;
    (field.enumValues || []).forEach(ev => {
      h += `<option value="${escapeHtml(ev)}" ${ev === value ? 'selected' : ''}>${escapeHtml(words(ev))}</option>`;
    });
    return h + `</select>`;
  }
  if (k === 'color') {
    return createColorInputWithAlpha(fieldId, value, marker);
  }
  const textInput = `<input type="text" id="${fieldId}" value="${value !== undefined ? escapeHtml(String(value)) : ''}" ${on}>`;
  if (isEntityField(field)) {
    const domain = haDomainFor(field);
    const multi = isMultiEntityField(field) ? 'true' : 'false';
    return `<span class="ha-entity-field">${textInput}<button type="button" class="btn btn-tiny" title="Pick entity"${dataAttrs({ action: 'ha-pick', field: fieldId, domain, multi })}>🔍</button></span>`;
  }
  if (field.name === 'Dashboard') {
    return `<span class="ha-entity-field">${textInput}<button type="button" class="btn btn-tiny" title="Pick dashboard"${dataAttrs({ action: 'dashboard-pick', field: fieldId })}>🔍</button></span>`;
  }
  // "View" is a plain text only next to a dashboard.
  if (field.name === 'View') {
    return `<span class="ha-entity-field">${textInput}<button type="button" class="btn btn-tiny" title="Pick view"${dataAttrs({ action: 'view-pick', field: fieldId })}>🔍</button></span>`;
  }
  if (isPlaceField(field)) {
    return `<span class="ha-entity-field">${textInput}<button type="button" class="btn btn-tiny" title="Search place"${dataAttrs({ action: 'geo-pick', field: fieldId })}>🔍</button></span>`;
  }
  return textInput;
}

function isEntityField(field) {
  const n = String(field.name || '').toLowerCase();
  return n === 'entityid' || n === 'entities' || n.endsWith('entity') || n.endsWith('entities') || n.includes('entity');
}

function isMultiEntityField(field) {
  const n = String(field.name || '').toLowerCase();
  return n === 'entities' || n.endsWith('entities');
}

function isPlaceField(field) {
  const n = String(field.name || '').toLowerCase();
  return n === 'location' || n === 'locationlabel' || n === 'latitude' || n === 'longitude' || n === 'city' || n === 'place';
}

function haDomainFor(field) {
  const n = String(field.name || '').toLowerCase();
  const blob = (n + ' ' + (field.displayName || '') + ' ' + (field.description || '')).toLowerCase();
  if (blob.includes('weather.' ) || blob.includes('weather *') || n.includes('weather')) return 'weather';
  if (blob.includes('climate.') || n.includes('climate')) return 'climate';
  if (blob.includes('media_player') || n.includes('media')) return 'media_player';
  if (blob.includes('binary_sensor')) return 'binary_sensor';
  if (blob.includes('depart') || blob.includes('hvv') || blob.includes('hafas')) return 'sensor';
  if (n.endsWith('entity') || n === 'entityid' || n === 'entities' || blob.includes('sensor') || blob.includes('power') || blob.includes('numeric') || blob.includes('pickup'))
    return 'sensor';
  return '';
}

/** Names from code as words: WeekdayDayMonth -> Weekday Day Month. */
const words = name => name.replace(/([a-z0-9])([A-Z])/g, '$1 $2');

/** A number with its unit, short enough for the space beside a slider. */
const readout = (value, unit) => `${Number(Number(value).toFixed(2))}${unit ? ' ' + unit : ''}`;

/** A field with its name, its control and, behind the question mark, what it is for. */
export function renderField(field, value, fieldId, marker) {
  const kind = leafKind(field);
  const name = escapeHtml(field.displayName || field.name);
  const help = field.description
    ? '<button type="button" class="ext-help" aria-expanded="false" aria-label="What is this?" data-field-help>?</button>' : '';
  const slider = kind === 'number' && !field.isReadOnly && isBounded(field);
  const control = field.isReadOnly
    ? `<span class="ext-field-value">${escapeHtml(String(value ?? ''))}</span>`
    : renderLeafInput(field, value, fieldId, marker);
  return `<div class="ext-field ext-field-${kind}">
    <div class="ext-field-name"><label for="${kind === 'color' ? fieldId + '-color' : fieldId}">${name}</label>${help}</div>
    <div class="ext-field-control">${control}${slider
      ? `<output for="${fieldId}" data-unit="${escapeHtml(field.unit ?? '')}">${escapeHtml(readout(value ?? field.defaultValue ?? field.minValue, field.unit))}</output>` : ''}</div>
    ${help && `<p class="ext-help-text" hidden>${escapeHtml(field.description)}</p>`}
  </div>`;
}

// Wherever fields are shown, sliders say their value and the question mark opens the description.
document.addEventListener('input', event => {
  const output = event.target.type === 'range' && event.target.closest('.ext-field-control')?.querySelector(':scope > output');
  if (output) output.textContent = readout(event.target.value, output.dataset.unit);
});
document.addEventListener('click', event => {
  const button = event.target.closest('[data-field-help]');
  if (!button) return;
  const text = button.closest('.ext-field').querySelector('.ext-help-text');
  text.hidden = !text.hidden;
  button.setAttribute('aria-expanded', String(!text.hidden));
});

/** Reads one leaf field's value from the DOM, coerced to the right JS type. */
export function readFieldValue(field, fieldId) {
  const k = leafKind(field);
  if (k === 'color') return getColorWithAlpha(fieldId);
  const el = document.getElementById(fieldId);
  if (!el) return field.defaultValue;
  if (k === 'bool') return el.checked;
  if (k === 'number') {
    const t = field.parameterType || '';
    const isFloat = t.includes('Single') || t.includes('Double') || t.includes('Float');
    const v = isFloat ? parseFloat(el.value) : parseInt(el.value);
    return isNaN(v) ? el.value : v;
  }
  return el.value;
}

// ── Home Assistant entity picker ───────────────────────────────────────────
const HA_DOMAINS = ['', 'sensor', 'weather', 'climate', 'media_player', 'binary_sensor', 'light', 'switch'];

export async function haPickEntity(fieldId, domain, multi) {
  const target = document.getElementById(fieldId);
  if (!target) return;
  domain = domain || '';
  multi = !!multi;

  document.getElementById('ha-pick-modal')?.remove();
  const chips = HA_DOMAINS.map(d => {
    const label = d || 'All';
    const on = d === domain ? ' active' : '';
    return `<button type="button" class="ha-pick-chip${on}" data-domain="${d}">${label}</button>`;
  }).join('');
  const html = `
    <div class="modal-overlay" id="ha-pick-modal">
      <div class="modal-content" style="max-width:560px;">
        <div class="modal-header">
          <h2>${multi ? 'Add Home Assistant entity' : 'Pick Home Assistant entity'}</h2>
          <button class="modal-close" data-action="close">${typeof ICONS !== 'undefined' ? ICONS.CLOSE : '✕'}</button>
        </div>
        <div class="modal-body">
          <input type="text" id="ha-pick-search" class="ha-pick-search" placeholder="Search by name…" autocomplete="off">
          <div class="ha-pick-chips">${chips}</div>
          <div class="ha-pick-list" id="ha-pick-list"><p class="text-muted">Loading…</p></div>
        </div>
      </div>
    </div>`;
  document.body.insertAdjacentHTML('beforeend', html);
  onAction(document.getElementById('ha-pick-modal'), {
    close: () => haPickClose(),
    choose: d => haPickChoose(fieldId, d.entity, multi)
  });

  const search = document.getElementById('ha-pick-search');
  const list = document.getElementById('ha-pick-list');
  let currentDomain = domain;
  let timer = null;

  document.querySelectorAll('#ha-pick-modal .ha-pick-chip').forEach(btn => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('#ha-pick-modal .ha-pick-chip').forEach(b => b.classList.toggle('active', b === btn));
      currentDomain = btn.dataset.domain || '';
      load(search.value.trim());
    });
  });

  async function load(q) {
    try {
      const qs = [];
      if (q) qs.push('q=' + encodeURIComponent(q));
      if (currentDomain) qs.push('domain=' + encodeURIComponent(currentDomain));
      const res = await window.api.get('/api/homeassistant/entities' + (qs.length ? '?' + qs.join('&') : ''));
      const items = (res && res.data) || [];
      if (!items.length) {
        let hint = 'No matching entities.';
        try {
          const st = await window.api.get('/api/homeassistant/status');
          if (st && st.data && st.data.connected === false)
            hint = 'Home Assistant is not connected. Enable it in Settings, then come back.';
          else if (st && st.data && !st.data.entityCount)
            hint = 'Connected, but no entities yet — wait a moment for the snapshot.';
        } catch (e) { /* ignore */ }
        list.innerHTML = `<p class="text-muted">${hint}</p>`;
        return;
      }
      list.innerHTML = items.slice(0, 250).map(e => {
        const name = e.friendlyName || e.entityId;
        const meta = [(e.state ?? '') + (e.unit ? ' ' + e.unit : ''), e.entityId].filter(Boolean).join(' · ');
        return `<button type="button" class="ha-pick-item"${dataAttrs({ action: 'choose', entity: e.entityId })}>
          <span class="ha-pick-name">${escapeHtml(name)}</span>
          <span class="ha-pick-meta">${escapeHtml(meta)}</span>
        </button>`;
      }).join('');
    } catch (e) {
      list.innerHTML = '<p class="text-muted">Failed to load entities.</p>';
    }
  }

  search.addEventListener('input', () => {
    clearTimeout(timer);
    timer = setTimeout(() => load(search.value.trim()), 150);
  });
  await load('');
  search.focus();
}

function haPickChoose(fieldId, entityId, multi) {
  const target = document.getElementById(fieldId);
  if (target) {
    if (multi) {
      const cur = (target.value || '').split(',').map(s => s.trim()).filter(Boolean);
      if (!cur.includes(entityId)) cur.push(entityId);
      target.value = cur.join(', ');
    } else {
      target.value = entityId;
    }
    target.dispatchEvent(new Event('input', { bubbles: true }));
    target.dispatchEvent(new Event('change', { bubbles: true }));
  }
  haPickClose();
}

function haPickClose() {
  document.getElementById('ha-pick-modal')?.remove();
}

/** Lists the dashboards of Home Assistant for the extension "HA Dashboard". */
export const haPickDashboard = fieldId => haPickFromDashboards(fieldId, 'Pick a dashboard', items =>
  items.map(d => ({ value: d.path, name: d.title, meta: d.path || 'default dashboard' })));

/** Lists the views of the dashboard that is chosen in the field next to it. */
export const haPickView = fieldId => haPickFromDashboards(fieldId, 'Pick a view', items => {
  const chosen = (document.getElementById(fieldId.replace(/View$/, 'Dashboard'))?.value || '').trim();
  const views = items.find(d => d.path === chosen)?.views || [];
  return [{ value: '', name: 'All in turn', meta: 'Seconds Per Page says how long each one stays' },
    ...views.map(v => ({ value: v.view, name: v.title, meta: v.view }))];
});

async function haPickFromDashboards(fieldId, title, choices) {
  if (!document.getElementById(fieldId)) return;
  document.getElementById('ha-pick-modal')?.remove();
  document.body.insertAdjacentHTML('beforeend', `
    <div class="modal-overlay" id="ha-pick-modal">
      <div class="modal-content" style="max-width:520px;">
        <div class="modal-header">
          <h2>${escapeHtml(title)}</h2>
          <button class="modal-close" data-action="close">${typeof ICONS !== 'undefined' ? ICONS.CLOSE : '✕'}</button>
        </div>
        <div class="modal-body">
          <div class="ha-pick-list" id="ha-pick-list"><p class="text-muted">Loading…</p></div>
        </div>
      </div>
    </div>`);
  onAction(document.getElementById('ha-pick-modal'), {
    close: () => haPickClose(),
    choose: d => haPickChoose(fieldId, d.value, false)
  });
  const list = document.getElementById('ha-pick-list');
  try {
    const items = (await window.api.get('/api/homeassistant/dashboards'))?.data || [];
    // Those with made-up values are there without Home Assistant.
    const own = items.some(d => !d.path.endsWith('-demo'));
    list.innerHTML = items.length
      ? choices(items).map(c => `<button type="button" class="ha-pick-item"${dataAttrs({ action: 'choose', value: c.value })}>
          <span class="ha-pick-name">${escapeHtml(c.name)}</span>
          <span class="ha-pick-meta">${escapeHtml(c.meta)}</span>
        </button>`).join('') + (own ? '' : '<p class="text-muted">Home Assistant is not connected, so there are only examples. Enable it in Settings for your own home.</p>')
      : '<p class="text-muted">Home Assistant is not connected. Enable it in Settings, then come back.</p>';
  } catch (e) {
    list.innerHTML = '<p class="text-muted">Failed to load the dashboards.</p>';
  }
}

// ── Place search (Nominatim via the host) ──────────────────────────────────
export async function geoPickPlace(fieldId) {
  const target = document.getElementById(fieldId);
  if (!target) return;

  document.getElementById('ha-pick-modal')?.remove();
  const html = `
    <div class="modal-overlay" id="ha-pick-modal">
      <div class="modal-content" style="max-width:520px;">
        <div class="modal-header">
          <h2>Search place</h2>
          <button class="modal-close" data-action="close">${typeof ICONS !== 'undefined' ? ICONS.CLOSE : '✕'}</button>
        </div>
        <div class="modal-body">
          <input type="text" id="ha-pick-search" class="ha-pick-search" placeholder="City, region, address…" autocomplete="off">
          <div class="ha-pick-list" id="ha-pick-list"><p class="text-muted">Type at least two letters.</p></div>
        </div>
      </div>
    </div>`;
  document.body.insertAdjacentHTML('beforeend', html);
  onAction(document.getElementById('ha-pick-modal'), { close: () => haPickClose() });

  const search = document.getElementById('ha-pick-search');
  const list = document.getElementById('ha-pick-list');
  let timer = null;
  const seed = (target.value || '').trim();
  if (seed && !/^-?\d+(\.\d+)?$/.test(seed)) search.value = seed;

  async function load(q) {
    if (!q || q.length < 2) {
      list.innerHTML = '<p class="text-muted">Type a city or place name.</p>';
      return;
    }
    try {
      const res = await window.api.get('/api/geo/search?q=' + encodeURIComponent(q));
      const items = (res && res.data) || [];
      if (!items.length) {
        list.innerHTML = '<p class="text-muted">No places found.</p>';
        return;
      }
      list.innerHTML = items.map((p, i) => {
        return `<button type="button" class="ha-pick-item" data-idx="${i}">
          <span class="ha-pick-name">${escapeHtml(p.name || p.displayName)}</span>
          <span class="ha-pick-meta">${escapeHtml(p.displayName || '')}</span>
        </button>`;
      }).join('');
      list.querySelectorAll('.ha-pick-item').forEach((btn, i) => {
        btn.addEventListener('click', () => geoPickChoose(fieldId, items[i]));
      });
    } catch (e) {
      list.innerHTML = '<p class="text-muted">Place search failed.</p>';
    }
  }

  search.addEventListener('input', () => {
    clearTimeout(timer);
    timer = setTimeout(() => load(search.value.trim()), 200);
  });
  if (search.value.trim().length >= 2) await load(search.value.trim());
  search.focus();
}

function geoPickChoose(fieldId, place) {
  const lat = String(place.lat ?? '');
  const lon = String(place.lon ?? '');
  const name = place.name || place.displayName || '';
  const prefix = fieldId.replace(/(LocationLabel|Location|Latitude|Longitude|City|Place)$/i, '');
  const fill = (suffix, value) => {
    const el = document.getElementById(prefix + suffix) || document.getElementById(suffix);
    if (!el || value === '') return;
    el.value = value;
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
  };
  fill('Location', name);
  fill('LocationLabel', name);
  fill('City', name);
  fill('Place', name);
  fill('Latitude', lat);
  fill('Longitude', lon);
  // If the button was on lat/lon itself, still write the clicked field.
  const target = document.getElementById(fieldId);
  if (target && /latitude/i.test(fieldId)) target.value = lat;
  if (target && /longitude/i.test(fieldId)) target.value = lon;
  if (target && /location|city|place/i.test(fieldId) && !/latitude|longitude/i.test(fieldId)) target.value = name;
  if (target) {
    target.dispatchEvent(new Event('input', { bubbles: true }));
    target.dispatchEvent(new Event('change', { bubbles: true }));
  }
  haPickClose();
}
