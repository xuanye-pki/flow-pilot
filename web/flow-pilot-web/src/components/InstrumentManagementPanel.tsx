import { useEffect, useState, type FormEvent } from 'react';
import type { FlowPilotApiClient, RegisteredInstrument } from '../services/apiClient';
import type { WorkstationInstrumentSelection } from '../types/api';

interface InstrumentManagementPanelProps {
  api: NonNullable<FlowPilotApiClient['instruments']>;
  selection: WorkstationInstrumentSelection | null;
  instruments: RegisteredInstrument[];
  onInstrumentsChanged: (instruments: RegisteredInstrument[]) => void;
  onSelectionChanged: () => Promise<void>;
}

export function InstrumentManagementPanel({
  api, selection, instruments, onInstrumentsChanged, onSelectionChanged,
}: InstrumentManagementPanelProps) {
  const [editing, setEditing] = useState<RegisteredInstrument | null>(null);
  const [showForm, setShowForm] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [chosenId, setChosenId] = useState<string | null>(null);
  const activeId = selection?.activeInstrumentId;
  const selectionId = chosenId ?? activeId ?? selection?.lastInstrumentId ?? '';
  const connectable = instruments.filter((instrument) => instrument.canConnect);
  const editingCurrent = editing?.instrumentId === activeId;

  useEffect(() => {
    let disposed = false;
    void api.list().then((items) => {
      if (!disposed) onInstrumentsChanged(items);
    }).catch((err: unknown) => {
      if (!disposed) setError(err instanceof Error ? err.message : 'Could not load instruments.');
    });
    return () => { disposed = true; };
  }, [api, onInstrumentsChanged]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const details = {
      displayName: String(data.get('displayName') ?? ''),
      host: String(data.get('host') ?? ''),
      port: Number(data.get('port')),
    };
    setSaving(true);
    setError(null);
    try {
      if (editing) {
        await api.update(editing.instrumentId, {
          displayName: details.displayName,
          ...(editingCurrent && editing.host ? {} : { host: details.host }),
          ...(editingCurrent && editing.port ? {} : { port: details.port }),
          ...(editingCurrent ? {} : { isEnabled: data.get('isEnabled') === 'on' }),
        });
      } else {
        await api.register({
          ...details,
          model: String(data.get('model') ?? ''),
          serialNumber: String(data.get('serialNumber') ?? ''),
        });
      }
      onInstrumentsChanged(await api.list());
      setShowForm(false);
      await onSelectionChanged();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not save the instrument.');
    } finally {
      setSaving(false);
    }
  }

  async function changeSelection(instrumentId: string | null) {
    setSaving(true);
    setError(null);
    try {
      await api.select(instrumentId);
      setChosenId(null);
    } catch (err) {
      const target = instruments.find((instrument) => instrument.instrumentId === instrumentId);
      const message = err instanceof Error ? err.message : 'Could not change the current instrument.';
      setError(target ? `${target.displayName ?? target.serialNumber}: ${message}` : message);
    } finally {
      await onSelectionChanged();
      setSaving(false);
    }
  }

  return (
    <section className="panel" aria-labelledby="instrument-management-title">
      <div className="panel-header">
        <h2 id="instrument-management-title">Instruments</h2>
        <button className="btn btn-secondary" type="button" disabled={saving} onClick={() => { setEditing(null); setShowForm(true); }}>
          Register instrument
        </button>
      </div>
      {error && <p role="alert">{error}</p>}
      {selection && (
        <form className="scan-form" onSubmit={(event) => {
          event.preventDefault();
          if (connectable.some((instrument) => instrument.instrumentId === selectionId)) {
            void changeSelection(selectionId);
          }
        }}>
          <label className="field">
            <span>Instrument to connect</span>
            <select value={connectable.some((instrument) => instrument.instrumentId === selectionId) ? selectionId : ''}
              onChange={(event) => setChosenId(event.target.value)} disabled={saving}>
              <option value="">Choose an instrument</option>
              {connectable.map((instrument) => (
                <option key={instrument.instrumentId} value={instrument.instrumentId}>
                  {instrument.displayName} ({instrument.serialNumber})
                </option>
              ))}
            </select>
          </label>
          <div className="scan-actions">
            <button className="btn btn-primary" type="submit" disabled={saving || selectionId === activeId ||
              !connectable.some((instrument) => instrument.instrumentId === selectionId)}>
              {activeId && selectionId !== activeId ? 'Switch instrument' : 'Connect instrument'}
            </button>
            {activeId && (
              <button className="btn btn-secondary" type="button" disabled={saving}
                onClick={() => void changeSelection(null)}>Disconnect instrument</button>
            )}
          </div>
        </form>
      )}
      <ul>
        {instruments.map((instrument) => (
          <li key={instrument.instrumentId}>
            {instrument.displayName ?? instrument.serialNumber} ({instrument.model} · {instrument.serialNumber})
            {!instrument.hasConnectionDetails && ' — Connection details required'}
            {!instrument.isEnabled && ' — Disabled'}
            {' '}
            <button className="btn btn-secondary" type="button" disabled={saving}
              onClick={() => { setEditing(instrument); setShowForm(true); }}>
              {instrument.hasConnectionDetails ? 'Edit registration' : 'Complete registration'}
            </button>
          </li>
        ))}
      </ul>
      {showForm && (
        <form className="scan-form" key={editing?.instrumentId ?? 'new'} onSubmit={(event) => void save(event)}>
          <fieldset disabled={saving}>
            <legend>{editing ? 'Edit instrument' : 'New instrument'}</legend>
            <div className="scan-grid">
              <label className="field">Display name <input name="displayName" required maxLength={128} defaultValue={editing?.displayName ?? ''} /></label>
              <label className="field">Model <input name="model" required maxLength={128} readOnly={Boolean(editing)} defaultValue={editing?.model ?? ''} /></label>
              <label className="field">Serial number <input name="serialNumber" required maxLength={128} readOnly={Boolean(editing)} defaultValue={editing?.serialNumber ?? ''} /></label>
              <label className="field">Host <input name="host" required maxLength={253} readOnly={editingCurrent && Boolean(editing?.host)} defaultValue={editing?.host ?? ''} /></label>
              <label className="field">Port <input name="port" type="number" min={1} max={65535} required readOnly={editingCurrent && Boolean(editing?.port)} defaultValue={editing?.port ?? ''} /></label>
            </div>
            {editing && <label><input type="checkbox" name="isEnabled" disabled={editingCurrent} defaultChecked={editing.isEnabled} /> Enabled</label>}
            {editingCurrent && <p>Disconnect the current instrument to change its endpoint or disable it.</p>}
            <div className="scan-actions">
              <button className="btn btn-primary" type="submit">Save instrument</button>
              <button className="btn btn-secondary" type="button" onClick={() => setShowForm(false)}>Cancel</button>
            </div>
          </fieldset>
        </form>
      )}
    </section>
  );
}
