/* ============================================================================
   AUDIO OUTPUT & BLUETOOTH - Manage audio outputs and Bluetooth speakers
   ============================================================================ */

import { API_BASE } from '../constants.js';
import { api } from '../core/api.js';
import { showConfirm } from '../ui/modal.js';
import { escapeHtml, notifyError, onReady, wire } from '../utils/helpers.js';

let audioSystemStatus = {
  pulseAudioAvailable: false,
  bluetoothAdapterPresent: false,
  bluetoothPoweredOn: false,
  bluetoothAvailable: false,
  defaultSink: '',
  availableSinks: [],
  pairedDevices: []
};

// The panels of all walls, with the walls they can show and how they show them (/api/panels).
let panelState = { data: [], walls: [], picture: null };

let isScanning = false;
let audioEventSource = null;

/**
 * Initialize audio output management
 */
async function initAudioOutput() {
  await Promise.all([refreshAudioStatus(), refreshPanels()]);
  
  // Connect to SSE for real-time audio updates
  connectAudioSSE();
}

/**
 * Connect to Server-Sent Events for real-time audio updates
 * This provides instant volume/sink change notifications without polling
 */
function connectAudioSSE() {
  if (audioEventSource) {
    audioEventSource.close();
  }
  
  try {
    audioEventSource = new EventSource(`${API_BASE}/api/audio/events`);
    
    audioEventSource.addEventListener('sink-change', async (event) => {
      // Sink changed (volume, mute, etc.) - refresh status silently
      await refreshAudioStatusSilent();
    });
    
    audioEventSource.onerror = () => {
      // Connection error - will auto-retry, or reconnect manually if closed
      if (audioEventSource.readyState === EventSource.CLOSED) {
        setTimeout(connectAudioSSE, 5000);
      }
    };
  } catch (error) {
    // SSE not supported or connection failed - fall back to manual refresh
  }
}

/**
 * Disconnect from audio SSE
 */
function disconnectAudioSSE() {
  if (audioEventSource) {
    audioEventSource.close();
    audioEventSource = null;
    console.log('[AUDIO-SSE] Disconnected');
  }
}

/**
 * Refresh audio status silently (no loading indicator, no console spam)
 * Used by SSE to update UI without disruption
 */
async function refreshAudioStatusSilent() {
  try {
    const result = await api.get('/api/audio/status');
    if (result.data) {
      audioSystemStatus = result.data;
      
      // Update UI without "loading" states
      updateAudioStatusDisplay();
      updateAudioOutputList();
      if (audioSystemStatus.bluetoothPoweredOn) {
        updateBluetoothDevicesList();
      }
      
      // Also update mini-player volume slider if present
      const volumeSlider = document.getElementById('media-volume-slider');
      const defaultSink = audioSystemStatus.availableSinks?.find(s => s.isDefault);
      if (volumeSlider && defaultSink && window.mediaState) {
        window.mediaState.volume = defaultSink.volume;
        if (volumeSlider.value != defaultSink.volume) {
          volumeSlider.value = defaultSink.volume;
        }
      }
      syncBoardVolume(defaultSink);
    }
  } catch {
    return;
  }
}

/**
 * Refresh audio system status (full refresh with loading indicators)
 */
async function refreshAudioStatus() {
  const statusContainer = document.getElementById('audio-system-status');
  const outputSection = document.getElementById('audio-output-section');
  const bluetoothSection = document.getElementById('bluetooth-section');
  const notAvailable = document.getElementById('audio-not-available');
  
  if (statusContainer) {
    statusContainer.innerHTML = '<div class="audio-status-loading">Loading audio system status...</div>';
  }
  
  try {
    const result = await api.get('/api/audio/status');
    if (result.data) {
      audioSystemStatus = result.data;
      console.log('[AUDIO] Status refreshed, sinks:', audioSystemStatus.availableSinks?.map(s => `${s.name}:${s.volume}%`));
      
      // Show/hide sections based on availability
      if (outputSection) outputSection.style.display = 'block';
      if (bluetoothSection) {
        // Show Bluetooth section if adapter is present (even if off - we can show power button)
        bluetoothSection.style.display = audioSystemStatus.bluetoothAdapterPresent ? 'block' : 'none';
      }
      if (notAvailable) {
        notAvailable.style.display = audioSystemStatus.pulseAudioAvailable ? 'none' : 'block';
      }
      
      // Update status display
      updateAudioStatusDisplay();
      updateAudioOutputList();
      syncBoardVolume();
      
      // Update Bluetooth devices
      if (audioSystemStatus.bluetoothPoweredOn) {
        updateBluetoothDevicesList();
      } else {
        // Show message when Bluetooth is off
        const pairedContainer = document.getElementById('bluetooth-paired-devices');
        if (pairedContainer && audioSystemStatus.bluetoothAdapterPresent) {
          pairedContainer.innerHTML = '<p class="text-muted">Power on Bluetooth to see paired devices</p>';
        }
      }
    }
  } catch (error) {
    console.error('Failed to get audio status:', error);
    if (statusContainer) {
      statusContainer.innerHTML = '<div class="audio-status-error">Failed to connect to audio service</div>';
    }
  }
}

