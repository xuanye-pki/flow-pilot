import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { execSync, spawn } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(__dirname, '..');
const repoRoot = path.resolve(webRoot, '..', '..');
const uvRoot = path.resolve(repoRoot, '..', 'spectrum-uv');
const csvPath = path.join(repoRoot, 'method-editor-ui-acceptance.csv');
const outRoot = path.join(repoRoot, 'artifacts', 'method-editor-ui-acceptance');

const requireFromUv = createRequire(path.join(uvRoot, 'package.json'));
const { chromium } = requireFromUv('@playwright/test');

const UV_URL = process.env.UV_URL || 'http://127.0.0.1:5174';
const FP_URL = process.env.FP_URL || 'http://127.0.0.1:5273';
const MOCK_PORT = process.env.MOCK_API_PORT || '5100';

const METHOD_META = {
  Scan: { fpId: 'm-sc-001', fpName: 'Pharma_API_UVScan', uvName: 'Pharma_API_UVScan', uvId: 103 },
  ScanningQuant: { fpId: 'm-sq-001', fpName: 'DNA_Purity_260_280', uvName: 'DNA_Purity_260_280', uvId: 101 },
  WavelengthProgram: {
    fpId: 'm-wp-001',
    fpName: 'USP_857_Photometric_Accuracy_Potassium_Dichromate_Validation_235_257_313_350nm_SiteB',
    uvName: 'USP_857_Photometric_Accuracy_Potassium_Dichromate_Validation_235_257_313_350nm_SiteB',
    uvId: 106,
  },
  WavelengthQuant: { fpId: 'm-wq-001', fpName: 'Protein_BCA_562', uvName: 'Protein_BCA_562', uvId: 102 },
  TimeDrive: { fpId: 'm-td-001', fpName: 'Enzyme_Kinetics_340nm', uvName: 'Enzyme_Kinetics_340nm', uvId: 104 },
  ThermalDenaturation: { fpId: 'm-th-001', fpName: 'Oligo_Tm_Ramp_260', uvName: 'Oligo_Tm_Ramp_260', uvId: 105 },
};

const SECTION_LABELS = {
  'Data Collection': { uv: 'Data Collection', fp: 'Data Collection' },
  'Sample Info': { uv: 'Sample Info', fp: 'Sample Info' },
  Accessories: { uv: 'Accessories', fp: 'Accessories' },
  Corrections: { uv: 'Corrections', fp: 'Corrections' },
  'Output & Options': { uv: 'Output & Options', fp: 'Output & Options' },
  "Beer's Law Quant": { uv: "Beer's Law Quant", fp: "Beer's Law Quant" },
  Calibration: { uv: 'Calibration', fp: 'Calibration' },
  Rate: { uv: 'Rate', fp: 'Rate' },
  Ramp: { uv: 'Ramp', fp: 'Ramp' },
  'Processing (pre)': { uv: 'Processing', fp: 'Processing' },
  'Processing (post)': { uv: 'Processing', fp: 'Processing' },
  'Pre-Processing': { uv: 'Pre-Processing', fp: 'Pre-Processing' },
  'Post-Processing': { uv: 'Post-Processing', fp: 'Post-Processing' },
};

// Minimal zero-dep PNG decoder & encoder (supports 8-bit RGB/RGBA non-interlaced PNG from Playwright).
function readChunk(buf, offset) {
  const len = buf.readUInt32BE(offset);
  const type = buf.toString('ascii', offset + 4, offset + 8);
  const data = buf.subarray(offset + 8, offset + 8 + len);
  return { len, type, data, next: offset + 12 + len };
}

function paeth(a, b, c) {
  const p = a + b - c;
  const pa = Math.abs(p - a);
  const pb = Math.abs(p - b);
  const pc = Math.abs(p - c);
  if (pa <= pb && pa <= pc) return a;
  if (pb <= pc) return b;
  return c;
}

