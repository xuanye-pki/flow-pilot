import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { SaveMethodCopyDialog } from './SaveMethodCopyDialog';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodDetail } from './methodApi';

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
    await screen.findByRole('button', { name: /方法库 \/ 新目录/u });
    const choice = screen.getByRole('checkbox', { name: '复制标准响应' });
    expect(choice).toBeChecked();
    await user.click(choice);
    expect(choice).not.toBeChecked();
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: confirm ? '保存独立副本' : '取消' }));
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
    await screen.findByRole('button', { name: /方法库 \/ 新目录/u });
    const choice = screen.getByRole('checkbox', { name: '保留扫描基线设置' });
    expect(choice).toBeChecked();
    expect(screen.queryByRole('checkbox', { name: '复制标准响应' })).not.toBeInTheDocument();
    await user.click(choice);
    expect(choice).not.toBeChecked();
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: confirm ? '保存独立副本' : '取消' }));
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
    const save = screen.getByRole('button', { name: '保存独立副本' });
    expect(save).toBeDisabled();
    expect(screen.getByText('正在核对来源目录…')).toBeInTheDocument();
    resolve(current);
    const selected = await screen.findByRole('button', { name: /方法库 \/ 新目录/u });
    expect(selected).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('textbox', { name: '新方法名称' })).toHaveValue('本地名称_Copy');
    expect(screen.getByText(/来源：M-001（草稿 r1）/u)).toBeInTheDocument();
    await user.click(save);
    expect(getMethod).toHaveBeenCalledExactlyOnceWith('source');
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ name: '本地名称_Copy', description: '本地说明', folderId: 'new' });
  });

  it('blocks failed reads, supports retry, and never replaces an explicit root choice', async () => {
    const getMethod = vi.fn<MethodApiClient['getMethod']>()
      .mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(current);
    const { user, onSave } = fixture(getMethod);
    const save = screen.getByRole('button', { name: '保存独立副本' });
    expect(await screen.findByText('未能核对来源目录。')).toBeInTheDocument();
    expect(save).toBeDisabled();
    expect(onSave).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: '重试核对' }));
    const root = await screen.findByRole('button', { name: /^方法库$/u });
    await user.click(root);
    expect(root).toHaveAttribute('aria-pressed', 'true');
    await user.click(save);
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ name: '本地名称_Copy', description: '本地说明', folderId: null });
  });

  it('rejects another source and does not submit if the local revision changes while open', async () => {
    const wrong = { ...current, methodId: 'other' };
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValueOnce(wrong).mockResolvedValueOnce(current);
    const { user, onSave, rerender, props, client } = fixture(getMethod);
    const save = screen.getByRole('button', { name: '保存独立副本' });
    expect(await screen.findByText('未能核对来源目录。')).toBeInTheDocument();
    expect(save).toBeDisabled();
    await user.click(screen.getByRole('button', { name: '重试核对' }));
    expect(await screen.findByRole('button', { name: /方法库 \/ 新目录/u })).toHaveAttribute('aria-pressed', 'true');
    rerender(<QueryClientProvider client={client}><SaveMethodCopyDialog {...props}
      detail={{ ...detail, draftVersion: 3 }} /></QueryClientProvider>);
    expect(screen.getByText('来源草稿已变化。请关闭后重新打开另存窗口。')).toBeInTheDocument();
    expect(save).toBeDisabled();
    expect(onSave).not.toHaveBeenCalled();
  });

  it('refuses a fresh prepared copy after its folder lookup observes a newer draft', async () => {
    const { onSave } = fixture(vi.fn(async () => current), { preparedSampleOnly: true });
    expect(await screen.findByText('来源草稿已变化或已不可另存，请先核对当前版本。')).toBeInTheDocument();
    const save = screen.getByRole('button', { name: '保存独立副本' });
    expect(save).toBeDisabled();
    fireEvent.submit(save.closest('form')!);
    expect(onSave).not.toHaveBeenCalled();
  });

  it.each([false, true])('shows only the dormant fields supported by the current copy scope (analyte: %s)', async includeManualDormantAnalyte => {
    const { onSave } = fixture(vi.fn(async () => detail), { manualDormantCopy: true, includeManualDormantAnalyte });
    await screen.findByRole('button', { name: /方法库 \/ 旧目录/u });
    const helper = screen.getByText(/保留已保存的手工浓度及停用制备数据/u);
    if (includeManualDormantAnalyte) expect(helper).toHaveTextContent('分析物名称和当前校准类型启用的系数');
    else {
      expect(helper).not.toHaveTextContent('分析物名称');
      expect(helper).toHaveTextContent('当前校准类型启用的因子，或斜率和截距');
    }
    expect(onSave).not.toHaveBeenCalled();
  });

  it('names existing wavelengths and ordinary Sample manual concentrations only for a supporting dormant Wave scope', async () => {
    const { onSave } = fixture(vi.fn(async () => detail), { manualDormantCopy: true, includeManualDormantAnalyte: true,
      includeManualDormantSampleOptics: true });
    await screen.findByRole('button', { name: /方法库 \/ 旧目录/u });
    expect(screen.getByText(/保留停用制备数据/u)).toHaveTextContent('普通样品手工浓度、已有波长数值');
    expect(onSave).not.toHaveBeenCalled();
  });

  it('can retry the frozen prepared request without looking up the source or destination', async () => {
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockRejectedValue(new Error('Source unavailable'));
    const { user, api, onSave } = fixture(getMethod, { preparedSampleOnly: true, retryOriginal: true, allowOmitCalibrationResponses: true, allowOmitScanBaselines: true });
    expect(screen.queryByRole('checkbox', { name: '复制标准响应' })).not.toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: '保留扫描基线设置' })).not.toBeInTheDocument();
    const retry = await screen.findByRole('button', { name: '重试原另存请求' });
    expect(screen.queryByRole('textbox', { name: '新方法名称' })).not.toBeInTheDocument();
    expect(retry).toBeEnabled();
    await user.click(retry);
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ name: '本地名称_Copy', description: '本地说明' });
    expect(getMethod).not.toHaveBeenCalled();
    expect(api.listFolders).not.toHaveBeenCalled();
  });

  it('keeps a terminal retry refusal visible when a reopened dialog returns to fresh entry', async () => {
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValue(detail);
    const { user, onSave, api, rerender, props, client } = fixture(getMethod, { preparedSampleOnly: true, retryOriginal: true, allowOmitCalibrationResponses: true, allowOmitScanBaselines: true });
    expect(screen.queryByRole('checkbox', { name: '复制标准响应' })).not.toBeInTheDocument();
    expect(screen.getByText(/若尚未保存，重试会按原请求保存/u)).toBeVisible();
    await user.click(screen.getByRole('button', { name: '重试原另存请求' }));
    expect(onSave).toHaveBeenCalledTimes(1);
    expect(getMethod).not.toHaveBeenCalled();
    expect(api.listFolders).not.toHaveBeenCalled();
    const refusal = '此目录下已有同名文件夹。请选择现有目录或更改新目录名称。';
    rerender(<QueryClientProvider client={client}><SaveMethodCopyDialog {...props}
      retryOriginal={false} error={refusal} /></QueryClientProvider>);
    expect(await screen.findByRole('alert')).toHaveTextContent(refusal);
    expect(await screen.findByRole('button', { name: /方法库 \/ 旧目录/u })).toBeVisible();
  });

  it('does not query a source when fixing the first-save destination', async () => {
    const getMethod = vi.fn(async () => current);
    const { user, onSave } = fixture(getMethod, { firstSaveDestination: { folderId: 'old' } });
    const save = await screen.findByRole('button', { name: '更新保存位置' });
    await screen.findByRole('button', { name: /方法库 \/ 旧目录/u });
    await user.click(save);
    expect(getMethod).not.toHaveBeenCalled();
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ folderId: 'old' }));
  });
});
