import { focusManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../infrastructure/http/apiError';
import { MethodArchiveDialog, type ArchiveSessionState } from './MethodArchiveDialog';
import type { MethodArchivePreview, WavelengthScanMethodSummary } from '../api/methodApi';

const method: WavelengthScanMethodSummary = {
  methodId: 'method', methodCode: 'M-001', name: 'Visible scan', draftVersion: 3, latestPublishedRevisionId: 'r2',
  latestPublishedRevisionNumber: 2, latestPublishedAtUtc: '2026-12-19T00:00:00Z', hasUnpublishedChanges: true,
  folderId: 'folder', updatedAtUtc: '2026-12-19T00:00:00Z', methodType: 'Scan', acquisitionType: 'MpWavelengthScan', description: null,
};
const first: MethodArchivePreview = {
  methodId: method.methodId, name: method.name, version: { draftVersion: 3, libraryVersion: 1, folderId: 'folder', latestPublishedRevisionId: 'r2' },
  references: { publishedWorkflowRevisionIds: ['workflow-v1'], drafts: [{ definitionId: 'demo', version: 2 }] },
};

function setup(state: ArchiveSessionState = 'clean') {
  const getPreview = vi.fn(async () => first);
  const archive = vi.fn(async () => ({ methodId: method.methodId, archivedBy: 'tester', archivedAtUtc: '2026-12-19T00:00:00Z' }));
  const checkSession = vi.fn(async (): Promise<ArchiveSessionState> => state);
  const onClose = vi.fn();
  const onOpenMethod = vi.fn();
  const onArchived = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}>
    <MethodArchiveDialog method={method} getPreview={getPreview} archive={archive} checkSession={checkSession}
      onOpenMethod={onOpenMethod} onClose={onClose} onArchived={onArchived} />
  </QueryClientProvider>);
  return { getPreview, archive, checkSession, onClose, onOpenMethod, onArchived };
}

const dialog = () => within(screen.getByRole('dialog', { name: 'Archive method' }));

describe('method archive confirmation', () => {
  it.each(['dirty', 'saving', 'resolve-edit'] as const)('never reads or submits a preview while the open editor is %s', async (state) => {
    const user = userEvent.setup();
    const { getPreview, archive, onOpenMethod } = setup(state);
    await dialog().findByRole('alert');
    expect(dialog().getByRole('button', { name: 'Archive method' })).toBeDisabled();
    expect(getPreview).not.toHaveBeenCalled();
    expect(archive).not.toHaveBeenCalled();
    await user.click(dialog().getByRole('button', { name: 'Return to method' }));
    expect(onOpenMethod).toHaveBeenCalledOnce();
  });

  it('checks for a newly dirty editor before submitting a previously reviewed archive', async () => {
    const user = userEvent.setup();
    const { checkSession, archive } = setup();
    await dialog().findByText(/1 published revisions/);
    checkSession.mockResolvedValueOnce('dirty');
    await user.click(dialog().getByRole('button', { name: 'Archive method' }));
    expect(await dialog().findByText(/unsaved changes/)).toBeVisible();
    expect(archive).not.toHaveBeenCalled();
  });

  it('cancels without a write after showing exact reference counts', async () => {
    const user = userEvent.setup();
    const { archive, onClose, onArchived } = setup();
    await dialog().findByText(/1 published revisions, 1 saved drafts/);
    await user.click(dialog().getByRole('button', { name: 'Cancel' }));
    expect(onClose).toHaveBeenCalledOnce();
    expect(archive).not.toHaveBeenCalled();
    expect(onArchived).not.toHaveBeenCalled();
  });

  it('keeps the reviewed reference set on focus and requires a second explicit click on conflict', async () => {
    const user = userEvent.setup();
    const { getPreview, archive, onArchived } = setup();
    const second = { ...first, references: { publishedWorkflowRevisionIds: ['workflow-v2'], drafts: [{ definitionId: 'demo', version: 3 }] } };
    getPreview.mockResolvedValueOnce(first).mockResolvedValue(second);
    archive.mockRejectedValueOnce(new ApiError(409, 'MethodArchiveReferencesChanged', '工作流引用已变更，请重新核对归档预览。'));

    await dialog().findByText(/1 published revisions, 1 saved drafts/);
    await act(async () => {
      focusManager.setFocused(false);
      focusManager.setFocused(true);
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(getPreview).toHaveBeenCalledTimes(1);
    await user.click(dialog().getByRole('button', { name: 'Archive method' }));
    expect(archive).toHaveBeenCalledExactlyOnceWith(method.methodId, {
      expectedMethodId: first.methodId, expectedVersion: first.version, expectedReferences: first.references,
    });
    expect(await dialog().findByText(/工作流引用已变更/)).toBeVisible();
    await waitFor(() => expect(dialog().getByRole('button', { name: 'Archive method' })).toBeEnabled());
    expect(getPreview).toHaveBeenCalledTimes(2);
    expect(onArchived).not.toHaveBeenCalled();
    await user.click(dialog().getByRole('button', { name: 'Archive method' }));
    expect(archive).toHaveBeenLastCalledWith(method.methodId, {
      expectedMethodId: second.methodId, expectedVersion: second.version, expectedReferences: second.references,
    });
    expect(onArchived).toHaveBeenCalledOnce();
  });
});
