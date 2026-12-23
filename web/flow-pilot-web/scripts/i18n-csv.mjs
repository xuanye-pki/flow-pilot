#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const DEFAULT_LOCALES_DIR = path.join(ROOT_DIR, 'src', 'shared', 'i18n', 'locales');
const DEFAULT_CSV_FILE = path.join(ROOT_DIR, 'i18n-translations.csv');
const BASE_LOCALE = 'en-US';
const PLACEHOLDER_RE = /\{\{\s*([a-zA-Z0-9_.-]+)\s*\}\}/g;

/**
 * Flattens a nested translation object into dot-delimited key-value entries.
 */
export function flattenObject(obj, prefix = '', out = new Map()) {
  for (const [key, value] of Object.entries(obj)) {
    const fullKey = prefix ? `${prefix}.${key}` : key;
    if (value !== null && typeof value === 'object' && !Array.isArray(value)) {
      flattenObject(value, fullKey, out);
    } else if (typeof value === 'string') {
      out.set(fullKey, value);
    } else {
      throw new Error(`Unsupported value type at "${fullKey}": expected string or nested object.`);
    }
  }
  return out;
}

/**
 * Sets a dot-delimited key into a nested object, rejecting path collisions.
 */
export function setNestedValue(target, dottedKey, value) {
  const parts = dottedKey.split('.');
  let cursor = target;
  for (let i = 0; i < parts.length; i++) {
    const part = parts[i];
    if (!part) {
      throw new Error(`Invalid empty key segment in "${dottedKey}".`);
    }
    if (i === parts.length - 1) {
      if (cursor[part] !== undefined && typeof cursor[part] === 'object') {
        throw new Error(`Key collision at "${dottedKey}": already defined as an object.`);
      }
      cursor[part] = value;
    } else {
      if (cursor[part] === undefined) {
        cursor[part] = {};
      } else if (typeof cursor[part] !== 'object' || cursor[part] === null) {
        throw new Error(`Key collision at "${dottedKey}": "${parts.slice(0, i + 1).join('.')}" is already a string.`);
      }
      cursor = cursor[part];
    }
  }
}

export function extractPlaceholders(text) {
  const found = new Set();
  for (const match of text.matchAll(PLACEHOLDER_RE)) {
    found.add(match[1]);
  }
  return [...found].sort();
}

/**
 * RFC-4180 CSV encoder. Quotes fields containing commas, quotes, CR, or LF.
 */
export function encodeCsv(rows) {
  const escapeCell = (cell) => {
    const str = String(cell ?? '');
    if (/[",\r\n]/.test(str)) {
      return `"${str.replace(/"/g, '""')}"`;
    }
    return str;
  };
  return `${rows.map((row) => row.map(escapeCell).join(',')).join('\r\n')}\r\n`;
}

/**
 * RFC-4180 CSV parser supporting UTF-8 BOM, quoted fields, escaped quotes, and embedded newlines.
 */
export function parseCsv(rawText) {
  const text = rawText.replace(/^\uFEFF/, '');
  const rows = [];
  let row = [];
  let cell = '';
  let inQuotes = false;

  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (inQuotes) {
      if (ch === '"') {
        if (text[i + 1] === '"') {
          cell += '"';
          i += 1;
        } else {
          inQuotes = false;
        }
      } else {
        cell += ch;
      }
    } else if (ch === '"') {
      inQuotes = true;
    } else if (ch === ',') {
      row.push(cell);
      cell = '';
    } else if (ch === '\r' || ch === '\n') {
      if (ch === '\r' && text[i + 1] === '\n') i += 1;
      row.push(cell);
      if (row.some((value) => value !== '')) {
        rows.push(row);
      }
      row = [];
      cell = '';
    } else {
      cell += ch;
    }
  }

  if (inQuotes) {
    throw new Error('Malformed CSV: unterminated quoted field.');
  }
  if (cell.length > 0 || row.length > 0) {
    row.push(cell);
    if (row.some((value) => value !== '')) {
      rows.push(row);
    }
  }

  return rows;
}

function listLocales(localesDir) {
  if (!fs.existsSync(localesDir)) {
    throw new Error(`Locales directory not found: ${localesDir}`);
  }
  const dirs = fs
    .readdirSync(localesDir, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name)
    .sort();

  return dirs.sort((a, b) => {
    if (a === BASE_LOCALE) return -1;
    if (b === BASE_LOCALE) return 1;
    return a.localeCompare(b);
  });
}

export function exportCsv({ localesDir = DEFAULT_LOCALES_DIR, csvFile = DEFAULT_CSV_FILE } = {}) {
  const locales = listLocales(localesDir);
  if (locales.length === 0) {
    throw new Error(`No locale directories found under ${localesDir}`);
  }

  const catalog = new Map();
  const namespaces = new Set();

  for (const locale of locales) {
    const dir = path.join(localesDir, locale);
    const jsonFiles = fs
      .readdirSync(dir)
      .filter((name) => name.endsWith('.json'))
      .sort();

    for (const fileName of jsonFiles) {
      const ns = path.basename(fileName, '.json');
      namespaces.add(ns);
      const raw = JSON.parse(fs.readFileSync(path.join(dir, fileName), 'utf8'));
      const flat = flattenObject(raw);

      if (!catalog.has(ns)) catalog.set(ns, new Map());
      const nsMap = catalog.get(ns);
      for (const [key, value] of flat.entries()) {
        if (!nsMap.has(key)) nsMap.set(key, new Map());
        nsMap.get(key).set(locale, value);
      }
    }
  }

  const rows = [['namespace', 'key', ...locales]];
  for (const ns of [...namespaces].sort()) {
    const nsMap = catalog.get(ns);
    for (const [key, localeMap] of nsMap.entries()) {
      rows.push([ns, key, ...locales.map((locale) => localeMap.get(locale) ?? '')]);
    }
  }

  fs.mkdirSync(path.dirname(csvFile), { recursive: true });
  // Write UTF-8 with BOM so Excel displays symbols (·, λ, …) and CJK characters properly.
  fs.writeFileSync(csvFile, `\uFEFF${encodeCsv(rows)}`, 'utf8');
  return { locales, rowCount: rows.length - 1, csvFile };
}

