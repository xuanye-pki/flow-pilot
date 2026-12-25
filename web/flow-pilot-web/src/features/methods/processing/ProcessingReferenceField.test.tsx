import { Activity } from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ProcessingReferenceField } from './ProcessingReferenceField';
import type { RecordedSource, RecordedSourcePage, RecordedSpectrumPreviewPorts, ReferencePin } from './RecordedSpectrumPreview';

const source = (acquisitionId: string, label: string): RecordedSource => ({ acquisitionId, label, createdAtUtc: '2026-12-01T00:00:00Z' });
const pin = (referenceAcquisitionId: string): ReferencePin => ({
  referenceAcquisitionId,
  referenceArtifactId: 'artifact-' + referenceAcquisitionId,
  referenceFormatId: 'sp',
  referenceSha256: 'a'.repeat(64),
});
const existingPin = pin('already pinned');

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((complete) => { resolve = complete; });
  return { promise, resolve };
}

function setup() {
  const ports = {
    listSources: vi.fn<RecordedSpectrumPreviewPorts['listSources']>(),
    listReferencePage: vi.fn<NonNullable<RecordedSpectrumPreviewPorts['listReferencePage']>>(),
    readReferencePin: vi.fn<NonNullable<RecordedSpectrumPreviewPorts['readReferencePin']>>(),
    renderCurve: () => null,
  };
  const onPin = vi.fn();
  const field = (visible = true) => (
    <Activity mode={visible ? 'visible' : 'hidden'}>
      <ProcessingReferenceField params={existingPin} ports={ports} onPin={onPin} />
    </Activity>
  );
  const user = userEvent.setup();
  const dialog = () => within(screen.getByRole('dialog', { name: 'Select sealed reference spectrum' }));
  return { ...render(field()), user, ports, field, onPin, dialog };
}

