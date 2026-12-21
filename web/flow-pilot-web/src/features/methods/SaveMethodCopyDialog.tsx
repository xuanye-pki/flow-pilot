import { useId, useState } from 'react';
import SaveOutlinedIcon from '@mui/icons-material/SaveOutlined';
import { Alert, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel, Stack, TextField, Typography } from '@mui/material';
import { useQuery } from '@tanstack/react-query';
import type { MethodApiClient, WavelengthScanMethodDetail } from './methodApi';
import type { FolderId } from './methodFolderPreferences';
import { folderPath, methodFoldersKey, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import { preparedSampleSaveAsRetryNotice, type DraftDestination, type SaveMethodCopyInput } from './methodEditorStore';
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
  const retarget = firstSaveDestination !== undefined;
  const recovering = !retarget && retryOriginal;
  const canOmitCalibrationResponses = !retarget && !recovering && allowOmitCalibrationResponses;
  const [copyCalibrationResponses, setCopyCalibrationResponses] = useState(true);
  const canOmitScanBaselines = !retarget && !recovering && allowOmitScanBaselines;
  const [copyScanBaselines, setCopyScanBaselines] = useState(true);
  const [name, setName] = useState(`${workingName.trim().slice(0, 195)}_Copy`);
  const [description, setDescription] = useState(workingDescription);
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
        ...(canOmitCalibrationResponses && !copyCalibrationResponses ? { omitCalibrationResponses: true } : {}),
        ...(canOmitScanBaselines && !copyScanBaselines ? { omitScanBaselines: true } : {}),
        ...(stageFolder ? { newFolder: { name: newFolderName.trim(), parentFolderId: destination } } : { folderId: destination }),
      });
    }}
    slotProps={{ paper: { component: 'form', sx: { height: 'min(520px, calc(100dvh - 48px))' } } }}>
    <DialogTitle id="save-method-copy-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
      <SaveOutlinedIcon fontSize="small" color="primary" />
      {retarget ? '更改保存位置' : '另存为方法'}
    </DialogTitle>
    <DialogContent dividers sx={{ display: 'flex', gap: 2, overflow: 'hidden' }}>
      {recovering ? <Alert severity="info" sx={{ alignSelf: 'flex-start' }}>
        {error || preparedSampleSaveAsRetryNotice}
      </Alert> : <>
      {api.listFolders && <Stack spacing={1} sx={{ flex: retarget ? 1 : '0 0 39%', minWidth: 0, minHeight: 0 }}>
        <Typography variant="subtitle2">目标目录</Typography>
        {folderQuery.isPending && <Typography role="status" variant="caption">正在加载目录…</Typography>}
        {folderQuery.isError && <Alert severity="error" action={<Button onClick={() => void folderQuery.refetch()}>重试</Button>}>加载目标目录失败。</Alert>}
        {sourceReady && folderQuery.isSuccess && !folderQuery.isFetching && !destinationValid && <Alert severity="warning">原目标目录已不存在，请重新选择。</Alert>}
        {folderQuery.isSuccess && <StagedMethodFolder enabled={stageFolder} name={newFolderName}
          onEnable={setStageFolder} onName={setNewFolderName} />}
        {folderQuery.isSuccess && renderFolderPicker({
          folders, destination, current: retarget ? detail.folderId ?? null : initialFolder, filter, showPath,
          setFilter: value => { setFilter(value); setShowPath(false); }, select: setSelection,
        })}
      </Stack>}
      {!retarget && <Stack spacing={1.25} sx={{ flex: 1, minWidth: 0 }}>
        {!sourceCurrent ? <Alert severity="warning">来源草稿已变化。请关闭后重新打开另存窗口。</Alert>
          : preparedSourceChanged ? <Alert severity="warning">来源草稿已变化或已不可另存，请先核对当前版本。</Alert>
          : sourceFolder.isFetching || sourceFolder.isPending
            ? <Typography role="status" variant="caption">正在核对来源目录…</Typography>
            : sourceFolder.isError && <Alert severity="error"
              action={<Button onClick={() => void sourceFolder.refetch()}>重试核对</Button>}>未能核对来源目录。</Alert>}
        <TextField label="新方法名称" autoFocus fullWidth size="small" required value={name}
          disabled={busy} onChange={event => setName(event.target.value)} slotProps={{ htmlInput: { maxLength: 200 } }} />
        <TextField label="方法说明（可选）" fullWidth size="small" multiline rows={3} value={description}
          disabled={busy} onChange={event => setDescription(event.target.value)} slotProps={{ htmlInput: { maxLength: 1000 } }} />
        <Typography variant="body2" color="text.secondary">
          来源：{detail.methodCode}（草稿 r{detail.draftVersion}）。原方法、工作副本和已发布修订不变。
        </Typography>
        {canOmitCalibrationResponses && <FormControlLabel label="复制标准响应"
          control={<Checkbox checked={copyCalibrationResponses} disabled={busy}
            onChange={event => setCopyCalibrationResponses(event.target.checked)} />} />}
        {canOmitScanBaselines && <FormControlLabel label="保留扫描基线设置"
          control={<Checkbox checked={copyScanBaselines} disabled={busy}
            onChange={event => setCopyScanBaselines(event.target.checked)} />} />}
        {manualDormantCopy && <Typography variant="body2" color="text.secondary">
          {includeManualDormantScanSample
            ? '保留停用制备数据；可带入普通样品手工浓度及当前启用的校准系数。'
            : includeManualDormantAnalyte && includeManualDormantSampleOptics
            ? '保留停用制备数据；可带入普通样品手工浓度、已有波长数值、分析物名称及当前启用的校准系数。'
            : includeManualDormantAnalyte
            ? '保留已保存的手工浓度及停用制备数据；仅带入分析物名称和当前校准类型启用的系数修改。'
            : '保留已保存的手工浓度及停用制备数据；仅带入当前校准类型启用的因子，或斜率和截距修改。'}
        </Typography>}
        {preparedSampleOnly && (includePreparedWorkingCopy ? <Typography variant="body2" color="text.secondary">
          可一起另存现有样品制备输入、已有标准响应和排除状态、当前校准类型启用的拟合或系数设置，以及分析物名称、扫描端点或已有离散波长。
        </Typography> : <Typography variant="body2" color="text.secondary">
          仅带入已应用到编辑器中的普通样品制备输入{includePreparedCalibration ? '、已有标准的响应和排除状态' : ''}，以及此处填写的名称、说明和目标位置。
          {includePreparedQuant && (includePreparedComposition
            ? ' 分析物名称、扫描端点或已有离散波长的修改也可与上述修改一起另存。'
            : ' 分析物名称、扫描端点或已有离散波长的修改也可以单独另存，不能与样品制备或校准修改合并。')}
          {includePreparedStandardControl && ' 现有标准和质控的制备输入可与普通样品一起另存，但不能同时更改校准或定量字段。'}
        </Typography>)}
        {includePreparedSampleText && (manualDormantCopy || (preparedSampleOnly && includePreparedWorkingCopy)) &&
          <Typography variant="body2" color="text.secondary">另存也可带入已有普通样品的名称、说明和备注。</Typography>}
        {includePreparedSampleDisplay && (manualDormantCopy || (preparedSampleOnly && includePreparedWorkingCopy)) &&
          <Typography variant="body2" color="text.secondary">另存也可带入已应用的样品表列顺序、可见性和显示精度。</Typography>}
        {attempted && error && <Alert severity="error">{error}</Alert>}
      </Stack>}
      </>}
    </DialogContent>
    <DialogActions>
      {!recovering && (stageFolder && newFolderName.trim() && destination !== undefined ? <Typography variant="body2" role="status"
        sx={{ flex: 1, minWidth: 0, overflowWrap: 'anywhere' }}>
        保存到：{folderPath(folders, destination)} / {newFolderName.trim()}（首存创建）
      </Typography> : api.listFolders && renderFolderDestination(folders, destination, '保存到', showPath, () => setShowPath(!showPath)))}
      <Button disabled={busy} onClick={onClose}>取消</Button>
      <Button type="submit" variant="contained" disabled={!canSave}>{retarget ? '更新保存位置' : busy ? '正在另存…' : recovering ? '重试原另存请求' : '保存独立副本'}</Button>
    </DialogActions>
  </Dialog>;
}