function decodePng(buf) {
  let offset = 8;
  let width = 0;
  let height = 0;
  let colorType = 6;
  const idat = [];
  while (offset < buf.length) {
    const chunk = readChunk(buf, offset);
    if (chunk.type === 'IHDR') {
      width = chunk.data.readUInt32BE(0);
      height = chunk.data.readUInt32BE(4);
      colorType = chunk.data[9];
    } else if (chunk.type === 'IDAT') {
      idat.push(chunk.data);
    } else if (chunk.type === 'IEND') {
      break;
    }
    offset = chunk.next;
  }
  const bpp = colorType === 6 ? 4 : colorType === 2 ? 3 : 4;
  const raw = zlib.inflateSync(Buffer.concat(idat));
  const stride = width * bpp;
  const out = Buffer.alloc(width * height * 4);
  const prev = Buffer.alloc(stride);
  const curr = Buffer.alloc(stride);
  let src = 0;
  for (let y = 0; y < height; y++) {
    const filter = raw[src++];
    raw.copy(curr, 0, src, src + stride);
    src += stride;
    for (let i = 0; i < stride; i++) {
      const a = i >= bpp ? curr[i - bpp] : 0;
      const b = prev[i];
      const c = i >= bpp ? prev[i - bpp] : 0;
      if (filter === 1) curr[i] = (curr[i] + a) & 0xff;
      else if (filter === 2) curr[i] = (curr[i] + b) & 0xff;
      else if (filter === 3) curr[i] = (curr[i] + ((a + b) >> 1)) & 0xff;
      else if (filter === 4) curr[i] = (curr[i] + paeth(a, b, c)) & 0xff;
    }
    curr.copy(prev);
    const rowOut = y * width * 4;
    if (bpp === 4) {
      curr.copy(out, rowOut);
    } else {
      for (let x = 0; x < width; x++) {
        out[rowOut + x * 4] = curr[x * 3];
        out[rowOut + x * 4 + 1] = curr[x * 3 + 1];
        out[rowOut + x * 4 + 2] = curr[x * 3 + 2];
        out[rowOut + x * 4 + 3] = 255;
      }
    }
  }
  return { width, height, data: out };
}

function crc32(buf) {
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) {
    c ^= buf[i];
    for (let k = 0; k < 8; k++) c = (c >>> 1) ^ (0xedb88320 & -(c & 1));
  }
  return (c ^ 0xffffffff) >>> 0;
}

function pngChunk(type, data) {
  const typeBuf = Buffer.from(type, 'ascii');
  const len = Buffer.alloc(4);
  len.writeUInt32BE(data.length, 0);
  const crcBuf = Buffer.alloc(4);
  crcBuf.writeUInt32BE(crc32(Buffer.concat([typeBuf, data])), 0);
  return Buffer.concat([len, typeBuf, data, crcBuf]);
}

function encodePng(width, height, rgba) {
  const sig = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr[8] = 8;
  ihdr[9] = 6;
  const stride = width * 4;
  const raw = Buffer.alloc((stride + 1) * height);
  for (let y = 0; y < height; y++) {
    raw[y * (stride + 1)] = 0;
    rgba.copy(raw, y * (stride + 1) + 1, y * stride, (y + 1) * stride);
  }
  const idat = zlib.deflateSync(raw, { level: 3 });
  return Buffer.concat([sig, pngChunk('IHDR', ihdr), pngChunk('IDAT', idat), pngChunk('IEND', Buffer.alloc(0))]);
}

