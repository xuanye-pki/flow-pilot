import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { execSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(__dirname, '..');
const repoRoot = path.resolve(webRoot, '../..');
const uvRoot = path.resolve(repoRoot, '../spectrum-uv');
const outRoot = path.join(repoRoot, 'artifacts/method-editor-ui-acceptance');

const uvRequire = createRequire(path.join(uvRoot, 'package.json'));
const { chromium } = uvRequire('@playwright/test');

const UV_URL = process.env.UV_URL || 'http://localhost:5175';
const FP_URL = process.env.FP_URL || 'http://127.0.0.1:5173';

const METHOD_META = {
  Scan: { fpId: 'm-sc-001', fpName: 'Pharma_API_UVScan', uvId: 103 },
  ScanningQuant: { fpId: 'm-sq-001', fpName: 'DNA_Purity_260_280', uvId: 101 },
  WavelengthProgram: { fpId: 'm-wp-001', fpName: 'USP_857_Photometric', uvId: 106 },
  WavelengthQuant: { fpId: 'm-wq-001', fpName: 'Protein_BCA_562', uvId: 102 },
  TimeDrive: { fpId: 'm-td-001', fpName: 'Enzyme_Kinetics_340nm', uvId: 104 },
  ThermalDenaturation: { fpId: 'm-th-001', fpName: 'Oligo_Tm_Ramp_260', uvId: 105 },
};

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
  let off = 8;
  let width = 0;
  let height = 0;
  const idat = [];
  while (off < buf.length) {
    const len = buf.readUInt32BE(off);
    const type = buf.toString('ascii', off + 4, off + 8);
    const data = buf.subarray(off + 8, off + 8 + len);
    if (type === 'IHDR') {
      width = data.readUInt32BE(0);
      height = data.readUInt32BE(4);
    } else if (type === 'IDAT') {
      idat.push(data);
    } else if (type === 'IEND') break;
    off += 12 + len;
  }
  const raw = zlib.inflateSync(Buffer.concat(idat));
  const bpp = 4;
  const stride = width * bpp;
  const out = Buffer.alloc(height * stride);
  let src = 0;
  for (let y = 0; y < height; y++) {
    const filter = raw[src++];
    const rowStart = y * stride;
    for (let x = 0; x < stride; x++) {
      const byte = raw[src++];
      const a = x >= bpp ? out[rowStart + x - bpp] : 0;
      const b = y > 0 ? out[rowStart - stride + x] : 0;
      const c = y > 0 && x >= bpp ? out[rowStart - stride + x - bpp] : 0;
      let val = byte;
      if (filter === 1) val = (byte + a) & 255;
      else if (filter === 2) val = (byte + b) & 255;
      else if (filter === 3) val = (byte + ((a + b) >> 1)) & 255;
      else if (filter === 4) val = (byte + paeth(a, b, c)) & 255;
      out[rowStart + x] = val;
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

function chunk(type, data) {
  const len = Buffer.alloc(4);
  len.writeUInt32BE(data.length, 0);
  const t = Buffer.from(type, 'ascii');
  const crc = Buffer.alloc(4);
  crc.writeUInt32BE(crc32(Buffer.concat([t, data])), 0);
  return Buffer.concat([len, t, data, crc]);
}

function encodePng(w, h, rgba) {
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(w, 0);
  ihdr.writeUInt32BE(h, 4);
  ihdr[8] = 8;
  ihdr[9] = 6;
  const stride = w * 4;
  const raw = Buffer.alloc((stride + 1) * h);
  for (let y = 0; y < h; y++) rgba.copy(raw, y * (stride + 1) + 1, y * stride, (y + 1) * stride);
  return Buffer.concat([
    Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]),
    chunk('IHDR', ihdr),
    chunk('IDAT', zlib.deflateSync(raw, { level: 3 })),
    chunk('IEND', Buffer.alloc(0)),
  ]);
}

function diffPng(uvBuf, fpBuf) {
  const a = decodePng(uvBuf);
  const b = decodePng(fpBuf);
  const w = Math.min(a.width, b.width);
  const h = Math.min(a.height, b.height);
  const out = Buffer.alloc(w * h * 4);
  const roi = { x: 240, y: 100, w: Math.max(0, w - 240), h: Math.max(0, h - 125) };
  let diffPixels = 0;
  let roiDiffPixels = 0;
  let roiTotalPixels = 0;
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const ia = (y * a.width + x) * 4;
      const ib = (y * b.width + x) * 4;
      const io = (y * w + x) * 4;
      const d = Math.max(
        Math.abs(a.data[ia] - b.data[ib]),
        Math.abs(a.data[ia + 1] - b.data[ib + 1]),
        Math.abs(a.data[ia + 2] - b.data[ib + 2]),
      );
      if (d > 12) {
        diffPixels++;
        out[io] = 220; out[io + 1] = 38; out[io + 2] = 38; out[io + 3] = 255;
      } else {
        const g = Math.round((a.data[ia] * 0.3 + a.data[ia + 1] * 0.59 + a.data[ia + 2] * 0.11) * 0.35 + 165);
        out[io] = g; out[io + 1] = g; out[io + 2] = g; out[io + 3] = 255;
      }
      if (x >= roi.x && x < roi.x + roi.w && y >= roi.y && y < roi.y + roi.h) {
        roiTotalPixels++;
        if (d > 12) roiDiffPixels++;
      }
    }
  }
  return {
    png: encodePng(w, h, out),
    diffRatio: Number((diffPixels / (w * h)).toFixed(4)),
    roiDiffRatio: Number((roiDiffPixels / roiTotalPixels).toFixed(4)),
    roiDiffPixels,
    roiTotalPixels,
  };
}

