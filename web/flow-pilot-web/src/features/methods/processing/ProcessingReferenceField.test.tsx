import { Activity } from 'react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ProcessingReferenceField } from './ProcessingReferenceField';
import type { RecordedSource, RecordedSourcePage, RecordedSpectrumPreviewPorts, ReferencePin } from './RecordedSpectrumPreview';

const source = (acquisitionId: string, label: string): RecordedSource => ({ acquisitionId, label, createdAtUtc: '2026-12-01T00:00:00Z' });
const pin = (referenceAcquisitionId: string): ReferencePin => ({
  referenceAcquisitionId, referenceArtifactId: 'artifact-' + referenceAcquisitionId,
  referenceFormatId: 'sp', referenceSha256: 'a'.repeat(64),
});
const existingPin = pin('already pinned');
const button = (name: string) => screen.getByRole('button', { name });

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(complete => { resolve = complete; });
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
  const field = (visible = true) => <Activity mode={visible ? 'visible' : 'hidden'}>
    <ProcessingReferenceField params={existingPin} ports={ports} onPin={onPin} />
  </Activity>;
  const user = userEvent.setup();
  async function choose(label: RegExp) {
    await user.click(screen.getByRole('combobox', { name: 'Saved reference spectrum' }));
    await user.click(await screen.findByRole('option', { name: label }));
  }
  return { ...render(field()), user, ports, field, onPin, choose };
}

