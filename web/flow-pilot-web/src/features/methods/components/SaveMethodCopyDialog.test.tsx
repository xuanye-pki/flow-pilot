import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { SaveMethodCopyDialog } from './SaveMethodCopyDialog';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodDetail } from '../api/methodApi';

const stamp = { createdAtUtc: '2026-12-01T00:00:00Z', updatedAtUtc: '2026-12-01T00:00:00Z' };
const folders: MethodFolder[] = [
  { folderId: 'old', name: '旧目录', parentFolderId: null, libraryVersion: 1 },
  { folderId: 'new', name: '新目录', parentFolderId: null, libraryVersion: 1 },
];
const detail: WavelengthScanMethodDetail = {
  ...stamp, methodId: 'source', methodCode: 'M-001', name: '原方法', description: null,
  methodType: 'WavelengthProgram', draftVersion: 1, folderId: 'old', acquisitionType: null,
  configuration: { methodType: 'WavelengthProgram', schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths: [] },
  effectiveLampSwitchWavelengthNm: null, hasUnpublishedChanges: true, latestPublishedRevision: null, revisions: [],
};
const current = { ...detail, name: '服务端工作副本', draftVersion: 2, folderId: 'new' };
function fixture(getMethod: MethodApiClient['getMethod'], extra: Partial<React.ComponentProps<typeof SaveMethodCopyDialog>> = {}) {
  const user = userEvent.setup(), onSave = vi.fn();
  const api = { listFolders: vi.fn(async () => folders), getMethod };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const props = { api, detail, open: true, workingName: '本地名称', workingDescription: '本地说明', error: '', busy: false,
    onClose: vi.fn(), onSave, ...extra };
  const view = render(<QueryClientProvider client={client}><SaveMethodCopyDialog {...props} /></QueryClientProvider>);
  return { ...view, user, onSave, api, props, client };
}