/**
 * Update the audio system status display
 */
function updateAudioStatusDisplay() {
  const container = document.getElementById('audio-system-status');
  if (!container) return;
  
  const pulseStatus = audioSystemStatus.pulseAudioAvailable 
    ? '<span class="status-ok">\u2705 PulseAudio</span>'
    : '<span class="status-warn">\u274C PulseAudio</span>';
  
  let btStatus;
  if (audioSystemStatus.bluetoothPoweredOn) {
    btStatus = '<span class="status-ok">\u2705 Bluetooth</span>';
  } else if (audioSystemStatus.bluetoothAdapterPresent) {
    btStatus = `
      <span class="status-warn">\u26A0\uFE0F Bluetooth off</span>
      <button class="btn btn-small btn-primary" data-action="bt-power-on" style="margin-left: 8px;">
        \u26A1 Power On
      </button>
    `;
  } else {
    btStatus = '<span class="status-warn">\u274C No Bluetooth</span>';
  }
  
  container.innerHTML = `
    <div class="audio-status-badges">
      ${pulseStatus}
      ${btStatus}
    </div>
  `;
}

/**
 * Update the audio output list
 */
function updateAudioOutputList() {
  const container = document.getElementById('audio-output-list');
  if (!container) return;
  
  // The panels have their own section; here only this host's own outputs (sound card, HDMI, Bluetooth).
  const local = (audioSystemStatus.availableSinks || []).filter(s => !s.name?.startsWith('pixtone:'));
  if (local.length === 0) {
    container.innerHTML = '<p class="text-muted">No audio output on this host. The sound plays on the panels.</p>';
    syncBoardVolume();
    return;
  }

  const html = local.map(sink => {
    const isActive = sink.isDefault;
    const typeIcon = getAudioTypeIcon(sink.type);
    const muteIcon = sink.isMuted ? '\u{1F507}' : '\u{1F50A}';
    
    return `
      <div class="audio-output-item ${isActive ? 'active' : ''}" data-sink="${escapeHtml(sink.name)}">
        <div class="audio-output-info">
          <span class="audio-output-icon">${typeIcon}</span>
          <div class="audio-output-details">
            <span class="audio-output-name">${escapeHtml(sink.description || sink.name)}</span>
            <span class="audio-output-type">${escapeHtml(sink.type)}</span>
          </div>
        </div>
        <div class="audio-output-controls">
          <span class="audio-output-volume">${muteIcon} ${sink.volume}%</span>
          ${!isActive ? `<button class="btn btn-small btn-primary" data-action="use-sink" data-sink="${escapeHtml(sink.name)}">Use</button>` : '<span class="audio-output-active-badge">Active</span>'}
        </div>
      </div>
    `;
  }).join('');
  
  container.innerHTML = html;
  syncBoardVolume();
}

/**
 * Get icon for audio output type
 */
function getAudioTypeIcon(type) {
  switch (type) {
    case 'Network':
    case 5: return '\u{1F50A}';
    case 'Bluetooth': return '\u{1F4F6}';
    case 'HDMI': return '\u{1F5A5}\uFE0F';
    case 'USB': return '\u{1F50C}';
    case 'Analog': return '\u{1F3A7}';
    default: return '\u{1F50A}';
  }
}

/**
 * Set the default audio output
 */
async function setAudioOutput(sinkName) {
  try {
    window.toast.info('Audio', 'Switching audio output...');
    
    const result = await api.post(`/api/audio/output?sinkName=${encodeURIComponent(sinkName)}`);
    
    window.toast.success('Audio', result.message);
    await refreshAudioStatus();
  } catch (error) {
    console.error('Failed to set audio output:', error);
    window.toast.error('Audio', 'Failed to set audio output');
  }
}

async function addPixTonePanel() {
  const ip = (document.getElementById('pixtone-host')?.value || '').trim();
  if (!/^\d{1,3}(\.\d{1,3}){3}$/.test(ip)) {
    window.toast.error('Audio', 'Enter an IPv4 address');
    return;
  }
  try {
    const result = await api.post('/api/audio/pixtone/panels?host=' + encodeURIComponent(ip));
    if (!result.success) throw new Error(result.error || 'Could not add the panel');
    showPanels(result, true);
  } catch (error) {
    notifyError('Audio', error);
  }
}

/* ---- Panels: one card per board, screens first, then speakers ---- */

const PANEL_TYPES = {
  p4:         { icon: '\u{1F5A5}️', label: 'Regie panel · 10.1"' },
  reterminal: { icon: '\u{1F4DF}',       label: 'reTerminal · 5"' },
  rp35:       { icon: '\u{1F39B}️', label: 'Audio panel · 3.5"' },
  rp28:       { icon: '\u{1F39B}️', label: 'Audio panel · 2.8"' },
  speaker:    { icon: '\u{1F4FB}',       label: 'Speaker' },
  panel:      { icon: '\u{1F4E1}',       label: 'Board' }
};

