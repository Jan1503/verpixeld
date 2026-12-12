/* ============================================================================
   SAVED SCENES - load, delete, make default (the Studio has the list)
   ============================================================================ */

import { ICONS, wallKey } from '../constants.js';
import { api } from '../core/api.js';
import { updateCameraTargetCanvases } from './camera-stream.js';
import { updateDrawTargetCanvases } from './draw-mode.js';
import { refreshLayoutInfo } from './layout-management.js';
import { hideLoading, showConfirm, showLoading, showMessage } from '../ui/modal.js';
import { refreshAllCanvasSelectors } from './canvas-selectors.js';

/**
 * Load a saved layout
 */
export async function loadSavedLayout(layoutName) {
  const confirmed = await showConfirm({
    title: 'Load Scene',
    message: `Load scene "${layoutName}"? This will stop all active content and apply the saved scene.`,
    confirmText: 'Load',
    cancelText: 'Cancel',
    type: 'warning'
  });

  if (!confirmed) {
    return;
  }

  showLoading(`Loading layout "${layoutName}"...`);

  try {
    const result = await api.post(`/api/layout/load/${encodeURIComponent(layoutName)}`);

    toast.success('Scene loaded', result.data.message);

      // Track the loaded layout name
      localStorage.setItem(wallKey('activeLayoutName'), layoutName);

      // Refresh all UI
      await refreshLayoutInfo();
      
      // Update all canvas selectors
      updateDrawTargetCanvases();
      if (typeof updateCameraTargetCanvases === 'function') {
        updateCameraTargetCanvases();
      }
      refreshAllCanvasSelectors();
      
      // Dispatch event for other listeners
      window.dispatchEvent(new CustomEvent('layoutChanged'));
  } catch (error) {
    console.error('Error loading layout:', error);
    toast.error('Error', 'Failed to load scene: ' + error.message);
  } finally {
    hideLoading();
  }
}

/**
 * Delete a saved layout
 */
export async function deleteSavedLayout(layoutName) {
  const confirmed = await showConfirm({
    title: 'Delete Scene',
    message: `Delete scene "${layoutName}"? This action cannot be undone.`,
    confirmText: 'Delete',
    cancelText: 'Keep',
    type: 'danger',
    icon: `${ICONS.DELETE}`
  });

  if (!confirmed) {
    return;
  }

  try {
    const result = await api.del(`/api/layout/saved/${encodeURIComponent(layoutName)}`);

    showMessage(result.data, 'success');
  } catch (error) {
    console.error('Error deleting layout:', error);
    showMessage('Failed to delete scene', 'error');
  }
}

/**
 * Set a layout as default
 */
export async function setAsDefaultLayout(layoutName) {
  try {
    const result = await api.post(`/api/layout/saved/${encodeURIComponent(layoutName)}/set-default`);

    showMessage(result.data, 'success');
  } catch (error) {
    console.error('Error setting default layout:', error);
    showMessage('Failed to set default layout', 'error');
  }
}
