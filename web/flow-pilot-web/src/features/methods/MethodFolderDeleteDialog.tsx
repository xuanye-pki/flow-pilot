import { useRef, useState } from 'react';
import { Alert, Button, Dialog, DialogActions, DialogContent, DialogTitle, Typography } from '@mui/material';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { MethodApiClient, MethodFolder, MethodFolderDeleteImpact } from './methodApi';
import { folderPath, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import type { FolderId } from './methodFolderPreferences';

interface Props {
  folder: MethodFolder;
  folders: MethodFolder[];
  getImpact: NonNullable<MethodApiClient['getFolderDeleteImpact']>;
  remove: NonNullable<MethodApiClient['deleteFolder']>;
  onClose: () => void;
  onRemoved: (impact: MethodFolderDeleteImpact) => void;
}

export function MethodFolderDeleteDialog({ folder, folders, getImpact, remove, onClose, onRemoved }: Props) {
  const client = useQueryClient();
  const [destination, setDestination] = useState<FolderId | undefined>(folder.parentFolderId ?? null);
  const [filter, setFilter] = useState('');
  const [showPath, setShowPath] = useState(false);
  const [error, setError] = useState('');
  const submitting = useRef(false);
  const [busy, setBusy] = useState(false);
  const preview = useQuery({
    // Do not replace the reviewed set when the window regains focus or connectivity.
    queryKey: ['method-folder-deletion-preview', folder.folderId],
    queryFn: () => getImpact(folder.folderId),
    refetchOnMount: 'always',
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });
  const impact = preview.data;
  const disabledReason = (id: FolderId) => id !== null && impact?.folderIds.includes(id)
    ? '将被删除，不能作为目标' : undefined;
  const assignsMethods = Boolean(impact?.methodIds.length);
  const target = assignsMethods ? destination : null;
  const validTarget = target === null || (target !== undefined && !disabledReason(target) && folders.some((item) => item.folderId === target));
  async function confirm() {
    if (submitting.current || preview.isFetching || preview.isError || !impact || target === undefined || !validTarget) return;
    submitting.current = true;
    setBusy(true);
    setError('');
    try {
      onRemoved(await remove(folder.folderId, target, impact));
    } catch (failure) {
      setError(failure instanceof ApiError ? failure.message : '删除失败。');
      if (failure instanceof ApiError && (failure.status === 404 || failure.status === 409)) {
        await client.invalidateQueries({ queryKey: ['methods', 'folders'] });
        await preview.refetch();
      }
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }

  return (
    <Dialog open fullWidth maxWidth="sm" aria-labelledby="delete-method-folder-title"
      onClose={() => { if (!submitting.current) onClose(); }}
      onSubmit={(event) => { event.preventDefault(); void confirm(); }}
      slotProps={{ paper: { component: 'form', sx: { height: 'min(540px, calc(100dvh - 48px))' } } }}>
      <DialogTitle id="delete-method-folder-title">删除文件夹</DialogTitle>
      <DialogContent dividers sx={{ display: 'flex', flexDirection: 'column', gap: 1, overflow: 'hidden' }}>
        <Typography variant="body2" title={folderPath(folders, folder.folderId)}
          sx={{ display: '-webkit-box', WebkitBoxOrient: 'vertical', WebkitLineClamp: 2, overflow: 'hidden', overflowWrap: 'anywhere' }}>
          {folderPath(folders, folder.folderId)}
        </Typography>
        {error && <Alert severity="error">{error}</Alert>}
        {preview.isError && <Alert severity="error" action={<Button onClick={() => void preview.refetch()}>重试</Button>}>无法加载删除预览。</Alert>}
        {!impact && preview.isFetching && <Typography variant="body2" role="status">正在检查文件夹内容…</Typography>}
        {impact && <>
          <Alert severity="warning">将删除此文件夹及其 {impact.folderIds.length - 1} 个子文件夹。{assignsMethods
            ? `其中 ${impact.methodIds.length} 个方法将移到所选位置，不会被删除。` : '没有方法需要改派。'}</Alert>
          {assignsMethods && renderFolderPicker({
            folders, destination, current: folder.parentFolderId ?? null, filter, disabledReason, showPath,
            rootLabel: '未分配（方法库根目录）',
            setFilter: (value) => { setFilter(value); setShowPath(false); },
            select: setDestination,
          })}
        </>}
      </DialogContent>
      <DialogActions>
        {assignsMethods && renderFolderDestination(folders, destination, '方法移至', showPath, () => setShowPath(!showPath), '未分配（方法库根目录）')}
        <Button autoFocus disabled={busy} onClick={onClose}>取消</Button>
        <Button type="submit" color="error" variant="contained" disabled={busy || !impact || preview.isFetching || preview.isError || !validTarget}>
          删除文件夹
        </Button>
      </DialogActions>
    </Dialog>
  );
}