async function openFp(page, methodType, sectionLabel) {
  const meta = METHOD_META[methodType];
  const tabId = `tab-method:${meta.fpId}`;
  const panelId = `panel-method:${meta.fpId}`;
  const panel = page.locator(`[id="${panelId}"]`).first();
  if (await page.locator(`[id="${tabId}"]`).count()) {
    await page.locator(`[id="${tabId}"]`).first().click();
  } else {
    const libTab = page.locator('[id="tab-methods"], [role="tab"]').filter({ hasText: /^Methods$|^Method Library$/i }).first();
    if (await libTab.count()) await libTab.click();
    const row = page.locator('.ag-row').filter({ hasText: meta.fpName }).first();
    await row.waitFor({ state: 'visible', timeout: 10000 });
    await row.click();
    await page.getByRole('button', { name: /^Open Method$/i }).first().click();
  }
  await panel.locator('nav[aria-label="Method Sections"]').first().waitFor({ state: 'visible', timeout: 10000 });
  const esc = sectionLabel.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  await panel.locator('nav[aria-label="Method Sections"]').getByRole('button', { name: new RegExp(`^${esc}(\\b|\\s|$)`, 'i') }).first().click();
  await page.waitForTimeout(240);
  const previewTab = panel.getByRole('tab', { name: /^Preview$/i }).first();
  if (await previewTab.count()) await previewTab.click();
  await page.waitForTimeout(160);
  return panel;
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

async function openUv(page, methodType, sectionLabel) {
  const meta = METHOD_META[methodType];
  await page.evaluate(async (id) => {
    const mod = await import('/src/store/useWorkbenchStore.ts');
    const st = mod.useWorkbenchStore;
    if (st.getState().activeTab !== id) st.getState().openMethodTab(id);
    const cur = st.getState();
    const target = cur.methods.find((m) => m.id === id);
    if (target) {
      st.setState({
        methods: cur.methods.map((m) => m.id === id
          ? {
              ...m,
              status: 'Draft',
              dataCollection: {
                ...m.dataCollection,
                cycleCount: id === 106 ? 1 : m.dataCollection.cycleCount,
              },
            }
          : m),
      });
    }
    st.setState({ rightDockOpen: true, rightDockTab: 'visual' });
  }, meta.uvId);
  await page.waitForTimeout(180);
  const esc = sectionLabel.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  await page.getByRole('button', { name: new RegExp(`^${esc}(\\s+\\d+)?$`) }).first().click();
  await page.waitForTimeout(220);
}

const SCENARIOS = [
  { id: 'S0-1440-LS-collapsed', method: 'WavelengthProgram', section: 'Data Collection', label: '侧栏折叠', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('button', { name: /Collapse.*sections|Toggle method sections/i }).first().click().catch(() => {});
    await p.getByRole('button', { name: /Collapse.*sections|Toggle method sections/i }).first().click().catch(() => {});
    await fp.waitForTimeout(150);
  } },
  { id: 'S0-1440-LS-inspector', method: 'ScanningQuant', section: 'Sample Info', label: 'Inspector 选项卡', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('tab', { name: /^Inspector$/i }).first().click();
    await p.getByRole('tab', { name: /^Inspector$/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'S0-1440-LS-sop', method: 'ScanningQuant', section: 'Data Collection', label: 'SOP 选项卡', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('tab', { name: /^SOP$/i }).first().click();
    await p.getByRole('tab', { name: /^SOP$/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'S0-1440-LS-issues', method: 'ScanningQuant', section: 'Data Collection', label: 'Issues 选项卡', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('tab', { name: /^Issues/i }).first().click();
    await p.getByRole('tab', { name: /^Issues/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'WP-A3-1440-LS-cycle3', method: 'WavelengthProgram', section: 'Data Collection', label: '3 次循环', fpOnly: false, act: async (uv, fp, p) => {
    const uvCycle = uv.getByLabel(/Cycle Count/i).first();
    const fpCycle = p.getByLabel(/Cycle Count/i).first();
    await uvCycle.fill('3');
    await uvCycle.blur();
    await fpCycle.fill('3');
    await fpCycle.blur();
    await fp.waitForTimeout(180);
  } },
  { id: 'WP-A3-1440-LS-many', method: 'WavelengthProgram', section: 'Data Collection', label: '多波长折行', fpOnly: false, act: async (uv, fp, p) => {
    const extra = '210, 220, 275, 290, 410, 450, 520, 600, 720, 810';
    await uv.getByPlaceholder('e.g., 230, 340').first().fill(extra);
    await uv.getByRole('button', { name: /^Add$/i }).first().click();
    await p.getByPlaceholder('e.g., 230, 340').first().fill(extra);
    await p.getByRole('button', { name: /Add$/i }).first().click();
    await fp.waitForTimeout(220);
  } },
  { id: 'WQ-A4-1440-LS-refblock', method: 'WavelengthQuant', section: 'Data Collection', label: '删除被引用波长拦截', fpOnly: true, act: async (_uv, fp, p) => {
    const del = p.getByText('562 nm').first().locator('xpath=ancestor::div[contains(@class,"MuiChip-root")]').locator('.MuiChip-deleteIcon');
    await del.click();
    await fp.waitForTimeout(180);
  } },
  { id: 'SQ-A2-1440-LS-dropdown', method: 'ScanningQuant', section: 'Data Collection', label: '扫描速度下拉展开', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('combobox', { name: /Scan Speed/i }).first().click();
    await p.getByRole('combobox', { name: /Scan Speed/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'TD-A6-1440-LS-min', method: 'TimeDrive', section: 'Data Collection', label: '时间单位切换分钟', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('combobox', { name: /Time Unit/i }).first().click();
    await uv.getByRole('option', { name: /Minutes/i }).first().click();
    await p.getByRole('combobox', { name: /Time Unit/i }).first().click();
    await fp.getByRole('option', { name: /Minutes/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'SQ-Q1-1440-LS-onepoint', method: 'ScanningQuant', section: "Beer's Law Quant", label: '单点基线', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('combobox', { name: /Baseline Mode/i }).first().click();
    await uv.getByRole('option', { name: /1-Point/i }).first().click();
    await p.getByRole('combobox', { name: /Baseline Mode/i }).first().click();
    await fp.getByRole('option', { name: /1-Point/i }).first().click();
    await fp.waitForTimeout(200);
  } },
  { id: 'TD-T1-1440-LS-endpoint', method: 'TimeDrive', section: 'Rate', label: 'Endpoint 模式', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('button', { name: /Endpoint Analysis/i }).first().click();
    await p.getByRole('button', { name: /Endpoint Analysis/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'TH-T2-1440-LS-multistage', method: 'ThermalDenaturation', section: 'Ramp', label: '多阶段温程', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('button', { name: /Add Ramp/i }).first().click();
    await p.getByRole('button', { name: /Add Ramp/i }).first().click();
    await fp.waitForTimeout(220);
  } },
  { id: 'SQ-C1-1440-LS-format', method: 'ScanningQuant', section: 'Sample Info', label: 'Format Table 面板', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('button', { name: /Format Table/i }).first().click();
    await p.getByRole('button', { name: /Format Table/i }).first().click();
    await fp.waitForTimeout(220);
  } },
  { id: 'SQ-C3-1440-LS-never', method: 'ScanningQuant', section: 'Corrections', label: 'Never Expire 勾选', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('checkbox', { name: /Never Expire/i }).first().click();
    await p.getByRole('checkbox', { name: /Never Expire/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'SQ-C4-1440-LS-sigfigs', method: 'ScanningQuant', section: 'Output & Options', label: 'Sig. Figures 精度', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('button', { name: /Sig\. Figures/i }).first().click();
    await p.getByRole('button', { name: /Sig\. Figures/i }).first().click();
    await fp.waitForTimeout(180);
  } },
  { id: 'SQ-P2-1440-LS-expanded', method: 'ScanningQuant', section: 'Post-Processing', label: '公式展开视图', fpOnly: false, act: async (uv, fp, p) => {
    await uv.getByRole('button', { name: /Expand/i }).first().click();
    await p.getByRole('button', { name: /Expand/i }).first().click();
    await fp.waitForTimeout(200);
  } },
];

async function main() {
  const idsArg = process.argv.slice(2).find((a) => a.startsWith('--ids='));
  const targetIds = idsArg ? new Set(idsArg.slice(6).split(',').map((s) => s.trim()).filter(Boolean)) : null;
  const selected = targetIds ? SCENARIOS.filter((s) => targetIds.has(s.id)) : SCENARIOS;
  const summaryPath = path.join(outRoot, 'extras-summary.json');
  const existingById = new Map();
  if (targetIds && fs.existsSync(summaryPath)) {
    const prev = JSON.parse(fs.readFileSync(summaryPath, 'utf8'));
    for (const r of prev.results || []) existingById.set(r.id, r);
  }

  const uvCommit = execSync('git rev-parse --short HEAD', { cwd: uvRoot, encoding: 'utf8' }).trim();
  const fpCommit = execSync('git rev-parse --short HEAD', { cwd: repoRoot, encoding: 'utf8' }).trim();
  const browser = await chromium.launch({ headless: true });
  const runResults = new Map();
  try {
    for (const sc of selected) {
      const caseDir = path.join(outRoot, sc.id);
      fs.mkdirSync(caseDir, { recursive: true });
      const uvCtx = await browser.newContext({ locale: 'en-US', deviceScaleFactor: 1, reducedMotion: 'reduce', viewport: { width: 1440, height: 900 } });
      const fpCtx = await browser.newContext({ locale: 'en-US', deviceScaleFactor: 1, reducedMotion: 'reduce', viewport: { width: 1440, height: 900 } });
      const uvPage = await uvCtx.newPage();
      const fpPage = await fpCtx.newPage();
      await uvPage.addInitScript(() => { localStorage.setItem('spectrum-uv-theme-v1', 'light'); localStorage.setItem('spectrum-uv-density-v1', 'standard'); });
      await fpPage.addInitScript(() => { localStorage.setItem('flow-pilot-theme-v1', 'light'); localStorage.setItem('flow-pilot-density-v1', 'standard'); });
      try {
        await uvPage.goto(`${UV_URL}/methods`, { waitUntil: 'networkidle' });
        await fpPage.goto(FP_URL, { waitUntil: 'networkidle' });
        await fpPage.getByText('Methods', { exact: true }).first().click();
        await fpPage.locator('.ag-row').first().waitFor({ state: 'visible', timeout: 15000 });
        await openUv(uvPage, sc.method, sc.section);
        const panel = await openFp(fpPage, sc.method, sc.section);
        await sc.act(uvPage, fpPage, panel);
        await freezeMotion(uvPage);
        await freezeMotion(fpPage);
        const fpBuf = await fpPage.screenshot({ fullPage: false, animations: 'disabled' });
        fs.writeFileSync(path.join(caseDir, 'fp.png'), fpBuf);
        let diffMeta = null;
        if (!sc.fpOnly) {
          const uvBuf = await uvPage.screenshot({ fullPage: false, animations: 'disabled' });
          const d = diffPng(uvBuf, fpBuf);
          fs.writeFileSync(path.join(caseDir, 'uv.png'), uvBuf);
          fs.writeFileSync(path.join(caseDir, 'diff.png'), d.png);
          diffMeta = { diffRatio: d.diffRatio, roiDiffRatio: d.roiDiffRatio, roiDiffPixels: d.roiDiffPixels, roiTotalPixels: d.roiTotalPixels };
        }
        const metrics = { id: sc.id, method: sc.method, section: sc.section, label: sc.label, fpOnly: sc.fpOnly, versions: { uv: uvCommit, fp: fpCommit, browser: browser.version() }, capturedAt: new Date().toISOString(), diff: diffMeta };
        fs.writeFileSync(path.join(caseDir, 'metrics.json'), JSON.stringify(metrics, null, 2));
        console.log(`[${sc.id}] ${diffMeta ? `diff=${(diffMeta.roiDiffRatio * 100).toFixed(1)}%` : 'fp-only'} OK`);
        runResults.set(sc.id, metrics);
      } catch (err) {
        console.error(`[${sc.id}] FAILED:`, err.message);
        runResults.set(sc.id, { id: sc.id, method: sc.method, section: sc.section, label: sc.label, error: err.message });
      } finally {
        await uvCtx.close();
        await fpCtx.close();
      }
    }
    const mergedResults = SCENARIOS.map((sc) => runResults.get(sc.id) || existingById.get(sc.id)).filter(Boolean);
    fs.writeFileSync(summaryPath, JSON.stringify({ versions: { uv: uvCommit, fp: fpCommit, browser: browser.version() }, count: mergedResults.length, results: mergedResults }, null, 2));
  } finally {
    await browser.close();
  }
}

main().catch((e) => { console.error(e); process.exit(1); });
