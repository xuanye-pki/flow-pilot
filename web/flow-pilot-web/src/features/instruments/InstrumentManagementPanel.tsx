import AddIcon from '@mui/icons-material/Add';
import MemoryIcon from '@mui/icons-material/Memory';
import MoreVertIcon from '@mui/icons-material/MoreVert';
import PrecisionManufacturingOutlinedIcon from '@mui/icons-material/PrecisionManufacturingOutlined';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import IconButton from '@mui/material/IconButton';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { ApiError } from '../../infrastructure/http/apiError';
import { InstrumentRegistrationDialog } from './InstrumentRegistrationDialog';
import type { InstrumentApiClient, RegisteredInstrument, WorkstationInstrumentSelection } from './instrumentApi';

interface InstrumentManagementPanelProps {
  api: InstrumentApiClient;
  selection: WorkstationInstrumentSelection;
  instruments: RegisteredInstrument[];
  instrumentLinkState?: string;
  statusInstrumentId?: string;
  canAcceptNewWork?: boolean;
  onInstrumentsChanged: (instruments: RegisteredInstrument[]) => void;
  onSelectionChanged: () => Promise<void>;
}

export function InstrumentManagementPanel({
  api,
  selection,
  instruments,
  instrumentLinkState,
  statusInstrumentId,
  canAcceptNewWork,
  onInstrumentsChanged,
  onSelectionChanged,
}: InstrumentManagementPanelProps) {
  const [editing, setEditing] = useState<RegisteredInstrument | null>(null);
  const [showForm, setShowForm] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [menu, setMenu] = useState<{ anchor: HTMLElement; instrument: RegisteredInstrument } | null>(null);
  const [archiveTarget, setArchiveTarget] = useState<RegisteredInstrument | null>(null);
  const [loaded, setLoaded] = useState(false);
  const [reconcileTick, setReconcileTick] = useState(0);
  const unknownSelectionTargetRef = useRef<string | null | undefined>(undefined);
  const activeId = selection.activeInstrumentId;
  const defaultId = selection.defaultInstrumentId;
  const editingCurrent = editing !== null && editing.instrumentId === activeId;

  useEffect(() => {
    const pendingTarget = unknownSelectionTargetRef.current;
    if (pendingTarget === undefined) {
      return;
    }

    const connected =
      pendingTarget !== null &&
      activeId === pendingTarget &&
      statusInstrumentId === pendingTarget &&
      instrumentLinkState === 'CONNECTED';
    const disconnected =
      pendingTarget === null &&
      activeId === null &&
      (instrumentLinkState === 'NOT_SELECTED' || statusInstrumentId === '');

    if (connected || disconnected) {
      unknownSelectionTargetRef.current = undefined;
      setError(null);
    }
  }, [activeId, instrumentLinkState, statusInstrumentId, reconcileTick]);

  useEffect(() => {
    let disposed = false;
    void api.list().then((items) => {
      if (!disposed) {
        onInstrumentsChanged(items);
        setLoaded(true);
      }
    }).catch((err: unknown) => {
      if (!disposed) setError(err instanceof Error ? err.message : '无法加载仪器。');
    });
    return () => { disposed = true; };
  }, [api, onInstrumentsChanged]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const host = String(data.get('host') ?? '');
    const port = Number(data.get('port'));
    const details = {
      displayName: String(data.get('displayName') ?? ''),
      tier: String(data.get('tier') ?? '') || undefined,
      location: String(data.get('location') ?? ''),
      notes: String(data.get('notes') ?? ''),
      verificationId: String(data.get('verificationId') ?? '') || undefined,
    };
    const deviceSource = String(data.get('deviceSource') ?? '') || undefined;
    setSaving(true);
    setError(null);
    try {
      if (editing) {
        await api.update(editing.instrumentId, {
          ...details,
          host: editingCurrent && editing.host ? undefined : host,
          port: editingCurrent && editing.port ? undefined : port,
          ...(editingCurrent ? {} : { deviceSource }),
        });
      } else {
        await api.register({
          ...details,
          host,
          port,
          model: String(data.get('model') ?? ''),
          deviceSource,
        });
      }
      setShowForm(false);
      onInstrumentsChanged(await api.list());
      await onSelectionChanged();
    } catch (err) {
      setError(err instanceof Error ? err.message : '无法保存仪器。');
    } finally {
      setSaving(false);
    }
  }

  async function changeSelection(instrumentId: string | null) {
    setSaving(true);
    setError(null);
    unknownSelectionTargetRef.current = undefined;
    try {
      await api.select(instrumentId);
    } catch (err) {
      if (!(err instanceof ApiError && err.status >= 400 && err.status < 500)) {
        unknownSelectionTargetRef.current = instrumentId;
      }
      const target = instruments.find((instrument) => instrument.instrumentId === instrumentId);
      const message = err instanceof Error ? err.message : '无法更改当前仪器。';
      setError(target ? `${target.displayName ?? target.serialNumber ?? target.model ?? target.instrumentId}: ${message}` : message);
    } finally {
      try {
        await onSelectionChanged();
      } finally {
        setReconcileTick((tick) => tick + 1);
        setSaving(false);
      }
    }
  }

  function openEditor(instrument: RegisteredInstrument | null) {
    setError(null);
    setEditing(instrument);
    setShowForm(true);
  }

  async function setDefault(instrument: RegisteredInstrument) {
    setMenu(null);
    setSaving(true);
    setError(null);
    try {
      await api.setDefault(instrument.instrumentId);
      await onSelectionChanged();
    } catch (err) {
      setError(err instanceof Error ? err.message : '无法设置默认仪器。');
    } finally {
      setSaving(false);
    }
  }

  async function archive(instrument: RegisteredInstrument) {
    setSaving(true);
    setError(null);
    try {
      await api.archive(instrument.instrumentId);
      setArchiveTarget(null);
      onInstrumentsChanged(await api.list());
      await onSelectionChanged();
    } catch (err) {
      setError(err instanceof Error ? err.message : '无法删除仪器登记。');
    } finally {
      setSaving(false);
    }
  }

  const connectedId = instrumentLinkState === 'CONNECTED' && statusInstrumentId === activeId ? activeId : null;

  return (
    <section className="wb-instrument-list" aria-label="仪器管理">
      <header className="wb-instrument-toolbar">
        <Button variant="contained" startIcon={<AddIcon />} disabled={saving} onClick={() => openEditor(null)}>
          新增仪器
        </Button>
        <span>{instruments.length} 台已登记 · {defaultId ? 1 : 0} 台默认 · {connectedId ? 1 : 0} 台已连接</span>
      </header>
      <div className="wb-instrument-content">
        {error && !showForm && !archiveTarget && <Alert severity="error">{error}</Alert>}
        {loaded && !instruments.length && <p className="empty-hint">暂无已登记仪器。</p>}
        <ul className="wb-instrument-cards">
          {instruments.map((instrument) => {
            const { instrumentId, displayName, model, serialNumber, host, port } = instrument;
            const name = displayName ?? serialNumber ?? model ?? instrumentId;
            const current = instrumentId === activeId;
            const connected = instrumentId === connectedId;
            const isDefault = instrumentId === defaultId;
            const status = connected ? (canAcceptNewWork ? '已连接 · 就绪' : '已连接') : current ? '连接未就绪' :
              !instrument.isEnabled ? '已停用' : !instrument.hasConnectionDetails ? '待补充连接信息' :
                instrument.verifiedAtUtc ? '未连接' : '未验证';
            const actionLabel = current ? '断开' : instrument.canConnect ? '连接'
              : instrument.hasConnectionDetails ? '验证连接' : '补充登记';
            const label = model ?? '型号未登记';
            const modelLabel = instrument.tier ? `${instrument.tier === 'high-end' ? '高端' : '中端'} · ${label}` : label;
            const sourceLabel = instrument.deviceSource === 'simulator' ? '模拟器' :
              instrument.deviceSource === 'physical' ? '实体仪器' : null;
            const address = host?.includes(':') && !host.startsWith('[') ? `[${host}]` : host;
            return <li key={instrumentId} className="wb-instrument-card" data-default={isDefault || undefined}>
              <div className="wb-instrument-card-head">
                <span className="wb-instrument-card-icon">{instrument.deviceSource === 'simulator'
                  ? <MemoryIcon fontSize="small" /> : <PrecisionManufacturingOutlinedIcon fontSize="small" />}</span>
                <div className="wb-instrument-card-title">
                  <h2 title={name}>{name}</h2>
                  <span title={modelLabel}>{modelLabel}</span>
                </div>
                <IconButton aria-label={`${name}的更多操作`} aria-haspopup="menu" size="small" disabled={saving}
                  aria-expanded={menu?.instrument.instrumentId === instrumentId}
                  onClick={(event) => setMenu({ anchor: event.currentTarget, instrument })}>
                  <MoreVertIcon fontSize="small" />
                </IconButton>
              </div>
              <div className="wb-instrument-card-status">
                {isDefault && <span className="wb-instrument-badge" data-default>默认</span>}
                {sourceLabel && <span className="wb-instrument-badge">{sourceLabel}</span>}
                <span data-tone={connected ? 'positive' : current || status === '未验证' ? 'caution' : undefined}>{status}</span>
              </div>
              <dl className="wb-instrument-card-details">
                <dt>连接</dt><dd>{address && port ? `TCP/IP · ${address}:${port}` : '—'}</dd>
                <dt>序列号</dt><dd>{serialNumber || '—'}</dd>
              </dl>
              <div className="wb-instrument-card-actions">
                <Button variant="outlined" size="small" color={current ? 'inherit' : 'primary'}
                  disabled={saving || (!current && !instrument.isEnabled)}
                  aria-label={`${actionLabel} ${name}`}
                  onClick={() => {
                    if (current || instrument.canConnect) void changeSelection(current ? null : instrumentId);
                    else openEditor(instrument);
                  }}>
                  {actionLabel}
                </Button>
              </div>
            </li>;
          })}
        </ul>
      </div>
      <Menu anchorEl={menu?.anchor} open={menu !== null} onClose={() => setMenu(null)}>
        {menu && menu.instrument.instrumentId !== defaultId && <MenuItem onClick={() => void setDefault(menu.instrument)}>
          设为默认
        </MenuItem>}
        {menu && <MenuItem onClick={() => { openEditor(menu.instrument); setMenu(null); }}>
          {menu.instrument.hasConnectionDetails ? '编辑' : '补充登记'}
        </MenuItem>}
        {menu && <MenuItem disabled={menu.instrument.instrumentId === activeId} sx={{ color: 'error.main' }}
          onClick={() => { setArchiveTarget(menu.instrument); setMenu(null); setError(null); }}>
          删除登记
        </MenuItem>}
      </Menu>
      {showForm && <InstrumentRegistrationDialog key={editing?.instrumentId ?? 'new'} instrument={editing}
        current={editingCurrent} activeInstrument={Boolean(activeId)} saving={saving} error={error}
        testConnection={api.testConnection} onSave={(event) => void save(event)}
        onClose={() => { setShowForm(false); setError(null); }} />}
      {archiveTarget && <Dialog open aria-labelledby="archive-instrument-title"
        onClose={saving ? undefined : () => setArchiveTarget(null)}>
        <DialogTitle id="archive-instrument-title">删除仪器登记</DialogTitle>
        <DialogContent dividers>
          <p>将从列表移除「{archiveTarget.displayName ?? archiveTarget.serialNumber ?? archiveTarget.model ?? archiveTarget.instrumentId}」。历史测量仍可查询。</p>
          {error && <Alert severity="error">{error}</Alert>}
        </DialogContent>
        <DialogActions>
          <Button disabled={saving} onClick={() => setArchiveTarget(null)}>取消</Button>
          <Button variant="contained" color="error" disabled={saving} onClick={() => void archive(archiveTarget)}>
            删除登记
          </Button>
        </DialogActions>
      </Dialog>}
    </section>
  );
}