function panelType(p) {
  const t = PANEL_TYPES[p.type] || PANEL_TYPES.panel;
  if (p.type === 'speaker' && p.screen === 1) return { ...t, label: 'Speaker · small screen' };
  return t;
}

function ago(seconds) {
  if (seconds < 60) return seconds + ' s';
  if (seconds < 3600) return Math.round(seconds / 60) + ' min';
  if (seconds < 86400) return Math.round(seconds / 3600) + ' h';
  return Math.round(seconds / 86400) + ' d';
}

function uptime(seconds) {
  const d = Math.floor(seconds / 86400), h = Math.floor(seconds % 86400 / 3600), m = Math.floor(seconds % 3600 / 60);
  if (d) return `${d} d ${h} h`;
  if (h) return `${h} h ${m} min`;
  return `${m} min`;
}

/** Wi-Fi bars from the signal in dBm, or the cable. */
function linkHtml(p) {
  if (p.link === 'lan') return '<span class="panel-link" title="Cable">\u{1F50C} Cable</span>';
  if (p.link !== 'wifi' && !p.rssi) return '';
  if (!p.rssi) return '<span class="panel-link">Wi-Fi</span>';
  const bars = p.rssi >= -55 ? 4 : p.rssi >= -65 ? 3 : p.rssi >= -75 ? 2 : 1;
  const level = [1, 2, 3, 4].map(i => `<i class="${i <= bars ? 'on' : ''}"></i>`).join('');
  return `<span class="panel-link panel-link-${bars}" title="Wi-Fi ${p.rssi} dBm"><span class="panel-bars">${level}</span>${p.rssi} dBm</span>`;
}

/** Which wall the panel shows and whose sound it plays. The two do not depend on each other. */
function wallPicks(p, host) {
  const option = (id, name, chosen) => `<option value="${escapeHtml(id)}" ${chosen ? 'selected' : ''}>${escapeHtml(name)}</option>`;
  const options = chosen => panelState.walls.map(w => option(w.id, w.name, w.id === chosen)).join('');
  const shows = p.type === 'speaker' ? '' : `
      <label class="pixtone-panel-opt" title="The wall it shows and controls">
        <span>Shows</span>
        <select class="settings-select" data-change="panel-wall" data-host="${host}" ${p.enabled ? '' : 'disabled'}>${options(p.wall)}</select>
      </label>`;
  return `${shows}
      <label class="pixtone-panel-opt" title="The wall whose sound it plays (several panels only in different rooms)">
        <span>Sound</span>
        <select class="settings-select" data-change="panel-sound" data-host="${host}" ${p.enabled ? '' : 'disabled'}>
          ${option('', 'None', !p.soundWall)}${options(p.soundWall)}
        </select>
      </label>`;
}

function panelCard(p, openWidth) {
  const t = panelType(p);
  const host = escapeHtml(p.host);
  const state = !p.enabled ? 'off' : p.online ? 'online' : 'offline';
  const name = p.name && p.name !== p.host ? escapeHtml(p.name) : host;
  const meta = [];
  if (p.online) {
    const link = linkHtml(p);
    if (link) meta.push(link);
    if (p.uptime >= 0) meta.push(`<span title="Running since">up ${uptime(p.uptime)}</span>`);
    if (p.latencyMs > 0) meta.push(`<span title="Delay of the sound on the board">${p.latencyMs} ms</span>`);
  } else if (p.enabled) {
    meta.push(`<span class="panel-away">${p.lastSeenSeconds == null ? 'Not reached yet' : 'Last seen ' + ago(p.lastSeenSeconds) + ' ago'}</span>`);
  } else {
    meta.push('<span>Off</span>');
  }
  if (p.version) meta.push(`<span>${escapeHtml(p.version)}</span>`);
  meta.push(`<span>${host}</span>`);
  const standIn = p.enabled && p.type !== 'speaker' && p.shows && p.shows !== p.wall
    && panelState.walls.find(w => w.id === p.shows);
  if (standIn) meta.push(`<span class="panel-away">Shows ${escapeHtml(standIn.name)} while its wall is down</span>`);

  const toggle = (action, on, label, title) => `
      <label class="pixtone-panel-opt" title="${title}">
        <span>${label}</span>
        <span class="toggle-switch">
          <input type="checkbox" data-change="${action}" data-host="${host}" ${on ? 'checked' : ''}>
          <span class="toggle-slider"></span>
        </span>
      </label>`;
  const hasScreen = p.type !== 'speaker';
  // Only the RGB565 boards take a picture width; it follows the board unless set here.
  const widthPick = hasScreen && !p.jpeg && p.screen >= 2 ? `
      <details class="panel-advanced" data-host="${host}" ${openWidth ? 'open' : ''}>
        <summary>Advanced</summary>
        <label class="pixtone-panel-opt">
          <span>Picture width</span>
          <select class="settings-select" data-change="panel-width" data-host="${host}">
            <option value="0" ${!p.previewWidth ? 'selected' : ''}>Automatic (${p.width})</option>
            ${[160, 240, 480].map(w => `<option value="${w}" ${p.previewWidth === w ? 'selected' : ''}>${w}</option>`).join('')}
          </select>
        </label>
      </details>` : '';
  const web = p.webPort || 5000;
  return `
    <div class="panel-card ${state === 'online' ? '' : 'is-' + state}">
      <div class="panel-card-icon" aria-hidden="true">${t.icon}</div>
      <div class="panel-card-main">
        <div class="panel-card-head">
          <span class="pixtone-panel-dot ${state}" title="${state}"></span>
          <span class="panel-card-name">${name}</span>
          <span class="panel-card-type">${escapeHtml(t.label)}</span>
          ${p.primary && p.audio ? '<span class="audio-output-active-badge">Main sound</span>' : ''}
        </div>
        <div class="panel-card-meta">${meta.join('<span class="panel-sep">·</span>')}</div>
        <div class="pixtone-panel-opts">
          ${toggle('panel-enabled', p.enabled, 'On', 'Off: it belongs to no wall')}
          ${panelState.walls.length > 1 ? wallPicks(p, host)
            : toggle('panel-audio', p.audio, 'Sound here', 'Plays the sound (several only in different rooms)')}
          ${hasScreen ? toggle('panel-follow', p.followsWall, 'Dim with wall', 'The screen follows the wall brightness and night mode') : ''}
        </div>
        ${widthPick}
      </div>
      <div class="panel-card-actions">
        <a class="btn btn-small btn-secondary" href="http://${host}:${web}/" target="_blank" rel="noopener" title="Open the board's own page">Page ↗</a>
        <button class="btn btn-small btn-secondary" data-action="remove-pix-tone-panel" data-host="${host}" title="Remove">✕</button>
      </div>
    </div>`;
}

