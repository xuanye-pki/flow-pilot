import { useCallback, useLayoutEffect, useMemo, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import IconButton from '@mui/material/IconButton';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Typography from '@mui/material/Typography';
import { ClientSideRowModelModule, RowApiModule, RowSelectionModule, type ColDef, type GridApi, type GridReadyEvent, type RowClickedEvent, type SelectionChangedEvent } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { X } from 'lucide-react';
import { FormInput } from '../../../shared/ui/form';
import { useWorkbenchGrid } from '../../../shared/ui/workbenchGridTheme';
import type { RecordedSource, RecordedSourcePage, RecordedSpectrumPreviewPorts, ReferencePin } from './RecordedSpectrumPreview';

const gridModules = [ClientSideRowModelModule, RowApiModule, RowSelectionModule];

export interface ReferenceSpectrumDialogProps {
  open: boolean;
  mode?: 'replace' | 'insert';
  multiple?: boolean;
  ports: RecordedSpectrumPreviewPorts;
  selectedAcquisitionId?: string;
  onClose: () => void;
  onConfirm: (pins: ReferencePin[], sources: RecordedSource[]) => void;
}

export function ReferenceSpectrumDialog({
  open,
  mode = 'replace',
  multiple = false,
  ports,
  selectedAcquisitionId,
  onClose,
  onConfirm,
}: ReferenceSpectrumDialogProps) {
  const gridTheme = useWorkbenchGrid(true);
  const gridApiRef = useRef<GridApi<RecordedSource> | null>(null);
  const listPendingRef = useRef<AbortController | undefined>(undefined);
  const pinPendingRef = useRef<{ id: string; controller: AbortController } | undefined>(undefined);
  const syncingRef = useRef(false);
  const loadedPageRef = useRef(false);
  const wasHiddenRef = useRef(false);

  const [gridMountKey, setGridMountKey] = useState(0);

  const [sourceTab, setSourceTab] = useState<'All' | 'Saved'>('All');
  const [search, setSearch] = useState('');
  const [page, setPage] = useState<RecordedSourcePage>();
  const [loadingList, setLoadingList] = useState(false);
  const [listError, setListError] = useState('');
  const [selectedIds, setSelectedIds] = useState<string[]>([]);
  const [focusedId, setFocusedId] = useState<string>();
  const [verifiedPins, setVerifiedPins] = useState<Record<string, ReferencePin>>({});
  const [loadingPinId, setLoadingPinId] = useState<string>();
  const [pinError, setPinError] = useState('');

  const abortPending = useCallback(() => {
    const previousList = listPendingRef.current;
    listPendingRef.current = undefined;
    previousList?.abort();
    const previousPin = pinPendingRef.current;
    pinPendingRef.current = undefined;
    previousPin?.controller.abort();
  }, []);

  const loadPage = useCallback(async (offset: number) => {
    if (listPendingRef.current) return;
    const token = new AbortController();
    listPendingRef.current = token;
    setLoadingList(true);
    setListError('');
    try {
      const received = ports.listReferencePage
        ? await ports.listReferencePage(offset, token.signal)
        : { sources: await ports.listSources(), nextOffset: null };
      if (listPendingRef.current !== token) return;
      loadedPageRef.current = true;
      setPage((previous) => {
        const map = new Map(previous?.sources.map((item) => [item.acquisitionId, item] as const));
        for (const item of received.sources) {
          if (!map.has(item.acquisitionId)) map.set(item.acquisitionId, item);
        }
        return { sources: [...map.values()], nextOffset: received.nextOffset };
      });
    } catch {
      if (listPendingRef.current === token) setListError('Saved reference spectra could not be listed.');
    } finally {
      if (listPendingRef.current === token) {
        listPendingRef.current = undefined;
        setLoadingList(false);
      }
    }
  }, [ports]);

  const inspectAcquisition = useCallback(async (acquisitionId: string) => {
    setFocusedId(acquisitionId);
    setPinError('');
    if (!ports.readReferencePin || verifiedPins[acquisitionId]) return;
    if (pinPendingRef.current?.id === acquisitionId) return;
    pinPendingRef.current?.controller.abort();
    const token = new AbortController();
    pinPendingRef.current = { id: acquisitionId, controller: token };
    setLoadingPinId(acquisitionId);
    try {
      const pin = await ports.readReferencePin(acquisitionId, token.signal);
      if (pinPendingRef.current?.controller !== token) return;
      if (pin?.referenceAcquisitionId === acquisitionId) {
        setVerifiedPins((prev) => ({ ...prev, [acquisitionId]: pin }));
      } else {
        setPinError('This saved acquisition has no eligible sealed reference artifact.');
      }
    } catch {
      if (pinPendingRef.current?.controller === token) setPinError('The selected reference artifact could not be read.');
    } finally {
      if (pinPendingRef.current?.controller === token) {
        pinPendingRef.current = undefined;
        setLoadingPinId(undefined);
      }
    }
  }, [ports, verifiedPins]);

  useLayoutEffect(() => {
    if (!open) {
      abortPending();
      gridApiRef.current = null;
      loadedPageRef.current = false;
      wasHiddenRef.current = false;
      setLoadingList(false);
      setLoadingPinId(undefined);
      setListError('');
      setPinError('');
      setSearch('');
      setSourceTab('All');
      setPage(undefined);
      setSelectedIds([]);
      setFocusedId(undefined);
      setVerifiedPins({});
      return;
    }
    if (wasHiddenRef.current) {
      wasHiddenRef.current = false;
      setGridMountKey((k) => k + 1);
    }
    if (!loadedPageRef.current) {
      const initial = mode === 'replace' && selectedAcquisitionId ? [selectedAcquisitionId] : [];
      setSelectedIds(initial);
      setFocusedId(initial[0]);
      void loadPage(0);
    }
    return () => {
      wasHiddenRef.current = true;
      abortPending();
      setLoadingList(false);
      setLoadingPinId(undefined);
    };
  }, [abortPending, loadPage, mode, open, selectedAcquisitionId]);

  const filtered = useMemo(() => {
    const all = page?.sources ?? [];
    const q = search.trim().toLowerCase();
    if (!q) return all;
    return all.filter((item) =>
      item.label.toLowerCase().includes(q) ||
      item.acquisitionId.toLowerCase().includes(q) ||
      new Date(item.createdAtUtc).toLocaleString().toLowerCase().includes(q),
    );
  }, [page?.sources, search]);

  const syncSelection = useCallback((ids: string[]) => {
    const api = gridApiRef.current;
    if (!api || api.isDestroyed()) return;
    const set = new Set(ids);
    syncingRef.current = true;
    try {
      api.forEachNode((node) => {
        const shouldSelect = Boolean(node.data && set.has(node.data.acquisitionId));
        if (node.isSelected() !== shouldSelect) node.setSelected(shouldSelect, false);
      });
    } finally {
      syncingRef.current = false;
    }
  }, []);

  const colDefs = useMemo<ColDef<RecordedSource>[]>(() => [
    { field: 'label', headerName: 'Spectrum name', flex: 1.4, minWidth: 160 },
    {
      field: 'createdAtUtc',
      headerName: 'Captured',
      width: 155,
      valueFormatter: ({ value }) => value ? new Date(String(value)).toLocaleString() : '—',
    },
    { field: 'acquisitionId', headerName: 'Acquisition ID', flex: 1, minWidth: 140 },
  ], []);

  const focusedSource = page?.sources.find((item) => item.acquisitionId === focusedId);
  const focusedPin = focusedId ? verifiedPins[focusedId] : undefined;
  const selectedSources = (page?.sources ?? []).filter((item) => selectedIds.includes(item.acquisitionId));
  const confirmablePins = selectedIds
    .map((id) => verifiedPins[id])
    .filter((pin): pin is ReferencePin => Boolean(pin));
  const canConfirm = mode === 'insert'
    ? selectedSources.length > 0 && (!ports.readReferencePin || confirmablePins.length === selectedSources.length)
    : selectedIds.length === 1 && (!ports.readReferencePin || Boolean(verifiedPins[selectedIds[0]]));

  function handleGridReady(event: GridReadyEvent<RecordedSource>) {
    gridApiRef.current = event.api;
    syncSelection(selectedIds);
  }

  function handleRowClicked(event: RowClickedEvent<RecordedSource>) {
    if (!event.data) return;
    const id = event.data.acquisitionId;
    if (!multiple) setSelectedIds([id]);
    void inspectAcquisition(id);
  }

  function handleSelectionChanged(event: SelectionChangedEvent<RecordedSource>) {
    if (syncingRef.current || event.source.startsWith('api') || event.api.isDestroyed()) return;
    const rows = event.api.getSelectedRows();
    const ids = rows.map((row) => row.acquisitionId);
    setSelectedIds(multiple ? ids : ids.slice(0, 1));
    const latest = rows[rows.length - 1];
    if (latest) void inspectAcquisition(latest.acquisitionId);
  }

  return (
    <Dialog open={open} onClose={onClose} maxWidth="md" fullWidth aria-labelledby="ref-spectrum-dialog-title">
      <DialogTitle
        id="ref-spectrum-dialog-title"
        sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', py: 1.25, px: 2, borderBottom: '1px solid var(--wb-rule)' }}
      >
        <Typography variant="h3" component="span">
          {mode === 'insert' ? 'Insert saved reference spectrum' : 'Select sealed reference spectrum'}
        </Typography>
        <IconButton size="small" aria-label="Close reference dialog" onClick={onClose}>
          <X size={16} />
        </IconButton>
      </DialogTitle>

      <DialogContent sx={{ p: 2, display: 'flex', flexDirection: 'column', gap: 1.5 }}>
        <Stack direction="row" spacing={1.5} sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
          <Tabs
            value={sourceTab}
            onChange={(_, next: 'All' | 'Saved') => setSourceTab(next)}
            sx={{ minHeight: 30, '& .MuiTab-root': { minHeight: 30, py: 0.25, px: 1.25, fontSize: 12, textTransform: 'none' } }}
          >
            <Tab value="All" label="All" />
            <Tab value="Saved" label="Saved acquisitions" />
          </Tabs>
          <Box sx={{ width: 220 }}>
            <FormInput
              ariaLabel="Filter saved references"
              placeholder="e.g., Blank, QC"
              value={search}
              onChange={(event) => setSearch(event.target.value)}
            />
          </Box>
        </Stack>

        {listError && (
          <Alert
            severity="warning"
            action={<Button size="small" color="inherit" onClick={() => void loadPage(0)}>Retry</Button>}
          >
            {listError}
          </Alert>
        )}

        <Box sx={{ display: 'grid', gridTemplateColumns: 'minmax(0, 1.5fr) minmax(240px, 1fr)', gap: 1.5, minHeight: 260 }}>
          <Box sx={{ display: 'flex', flexDirection: 'column', gap: 0.75, minWidth: 0 }}>
            <Box className="wb-grid" sx={{ height: 260, width: '100%' }}>
              <AgGridReact<RecordedSource>
                key={gridMountKey}
                modules={gridModules}
                theme={gridTheme}
                rowData={filtered}
                columnDefs={colDefs}
                getRowId={({ data }) => data.acquisitionId}
                rowSelection={multiple
                  ? { mode: 'multiRow', checkboxes: true, headerCheckbox: false, enableClickSelection: false }
                  : { mode: 'singleRow', checkboxes: false, enableClickSelection: 'enableSelection' }}
                onGridReady={handleGridReady}
                onGridPreDestroyed={() => { gridApiRef.current = null; }}
                onRowDataUpdated={() => syncSelection(selectedIds)}
                onRowClicked={handleRowClicked}
                onSelectionChanged={handleSelectionChanged}
              />
            </Box>
            <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
              <Typography variant="caption" color="text.secondary">
                {loadingList && !page
                  ? 'Loading saved references…'
                  : page && page.sources.length === 0
                    ? (page.nextOffset === null ? 'No complete saved scans.' : 'No complete saved scans on the pages checked so far.')
                    : page?.nextOffset === null
                      ? 'No more saved acquisitions.'
                      : ''}
              </Typography>
              {page?.nextOffset != null && (
                <Button size="small" disabled={loadingList} onClick={() => void loadPage(page.nextOffset!)}>
                  Load older references
                </Button>
              )}
            </Stack>
          </Box>

          <Paper
            variant="outlined"
            sx={{ p: 1.25, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-subtle)', display: 'flex', flexDirection: 'column', gap: 0.75, overflowWrap: 'anywhere' }}
          >
            <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>
              Sealed artifact details
            </Typography>
            {focusedSource ? (
              <>
                <Typography variant="body2" sx={{ fontWeight: 600 }}>{focusedSource.label}</Typography>
                <Typography variant="caption" color="text.secondary">Acquisition ID: {focusedSource.acquisitionId}</Typography>
                <Typography variant="caption" color="text.secondary">
                  Captured: {new Date(focusedSource.createdAtUtc).toLocaleString()}
                </Typography>
                {loadingPinId === focusedSource.acquisitionId && (
                  <Typography role="status" variant="caption">Verifying sealed artifact…</Typography>
                )}
                {focusedPin && (
                  <Stack spacing={0.25} sx={{ borderTop: '1px solid var(--wb-rule)', pt: 0.75 }}>
                    <Typography variant="caption">Artifact ID: {focusedPin.referenceArtifactId}</Typography>
                    <Typography variant="caption">Format ID: {focusedPin.referenceFormatId}</Typography>
                    <Typography variant="caption" sx={{ fontFamily: 'var(--wb-mono-font)', fontSize: 11 }}>
                      SHA-256: {focusedPin.referenceSha256}
                    </Typography>
                  </Stack>
                )}
                {pinError && (
                  <Alert
                    severity="warning"
                    action={<Button size="small" color="inherit" onClick={() => void inspectAcquisition(focusedSource.acquisitionId)}>Retry</Button>}
                  >
                    {pinError}
                  </Alert>
                )}
              </>
            ) : (
              <Typography variant="body2" color="text.secondary">
                Select a saved acquisition to inspect its sealed artifact.
              </Typography>
            )}
          </Paper>
        </Box>
      </DialogContent>

      <DialogActions sx={{ px: 2, py: 1.25, borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
        <Typography variant="caption" color="text.secondary" sx={{ mr: 'auto' }}>
          {selectedIds.length > 0 ? `${selectedIds.length} selected` : 'Sealed SHA-256 reference'}
        </Typography>
        <Button variant="outlined" color="inherit" onClick={onClose}>Cancel</Button>
        <Button
          variant="contained"
          disabled={!canConfirm || Boolean(loadingPinId)}
          onClick={() => {
            if (!canConfirm) return;
            onConfirm(confirmablePins, selectedSources);
            onClose();
          }}
        >
          {mode === 'insert' ? (selectedSources.length > 1 ? `Insert (${selectedSources.length})` : 'Insert') : 'Use reference'}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
