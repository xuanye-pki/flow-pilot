import { FormTextField } from '../../shared/ui/form';
import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import SaveOutlinedIcon from '@mui/icons-material/SaveOutlined';
import { Alert, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel, MenuItem, Stack, Typography } from '@mui/material';
import { useQuery } from '@tanstack/react-query';
import type { MethodApiClient, WavelengthScanMethodDetail } from './methodApi';
import type { FolderId } from './methodFolderPreferences';
import { folderPath, methodFoldersKey, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import { adaptConfigurationForModel, isNewMethodModel, nativeScanModel, newMethodModels, preparedSampleSaveAsRetryNotice, type DraftDestination, type SaveMethodCopyInput } from './methodEditorStore';
import { StagedMethodFolder } from './StagedMethodFolder';

interface Props {
  api: Pick<MethodApiClient, 'listFolders' | 'getMethod'>;
  detail: WavelengthScanMethodDetail;
  open: boolean;
  firstSaveDestination?: DraftDestination;
  preparedSampleOnly?: boolean;
  manualDormantCopy?: boolean;
  includeManualDormantAnalyte?: boolean;
  includeManualDormantSampleOptics?: boolean;
  includeManualDormantScanSample?: boolean;
  includePreparedCalibration?: boolean;
  includePreparedQuant?: boolean;
  includePreparedComposition?: boolean;
  includePreparedStandardControl?: boolean;
  includePreparedWorkingCopy?: boolean;
  includePreparedSampleText?: boolean;
  includePreparedSampleDisplay?: boolean;
  retryOriginal?: boolean;
  allowOmitCalibrationResponses?: boolean;
  allowOmitScanBaselines?: boolean;
  workingName: string;
  workingDescription: string;
  busy: boolean;
  error: string;
  onClose: () => void;
  onSave: (input: SaveMethodCopyInput) => void;
}

export function SaveMethodCopyDialog({ api, detail, open, firstSaveDestination, preparedSampleOnly, manualDormantCopy, includeManualDormantAnalyte, includeManualDormantSampleOptics, includeManualDormantScanSample, includePreparedCalibration, includePreparedQuant, includePreparedComposition, includePreparedStandardControl, includePreparedWorkingCopy, includePreparedSampleText, includePreparedSampleDisplay, retryOriginal, allowOmitCalibrationResponses, allowOmitScanBaselines, workingName, workingDescription, busy, error, onClose, onSave }: Props) {
  const { t } = useTranslation('methods');
  const retarget = firstSaveDestination !== undefined;
  const recovering = !retarget && retryOriginal;
  const canOmitCalibrationResponses = !retarget && !recovering && allowOmitCalibrationResponses;
  const [copyCalibrationResponses, setCopyCalibrationResponses] = useState(true);
  const canOmitScanBaselines = !retarget && !recovering && allowOmitScanBaselines;
  const [copyScanBaselines, setCopyScanBaselines] = useState(true);
  const [name, setName] = useState(`${workingName.trim().slice(0, 195)}_Copy`);
  const [description, setDescription] = useState(workingDescription);
  const canChangeModel = !retarget && !recovering && !preparedSampleOnly && !manualDormantCopy;
  const sourceModel = isNewMethodModel(detail.configuration.instrumentModel)
    ? detail.configuration.instrumentModel as (typeof newMethodModels)[number]
    : nativeScanModel;
  const [targetModel, setTargetModel] = useState<(typeof newMethodModels)[number]>(sourceModel);
  const crossModel = canChangeModel && targetModel !== detail.configuration.instrumentModel;
  const droppedItems = crossModel ? adaptConfigurationForModel(detail.configuration, targetModel).droppedItems : [];
  const [source] = useState(() => ({ methodId: detail.methodId, version: detail.draftVersion }));
  const dialogId = useId();
  const sourceCurrent = detail.methodId === source.methodId && detail.draftVersion === source.version;
  const sourceFolder = useQuery({
    queryKey: ['method-copy-source-folder', dialogId, source.methodId, source.version],
    enabled: !retarget && !recovering && sourceCurrent && open,
    queryFn: async () => {
      const latest = await api.getMethod(source.methodId);
      if (latest.methodId !== source.methodId || latest.draftVersion < source.version)
        throw new Error('Unexpected copy source');
      return { folderId: latest.folderId ?? null, version: latest.draftVersion,
        unavailable: Boolean(latest.archivedAtUtc || latest.latestPublishedRevision || latest.revisions.length) };
    },
    retry: false, refetchOnWindowFocus: false, refetchOnReconnect: false, gcTime: 0,
  });
  const preparedSourceChanged = (preparedSampleOnly || manualDormantCopy) && !recovering && sourceFolder.data &&
    (sourceFolder.data.version !== source.version || sourceFolder.data.unavailable);
  const sourceReady = retarget || (sourceCurrent && sourceFolder.isSuccess && !sourceFolder.isFetching && !preparedSourceChanged);
  const initialFolder = retarget
    ? (firstSaveDestination.newFolder ? firstSaveDestination.newFolder.parentFolderId : firstSaveDestination.folderId) ?? null
    : sourceReady ? sourceFolder.data?.folderId : undefined;
  const [selection, setSelection] = useState<FolderId>();
  const destination = selection === undefined ? initialFolder : selection;
  const [filter, setFilter] = useState('');
  const [showPath, setShowPath] = useState(false);
  const [stageFolder, setStageFolder] = useState(!!firstSaveDestination?.newFolder);
  const [newFolderName, setNewFolderName] = useState(firstSaveDestination?.newFolder?.name ?? '');
  const [attempted, setAttempted] = useState(false);
  const folderQuery = useQuery({
    queryKey: methodFoldersKey, enabled: !!api.listFolders && open && !recovering, queryFn: () => api.listFolders!(),
    refetchOnMount: retarget ? 'always' : true,
  });
  const folders = folderQuery.data ?? [];
  const destinationValid = destination !== undefined && (!api.listFolders || (folderQuery.isSuccess &&
    (!retarget || !folderQuery.isFetching) && (destination === null || folders.some(folder => folder.folderId === destination))));
  const canSave = !busy && (recovering || (sourceReady && (retarget || !!name.trim()) && destinationValid &&
    (!stageFolder || !!newFolderName.trim())));

  return <Dialog open={open} fullWidth maxWidth="md" aria-labelledby="save-method-copy-title"
    onClose={() => { if (!busy) onClose(); }}
    onSubmit={event => {
      event.preventDefault();
      if (!canSave) return;
      setAttempted(true);
      if (recovering) {
        onSave({ name, description }); // The controller uses only the frozen original request.
        return;
      }
      if (destination === undefined) return;
      onSave({
        name: name.trim(), description: description.trim(),
        ...(crossModel ? { targetModel } : {}),
        ...(canOmitCalibrationResponses && !copyCalibrationResponses ? { omitCalibrationResponses: true } : {}),
        ...(canOmitScanBaselines && !copyScanBaselines ? { omitScanBaselines: true } : {}),
        ...(stageFolder ? { newFolder: { name: newFolderName.trim(), parentFolderId: destination } } : { folderId: destination }),
      });
    }}
    slotProps={{ paper: { component: 'form', sx: { height: 'min(520px, calc(100dvh - 48px))' } } }}>
    <DialogTitle id="save-method-copy-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
      <SaveOutlinedIcon fontSize="small" color="primary" />
      {retarget ? t('dialogs.saveCopy.retargetTitle') : t('dialogs.saveCopy.title')}
    </DialogTitle>
    <DialogContent dividers sx={{ display: 'flex', gap: 2, overflow: 'hidden' }}>
      {recovering ? <Alert severity="info" sx={{ alignSelf: 'flex-start' }}>
        {error || preparedSampleSaveAsRetryNotice}
      </Alert> : <>
      {api.listFolders && <Stack spacing={1} sx={{ flex: retarget ? 1 : '0 0 39%', minWidth: 0, minHeight: 0 }}>
        <Typography variant="subtitle2">{t('dialogs.saveCopy.destinationTitle')}</Typography>
        {folderQuery.isPending && <Typography role="status" variant="caption">{t('dialogs.saveCopy.loadingFolders')}</Typography>}
        {folderQuery.isError && <Alert severity="error" action={<Button onClick={() => void folderQuery.refetch()}>{t('common.retry')}</Button>}>{t('dialogs.saveCopy.loadFoldersFailed')}</Alert>}
        {sourceReady && folderQuery.isSuccess && !folderQuery.isFetching && !destinationValid && <Alert severity="warning">{t('dialogs.saveCopy.destinationMissing')}</Alert>}
        {folderQuery.isSuccess && <StagedMethodFolder enabled={stageFolder} name={newFolderName}
          onEnable={setStageFolder} onName={setNewFolderName} />}
        {folderQuery.isSuccess && renderFolderPicker({
          folders, destination, current: retarget ? detail.folderId ?? null : initialFolder, filter, showPath,
          setFilter: value => { setFilter(value); setShowPath(false); }, select: setSelection,
        })}
      </Stack>}
      {!retarget && <Stack spacing={1.25} sx={{ flex: 1, minWidth: 0 }}>
        {!sourceCurrent ? <Alert severity="warning">{t('dialogs.saveCopy.sourceChanged')}</Alert>
          : preparedSourceChanged ? <Alert severity="warning">{t('dialogs.saveCopy.preparedSourceChanged')}</Alert>
          : sourceFolder.isFetching || sourceFolder.isPending
            ? <Typography role="status" variant="caption">{t('dialogs.saveCopy.checkingSource')}</Typography>
            : sourceFolder.isError && <Alert severity="error"
              action={<Button onClick={() => void sourceFolder.refetch()}>{t('dialogs.saveCopy.retryCheck')}</Button>}>{t('dialogs.saveCopy.checkSourceFailed')}</Alert>}
        <FormTextField label={t('dialogs.saveCopy.nameLabel')} autoFocus fullWidth size="small" required value={name}
          disabled={busy} onChange={event => setName(event.target.value)} slotProps={{ htmlInput: { maxLength: 200 } }} />
        <FormTextField label={t('dialogs.saveCopy.descriptionLabel')} fullWidth size="small" multiline rows={3} value={description}
          disabled={busy} onChange={event => setDescription(event.target.value)} slotProps={{ htmlInput: { maxLength: 1000 } }} />
        {canChangeModel && <FormTextField select label={t('dialogs.saveCopy.targetModelLabel')} fullWidth size="small" value={targetModel}
          disabled={busy} onChange={event => {
            const value = event.target.value;
            if (isNewMethodModel(value)) setTargetModel(value as (typeof newMethodModels)[number]);
          }}>
          {newMethodModels.map(candidate => (
            <MenuItem key={candidate} value={candidate} disabled={detail.methodType === 'ThermalDenaturation' && candidate === nativeScanModel}>
              {candidate}
            </MenuItem>
          ))}
        </FormTextField>}
        {droppedItems.length > 0 && <Alert severity="warning">
          {t('dialogs.saveCopy.crossModelAdjusted', { items: droppedItems.join(', ') })}
        </Alert>}
        <Typography variant="body2" color="text.secondary">
          {t('dialogs.saveCopy.sourceSummary', { code: detail.methodCode, version: detail.draftVersion })}
        </Typography>
        {canOmitCalibrationResponses && <FormControlLabel label={t('dialogs.saveCopy.copyCalibrationResponses')}
          control={<Checkbox checked={copyCalibrationResponses} disabled={busy}
            onChange={event => setCopyCalibrationResponses(event.target.checked)} />} />}
        {canOmitScanBaselines && <FormControlLabel label={t('dialogs.saveCopy.keepScanBaselines')}
          control={<Checkbox checked={copyScanBaselines} disabled={busy}
            onChange={event => setCopyScanBaselines(event.target.checked)} />} />}
        {manualDormantCopy && <Typography variant="body2" color="text.secondary">
          {includeManualDormantScanSample
            ? t('dialogs.saveCopy.manualDormantScanSample')
            : includeManualDormantAnalyte && includeManualDormantSampleOptics
            ? t('dialogs.saveCopy.manualDormantAnalyteOptics')
            : includeManualDormantAnalyte
            ? t('dialogs.saveCopy.manualDormantAnalyte')
            : t('dialogs.saveCopy.manualDormantDefault')}
        </Typography>}
        {preparedSampleOnly && (includePreparedWorkingCopy ? <Typography variant="body2" color="text.secondary">
          {t('dialogs.saveCopy.preparedWorkingCopy')}
        </Typography> : <Typography variant="body2" color="text.secondary">
          {t('dialogs.saveCopy.preparedSampleOnlyStart')}
          {includePreparedCalibration ? t('dialogs.saveCopy.preparedSampleOnlyCalibration') : ''}
          {t('dialogs.saveCopy.preparedSampleOnlyEnd')}
          {includePreparedQuant && (includePreparedComposition
            ? t('dialogs.saveCopy.preparedQuantWithComposition')
            : t('dialogs.saveCopy.preparedQuantSeparate'))}
          {includePreparedStandardControl && t('dialogs.saveCopy.preparedStandardControl')}
        </Typography>)}
        {includePreparedSampleText && (manualDormantCopy || (preparedSampleOnly && includePreparedWorkingCopy)) &&
          <Typography variant="body2" color="text.secondary">{t('dialogs.saveCopy.preparedSampleText')}</Typography>}
        {includePreparedSampleDisplay && (manualDormantCopy || (preparedSampleOnly && includePreparedWorkingCopy)) &&
          <Typography variant="body2" color="text.secondary">{t('dialogs.saveCopy.preparedSampleDisplay')}</Typography>}
        {attempted && error && <Alert severity="error">{error}</Alert>}
      </Stack>}
      </>}
    </DialogContent>
    <DialogActions>
      {!recovering && (stageFolder && newFolderName.trim() && destination !== undefined ? <Typography variant="body2" role="status"
        sx={{ flex: 1, minWidth: 0, overflowWrap: 'anywhere' }}>
        {t('dialogs.saveCopy.stagedSaveTo', { parent: folderPath(folders, destination), folder: newFolderName.trim() })}
      </Typography> : api.listFolders && renderFolderDestination(folders, destination, t('dialogs.saveCopy.saveTo'), showPath, () => setShowPath(!showPath)))}
      <Button disabled={busy} onClick={onClose}>{t('common.cancel')}</Button>
      <Button type="submit" variant="contained" disabled={!canSave}>{retarget ? t('dialogs.saveCopy.submitRetarget') : busy ? t('dialogs.saveCopy.submitBusy') : recovering ? t('dialogs.saveCopy.submitRetry') : t('dialogs.saveCopy.submitSave')}</Button>
    </DialogActions>
  </Dialog>;
}
