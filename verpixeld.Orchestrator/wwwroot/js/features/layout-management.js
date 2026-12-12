/* ============================================================================
   CANVAS CONTENT - what runs on the canvases, and the dialog to pick an extension
   ============================================================================ */

import { ICONS } from '../constants.js';
import { api } from '../core/api.js';
import { fetchBrightnessLevels } from './brightness.js';
import { showConfirm, showMessage } from '../ui/modal.js';
import { escapeHtml, isSystemOverlayCanvas, mediaPlaybackCanvasName, onAction } from '../utils/helpers.js';

/**
 * Refresh what runs on the canvases and how bright they are
 */
export async function refreshLayoutInfo() {
  try {
    const contentResult = await api.get('/api/layout/content');
    window.canvasContent = contentResult.data.contents;

    // Fetch brightness levels
    await fetchBrightnessLevels();
  } catch (error) {
    console.error('Failed to refresh layout info:', error);
  }
}

/**
 * Let the user pick an extension for a canvas; onPick gets its name
 */
export async function assignExtensionToCanvas(canvasName, onPick) {
  if (typeof isSystemOverlayCanvas === 'function' && isSystemOverlayCanvas(canvasName)) {
    if (typeof showMessage === 'function')
      showMessage(`'${canvasName}' is a host overlay — pick another canvas for content`, 'info');
    return;
  }
  // Check if this canvas is actually showing video (Main remaps to MediaPlayer).
  const mediaCanvas = typeof mediaPlaybackCanvasName === 'function'
    ? mediaPlaybackCanvasName()
    : ((window.mediaState || {}).playbackCanvasName || null);
  if (mediaCanvas && mediaCanvas === canvasName) {
    const confirmed = await showConfirm({
      title: 'Canvas in Use',
      message: `The canvas "${canvasName}" is currently being used by the media player.\n\nAssigning an extension will interfere with media playback. Do you want to stop the media player first?`,
      confirmText: 'Stop Media & Continue',
      cancelText: 'Cancel',
      type: 'warning',
      icon: '⚠️'
    });

    if (!confirmed) {
      return;
    }

  }

  const html = `
    <div class="modal-overlay" id="extension-picker-modal">
      <div class="modal-content" style="max-width: 900px;">

        <div class="modal-header">
          <h2>${ICONS.CANVAS} Assign Extension to ${escapeHtml(canvasName)}</h2>
          <button class="modal-close" data-action="close">${ICONS.CLOSE}</button>
        </div>

        <div class="modal-body">
          <div class="extension-selector" id="extension-selector">
            <!-- Extensions will be populated here -->
          </div>
        </div>

        <div class="modal-footer">
          <button class="btn btn-secondary" data-action="close">Cancel</button>
        </div>

      </div>
    </div>
  `;

  document.body.insertAdjacentHTML('beforeend', html);
  onAction(document.getElementById('extension-picker-modal'), { close: () => closeExtensionPicker() });

  try {
    const result = await api.get('/api/extensions/available');
    const container = document.getElementById('extension-selector');

    const extHtml = result.data.map(ext => {
        let iconHtml;
        if (ext.iconData) {
          let mimeType = 'image/png';
          try {
            const decoded = atob(ext.iconData);
            if (decoded.includes('<svg')) mimeType = 'image/svg+xml';
          } catch (e) { }

          iconHtml = `<div class="extension-icon-container">
                        <img src="data:${mimeType};base64,${ext.iconData}"
                             alt="${escapeHtml(ext.displayName)}" class="extension-icon-img"
                             data-fallback="next" />
                        <div class="extension-icon" style="display:none;">🧩</div>
                    </div>`;
        }
        else {
          iconHtml = `<div class="extension-icon">🧩</div>`;
        }

        return `
                    <div class="extension-card" data-extension="${escapeHtml(ext.displayName)}" data-canvas="${escapeHtml(canvasName)}">
                        ${iconHtml}
                        <div class="extension-name">${escapeHtml(ext.displayName)}</div>
                    </div>
                `;
      }).join('');

      container.innerHTML = extHtml;

    container.querySelectorAll('.extension-card').forEach(card => {
      card.addEventListener('click', () => {
        const extensionName = card.getAttribute('data-extension');
        closeExtensionPicker();
        onPick(extensionName);
      });
    });
  } catch (error) {
    console.error('Failed to load extensions:', error);
    showMessage('Failed to load extensions: ' + (error.message || 'Unknown error'), true);
    closeExtensionPicker();
  }
}

/**
 * Close extension picker modal
 */
function closeExtensionPicker() {
  const modal = document.getElementById('extension-picker-modal');
  if (modal) modal.remove();
}