/** The panel cards, the count in the section title and the "plays on" line under Audio Output. */
function renderPanels(force = false) {
  const host = document.getElementById('pixtone-panels');
  const panels = panelState.data;
  const soundOn = document.getElementById('pixtone-sound-on');
  if (soundOn) {
    const names = panels.filter(p => p.enabled && p.audio).map(p => p.name || p.host);
    soundOn.textContent = names.length ? 'Plays on: ' + names.join(', ') + '. Choose the panels under Panels.'
      : 'No panel plays this wall\'s sound. Choose one under Panels.';
  }
  const count = document.getElementById('panels-count');
  if (count) count.textContent = panels.length ? `${panels.filter(p => p.enabled && p.online).length}/${panels.length} online` : '';
  if (!host) return;
  // Do not pull an open select out from under the user.
  if (!force && host.contains(document.activeElement) && document.activeElement.tagName === 'SELECT') return;
  if (!panels.length) {
    host.innerHTML = '<p class="text-muted">No panel yet. Scan, or type an address below.</p>';
    return;
  }
  const open = new Set([...host.querySelectorAll('details.panel-advanced[open]')].map(d => d.dataset.host));
  const screens = panels.filter(p => p.type !== 'speaker');
  const speakers = panels.filter(p => p.type === 'speaker');
  const group = (title, list) => list.length
    ? `<h4 class="audio-section-title">${title}</h4><div class="panel-card-list">${list.map(p => panelCard(p, open.has(p.host))).join('')}</div>`
    : '';
  host.innerHTML = group('Screens', screens) + group('Speakers', speakers);
}

function showPanels(result, force = false) {
  panelState = result;
  renderPanels(force);
  renderPicture();
}

async function refreshPanels() {
  try {
    const result = await api.get('/api/panels');
    if (result.success) showPanels(result);
  } catch { /* next time */ }
}

const updatePanel = (host, query) => changePanel(`/api/audio/pixtone/panels/${encodeURIComponent(host)}?${query}`);
const movePanel = (host, what, wall) => changePanel(`/api/panels/${encodeURIComponent(host)}/${what}?id=${encodeURIComponent(wall)}`);

async function changePanel(path) {
  try {
    const result = await api.post(path);
    if (!result.success) throw new Error(result.error || 'Could not change the panel');
    showPanels(result, true);
    // The output list marks the board that plays the sound.
    await refreshAudioStatusSilent();
  } catch (error) {
    notifyError('Audio', error);
  }
}

async function removePanel(host) {
  if (!await showConfirm({ title: 'Remove Panel', message: `Remove the panel ${host}? It stops getting cover, lists and sound.`, confirmText: 'Remove', cancelText: 'Cancel', type: 'danger' })) return;
  try {
    const result = await api.del(`/api/audio/pixtone/panels/${encodeURIComponent(host)}`);
    showPanels(result, true);
    await refreshAudioStatusSilent();
  } catch (error) {
    notifyError('Audio', error);
  }
}

// Online dots, signal and uptime: a panel that loses its cable, Wi-Fi or power must turn red without a page
// reload. While the panel list is on screen it is fetched again every 5 s.
setInterval(async () => {
  const host = document.getElementById('pixtone-panels');
  if (document.hidden || !host || !host.offsetParent) return;
  await refreshPanels();
}, 5000);

let boardVolumeTimer = null;