function diffImages(uvPng, fpPng, roi) {
  const a = decodePng(uvPng);
  const b = decodePng(fpPng);
  const width = Math.min(a.width, b.width);
  const height = Math.min(a.height, b.height);
  const out = Buffer.alloc(width * height * 4);
  let diffPixels = 0;
  let roiDiffPixels = 0;
  let roiTotalPixels = 0;
  const totalPixels = width * height;
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const idxA = (y * a.width + x) * 4;
      const idxB = (y * b.width + x) * 4;
      const idxO = (y * width + x) * 4;
      const dr = Math.abs(a.data[idxA] - b.data[idxB]);
      const dg = Math.abs(a.data[idxA + 1] - b.data[idxB + 1]);
      const db = Math.abs(a.data[idxA + 2] - b.data[idxB + 2]);
      const maxD = Math.max(dr, dg, db);
      const isDiff = maxD > 12;
      if (isDiff) {
        diffPixels++;
        out[idxO] = 220;
        out[idxO + 1] = 38;
        out[idxO + 2] = 38;
        out[idxO + 3] = 255;
      } else {
        const gray = Math.round((a.data[idxA] * 0.3 + a.data[idxA + 1] * 0.59 + a.data[idxA + 2] * 0.11) * 0.35 + 165);
        out[idxO] = gray;
        out[idxO + 1] = gray;
        out[idxO + 2] = gray;
        out[idxO + 3] = 255;
      }
      if (roi && x >= roi.x && x < roi.x + roi.w && y >= roi.y && y < roi.y + roi.h) {
        roiTotalPixels++;
        if (isDiff) roiDiffPixels++;
      }
    }
  }
  return {
    diffPng: encodePng(width, height, out),
    width,
    height,
    totalPixels,
    diffPixels,
    diffRatio: totalPixels ? Number((diffPixels / totalPixels).toFixed(4)) : 0,
    roiDiffPixels,
    roiTotalPixels,
    roiDiffRatio: roiTotalPixels ? Number((roiDiffPixels / roiTotalPixels).toFixed(4)) : 0,
  };
}

function parseCsvRows(text) {
  const lines = text.replace(/^\uFEFF/, '').split(/\r?\n/).filter(Boolean);
  const headers = lines[0].split(',');
  return lines.slice(1).map((line) => {
    const cols = line.split(',');
    const row = {};
    headers.forEach((h, i) => { row[h] = cols[i] ?? ''; });
    return row;
  });
}

function parseArgs() {
  const args = process.argv.slice(2);
  const opts = { ids: null, section: null, method: null, lsOnly: false, extras: false, all: false };
  for (const arg of args) {
    if (arg.startsWith('--ids=')) opts.ids = new Set(arg.slice(6).split(',').map((s) => s.trim()).filter(Boolean));
    else if (arg.startsWith('--section=')) opts.section = arg.slice(10).trim();
    else if (arg.startsWith('--method=')) opts.method = arg.slice(9).trim();
    else if (arg === '--ls-only') opts.lsOnly = true;
    else if (arg === '--extras') opts.extras = true;
    else if (arg === '--all') opts.all = true;
  }
  return opts;
}

async function waitForUrl(url, timeoutMs = 45000) {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try {
      const res = await fetch(url);
      if (res.ok || res.status === 404) return true;
    } catch {
      // retry
    }
    await new Promise((r) => setTimeout(r, 400));
  }
  throw new Error(`Timed out waiting for ${url}`);
}

function spawnDetached(command, args, cwd, env = {}) {
  return spawn(command, args, {
    cwd,
    env: { ...process.env, ...env },
    stdio: 'ignore',
    shell: process.platform === 'win32',
    windowsHide: true,
  });
}

