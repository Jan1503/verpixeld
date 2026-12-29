/* ============================================================================
   EXTENSION SETTINGS - the panel with everything the extension on a canvas offers

   Presets, actions, groups of settings and, as pages of their own, lists. Every change goes to the host at
   once, and what the host answers is shown: a preset or an action may set other parameters too, and the panel
   always says what the extension really does.
   ============================================================================ */

import { api } from '../core/api.js';
import {
  geoPickPlace, haPickDashboard, haPickEntity, haPickView, leafKind, readFieldValue, renderField, setupPageLink
} from './extension-management.js';
import { showConfirm } from '../ui/modal.js';
import { dataAttrs, escapeHtml, notifyError, valuesEqual, wire } from '../utils/helpers.js';

const APPLY_DELAY_MS = 200;
const FEW_SETTINGS = 8; // so few need no groups

const openGroups = new Map(); // extension -> names of its open groups, as long as the page is open

const isStructured = param => param.kind === 'List' || param.kind === 'Object';

const same = (a, b) => (a && typeof a === 'object') || (b && typeof b === 'object')
  ? JSON.stringify(a) === JSON.stringify(b)
  : valuesEqual(a, b);

/** A new list entry, each field at its default. */
function defaultItem(fields) {
  const fallback = { bool: () => false, number: f => f.minValue ?? 0, color: () => '#FFFFFFFF', enum: f => f.enumValues[0], text: () => '' };
  return Object.fromEntries(fields.map(f => [f.name, f.defaultValue ?? fallback[leafKind(f)](f)]));
}

/** What a list entry is called: the first text it has. */
function itemTitle(param, item, index) {
  const text = param.fields.filter(f => leafKind(f) === 'text').map(f => String(item[f.name] ?? '').trim()).find(Boolean);
  return text || `Entry ${index + 1}`;
}

export class SettingsPanel {
  /**
   * @param {HTMLElement} host - gets the panel
   * @param {string} canvas - the canvas whose extension it sets
   * @param {Function} onClose - called when somebody closes it
   */
  constructor(host, canvas, onClose) {
    this.canvas = canvas;
    this.address = `/api/canvas/${encodeURIComponent(canvas)}/extension`;
    this.onClose = onClose;
    this.pending = {};
    this.errors = {};
    this.changes = 0; // tells an answer of the host that is older than a change made here
    host.innerHTML = '<div class="ext-panel"></div>';
    this.root = host.firstElementChild; // stays usable for what is still to be sent when the panel is taken away
    this.wire();
  }

  async load() {
    const { data } = await api.get(this.address);
    this.extension = data.extension;
    this.settings = data.settings;
    this.params = data.extension.parameters;
    this.actions = data.extension.actions.filter(a => !a.hidden);
    this.path = []; // [] all settings, [parameter] a list or group, [parameter, index] an entry of a list
    this.render();
  }

  param(name) { return this.params.find(p => p.name === name); }

  id(param) { return 'set-' + param.name; }

  // ── pages ──

  render() {
    const [name, index] = this.path;
    const param = name && this.param(name);
    const title = !param ? this.extension.displayName
      : index === undefined ? param.displayName : itemTitle(param, this.settings[name][index], index);
    this.root.innerHTML = `
      <header class="ext-panel-head">
        ${param ? '<button type="button" class="le-ico" title="Back" aria-label="Back" data-action="back">‹</button>' : ''}
        <h3>${escapeHtml(title)}</h3>
        <button type="button" class="le-ico" title="Close" aria-label="Close" data-action="close">✕</button>
      </header>
      <div class="ext-panel-body">${param ? this.settingHtml(param) : this.mainHtml()}</div>
      <footer class="ext-panel-foot">
        <span>Changes apply at once</span>
        <button type="button" class="btn btn-small btn-secondary" title="Bring every setting back to its default" data-action="reset">Reset</button>
      </footer>`;
    this.root.querySelectorAll('details[data-group]').forEach(group =>
      group.addEventListener('toggle', () => this.open[group.open ? 'add' : 'delete'](group.dataset.group)));
    this.markPreset();
  }

  go(...path) {
    this.path = path;
    this.render();
    this.root.querySelector('.ext-panel-body').scrollTop = 0;
  }

  mainHtml() {
    return this.presetsHtml() + setupPageLink(this.extension, this.canvas) + this.actionsHtml() + this.groupsHtml();
  }

  presetsHtml() {
    if (!this.extension.presets.length) return '';
    const buttons = this.extension.presets.map(p =>
      `<button type="button" class="ext-chip" title="${escapeHtml(p.description)}"${dataAttrs({ action: 'preset', preset: p.id })}>${escapeHtml(p.name)}</button>`);
    return `<section class="ext-block"><h4>Presets</h4><div class="ext-chips">${buttons.join('')}</div></section>`;
  }