function syncBoardVolume(sink) {
  renderPanels();
  const board = sink?.name?.startsWith('pixtone:') ? sink
    : audioSystemStatus.availableSinks?.find(s => s.name?.startsWith('pixtone:') && s.isDefault)
      || audioSystemStatus.availableSinks?.find(s => s.name?.startsWith('pixtone:'));
  if (!board) return;
  const slider = document.getElementById('pixtone-volume');
  const label = document.getElementById('pixtone-volume-label');
  const mute = document.getElementById('pixtone-mute');
  if (slider && document.activeElement !== slider) slider.value = board.volume;
  if (label) label.textContent = board.volume + '%';
  if (mute) mute.checked = !!board.isMuted;
}

/** How panels show their wall: the same for all of them. */
function renderPicture() {
  const picture = panelState.picture;
  if (!picture) return;
  const wall = document.getElementById('pixtone-wall');
  if (wall && document.activeElement !== wall) wall.checked = picture.on;
  const fps = document.getElementById('pixtone-fps');
  if (fps && document.activeElement !== fps) fps.value = String(picture.fps);
  const fill = document.getElementById('pixtone-fill');
  if (fill && document.activeElement !== fill) fill.checked = picture.fill;
}

function setBoardVolume(value) {
  const shown = parseInt(value, 10);
  const label = document.getElementById('pixtone-volume-label');
  if (label) label.textContent = shown + '%';
  const board = audioSystemStatus.availableSinks?.find(s => s.name?.startsWith('pixtone:') && s.isDefault)
    || audioSystemStatus.availableSinks?.find(s => s.name?.startsWith('pixtone:'));
  if (board) board.volume = shown;
  const badge = document.querySelector('.audio-output-item.active .audio-output-volume');
  if (badge) badge.textContent = (board?.isMuted ? '\u{1F507}' : '\u{1F50A}') + ' ' + shown + '%';
  clearTimeout(boardVolumeTimer);
  boardVolumeTimer = setTimeout(async () => {
    try {
      await api.post(`/api/audio/volume?volume=${shown}`);
    } catch (error) {
      notifyError('Audio', error);
    }
  }, 80);
}

async function setWallPreview(on) {
  try {
    await api.post('/api/audio/pixtone/preview?on=' + (on ? 'true' : 'false'));
  } catch (error) {
    notifyError('Audio', error);
  }
}

async function setPreviewFps(fps) {
  try {
    await api.post('/api/audio/pixtone/preview-fps?fps=' + encodeURIComponent(fps));
  } catch (error) {
    notifyError('Audio', error);
  }
}

async function setPreviewFill(on) {
  try {
    await api.post('/api/audio/pixtone/preview-fill?on=' + (on ? 'true' : 'false'));
  } catch (error) {
    notifyError('Audio', error);
  }
}

async function toggleBoardMute() {
  try {
    await api.post('/api/audio/mute/toggle');
    await refreshAudioStatusSilent();
  } catch (error) {
    notifyError('Audio', error);
  }
}

async function scanPixTone() {
  try {
    window.toast.info('Audio', 'Scanning for audio boards...');
    const result = await api.post('/api/audio/pixtone/scan');
    await refreshAudioStatus();
    const n = result.count || 0;
    if (n === 0) window.toast.info('Audio', 'No board answered on port 5000');
    else window.toast.success('Audio', n + ' board' + (n === 1 ? '' : 's'));
  } catch (error) {
    console.error('Audio board scan failed:', error);
    window.toast.error('Audio', 'Scan failed');
  }
}

/**
 * Update the Bluetooth devices list (paired/known devices)
 */
function updateBluetoothDevicesList() {
  const container = document.getElementById('bluetooth-paired-devices');
  const countBadge = document.getElementById('bluetooth-paired-count');
  if (!container) return;
  
  const devices = audioSystemStatus.pairedDevices || [];
  
  // Update count badge
  if (countBadge) {
    countBadge.textContent = devices.length > 0 ? `(${devices.length})` : '';
  }
  
  // Show all paired devices
  if (devices.length === 0) {
    container.innerHTML = `
      <div class="bluetooth-empty">
        <p class="text-muted">No paired Bluetooth devices</p>
        <p class="text-muted" style="font-size: 0.8rem;">Scan for devices and pair with a speaker to see it here.</p>
      </div>
    `;
    return;
  }
  
  const html = devices.map(device => {
    const statusIcon = device.isConnected ? '\u{1F7E2}' : '\u26AA';
    const statusText = device.isConnected ? 'Connected' : 'Not connected';
    
    // Determine device icon based on type/name
    let deviceIcon = '\u{1F4F1}';
    const nameLower = (device.name || '').toLowerCase();
    const iconLower = (device.icon || '').toLowerCase();
    if (iconLower.includes('audio') || nameLower.includes('speaker') || 
        nameLower.includes('headphone') || nameLower.includes('soundbar') ||
        nameLower.includes('jbl') || nameLower.includes('bose') || 
        nameLower.includes('sony') || nameLower.includes('beats')) {
      deviceIcon = '\u{1F50A}';
    }
    
    return `
      <div class="bluetooth-device ${device.isConnected ? 'connected' : ''}" data-address="${device.address}">
        <div class="bluetooth-device-info">
          <span class="bluetooth-device-icon">${deviceIcon}</span>
          <div class="bluetooth-device-details">
            <span class="bluetooth-device-name">${escapeHtml(device.name || device.address)}</span>
            <span class="bluetooth-device-address">${device.address}</span>
            <span class="bluetooth-device-status">${statusIcon} ${statusText}</span>
          </div>
        </div>
        <div class="bluetooth-device-actions">
          ${device.isConnected 
            ? `<button class="btn btn-small btn-secondary" data-action="bt-disconnect" data-address="${escapeHtml(device.address)}">Disconnect</button>`
            : `<button class="btn btn-small btn-primary" data-action="bt-connect" data-address="${escapeHtml(device.address)}">Connect</button>`
          }
          <button class="btn btn-small btn-danger" data-action="bt-remove" data-address="${escapeHtml(device.address)}" title="Forget/Remove device">\u{1F5D1}\uFE0F</button>
        </div>
      </div>
    `;
  }).join('');
  
  container.innerHTML = html;
}