async function ensureServers() {
  const spawned = [];
  const check = async (url) => {
    try { await fetch(url); return true; } catch { return false; }
  };
  if (!(await check(`http://127.0.0.1:${MOCK_PORT}/api/methods`))) {
    spawned.push(spawnDetached('node', [path.join(__dirname, 'visual-acceptance-mock-api.mjs')], webRoot, { MOCK_API_PORT: MOCK_PORT }));
    await waitForUrl(`http://127.0.0.1:${MOCK_PORT}/api/methods`, 15000);
  }
  if (!(await check(UV_URL))) {
    spawned.push(spawnDetached('pnpm', ['exec', 'vite', '--host', '127.0.0.1', '--port', '5174', '--strictPort', '--bypass-lock'], uvRoot));
    await waitForUrl(UV_URL, 60000);
  }
  if (!(await check(FP_URL))) {
    const fpPort = new URL(FP_URL).port || '5273';
    spawned.push(spawnDetached('pnpm', ['exec', 'vite', '--host', '127.0.0.1', '--port', fpPort, '--strictPort'], webRoot));
    await waitForUrl(FP_URL, 60000);
  }
  return () => {
    for (const p of spawned) {
      try {
        if (process.platform === 'win32') execSync(`taskkill /PID ${p.pid} /T /F`, { stdio: 'ignore' });
        else p.kill('SIGTERM');
      } catch {
        // ignore
      }
    }
  };
}

async function freezeMotion(page) {
  await page.addStyleTag({
    content: '*, *::before, *::after { transition-duration: 0ms !important; animation-duration: 0ms !important; }',
  });
  await page.evaluate(async () => {
    await document.fonts?.ready;
    window.getSelection?.()?.removeAllRanges();
  });
  await page.mouse.move(0, 0);
}

async function collectDomMetrics(page, panelId = null) {
  return page.evaluate((targetPanelId) => {
    const shell = document.querySelector('.wb-shell');
    const panel = (targetPanelId ? document.getElementById(targetPanelId) : null)
      || Array.from(document.querySelectorAll('[role="tabpanel"]')).find((el) => !el.hasAttribute('hidden') && el.getBoundingClientRect().width > 0)
      || document;
    const h2s = Array.from(panel.querySelectorAll('h2')).filter((el) => el.getBoundingClientRect().width > 0);
    const h2 = h2s.find((el) => el.getBoundingClientRect().top > 110) || h2s[0] || null;
    const sections = Array.from(panel.querySelectorAll('section')).map((el) => {
      const r = el.getBoundingClientRect();
      const title = el.querySelector('h3, h2')?.textContent?.trim() || '';
      return { title, x: Math.round(r.x), y: Math.round(r.y), w: Math.round(r.width), h: Math.round(r.height) };
    }).filter((s) => s.w > 0 && s.h > 0 && s.title);
    const aside = panel.querySelector('aside')?.getBoundingClientRect();
    const cards = Array.from(panel.querySelectorAll('.MuiPaper-outlined')).map((el) => {
      const r = el.getBoundingClientRect();
      const heading = el.querySelector('h3')?.textContent?.trim() || '';
      return heading ? { heading, x: Math.round(r.x), y: Math.round(r.y), w: Math.round(r.width), h: Math.round(r.height) } : null;
    }).filter(Boolean);
    const h2Box = h2?.getBoundingClientRect();
    const h2Style = h2 ? getComputedStyle(h2) : null;
    return {
      theme: shell?.getAttribute('data-theme') || null,
      density: shell?.getAttribute('data-density') || null,
      titleText: h2?.textContent?.trim() || '',
      titleBox: h2Box ? { x: Math.round(h2Box.x), y: Math.round(h2Box.y), w: Math.round(h2Box.width), h: Math.round(h2Box.height) } : null,
      titleFont: h2Style ? `${h2Style.fontSize} / ${h2Style.fontWeight} / ${h2Style.lineHeight}` : null,
      dockBox: aside ? { x: Math.round(aside.x), y: Math.round(aside.y), w: Math.round(aside.width), h: Math.round(aside.height) } : null,
      cards,
      sections: sections.slice(0, 12),
      hasChartCanvas: Boolean(panel.querySelector('canvas')),
      hasSvgChart: Boolean(panel.querySelector('figure svg[role="img"]')),
      hasAgGrid: Boolean(panel.querySelector('.ag-root-wrapper')),
      chips: panel.querySelectorAll('.MuiChip-root').length,
      horizontalOverflow: document.documentElement.scrollWidth > document.documentElement.clientWidth,
    };
  }, panelId);
}

