/* ============================================================================
   SYSTEM CONTROL - Connection Status & System Operations
   ============================================================================ */

import { fetchFilters, fetchStatus } from '../core/init.js';
import { refreshLayoutInfo } from './layout-management.js';
import { fetchSavedLayouts } from './saved-layouts.js';
import { showConfirm } from '../ui/modal.js';
import { setButtonLoading } from '../utils/helpers.js';

/**
 * Update connection status indicator
 */
export function updateConnectionStatus(status) {
  const indicator = document.getElementById('connection-status');
  if (!indicator) return;
  
  indicator.className = 'connection-indicator ' + status;
  const textEl = indicator.querySelector('.connection-text');
  
  if (textEl) {
    switch (status) {
      case 'connected':
        textEl.textContent = 'Connected';
        break;
      case 'disconnected':
        textEl.textContent = 'Disconnected';
        break;
      case 'connecting':
        textEl.textContent = 'Connecting...';
        break;
    }
  }
}

/**
 * Restart render loop with confirmation
 */
export async function confirmRestartRender() {
  const confirmed = await showConfirm({
    title: '↻ Restart Render Loop',
    message: 'This will stop and restart the display render loop. Use this if the display appears frozen or unresponsive. Extensions will continue running.',
    confirmText: 'Restart Render',
    cancelText: 'Cancel',
    type: 'warning',
    icon: '↻'
  });

  if (confirmed) {
    const restartBtn = document.getElementById('restart-render-btn');
    setButtonLoading(restartBtn, true);
    
    try {
      await window.api.post('/api/system/restart-render');
      toast.success('Render Restarted', 'The render loop has been successfully restarted.');
    } catch (error) {
      toast.error('Error', 'Failed to restart render loop: ' + error.message);
    } finally {
      setButtonLoading(restartBtn, false);
    }
  }
}

/** Restarts this wall; the others go on. The machine is restarted from the overview page. */
export async function confirmWallRestart() {
  const confirmed = await showConfirm({
    title: '↻ Restart this wall',
    message: 'The picture and everything that plays on this wall stop for a few seconds. Other walls are not affected.',
    confirmText: 'Restart', cancelText: 'Cancel', type: 'warning', icon: '↻'
  });
  if (!confirmed) return;

  const button = document.getElementById('reboot-btn');
  setButtonLoading(button, true);
  try {
    await window.api.post('/api/system/reboot');
    toast.show({ type: 'warning', title: 'Restarting…', message: 'The page reconnects when the wall is back.', duration: 10000 });
    updateConnectionStatus('disconnected');
    startReconnectionCheck();
  } catch (error) {
    toast.error('Error', 'Failed to restart the wall: ' + error.message);
    setButtonLoading(button, false);
  }
}

/**
 * Wait for the wall to come back
 */
function startReconnectionCheck() {
  let attempts = 0;
  const maxAttempts = 60; // Check for 2 minutes (every 2 seconds)
  
  const checkInterval = setInterval(async () => {
    attempts++;
    
    try {
      await window.api.get('/api/status');
      clearInterval(checkInterval);
      toast.success('Wall online', 'The wall is back.');
      updateConnectionStatus('connected');
      
      const rebootBtn = document.getElementById('reboot-btn');
      setButtonLoading(rebootBtn, false);
      
      // Refresh all data
      fetchStatus();
      refreshLayoutInfo();
      fetchSavedLayouts();
      fetchFilters();
    } catch (e) {
      if (attempts >= maxAttempts) {
        clearInterval(checkInterval);
        toast.error('Connection Lost', 'The wall does not answer. Please check manually.');
        
        const rebootBtn = document.getElementById('reboot-btn');
        setButtonLoading(rebootBtn, false);
      }
    }
  }, 2000);
}

