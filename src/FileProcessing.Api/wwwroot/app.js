const uploadForm = document.getElementById('uploadForm');
const jobForm = document.getElementById('jobForm');
const fileSelect = document.getElementById('fileSelect');
const opSelect = document.getElementById('opSelect');
const modeSelect = document.getElementById('modeSelect');
const paramLabel = document.getElementById('paramLabel');
const paramInput = document.getElementById('paramInput');
const statusFilter = document.getElementById('statusFilter');
const jobsTableBody = document.getElementById('jobsTableBody');
const filesTableBody = document.getElementById('filesTableBody');
const wsStatus = document.getElementById('wsStatus');
const alertBox = document.getElementById('alertBox');

function showAlert(msg, type = 'info') {
  alertBox.className = `alert alert-${type} py-2`;
  alertBox.textContent = msg;
}

function formatBytes(bytes) {
  if (!bytes) return '0 B';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function statusBadge(status) {
  const map = {
    Pending: 'text-bg-secondary',
    Processing: 'text-bg-primary',
    Completed: 'text-bg-success',
    Failed: 'text-bg-danger'
  };
  return `<span class="badge ${map[status] || 'text-bg-secondary'}">${status}</span>`;
}

opSelect.addEventListener('change', () => {
  if (opSelect.value === 'Thumbnail') {
    paramLabel.textContent = 'Kich thuoc (width x height)';
    paramInput.value = '240x240';
  } else if (opSelect.value === 'ConvertFormat') {
    paramLabel.textContent = 'Dinh dang dich (webp, jpg, png, bmp)';
    paramInput.value = 'webp';
  } else {
    paramLabel.textContent = 'Kieu nen (zip, gzip)';
    paramInput.value = 'zip';
  }
});

async function loadFiles() {
  const res = await fetch('/files');
  const files = await res.json();

  fileSelect.innerHTML = files.length
    ? files.map(f => `<option value="${f.id}">${f.originalName} (${formatBytes(f.sizeBytes)})</option>`).join('')
    : '<option value="">-- Chua co tep --</option>';

  filesTableBody.innerHTML = files.map(f => `
    <tr>
      <td><code>${f.id.slice(0, 8)}</code></td>
      <td>${f.originalName}</td>
      <td>${f.contentType}</td>
      <td>${formatBytes(f.sizeBytes)}</td>
      <td>${f.jobCount}</td>
    </tr>
  `).join('');
}

async function loadJobs() {
  const status = statusFilter.value;
  const url = status ? `/jobs?status=${encodeURIComponent(status)}` : '/jobs';
  const res = await fetch(url);
  const jobs = await res.json();

  jobsTableBody.innerHTML = jobs.map(j => `
    <tr>
      <td><code>${j.id.slice(0, 8)}</code></td>
      <td>${j.fileName || j.fileId.slice(0, 8)}</td>
      <td>${j.operationType}</td>
      <td><span class="badge text-bg-light border">${j.executionMode}</span></td>
      <td>${statusBadge(j.status)}</td>
      <td>
        <div class="progress" style="height: 16px;">
          <div class="progress-bar" style="width: ${j.progress}%">${j.progress}%</div>
        </div>
      </td>
      <td>
        ${j.resultUrl
          ? `<a class="btn btn-sm btn-outline-primary py-0" href="${j.resultUrl}" target="_blank">Tai ket qua</a>`
          : (j.errorMessage ? `<span class="text-danger small">${j.errorMessage}</span>` : '-')}
      </td>
    </tr>
  `).join('');
}

uploadForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  const fileInput = document.getElementById('fileInput');
  if (!fileInput.files.length) return;

  const formData = new FormData();
  formData.append('file', fileInput.files[0]);

  const res = await fetch('/files', { method: 'POST', body: formData });
  const data = await res.json();
  if (!res.ok) {
    showAlert(data.error || 'Tai tep that bai', 'danger');
    return;
  }

  fileInput.value = '';
  showAlert(`Da tai tep: ${data.originalName}`, 'success');
  await loadFiles();
});

jobForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  const fileId = fileSelect.value;
  if (!fileId) {
    showAlert('Vui long tai tep len truoc.', 'warning');
    return;
  }

  const op = opSelect.value;
  const params = {};
  if (op === 'Thumbnail') {
    const parts = paramInput.value.toLowerCase().split('x');
    params.width = parseInt(parts[0], 10) || 240;
    params.height = parseInt(parts[1], 10) || 240;
  } else if (op === 'ConvertFormat') {
    params.format = paramInput.value.trim() || 'webp';
  } else {
    params.archive = paramInput.value.trim() || 'zip';
  }

  const res = await fetch('/jobs', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      fileId,
      operationType: op,
      executionMode: modeSelect.value,
      parameters: params
    })
  });

  const data = await res.json();
  if (!res.ok) {
    showAlert(data.error || 'Tao job that bai', 'danger');
    return;
  }

  showAlert(`Da tao job ${data.id.slice(0, 8)} (${data.status})`, 'info');
  await loadJobs();
  await loadFiles();
});

statusFilter.addEventListener('change', loadJobs);
document.getElementById('btnRefresh').addEventListener('click', () => {
  loadFiles();
  loadJobs();
});

const btnRunGql = document.getElementById('btnRunGql');
if (btnRunGql) {
  btnRunGql.addEventListener('click', async () => {
    const query = document.getElementById('gqlInput').value;
    const output = document.getElementById('gqlOutput');
    const res = await fetch('/graphql', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ query })
    });
    const data = await res.json();
    output.textContent = JSON.stringify(data, null, 2);
  });
}

function connectWebSocket() {
  const proto = location.protocol === 'https:' ? 'wss' : 'ws';
  const ws = new WebSocket(`${proto}://${location.host}/ws/jobs`);

  ws.onopen = () => {
    wsStatus.className = 'badge text-bg-success';
    wsStatus.textContent = 'WS: Da ket noi';
  };

  ws.onmessage = (evt) => {
    try {
      const msg = JSON.parse(evt.data);
      const log = document.getElementById('eventLog');
      if (log) {
        const li = document.createElement('li');
        li.className = 'list-group-item py-1';
        const time = new Date(msg.timestamp || Date.now()).toLocaleTimeString();
        li.textContent = `[${time}] ${msg.eventType} | job=${String(msg.jobId).slice(0, 8)} | ${msg.status} (${msg.progress}%) - ${msg.message}`;
        log.prepend(li);
        while (log.children.length > 30) log.removeChild(log.lastChild);
      }
    } catch {}
    loadJobs();
    loadFiles();
  };

  ws.onclose = () => {
    wsStatus.className = 'badge text-bg-warning';
    wsStatus.textContent = 'WS: Mat ket noi';
    setTimeout(connectWebSocket, 3000);
  };
}

loadFiles();
loadJobs();
connectWebSocket();
