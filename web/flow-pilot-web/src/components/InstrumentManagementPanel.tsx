import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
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
        <Button variant="outlined" disabled={saving} onClick={() => { setEditing(null); setShowForm(true); }}>
          登记仪器
        </Button>
      </div>
      {error && <Alert severity="error">{error}</Alert>}
      <div className="instrument-layout">
        <div className="instrument-directory">
          {selection && (
            <form className="scan-form" onSubmit={(event) => {
              event.preventDefault();
              if (connectable.some((instrument) => instrument.instrumentId === selectionId)) {
                void changeSelection(selectionId);
              }
            }}>
              <TextField
                  label="选择连接仪器" fullWidth select slotProps={{ select: { native: true } }}
                  value={connectable.some((instrument) => instrument.instrumentId === selectionId) ? selectionId : ''}
                  onChange={(event) => setChosenId(event.target.value)} disabled={saving}>
                  <option value="">请选择仪器</option>
                  {connectable.map((instrument) => (
                    <option key={instrument.instrumentId} value={instrument.instrumentId}>
                      {instrument.displayName} ({instrument.serialNumber})
                    </option>
                  ))}
              </TextField>
              <div className="scan-actions">
                <Button variant="contained" type="submit" disabled={saving || selectionId === activeId ||
                  !connectable.some((instrument) => instrument.instrumentId === selectionId)}>
                  {activeId && selectionId !== activeId ? '切换仪器' : '连接仪器'}
                </Button>
                {activeId && (
                  <Button variant="outlined" disabled={saving}
                    onClick={() => void changeSelection(null)}>断开仪器</Button>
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
                <Button variant="outlined" disabled={saving}
                  onClick={() => { setEditing(instrument); setShowForm(true); }}>
                  {instrument.hasConnectionDetails ? '编辑登记' : '补充登记'}
                </Button>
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
                <Stack spacing={1.5}>
                  <TextField label="显示名称" name="displayName" required disabled={saving}
                    slotProps={{ htmlInput: { maxLength: 128 } }} defaultValue={editing?.displayName ?? ''} />
                  <TextField label="仪器型号" name="model" required disabled={saving}
                    slotProps={{ htmlInput: { maxLength: 128 }, input: { readOnly: Boolean(editing) } }}
                    defaultValue={editing?.model ?? ''} />
                  <TextField label="序列号" name="serialNumber" required disabled={saving}
                    slotProps={{ htmlInput: { maxLength: 128 }, input: { readOnly: Boolean(editing) } }}
                    defaultValue={editing?.serialNumber ?? ''} />
                  <TextField label="主机地址" name="host" required disabled={saving}
                    slotProps={{ htmlInput: { maxLength: 253 }, input: { readOnly: editingCurrent && Boolean(editing?.host) } }}
                    defaultValue={editing?.host ?? ''} />
                  <TextField label="端口" name="port" type="number" required disabled={saving}
                    slotProps={{ htmlInput: { min: 1, max: 65535 }, input: { readOnly: editingCurrent && Boolean(editing?.port) } }}
                    defaultValue={editing?.port ?? ''} />
                </Stack>
                {editing && <FormControlLabel label="已启用"
                  control={<Checkbox name="isEnabled" disabled={saving || editingCurrent} defaultChecked={editing.isEnabled} />} />}
                {editingCurrent && <p>先断开当前仪器，再修改连接地址或停用。</p>}
                <div className="scan-actions">
                  <Button variant="contained" type="submit" disabled={saving}>保存仪器</Button>
                  <Button variant="outlined" disabled={saving} onClick={() => setShowForm(false)}>取消</Button>
                </div>
              </fieldset>
            </form>
          )}
        </div>
      </div>
    </section>
  );
}
