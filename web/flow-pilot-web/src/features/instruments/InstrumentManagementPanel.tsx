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
import { useTranslation } from 'react-i18next';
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
  const { t } = useTranslation('instruments');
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
      if (!disposed) setError(err instanceof Error ? err.message : t('errors.load'));
    });
    return () => { disposed = true; };
  }, [api, onInstrumentsChanged, t]);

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
      setError(err instanceof Error ? err.message : t('errors.save'));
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
      const message = err instanceof Error ? err.message : t('errors.select');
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
      setError(err instanceof Error ? err.message : t('errors.setDefault'));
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
      setError(err instanceof Error ? err.message : t('errors.archive'));
    } finally {
      setSaving(false);
    }
  }

  const connectedId = instrumentLinkState === 'CONNECTED' && statusInstrumentId === activeId ? activeId : null;

  return (
    <section className="wb-instrument-list" aria-label={t('sectionAriaLabel')}>
      <header className="wb-instrument-toolbar">
        <Button variant="contained" startIcon={<AddIcon />} disabled={saving} onClick={() => openEditor(null)}>
          {t('toolbar.add')}
        </Button>
        <span>{t('toolbar.summary', { total: instruments.length, defaults: defaultId ? 1 : 0, connected: connectedId ? 1 : 0 })}</span>
      </header>
      <div className="wb-instrument-content">
        {error && !showForm && !archiveTarget && <Alert severity="error">{error}</Alert>}
        {loaded && !instruments.length && <p className="empty-hint">{t('empty')}</p>}
        <ul className="wb-instrument-cards">
          {instruments.map((instrument) => {
            const { instrumentId, displayName, model, serialNumber, host, port } = instrument;
            const name = displayName ?? serialNumber ?? model ?? instrumentId;
            const current = instrumentId === activeId;
            const connected = instrumentId === connectedId;
            const isDefault = instrumentId === defaultId;
            const unverified = !connected && !current && instrument.isEnabled && instrument.hasConnectionDetails && !instrument.verifiedAtUtc;
            const status = connected ? (canAcceptNewWork ? t('status.connectedReady') : t('status.connected')) : current ? t('status.notReady') :
              !instrument.isEnabled ? t('status.disabled') : !instrument.hasConnectionDetails ? t('status.incomplete') :
                instrument.verifiedAtUtc ? t('status.disconnected') : t('status.unverified');
            const actionLabel = current ? t('actions.disconnect') : instrument.canConnect ? t('actions.connect')
              : instrument.hasConnectionDetails ? t('actions.verify') : t('actions.complete');
            const label = model ?? t('card.unregisteredModel');
            const modelLabel = instrument.tier
              ? t('card.tierModel', { tier: instrument.tier === 'high-end' ? t('card.tierHighEnd') : t('card.tierMidRange'), model: label })
              : label;
            const sourceLabel = instrument.deviceSource === 'simulator' ? t('card.sourceSimulator') :
              instrument.deviceSource === 'physical' ? t('card.sourcePhysical') : null;
            const address = host?.includes(':') && !host.startsWith('[') ? `[${host}]` : host;
            return <li key={instrumentId} className="wb-instrument-card" data-default={isDefault || undefined}>
              <div className="wb-instrument-card-head">
                <span className="wb-instrument-card-icon">{instrument.deviceSource === 'simulator'
                  ? <MemoryIcon fontSize="small" /> : <PrecisionManufacturingOutlinedIcon fontSize="small" />}</span>
                <div className="wb-instrument-card-title">
                  <h2 title={name}>{name}</h2>
                  <span title={modelLabel}>{modelLabel}</span>
                </div>
                <IconButton aria-label={t('actions.more', { name })} aria-haspopup="menu" size="small" disabled={saving}
                  aria-expanded={menu?.instrument.instrumentId === instrumentId}
                  onClick={(event) => setMenu({ anchor: event.currentTarget, instrument })}>
                  <MoreVertIcon fontSize="small" />
                </IconButton>
              </div>
              <div className="wb-instrument-card-status">
                {isDefault && <span className="wb-instrument-badge" data-default>{t('card.defaultBadge')}</span>}
                {sourceLabel && <span className="wb-instrument-badge">{sourceLabel}</span>}
                <span data-tone={connected ? 'positive' : current || unverified ? 'caution' : undefined}>{status}</span>
              </div>
              <dl className="wb-instrument-card-details">
                <dt>{t('card.connection')}</dt><dd>{address && port ? `TCP/IP · ${address}:${port}` : '—'}</dd>
                <dt>{t('card.serialNumber')}</dt><dd>{serialNumber || '—'}</dd>
              </dl>
              <div className="wb-instrument-card-actions">
                <Button variant="outlined" size="small" color={current ? 'inherit' : 'primary'}
                  disabled={saving || (!current && !instrument.isEnabled)}
                  aria-label={t('actions.cardAction', { action: actionLabel, name })}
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
          {t('actions.setDefault')}
        </MenuItem>}
        {menu && <MenuItem onClick={() => { openEditor(menu.instrument); setMenu(null); }}>
          {menu.instrument.hasConnectionDetails ? t('actions.edit') : t('actions.complete')}
        </MenuItem>}
        {menu && <MenuItem disabled={menu.instrument.instrumentId === activeId} sx={{ color: 'error.main' }}
          onClick={() => { setArchiveTarget(menu.instrument); setMenu(null); setError(null); }}>
          {t('actions.remove')}
        </MenuItem>}
      </Menu>
      {showForm && <InstrumentRegistrationDialog key={editing?.instrumentId ?? 'new'} instrument={editing}
        current={editingCurrent} activeInstrument={Boolean(activeId)} saving={saving} error={error}
        testConnection={api.testConnection} onSave={(event) => void save(event)}
        onClose={() => { setShowForm(false); setError(null); }} />}
      {archiveTarget && <Dialog open aria-labelledby="archive-instrument-title"
        onClose={saving ? undefined : () => setArchiveTarget(null)}>
        <DialogTitle id="archive-instrument-title">{t('archive.title')}</DialogTitle>
        <DialogContent dividers>
          <p>{t('archive.body', { name: archiveTarget.displayName ?? archiveTarget.serialNumber ?? archiveTarget.model ?? archiveTarget.instrumentId })}</p>
          {error && <Alert severity="error">{error}</Alert>}
        </DialogContent>
        <DialogActions>
          <Button disabled={saving} onClick={() => setArchiveTarget(null)}>{t('archive.cancel')}</Button>
          <Button variant="contained" color="error" disabled={saving} onClick={() => void archive(archiveTarget)}>
            {t('archive.confirm')}
          </Button>
        </DialogActions>
      </Dialog>}
    </section>
  );
}