/**
 * Scan for Bluetooth devices
 */
async function scanBluetoothDevices() {
  if (isScanning) return;
  
  const scanBtn = document.getElementById('bluetooth-scan-btn');
  const discoveredSection = document.getElementById('bluetooth-discovered');
  const discoveredList = document.getElementById('bluetooth-discovered-list');
  const scanHint = document.getElementById('bluetooth-scan-hint');
  
  isScanning = true;
  if (scanBtn) {
    scanBtn.disabled = true;
    scanBtn.innerHTML = '\u23F3 Scanning...';
  }
  if (discoveredSection) {
    discoveredSection.style.display = 'block';
  }
  if (scanHint) {
    scanHint.style.display = 'none';
  }
  if (discoveredList) {
    discoveredList.innerHTML = '<p class="text-muted">Scanning for nearby devices...</p>';
  }
  
  try {
    window.toast.info('Bluetooth', 'Scanning for devices (10 seconds)...');
    
    const result = await api.post('/api/audio/bluetooth/scan?duration=10');
    
    if (result.data !== undefined) {
      const deviceCount = result.data?.length || 0;
      window.toast.success('Bluetooth', `Scan complete - found ${deviceCount} device(s)`);
      
      // Update discovered devices list
      if (discoveredList) {
        if (result.data && result.data.length > 0) {
          const html = result.data.map(device => {
            // Determine icon based on device name/type
            const isAudio = device.name?.toLowerCase().includes('speaker') || 
                           device.name?.toLowerCase().includes('headphone') ||
                           device.name?.toLowerCase().includes('audio') ||
                           device.name?.toLowerCase().includes('soundbar') ||
                           device.name?.toLowerCase().includes('jbl') ||
                           device.name?.toLowerCase().includes('sony') ||
                           device.name?.toLowerCase().includes('bose');
            const icon = isAudio ? '\u{1F50A}' : '\u{1F4F1}';
            
            return `
              <div class="bluetooth-device discovered" data-address="${device.address}">
                <div class="bluetooth-device-info">
                  <span class="bluetooth-device-icon">${icon}</span>
                  <div class="bluetooth-device-details">
                    <span class="bluetooth-device-name">${escapeHtml(device.name || 'Unknown Device')}</span>
                    <span class="bluetooth-device-address">${device.address}</span>
                  </div>
                </div>
                <div class="bluetooth-device-actions">
                  <button class="btn btn-small btn-primary" data-action="bt-pair" data-address="${escapeHtml(device.address)}">Pair</button>
                </div>
              </div>
            `;
          }).join('');
          discoveredList.innerHTML = html;
        } else {
          discoveredList.innerHTML = '<p class="text-muted">No new devices found. Make sure your Bluetooth device is in pairing mode.</p>';
        }
      }
      
      // Also refresh the main status to update paired devices
      await refreshAudioStatus();
    }
  } catch (error) {
    console.error('Failed to scan:', error);
    window.toast.error('Bluetooth', 'Failed to scan for devices');
  } finally {
    isScanning = false;
    if (scanBtn) {
      scanBtn.disabled = false;
      scanBtn.innerHTML = 'Scan';
    }
  }
}

/**
 * Pair with a Bluetooth device
 */
async function pairBluetoothDevice(address) {
  try {
    window.toast.info('Bluetooth', 'Pairing and connecting... This may take up to 10 seconds.');
    
    const result = await api.post(`/api/audio/bluetooth/pair/${encodeURIComponent(address)}`);
    
    window.toast.success('Bluetooth', result.message || 'Connected successfully!');
    
    // Wait a moment then refresh to show updated audio outputs
    await new Promise(resolve => setTimeout(resolve, 1000));
    await refreshAudioStatus();
  } catch (error) {
    console.error('Failed to pair:', error);
    window.toast.error('Bluetooth', 'Failed to pair. Make sure the device is in pairing mode.');
  }
}

/**
 * Connect to a paired Bluetooth device
 */