describe('saved reference dialog and pagination', () => {
  it('shows the actual saved acquisition and format without reading anything or treating a partial pin as complete', () => {
    const { ports, onPin, rerender } = setup();
    expect(screen.getByText('Pinned acquisition: already pinned')).toBeVisible();
    expect(screen.getByText('Format ID: sp')).toBeVisible();
    expect(screen.getByText('Pinned artifact: artifact-already pinned')).toBeVisible();
    expect(screen.getByText('SHA-256: ' + existingPin.referenceSha256)).toBeVisible();
    expect(ports.listReferencePage).not.toHaveBeenCalled();
    expect(ports.readReferencePin).not.toHaveBeenCalled();
    expect(onPin).not.toHaveBeenCalled();

    rerender(<ProcessingReferenceField params={{ ...existingPin, referenceFormatId: '' }} ports={ports} onPin={onPin} />);
    expect(screen.getByText(/No sealed reference selected/)).toBeVisible();
    expect(screen.queryByText(/Pinned acquisition:|Format ID:/)).not.toBeInTheDocument();
  });

  it('lets an empty eligible page lead to an older sealed selection without replacing the pin early', async () => {
    const { user, ports, onPin, dialog } = setup();
    ports.listReferencePage.mockResolvedValueOnce({ sources: [], nextOffset: 50 })
      .mockResolvedValueOnce({ sources: [source('old', 'Older sealed scan')], nextOffset: null });
    ports.readReferencePin.mockResolvedValueOnce(pin('old'));

    await user.click(screen.getByRole('button', { name: 'Browse' }));
    expect(await dialog().findByText('No complete saved scans on the pages checked so far.')).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();

    await user.click(dialog().getByRole('button', { name: 'Load older references' }));
    expect(await dialog().findByText('No more saved acquisitions.')).toBeVisible();
    expect(dialog().queryByRole('button', { name: 'Load older references' })).not.toBeInTheDocument();

    const row = await dialog().findByText('Older sealed scan');
    await user.click(row);
    expect(await dialog().findByText('Artifact ID: artifact-old')).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();

    await user.click(dialog().getByRole('button', { name: 'Use reference' }));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('old'));
    expect(ports.listReferencePage.mock.calls.map(([offset]) => [offset])).toEqual([[0], [50]]);
    expect(ports.listSources).not.toHaveBeenCalled();
  });

  it('deduplicates across pages and filters rows while displaying Acquisition ID', async () => {
    const { user, ports, onPin, dialog } = setup();
    ports.listReferencePage
      .mockResolvedValueOnce({ sources: [source('a', 'Original label')], nextOffset: 50 })
      .mockResolvedValueOnce({ sources: [source('a', 'Duplicate label'), source('b', 'Older other')], nextOffset: null });
    ports.readReferencePin.mockResolvedValueOnce(pin('b'));

    await user.click(screen.getByRole('button', { name: 'Browse' }));
    expect(await dialog().findByText('Original label')).toBeVisible();
    const load = dialog().getByRole('button', { name: 'Load older references' });
    fireEvent.click(load);
    expect(await dialog().findByText('Older other')).toBeVisible();
    expect(dialog().queryByText('Duplicate label')).not.toBeInTheDocument();

    await user.type(dialog().getByRole('textbox', { name: 'Filter saved references' }), 'Older');
    await waitFor(() => expect(dialog().queryByText('Original label')).not.toBeInTheDocument());
    await user.click(dialog().getByText('Older other'));
    expect(await dialog().findByText('Artifact ID: artifact-b')).toBeVisible();
    await user.click(dialog().getByRole('button', { name: 'Use reference' }));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('b'));
  });

  it('aborts in-flight list and inspection requests on close or Activity hide', async () => {
    const { user, ports, onPin, dialog, rerender, field } = setup();
    const closed = deferred<RecordedSourcePage>();
    const inspection = deferred<ReferencePin>();
    ports.listReferencePage.mockReturnValueOnce(closed.promise)
      .mockResolvedValueOnce({ sources: [source('a', 'Active choice'), source('b', 'Next choice')], nextOffset: null });
    ports.readReferencePin.mockReturnValueOnce(inspection.promise).mockResolvedValueOnce(pin('b'));

    await user.click(screen.getByRole('button', { name: 'Browse' }));
    await user.click(dialog().getByRole('button', { name: 'Close reference dialog' }));
    expect(ports.listReferencePage.mock.calls[0]?.[1]?.aborted).toBe(true);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    await user.click(screen.getByRole('button', { name: 'Browse' }));
    expect(await dialog().findByText('Active choice')).toBeVisible();
    await act(async () => { closed.resolve({ sources: [source('stale', 'Stale closed page')], nextOffset: 50 }); });
    expect(dialog().queryByText('Stale closed page')).not.toBeInTheDocument();

    await user.click(dialog().getByText('Active choice'));
    expect(dialog().getByRole('button', { name: 'Use reference' })).toBeDisabled();
    rerender(field(false));
    expect(ports.readReferencePin.mock.calls[0]?.[1]?.aborted).toBe(true);
    rerender(field(true));

    await user.click(await dialog().findByText('Next choice'));
    await act(async () => { inspection.resolve(pin('a')); });
    expect(await dialog().findByText('Artifact ID: artifact-b')).toBeVisible();
    await user.click(dialog().getByRole('button', { name: 'Use reference' }));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('b'));
  });

  it('can retry reading an artifact after a failure', async () => {
    const { user, ports, onPin, dialog } = setup();
    ports.listReferencePage.mockResolvedValueOnce({ sources: [source('a', 'Selected scan')], nextOffset: null });
    ports.readReferencePin.mockRejectedValueOnce(new Error('temporary read failure')).mockResolvedValueOnce(pin('a'));

    await user.click(screen.getByRole('button', { name: 'Browse' }));
    await user.click(await dialog().findByText('Selected scan'));
    expect(await dialog().findByText('The selected reference artifact could not be read.')).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();

    await user.click(dialog().getByRole('button', { name: 'Retry' }));
    expect(await dialog().findByText('Artifact ID: artifact-a')).toBeVisible();
    await user.click(dialog().getByRole('button', { name: 'Use reference' }));
    expect(ports.readReferencePin.mock.calls.map(([id]) => id)).toEqual(['a', 'a']);
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('a'));
  });
});