describe('saved reference pagination', () => {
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

  it('lets an empty eligible page lead to an older sealed selection, without replacing the pin early', async () => {
    const { user, ports, onPin, choose } = setup();
    ports.listReferencePage.mockResolvedValueOnce({ sources: [], nextOffset: 50 })
      .mockResolvedValueOnce({ sources: [source('old', 'Older sealed scan')], nextOffset: null });
    ports.readReferencePin.mockResolvedValueOnce(pin('old'));
    await user.click(button('Browse saved references'));
    expect(await screen.findByText('No complete saved scans on the pages checked so far.')).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();
    await user.click(button('Load older references'));
    expect(await screen.findByText('No more saved acquisitions.')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Load older references' })).not.toBeInTheDocument();
    await choose(/Older sealed scan/);
    expect(screen.getByText(/Pinned artifact: artifact-already pinned/)).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();
    await user.click(button('Pin selected reference'));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('old'));
    expect(ports.listReferencePage.mock.calls.map(([offset]) => [offset])).toEqual([[0], [50]]);
    expect(ports.listSources).not.toHaveBeenCalled();
  });

  it('deduplicates across pages, suppresses duplicate in-flight requests and retains the inspected choice', async () => {
    const { user, ports, onPin, choose } = setup();
    const older = deferred<RecordedSourcePage>();
    ports.listReferencePage.mockResolvedValueOnce({ sources: [source('a', 'Original label')], nextOffset: 50 })
      .mockReturnValueOnce(older.promise);
    ports.readReferencePin.mockResolvedValueOnce(pin('a'));
    await user.click(button('Browse saved references'));
    await choose(/Original label/);
    const load = button('Load older references');
    act(() => { fireEvent.click(load); fireEvent.click(load); });
    expect(ports.listReferencePage.mock.calls.map(([offset]) => [offset])).toEqual([[0], [50]]);
    await act(async () => { older.resolve({ sources: [source('a', 'Duplicate label'), source('b', 'Older other')], nextOffset: null }); });
    const select = screen.getByRole('combobox', { name: 'Saved reference spectrum' });
    expect(select).toHaveTextContent('Original label');
    await user.click(select);
    expect(screen.getAllByRole('option', { name: /Original label/ })).toHaveLength(1);
    expect(screen.queryByRole('option', { name: /Duplicate label/ })).not.toBeInTheDocument();
    expect(screen.getByRole('option', { name: /Older other/ })).toBeVisible();
    await user.keyboard('{Escape}');
    await user.click(button('Pin selected reference'));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('a'));
    expect(ports.readReferencePin.mock.calls.map(([id]) => id)).toEqual(['a']);
  });

  it('distinguishes saved scans with the same displayed name and time across pages before pinning', async () => {
    const { user, ports, onPin } = setup();
    const first = '12345678-aaaa-4000-8000-000000000001';
    const second = '12345678-aaaa-4000-8000-000000000002';
    const unique = '12345678-aaaa-4000-8000-000000000003';
    ports.listReferencePage.mockResolvedValueOnce({ sources: [source(first, 'QC scan')], nextOffset: 50 })
      .mockResolvedValueOnce({ sources: [
        { ...source(second, 'QC scan'), createdAtUtc: '2026-12-01T00:00:00.456Z' },
        { ...source(unique, 'QC scan'), createdAtUtc: '2026-12-01T00:00:01Z' },
      ], nextOffset: null });
    ports.readReferencePin.mockResolvedValueOnce(pin(second));
    await user.click(button('Browse saved references'));
    const select = await screen.findByRole('combobox', { name: 'Saved reference spectrum' });
    await user.click(select);
    expect(screen.getByRole('option', { name: /QC scan/ })).not.toHaveTextContent(first);
    await user.keyboard('{Escape}');
    await user.click(button('Load older references'));
    expect(button('Pin selected reference')).toBeDisabled();
    await user.click(select);
    const time = new Date('2026-12-01T00:00:00Z').toLocaleString();
    const firstOption = screen.getByRole('option', { name: `QC scan · ${time} Acquisition ID: ${first}` });
    const secondOption = screen.getByRole('option', { name: `QC scan · ${time} Acquisition ID: ${second}` });
    const uniqueTime = new Date('2026-12-01T00:00:01Z').toLocaleString();
    expect(firstOption).toBeVisible();
    expect(screen.getByRole('option', { name: `QC scan · ${uniqueTime}` })).not.toHaveTextContent(unique);
    await user.click(secondOption);
    expect(ports.readReferencePin.mock.calls.map(([id]) => id)).toEqual([second]);
    expect(screen.getByText('Pinned acquisition: already pinned')).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();
    await user.click(button('Pin selected reference'));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin(second));
  });

  it('ignores stale pages and inspections from a closed or disconnected browser', async () => {
    const { user, ports, onPin, choose, rerender, field } = setup();
    const closed = deferred<RecordedSourcePage>();
    const inspection = deferred<ReferencePin>();
    ports.listReferencePage.mockReturnValueOnce(closed.promise)
      .mockResolvedValueOnce({ sources: [source('a', 'Active choice'), source('b', 'Next choice')], nextOffset: null });
    ports.readReferencePin.mockReturnValueOnce(inspection.promise).mockResolvedValueOnce(pin('b'));
    await user.click(button('Browse saved references'));
    await user.click(button('Close reference browser'));
    expect(ports.listReferencePage.mock.calls[0]?.[1]?.aborted).toBe(true);
    await user.click(button('Browse saved references'));
    expect(await screen.findByRole('combobox', { name: 'Saved reference spectrum' })).toBeVisible();
    await act(async () => { closed.resolve({ sources: [source('stale', 'Stale closed page')], nextOffset: 50 }); });
    expect(screen.queryByRole('button', { name: 'Load older references' })).not.toBeInTheDocument();
    await choose(/Active choice/);
    expect(button('Pin selected reference')).toBeDisabled();
    rerender(field(false));
    expect(ports.readReferencePin.mock.calls[0]?.[1]?.aborted).toBe(true);
    rerender(field(true));
    await choose(/Next choice/);
    await act(async () => { inspection.resolve(pin('a')); });
    await user.click(button('Pin selected reference'));
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('b'));
    expect(ports.listReferencePage.mock.calls.map(([offset]) => [offset])).toEqual([[0], [0]]);
  });

  it('can retry the same selected reference after an artifact request fails', async () => {
    const { user, ports, onPin, choose } = setup();
    ports.listReferencePage.mockResolvedValueOnce({ sources: [source('a', 'Selected scan')], nextOffset: null });
    ports.readReferencePin.mockRejectedValueOnce(new Error('temporary read failure')).mockResolvedValueOnce(pin('a'));
    await user.click(button('Browse saved references'));
    await choose(/Selected scan/);
    expect(await screen.findByText('The selected reference artifact could not be read.')).toBeVisible();
    expect(onPin).not.toHaveBeenCalled();
    await user.click(button('Retry selected reference'));
    await user.click(button('Pin selected reference'));
    expect(ports.readReferencePin.mock.calls.map(([id]) => id)).toEqual(['a', 'a']);
    expect(onPin).toHaveBeenCalledExactlyOnceWith(pin('a'));
  });
});