async function connectBluetoothDevice(address) {
  try {
    window.toast.info('Bluetooth', 'Connecting (this may take up to 20 seconds)...');
    
    const result = await api.post(`/api/audio/bluetooth/connect/${encodeURIComponent(address)}`);
    
    console.log('[BLUETOOTH] Connect response:', result);
    
    // Check if audio sink was detected
    if (result.audioSinkDetected) {
      window.toast.success('Bluetooth', result.message);
    } else {
      console.log('[BLUETOOTH] No audio sink - showing manual dialog');
      // Connection succeeded but no audio - show manual connect dialog
      showManualConnectDialog(address, result.deviceName || address);
    }
    
    // Refresh status either way
    await new Promise(resolve => setTimeout(resolve, 1000));
    await refreshAudioStatus();
  } catch (error) {
    console.log('[BLUETOOTH] Connection failed, showManualConnect:', error.data?.showManualConnect);
    // Check if we should show manual connect option
    if (error.data?.showManualConnect) {
      showManualConnectDialog(address, error.data.deviceName || address);
    } else {
      window.toast.error('Bluetooth', error.message || 'Connection failed');
    }
  }
}

/**
 * Show dialog with manual connect instructions
 */
function showManualConnectDialog(address, deviceName) {
  const command = `bluetoothctl connect ${address}`;
  
  console.log('[BLUETOOTH] Showing manual connect dialog for', address);
  
  // Create modal
  const modal = document.createElement('div');
  modal.className = 'modal-overlay';
  modal.innerHTML = `
    <div class="modal-content" style="max-width: 500px;">
      <div class="modal-header">
        <h2>Manual Connection Required</h2>
      </div>
      <div class="modal-body">
        <p>The automatic Bluetooth connection succeeded, but the audio profile didn't activate properly.</p>
        <p>This is a known system limitation. Please connect manually by running this command in a terminal:</p>
        
        <div style="background: var(--color-bg-tertiary, #1a1a2e); padding: 12px; border-radius: 6px; margin: 16px 0; font-family: monospace; display: flex; align-items: center; gap: 8px;">
          <code id="bt-manual-cmd" style="flex: 1; color: var(--color-accent, #4ecdc4); font-size: 14px; word-break: break-all;">${command}</code>
          <button class="btn btn-small btn-primary" id="bt-copy-btn" title="Copy to clipboard">Copy</button>
        </div>
        
        <p style="font-size: 13px; color: var(--color-text-secondary, #888); margin-top: 12px;">
          <strong>Tip:</strong> SSH into your Raspberry Pi and run the command above. 
          Once connected, click "Check Connection" below.
        </p>
      </div>
      <div class="modal-footer">
        <button class="btn btn-secondary" id="bt-close-btn">Close</button>
        <button class="btn btn-primary" id="bt-check-btn">Check Connection</button>
      </div>
    </div>
  `;
  
  document.body.appendChild(modal);
  
  // Add event listeners (safer than inline onclick)
  modal.querySelector('#bt-copy-btn').addEventListener('click', function() {
    copyToClipboard(command, this);
  });
  
  modal.querySelector('#bt-close-btn').addEventListener('click', function() {
    modal.remove();
  });
  
  modal.querySelector('#bt-check-btn').addEventListener('click', function() {
    checkManualConnection(address, this);
  });
  
  // Close on overlay click
  modal.addEventListener('click', (e) => {
    if (e.target === modal) modal.remove();
  });
  
  // Also show a toast to draw attention
  window.toast.warning('Bluetooth', 'Manual connection required - see dialog');
}

/**
 * Copy text to clipboard
 */
function copyToClipboard(text, button) {
  navigator.clipboard.writeText(text).then(() => {
    const originalText = button.innerHTML;
    button.innerHTML = '\u2705 Copied!';
    setTimeout(() => { button.innerHTML = originalText; }, 2000);
  }).catch(() => {
    window.toast.error('Clipboard', 'Failed to copy - please select and copy manually');
  });
}

/**
 * Check if manual Bluetooth connection succeeded
 */
async function checkManualConnection(address, button) {
  const originalText = button.innerHTML;
  button.innerHTML = '\u23F3 Checking...';
  button.disabled = true;
  
  try {
    await refreshAudioStatus();
    
    // Check if there's now a Bluetooth sink
    const btSink = audioSystemStatus.availableSinks?.find(s => 
      s.type === 'Bluetooth' || s.name?.includes('bluez')
    );
    
    if (btSink) {
      window.toast.success('Bluetooth', `Connected! Audio output: ${btSink.description || btSink.name}`);
      button.closest('.modal-overlay').remove();
    } else {
      window.toast.warning('Bluetooth', 'No audio sink detected yet. Make sure the device is connected and try again.');
      button.innerHTML = originalText;
      button.disabled = false;
    }
  } catch (error) {
    window.toast.error('Bluetooth', 'Failed to check connection');
    button.innerHTML = originalText;
    button.disabled = false;
  }
}

/**
 * Disconnect from a Bluetooth device
 */
