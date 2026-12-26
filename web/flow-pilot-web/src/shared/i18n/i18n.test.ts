// @vitest-environment node
/// <reference types="node" />
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  createAppI18n,
  DEFAULT_LOCALE,
  getActiveLocale,
  i18n,
  I18N_NAMESPACES,
  resolveLocale,
  setAppLocale,
  SUPPORTED_LOCALES,
} from './index';
import { enUS } from './locales/en-US';

function collectLeafStrings(node: unknown): string[] {
  if (typeof node === 'string') return [node];
  if (node && typeof node === 'object') {
    return Object.values(node).flatMap(collectLeafStrings);
  }
  return [];
}

describe('i18n infrastructure', () => {
  it('normalizes supported and fallback locale tags', () => {
    expect(SUPPORTED_LOCALES).toEqual(['en-US']);
    expect(DEFAULT_LOCALE).toBe('en-US');
    expect(resolveLocale('en-US')).toBe('en-US');
    expect(resolveLocale('en_us')).toBe('en-US');
    expect(resolveLocale('en')).toBe('en-US');
    expect(resolveLocale('en-GB')).toBe('en-US');
    expect(resolveLocale('zh-CN')).toBe(DEFAULT_LOCALE);
    expect(resolveLocale('fr-FR')).toBe(DEFAULT_LOCALE);
    expect(resolveLocale('')).toBe(DEFAULT_LOCALE);
    expect(resolveLocale(undefined)).toBe(DEFAULT_LOCALE);
  });

  it('initializes synchronously and resolves typed namespaces and interpolations', () => {
    const instance = createAppI18n('en-US');
    expect(instance.isInitialized).toBe(true);
    expect(instance.language).toBe('en-US');
    expect(instance.t('editableList.addRow')).toBe('Add row');
    expect(instance.t('number.min', { min: 190 })).toBe('Enter a value greater than or equal to 190.');
    expect(instance.t('shell:tabs.closeNamed', { title: 'Methods' })).toBe('Close Methods');
    expect(instance.t('shell:nav.documents.measurement')).toBe('Measurement');
  });

  it('keeps active locale synchronized via setAppLocale', async () => {
    const resolved = await setAppLocale('en-US');
    expect(resolved).toBe('en-US');
    expect(getActiveLocale()).toBe('en-US');
    expect(i18n.language).toBe('en-US');
  });

  it('keeps en-US resource strings free of Chinese characters and non-empty', () => {
    expect(Object.keys(enUS).sort()).toEqual([...I18N_NAMESPACES].sort());
    const strings = collectLeafStrings(enUS);
    expect(strings.length).toBeGreaterThan(50);
    for (const text of strings) {
      expect(text.trim().length).toBeGreaterThan(0);
      expect(text).not.toMatch(/[\u4e00-\u9fff]/);
    }
  });

  it('round-trips multi-namespace JSON <-> CSV and rejects placeholder mismatches', () => {
    const scriptPath = path.resolve(process.cwd(), 'scripts/i18n-csv.mjs');
    const localesSrc = path.resolve(process.cwd(), 'src/shared/i18n/locales');
    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'flow-pilot-i18n-'));

    try {
      const csvPath = path.join(tmpDir, 'translations.csv');
      const targetLocalesDir = path.join(tmpDir, 'locales');

      execFileSync(process.execPath, [scriptPath, 'export', '--locales-dir', localesSrc, '--file', csvPath]);
      const csvContent = fs.readFileSync(csvPath, 'utf8');
      expect(csvContent.startsWith('\uFEFFnamespace,key,en-US')).toBe(true);
      expect(csvContent).toContain('shell,tabs.closeNamed,Close {{title}}');

      execFileSync(process.execPath, [scriptPath, 'import', '--locales-dir', targetLocalesDir, '--file', csvPath]);
      for (const [ns, expected] of Object.entries(enUS)) {
        const imported = JSON.parse(fs.readFileSync(path.join(targetLocalesDir, `en-US/${ns}.json`), 'utf8'));
        expect(imported).toEqual(expected);
      }

      const badCsvPath = path.join(tmpDir, 'bad.csv');
      fs.writeFileSync(
        badCsvPath,
        'namespace,key,en-US,de-DE\r\nshell,tabs.closeNamed,Close {{title}},Schliessen {{name}}\r\n',
        'utf8',
      );
      expect(() =>
        execFileSync(process.execPath, [scriptPath, 'import', '--locales-dir', targetLocalesDir, '--file', badCsvPath], {
          stdio: 'pipe',
        }),
      ).toThrow();
    } finally {
      fs.rmSync(tmpDir, { recursive: true, force: true });
    }
  });
});