export function importCsv({ localesDir = DEFAULT_LOCALES_DIR, csvFile = DEFAULT_CSV_FILE } = {}) {
  if (!fs.existsSync(csvFile)) {
    throw new Error(`CSV file not found: ${csvFile}`);
  }

  const rows = parseCsv(fs.readFileSync(csvFile, 'utf8'));
  if (rows.length < 2) {
    throw new Error('CSV file must contain a header row and at least one translation row.');
  }

  const [header, ...dataRows] = rows;
  const nsIdx = header.indexOf('namespace');
  const keyIdx = header.indexOf('key');
  if (nsIdx === -1 || keyIdx === -1) {
    throw new Error('CSV header must include "namespace" and "key" columns.');
  }

  const localeColumns = header
    .map((col, idx) => ({ locale: col.trim(), idx }))
    .filter(({ locale, idx }) => idx !== nsIdx && idx !== keyIdx && locale.length > 0);

  if (localeColumns.length === 0) {
    throw new Error('CSV header must include at least one locale column (e.g., "en-US").');
  }

  const baseCol = localeColumns.find(({ locale }) => locale === BASE_LOCALE) ?? localeColumns[0];
  const seenKeys = new Set();
  const placeholderErrors = [];
  const output = new Map();

  for (let rowIndex = 0; rowIndex < dataRows.length; rowIndex++) {
    const row = dataRows[rowIndex];
    const lineNum = rowIndex + 2;
    const ns = (row[nsIdx] ?? '').trim();
    const key = (row[keyIdx] ?? '').trim();

    if (!ns || !key) {
      throw new Error(`Line ${lineNum}: "namespace" and "key" must not be empty.`);
    }

    const compositeKey = `${ns}:${key}`;
    if (seenKeys.has(compositeKey)) {
      throw new Error(`Line ${lineNum}: duplicate translation key "${compositeKey}".`);
    }
    seenKeys.add(compositeKey);

    const baseValue = row[baseCol.idx] ?? '';
    const basePlaceholders = extractPlaceholders(baseValue);

    for (const { locale, idx } of localeColumns) {
      const value = row[idx] ?? '';
      if (!value) continue;

      if (locale !== baseCol.locale) {
        const targetPlaceholders = extractPlaceholders(value);
        if (JSON.stringify(basePlaceholders) !== JSON.stringify(targetPlaceholders)) {
          placeholderErrors.push(
            `Line ${lineNum} [${locale}] ${compositeKey}: expected placeholders [${basePlaceholders.join(', ')}], got [${targetPlaceholders.join(', ')}]`,
          );
        }
      }

      if (!output.has(locale)) output.set(locale, new Map());
      const nsMap = output.get(locale);
      if (!nsMap.has(ns)) nsMap.set(ns, {});
      setNestedValue(nsMap.get(ns), key, value);
    }
  }

  if (placeholderErrors.length > 0) {
    throw new Error(`Placeholder mismatch detected:\n${placeholderErrors.join('\n')}`);
  }

  let filesWritten = 0;
  for (const [locale, nsMap] of output.entries()) {
    const dir = path.join(localesDir, locale);
    fs.mkdirSync(dir, { recursive: true });
    for (const [ns, data] of nsMap.entries()) {
      const outFile = path.join(dir, `${ns}.json`);
      fs.writeFileSync(outFile, `${JSON.stringify(data, null, 2)}\n`, 'utf8');
      filesWritten += 1;
    }
  }

  return { locales: [...output.keys()], filesWritten, rowCount: dataRows.length };
}

function parseCliArgs(argv) {
  const [command, ...rest] = argv;
  let csvFile = DEFAULT_CSV_FILE;
  let localesDir = DEFAULT_LOCALES_DIR;

  for (let i = 0; i < rest.length; i++) {
    if (rest[i] === '--file' && rest[i + 1]) {
      csvFile = path.resolve(rest[++i]);
    } else if (rest[i] === '--locales-dir' && rest[i + 1]) {
      localesDir = path.resolve(rest[++i]);
    }
  }
  return { command, csvFile, localesDir };
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  const { command, csvFile, localesDir } = parseCliArgs(process.argv.slice(2));
  try {
    if (command === 'export') {
      const res = exportCsv({ localesDir, csvFile });
      console.log(`Exported ${res.rowCount} keys (${res.locales.join(', ')}) -> ${path.relative(ROOT_DIR, res.csvFile) || res.csvFile}`);
    } else if (command === 'import') {
      const res = importCsv({ localesDir, csvFile });
      console.log(`Imported ${res.rowCount} rows into ${res.filesWritten} JSON files (${res.locales.join(', ')})`);
    } else {
      console.error('Usage: node scripts/i18n-csv.mjs <export|import> [--file <csvPath>] [--locales-dir <dir>]');
      process.exit(1);
    }
  } catch (err) {
    console.error(`[i18n-csv] ${err instanceof Error ? err.message : String(err)}`);
    process.exit(1);
  }
}
