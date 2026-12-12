/* ============================================================================
   CERTIFICATE - the HTTPS certificate of the web server (overview page)
   ============================================================================ */

import { api } from '../core/api.js';
import { showConfirm } from '../ui/modal.js';
import { onReady, wire } from '../utils/helpers.js';

async function loadCertificateInfo() {
  try {
    const result = await api.get('/api/settings/certificate');
    if (!result.data) return;
    const d = result.data;
    if (d.available === false) {
      setCertField('cert-subject', 'No certificate loaded', 'warning');
      setCertField('cert-issuer', '-');
      setCertField('cert-type', '-');
      setCertField('cert-expiry', '-');
      setCertField('cert-thumbprint', '-');
      return;
    }
    setCertField('cert-subject', d.subject || '-');
    setCertField('cert-issuer', d.issuer || '-');
    setCertField('cert-type', d.isSelfSigned ? 'Self-Signed' : 'CA-Signed', d.isSelfSigned ? 'warning' : 'ok');
    if (d.daysUntilExpiry !== undefined) {
      const status = d.daysUntilExpiry < 0 ? 'error' : d.daysUntilExpiry < 30 ? 'warning' : 'ok';
      const expiryText = d.daysUntilExpiry < 0
        ? `Expired (${d.notAfter})` : `${d.notAfter} (${d.daysUntilExpiry} days)`;
      setCertField('cert-expiry', expiryText, status);
    } else {
      setCertField('cert-expiry', d.notAfter || '-');
    }
    setCertField('cert-thumbprint', d.thumbprint || '-');
  } catch (error) {
    setCertField('cert-subject', error.message || 'Failed to load', 'error');
  }
}

function setCertField(id, value, status) {
  const el = document.getElementById(id);
  if (!el) return;
  el.textContent = value;
  el.className = 'system-info-value' + (id === 'cert-thumbprint' ? ' mono' : '');
  if (status) el.classList.add(`status-${status}`);
}

async function uploadCertificate() {
  const fileInput = document.getElementById('cert-file');
  const passwordInput = document.getElementById('cert-password');
  const file = fileInput?.files?.[0];
  const password = passwordInput?.value;
  if (!file) { window.toast?.error('Certificate', 'Please select a .pfx certificate file.'); return; }
  if (!password) { window.toast?.error('Certificate', 'Please enter the certificate password.'); return; }
  const confirmed = await showConfirm({
    title: 'Upload Certificate',
    message: 'This will replace the current HTTPS certificate. The server must be restarted for changes to take effect. Continue?',
    confirmText: 'Upload', cancelText: 'Cancel', type: 'warning', icon: '🔒'
  });
  if (!confirmed) return;
  try {
    const formData = new FormData();
    formData.append('certificate', file);
    formData.append('password', password);
    const result = await api.postForm('/api/settings/certificate/upload', formData);
    window.toast?.success('Certificate', result.message);
    fileInput.value = '';
    passwordInput.value = '';
    await loadCertificateInfo();
  } catch (error) {
    window.toast?.error('Certificate', error.message || 'Failed to upload certificate');
  }
}

async function regenerateCertificate() {
  const confirmed = await showConfirm({
    title: 'Regenerate Certificate',
    message: 'This will replace the current certificate with a new self-signed one. The server must be restarted for changes to take effect. Continue?',
    confirmText: 'Regenerate', cancelText: 'Cancel', type: 'warning', icon: '🔄'
  });
  if (!confirmed) return;
  try {
    const result = await api.post('/api/settings/certificate/regenerate');
    window.toast?.success('Certificate', result.message);
    await loadCertificateInfo();
  } catch (error) {
    window.toast?.error('Certificate', error.message || 'Failed to regenerate certificate');
  }
}

onReady(() => {
  wire(document.getElementById('certificate-section'), {
    click: { 'upload-certificate': uploadCertificate, 'regenerate-certificate': regenerateCertificate }
  });
  loadCertificateInfo();
});