async function disconnectBluetoothDevice(address) {
  try {
    window.toast.info('Bluetooth', 'Disconnecting...');
    
    const result = await api.post(`/api/audio/bluetooth/disconnect/${encodeURIComponent(address)}`);
    
    window.toast.success('Bluetooth', result.message);
    await refreshAudioStatus();
  } catch (error) {
    console.error('Failed to disconnect:', error);
    window.toast.error('Bluetooth', 'Failed to disconnect');
  }
}

/**
 * Remove (unpair) a Bluetooth device
 */
async function removeBluetoothDevice(address) {
  const confirmed = await showConfirm({
    title: 'Remove Device',
    message: 'Remove this Bluetooth device? You will need to pair again to use it.',
    confirmText: 'Remove',
    cancelText: 'Cancel',
    type: 'danger'
  });
  
  if (!confirmed) return;
  
  try {
    window.toast.info('Bluetooth', 'Removing device...');
    
    const result = await api.del(`/api/audio/bluetooth/device/${encodeURIComponent(address)}`);
    
    window.toast.success('Bluetooth', result.message);
    await refreshAudioStatus();
  } catch (error) {
    console.error('Failed to remove:', error);
    window.toast.error('Bluetooth', 'Failed to remove device');
  }
}

/**
 * Power on Bluetooth adapter
 */
async function powerOnBluetooth() {
  try {
    window.toast.info('Bluetooth', 'Powering on Bluetooth (this may take a moment)...');
    
    const result = await api.post('/api/audio/bluetooth/power?on=true');
    
    if (result.poweredOn) {
      window.toast.success('Bluetooth', 'Bluetooth powered on - loading paired devices...');
      
      // Wait for Bluetooth stack to fully initialize before refreshing
      await new Promise(resolve => setTimeout(resolve, 2000));
      await refreshAudioStatus();
      
      // Show count of paired devices found
      const pairedCount = audioSystemStatus.pairedDevices?.length || 0;
      if (pairedCount > 0) {
        window.toast.info('Bluetooth', `Found ${pairedCount} paired device(s)`);
      }
    } else {
      // Show error with hint (api succeeded but poweredOn was false)
      let errorMsg = result.error || 'Failed to power on Bluetooth';
      if (result.hint) {
        errorMsg += '\n\n\u{1F4A1} ' + result.hint;
      }
      window.toast.error('Bluetooth', errorMsg, 8000); // Show longer
      console.error('[BLUETOOTH] Power on failed:', result);
      
      // Still refresh to show current state
      await refreshAudioStatus();
    }
  } catch (error) {
    console.error('Failed to power on Bluetooth:', error);
    window.toast.error('Bluetooth', 'Failed to power on Bluetooth');
  }
}

/**
 * Power off Bluetooth adapter
 */
async function powerOffBluetooth() {
  try {
    window.toast.info('Bluetooth', 'Powering off Bluetooth...');
    
    const result = await api.post('/api/audio/bluetooth/power?on=false');
    
    window.toast.success('Bluetooth', 'Bluetooth powered off');
    await refreshAudioStatus();
  } catch (error) {
    console.error('Failed to power off Bluetooth:', error);
    window.toast.error('Bluetooth', 'Failed to power off Bluetooth');
  }
}

// Expose functions globally
window.refreshAudioStatus = refreshAudioStatus;

// Initialize when DOM is ready
onReady(initAudioOutput);

// Controls of #tab-settings in index.html: wired here instead of inline handlers.
onReady(() => wire(document.getElementById('tab-settings'), {
  click: {
    // rendered lists: outputs, paired and discovered Bluetooth devices
    'bt-power-on': () => powerOnBluetooth(),
    'use-sink': el => setAudioOutput(el.dataset.sink),
    'bt-connect': el => connectBluetoothDevice(el.dataset.address),
    'bt-disconnect': el => disconnectBluetoothDevice(el.dataset.address),
    'bt-remove': el => removeBluetoothDevice(el.dataset.address),
    'bt-pair': el => pairBluetoothDevice(el.dataset.address),
    'scan-pix-tone': () => scanPixTone(),
    'refresh-audio-status': () => refreshAudioStatus(),
    'add-pix-tone-panel': () => addPixTonePanel(),
    'remove-pix-tone-panel': el => removePanel(el.dataset.host),
    'scan-bluetooth-devices': () => scanBluetoothDevices()
  },
  input: {
    'set-board-volume': (el, event) => setBoardVolume(el.value)
  },
  change: {
    'toggle-board-mute': () => toggleBoardMute(),
    'set-wall-preview': (el, event) => setWallPreview(el.checked),
    'panel-enabled': el => updatePanel(el.dataset.host, 'enabled=' + el.checked),
    'panel-wall': el => movePanel(el.dataset.host, 'wall', el.value),
    'panel-sound': el => movePanel(el.dataset.host, 'sound', el.value),
    'panel-audio': el => updatePanel(el.dataset.host, 'audio=' + el.checked),
    'panel-width': el => updatePanel(el.dataset.host, 'width=' + encodeURIComponent(el.value)),
    'panel-follow': el => updatePanel(el.dataset.host, 'follow=' + el.checked),
    'set-preview-fps': (el, event) => setPreviewFps(el.value),
    'set-preview-fill': (el, event) => setPreviewFill(el.checked)
  }
}));