  actionsHtml() {
    if (!this.actions.length) return '';
    const [plain, asking] = [this.actions.filter(a => !a.arguments.length), this.actions.filter(a => a.arguments.length)];
    return `<section class="ext-block"><h4>Actions</h4>
      ${plain.length ? `<div class="ext-chips">${plain.map(a => this.actionButton(a, a.displayName)).join('')}</div>` : ''}
      ${asking.map(a => `<details class="ext-action">
        <summary title="${escapeHtml(a.description)}">${escapeHtml(a.displayName)}</summary>
        ${a.arguments.map(arg => renderField({ ...arg, displayName: arg.name + (arg.isOptional ? ' (optional)' : '') },
          arg.defaultValue, this.argumentId(a, arg), null)).join('')}
        ${this.actionButton(a, 'Run')}
      </details>`).join('')}
    </section>`;
  }

  actionButton(action, label) {
    const key = action.keyboardShortcut ? ` <kbd>${escapeHtml(action.keyboardShortcut.replaceAll('|', ' '))}</kbd>` : '';
    return `<button type="button" class="ext-chip" title="${escapeHtml(action.description)}"${dataAttrs({ action: 'invoke', name: action.name })}>${escapeHtml(label)}${key}</button>`;
  }

  argumentId(action, argument) { return `act-${action.name}-${argument.name}`; }

  groupsHtml() {
    if (!this.params.length) return '<p class="ext-empty">Nothing to set.</p>';
    const groups = Map.groupBy(this.params, p => p.group);
    const html = params => params.map(p => this.settingHtml(p)).join('');
    if (groups.size === 1 || this.params.length <= FEW_SETTINGS) return `<section class="ext-block">${html(this.params)}</section>`;
    this.open = openGroups.get(this.extension.name) ?? new Set([groups.keys().next().value]);
    openGroups.set(this.extension.name, this.open);
    return [...groups].map(([group, params]) => `<details class="ext-block" data-group="${escapeHtml(group)}"${this.open.has(group) ? ' open' : ''}>
      <summary>${escapeHtml(group)}</summary>${html(params)}</details>`).join('');
  }

  /** A setting on the page that is open, with the line for what is wrong with it. */
  settingHtml(param) {
    const error = this.errors[param.name] ?? '';
    return `<div data-setting="${escapeHtml(param.name)}">${this.controlHtml(param)}<p class="ext-error" role="alert"${error ? '' : ' hidden'}>${escapeHtml(error)}</p></div>`;
  }

  controlHtml(param) {
    const value = this.settings[param.name] ?? param.defaultValue;
    if (!isStructured(param)) return renderField(param, value, this.id(param), { action: 'setting', param: param.name });
    const [open, index] = this.path;
    if (open !== param.name) {
      const count = param.kind === 'List' ? (value ?? []).length : '';
      return `<button type="button" class="ext-nav" title="${escapeHtml(param.description)}"${dataAttrs({ action: 'open', param: param.name })}>
        <span>${escapeHtml(param.displayName)}</span><span class="ext-nav-count">${count}</span></button>`;
    }
    if (param.kind === 'List' && index === undefined) return this.listHtml(param, value ?? []);
    const values = param.kind === 'List' ? value[index] : value ?? {};
    return param.fields.map(f =>
      renderField(f, values[f.name] ?? f.defaultValue, `${this.id(param)}_${f.name}`, { action: 'setting', param: param.name })).join('');
  }

  listHtml(param, items) {
    const button = (action, label, title, disabled, data) =>
      `<button type="button" class="le-ico" title="${title}" aria-label="${title}"${disabled ? ' disabled' : ''}${dataAttrs({ action, param: param.name, ...data })}>${label}</button>`;
    const rows = items.map((item, index) => `<li>
      <button type="button" class="ext-nav"${dataAttrs({ action: 'open', param: param.name, index })}><span>${escapeHtml(itemTitle(param, item, index))}</span></button>
      ${button('item-move', '▲', 'Move up', index === 0, { index, dir: -1 })}
      ${button('item-move', '▼', 'Move down', index === items.length - 1, { index, dir: 1 })}
      ${button('item-remove', '✕', 'Remove', false, { index })}</li>`).join('');
    return `${param.description ? `<p class="ext-empty">${escapeHtml(param.description)}</p>` : ''}
      ${rows ? `<ul class="ext-items">${rows}</ul>` : ''}
      <button type="button" class="btn btn-small btn-secondary"${dataAttrs({ action: 'item-add', param: param.name })}>+ Add</button>`;
  }

  // ── what people do ──

  wire() {
    const edited = el => this.edited(this.param(el.dataset.param));
    wire(this.root, {
      click: {
        back: () => this.go(...this.path.slice(0, -1)),
        close: () => this.onClose(),
        open: el => this.go(el.dataset.param, ...(el.dataset.index === undefined ? [] : [Number(el.dataset.index)])),
        reset: () => this.reset(),
        preset: el => this.send(() => api.post(`${this.address}/presets/${encodeURIComponent(el.dataset.preset)}`)),
        invoke: el => this.invoke(this.actions.find(a => a.name === el.dataset.name)),
        'item-add': el => {
          const items = this.editItems(el, all => all.push(defaultItem(this.param(el.dataset.param).fields)));
          this.go(el.dataset.param, items.length - 1);
        },
        'item-remove': el => this.editItems(el, items => items.splice(Number(el.dataset.index), 1)),
        'item-move': el => this.editItems(el, items =>
          items.splice(Number(el.dataset.index) + Number(el.dataset.dir), 0, ...items.splice(Number(el.dataset.index), 1))),
        'ha-pick': el => haPickEntity(el.dataset.field, el.dataset.domain, el.dataset.multi === 'true'),
        'dashboard-pick': el => haPickDashboard(el.dataset.field),
        'view-pick': el => haPickView(el.dataset.field),
        'geo-pick': el => geoPickPlace(el.dataset.field)
      },
      input: { setting: edited },
      change: { setting: edited }
    });
  }

