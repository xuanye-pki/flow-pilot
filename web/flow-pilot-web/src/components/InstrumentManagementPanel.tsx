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
  const currentInstrument = instruments.find((instrument) => instrument.instrumentId === activeId);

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
        <h2 id="instrument-management-title">已登记仪器</h2>
        <button className="btn btn-secondary" type="button" disabled={saving} onClick={() => { setEditing(null); setShowForm(true); }}>
          登记仪器
        </button>
      </div>
      {error && <p role="alert">{error}</p>}
      <div className="instrument-layout">
        <div className="instrument-directory">
          {selection && (
            <form className="scan-form" onSubmit={(event) => {
              event.preventDefault();
              if (connectable.some((instrument) => instrument.instrumentId === selectionId)) {
                void changeSelection(selectionId);
              }
            }}>
              <label className="field">
                <span>选择连接仪器</span>
                <select value={connectable.some((instrument) => instrument.instrumentId === selectionId) ? selectionId : ''}
                  onChange={(event) => setChosenId(event.target.value)} disabled={saving}>
                  <option value="">请选择仪器</option>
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
                  {activeId && selectionId !== activeId ? '切换仪器' : '连接仪器'}
                </button>
                {activeId && (
                  <button className="btn btn-secondary" type="button" disabled={saving}
                    onClick={() => void changeSelection(null)}>断开仪器</button>
                )}
              </div>
            </form>
          )}
          <ul>
            {instruments.map((instrument) => (
              <li key={instrument.instrumentId}>
                {instrument.displayName ?? instrument.serialNumber} ({instrument.model} · {instrument.serialNumber})
                {!instrument.hasConnectionDetails && ' · 待补充连接信息'}
                {!instrument.isEnabled && ' · 已停用'}
                {' '}
                <button className="btn btn-secondary" type="button" disabled={saving}
                  onClick={() => { setEditing(instrument); setShowForm(true); }}>
                  {instrument.hasConnectionDetails ? '编辑登记' : '补充登记'}
                </button>
              </li>
            ))}
          </ul>
        </div>
        <div className="instrument-editor">
          {!showForm && <>
            <h3>当前仪器</h3>
            {currentInstrument ? <dl className="kv-grid">
              <dt>名称</dt><dd>{currentInstrument.displayName ?? '—'}</dd>
              <dt>型号</dt><dd>{currentInstrument.model}</dd>
              <dt>序列号</dt><dd>{currentInstrument.serialNumber}</dd>
              <dt>连接地址</dt><dd>{currentInstrument.host && currentInstrument.port ? `${currentInstrument.host}:${currentInstrument.port}` : '—'}</dd>
            </dl> : <p className="empty-hint">尚未连接仪器。</p>}
          </>}
          {showForm && (
            <form className="scan-form" key={editing?.instrumentId ?? 'new'} onSubmit={(event) => void save(event)}>
              <fieldset disabled={saving}>
                <legend>{editing ? '编辑仪器' : '新仪器'}</legend>
                <div className="scan-grid">
                  <label className="field">显示名称 <input name="displayName" required maxLength={128} defaultValue={editing?.displayName ?? ''} /></label>
                  <label className="field">仪器型号 <input name="model" required maxLength={128} readOnly={Boolean(editing)} defaultValue={editing?.model ?? ''} /></label>
                  <label className="field">序列号 <input name="serialNumber" required maxLength={128} readOnly={Boolean(editing)} defaultValue={editing?.serialNumber ?? ''} /></label>
                  <label className="field">主机地址 <input name="host" required maxLength={253} readOnly={editingCurrent && Boolean(editing?.host)} defaultValue={editing?.host ?? ''} /></label>
                  <label className="field">端口 <input name="port" type="number" min={1} max={65535} required readOnly={editingCurrent && Boolean(editing?.port)} defaultValue={editing?.port ?? ''} /></label>
                </div>
                {editing && <label><input type="checkbox" name="isEnabled" disabled={editingCurrent} defaultChecked={editing.isEnabled} /> 已启用</label>}
                {editingCurrent && <p>先断开当前仪器，再修改连接地址或停用。</p>}
                <div className="scan-actions">
                  <button className="btn btn-primary" type="submit">保存仪器</button>
                  <button className="btn btn-secondary" type="button" onClick={() => setShowForm(false)}>取消</button>
                </div>
              </fieldset>
            </form>
          )}
        </div>
      </div>
    </section>
  );
}