async function ensureUvMethod(page, methodType, { isExtraCycle3 = false } = {}) {
  const meta = METHOD_META[methodType];
  await page.evaluate(async ({ uvId, cycle3 }) => {
    const mod = await import('/src/store/useWorkbenchStore.ts');
    const store = mod.useWorkbenchStore;
    const state = store.getState();
    if (state.activeTab !== uvId) {
      state.openMethodTab(uvId);
    }
    const cur = store.getState();
    const target = cur.methods.find((m) => m.id === uvId);
    if (target) {
      store.setState({
        methods: cur.methods.map((m) => m.id === uvId
          ? {
              ...m,
              status: 'Draft',
              dataCollection: {
                ...m.dataCollection,
                cycleCount: uvId === 106 ? (cycle3 ? 3 : 1) : m.dataCollection.cycleCount,
              },
            }
          : m),
        rightDockOpen: true,
        rightDockTab: 'visual',
      });
    }
  }, { uvId: meta.uvId, cycle3: isExtraCycle3 });
  await page.waitForTimeout(160);
}

function resolveSectionLabel(methodType, sectionName, side) {
  if (methodType === 'TimeDrive' && sectionName === 'Pre-Processing') {
    return 'Processing';
  }
  return SECTION_LABELS[sectionName]?.[side] || sectionName;
}