  edited(param) {
    if (!isStructured(param)) return this.change(param, readFieldValue(param, this.id(param)));
    const read = Object.fromEntries(param.fields.filter(f => !f.isReadOnly).map(f => [f.name, readFieldValue(f, `${this.id(param)}_${f.name}`)]));
    const [, index] = this.path;
    const value = this.settings[param.name];
    return this.change(param, index === undefined ? { ...value, ...read } : value.with(index, { ...value[index], ...read }));
  }

  editItems(button, edit) {
    const param = this.param(button.dataset.param);
    const items = [...(this.settings[param.name] ?? [])];
    edit(items);
    this.change(param, items);
    this.redraw(param);
    return items;
  }

  async reset() {
    const sure = await showConfirm({
      title: 'Reset settings',
      message: `Bring every setting of ${this.extension.displayName} back to its default? Texts, entities and lists are emptied too.`,
      confirmText: 'Reset'
    });
    if (sure && await this.send(() => api.del(`${this.address}/settings`))) this.go();
  }

  async invoke(action) {
    const values = action.arguments.map(a => readFieldValue(a, this.argumentId(action, a)));
    const done = await this.send(() => api.post(`${this.address}/actions/${encodeURIComponent(action.name)}`, { arguments: values }));
    if (done && typeof done.result === 'string') window.toast.success(action.displayName, done.result);
  }

  // ── to the host and back ──

  change(param, value) {
    this.changes++;
    this.settings[param.name] = value;
    this.pending[param.name] = value;
    this.markPreset();
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.flush(), APPLY_DELAY_MS);
  }

  /** Sends what is not sent yet. */
  async flush() {
    clearTimeout(this.timer);
    const changes = this.pending;
    this.pending = {};
    if (!Object.keys(changes).length) return;
    for (const name of Object.keys(changes)) this.showError(name, '');
    try {
      await this.exchange(() => api.patch(`${this.address}/settings`, changes));
    } catch (error) {
      const reasons = Object.entries(error.data?.detail ?? {});
      reasons.forEach(([name, reason]) => this.showError(name, reason));
      if (!reasons.length) notifyError('Extension', error);
    }
  }

  async send(request) {
    await this.flush();
    try {
      const data = await this.exchange(request);
      this.errors = {};
      return data;
    } catch (error) {
      notifyError('Extension', error);
      return null;
    }
  }

  /** Changes something on the host and shows its answer, unless something newer was changed here meanwhile. */
  async exchange(request) {
    const { changes } = this;
    try {
      const { data } = await request();
      if (changes === this.changes) this.show(data.settings);
      return data;
    } finally {
      this.changes++; // what refresh() asked for before this is out of date
    }
  }

  /** Follows what was changed elsewhere: by a remote control, in another window, or another extension altogether. */
  async refresh(extension) {
    if (!this.extension) return;
    if (extension !== this.extension.displayName) return this.load();
    const { changes } = this;
    const { data } = await api.get(this.address);
    // A value the host refused stays in its field, next to the reason.
    if (changes === this.changes && !Object.keys(this.errors).length) this.show(data.settings);
  }

  /** Takes over what the host says, but not in a field somebody is typing in. */
  show(settings) {
    for (const param of this.params) {
      if (param.name in this.pending || same(this.settings[param.name], settings[param.name])) continue;
      const row = this.row(param.name);
      if (row?.contains(document.activeElement) && document.activeElement.matches('input, select')) continue;
      this.settings[param.name] = settings[param.name];
      if (row) this.redraw(param);
    }
    this.markPreset();
  }

  /** The preset whose values are all set is the one that is on. */
  markPreset() {
    for (const button of this.root.querySelectorAll('[data-preset]')) {
      const { values } = this.extension.presets.find(p => p.id === button.dataset.preset);
      button.setAttribute('aria-pressed', Object.entries(values).every(([name, value]) => same(this.settings[name], value)));
    }
  }

  row(name) { return this.root.querySelector(`[data-setting="${CSS.escape(name)}"]`); }

  redraw(param) {
    const [name, index] = this.path;
    if (name === param.name && index >= this.settings[name].length) this.go(name); // the entry is gone
    else this.row(param.name).outerHTML = this.settingHtml(param);
  }

  showError(name, reason) {
    if (reason) this.errors[name] = reason;
    else delete this.errors[name];
    const line = this.row(name)?.querySelector('.ext-error');
    if (!line) return;
    line.textContent = reason;
    line.hidden = !reason;
  }
}
