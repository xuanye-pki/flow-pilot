import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Alert, Button, Dialog, DialogActions, DialogContent, DialogTitle, Typography } from '@mui/material';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { MethodApiClient, MethodFolder, MethodFolderDeleteImpact } from './methodApi';
import { folderPath } from './methodFolderUi';

interface Props {
  folder: MethodFolder;
  folders: MethodFolder[];
  getImpact: NonNullable<MethodApiClient['getFolderDeleteImpact']>;
  remove: NonNullable<MethodApiClient['deleteFolder']>;
  onClose: () => void;
  onRemoved: (impact: MethodFolderDeleteImpact) => void;
}

export function MethodFolderDeleteDialog({ folder, folders, getImpact, remove, onClose, onRemoved }: Props) {
  const { t } = useTranslation('methods');
  const client = useQueryClient();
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
  const empty = impact?.folderIds.length === 1 && impact.methodIds.length === 0;
  async function confirm() {
    if (submitting.current || preview.isFetching || preview.isError || !impact || !empty) return;
    submitting.current = true;
    setBusy(true);
    setError('');
    try {
      onRemoved(await remove(folder.folderId, null, impact));
    } catch (failure) {
      setError(failure instanceof ApiError ? failure.message : t('dialogs.deleteFolder.deleteFailed'));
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
      slotProps={{ paper: { component: 'form' } }}>
      <DialogTitle id="delete-method-folder-title">{t('dialogs.deleteFolder.title')}</DialogTitle>
      <DialogContent dividers sx={{ display: 'flex', flexDirection: 'column', gap: 1, overflow: 'hidden' }}>
        <Typography variant="body2" title={folderPath(folders, folder.folderId)}
          sx={{ display: '-webkit-box', WebkitBoxOrient: 'vertical', WebkitLineClamp: 2, overflow: 'hidden', overflowWrap: 'anywhere' }}>
          {folderPath(folders, folder.folderId)}
        </Typography>
        {error && <Alert severity="error">{error}</Alert>}
        {preview.isError && <Alert severity="error" action={<Button onClick={() => void preview.refetch()}>{t('common.retry')}</Button>}>{t('dialogs.deleteFolder.loadError')}</Alert>}
        {!impact && preview.isFetching && <Typography variant="body2" role="status">{t('dialogs.deleteFolder.checking')}</Typography>}
        {impact && <Alert severity="warning">{empty
          ? t('dialogs.deleteFolder.warningEmpty')
          : t('dialogs.deleteFolder.warningWithMethods', { subfolders: impact.folderIds.length - 1, methods: impact.methodIds.length })}</Alert>}
      </DialogContent>
      <DialogActions>
        <Button autoFocus disabled={busy} onClick={onClose}>{t('common.cancel')}</Button>
        <Button type="submit" color="error" variant="contained" disabled={busy || !impact || preview.isFetching || preview.isError || !empty}>
          {t('dialogs.deleteFolder.title')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