async function selectUvSection(page, methodType, sectionName) {
  const label = resolveSectionLabel(methodType, sectionName, 'uv');
  const navBtn = page.getByRole('button', { name: new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}(\\s+\\d+)?$`) }).first();
  if (await navBtn.count()) {
    await navBtn.click();
    await page.waitForTimeout(220);
  }
  await page.evaluate(() => {
    window.getSelection?.()?.removeAllRanges();
    document.querySelectorAll('div').forEach((el) => {
      if (el.scrollTop > 0 && getComputedStyle(el).overflowY === 'auto') el.scrollTop = 0;
    });
  });
  await page.mouse.move(0, 0);
  await page.waitForTimeout(100);
}

async function openFpLibrary(page) {
  const methodsNav = page.getByText('Methods', { exact: true }).first();
  await methodsNav.waitFor({ state: 'visible', timeout: 15000 });
  await methodsNav.click();
  await page.locator('.ag-row').first().waitFor({ state: 'visible', timeout: 15000 });
  await page.waitForTimeout(300);
}

async function ensureFpMethod(page, methodType) {
  const meta = METHOD_META[methodType];
  const tabId = `tab-method:${meta.fpId}`;
  const panelId = `panel-method:${meta.fpId}`;
  const panel = page.locator(`[id="${panelId}"]`).first();
  const existingTab = page.locator(`[id="${tabId}"]`).first();
  if (await existingTab.count()) {
    await existingTab.click();
    await panel.locator('nav[aria-label="Method Sections"]').first().waitFor({ state: 'visible', timeout: 10000 });
    await page.waitForTimeout(150);
    return panelId;
  }
  const libTab = page.locator('[id="tab-methods"], [role="tab"]').filter({ hasText: /^Methods$|^Method Library$/i }).first();
  if (await libTab.count()) {
    await libTab.click();
    await page.locator('.ag-row').first().waitFor({ state: 'visible', timeout: 10000 });
    await page.waitForTimeout(150);
  }
  const targetRow = page.locator('.ag-row').filter({ hasText: meta.fpName.slice(0, 18) }).first();
  await targetRow.waitFor({ state: 'visible', timeout: 10000 });
  await targetRow.click();
  await page.waitForTimeout(150);
  const openBtn = page.getByRole('button', { name: /^Open Method$/i }).first();
  await openBtn.click({ timeout: 5000 });
  await page.locator(`[id="${tabId}"]`).first().waitFor({ state: 'visible', timeout: 10000 });
  await panel.locator('nav[aria-label="Method Sections"]').first().waitFor({ state: 'visible', timeout: 10000 });
  await page.waitForTimeout(250);
  return panelId;
}

async function selectFpSection(page, panelId, methodType, sectionName) {
  const label = resolveSectionLabel(methodType, sectionName, 'fp');
  const activePanel = page.locator(`[id="${panelId}"]`).first();
  const nav = activePanel.locator('nav[aria-label="Method Sections"]').first();
  const scope = (await nav.count()) ? nav : activePanel;
  const escaped = label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const navBtn = scope.getByRole('button', { name: new RegExp(`^${escaped}(\\b|\\s|$)`, 'i') }).first();
  if (await navBtn.count()) {
    await navBtn.click();
    await page.waitForTimeout(260);
  } else {
    throw new Error(`Section nav button not found for "${label}" in ${panelId}`);
  }
  const previewTab = activePanel.getByRole('tab', { name: /^Preview$/i }).first();
  if (await previewTab.count()) {
    await previewTab.click();
    await page.waitForTimeout(200);
  }
  await page.evaluate(() => {
    window.getSelection?.()?.removeAllRanges();
    document.querySelectorAll('div').forEach((el) => {
      if (el.scrollTop > 0 && getComputedStyle(el).overflowY === 'auto') el.scrollTop = 0;
    });
  });
  await page.mouse.move(0, 0);
  await page.waitForTimeout(100);
}

async function capturePair(uvPage, fpPage, row, versions, fpErrors, resetErrors) {
  const [wStr, hStr] = row['视口'].split('x');
  const viewport = { width: Number(wStr), height: Number(hStr) };
  const theme = row['主题'].toLowerCase();
  const density = row['密度'].toLowerCase();
  const caseDir = path.join(outRoot, row['编号']);
  fs.mkdirSync(caseDir, { recursive: true });

  await ensureUvMethod(uvPage, row['方法']);
  await selectUvSection(uvPage, row['方法'], row['页面']);
  const fpPanelId = await ensureFpMethod(fpPage, row['方法']);
  await selectFpSection(fpPage, fpPanelId, row['方法'], row['页面']);

  const uvBuf = await uvPage.screenshot({ fullPage: false, animations: 'disabled' });
  const fpBuf = await fpPage.screenshot({ fullPage: false, animations: 'disabled' });
  const uvMetrics = await collectDomMetrics(uvPage);
  const fpMetrics = await collectDomMetrics(fpPage, fpPanelId);

  const roi = { x: 240, y: 100, w: Math.max(0, viewport.width - 240), h: Math.max(0, viewport.height - 125) };
  const diff = diffImages(uvBuf, fpBuf, roi);

  fs.writeFileSync(path.join(caseDir, 'uv.png'), uvBuf);
  fs.writeFileSync(path.join(caseDir, 'fp.png'), fpBuf);
  fs.writeFileSync(path.join(caseDir, 'diff.png'), diff.diffPng);
  const capturedErrors = [...fpErrors];
  resetErrors();
  const metrics = {
    id: row['编号'],
    method: row['方法'],
    section: row['页面'],
    viewport: row['视口'],
    theme,
    density,
    versions,
    capturedAt: new Date().toISOString(),
    diff: {
      width: diff.width,
      height: diff.height,
      diffPixels: diff.diffPixels,
      totalPixels: diff.totalPixels,
      diffRatio: diff.diffRatio,
      roi,
      roiDiffPixels: diff.roiDiffPixels,
      roiTotalPixels: diff.roiTotalPixels,
      roiDiffRatio: diff.roiDiffRatio,
    },
    uv: uvMetrics,
    fp: fpMetrics,
    fpConsoleErrors: capturedErrors,
  };
  fs.writeFileSync(path.join(caseDir, 'metrics.json'), JSON.stringify(metrics, null, 2));
  console.log(`[${row['编号']}] diff=${(diff.roiDiffRatio * 100).toFixed(1)}% uvTitle="${uvMetrics.titleText}" fpTitle="${fpMetrics.titleText}" errors=${capturedErrors.length}`);
  return metrics;
}

async function main() {
  const opts = parseArgs();
  const rows = parseCsvRows(fs.readFileSync(csvPath, 'utf8'));
  const selected = rows.filter((r) => {
    if (opts.ids) return opts.ids.has(r['编号']);
    if (opts.method && r['方法'] !== opts.method) return false;
    if (opts.section && r['页面'] !== opts.section && r['分区编号'] !== opts.section) return false;
    if (opts.lsOnly && !(r['视口'] === '1440x900' && r['主题'] === 'Light' && r['密度'] === 'Standard')) return false;
    return true;
  });

  if (!selected.length) {
    console.error('No matching acceptance rows selected.');
    process.exit(1);
  }

  const uvCommit = execSync('git rev-parse --short HEAD', { cwd: uvRoot, encoding: 'utf8' }).trim();
  const fpCommit = execSync('git rev-parse --short HEAD', { cwd: repoRoot, encoding: 'utf8' }).trim();
  const stopServers = await ensureServers();
  const browser = await chromium.launch({ headless: true });

  const versions = { uv: uvCommit, fp: fpCommit, browser: browser.version() };
  try {
    const groups = new Map();
    for (const row of selected) {
      const key = `${row['视口']}|${row['主题']}|${row['密度']}`;
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push(row);
    }

    const summary = [];
    for (const [groupKey, groupRows] of groups) {
      const [vpStr, themeRaw, densityRaw] = groupKey.split('|');
      const [wStr, hStr] = vpStr.split('x');
      const viewport = { width: Number(wStr), height: Number(hStr) };
      const theme = themeRaw.toLowerCase();
      const density = densityRaw.toLowerCase();

      const uvCtx = await browser.newContext({ locale: 'en-US', deviceScaleFactor: 1, reducedMotion: 'reduce', viewport });
      const fpCtx = await browser.newContext({ locale: 'en-US', deviceScaleFactor: 1, reducedMotion: 'reduce', viewport });
      const uvPage = await uvCtx.newPage();
      const fpPage = await fpCtx.newPage();
      let fpErrors = [];
      fpPage.on('console', (msg) => {
        if (msg.type() === 'error' && !msg.text().includes('/hubs/acquisitions')) fpErrors.push(msg.text());
      });
      fpPage.on('pageerror', (err) => fpErrors.push(err.stack || err.message));

      await uvPage.addInitScript(({ t, d }) => {
        try {
          localStorage.setItem('spectrum-uv-theme-v1', t);
          localStorage.setItem('spectrum-uv-density-v1', d);
        } catch { /* ignore */ }
      }, { t: theme, d: density });
      await fpPage.addInitScript(({ t, d }) => {
        try {
          localStorage.setItem('flow-pilot-theme-v1', t);
          localStorage.setItem('flow-pilot-density-v1', d);
        } catch { /* ignore */ }
      }, { t: theme, d: density });

      await uvPage.goto(`${UV_URL}/methods`, { waitUntil: 'networkidle' });
      await fpPage.goto(FP_URL, { waitUntil: 'networkidle' });
      await freezeMotion(uvPage);
      await freezeMotion(fpPage);
      await openFpLibrary(fpPage);
      await fpPage.waitForTimeout(300);

      for (const row of groupRows) {
        try {
          summary.push(await capturePair(uvPage, fpPage, row, versions, fpErrors, () => { fpErrors = []; }));
        } catch (err) {
          console.error(`[${row['编号']}] FAILED:`, err.message);
          summary.push({ id: row['编号'], error: err.message });
        }
      }

      await uvCtx.close();
      await fpCtx.close();
    }

    fs.mkdirSync(outRoot, { recursive: true });
    fs.writeFileSync(path.join(outRoot, 'last-run-summary.json'), JSON.stringify({ versions, count: summary.length, summary }, null, 2));
  } finally {
    await browser.close();
    stopServers();
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