describe('ordinary Save As source folder', () => {
  it.each([true, false])('copies responses by default and applies an opt-out only on confirm (%s)', async confirm => {
    const { user, onSave, props } = fixture(vi.fn(async () => current), { allowOmitCalibrationResponses: true });
    await screen.findByRole('button', { name: /Method library \/ 新目录/u });
    const choice = screen.getByRole('checkbox', { name: 'Copy standard responses' });
    expect(choice).toBeChecked();
    await user.click(choice);
    expect(choice).not.toBeChecked();
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: confirm ? 'Save independent copy' : 'Cancel' }));
    if (confirm) expect(onSave).toHaveBeenCalledExactlyOnceWith({
      name: '本地名称_Copy', description: '本地说明', folderId: 'new', omitCalibrationResponses: true,
    });
    else {
      expect(props.onClose).toHaveBeenCalledOnce();
      expect(onSave).not.toHaveBeenCalled();
    }
  });
  it.each([true, false])('gives an existing Scan a default-on baseline choice (confirm: %s)', async confirm => {
    const { user, onSave, props } = fixture(vi.fn(async () => current), { allowOmitScanBaselines: true });
    await screen.findByRole('button', { name: /Method library \/ 新目录/u });
    const choice = screen.getByRole('checkbox', { name: 'Keep scan baseline settings' });
    expect(choice).toBeChecked();
    expect(screen.queryByRole('checkbox', { name: 'Copy standard responses' })).not.toBeInTheDocument();
    await user.click(choice);
    expect(choice).not.toBeChecked();
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: confirm ? 'Save independent copy' : 'Cancel' }));
    if (confirm) expect(onSave).toHaveBeenCalledExactlyOnceWith({
      name: '本地名称_Copy', description: '本地说明', folderId: 'new', omitScanBaselines: true,
    });
    else {
      expect(props.onClose).toHaveBeenCalledOnce();
      expect(onSave).not.toHaveBeenCalled();
    }
  });

  it('waits for the authoritative folder, but still shows and submits the local working copy', async () => {
    let resolve!: (value: WavelengthScanMethodDetail) => void;
    const getMethod = vi.fn(() => new Promise<WavelengthScanMethodDetail>(done => { resolve = done; }));
    const { user, onSave } = fixture(getMethod);
    const save = screen.getByRole('button', { name: 'Save independent copy' });
    expect(save).toBeDisabled();
    expect(screen.getByText('Checking source folder…')).toBeInTheDocument();
    resolve(current);
    const selected = await screen.findByRole('button', { name: /Method library \/ 新目录/u });
    expect(selected).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('textbox', { name: 'New method name' })).toHaveValue('本地名称_Copy');
    expect(screen.getByText(/Source: M-001 \(draft r1\)/u)).toBeInTheDocument();
    await user.click(save);
    expect(getMethod).toHaveBeenCalledExactlyOnceWith('source');
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ name: '本地名称_Copy', description: '本地说明', folderId: 'new' });
  });

  it('blocks failed reads, supports retry, and never replaces an explicit root choice', async () => {
    const getMethod = vi.fn<MethodApiClient['getMethod']>()
      .mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(current);
    const { user, onSave } = fixture(getMethod);
    const save = screen.getByRole('button', { name: 'Save independent copy' });
    expect(await screen.findByText('Could not verify source folder.')).toBeInTheDocument();
    expect(save).toBeDisabled();
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Retry check' }));
    const root = await screen.findByRole('button', { name: /^Method library$/u });
    await user.click(root);
    expect(root).toHaveAttribute('aria-pressed', 'true');
    await user.click(save);
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ name: '本地名称_Copy', description: '本地说明', folderId: null });
  });

  it('rejects another source and does not submit if the local revision changes while open', async () => {
    const wrong = { ...current, methodId: 'other' };
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValueOnce(wrong).mockResolvedValueOnce(current);
    const { user, onSave, rerender, props, client } = fixture(getMethod);
    const save = screen.getByRole('button', { name: 'Save independent copy' });
    expect(await screen.findByText('Could not verify source folder.')).toBeInTheDocument();
    expect(save).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Retry check' }));
    expect(await screen.findByRole('button', { name: /Method library \/ 新目录/u })).toHaveAttribute('aria-pressed', 'true');
    rerender(<QueryClientProvider client={client}><SaveMethodCopyDialog {...props}
      detail={{ ...detail, draftVersion: 3 }} /></QueryClientProvider>);
    expect(screen.getByText('Source draft changed. Close and reopen Save As.')).toBeInTheDocument();
    expect(save).toBeDisabled();
    expect(onSave).not.toHaveBeenCalled();
  });

  it('refuses a fresh prepared copy after its folder lookup observes a newer draft', async () => {
    const { onSave } = fixture(vi.fn(async () => current), { preparedSampleOnly: true });
    expect(await screen.findByText('Source draft changed or is no longer copyable. Review the current version first.')).toBeInTheDocument();
    const save = screen.getByRole('button', { name: 'Save independent copy' });
    expect(save).toBeDisabled();
    fireEvent.submit(save.closest('form')!);
    expect(onSave).not.toHaveBeenCalled();
  });

  it.each([false, true])('shows only the dormant fields supported by the current copy scope (analyte: %s)', async includeManualDormantAnalyte => {
    const { onSave } = fixture(vi.fn(async () => detail), { manualDormantCopy: true, includeManualDormantAnalyte });
    await screen.findByRole('button', { name: /Method library \/ 旧目录/u });
    const helper = screen.getByText(/Preserves saved manual concentrations and dormant preparation data/u);
    if (includeManualDormantAnalyte) expect(helper).toHaveTextContent('analyte name and active calibration coefficient edits');
    else {
      expect(helper).not.toHaveTextContent('analyte name');
      expect(helper).toHaveTextContent('active factor or slope/intercept edits');
    }
    expect(onSave).not.toHaveBeenCalled();
  });

  it('names existing wavelengths and ordinary Sample manual concentrations only for a supporting dormant Wave scope', async () => {
    const { onSave } = fixture(vi.fn(async () => detail), { manualDormantCopy: true, includeManualDormantAnalyte: true,
      includeManualDormantSampleOptics: true });
    await screen.findByRole('button', { name: /Method library \/ 旧目录/u });
    expect(screen.getByText(/Preserves dormant preparation data/u)).toHaveTextContent('ordinary sample manual concentrations, existing wavelength values');
    expect(onSave).not.toHaveBeenCalled();
  });

  it('can retry the frozen prepared request without looking up the source or destination', async () => {
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockRejectedValue(new Error('Source unavailable'));
    const { user, api, onSave } = fixture(getMethod, { preparedSampleOnly: true, retryOriginal: true, allowOmitCalibrationResponses: true, allowOmitScanBaselines: true });
    expect(screen.queryByRole('checkbox', { name: 'Copy standard responses' })).not.toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Keep scan baseline settings' })).not.toBeInTheDocument();
    const retry = await screen.findByRole('button', { name: 'Retry original request' });
    expect(screen.queryByRole('textbox', { name: 'New method name' })).not.toBeInTheDocument();
    expect(retry).toBeEnabled();
    await user.click(retry);
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ name: '本地名称_Copy', description: '本地说明' });
    expect(getMethod).not.toHaveBeenCalled();
    expect(api.listFolders).not.toHaveBeenCalled();
  });

  it('keeps a terminal retry refusal visible when a reopened dialog returns to fresh entry', async () => {
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValue(detail);
    const { user, onSave, api, rerender, props, client } = fixture(getMethod, { preparedSampleOnly: true, retryOriginal: true, allowOmitCalibrationResponses: true, allowOmitScanBaselines: true });
    expect(screen.queryByRole('checkbox', { name: 'Copy standard responses' })).not.toBeInTheDocument();
    expect(screen.getByText(/If not yet saved, retrying replays the original request/u)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Retry original request' }));
    expect(onSave).toHaveBeenCalledTimes(1);
    expect(getMethod).not.toHaveBeenCalled();
    expect(api.listFolders).not.toHaveBeenCalled();
    const refusal = '此目录下已有同名文件夹。请选择现有目录或更改新目录名称。';
    rerender(<QueryClientProvider client={client}><SaveMethodCopyDialog {...props}
      retryOriginal={false} error={refusal} /></QueryClientProvider>);
    expect(await screen.findByRole('alert')).toHaveTextContent(refusal);
    expect(await screen.findByRole('button', { name: /Method library \/ 旧目录/u })).toBeVisible();
  });

  it('does not query a source when fixing the first-save destination', async () => {
    const getMethod = vi.fn(async () => current);
    const { user, onSave } = fixture(getMethod, { firstSaveDestination: { folderId: 'old' } });
    const save = await screen.findByRole('button', { name: 'Update save location' });
    await screen.findByRole('button', { name: /Method library \/ 旧目录/u });
    await user.click(save);
    expect(getMethod).not.toHaveBeenCalled();
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ folderId: 'old' }));
  });

  it('shows explicit adjustment warning when saving a Scan copy to another instrument model', async () => {
    const scanDetail: WavelengthScanMethodDetail = {
      ...detail,
      methodType: 'Scan',
      configuration: {
        methodType: 'Scan',
        schemaVersion: 1,
        instrumentModel: 'Lambda 365+',
        referenceAcquisition: {
          startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480,
          slitBandwidthNm: 1, measurementMode: 'Absorbance', uvLampEnabled: true,
          visibleLampEnabled: true, lampSwitchWavelengthNm: 319.2,
        },
        accessories: {
          linearCellChanger: { enabled: true, slotCount: 8, autozeroCell: 1, enabledSlots: [1], autozeroEveryCell: false },
        },
      },
    };
    const { user, onSave } = fixture(vi.fn(async () => scanDetail), { detail: scanDetail });
    await screen.findByRole('button', { name: /Method library \/ 旧目录/u });
    await user.click(screen.getByRole('combobox', { name: 'Target instrument model' }));
    await user.click(await screen.findByRole('option', { name: 'Lambda 35 Peak' }));
    const warning = await screen.findByRole('alert');
    expect(warning).toHaveTextContent('Reference scan profile');
    expect(warning).toHaveTextContent('Linear Cell Changer');
    await user.click(screen.getByRole('button', { name: 'Save independent copy' }));
    expect(onSave).toHaveBeenCalledExactlyOnceWith({
      name: '本地名称_Copy',
      description: '本地说明',
      folderId: 'old',
      targetModel: 'Lambda 35 Peak',
    });
  });
});
